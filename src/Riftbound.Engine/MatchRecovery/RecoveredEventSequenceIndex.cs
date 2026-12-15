namespace Riftbound.Engine;

internal sealed class RecoveredEventSequenceIndex
{
    private readonly RecoveredEvent[] orderedEvents;

    public RecoveredEventSequenceIndex(IReadOnlyList<RecoveredEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        orderedEvents = events.OrderBy(gameEvent => gameEvent.Sequence).ToArray();
    }

    public IReadOnlyList<RecoveredEvent> OrderedEvents => orderedEvents;

    public ArraySegment<RecoveredEvent> Between(long sequenceExclusive, long sequenceInclusive)
    {
        if (sequenceInclusive <= sequenceExclusive)
            return new ArraySegment<RecoveredEvent>(orderedEvents, 0, 0);

        var start = UpperBound(sequenceExclusive);
        var end = UpperBound(sequenceInclusive);
        return new ArraySegment<RecoveredEvent>(orderedEvents, start, end - start);
    }

    private int UpperBound(long sequence)
    {
        var low = 0;
        var high = orderedEvents.Length;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (orderedEvents[middle].Sequence <= sequence)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }
}
