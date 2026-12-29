using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Riftbound.Api;
using Riftbound.CardCatalog;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class MatchWarmupTests
{
    [Fact]
    public async Task PrivateOpeningPaysForItsFirstUnitAndSurvivesFullViewValidation()
    {
        var state = await MatchSession.CreateWarmupStateAsync(await OfficialCardCatalog.LoadRuntimeAsync(), seed: 1, default);
        Assert.Equal(MatchStatuses.InProgress, state.Status);
        Assert.Equal(MatchPhases.Main, state.Phase);
        Assert.Equal(2, state.PlayerDecklists.Count);
        Assert.Equal(2, state.MulliganCompletedPlayerIds.Count);
        var play = Assert.Single(state.CardPlays.Resolved);
        var home = state.PlayerZones[play.PlayerId].Base;
        Assert.Contains(play.Source.ObjectId, home);
        Assert.Contains(CardObjectTags.UnitCard, state.CardObjects[play.Source.ObjectId].Tags);
        Assert.Equal(2, home.Count(id => state.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)
            && state.CardObjects[id].IsExhausted));
        Assert.Equal(0, state.RunePools[play.PlayerId].Mana);
        MatchWarmupService.WarmViews(state, default);
    }

    [Fact]
    public async Task OpeningWithoutATwoManaUnitStillWarmsViewsWithoutTappingRunes()
    {
        var state = await MatchSession.CreateWarmupStateAsync(await OfficialCardCatalog.LoadRuntimeAsync(), seed: 26860, default);
        Assert.Equal(MatchPhases.Main, state.Phase);
        Assert.Empty(state.CardPlays.Resolved);
        var player = state.ActivePlayerId;
        var zones = state.PlayerZones[player];
        Assert.DoesNotContain(zones.Hand.Select(id => state.CardObjects[id]), card =>
            card.ManaCost == 2 && card.Tags.Contains(CardObjectTags.UnitCard) && PrintedPowerCostRules.ForCard(card.CardNo!).Amount == 0);
        Assert.Equal(2, zones.Base.Count(id => state.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)
            && !state.CardObjects[id].IsExhausted));
        Assert.Equal(0, state.RunePools[player].Mana);
        MatchWarmupService.WarmViews(state, default);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartedHostStaysAvailableAndLeavesNoRoomsEvenWhenCatalogIsMissing(bool missing)
    {
        var log = new WarmupLog();
        var sessions = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var directory = new InMemoryPublicMatchDirectory();
        using var host = new HostBuilder().ConfigureServices(services =>
        {
            services.AddSingleton<IMatchSessionRegistry>(sessions);
            services.AddSingleton<IPublicMatchDirectory>(directory);
            services.AddHostedService(sp => new MatchWarmupService(sp.GetRequiredService<IHostApplicationLifetime>(),
                log, missing ? LoadMissingCatalog : OfficialCardCatalog.LoadRuntimeAsync));
        }).Build();

        await host.StartAsync();
        var service = host.Services.GetServices<IHostedService>().OfType<MatchWarmupService>().Single();
        await service.ExecuteTask!;
        Assert.False(host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested);
        Assert.Equal(new[] { LogLevel.Information, missing ? LogLevel.Warning : LogLevel.Information }, log.Levels);
        Assert.Equal(0, sessions.ActiveCount);
        Assert.Empty(sessions.LiveMatches());
        Assert.Empty(sessions.LobbySessions());
        Assert.Empty(await directory.ListOpenAsync(default));
        await host.StopAsync();

        static Task<OfficialCardCatalog> LoadMissingCatalog(CancellationToken token) =>
            OfficialCardCatalogLoader.LoadFromFileAsync(Path.Combine(AppContext.BaseDirectory, "missing-warmup-catalog.json"), token);
    }

    [Fact]
    public async Task StopBeforeApplicationStartedCancelsWithoutLoadingCatalog()
    {
        using var host = new HostBuilder().Build();
        var log = new WarmupLog();
        using var service = new MatchWarmupService(host.Services.GetRequiredService<IHostApplicationLifetime>(),
            log, OfficialCardCatalog.LoadRuntimeAsync);
        await service.StartAsync(default);
        await service.StopAsync(default);
        Assert.Empty(log.Levels);
    }

    private sealed class WarmupLog : ILogger<MatchWarmupService>
    {
        public List<LogLevel> Levels { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Levels.Add(level);
    }
}
