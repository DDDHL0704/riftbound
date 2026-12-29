using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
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
        var second = Tab("second", "alice");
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
            Assert.Single(slow.Prompts);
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
        try
        {
            await pause.Started.Task.WaitAsync(HangLimit);
            Assert.Equal(2, (await bob.ListOnlinePlayers().WaitAsync(TimeSpan.FromSeconds(5))).Players.Count);
            Assert.True((await bob.SendLobbyChat("hi", "hello").WaitAsync(TimeSpan.FromSeconds(5))).Accepted);
        }
        finally { pause.Continue.TrySetResult(); }
        Assert.True((await registering).Authenticated);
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

    [Fact]
    public async Task FullSeatQueueStillDeliversClosureAfterTheLastPrompt()
    {
        var fixture = new SocialLobbyFixture(recoveryEnabled: true);
        var (admin, _) = await fixture.Register("admin");
        var pause = new PausedStoreOperation();
        var slow = new RecordingGameClient { BeforeFlush = () => pause.WaitAsync(default).AsTask() };
        var alice = fixture.Connect("alice", routeGroup: group => group.EndsWith(":player:alice", StringComparison.Ordinal)
            ? slow : null).Hub;
        Assert.True((await alice.Register("alice", SocialLobbyFixture.Key)).Authenticated);
        var id = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatch("alice")).Match.RoomId;
        var pending = Enumerable.Range(0, 32).Select(index => alice.SetStopAtEveryWindow(id, "alice", "toggle-" + index,
            JsonSerializer.SerializeToElement(new { enabled = index % 2 == 0 }))).ToArray();
        await pause.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var closing = admin.AdminEndMatch(id);
        try
        {
            Assert.Empty(fixture.Events.RoomClosedMessages);
            Assert.Null(await fixture.Sessions.FindAsync(id, default));
        }
        finally { pause.Continue.TrySetResult(); }
        await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True((await closing).Accepted);
        Assert.Equal(id, Assert.Single(fixture.Events.RoomClosedMessages).RoomId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SlowChatTabCannotBlockDeliveryToAnotherTab(bool overflow)
    {
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var pause = new PausedStoreOperation();
        fixture.ChatRecipients["alice"].BeforeChat = () => pause.WaitAsync(default).AsTask();
        var first = bob.SendLobbyChat("first", "one");
        try
        {
            await pause.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True((await bob.SendLobbyChat("second", "two").WaitAsync(TimeSpan.FromSeconds(2))).Accepted);
            Assert.Equal(bob.GetLobbyChat().Messages, fixture.ChatRecipients["bob"].LobbyMessages);
            Assert.Single(fixture.ChatRecipients["alice"].LobbyMessages);
            var context = Assert.IsType<TestHubCallerContext>(alice.Context);
            if (overflow)
            {
                for (var index = 0; index < 32; index++)
                {
                    fixture.Clock.Advance(TimeSpan.FromSeconds(11));
                    Assert.True((await bob.SendLobbyChat("more-" + index, "more")).Accepted);
                }
                Assert.True(context.Aborted);
                Assert.Equal(34, fixture.ChatRecipients["bob"].LobbyMessages.Count);
            }
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(7));
            while (!context.Aborted) await Task.Delay(20, limit.Token);
            Assert.False(Assert.IsType<TestHubCallerContext>(bob.Context).Aborted);
        }
        finally { pause.Continue.TrySetResult(); }
        Assert.True((await first).Accepted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangingRoomsQueuesClosureBehindTheOtherTabsJoined(bool addingGroup)
    {
        var fixture = new SocialLobbyFixture(recoveryEnabled: true);
        var (owner, clients) = await fixture.Register("alice");
        var room = Assert.IsType<CreatePublicMatchResultDto>(await owner.CreatePublicMatch("alice")).Match.RoomId;
        var pause = new PausedStoreOperation();
        var other = fixture.Connect("other", beforeGroupAdd: (group, token) =>
            addingGroup && group == "room:" + room ? pause.WaitAsync(token).AsTask() : Task.CompletedTask);
        Assert.True((await other.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        if (!addingGroup) other.Clients.CallerClient.BeforeJoined = () => pause.WaitAsync(default).AsTask();
        var joining = other.Hub.JoinRoom(room, "alice");
        Task<CreatePublicMatchResultDto?>? switching = null;
        try
        {
            await pause.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            switching = owner.CreatePublicMatch("alice");
            Assert.Null(await fixture.Sessions.FindAsync(room, default));
            Assert.Empty(clients.GroupClient.RoomClosedMessages);
            using var lease = fixture.Sessions.RoomOperations.TryBegin(room);
            Assert.NotNull(lease);
        }
        finally { pause.Continue.TrySetResult(); }
        await joining;
        var next = Assert.IsType<CreatePublicMatchResultDto>(await switching!);
        if (addingGroup)
        {
            Assert.Empty(other.Clients.CallerClient.JoinedMessages);
            Assert.Contains(("other", GameHub.PlayerGroup(room, "alice")), other.Groups.Removed);
        }
        else Assert.Equal(room, Assert.Single(other.Clients.CallerClient.JoinedMessages).RoomId);
        Assert.Equal(room, Assert.Single(clients.GroupClient.RoomClosedMessages).RoomId);
        await fixture.RestartFromRecovery(next.Match.RoomId);
        Assert.Equal(["alice"], (await fixture.Sessions.GetOrCreateAsync(next.Match.RoomId, default)).Players);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RankedClockQueuesSnapshotsBehindJoinedForOnlyThatSeat(bool timeout)
    {
        var game = await OpenRankedPushGame();
        var room = game.Session.RoomId;
        var joining = new RecordingHubClients();
        var pause = new PausedStoreOperation();
        joining.CallerClient.BeforeJoined = () => pause.WaitAsync(default).AsTask();
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fast = new RecordingGameClient(forwardSnapshot: _ => { received.TrySetResult(); return Task.CompletedTask; });
        var slow = new RecordingGameClient();
        var clockClients = new RecordingHubClients(group => group == GameHub.PlayerGroup(room, "alice") ? slow : fast);
        var service = new RankedMatchClock(game.Registry, game.Connections, game.Clock,
            new(TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(2)),
            new MatchTournamentAdjudicationService(new InMemoryMatchResultStore(), game.Clock),
            clockClients, NullLogger<RankedMatchClock>.Instance);
        var alice = CreateHub(joining, new RecordingGroupManager(), "alice", game.Registry,
            authenticatedHandle: "alice", playerConnections: game.Connections, clock: game.Clock, rankedClock: service);
        var entry = alice.JoinRoom(room, "alice");
        Task? checking = null;
        try
        {
            await pause.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            if (timeout) game.Clock.Advance(TimeSpan.FromSeconds(21));
            else game.Connections.Disconnect("bob");
            checking = service.CheckAsync(default);
            await received.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Empty(slow.Snapshots);
            Assert.Empty(slow.EventMessages);
        }
        finally { pause.Continue.TrySetResult(); }
        await Task.WhenAll(entry, checking!);
        Assert.Single(joining.CallerClient.JoinedMessages);
        Assert.Equal(Assert.Single(fast.Snapshots).ServerTick, Assert.Single(slow.Snapshots).ServerTick);
        Assert.Equal(timeout, !game.Session.IsUnfinished);
        await VerifyPushRecovery(game);
    }

    [Fact]
    public async Task CancelledTerminalSnapshotStillPublishesBothRatingsAndLobbyPresence()
    {
        var game = await OpenRankedPushGame();
        var room = game.Session.RoomId;
        using var disconnected = new CancellationTokenSource();
        var pause = new PausedStoreOperation();
        var slow = new RecordingGameClient(forwardSnapshot: _ => pause.WaitAsync(disconnected.Token).AsTask());
        var fast = new RecordingGameClient();
        var clients = new RecordingHubClients(group => group == GameHub.PlayerGroup(room, "alice") ? slow : fast);
        var lobby = new SocialLobby(game.Clock);
        using (await lobby.EnterAsync(default))
            Assert.True(lobby.Connect("bob", "bob", new(), game.Session));
        await GameHub.RefreshRoomPresenceAsync(lobby, clients, ["bob"]);
        Assert.Equal("BUSY", Assert.Single(fast.PresenceMessages).Status);
        var results = new InMemoryMatchResultStore();
        var bob = CreateHub(clients, new RecordingGroupManager(), "bob", game.Registry, authenticatedHandle: "bob",
            playerConnections: game.Connections, clock: game.Clock, matchResultStore: results, socialLobby: lobby);
        fast.PresenceMessages.Clear();
        var receipt = bob.SubmitIntent(room, "bob", "resign", CityRaw(new SurrenderCommand()));
        try
        {
            await pause.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Single(fast.Snapshots);
        }
        finally { disconnected.Cancel(); }
        Assert.True((await receipt.WaitAsync(TimeSpan.FromSeconds(2))).Accepted);
        Assert.Single(fast.Ratings);
        Assert.Single(slow.Ratings);
        Assert.Contains(new PresenceDto("bob", SocialLobby.Lobby), fast.PresenceMessages);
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
