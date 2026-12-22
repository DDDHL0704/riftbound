using Riftbound.CardCatalog;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class OfficialCardCatalogTests
{
    [Fact]
    public async Task FirstRuntimeWaiterCannotBlockDeliveryToTheSecond()
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        // Like the real loader, this task can run continuations inline. Register
        // the cancellable warmup first, then the rule table waiting under its lock.
        var load = new TaskCompletionSource<OfficialCardCatalog>();
        var snapshot = new Lazy<Task<OfficialCardCatalog>>(() => load.Task);
        using var shutdown = new CancellationTokenSource();
        using var received = new ManualResetEventSlim();

        async Task Warmup()
        {
            var result = await OfficialCardCatalog.WaitForRuntimeAsync(snapshot, shutdown.Token);
            Assert.Same(catalog, result);
            Assert.True(received.Wait(TimeSpan.FromSeconds(10)), "Warmup blocked delivery to the rule table.");
        }

        async Task ReadRuleTable()
        {
            var result = await OfficialCardCatalog.WaitForRuntimeAsync(snapshot, default);
            Assert.Same(catalog, result);
            received.Set();
        }

        // Run without the test framework's synchronization context.
        await Task.Run(async () =>
        {
            var warmup = Warmup();
            var table = ReadRuleTable();
            load.SetResult(catalog);
            await Task.WhenAll(warmup, table);
        }).WaitAsync(TimeSpan.FromSeconds(30));
    }
}
