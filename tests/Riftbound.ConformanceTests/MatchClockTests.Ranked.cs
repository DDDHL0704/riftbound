using System.Data.Common;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using Riftbound.Api;
using Riftbound.Api.Hubs;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class MatchClockTests
{
    [Theory]
    [InlineData(MatchModes.Quick)]
    [InlineData(MatchModes.Ranked)]
    public async Task UnstartedPairExpiresAtThreeMinutesWithoutAResult(string mode)
    {
        var time = new TestClock();
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), new Journal(),
            NoopMatchRecoveryStore.Instance, NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, timeProvider: time);
        var results = new InMemoryMatchResultStore();
        var clients = new GameHubJoinTests.RecordingHubClients();
        using var service = new RankedMatchClock(registry, new PlayerConnections(time), time,
            new(TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(2)),
            new MatchTournamentAdjudicationService(results, time), clients, NullLogger<RankedMatchClock>.Instance);
        const string room = "WAIT-FOR-READY";
        var pair = mode == MatchModes.Quick
            ? await registry.CreateQuickPairAsync(room, "alice", "bob", null, default)
            : await registry.CreatePairAsync(room, MatchSessionOptions.ForRanked("alice", "bob"), "alice", "bob", default);
        Assert.Equal(time.GetUtcNow().AddMinutes(3), service.ReadyDeadlineFor(pair.Session));
        time.AdvanceTicks(TimeSpan.FromMinutes(3).Ticks - 1);
        await service.CheckAsync(default);
        Assert.True(pair.Session.IsUnfinished);
        time.AdvanceTicks(1);
        using (await registry.RoomOperations.BeginAsync(default, room))
        {
            await service.CheckAsync(default);
            Assert.True(pair.Session.IsUnfinished);
        }
        await service.CheckAsync(default);
        await service.CheckAsync(default);
        Assert.False(pair.Session.IsUnfinished);
        Assert.Empty(registry.LiveMatchmakingClocks());
        Assert.Equal("MATCHMAKING_READY_TIMEOUT", Assert.Single(clients.GroupClient.RoomClosedMessages).ReasonCode);
        Assert.Null(await results.GetMatchResultAsync(room, default));
    }

    [Fact]
    public async Task ReadyTimeoutTargetsEveryPlayerConnectionEvenDuringGroupEntry()
    {
        var fixture = new RankedFixture();
        const string room = "READY-NOTICE";
        await fixture.Registry.CreateQuickPairAsync(room, "alice", "bob", null, default);
        var connections = fixture.Connections;
        connections.EnterRoom("alice-tab", "alice", room);
        connections.Register("alice-phone", "alice");
        // Reconnect has registered the seat, but AddToGroupAsync has not completed.
        Assert.True(connections.TryEnterRoom("alice-phone", "alice", room));
        connections.Register("bob-lobby", "bob");
        var direct = new GameHubJoinTests.RecordingGameClient();
        var recipients = new List<string>();
        var clients = new GameHubJoinTests.RecordingHubClients(routeConnections: ids =>
        {
            recipients.AddRange(ids);
            return direct;
        });
        using var service = fixture.NewClockService(fixture.Registry, connections, clients: clients);
        fixture.Time.Advance(180_000);
        await service.CheckAsync(default);

        Assert.Equal(new[] { "alice-phone", "alice-tab", "bob-lobby" }, recipients.Order(StringComparer.Ordinal));
        Assert.Equal(recipients, Assert.Single(clients.GroupExclusions));
        var notice = Assert.Single(direct.RoomClosedMessages);
        Assert.Equal("准备时间已到，仍有玩家未准备。房间已关闭，不计胜负，不影响排位分。", notice.Reason);
        Assert.Equal(notice, Assert.Single(clients.GroupClient.RoomClosedMessages));
        Assert.Empty(connections.ConnectionIdsInRoom(room));
    }

    [Fact]
    public async Task ReadinessDeadlineUsesSnapshotCapturedBeforeKickoff()
    {
        var fixture = new RankedFixture();
        var pair = await fixture.Registry.CreatePairAsync("READY-CAPTURE",
            MatchSessionOptions.ForRanked("alice", "bob"), "alice", "bob", default);
        var session = Assert.IsType<MatchSession>(pair.Session);
        var preparing = session.SnapshotForRankedClock("alice").Snapshot;
        await OpenAsync(fixture.Engine, fixture.Time, fixture.Journal, session, OfficialDeckFormat.ChinaStandard20260724);

        Assert.Equal(session.CreatedAtUtc.AddMinutes(3), fixture.Service.ReadyDeadlineFor(session, preparing));
        Assert.Null(fixture.Service.ReadyDeadlineFor(session, session.SnapshotFor("alice")));
    }

    [Fact]
    public async Task RankedDoubleSeatCreationIsPublishedToClockRegistry()
    {
        var time = new TestClock();
        var engine = new CoreRuleEngine();
        var journal = new Journal();
        var registry = new InMemoryMatchSessionRegistry(engine, journal,
            NoopMatchRecoveryStore.Instance, NoopMatchPlayerStore.Instance,
            MatchSessionOptions.Default, timeProvider: time);

        var paired = await registry.CreatePairAsync("RANKED-PAIR-INDEX",
            MatchSessionOptions.ForRanked("alice", "bob"), "alice", "bob", default);
        var session = Assert.IsType<MatchSession>(paired.Session);
        await MatchClockTests.OpenAsync(engine, time, journal, session,
            OfficialDeckFormat.ChinaStandard20260724);

        Assert.Same(session, Assert.Single(registry.LiveMatchmakingClocks()));
    }

    [Fact]
    public void LeavingRoomChecksExpectedRoomAndUpdatesRankedClockPresence()
    {
        var time = new TestClock();
        var connections = new PlayerConnections(time);
        connections.Register("alice-tab", "alice");
        Assert.True(connections.TryEnterRoom("alice-tab", "alice", "CLOCK-ROOM"));
        var watched = connections.WatchRoom("CLOCK-ROOM", ["alice", "bob"], TimeSpan.FromMinutes(2),
            consumeChange: true);
        Assert.DoesNotContain("alice", watched.Absent.Keys);

        Assert.False(connections.LeaveRoom("alice-tab", "OTHER-ROOM"));
        var unchanged = connections.WatchRoom("CLOCK-ROOM", ["alice", "bob"], TimeSpan.FromMinutes(2),
            consumeChange: true);
        Assert.DoesNotContain("alice", unchanged.Absent.Keys);
        Assert.False(unchanged.Changed);

        Assert.True(connections.LeaveRoom("alice-tab", "CLOCK-ROOM"));
        var departed = connections.WatchRoom("CLOCK-ROOM", ["alice", "bob"], TimeSpan.FromMinutes(2),
            consumeChange: true);
        Assert.Contains("alice", departed.Absent.Keys);
        Assert.True(departed.Changed);
    }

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
        if (reason == RankedFinishReasons.Abandoned)
        {
            fixture.Connections.Disconnect(loser);
            await fixture.Service.CheckAsync(default);
        }
        var limit = reason == RankedFinishReasons.Abandoned ? 120_000 : 20_000;

        fixture.Time.Advance(limit - 1);
        var rejection = await fixture.Session.SubmitAsync(winner, "early", new MulliganCommand([]), null, default);
        Assert.False(rejection.Accepted);
        Assert.False(fixture.Service.NeedsCheck(fixture.Session));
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
        Assert.True(fixture.Service.NeedsCheck(fixture.Session));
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

        var summary = Assert.Single(terminal.AuthoritativeState.GameSummaries!);
        Assert.Equal(1, summary.GameNumber);
        Assert.Equal(fixture.Started.State.TurnNumber, summary.TurnCount);
        Assert.Equal(fixture.Session.Players.Order(), summary.Players.Keys.Order());
        foreach (var player in fixture.Session.Players)
            Assert.Equal(fixture.Started.State.CurrentGameStats?.GetValueOrDefault(player) ?? new(0, 0, 0, 0),
                summary.Players[player]);
        var summaryHash = MatchStateHasher.HashValue(terminal.AuthoritativeState.GameSummaries);
        Assert.All(terminal.Snapshots.Values, snapshot =>
            Assert.Equal(summaryHash, MatchStateHasher.HashValue(snapshot.GameSummaries)));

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
            Assert.Equal(summaryHash, MatchStateHasher.HashValue(duplicate.State.GameSummaries));
            foreach (var player in session.Players)
                Assert.Equal(summaryHash, MatchStateHasher.HashValue(session.SnapshotFor(player).GameSummaries));
        }
        Assert.Equal(2, fixture.Clients.GroupClient.Ratings.Count);
        Assert.Same(terminal, fixture.Journal.Entries[^1]);
    }

    [Fact]
    public async Task WorkerSchedulesPresenceChangesAndSkipsStableRankedRooms()
    {
        var fixture = await RankedFixture.OpenAsync();
        var roomId = fixture.Session.RoomId;
        Assert.False(fixture.Service.NeedsCheck(fixture.Session));

        fixture.Connections.Disconnect("alice");
        Assert.True(fixture.Service.NeedsCheck(fixture.Session));
        await fixture.Service.CheckAsync(default);
        Assert.False(fixture.Service.NeedsCheck(fixture.Session));
        Assert.Equal(2, fixture.Clients.GroupClient.Snapshots.Count);
        Assert.All(fixture.Clients.GroupClient.Snapshots, message =>
            Assert.Contains("alice", Assert.IsType<SnapshotDto>(message.Payload).RankedClock!.DisconnectedSinceUtc.Keys));

        fixture.Connections.EnterRoom("alice-new-tab", "alice", roomId);
        Assert.True(fixture.Service.NeedsCheck(fixture.Session));
        await fixture.Service.CheckAsync(default);
        Assert.False(fixture.Service.NeedsCheck(fixture.Session));
        Assert.Equal(4, fixture.Clients.GroupClient.Snapshots.Count);
        Assert.All(fixture.Clients.GroupClient.Snapshots.Skip(2), message =>
            Assert.Empty(Assert.IsType<SnapshotDto>(message.Payload).RankedClock!.DisconnectedSinceUtc));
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
        fixture.Connections.Disconnect("bob");
        fixture.Time.Advance(119_999);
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EarlierDisconnectDeadlineWinsWhetherBothExpireInOneCheck(bool sameCheck)
    {
        var fixture = await RankedFixture.OpenAsync(idle: 300);
        fixture.Connections.Disconnect("alice");
        fixture.Time.Advance(30_000);
        fixture.Connections.Disconnect("bob");
        fixture.Time.Advance(sameCheck ? 120_000 : 90_000);

        await fixture.Service.CheckAsync(default);

        var result = (await fixture.Results.GetMatchResultAsync(fixture.Session.RoomId, default))!;
        Assert.Equal("bob", result.WinnerPlayerId);
        Assert.Equal(RankedFinishReasons.Abandoned, result.FinishReason);
        Assert.Empty(fixture.Clients.GroupClient.RoomClosedMessages);
    }

    [Fact]
    public async Task FirstDisconnectLossStillAppliesWhenTheOtherPlayerDropsAtTheDeadline()
    {
        var fixture = await RankedFixture.OpenAsync(idle: 300);
        fixture.Connections.Disconnect("alice");
        fixture.Time.Advance((long)TimeSpan.FromMinutes(2).TotalMilliseconds);
        fixture.Connections.Disconnect("bob");

        await fixture.Service.CheckAsync(default);

        var result = (await fixture.Results.GetMatchResultAsync(fixture.Session.RoomId, default))!;
        Assert.Equal("bob", result.WinnerPlayerId);
        Assert.Equal(RankedFinishReasons.Abandoned, result.FinishReason);
        Assert.Equal(RankedFinishReasons.Abandoned,
            Assert.Single(fixture.Journal.Entries[^1].Events).Payload["reason"]);
        Assert.Empty(fixture.Clients.GroupClient.RoomClosedMessages);
    }

    [Theory]
    [InlineData(0, 0, null)]
    [InlineData(10_000, 0, RankedFinishReasons.Timeout)]
    [InlineData(-10_000, 0, RankedFinishReasons.Abandoned)]
    [InlineData(2_000, 700, RankedFinishReasons.Timeout)]
    [InlineData(2_000, 4_300, RankedFinishReasons.Timeout)]
    [InlineData(-2_000, 700, RankedFinishReasons.Abandoned)]
    [InlineData(-2_000, 4_300, RankedFinishReasons.Abandoned)]
    public async Task ActionAndDisconnectDeadlinesCompareByTimeAndVoidAnExactTie(
        int disconnectOffsetTicks, int checkOffsetTicks, string? expectedReason)
    {
        var fixture = await RankedFixture.OpenWithDisconnectOffsetAsync(disconnectOffsetTicks);
        var store = new RankedRoomsStore(fixture.Session.RoomId);
        var service = fixture.NewClockService(fixture.Registry, fixture.Connections, store);
        var actor = fixture.Session.ReadRankedClock()!.Clock.RunningPlayerIds.Single();
        var disconnectedPlayer = fixture.Session.Players.Single(player => player != actor);
        fixture.Time.Advance(120_000);
        fixture.Time.AdvanceTicks(checkOffsetTicks);

        await service.CheckAsync(default);
        await service.CheckAsync(default);

        if (expectedReason is null)
        {
            Assert.Null(await fixture.Results.GetMatchResultAsync(fixture.Session.RoomId, default));
            Assert.Equal(RankedFinishReasons.SimultaneousDeadline,
                Assert.Single(fixture.Clients.GroupClient.RoomClosedMessages).ReasonCode);
            Assert.Equal(RankedFinishReasons.SimultaneousDeadline, store.VoidReason);
            Assert.Empty(fixture.Clients.GroupClient.Ratings);
        }
        else
        {
            var result = (await fixture.Results.GetMatchResultAsync(fixture.Session.RoomId, default))!;
            Assert.Equal(expectedReason, result.FinishReason);
            Assert.Equal(expectedReason == RankedFinishReasons.Timeout ? disconnectedPlayer : actor,
                result.WinnerPlayerId);
            Assert.Equal(2, fixture.Clients.GroupClient.Ratings.Count);
            Assert.Null(store.VoidReason);
            Assert.Empty(fixture.Clients.GroupClient.RoomClosedMessages);
        }
    }

    [Fact]
    public async Task ColdRankedRoomKeepsFractionalActionTimeAcrossCommands()
    {
        var fixture = await RankedFixture.OpenAsync(total: 1);
        var first = fixture.Started.State.ActivePlayerId;
        var second = fixture.Started.State.OpeningSecondActionPlayerId!;
        fixture.Time.AdvanceTicks(4_000);
        var before = await ActAsync(fixture.Session, first, "mulligan", new MulliganCommand([]));
        var frame = Frame(fixture.Journal, before.State);

        fixture.Time.Advance(500);
        var registry = fixture.ColdRegistry(frame);
        var session = Assert.IsType<MatchSession>(await registry.GetOrCreateAsync(frame.RoomId, default));
        Assert.Equal(4_000, session.ReadRankedClock()!.PlayerElapsedTicks[first]);
        await ActAsync(session, second, "mulligan-second", new MulliganCommand([]));

        var connections = new PlayerConnections(fixture.Time);
        foreach (var player in session.Players)
            connections.EnterRoom(player, player, session.RoomId);
        var restarted = fixture.NewClockService(registry, connections);
        fixture.Time.AdvanceTicks(TimeSpan.TicksPerSecond - 4_001);
        Assert.Equal(1, restarted.ViewFor(session)!.TotalRemainingMs[first]);
        await restarted.CheckAsync(default);
        Assert.Equal(MatchStatuses.InProgress, session.Status);

        fixture.Time.AdvanceTicks(1);
        await restarted.CheckAsync(default);
        var result = (await fixture.Results.GetMatchResultAsync(session.RoomId, default))!;
        Assert.Equal(second, result.WinnerPlayerId);
        Assert.Equal(RankedFinishReasons.Timeout, result.FinishReason);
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
    public async Task StartupLoadsAnUnfinishedRankedRoomAndVoidsItWhenBothPlayersStayAway()
    {
        var fixture = await RankedFixture.OpenAsync();
        var frame = Frame(fixture.Journal, fixture.Started.State);
        fixture.Time.Advance((long)TimeSpan.FromDays(1).TotalMilliseconds);
        var registry = fixture.ColdRegistry(frame);
        var connections = new PlayerConnections(fixture.Time);
        var store = new RankedRoomsStore(frame.RoomId);
        var restarted = fixture.NewClockService(registry, connections, store);
        fixture.Time.ReadStepTicks = 1;

        Assert.Null(await registry.FindAsync(frame.RoomId, default));
        await restarted.InitializeAsync(default);
        Assert.NotNull(await registry.FindAsync(frame.RoomId, default));
        var disconnected = restarted.ViewFor((await registry.FindAsync(frame.RoomId, default))!)!.DisconnectedSinceUtc;
        Assert.Equal(disconnected["alice"], disconnected["bob"]);
        fixture.Time.Advance(119_999);
        await restarted.CheckAsync(default);
        Assert.NotNull(await registry.FindAsync(frame.RoomId, default));
        fixture.Time.Advance(1);
        await restarted.CheckAsync(default);

        Assert.Null(await registry.FindAsync(frame.RoomId, default));
        Assert.Null(await fixture.Results.GetMatchResultAsync(frame.RoomId, default));
        Assert.Equal(RankedFinishReasons.BothDisconnected,
            Assert.Single(fixture.Clients.GroupClient.RoomClosedMessages).ReasonCode);
        Assert.Equal(RankedFinishReasons.BothDisconnected, store.VoidReason);
    }

    [Fact]
    public void StartupRoomWatchKeepsAnExistingDisconnectionAndSkipsAnOnlineSeat()
    {
        var time = new TestClock();
        var connections = new PlayerConnections(time);
        const string room = "RECOVERING-RANKED";
        string[] players = ["alice", "bob"];
        var grace = TimeSpan.FromMinutes(2);
        var startup = new PlayerConnections.Disconnection(time.GetUtcNow(), time.GetTimestamp());
        connections.EnterRoom("alice-tab", "alice", room);
        connections.EnterRoom("bob-tab", "bob", room);
        connections.WatchRoom(room, players, grace);
        time.Advance(30_000);
        connections.Disconnect("alice-tab");
        var actual = connections.WatchRoom(room, players, grace, consumeChange: true).Absent["alice"];

        var recovered = connections.WatchRoom(room, players, grace, initialDisconnection: startup);

        Assert.Equal(time.GetUtcNow(), actual.SinceUtc);
        Assert.Equal(actual, Assert.Single(recovered.Absent).Value);
        Assert.Equal("alice", Assert.Single(recovered.Absent).Key);
        Assert.False(recovered.Changed);
    }

    [Fact]
    public async Task StartupQueryFailureDoesNotBlockInMemoryRankedDeadlineChecks()
    {
        var fixture = await RankedFixture.OpenAsync(total: 1800, idle: 20);
        var store = new RankedRoomsStore("unused", failListOnce: true);
        var service = fixture.NewClockService(fixture.Registry, fixture.Connections, store);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.InitializeAsync(default));
        fixture.Time.Advance(20_000);
        await service.CheckAsync(default);

        var result = (await fixture.Results.GetMatchResultAsync(fixture.Session.RoomId, default))!;
        Assert.Equal(RankedFinishReasons.Idle, result.FinishReason);
        Assert.Equal(1, store.ListCalls);
    }

    [Fact]
    public async Task StartupRetriesOnlyTheRankedRoomWithATransientDatabaseFailure()
    {
        var first = await RankedFixture.OpenAsync();
        var second = await RankedFixture.OpenAsync(roomId: "SECOND-RANKED");
        var firstFrame = Frame(first.Journal, first.Started.State);
        var secondFrame = Frame(second.Journal, second.Started.State);
        var recovery = new RetryOnceRankedRoomRecoveryStore(firstFrame, secondFrame, () => first.Time.Advance(30_000));
        var store = new RankedRoomsStore([firstFrame.RoomId, secondFrame.RoomId]);
        var registry = new InMemoryMatchSessionRegistry(first.Engine, first.Journal, recovery,
            NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, timeProvider: first.Time);
        var restarted = first.NewClockService(registry, new PlayerConnections(first.Time), store);
        var startupTime = first.Time.GetUtcNow();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await restarted.InitializeAsync(timeout.Token);
        await restarted.InitializeAsync(timeout.Token);

        Assert.Equal(1, store.ListCalls);
        Assert.Equal(new[] { firstFrame.RoomId, secondFrame.RoomId, firstFrame.RoomId }, recovery.Loads);
        foreach (var room in registry.LiveMatchmakingClocks())
        {
            var clock = restarted.ViewFor(room)!;
            Assert.Equal(2, clock.DisconnectedSinceUtc.Count);
            Assert.All(clock.DisconnectedSinceUtc.Values, since => Assert.Equal(startupTime, since));
        }
        Assert.Equal(2, registry.LiveMatchmakingClocks().Count());
    }

    [Fact]
    public async Task BrokenSavedRankedRoomIsLoggedOnceAndSkippedAfterTheStartupScan()
    {
        var clock = new TestClock();
        var engine = new CoreRuleEngine();
        var recovery = new ThrowingRecoveryStore();
        var registry = new InMemoryMatchSessionRegistry(engine, NoopMatchJournal.Instance, recovery,
            NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, timeProvider: clock);
        var connections = new PlayerConnections(clock);
        var logger = new RecordingRankedClockLogger();
        var store = new RankedRoomsStore("BROKEN-RANKED-ROOM");
        var clients = new GameHubJoinTests.RecordingHubClients();
        var service = new RankedMatchClock(registry, connections, clock,
            new(TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(2)),
            new MatchTournamentAdjudicationService(new InMemoryMatchResultStore(), clock), clients,
            logger, store: store);

        await service.InitializeAsync(default);
        await service.InitializeAsync(default);

        Assert.Equal(1, store.ListCalls);
        Assert.Single(logger.Messages, message => message.Contains("BROKEN-RANKED-ROOM", StringComparison.Ordinal));
        Assert.Null(await registry.FindAsync("BROKEN-RANKED-ROOM", default));
    }

    [Fact]
    public async Task SlowRoomJournalDoesNotDelayAnotherExpiredRankedRoom()
    {
        const string slowRoomId = "SLOW-RANKED-ROOM";
        const string fastRoomId = "FAST-RANKED-ROOM";
        var time = new TestClock();
        var engine = new CoreRuleEngine();
        var slowWriteStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueSlowWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var journal = new MatchClockTests.Journal(async (entry, cancellationToken) =>
        {
            if (entry.RoomId == slowRoomId && entry.Events.Any(gameEvent => gameEvent.Kind == "MATCH_WON"))
            {
                slowWriteStarted.TrySetResult();
                await continueSlowWrite.Task.WaitAsync(cancellationToken);
            }
        });
        var registry = new InMemoryMatchSessionRegistry(engine, journal, NoopMatchRecoveryStore.Instance,
            NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, timeProvider: time);
        var slowSession = (MatchSession)await registry.GetOrCreateAsync(slowRoomId,
            MatchSessionOptions.ForRanked("alice", "bob"), default);
        var fastSession = (MatchSession)await registry.GetOrCreateAsync(fastRoomId,
            MatchSessionOptions.ForRanked("carol", "dave"), default);
        await OpenAsync(engine, time, journal, slowSession, OfficialDeckFormat.ChinaStandard20260724,
            firstPlayer: "alice", secondPlayer: "bob");
        await OpenAsync(engine, time, journal, fastSession, OfficialDeckFormat.ChinaStandard20260724,
            firstPlayer: "carol", secondPlayer: "dave");

        var connections = new PlayerConnections(time);
        connections.EnterRoom("alice", "alice", slowRoomId);
        connections.EnterRoom("bob", "bob", slowRoomId);
        connections.EnterRoom("carol", "carol", fastRoomId);
        connections.EnterRoom("dave", "dave", fastRoomId);
        var results = new InMemoryMatchResultStore();
        var clients = new GameHubJoinTests.RecordingHubClients();
        var service = new RankedMatchClock(registry, connections, time,
            new(TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(2)),
            new MatchTournamentAdjudicationService(results, time), clients, NullLogger<RankedMatchClock>.Instance);

        time.Advance(20_000);
        try
        {
            await service.CheckAsync(default, awaitNotifications: false);
            await slowWriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var fastResult = await WaitForResultAsync(results, fastRoomId);

            Assert.Equal(MatchStatuses.Finished, fastSession.Status);
            Assert.Null(await results.GetMatchResultAsync(slowRoomId, default));
            Assert.NotNull(fastResult.WinnerPlayerId);
        }
        finally
        {
            continueSlowWrite.TrySetResult();
        }

        var slowResult = await WaitForResultAsync(results, slowRoomId);
        Assert.NotNull(slowResult.WinnerPlayerId);
    }

    [Fact]
    public async Task SlowPresencePushDoesNotHoldTheCheckSlotForAnExpiredDeadline()
    {
        var fixture = await RankedFixture.OpenAsync(total: 1800, idle: 20);
        var snapshotPushStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSnapshotPush = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var snapshotPushReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var snapshotCalls = 0;
        var client = new GameHubJoinTests.RecordingGameClient(forwardSnapshot: async _ =>
        {
            if (Interlocked.Increment(ref snapshotCalls) != 1) return;
            snapshotPushStarted.TrySetResult();
            await releaseSnapshotPush.Task;
            snapshotPushReleased.TrySetResult();
        });
        var clients = new GameHubJoinTests.RecordingHubClients(_ => client);
        var service = fixture.NewClockService(fixture.Registry, fixture.Connections, clients: clients);

        fixture.Connections.Disconnect("alice");
        try
        {
            await service.CheckAsync(default, awaitNotifications: false);
            await snapshotPushStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            fixture.Time.Advance(20_000);
            var result = await WaitForResultAsync(fixture.Results, fixture.Session.RoomId, service);

            Assert.Equal(RankedFinishReasons.Idle, result.FinishReason);
            Assert.Single(fixture.Journal.Entries, entry =>
                entry.Events.Any(gameEvent => gameEvent.Kind == "MATCH_WON"));
        }
        finally
        {
            releaseSnapshotPush.TrySetResult();
        }

        await snapshotPushReleased.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await service.CheckAsync(default);
        Assert.Single(fixture.Journal.Entries, entry =>
            entry.Events.Any(gameEvent => gameEvent.Kind == "MATCH_WON"));
        // The check that reached the verdict sends the ratings after saving it, and nobody waited for that check.
        for (var attempt = 0; attempt < 500 && fixture.Clients.GroupClient.Ratings.Count < 2; attempt++)
            await Task.Delay(TimeSpan.FromMilliseconds(10));
        Assert.Equal(2, fixture.Clients.GroupClient.Ratings.Count);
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
    public async Task RankedSnapshotAndCountdownUseOneClockSample()
    {
        var fixture = await RankedFixture.OpenAsync();
        var capture = fixture.Session.SnapshotForRankedClock("alice");
        var rankedClock = fixture.Service.ViewFor(fixture.Session, capture.RankedClock)!;

        Assert.Equal(capture.Snapshot.Clock!.AsOfUtc, rankedClock.AsOfUtc);
        Assert.Equal(capture.RankedClock!.Clock.PlayerElapsedMs, capture.Snapshot.Clock.PlayerElapsedMs);
        Assert.Equal(capture.RankedClock.IdleElapsedTicks.Keys.Order(StringComparer.Ordinal),
            capture.Snapshot.Clock.RunningPlayerIds.Order(StringComparer.Ordinal));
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
        public PlayerConnections Connections { get; private set; }
        public InMemoryMatchSessionRegistry Registry { get; }
        public MatchTournamentAdjudicationService Adjudication { get; }
        public RankedMatchClock Service { get; private set; }
        public MatchSession Session { get; private set; } = null!;
        public ResolutionResult Started { get; private set; } = null!;

        public RankedFixture(int total = 1800, int idle = 180)
        {
            limits = new(TimeSpan.FromSeconds(total), TimeSpan.FromSeconds(idle), TimeSpan.FromSeconds(120));
            Connections = new(Time);
            Registry = new(Engine, Journal, NoopMatchRecoveryStore.Instance, NoopMatchPlayerStore.Instance,
                MatchSessionOptions.Default, timeProvider: Time);
            Adjudication = new(Results, Time, result => GameHub.PublishRankedResultAsync(Clients, null, result));
            Service = NewClockService(Registry, Connections);
        }

        public static async Task<RankedFixture> OpenAsync(int total = 1800, int idle = 180, bool ranked = true,
            string roomId = "CLOCK-RANKED")
        {
            var fixture = new RankedFixture(total, idle);
            var options = ranked ? MatchSessionOptions.ForRanked("alice", "bob") : MatchSessionOptions.Default;
            fixture.Session = (MatchSession)await fixture.Registry.GetOrCreateAsync(roomId, options, default);
            foreach (var player in new[] { "alice", "bob" })
                fixture.Connections.EnterRoom(player, player, fixture.Session.RoomId);
            var opening = await MatchClockTests.OpenAsync(fixture.Engine, fixture.Time, fixture.Journal, fixture.Session,
                options.DeckFormat);
            fixture.Started = opening.Started;
            fixture.Service.ViewFor(fixture.Session);
            return fixture;
        }

        public static async Task<RankedFixture> OpenWithDisconnectOffsetAsync(int disconnectOffsetTicks)
        {
            var fixture = new RankedFixture(total: 120, idle: 300);
            var options = MatchSessionOptions.ForRanked("alice", "bob");
            fixture.Session = (MatchSession)await fixture.Registry.GetOrCreateAsync("CLOCK-DEADLINE-TIE",
                options, default);
            foreach (var player in new[] { "alice", "bob" })
                fixture.Connections.EnterRoom(player, player, fixture.Session.RoomId);

            var opening = await MatchClockTests.OpenAsync(fixture.Engine, fixture.Time, fixture.Journal,
                fixture.Session, options.DeckFormat);
            fixture.Started = opening.Started;

            var actor = opening.Started.State.ActivePlayerId;
            var disconnectedPlayer = fixture.Session.Players.Single(player => player != actor);
            var startTimestamp = fixture.Time.GetTimestamp();
            var startUtc = fixture.Time.GetUtcNow();
            fixture.Connections = new PlayerConnections(fixture.Time);
            fixture.Connections.EnterRoom(actor, actor, fixture.Session.RoomId);
            if (disconnectOffsetTicks >= 0)
            {
                fixture.Connections.EnterRoom(disconnectedPlayer, disconnectedPlayer, fixture.Session.RoomId);
                fixture.Connections.WatchRoom(fixture.Session.RoomId, fixture.Session.Players,
                    TimeSpan.FromMinutes(2));
                fixture.Time.AdvanceTicks(disconnectOffsetTicks);
                fixture.Connections.Disconnect(disconnectedPlayer);
            }
            else
                fixture.Connections.WatchRoom(fixture.Session.RoomId, fixture.Session.Players,
                    TimeSpan.FromMinutes(2), initialDisconnection: new(
                        startUtc.AddTicks(disconnectOffsetTicks), startTimestamp + disconnectOffsetTicks));

            fixture.Service = fixture.NewClockService(fixture.Registry, fixture.Connections);
            fixture.Service.ViewFor(fixture.Session);
            return fixture;
        }

        public InMemoryMatchSessionRegistry ColdRegistry(MatchRecoveryFrame frame) =>
            new(Engine, Journal, new RecoveryStore(frame), NoopMatchPlayerStore.Instance, MatchSessionOptions.Default,
                timeProvider: Time);

        public async Task<IMatchSession> RecoverAsync(MatchRecoveryFrame frame) =>
            await ColdRegistry(frame).GetOrCreateAsync(frame.RoomId, default);

        public RankedMatchClock NewClockService(InMemoryMatchSessionRegistry registry, PlayerConnections connections,
            IDevelopmentMatchStore? store = null, GameHubJoinTests.RecordingHubClients? clients = null) =>
            new(registry, connections, Time, limits, Adjudication, clients ?? Clients,
                NullLogger<RankedMatchClock>.Instance,
                store: store);
    }

    private sealed class RankedRoomsStore(IReadOnlyList<string> roomIds, bool failListOnce = false) : IDevelopmentMatchStore
    {
        public RankedRoomsStore(string roomId, bool failListOnce = false) : this([roomId], failListOnce) { }

        public int ListCalls { get; private set; }
        public string? VoidReason { get; private set; }

        public ValueTask<IReadOnlyList<string>> ListMatchmakingClockRoomIdsAsync(CancellationToken cancellationToken) =>
            ListRoomsAsync();

        private ValueTask<IReadOnlyList<string>> ListRoomsAsync()
        {
            ListCalls++;
            if (failListOnce && ListCalls == 1)
                throw new InvalidOperationException("Ranked room index is temporarily unavailable.");
            return ValueTask.FromResult(roomIds);
        }

        public ValueTask<IReadOnlyList<DevelopmentMatchCandidate>> ListUnfinishedForPlayerAsync(string playerId,
            CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<DevelopmentMatchCandidate>>([]);

        public ValueTask<DevelopmentMatchCandidate?> FindUnfinishedAsync(string roomId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<DevelopmentMatchCandidate?>(null);

        public ValueTask<DevelopmentMatchCandidate?> FindRoomAsync(string roomId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<DevelopmentMatchCandidate?>(null);

        public ValueTask<DevelopmentMatchCandidate?> FindRemovalCandidateAsync(string roomId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<DevelopmentMatchCandidate?>(null);

        public ValueTask<IReadOnlyList<DevelopmentMatchCandidate>> ListCleanupCandidatesAsync(DateTimeOffset emptyBefore,
            DateTimeOffset staleBefore, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<DevelopmentMatchCandidate>>([]);

        public ValueTask<bool> DeleteUnfinishedAsync(string roomId, DateTimeOffset? expectedUpdatedAt,
            CancellationToken cancellationToken) => ValueTask.FromResult(false);

        public ValueTask<bool> VoidUnfinishedRankedAsync(string requestedRoomId, string reasonCode,
            CancellationToken cancellationToken)
        {
            if (!roomIds.Contains(requestedRoomId)) return ValueTask.FromResult(false);
            VoidReason = reasonCode;
            return ValueTask.FromResult(true);
        }

        public ValueTask CreateResumeBaselineAsync(MatchState state, CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;
    }

    private static async Task<MatchResultRecord> WaitForResultAsync(InMemoryMatchResultStore results, string roomId,
        RankedMatchClock? clock = null)
    {
        for (var attempt = 0; attempt < 500; attempt++)
        {
            if (await results.GetMatchResultAsync(roomId, default) is { } result) return result;
            // A push can start before the check slot is free. Keep ticking like the hosted service.
            if (clock is not null) await clock.CheckAsync(default, awaitNotifications: false);
            await Task.Delay(TimeSpan.FromMilliseconds(10));
        }
        throw new TimeoutException($"Ranked result for {roomId} was not recorded.");
    }

    private sealed class RetryOnceRankedRoomRecoveryStore(
        MatchRecoveryFrame first, MatchRecoveryFrame second, Action onFirstFailure) : IMatchRecoveryStore
    {
        public List<string> Loads { get; } = [];

        public ValueTask<MatchRecoveryFrame?> LoadAsync(string roomId, CancellationToken cancellationToken)
        {
            Loads.Add(roomId);
            if (Loads.Count == 1)
            {
                onFirstFailure();
                return ValueTask.FromException<MatchRecoveryFrame?>(new TransientRecoveryException());
            }
            return ValueTask.FromResult<MatchRecoveryFrame?>(roomId == first.RoomId ? first : second);
        }
    }

    private sealed class TransientRecoveryException() : DbException("The database connection dropped.")
    {
        public override bool IsTransient => true;
    }

    private sealed class ThrowingRecoveryStore : IMatchRecoveryStore
    {
        public ValueTask<MatchRecoveryFrame?> LoadAsync(string roomId, CancellationToken cancellationToken) =>
            ValueTask.FromException<MatchRecoveryFrame?>(new InvalidDataException("Saved room is malformed."));
    }

    private sealed class RecordingRankedClockLogger : ILogger<RankedMatchClock>
    {
        private readonly object gate = new();
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => new Scope();
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (gate) Messages.Add(formatter(state, exception));
        }

        private sealed class Scope : IDisposable
        {
            public void Dispose() { }
        }
    }
}
