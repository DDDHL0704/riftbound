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
    public async Task RankedHubSettlesBothPlayersOnceAndQuickMatchDoesNotChangeRating()
    {
        var clock = new LadderTests.TestClock(DateTimeOffset.Parse("2026-12-11T00:00:00Z"));
        var store = new InMemoryMatchResultStore();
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

        Assert.Equal(MatchmakingStates.Rejected, (await outsider.EnqueueRankedMatchmaking("alice")).State);
        Assert.Equal(MatchmakingStates.Queued, (await alice.EnqueueRankedMatchmaking("alice")).State);
        Assert.Equal(MatchmakingStates.Matched, (await bob.EnqueueRankedMatchmaking("bob")).State);
        Assert.Equal("LADDER", Assert.IsType<MatchmakingStatusDto>(Assert.Single(aliceFeed.MatchmakingMessages).Payload).RoomId);
        Assert.Empty(await alice.ListPublicMatches());
        await outsider.JoinRoom("LADDER", "outsider");
        Assert.Equal(ErrorCodes.PlayerNotInRoom, Assert.IsType<ErrorDto>(outsiderClients.CallerClient.Errors.Last().Payload).Code);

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
        Assert.Empty(await PlayerProfileEndpoints.GetPlayerMatchesAsync("alice", null, store, default));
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

        var ladder = await PlayerProfileEndpoints.GetLadderAsync(1, "Bob", store, clock, default);
        Assert.Equal("alice", Assert.Single(ladder.Entries).PlayerId);
        Assert.Equal(2, ladder.Me!.Rank);
        var profile = await PlayerProfileEndpoints.GetPlayerProfileAsync("Alice", store, store, clock, default);
        Assert.Equal((1016, 1, 1, 0), (profile.Rating, profile.Rank!.Value, profile.Season.Wins, profile.Season.Losses));
        var history = Assert.Single(await PlayerProfileEndpoints.GetPlayerMatchesAsync("alice", null, store, default));
        Assert.Equal(new PlayerMatchDto("LADDER", clock.GetUtcNow(), "ranked", "bob", deck.LegendCardNo,
            deck.LegendCardNo, true, 16), history);

        await alice.EnqueueMatchmaking("alice");
        Assert.Equal(MatchmakingStates.Matched, (await bob.EnqueueMatchmaking("bob")).State);
        await Start("QUICK");
        Assert.Null(Assert.IsType<SnapshotDto>(aliceFeed.Snapshots.Last().Payload).RankedClock);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True((await alice.SubmitIntent("QUICK", "alice", "resign", surrender)).Accepted);
        Assert.Single(aliceFeed.Ratings);
        Assert.Single(bobFeed.Ratings);
        Assert.Equal(ladder.Entries, (await PlayerProfileEndpoints.GetLadderAsync(1, "Bob", store, clock, default)).Entries);
        var quickMatch = (await PlayerProfileEndpoints.GetPlayerMatchesAsync("alice", null, store, default))[0];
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
            Assert.True((await alice.SubmitIntent(room, "alice", "deck", submit)).Accepted);
            Assert.True((await bob.SubmitIntent(room, "bob", "deck", submit)).Accepted);
            Assert.True((await alice.SubmitIntent(room, "alice", "ready", ready)).Accepted);
            Assert.True((await bob.SubmitIntent(room, "bob", "ready", ready)).Accepted);
        }
    }
}
