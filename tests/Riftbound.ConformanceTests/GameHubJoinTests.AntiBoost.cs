using Microsoft.Extensions.Configuration;
using Riftbound.Api;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Fact]
    public async Task RankedEnqueueRequiresThreeRecordedServerResultsAndReportsRemainingGames()
    {
        var clock = new LadderTests.TestClock(DateTimeOffset.Parse("2026-12-13T00:00:00Z"));
        var store = new InMemoryMatchResultStore();
        await store.RecordMatchResultAsync(new("quick-one", [new("alice", "P1", 8, true), new("bob", "P2", 0, false)],
            "alice", clock.GetUtcNow(), MatchModes.Quick), default);
        await store.RecordMatchResultAsync(new("friend-one", [new("alice", "P1", 0, false), new("carol", "P2", 8, true)],
            "carol", clock.GetUtcNow().AddSeconds(1), MatchModes.Friend), default);
        var identityStore = new InMemoryPlayerIdentityStore();
        var identity = new PlayerIdentityService(identityStore);
        const string key = "anti-boost-ranked-gate-key";
        await identity.RegisterAsync("alice", key, default);
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var queue = new RankedMatchmakingQueue(registry, store, clock);
        var clients = new RecordingHubClients();
        var hub = CreateHub(clients, new RecordingGroupManager(), "alice", registry,
            playerIdentity: identity, playerIdentityStore: identityStore, matchResultStore: store,
            rankedQueue: queue, clock: clock);
        Assert.True((await hub.SignIn("alice", key)).Authenticated);

        await store.RecordFinalMatchResultAsync(new("ranked-void", [new("alice", "P1", 8, true), new("bob", "P2", 0, false)],
            "alice", clock.GetUtcNow().AddSeconds(2), MatchModes.Ranked), default);
        Assert.True(await store.VoidMatchAsync("ranked-void", "review", "admin", default));
        var locked = await hub.EnqueueRankedMatchmaking("alice", await QueueDeckAsync());
        Assert.Equal(MatchmakingStates.Rejected, locked.State);
        Assert.Equal(ErrorCodes.RankedLocked, locked.ErrorCode);
        Assert.Equal(1, locked.MatchesRemaining);
        var stats = await store.GetPlayerMatchStatsAsync("alice", default);
        Assert.Equal((2, 1, 1), (stats.TotalMatches, stats.Wins, stats.Losses));
        Assert.Null(await queue.MatchWaitingAsync(default));

        await store.RecordMatchResultAsync(new("ranked-one", [new("alice", "P1", 8, true), new("bob", "P2", 0, false)],
            "alice", clock.GetUtcNow().AddSeconds(2), MatchModes.Ranked), default);
        var admitted = await hub.EnqueueRankedMatchmaking("alice", await QueueDeckAsync());
        Assert.Equal(MatchmakingStates.Queued, admitted.State);
        Assert.Null(admitted.ErrorCode);
    }

    [Fact]
    public async Task AdminVoidIsRoleCheckedIdempotentAndReversesBothRatings()
    {
        var clock = new LadderTests.TestClock(DateTimeOffset.Parse("2026-12-13T00:00:00Z"));
        var results = new InMemoryMatchResultStore();
        await results.RecordFinalMatchResultAsync(new("ADMIN-VOID", [new("alice", "P1", 8, true), new("bob", "P2", 0, false)],
            "alice", clock.GetUtcNow(), MatchModes.Ranked), default);
        var accountStore = new InMemoryPlayerIdentityStore();
        var identity = new PlayerIdentityService(accountStore);
        const string key = "anti-boost-admin-role-key";
        await identity.RegisterAsync("admin", key, default);
        await identity.RegisterAsync("other", key, default);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Riftbound:Admin:Handles:0"] = "admin"
        }).Build();
        var audit = new InMemoryAdminAuditStore(clock);
        var other = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "other",
            configuration: config, playerIdentity: identity, matchResultStore: results, adminAudit: audit, clock: clock);
        var admin = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "admin",
            configuration: config, playerIdentity: identity, matchResultStore: results, adminAudit: audit, clock: clock);
        Assert.True((await other.SignIn("other", key)).Authenticated);
        Assert.True((await admin.SignIn("admin", key)).Authenticated);

        var denied = await other.AdminVoidMatch("ADMIN-VOID", "customer report");
        Assert.Equal(ErrorCodes.AdminOnly, denied.ErrorCode);
        var first = await admin.AdminVoidMatch("ADMIN-VOID", "verified report");
        var retry = await admin.AdminVoidMatch("ADMIN-VOID", "retry message");

        Assert.True(first.Success);
        Assert.True(retry.Success);
        Assert.Equal("admin", first.Value!.VoidedBy);
        Assert.Equal("verified report", first.Value.Reason);
        Assert.Equal(1000, (await results.GetStandingAsync("2026-12", "alice", default)).Rating);
        Assert.Equal(1000, (await results.GetStandingAsync("2026-12", "bob", default)).Rating);
        Assert.Equal(0, (await results.GetStandingAsync("2026-12", "alice", default)).Games);
        var receipt = Assert.Single(await PlayerProfileEndpoints.GetPlayerMatchesAsync("alice", null, results, default));
        Assert.True(receipt.Voided);
        Assert.Equal(0, receipt.RatingDelta);
        Assert.Equal("MATCH_VOIDED", receipt.RatingSuppressedReason);
        var auditRows = await audit.ListAsync(10, default);
        Assert.Equal(2, auditRows.Count);
        Assert.Equal(new[] { "retry message", "verified report" }, auditRows.Select(entry => entry.Reason));
    }

    [Fact]
    public async Task TemporaryBanExpiresAndAdminRecordsActorAndReason()
    {
        var clock = new LadderTests.TestClock(DateTimeOffset.Parse("2026-12-13T00:00:00Z"));
        var accounts = new InMemoryPlayerIdentityStore(clock);
        var identity = new PlayerIdentityService(accounts);
        const string key = "temporary-ban-account-key";
        await identity.RegisterAsync("admin", key, default);
        await identity.RegisterAsync("alice", key, default);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Riftbound:Admin:Handles:0"] = "admin"
        }).Build();
        var audit = new InMemoryAdminAuditStore(clock);
        var admin = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "admin",
            configuration: config, playerIdentity: identity, playerIdentityStore: accounts, adminAudit: audit, clock: clock);
        var alice = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "alice",
            playerIdentity: identity, playerIdentityStore: accounts, clock: clock);
        Assert.True((await admin.SignIn("admin", key)).Authenticated);

        var expiry = clock.GetUtcNow().AddMinutes(2);
        Assert.True((await admin.AdminBanPlayer("alice", "review", expiry.ToUnixTimeMilliseconds())).Accepted);
        var banned = await alice.SignIn("alice", key);
        Assert.False(banned.Authenticated);
        Assert.Equal(PlayerIdentityStatus.Banned.ToString(), banned.Status);
        Assert.Equal(expiry.ToUnixTimeMilliseconds(), banned.BanUntilUnixMs);
        Assert.Null(banned.BanReason);
        var ban = Assert.Single((await admin.AdminListBans()).Value!);
        Assert.Equal(("alice", "review", "admin", expiry.ToUnixTimeMilliseconds()), (ban.Handle, ban.Reason, ban.BannedBy, ban.UntilUnixMs));

        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.True((await alice.SignIn("alice", key)).Authenticated);
        Assert.False((await accounts.FindAsync("alice", default))!.Banned);
        Assert.Empty((await admin.AdminListBans()).Value!);
        ILadderStore avatars = new InMemoryMatchResultStore();
        Assert.True(await avatars.TrySetAccountAvatarAsync("alice", "OGN-001", key, identity, default));
        Assert.Equal(PlayerIdentityStatus.Verified,
            await identity.ChangeKeyAsync("alice", key, "replacement-account-key", default));
        Assert.False(await identity.VerifyAsync("alice", key, default));
        Assert.True((await admin.AdminUnbanPlayer("alice")).Accepted);
        var entries = await audit.ListAsync(10, default);
        Assert.Equal(new[] { "unban", "ban" }, entries.Select(entry => entry.Action));
        Assert.All(entries, entry => Assert.Equal("admin", entry.Actor));
        Assert.Contains(entries, entry => entry.Reason.Contains("review", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BanClosesOnlyUnstartedRankedRoomAndReleasesOpponent(bool started)
    {
        var clock = new LadderTests.TestClock(DateTimeOffset.Parse("2026-12-13T00:00:00Z"));
        var results = new InMemoryMatchResultStore();
        var accounts = new InMemoryPlayerIdentityStore(clock);
        var identity = new PlayerIdentityService(accounts);
        var connections = new PlayerConnections(clock);
        var sessions = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance,
            NoopMatchRecoveryStore.Instance, NoopMatchPlayerStore.Instance,
            MatchSessionOptions.ForOpeningRule(OpeningRules.Standard), timeProvider: clock);
        var queue = new RankedMatchmakingQueue(sessions, results, clock, roomIdFactory: () => "NEXT-RANKED");
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Riftbound:Admin:Handles:0"] = "admin"
        }).Build();
        const string key = "ranked-ban-fixture-key";
        foreach (var player in new[] { "alice", "bob", "admin" })
            await identity.RegisterAsync(player, key, default);
        for (var index = 0; index < 3; index++)
            await results.RecordMatchResultAsync(new($"experience-{index}",
                [new("alice", "P1", 0, false), new("bob", "P2", 8, true)], "bob", clock.GetUtcNow(), MatchModes.Quick), default);

        var bobNotices = new RecordingGameClient();
        var adminClients = new RecordingHubClients(routeConnections: ids =>
        {
            Assert.Equal("bob", Assert.Single(ids));
            return bobNotices;
        });
        var admin = CreateHub(adminClients, new RecordingGroupManager(), "admin", sessions,
            configuration: config, playerIdentity: identity, playerIdentityStore: accounts, playerConnections: connections);
        var bob = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "bob", sessions,
            playerIdentity: identity, playerIdentityStore: accounts, playerConnections: connections,
            matchResultStore: results, rankedQueue: queue);
        Assert.True((await admin.SignIn("admin", key)).Authenticated);
        Assert.True((await bob.SignIn("bob", key)).Authenticated);
        const string roomId = "RANKED-BAN";
        var pair = await sessions.CreatePairAsync(roomId, MatchSessionOptions.ForRanked("alice", "bob"),
            "alice", "bob", default);
        await bob.JoinRoom(roomId, "bob");
        var deck = await QueueDeckAsync();
        if (started)
        {
            var submit = new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
                deck.MainDeck, deck.RuneDeck, deck.Battlefields);
            foreach (var player in new[] { "alice", "bob" })
                Assert.True((await pair.Session.SubmitDeckAsync(player, "deck", submit, null, default)).Accepted);
            foreach (var player in new[] { "alice", "bob" })
                Assert.True((await pair.Session.ReadyAsync(player, "ready", null, default)).Accepted);
            Assert.Equal(MatchStatuses.InProgress, pair.Session.Status);
        }

        Assert.True((await admin.AdminBanPlayer("alice", "private moderation note", null)).Accepted);

        Assert.Null(await results.GetMatchResultAsync(roomId, default));
        var admission = await bob.EnqueueRankedMatchmaking("bob", deck);
        if (started)
        {
            Assert.Same(pair.Session, await sessions.FindAsync(roomId, default));
            Assert.Empty(adminClients.GroupClient.RoomClosedMessages);
            Assert.Empty(bobNotices.RoomClosedMessages);
            Assert.Equal(ErrorCodes.PlayerBusy, admission.ErrorCode);
        }
        else
        {
            Assert.Null(await sessions.FindAsync(roomId, default));
            Assert.Equal("OPPONENT_UNAVAILABLE", Assert.Single(bobNotices.RoomClosedMessages).ReasonCode);
            Assert.Equal("bob", Assert.Single(Assert.Single(adminClients.GroupExclusions)));
            Assert.Equal(MatchmakingStates.Queued, admission.State);
        }
    }

    [Fact]
    public async Task BanClosesColdAndLiveUnstartedRankedRoomsAndReleasesBothOpponents()
    {
        var store = new CleanupStore();
        var fixture = new SocialLobbyFixture(recoveryEnabled: true, developmentMatchStore: store);
        await fixture.CompleteRecordedMatchesAsync("alice", "bob", "carol");
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var deck = await QueueDeckAsync();
        Assert.Equal(MatchmakingStates.Queued, (await bob.EnqueueRankedMatchmaking("bob", deck)).State);
        var oldRoom = Assert.IsType<string>((await alice.EnqueueRankedMatchmaking("alice", deck)).RoomId);
        await alice.JoinRoom(oldRoom, "alice");
        await alice.OnDisconnectedAsync(null);
        await bob.OnDisconnectedAsync(null);
        SaveRankedRoom(oldRoom, "bob");
        await fixture.RestartFromRecovery(oldRoom);

        var aliceAfterRestart = fixture.Connect("alice-after-restart");
        Assert.True((await aliceAfterRestart.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        Assert.Empty(aliceAfterRestart.Clients.CallerClient.MatchmakingMessages);
        var (carol, _) = await fixture.Register("carol");
        Assert.Equal(MatchmakingStates.Queued, (await carol.EnqueueRankedMatchmaking("carol", deck)).State);
        var newRoom = Assert.IsType<string>((await aliceAfterRestart.Hub.EnqueueRankedMatchmaking("alice", deck)).RoomId);
        await carol.JoinRoom(newRoom, "carol");
        SaveRankedRoom(newRoom, "carol");
        Assert.Null(await fixture.Sessions.FindAsync(oldRoom, default));
        Assert.NotNull(await fixture.Sessions.FindAsync(newRoom, default));

        var (admin, _) = await fixture.Register("admin");
        Assert.True((await admin.AdminBanPlayer("alice", "review", null)).Accepted);

        var bobAfterRestart = fixture.Connect("bob-after-restart");
        Assert.True((await bobAfterRestart.Hub.SignIn("bob", SocialLobbyFixture.Key)).Authenticated);
        Assert.Empty(bobAfterRestart.Clients.CallerClient.MatchmakingMessages);
        foreach (var room in new[] { oldRoom, newRoom })
        {
            Assert.Contains(room, store.Removed);
            Assert.Null(await fixture.Sessions.FindAsync(room, default));
            Assert.Null(await fixture.Ladder.GetMatchResultAsync(room, default));
            Assert.Contains(fixture.Events.RoomClosedMessages,
                message => message.RoomId == room && message.ReasonCode == "OPPONENT_UNAVAILABLE");
        }
        Assert.Equal("LOBBY", fixture.Lobby.Status("carol"));
        Assert.Equal("LOBBY", fixture.Lobby.Status("bob"));
        Assert.Equal(MatchmakingStates.Queued, (await bobAfterRestart.Hub.EnqueueRankedMatchmaking("bob", deck)).State);
        Assert.Equal(MatchmakingStates.Matched, (await carol.EnqueueRankedMatchmaking("carol", deck)).State);

        void SaveRankedRoom(string roomId, string opponent) =>
            store.Matches.Add(roomId, new(roomId, MatchStatuses.Seating, fixture.Clock.GetUtcNow(),
                null, [new("alice", "P1"), new(opponent, "P2")], null) { StoredMode = MatchModes.Ranked });
    }

}
