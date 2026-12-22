using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    private static void ReturnFieldGroup(MatchState state, StackItemState item,
        Dictionary<string, PlayerZones> zones, Dictionary<string, CardObjectState> cards,
        List<GameEvent> events, IReadOnlyList<string> group, string displayName = "群体指示")
    {
        // All departures see the same attachments and observers, even if a host leaves first.
        foreach (var id in group)
        {
            if (!TryReturnTargetToHand(state.ObjectLocations, zones, cards, id, out var owner, out var equipment,
                    groupStart: state)) continue;
            events.Add(BuildReturnedToHandEvent(displayName, item, id, owner, equipment));
        }
    }

    private static StackResolutionResult ResolveLowMightGroupReturn(MatchState state, StackItemState item, int maximum)
    {
        var zones = NormalizeZonesForSeats(state); var cards = state.CardObjects.ToDictionary();
        var units = GetFieldUnitObjectIds(zones, cards)
            .Where(id => ResolveCurrentFieldUnitPower(state, cards[id]) <= maximum).ToArray();
        var events = new List<GameEvent>();
        ReturnFieldGroup(state, item, zones, cards, events, units);
        return NoopStackResolutionResult(state) with { PlayerZones = zones, CardObjects = cards,
            ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, zones), Events = events };
    }
}
