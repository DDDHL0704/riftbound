using System.Text.Json;
using Microsoft.Extensions.Configuration;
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
    public async Task SlowPushDoesNotReserveEitherAccountAndPreservesSameTickOrder()
    {
        const string room = "RB-SLOW";
        var journal = new MatchClockTests.Journal();
        var engine = new CoreRuleEngine();
        var registry = new InMemoryMatchSessionRegistry(engine, journal);
        var session = await registry.GetOrCreatePlayerRoomAsync(room, default);
        var slow = new RecordingGameClient();
        GameHub Tab(string id, string player) => CreateHub(new RecordingHubClients(_ =>
            player == "alice" ? slow : new RecordingGameClient()), new RecordingGroupManager(), id, registry,
            authenticatedHandle: player);
        var alice = Tab("first", "alice");
        var secondClients = new RecordingHubClients(_ => slow);
        var second = CreateHub(secondClients, new RecordingGroupManager(), "second", registry, authenticatedHandle: "alice");
        var bob = Tab("other", "bob");
        await alice.JoinRoom(room, "alice");
        await second.JoinRoom(room, "alice");
        await bob.JoinRoom(room, "bob");
        slow.Prompts.Clear();
        var pause = new PausedStoreOperation();
        slow.BeforeFlush = () => pause.WaitAsync(default).AsTask();
        var on = alice.SetStopAtEveryWindow(room, "alice", "on", JsonSerializer.SerializeToElement(new { enabled = true }));
        Task<StopAtEveryWindowReceiptDto>? off = null;
        try
        {
            await pause.Started.Task.WaitAsync(HangLimit);
            off = second.SetStopAtEveryWindow(room, "alice", "off", JsonSerializer.SerializeToElement(new { enabled = false }));
            Assert.True((await bob.SetStopAtEveryWindow(room, "bob", "other",
                JsonSerializer.SerializeToElement(new { enabled = true })).WaitAsync(TimeSpan.FromSeconds(5))).Accepted);
            Assert.False(session.PromptFor("alice").StopAtEveryWindow);
            await second.RequestSnapshot(room, "alice").WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(Assert.IsType<ActionPromptDto>(secondClients.CallerClient.Prompts.Last().Payload).StopAtEveryWindow);
            Assert.Equal(2, slow.Prompts.Count);
        }
        finally { pause.Continue.TrySetResult(); }
        Assert.True((await on).Accepted);
        Assert.True((await off!).Accepted);
        Assert.Equal([true, false], slow.Prompts.Select(p => Assert.IsType<ActionPromptDto>(p.Payload).StopAtEveryWindow));
        var frame = MatchClockTests.Frame(journal, journal.Entries[^1].AuthoritativeState);
        Assert.Empty(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, engine, default));
        var cold = await new InMemoryMatchSessionRegistry(engine, journal, new MatchClockTests.RecoveryStore(frame),
            NoopMatchPlayerStore.Instance, MatchSessionOptions.Default).GetOrCreateAsync(room, default);
        Assert.False(cold.PromptFor("alice").StopAtEveryWindow);
        Assert.True(cold.PromptFor("bob").StopAtEveryWindow);
    }

    [Fact]
    public async Task SlowPushOfPresenceAllowsOthersToReadAndChat()
    {
        var fixture = new SocialLobbyFixture(recoveryEnabled: true);
        var (bob, _) = await fixture.Register("bob");
        var pause = new PausedStoreOperation();
        var slow = new RecordingGameClient { BeforeFlush = () => pause.WaitAsync(default).AsTask() };
        var alice = fixture.Connect("alice", routeGroup: _ => slow).Hub;
        var registering = alice.Register("alice", SocialLobbyFixture.Key);
        Task shutdown;
        try
        {
            await pause.Started.Task.WaitAsync(HangLimit);
            Assert.Equal(2, (await bob.ListOnlinePlayers().WaitAsync(TimeSpan.FromSeconds(5))).Players.Count);
            Assert.True((await alice.SendLobbyChat("hi", "hello").WaitAsync(TimeSpan.FromSeconds(2))).Accepted);
            Assert.True((await bob.SendLobbyChat("reply", "hello").WaitAsync(TimeSpan.FromSeconds(2))).Accepted);
            Assert.Equal(["alice", "bob"], bob.GetLobbyChat().Messages.Select(m => m.PlayerId));
            Assert.Single(slow.LobbyMessages);
            Assert.Equal("bob", Assert.Single(fixture.Events.LobbyMessages).PlayerId);
            shutdown = fixture.Chat.DisposeAsync().AsTask();
            Assert.False(shutdown.IsCompleted);
        }
        finally { pause.Continue.TrySetResult(); }
        Assert.True((await registering).Authenticated);
        await shutdown.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task SlowPushOfClosureDoesNotHoldTheRoom()
    {
        var fixture = new SocialLobbyFixture(recoveryEnabled: true);
        var (alice, _) = await fixture.Register("alice");
        var pause = new PausedStoreOperation();
        var slow = new RecordingGameClient(forwardRoomClosed: _ => pause.WaitAsync(default).AsTask());
        var id = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatch("alice")).Match.RoomId;
        await fixture.RestartFromRecovery(id);
        await fixture.Sessions.GetOrCreateAsync(id, default);
        var admin = fixture.Connect("admin", routeGroup: _ => slow).Hub;
        Assert.True((await admin.Register("admin", SocialLobbyFixture.Key)).Authenticated);
        var closing = admin.AdminEndMatch(id);
        try
        {
            await pause.Started.Task.WaitAsync(HangLimit);
            using var lease = fixture.Sessions.RoomOperations.TryBegin(id);
            Assert.NotNull(lease);
        }
        finally { pause.Continue.TrySetResult(); }
        Assert.True((await closing).Accepted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SwitchingRoomsDoesNotOvertakeTheViewsOfASlowJoin(bool reconnect)
    {
        var fixture = new SocialLobbyFixture(recoveryEnabled: true);
        var (owner, ownerClients) = await fixture.Register("alice");
        var created = Assert.IsType<CreatePublicMatchResultDto>(await owner.CreatePublicMatch("alice"));
        var room = created.Match.RoomId;
        var other = fixture.Connect("other");
        Assert.True((await other.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        var pause = new PausedStoreOperation();
        var caller = other.Clients.CallerClient;
        caller.WriteOrder = [];
        caller.BeforeFlush = () => pause.WaitAsync(default).AsTask();
        var joining = reconnect ? other.Hub.Reconnect(room, "alice", created.PlayerSession.ReconnectToken)
            : other.Hub.JoinRoom(room, "alice");
        try
        {
            await pause.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(room, Assert.Single(caller.JoinedMessages).RoomId);
            Assert.Equal(room, Assert.Single(caller.Snapshots).RoomId);
            Assert.Equal(room, Assert.Single(caller.Prompts).RoomId);
            Assert.Equal([reconnect ? MessageType.RECONNECT : MessageType.JOIN, MessageType.SNAPSHOT, MessageType.PROMPT],
                caller.WriteOrder);
            var next = Assert.IsType<CreatePublicMatchResultDto>(await owner.CreatePublicMatch("alice").WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.Equal(room, Assert.Single(ownerClients.GroupClient.RoomClosedMessages).RoomId);
            Assert.Null(await fixture.Sessions.FindAsync(room, default));
            await fixture.RestartFromRecovery(next.Match.RoomId);
            Assert.Equal(["alice"], (await fixture.Sessions.GetOrCreateAsync(next.Match.RoomId, default)).Players);
        }
        finally { pause.Continue.TrySetResult(); }
        await joining;
        Assert.Single(caller.Snapshots);
    }

    [Fact]
    public async Task ResetRemovesEveryTabFromPrivateGroupsBeforeTheFirstKickCanBlock()
    {
        var fixture = new SocialLobbyFixture(recoveryEnabled: true);
        var (alice, _) = await fixture.Register("alice");
        var room = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatch("alice")).Match.RoomId;
        var other = fixture.Connect("other").Hub;
        Assert.True((await other.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        await other.JoinRoom(room, "alice");
        var groups = new RecordingGroupManager();
        var pause = new PausedStoreOperation();
        var slow = new RecordingGameClient { BeforeFlush = () => pause.WaitAsync(default).AsTask() };
        var fast = new RecordingGameClient();
        var admin = CreateHub(new RecordingHubClients(routeClient: id => id == "alice" ? slow : fast), groups,
            "admin", fixture.Sessions, configuration: new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["Riftbound:Admin:Handles:0"] = "admin" }).Build(),
            playerIdentity: new PlayerIdentityService(fixture.Identities), playerIdentityStore: fixture.Identities,
            playerConnections: fixture.Connections, socialLobby: fixture.Lobby);
        Assert.True((await admin.Register("admin", SocialLobbyFixture.Key)).Authenticated);
        var reset = admin.AdminResetPassword("alice", "temporary-account-key-5678");
        try
        {
            await pause.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            foreach (var id in new[] { "alice", "other" })
            {
                Assert.Contains((id, GameHub.PlayerGroup(room, "alice")), groups.Removed);
                Assert.Contains((id, "room:" + room), groups.Removed);
                Assert.Contains((id, SocialLobby.AccountGroup("alice")), groups.Removed);
            }
            Assert.Single(fast.KickedMessages);
            Assert.True(Assert.IsType<TestHubCallerContext>(other.Context).Aborted);
        }
        finally { pause.Continue.TrySetResult(); }
        Assert.True((await reset).Accepted);
        await fixture.RestartFromRecovery(room);
        Assert.Equal(["alice"], (await fixture.Sessions.GetOrCreateAsync(room, default)).Players);
    }

    [Fact]
    public async Task RankedTimeoutReachesOpponentAndOtherTabWhileJoinedIsBlocked()
    {
        var game = await OpenRankedPushGame();
        var room = game.Session.RoomId;
        var pause = new PausedStoreOperation();
        var joining = new RecordingHubClients();
        var caller = joining.CallerClient;
        caller.WriteOrder = [];
        caller.BeforeFlush = () => pause.WaitAsync(default).AsTask();
        var otherTab = new RecordingGameClient();
        var opponent = new RecordingGameClient();
        var clockClients = new RecordingHubClients(group => group == GameHub.PlayerGroup(room, "alice")
            ? new RecordingGameClient(forwardSnapshot: message => Task.WhenAll(caller.Snapshot(message), otherTab.Snapshot(message)))
            : opponent);
        var service = new RankedMatchClock(game.Registry, game.Connections, game.Clock,
            new(TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(2)),
            new MatchTournamentAdjudicationService(new InMemoryMatchResultStore(), game.Clock),
            clockClients, NullLogger<RankedMatchClock>.Instance);
        var alice = CreateHub(joining, new RecordingGroupManager(), "alice", game.Registry,
            authenticatedHandle: "alice", playerConnections: game.Connections, clock: game.Clock, rankedClock: service);
        var entry = alice.JoinRoom(room, "alice");
        try
        {
            await pause.Started.Task.WaitAsync(HangLimit);
            game.Clock.Advance(TimeSpan.FromSeconds(21));
            await service.CheckAsync(default).WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(MatchStatuses.Finished, game.Session.Status);
            Assert.Equal(Assert.Single(opponent.Snapshots).ServerTick, Assert.Single(otherTab.Snapshots).ServerTick);
            Assert.Equal([MessageType.JOIN, MessageType.SNAPSHOT, MessageType.PROMPT, MessageType.SNAPSHOT], caller.WriteOrder);
            Assert.False(entry.IsCompleted);
        }
        finally { pause.Continue.TrySetResult(); }
        await entry;
        await VerifyPushRecovery(game);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SlowTerminalSnapshotDoesNotDelayOpponentRatingsOrLobby(bool timeout)
    {
        var game = await OpenRankedPushGame();
        var room = game.Session.RoomId;
        using var disconnected = new CancellationTokenSource();
        var pause = new PausedStoreOperation();
        var slowRating = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fastRating = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = new RecordingGameClient(forwardSnapshot: _ => pause.WaitAsync(disconnected.Token).AsTask(),
            forwardRating: _ => { slowRating.TrySetResult(); return Task.CompletedTask; });
        var fast = new RecordingGameClient(forwardRating: _ => { fastRating.TrySetResult(); return Task.CompletedTask; })
            { WriteOrder = [] };
        var clients = new RecordingHubClients(group => group == GameHub.PlayerGroup(room, "alice") ? slow : fast);
        var lobby = new SocialLobby(game.Clock);
        using (await lobby.EnterAsync(default))
            Assert.True(lobby.Connect("bob", "bob", new(), game.Session));
        await GameHub.RefreshRoomPresenceAsync(lobby, clients, ["bob"]);
        Assert.Equal("BUSY", Assert.Single(fast.PresenceMessages).Status);
        var results = new InMemoryMatchResultStore();
        var service = new RankedMatchClock(game.Registry, game.Connections, game.Clock,
            new(TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(2)),
            new MatchTournamentAdjudicationService(results, game.Clock, result => GameHub.PublishRankedResultAsync(clients, null, result)),
            clients, NullLogger<RankedMatchClock>.Instance, lobby);
        var bob = CreateHub(clients, new RecordingGroupManager(), "bob", game.Registry, authenticatedHandle: "bob",
            playerConnections: game.Connections, clock: game.Clock, matchResultStore: results, socialLobby: lobby, rankedClock: service);
        fast.PresenceMessages.Clear();
        fast.BeforeFlush = () => { if (fast.PresenceMessages.Count > 0) refreshed.TrySetResult(); return Task.CompletedTask; };
        if (timeout) game.Clock.Advance(TimeSpan.FromSeconds(21));
        Task finishing = timeout ? service.CheckAsync(default)
            : bob.SubmitIntent(room, "bob", "resign", CityRaw(new SurrenderCommand()));
        try
        {
            await pause.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await Task.WhenAll(slowRating.Task, fastRating.Task, refreshed.Task).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Single(fast.Snapshots);
            Assert.Equal([MessageType.EVENTS, MessageType.SNAPSHOT, MessageType.PROMPT], fast.WriteOrder);
            Assert.Single(fast.Ratings);
            Assert.Single(slow.Ratings);
            Assert.Contains(new PresenceDto("bob", SocialLobby.Lobby), fast.PresenceMessages);
        }
        finally { disconnected.Cancel(); }
        await finishing.WaitAsync(TimeSpan.FromSeconds(3));
        if (finishing is Task<CommandReceiptDto> receipt) Assert.True((await receipt).Accepted);
        await VerifyPushRecovery(game);
    }

    private sealed record RankedPushGame(CoreRuleEngine Engine, MatchClockTests.Journal Journal, LadderTests.TestClock Clock,
        InMemoryMatchSessionRegistry Registry, PlayerConnections Connections, MatchSession Session);

    private static async Task<RankedPushGame> OpenRankedPushGame()
    {
        var clock = new LadderTests.TestClock(DateTimeOffset.Parse("2026-12-11T00:00:00Z"));
        var journal = new MatchClockTests.Journal();
        var engine = new CoreRuleEngine();
        var registry = new InMemoryMatchSessionRegistry(engine, journal, NoopMatchRecoveryStore.Instance,
            NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, timeProvider: clock);
        var session = (MatchSession)await registry.GetOrCreateAsync("RANKED-PUSH",
            MatchSessionOptions.ForRanked("alice", "bob"), default);
        await MatchClockTests.OpenAsync(engine, clock, journal, session, OfficialDeckFormat.ChinaStandard20260724);
        var connections = new PlayerConnections(clock);
        connections.Register("alice", "alice");
        connections.EnterRoom("bob", "bob", session.RoomId);
        return new(engine, journal, clock, registry, connections, session);
    }

    private static async Task VerifyPushRecovery(RankedPushGame game)
    {
        var frame = MatchClockTests.Frame(game.Journal, game.Journal.Entries[^1].AuthoritativeState);
        Assert.Empty(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, game.Engine, default));
        var cold = await new InMemoryMatchSessionRegistry(game.Engine, game.Journal, new MatchClockTests.RecoveryStore(frame),
            NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, timeProvider: game.Clock)
            .GetOrCreateAsync(game.Session.RoomId, default);
        Assert.Equal(game.Session.Status, cold.Status);
        Assert.Equal(game.Session.SnapshotFor("bob").Tick, cold.SnapshotFor("bob").Tick);
    }
}
