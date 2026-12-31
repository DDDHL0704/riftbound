using Microsoft.Extensions.Logging.Abstractions;
using Riftbound.Api;
using Riftbound.Api.Hubs;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Fact]
    public async Task LateReadyCannotStartWhileStorageHasNotConfirmedClosure()
    {
        var time = new MatchClockTests.TestClock();
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance,
            NoopMatchRecoveryStore.Instance, NoopMatchPlayerStore.Instance,
            MatchSessionOptions.ForOpeningRule(OpeningRules.Standard), timeProvider: time);
        var deck = await QueueDeckAsync();
        const string room = "LATE-READY";
        var pair = await registry.CreateQuickPairAsync(room, "alice", "bob",
            new Dictionary<string, MatchmakingDeckDto> { ["alice"] = deck, ["bob"] = deck }, default);
        var connections = new PlayerConnections(time);
        var clients = new RecordingHubClients();
        // The live room has no matching record in the cleanup store.
        using var service = new RankedMatchClock(registry, connections, time,
            new(TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(2)),
            new MatchTournamentAdjudicationService(new InMemoryMatchResultStore(), time), clients,
            NullLogger<RankedMatchClock>.Instance, store: new CleanupStore());
        connections.Register("bob-tab", "bob");
        var bob = CreateHub(clients, new RecordingGroupManager(), "bob-tab", registry,
            authenticatedHandle: "bob", playerConnections: connections, clock: time, rankedClock: service);
        await bob.JoinRoom(room, "bob");
        Assert.True((await pair.Session.ReadyAsync("alice", "first-ready", null, default)).Accepted);
        time.Advance(180_000);
        var receipt = await bob.Ready(room, "bob", "late-ready");
        Assert.False(receipt.Accepted);
        Assert.Equal(ErrorCodes.ServerBusy, receipt.ErrorCode);
        Assert.Equal(MatchStatuses.Seating, pair.Session.Status);
        Assert.Empty(clients.GroupClient.RoomClosedMessages);
    }

    [Fact]
    public async Task CommandToVoidedRankedRoomReturnsMatchNotFound()
    {
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var match = await registry.GetOrCreateAsync("CLOSED-RANKED", MatchSessionOptions.ForRanked("alice", "bob"), default);
        await match.EnsurePlayerAsync("alice", default);
        await match.EnsurePlayerAsync("bob", default);
        Assert.Equal(DevelopmentMatchRemoval.Removed,
            await registry.CloseUnfinishedRoomAsync(match.RoomId, _ => ValueTask.FromResult(true), default));

        var accounts = new InMemoryPlayerIdentityStore();
        var identity = new PlayerIdentityService(accounts);
        const string key = "closed-ranked-room-account-key";
        await identity.RegisterAsync("alice", key, default);
        var hub = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "alice", registry,
            playerIdentity: identity);
        Assert.True((await hub.SignIn("alice", key)).Authenticated);

        var result = await hub.Pass("CLOSED-RANKED", "alice", "pass-closed");
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCodes.MatchNotFound, result.ErrorCode);
    }

    [Fact]
    public async Task RankedTimeoutPushesTerminalAndRatingAfterSubmittingConnectionCancels()
    {
        const string roomId = "RANKED-DISCONNECT-BEFORE-PUSH";
        using var disconnected = new CancellationTokenSource();
        var journal = new MatchClockTests.Journal((entry, _) =>
        {
            if (entry.RoomId == roomId && entry.Events.Any(gameEvent => gameEvent.Kind == "MATCH_WON"))
                disconnected.Cancel();
            return Task.CompletedTask;
        });
        var clock = new LadderTests.TestClock(DateTimeOffset.Parse("2026-12-11T00:00:00Z"));
        var engine = new CoreRuleEngine();
        var store = new InMemoryMatchResultStore();
        var registry = new InMemoryMatchSessionRegistry(engine, journal, NoopMatchRecoveryStore.Instance,
            NoopMatchPlayerStore.Instance, MatchSessionOptions.ForRanked("alice", "bob"), timeProvider: clock);
        var session = (MatchSession)await registry.GetOrCreateAsync(roomId,
            MatchSessionOptions.ForRanked("alice", "bob"), default);
        var opening = await MatchClockTests.OpenAsync(engine, clock, journal, session,
            OfficialDeckFormat.ChinaStandard20260724, firstPlayer: "alice", secondPlayer: "bob");
        var loser = opening.Started.State.ActivePlayerId;
        var winner = loser == "alice" ? "bob" : "alice";
        var connections = new PlayerConnections(clock);
        connections.Register("winner-connection", winner, () => disconnected.Cancel());
        var clockClients = new RecordingHubClients();
        var adjudication = new MatchTournamentAdjudicationService(store, clock,
            result => GameHub.PublishRankedResultAsync(clockClients, null, result));
        var rankedClock = new RankedMatchClock(registry, connections, clock,
            new(TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(2)),
            adjudication, clockClients, NullLogger<RankedMatchClock>.Instance);
        var hub = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "winner-connection", registry,
            matchResultStore: store, playerConnections: connections, authenticatedHandle: winner,
            clock: clock, rankedClock: rankedClock, connectionAborted: disconnected.Token);

        await hub.JoinRoom(roomId, winner);
        clock.Advance(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await hub.SubmitIntent(roomId, winner, "after-timeout", CityRaw(new MulliganCommand([]))));
        Assert.True(disconnected.IsCancellationRequested);
        var saved = (await store.GetMatchResultAsync(roomId, default))!;
        Assert.Equal(winner, saved.WinnerPlayerId);
        Assert.Equal(RankedFinishReasons.Idle, saved.FinishReason);
        Assert.Contains(clockClients.GroupClient.EventMessages, message =>
            message.Payload is IReadOnlyList<GameEvent> events
            && events.Any(gameEvent => gameEvent.Kind == "MATCH_WON"
                && Equals(gameEvent.Payload.GetValueOrDefault("winnerPlayerId"), winner)));
        Assert.Equal(2, clockClients.GroupClient.Ratings.Count);
    }

    [Fact]
    public async Task RankedCommandBroadcastClocksShareTheCommittedPositionAfterASlowWrite()
    {
        const string roomId = "RANKED-COMMAND-CLOCK";
        const string intentId = "mulligan-clock";
        var clock = new LadderTests.TestClock(DateTimeOffset.Parse("2026-12-11T00:00:00Z"));
        var journal = new MatchClockTests.Journal((entry, _) =>
        {
            if (entry.ClientIntentId == intentId) clock.Advance(TimeSpan.FromSeconds(2));
            return Task.CompletedTask;
        });
        var engine = new CoreRuleEngine();
        var registry = new InMemoryMatchSessionRegistry(engine, journal, NoopMatchRecoveryStore.Instance,
            NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, timeProvider: clock);
        var session = (MatchSession)await registry.GetOrCreateAsync(roomId,
            MatchSessionOptions.ForRanked("alice", "bob"), default);
        var opening = await MatchClockTests.OpenAsync(engine, clock, journal, session,
            OfficialDeckFormat.ChinaStandard20260724);
        var actor = opening.Started.State.ActivePlayerId;
        var nextActor = session.Players.Single(player => player != actor);
        var connections = new PlayerConnections(clock);
        connections.Register(actor, actor);
        connections.EnterRoom(nextActor, nextActor, roomId);
        var clients = new RecordingHubClients();
        var rankedClock = new RankedMatchClock(registry, connections, clock,
            new(TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(2)),
            new MatchTournamentAdjudicationService(new InMemoryMatchResultStore(), clock),
            clients, NullLogger<RankedMatchClock>.Instance);
        var hub = CreateHub(clients, new RecordingGroupManager(), actor, registry,
            authenticatedHandle: actor, playerConnections: connections, clock: clock, rankedClock: rankedClock);
        await hub.JoinRoom(roomId, actor);
        clients.GroupClient.Snapshots.Clear();

        clock.Advance(TimeSpan.FromSeconds(1));
        var receipt = await hub.SubmitIntent(roomId, actor, intentId, CityRaw(new MulliganCommand([])));

        Assert.True(receipt.Accepted, receipt.Message);
        var recorded = journal.Entries[^1].Clock!;
        Assert.Equal(clock.GetUtcNow().AddSeconds(-2), recorded.AsOfUtc);
        Assert.Equal(session.Players.Order(), clients.GroupClient.Snapshots.Select(message => message.PlayerId).Order());
        Assert.All(clients.GroupClient.Snapshots, message =>
        {
            var snapshot = Assert.IsType<SnapshotDto>(message.Payload);
            var matchClock = Assert.IsType<MatchClockDto>(snapshot.Clock);
            var countdown = Assert.IsType<RankedClockDto>(snapshot.RankedClock);
            Assert.Equal(receipt.ServerTick, snapshot.Tick);
            Assert.Equal(clock.GetUtcNow(), matchClock.AsOfUtc);
            Assert.Equal(matchClock.AsOfUtc, countdown.AsOfUtc);
            Assert.Equal(new[] { nextActor }, matchClock.RunningPlayerIds);
            Assert.Equal(nextActor, Assert.Single(countdown.IdleRemainingMs).Key);
            Assert.Equal(180_000, countdown.IdleRemainingMs[nextActor]);
            Assert.Equal(1_799_000, countdown.TotalRemainingMs[actor]);
            Assert.Equal(1_800_000, countdown.TotalRemainingMs[nextActor]);
        });
    }

    [Fact]
    public async Task RankedHubSettlesBothPlayersOnceAndQuickMatchDoesNotChangeRating()
    {
        var clock = new LadderTests.TestClock(DateTimeOffset.Parse("2026-12-11T00:00:00Z"));
        var store = new InMemoryMatchResultStore();
        foreach (var player in new[] { "alice", "bob" })
            for (var index = 0; index < 3; index++)
                await store.RecordMatchResultAsync(new($"practice-{player}-{index}",
                    [new(player, "P1", 8, true), new($"opponent-{player}-{index}", "P2", 0, false)],
                    player, clock.GetUtcNow().AddMinutes(-index - 1), MatchModes.Quick), default);
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance,
            NoopMatchRecoveryStore.Instance, NoopMatchPlayerStore.Instance,
            MatchSessionOptions.ForOpeningRule(OpeningRules.Standard), timeProvider: clock);
        var ranked = new RankedMatchmakingQueue(registry, store, clock, roomIdFactory: () => "LADDER");
        var quick = new InMemoryMatchmakingQueue(registry, () => "QUICK");
        var directory = new InMemoryPublicMatchDirectory();
        var ratingPush = new PausedStoreOperation();
        var aliceFeed = new RecordingGameClient(forwardRating: _ => ratingPush.WaitAsync(default).AsTask());
        var bobFeed = new RecordingGameClient();
        var aliceClients = new RecordingHubClients(Route);
        var bobClients = new RecordingHubClients(Route);
        var connections = new PlayerConnections(clock);
        connections.Register("alice", "alice");
        connections.Register("bob", "bob");
        var clockService = new RankedMatchClock(registry, connections, clock,
            new(TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(2)),
            new MatchTournamentAdjudicationService(store, clock), aliceClients, NullLogger<RankedMatchClock>.Instance);
        var alice = CreateHub(aliceClients, new RecordingGroupManager(), "alice", registry,
            matchmakingQueue: quick, publicMatches: directory, matchResultStore: store,
            authenticatedHandle: "alice", playerConnections: connections, rankedQueue: ranked, clock: clock,
            rankedClock: clockService);
        var bob = CreateHub(bobClients, new RecordingGroupManager(), "bob", registry,
            matchmakingQueue: quick, publicMatches: directory, matchResultStore: store,
            authenticatedHandle: "bob", playerConnections: connections, rankedQueue: ranked, clock: clock,
            rankedClock: clockService);
        var outsiderClients = new RecordingHubClients();
        var outsider = CreateHub(outsiderClients, new RecordingGroupManager(), "outsider", registry,
            authenticatedHandle: "outsider", rankedQueue: ranked);

        Assert.Equal(MatchmakingStates.Rejected, (await outsider.EnqueueRankedMatchmaking("alice", await QueueDeckAsync())).State);
        Assert.Equal(MatchmakingStates.Queued, (await alice.EnqueueRankedMatchmaking("alice", await QueueDeckAsync())).State);
        Assert.Equal(MatchmakingStates.Matched, (await bob.EnqueueRankedMatchmaking("bob", await QueueDeckAsync())).State);
        Assert.Equal("LADDER", Assert.IsType<MatchmakingStatusDto>(Assert.Single(aliceFeed.MatchmakingMessages).Payload).RoomId);
        Assert.Empty(await alice.ListPublicMatches());
        await outsider.JoinRoom("LADDER", "outsider");
        Assert.Equal(ErrorCodes.MatchNotFound, Assert.IsType<ErrorDto>(outsiderClients.CallerClient.Errors.Last().Payload).Code);

        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var deck = PreconstructedDeckCatalog.Build(catalog, OfficialDeckFormat.ChinaStandard20260724)
            .Single(item => item.Id == "lillia-lowcurve").Decklist;
        var submit = CityRaw(new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
            deck.MainDeck, deck.RuneDeck, deck.Battlefields));
        var ready = CityRaw(new ReadyCommand());
        var surrender = CityRaw(new SurrenderCommand());
        await Start("LADDER");
        var rankedView = Assert.IsType<SnapshotDto>(aliceFeed.Snapshots.Last().Payload);
        Assert.NotNull(rankedView.RankedClock);
        Assert.Equal(1_800_000, rankedView.RankedClock.TotalRemainingMs["alice"]);
        Assert.Equal(1_800_000, rankedView.RankedClock.TotalRemainingMs["bob"]);
        Assert.Equal(180_000, Assert.Single(rankedView.RankedClock.IdleRemainingMs).Value);
        Assert.Empty(rankedView.RankedClock.DisconnectedSinceUtc);
        Assert.True(((await registry.FindAsync("LADDER", default))!.SnapshotFor("alice")).Ranked);
        Assert.DoesNotContain(await PlayerProfileEndpoints.GetPlayerMatchesAsync("alice", null, store, default),
            entry => entry.RoomId == "LADDER");
        var finishing = bob.SubmitIntent("LADDER", "bob", "resign", surrender);
        try
        {
            await ratingPush.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using var accounts = await registry.AccountOperations.BeginAsync(default, "alice", "bob").AsTask()
                .WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotNull(await store.GetMatchResultAsync("LADDER", default));
        }
        finally { ratingPush.Continue.TrySetResult(); }
        Assert.True((await finishing).Accepted);
        Assert.True((await bob.SubmitIntent("LADDER", "bob", "resign", surrender)).Accepted);
        Assert.Equal(new RatingChangeDto("LADDER", "alice", 1000, 1016, 16, "白银", "白银", "2026-12"), Assert.Single(aliceFeed.Ratings));
        Assert.Equal(new RatingChangeDto("LADDER", "bob", 1000, 984, -16, "白银", "青铜", "2026-12"), Assert.Single(bobFeed.Ratings));

        var identities = new InMemoryPlayerIdentityStore();
        var ladder = await PlayerProfileEndpoints.GetLadderAsync(1, "Bob", store, clock, identities, default);
        Assert.Equal("alice", Assert.Single(ladder.Entries).PlayerId);
        Assert.Equal(2, ladder.Me!.Rank);
        var profile = await PlayerProfileEndpoints.GetPlayerProfileAsync("Alice", store, store, clock, identities, default);
        Assert.Equal((1016, 1, 1, 0), (profile.Rating, profile.Rank!.Value, profile.Season.Wins, profile.Season.Losses));
        var history = Assert.Single(await PlayerProfileEndpoints.GetPlayerMatchesAsync("alice", null, store, default),
            entry => entry.RoomId == "LADDER");
        Assert.Equal(new PlayerMatchDto("LADDER", clock.GetUtcNow(), "ranked", "bob", deck.LegendCardNo,
            deck.LegendCardNo, true, 16), history);

        await alice.EnqueueMatchmaking("alice", await QueueDeckAsync());
        Assert.Equal(MatchmakingStates.Matched, (await bob.EnqueueMatchmaking("bob", await QueueDeckAsync())).State);
        await Start("QUICK");
        Assert.Null(Assert.IsType<SnapshotDto>(aliceFeed.Snapshots.Last().Payload).RankedClock);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True((await alice.SubmitIntent("QUICK", "alice", "resign", surrender)).Accepted);
        Assert.Single(aliceFeed.Ratings);
        Assert.Single(bobFeed.Ratings);
        Assert.Equal(ladder.Entries, (await PlayerProfileEndpoints.GetLadderAsync(1, "Bob", store, clock, identities, default)).Entries);
        var quickMatch = (await PlayerProfileEndpoints.GetPlayerMatchesAsync("alice", null, store, default))
            .Single(entry => entry.RoomId == "QUICK");
        Assert.Equal("quick", quickMatch.Mode);
        Assert.Null(quickMatch.RatingDelta);
        Assert.Equal(new PlayerLegendDto(deck.LegendCardNo, 2, 1, 0.5),
            Assert.Single(await PlayerProfileEndpoints.GetPlayerLegendsAsync("alice", store, default)));

        RecordingGameClient Route(string group) =>
            group.EndsWith(":alice", StringComparison.Ordinal) ? aliceFeed : bobFeed;

        async Task Start(string room)
        {
            await alice.JoinRoom(room, "alice");
            await bob.JoinRoom(room, "bob");
            Assert.Equal(ErrorCodes.DeckLocked, (await alice.SubmitIntent(room, "alice", "deck", submit)).ErrorCode);
            Assert.True((await alice.SubmitIntent(room, "alice", "ready", ready)).Accepted);
            Assert.True((await bob.SubmitIntent(room, "bob", "ready", ready)).Accepted);
        }
    }
}
