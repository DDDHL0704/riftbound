using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class RecoveredEventSequenceIndexTests
{
    [Fact]
    public void CommandRangesMatchFilteringAnUnorderedJournalIncludingDuplicateSequences()
    {
        var events = new[]
        {
            Event(4, 0),
            Event(2, 1),
            Event(1, 0),
            Event(2, 0),
            Event(3, 0)
        };
        var index = new RecoveredEventSequenceIndex(events);

        foreach (var (start, end) in new[] { (0L, 0L), (0L, 2L), (1L, 3L), (2L, 4L), (4L, 2L) })
        {
            var expected = events.Where(gameEvent => gameEvent.Sequence > start && gameEvent.Sequence <= end)
                .OrderBy(gameEvent => gameEvent.Sequence).ToArray();
            var actual = index.Between(start, end);

            Assert.Equal(expected.Select(Identity), actual.Select(Identity));
            Assert.Equal(expected.Length, actual.Count);
        }
    }

    private static (long Sequence, long Tick, int Order) Identity(RecoveredEvent gameEvent) =>
        (gameEvent.Sequence, gameEvent.Tick, gameEvent.Order);

    private static RecoveredEvent Event(long sequence, int order) =>
        new(sequence, 1, order, new GameEvent("TEST", "", new Dictionary<string, object?>()));
}
