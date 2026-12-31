using System.Text.Json;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.StandbyDefendObserverTests.Driver;

namespace Riftbound.ConformanceTests;

// These recovery cases inspect a position only. Tests that continue playing or
// verify the original command log still build their own driver and journal.
internal sealed class InsightRecoveryPositions(Func<Task<Driver>> start, Func<Driver, Task> order)
{
    private readonly Lazy<Task<(Position Queued, Position Stacked)>> positions = new(async () =>
    {
        var driver = await start();
        var queued = Freeze(driver.State);
        await order(driver);
        return (queued, Freeze(driver.State));
    });

    // Keep only immutable strings. Each row gets fresh collections, including
    // the nested objects it may change while testing a malformed projection.
    private sealed record Position(string Json, string Hash);

    private static Position Freeze(MatchState state) =>
        new(JsonSerializer.Serialize(state, JsonSerializerOptions.Web), MatchStateHasher.Hash(state));

    internal async Task<MatchState> Read(bool ordered)
    {
        var (queued, stacked) = await positions.Value;
        var position = ordered ? stacked : queued;
        var state = JsonSerializer.Deserialize<MatchState>(position.Json, JsonSerializerOptions.Web)!;
        Assert.Equal(position.Hash, MatchStateHasher.Hash(state));
        return state;
    }
}
