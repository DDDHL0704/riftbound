using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    private static void ReturnFieldUnitGroup(MatchState state, StackItemState item,
        Dictionary<string, PlayerZones> zones, Dictionary<string, CardObjectState> cards,
        List<GameEvent> events, IReadOnlyList<string> units)
    {
        // Eligibility was determined once, before any unit or continuous source
        // leaves. No spellshield or target selection applies to this group.
        foreach (var id in units)
        {
            if (!TryReturnTargetToHand(state.ObjectLocations, zones, cards, id, out var owner, out var equipment)) continue;
            events.Add(BuildReturnedToHandEvent("群体指示让单位返回其所属手牌", item, id, owner, equipment));
        }
    }

    private static StackResolutionResult ResolveLowMightGroupReturn(MatchState state, StackItemState item, int maximum)
    {
        var zones = NormalizeZonesForSeats(state); var cards = state.CardObjects.ToDictionary();
        var units = GetFieldUnitObjectIds(zones, cards)
            .Where(id => ResolveCurrentFieldUnitPower(state, cards[id]) <= maximum).ToArray();
        var events = new List<GameEvent>();
        ReturnFieldUnitGroup(state, item, zones, cards, events, units);
        return NoopStackResolutionResult(state) with { PlayerZones = zones, CardObjects = cards,
            ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, zones), Events = events };
    }
}
