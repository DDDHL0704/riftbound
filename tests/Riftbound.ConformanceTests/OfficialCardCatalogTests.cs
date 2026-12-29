using Riftbound.CardCatalog;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class OfficialCardCatalogTests
{
    [Fact]
    public async Task MissingCatalogIsRetriedAndTheFirstSuccessfulReadIsShared()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "cards.json");
            var snapshot = new OfficialCardCatalog.Snapshot(() => OfficialCardCatalogLoader.LoadFromFileAsync(path));
            await Assert.ThrowsAsync<FileNotFoundException>(() => snapshot.WaitAsync(default));
            File.Copy(OfficialCardCatalog.DefaultCatalogPath(), path);
            var catalog = await snapshot.WaitAsync(default);
            Assert.NotEmpty(catalog.Cards);
            File.Delete(path);
            Assert.Same(catalog, await snapshot.WaitAsync(default));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task SharedSpecsPreserveBasePrintScopeAndTheRegisteredSpellTriggerEffect()
    {
        var original = await OfficialCardCatalog.LoadDefaultAsync();
        var runtime = await OfficialCardCatalog.LoadRuntimeAsync();
        Assert.Equal(original.Cards.Select(c => c.CardNo).Order(StringComparer.Ordinal),
            RuntimeCardBehaviorSpecs.DefaultEntries.Select(spec => spec.CardNo));
        var entries = RuntimeCardBehaviorSpecs.Entries;
        Assert.Equal(runtime.Cards.Count, entries.Count);
        var originalNos = original.Cards.Select(c => c.CardNo).ToHashSet(StringComparer.Ordinal);
        foreach (var spec in entries.Where(spec => spec.Triggers.Count > 0))
        {
            Assert.True(UnitTriggerPaymentSpecRules.TryGetTrigger(spec.CardNo, _ => true, out var trigger));
            Assert.Same(spec.Triggers[0], trigger);
            var included = originalNos.Contains(spec.CardNo);
            Assert.Equal(included, HandDiscardTriggerSpecRules.TryGetTrigger(spec.CardNo, _ => true, out _));
            Assert.Equal(included, SpellPlayedTriggerSpecRules.TryGetTrigger(spec.CardNo, _ => true, out _));
        }

        var spells = CardBehaviorRegistry.GetAll().Where(b => !string.IsNullOrWhiteSpace(b.UnitHighCostSpellPowerModifierEffectKind)).ToArray();
        Assert.NotEmpty(spells);
        foreach (var behavior in spells)
        {
            Assert.True(SpellPlayedTriggerSpecRules.TryGetTrigger(behavior.CardNo,
                SpellPlayedTriggerSpecRules.IsUnitHighCostSpellPowerModifierTrigger, out var trigger));
            Assert.Equal(behavior.UnitHighCostSpellPowerModifierEffectKind, trigger.EffectKind);
        }
    }

    [Fact]
    public async Task FirstRuntimeWaiterCannotBlockDeliveryToTheSecond()
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        // Like the real loader, this task can run continuations inline. Register
        // the cancellable warmup first, then the rule table waiting under its lock.
        var load = new TaskCompletionSource<OfficialCardCatalog>();
        var snapshot = new OfficialCardCatalog.Snapshot(() => load.Task);
        using var shutdown = new CancellationTokenSource();
        using var received = new ManualResetEventSlim();

        async Task Warmup()
        {
            var result = await snapshot.WaitAsync(shutdown.Token);
            Assert.Same(catalog, result);
            Assert.True(received.Wait(TimeSpan.FromSeconds(10)), "Warmup blocked delivery to the rule table.");
        }

        async Task ReadRuleTable()
        {
            var result = await snapshot.WaitAsync(default);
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
