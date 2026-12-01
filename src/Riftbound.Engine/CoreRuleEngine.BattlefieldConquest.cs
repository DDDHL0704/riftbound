using System.Text.Json.Serialization;
using Riftbound.Contracts;

namespace Riftbound.Engine;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BattlefieldConquestContext(
    [property: JsonRequired] ObjectBinding Source,
    [property: JsonRequired] string CardNo,
    [property: JsonRequired] string ControllerId,
    [property: JsonRequired] string ConquestSourceObjectId,
    [property: JsonRequired] long ConquestTick);

public sealed partial class CoreRuleEngine
{
    internal const string RuneRecycleSelectionKind = "RUNE_RECYCLE_SELECTION";

    private static TriggerSpec? BattlefieldConquestSpec(string? cardNo)
        => BattlefieldTriggerSpecRules.TryGetTrigger(cardNo, trigger =>
            BattlefieldTriggerSpecRules.IsBattlefieldConquerDrawForOtherBattlefieldsTrigger(trigger)
            || BattlefieldTriggerSpecRules.IsBattlefieldConquerRecycleRuneTrigger(trigger), out var spec) ? spec : null;

    internal static bool IsBattlefieldConquestEffect(string effect)
        => effect is TriggerKinds.BattlefieldConquerDrawForOtherBattlefields or TriggerKinds.BattlefieldConquerRecycleRune;

    internal static string BattlefieldConquestTriggerId(BattlefieldConquestContext context)
        => $"CONQUEST-BATTLEFIELD:{context.ConquestTick}:{context.Source.ObjectId}";

    private static IEnumerable<TriggerQueueItemState> CaptureBattlefieldConquest(
        IReadOnlyDictionary<string, PlayerZones> zones, IReadOnlyDictionary<string, CardObjectState> cards,
        string controller, string battlefield, string conqueror, long tick)
    {
        if (!TryGetBattlefieldCardObject(zones, cards, battlefield, out var id, out var card)
            || BattlefieldConquestSpec(card.CardNo) is not { } spec) yield break;
        var context = new BattlefieldConquestContext(new(id, card.ObjectGeneration), card.CardNo!, controller, conqueror, tick);
        yield return new(BattlefieldConquestTriggerId(context), controller, id, spec.Kind, "BATTLEFIELD_CONQUERED")
        {
            EnqueuedAtTick = tick,
            SourceCardNo = context.CardNo,
            BattlefieldConquest = context
        };
    }

    internal static bool ValidBattlefieldConquestContext(MatchState state, BattlefieldConquestContext context,
        string effect, string source, string controller, string? cardNo)
        => context.Source is { Generation: >= 0 } && context.Source.ObjectId == source
            && context.CardNo == cardNo && BattlefieldConquestSpec(cardNo)?.Kind == effect
            && context.ControllerId == controller && state.Seats.ContainsKey(controller)
            && !string.IsNullOrWhiteSpace(context.ConquestSourceObjectId)
            && context.ConquestTick >= 0 && context.ConquestTick <= state.Tick
            && state.CardObjects.TryGetValue(source, out var battlefield)
            && (battlefield.CardNo == cardNo || ReplacedBattlefieldCard(state, battlefield)?.CardNo == cardNo)
            && battlefield.ObjectGeneration >= context.Source.Generation
            && (state.BattlefieldResolutions.Any(result => result.Kind == "CONQUERED"
                    && result.Tick == context.ConquestTick && result.BattlefieldObjectId == source
                    && result.PlayerId == controller && result.SourceObjectId == context.ConquestSourceObjectId)
                // Full recovery checks the accepted journal when this result has aged out of the public view.
                || state.BattlefieldResolutions.Count == 12
                    && state.BattlefieldResolutions.All(result => result.Tick > context.ConquestTick));

    private static StackResolutionResult ResolveBattlefieldConquest(MatchState state, StackItemState item)
    {
        var context = item.BattlefieldConquest!;
        if (!ValidBattlefieldConquestContext(state, context, item.EffectKind, item.SourceObjectId, item.ControllerId, item.CardNo))
            throw new InvalidOperationException("Invalid captured battlefield conquest effect.");

        var result = NoopStackResolutionResult(state);
        var player = item.ControllerId;
        var spec = BattlefieldConquestSpec(context.CardNo)!;
        var payload = new Dictionary<string, object?>
        {
            ["playerId"] = player,
            ["battlefieldId"] = item.SourceObjectId,
            ["battlefieldObjectId"] = item.SourceObjectId,
            ["battlefieldCardNo"] = context.CardNo,
            ["trigger"] = spec.Kind,
            ["sourceObjectId"] = ResolutionResult.VisibleObjectIdForViewer(state, context.ConquestSourceObjectId, ProjectionViewers.Spectator)
        };
        if (spec.Kind == TriggerKinds.BattlefieldConquerDrawForOtherBattlefields)
        {
            // Read current controllers at resolution. The card belongs to its original zone after conquest.
            var otherBattlefields = state.PlayerZones.Values.SelectMany(zones => zones.Battlefields)
                .Where(id => id != item.SourceObjectId && state.CardObjects.TryGetValue(id, out var card)
                    && IsBattlefieldCardObject(card) && card.ControllerId == player)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var count = otherBattlefields.Length * spec.DrawCountPerParticipant!.Value;
            if (count == 0) return result;

            payload["otherBattlefieldObjectIds"] = otherBattlefields;
            payload["drawCount"] = count;
            var events = new List<GameEvent> { new("BATTLEFIELD_TRIGGER_RESOLVED", $"{player} 征服战场并按其他战场抽牌", payload) };
            var zones = NormalizeZonesForSeats(state);
            var cards = state.CardObjects.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            var draw = ApplyDrawToPlayer(state, zones, cards, state.PlayerScores, player, count, state.RngCursor, events);
            return result with { PlayerZones = zones, CardObjects = cards, PlayerScores = draw.PlayerScores,
                WinnerPlayerId = draw.WinnerPlayerId, RngCursor = draw.RngCursor, Events = events };
        }

        var own = state.PlayerZones[player];
        var runes = own.Base.Where(id => state.CardObjects.TryGetValue(id, out var rune)
            && !rune.IsFaceDown && IsRuneObject(id, rune)
            && SourceObjectControlledByPlayerOrLegacyOwned(rune, player)).ToArray();
        if (runes.Length == 0) return result;

        // CN 355.10.f: the mandatory recycle selects from the current runes at resolution.
        var selected = runes.Length == 1 ? runes[0] : RuleChoices.Value!.Choose(player, "选择一枚符文回收",
            runes.Select(id => new RuleChoiceOption(id, "回收 " + DeckChoiceLabel(state, id), [id])).ToArray(),
            kind: RuneRecycleSelectionKind);

        var nextZones = NormalizeZonesForSeats(state);
        nextZones[player] = own with { Base = RemoveFromZone(own.Base, selected), RuneDeck = own.RuneDeck.Append(selected).ToArray() };
        var nextCards = state.CardObjects.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        nextCards[selected] = nextCards[selected] with { IsFaceDown = false, IsExhausted = false };
        payload["targetObjectId"] = selected;
        var recycled = new GameEvent("CARDS_RECYCLED", $"{player} 回收 1 枚符文", new Dictionary<string, object?>
        {
            ["playerId"] = player,
            ["sourceObjectId"] = item.SourceObjectId,
            ["cardIds"] = new[] { selected },
            ["count"] = 1,
            ["sourceZone"] = spec.RecycleSourceZone,
            ["destinationZone"] = spec.RecycleDestinationZone
        });
        return result with { PlayerZones = nextZones, CardObjects = nextCards, Events =
            [new("BATTLEFIELD_TRIGGER_RESOLVED", $"{player} 征服战场并回收符文", payload),
                CaptureRecycleObservers(recycled, nextZones, nextCards)] };
    }
}
