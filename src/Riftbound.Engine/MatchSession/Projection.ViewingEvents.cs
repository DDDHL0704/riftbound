using System.Text.Json;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial record ResolutionResult
{
    private sealed partial class ViewingBoard
    {
        public IReadOnlyList<GameEvent> Events(IReadOnlyList<GameEvent> batch)
        {
            var result = new List<GameEvent>(batch.Count);
            foreach (var item in batch)
            {
                // Choice windows and hand checks are private even when all their
                // object references are removed. Never copy free text or nested payloads.
                if (item.Kind is "ABILITY_NO_EFFECT" or "HAND_CHOICE_REQUESTED" or "HAND_CHOICE_RESOLVED"
                    or "CARD_CHOICE_REQUESTED" or "CARD_CHOICE_RESOLVED" or "RULE_CHOICE_REQUESTED"
                    or "PAYMENT_WINDOW_OPENED" or "PAYMENT_WINDOW_CLOSED" or "INSIGHT_REQUESTED")
                    continue;
                result.Add(Event(item));
            }
            return result;
        }

        private GameEvent Event(GameEvent item)
        {
            if (string.IsNullOrEmpty(item.Kind) || item.Payload is null)
                throw new JsonException("Unreadable viewing event.");
            var text = Description(item.Kind);
            var payload = new Dictionary<string, object?>();
            if (text is null) return new("GAME_UPDATED", "局面更新", payload);

            string? Read(string key) => item.Payload.GetValueOrDefault(key) switch
            {
                string s => s,
                JsonElement { ValueKind: JsonValueKind.String } json => json.GetString(),
                _ => null
            };
            foreach (var key in PlayerFields)
                if (Read(key) is { } player && state.Seats.ContainsKey(player)) payload[key] = player;
            foreach (var key in NumberFields)
            {
                var value = item.Payload.GetValueOrDefault(key);
                if (value is int n) payload[key] = n;
                else if (value is JsonElement { ValueKind: JsonValueKind.Number } json && json.TryGetInt32(out var number))
                    payload[key] = number;
            }

            List<GameEventObjectRef>? refs = null;
            foreach (var (key, role) in ReferenceFields)
            {
                if (VisibleId(Read(key)) is not { } id) continue;
                var card = state.CardObjects[id];
                payload[key] = id;
                (refs ??= []).Add(new(id, role, card.CardNo, card.OwnerId, card.ControllerId,
                    IsFaceDown: card.IsFaceDown));
            }

            // A public reveal may already have ended in a private zone. Show
            // only the faces at this event, without any deck order or reusable IDs.
            if (item.Kind is "CARD_REVEALED" or "HAND_REVEALED" or "CARDS_REVEALED" or "MAIN_DECK_CARDS_REVEALED")
            {
                var faces = GameEventObjectRefProjector.PublicReveals(item)
                    .Where(id => state.ObjectLocations.GetValueOrDefault(id)?.Zone != "RUNE_DECK")
                    .Select(id => state.CardObjects.GetValueOrDefault(id))
                    .Where(card => card is { IsFaceDown: false, CardNo: not null })
                    .Select(card => card!.CardNo!).Order(StringComparer.Ordinal).ToArray();
                if (faces.Length > 0) payload["revealedCardNos"] = faces;
            }
            return new(item.Kind, text, payload, refs);
        }

        private static readonly string[] PlayerFields = ["playerId", "controllerId", "winnerPlayerId", "loserPlayerId"];
        private static readonly string[] NumberFields = ["turnNumber", "gameNumber", "amount", "damage", "score", "count"];
        private static readonly (string Key, string Role)[] ReferenceFields =
        [
            ("sourceObjectId", "来源"), ("targetObjectId", "目标"), ("battlefieldObjectId", "战场"),
            ("cardObjectId", "卡牌"), ("unitObjectId", "单位"), ("objectId", "对象")
        ];

        private static string? Description(string kind) => kind switch
        {
            "MATCH_STARTED" => "对局开始",
            "MULLIGAN_COMPLETED" => "完成调度",
            "MULLIGAN_PHASE_COMPLETED" => "调度阶段结束",
            "TURN_START_BEGAN" or "TURN_PLAYER_ADVANCED" => "进入新回合",
            "TURN_ENDED" => "回合结束",
            "PRIORITY_PASSED" or "FOCUS_PASSED" => "让过",
            "CARD_DRAWN" => "抽牌",
            "CARD_PLAYED" => "打出卡牌",
            "CARD_DISCARDED" => "弃牌",
            "CARD_ADDED_TO_HAND" => "加入手牌",
            "CARD_RETURNED_TO_HAND" or "UNIT_RETURNED_TO_HAND" => "返回手牌",
            "CARD_HIDDEN" => "布置背面待命牌",
            "HAND_REVEALED" or "CARDS_REVEALED" or "CARD_REVEALED" or "MAIN_DECK_CARDS_REVEALED" => "展示卡牌",
            "CARDS_RECYCLED" => "回收卡牌",
            "RUNES_CALLED" => "召唤符文",
            "RUNE_RECYCLED" => "回收符文",
            "RUNE_TAPPED" => "横置符文",
            "COST_PAID" => "支付费用",
            "STACK_ITEM_ADDED" => "加入结算链",
            "STACK_ITEM_RESOLVED" => "结算完成",
            "STACK_ITEM_COUNTERED" => "被反制",
            "TRIGGER_QUEUED" => "技能触发",
            "TRIGGER_RESOLVED" => "技能结算",
            "UNIT_PLAYED_TO_BASE" or "UNIT_RECALLED_TO_BASE" or "UNIT_MOVED_TO_BASE" => "单位进入基地",
            "UNIT_PLAYED_TO_BATTLEFIELD" or "UNIT_MOVED_TO_BATTLEFIELD" => "单位进入战场",
            "UNIT_DESTROYED" => "单位被摧毁",
            "UNIT_EXHAUSTED" => "单位横置",
            "UNIT_READIED" => "单位重置",
            "BATTLE_DECLARED" => "战斗开始",
            "BATTLE_CLOSED" => "战斗结束",
            "DAMAGE_APPLIED" => "造成伤害",
            "DAMAGE_REMOVED" => "移除伤害",
            "BATTLEFIELD_CONQUERED" => "征服战场",
            "BATTLEFIELD_HELD" => "据守战场",
            "SCORE_GAINED" => "获得分数",
            "GAME_WON" or "SERIES_GAME_COMPLETED" => "本局结束",
            "GAME_LOSS_AWARDED" => "本局判负",
            "MATCH_WON" or "MATCH_DRAWN" => "对局结束",
            _ => null
        };
    }
}
