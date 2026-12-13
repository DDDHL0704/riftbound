using Microsoft.Extensions.Logging.Abstractions;
using Riftbound.Api;
using Riftbound.Api.Hubs;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class MatchClockTests
{
    [Theory]
    [InlineData(RankedFinishReasons.Timeout)]
    [InlineData(RankedFinishReasons.Idle)]
    [InlineData(RankedFinishReasons.Abandoned)]
    public async Task RankedDeadlineAwardsOneLossAndSettlesRatings(string reason)
    {
        var total = reason == RankedFinishReasons.Timeout ? 20 : 1800;
        var idle = reason == RankedFinishReasons.Idle ? 20 : 180;
        var fixture = await RankedFixture.OpenAsync(total, idle);
        var loser = fixture.Started.State.ActivePlayerId;
        var winner = fixture.Started.State.OpeningSecondActionPlayerId!;
        if (reason == RankedFinishReasons.Abandoned) fixture.Connections.Disconnect(loser);
        var limit = reason == RankedFinishReasons.Abandoned ? 120_000 : 20_000;

        fixture.Time.Advance(limit - 1);
        var rejection = await fixture.Session.SubmitAsync(winner, "early", new MulliganCommand([]), null, default);
        Assert.False(rejection.Accepted);
        await fixture.Service.CheckAsync(default);
        Assert.Equal(MatchStatuses.InProgress, fixture.Session.Status);
        var view = fixture.Service.ViewFor(fixture.Session)!;
        Assert.Equal(1000 * total, view.TotalRemainingMs[winner]);
        Assert.DoesNotContain(winner, view.IdleRemainingMs.Keys);
        if (reason == RankedFinishReasons.Abandoned)
        {
            Assert.Equal(fixture.Started.Snapshots[loser].Clock!.AsOfUtc, view.DisconnectedSinceUtc[loser]);
            Assert.Equal(1000 * total - (limit - 1), view.TotalRemainingMs[loser]);
        }

        fixture.Time.Advance(1);
        await fixture.Service.CheckAsync(default);
        await fixture.Service.CheckAsync(default);
        var saved = (await fixture.Results.GetMatchResultAsync(fixture.Session.RoomId, default))!;
        Assert.Equal(winner, saved.WinnerPlayerId);
        Assert.Equal(reason, saved.FinishReason);
        Assert.Equal(16, saved.Players.Single(player => player.PlayerId == winner).RatingChange!.Delta);
        Assert.Equal(-16, saved.Players.Single(player => player.PlayerId == loser).RatingChange!.Delta);
        Assert.Equal(reason, Assert.Single(await PlayerProfileEndpoints.GetPlayerMatchesAsync(
            winner, null, fixture.Results, default)).FinishReason);
        Assert.Equal(2, fixture.Clients.GroupClient.Ratings.Count);
        var terminal = fixture.Journal.Entries[^1];
        Assert.Equal(reason, Assert.Single(terminal.Events).Payload["reason"]);
        Assert.Equal(loser, Assert.Single(terminal.Events).Payload["loserPlayerId"]);
        Assert.Equal(MatchStatuses.Finished, fixture.Session.Status);
        Assert.Null(fixture.Service.ViewFor(fixture.Session));

        var frame = Frame(fixture.Journal, terminal.AuthoritativeState);
        Assert.Empty(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, fixture.Engine, default));
        var recovered = await fixture.RecoverAsync(frame);
        var replayedDecision = new TournamentGameLossDecision(1, loser, reason);
        var decisionId = $"timeout:{fixture.Session.RoomId}:{loser}:{reason}";
        foreach (var session in new[] { fixture.Session, recovered })
        {
            var duplicate = await fixture.Adjudication.ApplyGameLossAsync((IMatchTournamentAdjudicator)session, decisionId, replayedDecision, default);
            Assert.True(duplicate.IsDuplicate);
            Assert.Equal(winner, duplicate.State.WinnerPlayerId);
            Assert.Equal(reason, Assert.Single(duplicate.Events).Payload["reason"]);
        }
        Assert.Equal(2, fixture.Clients.GroupClient.Ratings.Count);
        Assert.Same(terminal, fixture.Journal.Entries[^1]);
    }

    [Fact]
    public async Task ReconnectBeforeGraceExpiresCancelsTheLossAndOtherTabsKeepThePlayerConnected()
    {
        var fixture = await RankedFixture.OpenAsync(idle: 300);
        fixture.Connections.EnterRoom("alice-tab-2", "alice", fixture.Session.RoomId);
        fixture.Connections.Disconnect("alice");
        Assert.Empty(fixture.Service.ViewFor(fixture.Session)!.DisconnectedSinceUtc);
        fixture.Connections.Disconnect("alice-tab-2");
        fixture.Time.Advance(119_999);
        fixture.Connections.EnterRoom("alice-new-tab", "alice", fixture.Session.RoomId);
        fixture.Time.Advance(2);
        await fixture.Service.CheckAsync(default);
        Assert.Empty(fixture.Service.ViewFor(fixture.Session)!.DisconnectedSinceUtc);
        Assert.Equal(MatchStatuses.InProgress, fixture.Session.Status);
        Assert.Null(await fixture.Results.GetMatchResultAsync(fixture.Session.RoomId, default));

        fixture.Connections.Disconnect("alice-new-tab");
        fixture.Time.Advance(120_000);
        fixture.Connections.EnterRoom("alice-late", "alice", fixture.Session.RoomId);
        await fixture.Service.CheckAsync(default);
        Assert.Equal("bob", (await fixture.Results.GetMatchResultAsync(fixture.Session.RoomId, default))!.WinnerPlayerId);
    }

    [Fact]
    public async Task BothPlayersPastDisconnectGraceCloseTheRoomWithoutRating()
    {
        var fixture = await RankedFixture.OpenAsync();
        fixture.Connections.Disconnect("alice");
        fixture.Time.Advance(1_000);
        fixture.Connections.Disconnect("bob");
        fixture.Time.Advance(119_000);
        await fixture.Service.CheckAsync(default);
        Assert.Equal(MatchStatuses.InProgress, fixture.Session.Status);
        fixture.Time.Advance(1_000);
        await fixture.Service.CheckAsync(default);
        await fixture.Service.CheckAsync(default);

        Assert.Null(await fixture.Registry.FindAsync(fixture.Session.RoomId, default));
        Assert.Null(await fixture.Results.GetMatchResultAsync(fixture.Session.RoomId, default));
        Assert.Empty(fixture.Clients.GroupClient.Ratings);
        Assert.Equal(RankedFinishReasons.BothDisconnected,
            Assert.Single(fixture.Clients.GroupClient.RoomClosedMessages).ReasonCode);
        Assert.All(new[] { "alice", "bob" }, player =>
            Assert.False(fixture.Connections.IsInRoom(player, fixture.Session.RoomId)));
    }

    [Fact]
    public async Task ColdRankedRoomRestartsTheWaitAndDisconnectGraceAndResumesTheSavedTotal()
    {
        var fixture = await RankedFixture.OpenAsync();
        var first = fixture.Started.State.ActivePlayerId;
        var second = fixture.Started.State.OpeningSecondActionPlayerId!;
        fixture.Time.Advance(58_000);
        var before = await ActAsync(fixture.Session, first, "mulligan", new MulliganCommand([]));
        var frame = Frame(fixture.Journal, before.State);

        fixture.Time.Advance(5_000_000);
        var registry = fixture.ColdRegistry(frame);
        var session = (MatchSession)await registry.GetOrCreateAsync(frame.RoomId, default);
        var connections = new PlayerConnections(fixture.Time);
        var restarted = fixture.NewClockService(registry, connections);
        var start = fixture.Time.GetUtcNow();
        var view = restarted.ViewFor(session)!;
        Assert.Equal(start, view.DisconnectedSinceUtc[first]);
        Assert.Equal(start, view.DisconnectedSinceUtc[second]);
        Assert.Equal(180_000, view.IdleRemainingMs[second]);
        Assert.Equal(1_742_000, view.TotalRemainingMs[first]);
        Assert.Equal(1_800_000, view.TotalRemainingMs[second]);

        connections.EnterRoom(second, second, session.RoomId);
        fixture.Time.Advance(119_999);
        await restarted.CheckAsync(default);
        Assert.Equal(MatchStatuses.InProgress, session.Status);
        Assert.Equal(1_680_001, restarted.ViewFor(session)!.TotalRemainingMs[second]);
        fixture.Time.Advance(1);
        await restarted.CheckAsync(default);
        Assert.Equal(second, (await fixture.Results.GetMatchResultAsync(session.RoomId, default))!.WinnerPlayerId);
    }

    [Fact]
    public async Task RankedIdleWaitResetsForTheActorAndIgnoresDuplicateCommands()
    {
        var fixture = await RankedFixture.OpenAsync();
        var first = fixture.Started.State.ActivePlayerId;
        var second = fixture.Started.State.OpeningSecondActionPlayerId!;
        fixture.Time.Advance(10_000);
        await ActAsync(fixture.Session, first, "first", new MulliganCommand([]));
        fixture.Time.Advance(5_000);
        var duplicate = await ActAsync(fixture.Session, first, "first", new MulliganCommand([]));
        Assert.True(duplicate.IsDuplicate);
        var whileWaiting = fixture.Service.ViewFor(fixture.Session)!;
        Assert.Equal(175_000, whileWaiting.IdleRemainingMs[second]);
        Assert.DoesNotContain(first, whileWaiting.IdleRemainingMs.Keys);

        await ActAsync(fixture.Session, second, "second", new MulliganCommand([]));
        var after = fixture.Service.ViewFor(fixture.Session)!;
        Assert.Equal(180_000, after.IdleRemainingMs[first]);
        Assert.Equal(1_790_000, after.TotalRemainingMs[first]);
        Assert.Equal(1_795_000, after.TotalRemainingMs[second]);
    }

    [Fact]
    public async Task WorkerIgnoresNonRankedRooms()
    {
        var fixture = await RankedFixture.OpenAsync(ranked: false);
        fixture.Connections.Disconnect("alice");
        fixture.Connections.Disconnect("bob");
        fixture.Time.Advance(5_000_000);
        await fixture.Service.CheckAsync(default);
        Assert.Equal(MatchStatuses.InProgress, fixture.Session.Status);
        Assert.Null(fixture.Service.ViewFor(fixture.Session));
        Assert.Empty(fixture.Clients.GroupClient.RoomClosedMessages);
        Assert.Empty(fixture.Clients.GroupClient.Ratings);
    }

    private sealed class RankedFixture
    {
        private readonly RankedClockLimits limits;
        public TestClock Time { get; } = new();
        public CoreRuleEngine Engine { get; } = new();
        public Journal Journal { get; } = new();
        public InMemoryMatchResultStore Results { get; } = new();
        public GameHubJoinTests.RecordingHubClients Clients { get; } = new();
        public PlayerConnections Connections { get; }
        public InMemoryMatchSessionRegistry Registry { get; }
        public MatchTournamentAdjudicationService Adjudication { get; }
        public RankedMatchClock Service { get; }
        public MatchSession Session { get; private set; } = null!;
        public ResolutionResult Started { get; private set; } = null!;

        private RankedFixture(int total, int idle)
        {
            limits = new(TimeSpan.FromSeconds(total), TimeSpan.FromSeconds(idle), TimeSpan.FromSeconds(120));
            Connections = new(Time);
            Registry = new(Engine, Journal, NoopMatchRecoveryStore.Instance, NoopMatchPlayerStore.Instance,
                MatchSessionOptions.Default, timeProvider: Time);
            Adjudication = new(Results, Time, result => GameHub.PublishRankedResultAsync(Clients, null, result));
            Service = NewClockService(Registry, Connections);
        }

        public static async Task<RankedFixture> OpenAsync(int total = 1800, int idle = 180, bool ranked = true)
        {
            var fixture = new RankedFixture(total, idle);
            var options = ranked ? MatchSessionOptions.ForRanked("alice", "bob") : MatchSessionOptions.Default;
            fixture.Session = (MatchSession)await fixture.Registry.GetOrCreateAsync("CLOCK-RANKED", options, default);
            foreach (var player in new[] { "alice", "bob" })
                fixture.Connections.EnterRoom(player, player, fixture.Session.RoomId);
            var opening = await MatchClockTests.OpenAsync(fixture.Engine, fixture.Time, fixture.Journal, fixture.Session,
                options.DeckFormat);
            fixture.Started = opening.Started;
            fixture.Service.ViewFor(fixture.Session);
            return fixture;
        }

        public InMemoryMatchSessionRegistry ColdRegistry(MatchRecoveryFrame frame) =>
            new(Engine, Journal, new RecoveryStore(frame), NoopMatchPlayerStore.Instance, MatchSessionOptions.Default,
                timeProvider: Time);

        public async Task<IMatchSession> RecoverAsync(MatchRecoveryFrame frame) =>
            await ColdRegistry(frame).GetOrCreateAsync(frame.RoomId, default);

        public RankedMatchClock NewClockService(InMemoryMatchSessionRegistry registry, PlayerConnections connections) =>
            new(registry, connections, Time, limits, Adjudication, Clients, NullLogger<RankedMatchClock>.Instance);
    }
}
