using System.Text.Json;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial record ResolutionResult
{
    private sealed partial class ViewingBoard
    {
        public IReadOnlyList<GameEvent> Events(IReadOnlyList<GameEvent> batch)
        {
            if (batch.Count == 0) return [];
            var describe = GameEventObjectRefProjector.ViewingDescriptions(state, viewer, visible);
            var result = new List<GameEvent>(batch.Count);
            foreach (var item in batch)
            {
                // Choice windows and hand checks are private even when all their
                // object references are removed. Never pass through the live payload.
                if (item.Kind is "ABILITY_NO_EFFECT" or "HAND_CHOICE_REQUESTED" or "HAND_CHOICE_RESOLVED"
                    or "CARD_CHOICE_REQUESTED" or "CARD_CHOICE_RESOLVED" or "RULE_CHOICE_REQUESTED"
                    or "PAYMENT_WINDOW_OPENED" or "PAYMENT_WINDOW_CLOSED" or "INSIGHT_REQUESTED"
                    or "INSIGHT_ORDER_REQUESTED")
                    continue;
                var projected = Event(item, describe, batch);
                // Surrender is a reason on the result in the journal. Split it only for display,
                // without changing persisted events, sequence numbers or replay checkpoints.
                if (item.Kind is "GAME_WON" or "MATCH_WON" && Read(item, "reason") == "SURRENDER"
                    && Read(item, "surrenderedPlayerId") is { } loser && state.Seats.ContainsKey(loser)
                    && projected.Payload.GetValueOrDefault("winnerPlayerId") is string winner && winner != loser)
                {
                    result.Add(new("PLAYER_SURRENDERED", $"{loser} 认输",
                        new Dictionary<string, object?> { ["playerId"] = loser }));
                    projected = projected with { Description = item.Kind == "GAME_WON"
                        ? $"{winner} 赢得本局" : $"{winner} 赢得对局" };
                }
                result.Add(projected);
            }
            return result;
        }

        private static string? Read(GameEvent item, string key) => item.Payload.GetValueOrDefault(key) switch
        {
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } json => json.GetString(),
            _ => null
        };

        private static int? Number(object? value) => value switch
        {
            int n => n,
            JsonElement { ValueKind: JsonValueKind.Number } json when json.TryGetInt32(out var n) => n,
            _ => null
        };

        private GameEvent Event(GameEvent item, Func<GameEvent, string> describe, IReadOnlyList<GameEvent> batch)
        {
            if (string.IsNullOrEmpty(item.Kind) || item.Payload is null)
                throw new JsonException("Unreadable viewing event.");
            var payload = new Dictionary<string, object?>();
            if (!PublicEvent(item.Kind)) return new("GAME_UPDATED", "局面更新", payload);
            if (string.IsNullOrWhiteSpace(item.Description))
                throw new JsonException("Missing viewing event description.");

            foreach (var key in PlayerFields)
                if (Read(item, key) is { } player && state.Seats.ContainsKey(player)) payload[key] = player;
            // 393：结算的是已公开的链项。即使来源已不可见，仍沿用链上牌面和效果。
            if (item.Kind is "STACK_ITEM_RESOLVED" or "STACK_ITEM_COUNTERED")
            {
                if (Read(item, "cardNo") is { } face) payload["cardNo"] = face;
                if (Read(item, "effectKind") is { } effect) payload["effectKind"] = effect;
            }
            if (item.Kind == "RULE_CHOICE_SELECTED")
            {
                payload["kind"] = Read(item, "kind");
                payload["objectId"] = Read(item, "objectId");
                payload["cardName"] = Read(item, "cardName");
            }
            // Completion is public. Never attach inspected cards, order or choice details.
            if (item.Kind == "INSIGHT_COMPLETED") return new(item.Kind, describe(item), payload);
            foreach (var key in NumberFields)
                if (Number(item.Payload.GetValueOrDefault(key)) is { } n) payload[key] = n;
            // Everybody saw the card go from the hand to the banished pile instead of the graveyard.
            if (Read(item, "replacedAction") == "DISCARD") payload["replacedAction"] = "DISCARD";

            List<GameEventObjectRef>? refs = null;
            foreach (var (key, role) in ReferenceFields)
            {
                if (item.Kind == "BATTLEFIELD_STANDBY_REMOVED" && key != "battlefieldObjectId") continue;
                if (item.Kind == "UNIT_CONQUEST_EFFECT_ACTIVATED" && key == "targetObjectId") continue;
                if (VisibleId(Read(item, key)) is not { } id) continue;
                var card = state.CardObjects[id];
                var face = card.CardNo;
                if (key == "tokenObjectId")
                {
                    // An image may already have copied a unit. Its creation still depicts the token.
                    face = Read(item, "tokenCardNo") ?? card.TokenFactoryCardNo ?? face;
                    if (!P6TokenFactoryCatalog.IsTokenFactory(face)) continue;
                    payload["tokenCardNo"] = face;
                }
                payload[key] = id;
                (refs ??= []).Add(new(id, role, face, card.OwnerId, card.ControllerId,
                    IsFaceDown: card.IsFaceDown));
            }

            if (item.Kind == "COST_PAID") Payment(item, batch, payload, ref refs);

            // A public reveal may already have ended in a private zone. Show
            // only the faces at this event, without any deck order or reusable IDs.
            if (item.Kind is "CARD_REVEALED" or "HAND_REVEALED" or "CARDS_REVEALED" or "MAIN_DECK_CARDS_REVEALED")
            {
                // 425.1：展示的符文已经回收到牌堆，沿用展示当时的牌面。
                var faces = Read(item, "zone") == "RUNE_DECK" && Read(item, "cardNo") is { } rune
                    ? new[] { rune }
                    : GameEventObjectRefProjector.PublicReveals(item)
                        .Select(id => state.CardObjects.GetValueOrDefault(id))
                        .Where(card => card is { IsFaceDown: false, CardNo: not null })
                        .Select(card => card!.CardNo!).Order(StringComparer.Ordinal).ToArray();
                if (faces.Length > 0) payload["revealedCardNos"] = faces;
            }
            var description = describe(item);
            // Per-action colour labels would reconstruct the recycle order despite sorting the payment.
            if (item.Kind is "RUNE_RECYCLED" or "POWER_GAINED" && Read(item, "sourceObjectId") is { } source
                && state.CardObjects.GetValueOrDefault(source)?.Tags.Contains(CardObjectTags.RuneCard) == true
                && Read(item, "trait") is { } trait)
                description = description.Replace($"点{CoreRuleEngine.RuneTraitLabel(trait)}符能", "点符能", StringComparison.Ordinal);
            return new(item.Kind, description, payload, refs);
        }

        private static readonly string[] PlayerFields = ["playerId", "controllerId", "winnerPlayerId", "loserPlayerId",
            "attackingPlayerId", "destroyedByPlayerId"];
        private static readonly string[] NumberFields = ["turnNumber", "gameNumber", "amount", "damage", "score", "count"];
        private static readonly (string Key, string Role)[] ReferenceFields =
        [
            ("sourceObjectId", "来源"), ("targetObjectId", "目标"), ("battlefieldObjectId", "战场"),
            ("cardObjectId", "卡牌"), ("unitObjectId", "单位"), ("objectId", "对象"),
            ("tokenObjectId", "衍生物")
        ];

        // Only admit public actions. New engine events may describe private choices or inspection.
        private static bool PublicEvent(string kind) => kind is
            "RULE_CHOICE_SELECTED" or
            "BATTLEFIELD_CONTROL_RESOLVED" or "BATTLE_ROLES_ESTABLISHED" or "POWER_MODIFIED_UNTIL_END_OF_TURN"
            or "POWER_MODIFIER_EXPIRED" or "UNIT_COPY_RESOLVED" or "REFLEXIVE_COPY_CREATED" or "OBJECT_TAG_ADDED"
            or "UNIT_CONQUEST_EFFECT_ACTIVATED" or "BATTLEFIELD_STANDBY_REMOVED" or "INSIGHT_COMPLETED"
            or "MATCH_STARTED" or "MULLIGAN_COMPLETED" or "MULLIGAN_PHASE_COMPLETED"
            or "TURN_START_BEGAN" or "TURN_PLAYER_ADVANCED" or "TURN_ENDED" or "TURN_END_DECLARED"
            or "TURN_END_STEP_STARTED" or "TURN_END_CLEANUP_STARTED" or "PRIORITY_PASSED" or "FOCUS_PASSED"
            or "MAIN_PHASE_BEGAN" or "DRAW_PHASE_SKIPPED" or "EXTRA_TURN_SCHEDULED" or "UNTIL_END_OF_TURN_EXPIRED"
            or "CARD_DRAWN" or "CARD_PLAYED" or "CARD_PLAYED_FROM_GRAVEYARD" or "CARD_DISCARDED" or "CARDS_DISCARDED"
            or "CARD_ADDED_TO_HAND" or "CARD_RETURNED_TO_HAND" or "UNIT_RETURNED_TO_HAND" or "CARD_HIDDEN"
            or "HAND_REVEALED" or "CARDS_REVEALED" or "CARD_REVEALED" or "MAIN_DECK_CARDS_REVEALED"
            or "CARDS_RECYCLED" or "CARD_BANISHED" or "CARDS_BANISHED" or "CARDS_MILLED" or "CARDS_BURNED"
            or "RUNES_CALLED" or "RUNE_RECYCLED" or "RUNE_TAPPED" or "RUNE_READIED" or "COST_PAID"
            or CoreRuleEngine.AssemblyCancelled or CoreRuleEngine.AmbushCancelled
            or "MANA_GAINED" or "POWER_GAINED" or "RUNE_POOL_CLEARED" or CoreRuleEngine.PowerSpentEvent
            or "EXPERIENCE_GAINED" or "EXPERIENCE_SPENT" or "LEGEND_EXHAUSTED" or "LEGEND_READIED"
            or "STACK_ITEM_ADDED" or "STACK_ITEM_RESOLVED" or "STACK_ITEM_COUNTERED" or "PERMANENT_CONFIRMED"
            or "TRIGGER_QUEUED" or "TRIGGER_RESOLVED" or "TRIGGERS_MOVED_TO_STACK" or "TRIGGERS_ORDERED"
            or "TRIGGER_CONFIRMED" or "TRIGGER_PLAYER_CHOSEN" or "TRIGGER_EXPIRED" or "TRIGGER_PAYMENT_DECLINED" or "DELAYED_UNIT_EVENT_TRIGGERED"
            or "SPELL_DUEL_STARTED" or "SPELL_DUEL_CLOSED" or "SPELL_MODE_COMPLETED" or "STACK_ITEM_CONTROL_GAINED"
            or "BATTLEFIELD_TRIGGER_RESOLVED" or "UNIT_TRIGGER_RESOLVED" or "LEGEND_TRIGGER_RESOLVED"
            or "ABILITY_ACTIVATED" or "ABILITY_RESOLVED" or "LEGEND_ABILITY_ACTIVATED" or "LEGEND_ABILITY_RESOLVED"
            or "RESOURCE_SKILL_RESOLVED" or "FRIENDLY_EQUIPMENT_SKILL_RESOLVED" or "SPELL_EXECUTION_COMPLETED"
            or "UNIT_PLAYED_TO_BASE" or "UNIT_RECALLED_TO_BASE" or "UNIT_MOVED_TO_BASE"
            or "UNIT_PLAYED_TO_BATTLEFIELD" or "UNIT_MOVED_TO_BATTLEFIELD" or "UNIT_TOKEN_CREATED"
            or "UNIT_DESTROYED" or "UNIT_EXHAUSTED" or "UNIT_READIED" or "UNIT_BANISHED"
            or "UNIT_RETURNED_TO_DECK" or "UNIT_RECALLED_TO_CONTROLLER_BASE" or "UNIT_CONTROL_GAINED" or "UNIT_CONTROL_RETURNED"
            or "HERO_RETURNED_TO_CHAMPION_ZONE" or "TOKEN_CEASED_TO_EXIST" or "STANDBY_CARD_REMOVED"
            or "UNIT_POWER_CHANGED" or "UNIT_STATUS_APPLIED" or "STATUS_EFFECT_APPLIED" or "KEYWORD_GRANTED"
            or "EQUIPMENT_ATTACHED" or "EQUIPMENT_DETACHED" or "EQUIPMENT_DESTROYED" or "EQUIPMENT_TOKEN_CREATED"
            or "EQUIPMENT_READIED" or "EQUIPMENT_EXHAUSTED" or "BOON_GRANTED" or "BOON_CONSUMED"
            or "EQUIPMENT_MOVED_WITH_UNIT" or "EQUIPMENT_RECALLED_TO_BASE" or "EQUIPMENT_MOVED_TO_BATTLEFIELD"
            or "BATTLE_DECLARED" or "BATTLE_CLOSED" or "BATTLE_RESULT_DETERMINED" or "BATTLE_CLEANUP_COMPLETED"
            or "BATTLE_SKIPPED" or "BATTLE_NO_RESULT" or "BATTLE_RESPONSE_PRIORITY_OPENED" or "BATTLE_RESPONSE_PRIORITY_CLOSED"
            or "BATTLE_DAMAGE_STEP_STARTED" or "BATTLE_DAMAGE_ASSIGNMENT_OPENED" or "COMBAT_DAMAGE_ASSIGNMENT_SUBMITTED"
            or "COMBAT_DAMAGE_ASSIGNED" or "DAMAGE_APPLIED" or "DAMAGE_REMOVED" or "DAMAGE_PREVENTION_GRANTED"
            or "BATTLEFIELD_CONQUERED" or "BATTLEFIELD_HELD" or "BATTLEFIELD_CONTROL_LOST" or "SCORE_GAINED"
            or "BATTLEFIELD_CONTESTED" or "BATTLEFIELD_SCORE_PREVENTED" or "BATTLEFIELD_SCORE_REPLACED_BY_DRAW"
            or "BATTLEFIELD_REPLACED" or "BATTLEFIELD_RESTORED" or "BATTLEFIELD_TOKEN_CREATED" or "SCORE_GAIN_PREVENTED"
            or "GAME_WON" or "SERIES_GAME_COMPLETED" or "GAME_LOSS_AWARDED" or "MATCH_WON" or "MATCH_DRAWN";
    }
}
