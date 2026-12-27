namespace Riftbound.Engine;

public sealed partial record MatchState
{
    // JSONB can reorder object keys. Give each command the same indexes after a live
    // commit, restore or replay. Zone lists retain draw, play and player-chosen order.
    internal MatchState InCommandOrder()
    {
        var cards = ById(CardObjects);
        var locations = ById(ObjectLocations);
        var zones = ById(PlayerZones);
        var seats = ById(Seats);
        var pools = ById(RunePools);
        if (ReferenceEquals(cards, CardObjects) && ReferenceEquals(locations, ObjectLocations)
            && ReferenceEquals(zones, PlayerZones) && ReferenceEquals(seats, Seats) && ReferenceEquals(pools, RunePools))
            return this;
        return this with { CardObjects = cards, ObjectLocations = locations, PlayerZones = zones, Seats = seats, RunePools = pools };
    }

    private static IReadOnlyDictionary<string, T> ById<T>(IReadOnlyDictionary<string, T> index)
    {
        // Most commands only update values. Keep the original references for the prompt cache.
        string? previous = null;
        foreach (var key in index.Keys)
        {
            if (string.CompareOrdinal(previous, key) > 0)
                return index.OrderBy(entry => entry.Key, StringComparer.Ordinal)
                    .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
            previous = key;
        }
        return index;
    }
}

public sealed partial record ResolutionResult
{
    internal ResolutionResult InCommandOrder()
    {
        if (!Accepted) return this;
        var ordered = State.InCommandOrder();
        return ReferenceEquals(State, ordered) ? this : this with
        {
            State = ordered,
            Snapshots = BuildSnapshots(ordered),
            Prompts = BuildPrompts(ordered)
        };
    }
}
