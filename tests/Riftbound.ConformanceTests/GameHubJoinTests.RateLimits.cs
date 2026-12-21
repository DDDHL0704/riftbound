using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Riftbound.Api;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Fact]
    public async Task SignInLockRejectsCorrectPasswordWithoutAuthenticatingConnection()
    {
        var accounts = new InMemoryPlayerIdentityStore();
        var identity = new PlayerIdentityService(accounts);
        const string key = "valid-account-key-for-rate-limit";
        await identity.RegisterAsync("alice", key, default);
        var clock = new RateLimitTestClock();
        var limits = new InMemoryAntiCheatRateLimiter(clock, new AntiCheatRateLimitSettings(
            1, 20, TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(15),
            3, 10, TimeSpan.FromHours(1), TimeSpan.FromDays(1),
            30, TimeSpan.FromMinutes(1), 20, TimeSpan.FromSeconds(1),
            100, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(1),
            120, TimeSpan.FromMinutes(1)), NullLogger<InMemoryAntiCheatRateLimiter>.Instance);
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var hub = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "alice-connection", registry,
            playerIdentity: identity, antiCheatRateLimiter: limits);

        var failed = await hub.SignIn("alice", "wrong-account-key-for-rate-limit");
        var locked = await hub.SignIn("alice", key);

        Assert.False(failed.Authenticated);
        Assert.Equal(ErrorCodes.RateLimited, failed.Status);
        Assert.True(failed.RetryAfterSeconds > 0);
        Assert.False(locked.Authenticated);
        Assert.Equal(ErrorCodes.RateLimited, locked.Status);
        Assert.False(hub.Context.Items.ContainsKey("riftbound:signedIn"));

        clock.Advance(TimeSpan.FromMinutes(15));
        Assert.True((await hub.SignIn("alice", key)).Authenticated);
    }

    [Fact]
    public async Task RegistrationLimitRejectsBeforeCreatingAnAccount()
    {
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        var clock = new RateLimitTestClock();
        var limits = new InMemoryAntiCheatRateLimiter(clock, new AntiCheatRateLimitSettings(
            5, 20, TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(15),
            1, 10, TimeSpan.FromHours(1), TimeSpan.FromDays(1),
            30, TimeSpan.FromMinutes(1), 20, TimeSpan.FromSeconds(1),
            100, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(1),
            120, TimeSpan.FromMinutes(1)), NullLogger<InMemoryAntiCheatRateLimiter>.Instance);
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var first = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "first", registry,
            playerIdentity: identity, antiCheatRateLimiter: limits);
        var second = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "second", registry,
            playerIdentity: identity, antiCheatRateLimiter: limits);

        Assert.True((await first.Register("alice", "alice-registration-key-1234")).Authenticated);
        var rejected = await second.Register("bob", "bob-registration-key-123456");

        Assert.False(rejected.Authenticated);
        Assert.Equal(ErrorCodes.RateLimited, rejected.Status);
        Assert.True(rejected.RetryAfterSeconds > 0);
        Assert.False(await identity.IsRegisteredAsync("bob", default));
    }

    [Fact]
    public async Task RegistrationSlotIsCommittedBeforeLobbyConnectionWork()
    {
        var accounts = new InMemoryPlayerIdentityStore();
        var identity = new PlayerIdentityService(accounts);
        var clock = new RateLimitTestClock();
        var limits = new InMemoryAntiCheatRateLimiter(clock, RateLimitSettings(registrationsPerHour: 1));
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var groups = new RecordingGroupManager((_, _) =>
            Task.FromException(new InvalidOperationException("Connection dropped while joining the lobby.")));
        var hub = CreateHub(new RecordingHubClients(), groups, "first-connection", registry,
            playerIdentity: identity, playerIdentityStore: accounts,
            socialLobby: new SocialLobby(clock), antiCheatRateLimiter: limits);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            hub.Register("alice", "alice-registration-key-1234"));

        Assert.True(await identity.IsRegisteredAsync("alice", default));
        var retry = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "retry-connection", registry,
            playerIdentity: identity, playerIdentityStore: accounts,
            socialLobby: new SocialLobby(clock), antiCheatRateLimiter: limits);
        var result = await retry.Register("bob", "bob-registration-key-123456");
        Assert.Equal(ErrorCodes.RateLimited, result.Status);
        Assert.True(result.RetryAfterSeconds > 0);
        Assert.False(await identity.IsRegisteredAsync("bob", default));
    }

    [Fact]
    public async Task ExitOperationsWorkWhenTheHubMethodQuotaIsFull()
    {
        var clock = new RateLimitTestClock();
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var connections = new PlayerConnections();
        connections.Register("alice-connection", "alice", () => { });
        var quick = new InMemoryMatchmakingQueue(registry, () => "RATE-LIMIT-QUICK");
        var ranked = new RankedMatchmakingQueue(registry, new InMemoryMatchResultStore(), clock);
        var limits = new InMemoryAntiCheatRateLimiter(clock, RateLimitSettings(hubMethodsPerSecond: 1));
        var clients = new RecordingHubClients();
        var groups = new RecordingGroupManager();
        var hub = CreateHub(clients, groups, "alice-connection", registry,
            matchmakingQueue: quick, rankedQueue: ranked, playerConnections: connections,
            authenticatedHandle: "alice");
        var filter = new AntiCheatHubFilter(limits);
        using var services = new ServiceCollection().BuildServiceProvider();

        async Task<object?> InvokeAsync(string methodName, params object[] arguments)
        {
            var method = typeof(GameHub).GetMethod(methodName)!;
            var invocation = new HubInvocationContext(hub.Context, services, hub, method, arguments);
            return await filter.InvokeMethodAsync(invocation, async context => context.HubMethodName switch
            {
                nameof(GameHub.LeaveRoom) => await LeaveRoomAsync(),
                nameof(GameHub.CancelMatchmaking) => await hub.CancelMatchmaking("alice"),
                nameof(GameHub.CancelRankedMatchmaking) => await hub.CancelRankedMatchmaking("alice"),
                nameof(GameHub.SignOut) => await SignOutAsync(),
                _ => throw new InvalidOperationException($"Unexpected method {context.HubMethodName}.")
            });
        }

        Assert.Equal(MatchmakingStates.Queued, (await hub.EnqueueMatchmaking("alice", await QueueDeckAsync())).State);
        limits.TryHubMethod("alice-connection", "unknown", "CountedMethod");
        await InvokeAsync(nameof(GameHub.CancelMatchmaking), "alice");
        Assert.Equal(MatchmakingStates.Cancelled, Assert.IsType<MatchmakingStatusDto>(
            clients.CallerClient.MatchmakingMessages.Last().Payload).State);
        Assert.False(limits.TryHubMethod("alice-connection", "unknown", "CountedMethod").Allowed);

        Assert.Equal(MatchmakingStates.Queued, (await hub.EnqueueRankedMatchmaking("alice", await QueueDeckAsync())).State);
        await InvokeAsync(nameof(GameHub.CancelRankedMatchmaking), "alice");
        Assert.Equal(MatchmakingStates.Cancelled, Assert.IsType<MatchmakingStatusDto>(
            clients.CallerClient.MatchmakingMessages.Last().Payload).State);
        Assert.False(limits.TryHubMethod("alice-connection", "unknown", "CountedMethod").Allowed);

        await registry.GetOrCreatePlayerRoomAsync("LEAVE-RATE-LIMIT", default);
        await hub.JoinRoom("LEAVE-RATE-LIMIT", "alice");
        Assert.True(connections.IsInRoom("alice", "LEAVE-RATE-LIMIT"));
        await InvokeAsync(nameof(GameHub.LeaveRoom));
        Assert.False(connections.IsInRoom("alice", "LEAVE-RATE-LIMIT"));
        Assert.False(limits.TryHubMethod("alice-connection", "unknown", "CountedMethod").Allowed);

        async Task<object?> LeaveRoomAsync() { await hub.LeaveRoom(); return null; }
        async Task<object?> SignOutAsync() { await hub.SignOut(); return null; }
        await InvokeAsync(nameof(GameHub.SignOut));
        Assert.False(connections.IsRegisteredConnection("alice-connection"));
        Assert.False(hub.Context.Items.ContainsKey("riftbound:authenticatedHandle"));
    }

    [Fact]
    public async Task RepeatedRoomAndQueueExitsReturnWithoutAcquiringLocksOrSendingUpdates()
    {
        const string roomId = "EXIT-NO-OP";
        const string connectionId = "alice-connection";
        var clock = new RateLimitTestClock();
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var connections = new PlayerConnections();
        connections.Register(connectionId, "alice");
        var clients = new RecordingHubClients();
        var groups = new RecordingGroupManager();
        var hub = CreateHub(clients, groups, connectionId, registry,
            matchmakingQueue: new InMemoryMatchmakingQueue(registry),
            rankedQueue: new RankedMatchmakingQueue(registry, new InMemoryMatchResultStore(), clock),
            playerConnections: connections, authenticatedHandle: "alice");
        var deck = await QueueDeckAsync();
        Assert.Equal(MatchmakingStates.Queued, (await hub.EnqueueMatchmaking("alice", deck)).State);
        Assert.Equal(MatchmakingStates.Cancelled, (await hub.CancelMatchmaking("alice")).State);
        Assert.Equal(MatchmakingStates.Queued, (await hub.EnqueueRankedMatchmaking("alice", deck)).State);
        Assert.Equal(MatchmakingStates.Cancelled, (await hub.CancelRankedMatchmaking("alice")).State);
        await registry.GetOrCreatePlayerRoomAsync(roomId, default);
        await hub.JoinRoom(roomId, "alice");
        Assert.True(connections.LeaveRoom(connectionId, roomId));
        var sent = clients.CallerClient.MatchmakingMessages.Count;
        var groupRemovals = groups.Removed.Count;

        using var account = await registry.AccountOperations.BeginAsync(default, "alice");
        using var room = await registry.RoomOperations.BeginAsync(default, roomId);
        Assert.Equal(MatchmakingStates.Idle, (await hub.CancelMatchmaking("alice").WaitAsync(TimeSpan.FromSeconds(5))).State);
        Assert.Equal(MatchmakingStates.Idle, (await hub.CancelRankedMatchmaking("alice").WaitAsync(TimeSpan.FromSeconds(5))).State);
        await hub.LeaveRoom().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(sent, clients.CallerClient.MatchmakingMessages.Count);
        Assert.Equal(groupRemovals, groups.Removed.Count);
        Assert.Empty(clients.GroupClient.RoomClosedMessages);
    }

    [Fact]
    public async Task SigningOutOneTabKeepsAnotherTabsQueueEntryAndItCanStillMatch()
    {
        var clock = new RateLimitTestClock();
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var connections = new PlayerConnections();
        connections.Register("alice-tab-a", "alice");
        connections.Register("alice-tab-b", "alice");
        var lobby = new SocialLobby(clock);
        var aliceClients = new RecordingHubClients();
        var aliceOtherTabClients = new RecordingHubClients();
        using (await lobby.EnterAsync(default))
        {
            await lobby.ConnectAsync("alice", "alice-tab-a", aliceClients);
            await lobby.ConnectAsync("alice", "alice-tab-b", aliceOtherTabClients);
        }

        var quick = new InMemoryMatchmakingQueue(registry, () => "SIGNOUT-OTHER-TAB");
        var aliceTabA = CreateHub(aliceClients, new RecordingGroupManager(), "alice-tab-a", registry,
            matchmakingQueue: quick, playerConnections: connections, authenticatedHandle: "alice", socialLobby: lobby);
        var aliceTabB = CreateHub(aliceOtherTabClients, new RecordingGroupManager(), "alice-tab-b", registry,
            matchmakingQueue: quick, playerConnections: connections, authenticatedHandle: "alice", socialLobby: lobby);
        aliceTabA.Context.Items["riftbound:registeredAccount"] = "alice";
        aliceTabB.Context.Items["riftbound:registeredAccount"] = "alice";

        Assert.Equal(MatchmakingStates.Queued, (await aliceTabA.EnqueueMatchmaking("alice", await QueueDeckAsync())).State);
        await aliceTabB.SignOut();

        Assert.False(connections.IsRegisteredConnection("alice-tab-b"));
        Assert.True(connections.IsRegisteredConnection("alice-tab-a"));
        Assert.Equal("MATCHMAKING", lobby.Status("alice"));

        connections.Register("bob-tab", "bob");
        var bobClients = new RecordingHubClients();
        using (await lobby.EnterAsync(default)) await lobby.ConnectAsync("bob", "bob-tab", bobClients);
        var bob = CreateHub(bobClients, new RecordingGroupManager(), "bob-tab", registry,
            matchmakingQueue: quick, playerConnections: connections, authenticatedHandle: "bob", socialLobby: lobby);
        bob.Context.Items["riftbound:registeredAccount"] = "bob";

        var paired = await bob.EnqueueMatchmaking("bob", await QueueDeckAsync());
        Assert.Equal(MatchmakingStates.Matched, paired.State);
        Assert.Equal("alice", paired.OpponentPlayerId);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LastWaitingPageLeavingRemovesQuickOrRankedEntry(bool ranked, bool signOut)
    {
        var fixture = new WaitingPagesFixture(ranked);
        var aliceWaiting = await fixture.ConnectAsync("alice-waiting", "alice");
        await fixture.ConnectAsync("alice-online", "alice");
        await fixture.EnqueueAsync(aliceWaiting, "alice", ranked);

        await fixture.LeaveAsync(aliceWaiting, signOut);
        var bob = await fixture.ConnectAsync("bob", "bob");
        var result = await fixture.EnqueueAsync(bob, "bob", ranked);

        Assert.Equal(MatchmakingStates.Queued, result.State);
        Assert.Null(await fixture.Queue.MatchWaitingAsync(default));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task NonWaitingPageLeavingKeepsQuickOrRankedEntry(bool ranked, bool signOut)
    {
        var fixture = new WaitingPagesFixture(ranked);
        var aliceWaiting = await fixture.ConnectAsync("alice-waiting", "alice");
        var aliceOnline = await fixture.ConnectAsync("alice-online", "alice");
        await fixture.EnqueueAsync(aliceWaiting, "alice", ranked);

        await fixture.LeaveAsync(aliceOnline, signOut);
        var bob = await fixture.ConnectAsync("bob", "bob");
        var result = await fixture.EnqueueAsync(bob, "bob", ranked);

        Assert.Equal(MatchmakingStates.Matched, result.State);
        Assert.Equal("alice", result.OpponentPlayerId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WaitingPageCanMatchAndReceiveNoticeAfterAnotherWaitingPageDisconnects(bool ranked)
    {
        var fixture = new WaitingPagesFixture(ranked);
        var aliceFirst = await fixture.ConnectAsync("alice-first", "alice");
        var aliceSecond = await fixture.ConnectAsync("alice-second", "alice");
        await fixture.EnqueueAsync(aliceFirst, "alice", ranked);
        await fixture.EnqueueAsync(aliceSecond, "alice", ranked);

        await fixture.LeaveAsync(aliceFirst, signOut: false);
        var bob = await fixture.ConnectAsync("bob", "bob");
        var result = await fixture.EnqueueAsync(bob, "bob", ranked);

        Assert.Equal(MatchmakingStates.Matched, result.State);
        Assert.Equal("alice", result.OpponentPlayerId);
        Assert.Contains(fixture.AccountGroup.MatchmakingMessages, message =>
            Assert.IsType<MatchmakingStatusDto>(message.Payload).State == MatchmakingStates.Matched);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BothWaitingPagesLeavingRemovesQuickOrRankedEntry(bool ranked)
    {
        var fixture = new WaitingPagesFixture(ranked);
        var aliceFirst = await fixture.ConnectAsync("alice-first", "alice");
        var aliceSecond = await fixture.ConnectAsync("alice-second", "alice");
        await fixture.EnqueueAsync(aliceFirst, "alice", ranked);
        await fixture.EnqueueAsync(aliceSecond, "alice", ranked);

        await fixture.LeaveAsync(aliceFirst, signOut: false);
        await fixture.LeaveAsync(aliceSecond, signOut: false);
        var bob = await fixture.ConnectAsync("bob", "bob");
        var bobResult = await fixture.EnqueueAsync(bob, "bob", ranked);

        Assert.Equal(MatchmakingStates.Queued, bobResult.State);
        Assert.Null(await fixture.Queue.MatchWaitingAsync(default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AlreadyCancelledConnectionCannotCreateQueueEntry(bool ranked)
    {
        var fixture = new WaitingPagesFixture(ranked);
        using var disconnected = new CancellationTokenSource();
        disconnected.Cancel();

        var result = await fixture.Queue.EnqueueAsync("alice", "already-disconnected", disconnected.Token);
        Assert.Equal(MatchmakingStates.Idle, result.State);

        var bob = await fixture.ConnectAsync("bob", "bob");
        var bobResult = await fixture.EnqueueAsync(bob, "bob", ranked);
        Assert.Equal(MatchmakingStates.Queued, bobResult.State);
        Assert.Null(await fixture.Queue.MatchWaitingAsync(default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealSignalRQueueMembershipBelongsToWaitingPages(bool ranked)
    {
        await using var server = await MatchmakingSignalRServer.StartAsync();
        var deck = await QueueDeckAsync();

        // The only waiting page leaves while another page remains online. It must not form a ghost pair.
        var signOutWaiter = await server.RegisterAsync("aliceghost1");
        var onlineOnly = await server.SignInAsync("aliceghost1");
        Assert.Equal(MatchmakingStates.Queued, await QueueAsync(signOutWaiter, "aliceghost1"));
        await signOutWaiter.InvokeAsync("SignOut");
        var signOutOpponent = await server.RegisterAsync("bobghost01");
        Assert.Equal(MatchmakingStates.Queued, await QueueAsync(signOutOpponent, "bobghost01"));
        await signOutOpponent.DisposeAsync();
        await server.WaitForDisconnectAsync("bobghost01", remainingConnections: 0);
        await onlineOnly.DisposeAsync();

        var disconnectedWaiter = await server.RegisterAsync("aliceghost2");
        var secondOnlineOnly = await server.SignInAsync("aliceghost2");
        Assert.Equal(MatchmakingStates.Queued, await QueueAsync(disconnectedWaiter, "aliceghost2"));
        await disconnectedWaiter.DisposeAsync();
        await server.WaitForDisconnectAsync("aliceghost2", remainingConnections: 1);
        var disconnectOpponent = await server.RegisterAsync("bobghost02");
        Assert.Equal(MatchmakingStates.Queued, await QueueAsync(disconnectOpponent, "bobghost02"));
        await disconnectOpponent.DisposeAsync();
        await server.WaitForDisconnectAsync("bobghost02", remainingConnections: 0);
        await secondOnlineOnly.DisposeAsync();

        // A page that never waited may leave without removing the waiting page's membership.
        var waitingPage = await server.RegisterAsync("alicewait01");
        var nonWaitingPage = await server.SignInAsync("alicewait01");
        Assert.Equal(MatchmakingStates.Queued, await QueueAsync(waitingPage, "alicewait01"));
        await nonWaitingPage.InvokeAsync("SignOut");
        var waitingOpponent = await server.RegisterAsync("bobwait001");
        Assert.Equal(MatchmakingStates.Matched, await QueueAsync(waitingOpponent, "bobwait001"));
        Assert.Equal(MatchmakingStates.Matched, await waitingPage.WaitForMatchAsync());
        await waitingPage.DisposeAsync();
        await waitingOpponent.DisposeAsync();

        var waitingAfterDisconnect = await server.RegisterAsync("alicewait02");
        var disconnectOnlyPage = await server.SignInAsync("alicewait02");
        Assert.Equal(MatchmakingStates.Queued, await QueueAsync(waitingAfterDisconnect, "alicewait02"));
        await disconnectOnlyPage.DisposeAsync();
        await server.WaitForDisconnectAsync("alicewait02", remainingConnections: 1);
        var disconnectOnlyOpponent = await server.RegisterAsync("bobwait002");
        Assert.Equal(MatchmakingStates.Matched, await QueueAsync(disconnectOnlyOpponent, "bobwait002"));
        Assert.Equal(MatchmakingStates.Matched, await waitingAfterDisconnect.WaitForMatchAsync());
        await waitingAfterDisconnect.DisposeAsync();
        await disconnectOnlyOpponent.DisposeAsync();

        // Both pages can wait. Leaving one retains the other, which receives the match push.
        var firstWaiter = await server.RegisterAsync("aliceboth1");
        var secondWaiter = await server.SignInAsync("aliceboth1");
        Assert.Equal(MatchmakingStates.Queued, await QueueAsync(firstWaiter, "aliceboth1"));
        Assert.Equal(MatchmakingStates.Queued, await QueueAsync(secondWaiter, "aliceboth1"));
        await firstWaiter.DisposeAsync();
        await server.WaitForDisconnectAsync("aliceboth1", remainingConnections: 1);
        var bothWaitingOpponent = await server.RegisterAsync("bobboth001");
        Assert.Equal(MatchmakingStates.Matched, await QueueAsync(bothWaitingOpponent, "bobboth001"));
        Assert.Equal(MatchmakingStates.Matched, await secondWaiter.WaitForMatchAsync());
        await secondWaiter.DisposeAsync();
        await bothWaitingOpponent.DisposeAsync();

        // Once every waiting page leaves, a later player remains queued without matching.
        var lastFirst = await server.RegisterAsync("alicelast01");
        var lastSecond = await server.SignInAsync("alicelast01");
        Assert.Equal(MatchmakingStates.Queued, await QueueAsync(lastFirst, "alicelast01"));
        Assert.Equal(MatchmakingStates.Queued, await QueueAsync(lastSecond, "alicelast01"));
        await lastFirst.DisposeAsync();
        await lastSecond.DisposeAsync();
        await server.WaitForDisconnectAsync("alicelast01", remainingConnections: 0);
        var lastOpponent = await server.RegisterAsync("boblast001");
        Assert.Equal(MatchmakingStates.Queued, await QueueAsync(lastOpponent, "boblast001"));
        await lastOpponent.DisposeAsync();

        async Task<string> QueueAsync(SignalRJsonClient client, string handle)
        {
            var result = await client.InvokeAsync("Enqueue" + (ranked ? "RankedMatchmaking" : "Matchmaking"), handle, deck);
            return result.GetProperty("state").GetString()!;
        }
    }

    private sealed class WaitingPagesFixture
    {
        private readonly bool ranked;
        private readonly RateLimitTestClock clock = new();
        private readonly PlayerConnections connections = new();
        private readonly InMemoryMatchSessionRegistry sessions = new(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        private readonly SocialLobby lobby;
        private readonly IMatchmakingQueue quick;
        private readonly RankedMatchmakingQueue rankedQueue;

        public WaitingPagesFixture(bool ranked)
        {
            this.ranked = ranked;
            lobby = new SocialLobby(clock);
            quick = new InMemoryMatchmakingQueue(sessions, () => "WAITING-PAGE-QUICK",
                playerConnections: connections);
            rankedQueue = new RankedMatchmakingQueue(sessions, new InMemoryMatchResultStore(), clock,
                () => "WAITING-PAGE-RANKED", playerConnections: connections);
            Queue = ranked ? rankedQueue : quick;
        }

        public IMatchmakingQueue Queue { get; }
        public RecordingGameClient AccountGroup { get; } = new();

        public async Task<GameHub> ConnectAsync(string connectionId, string handle)
        {
            connections.Register(connectionId, handle);
            var clients = new RecordingHubClients(_ => AccountGroup);
            using (await lobby.EnterAsync(default))
                await lobby.ConnectAsync(handle, connectionId, clients);
            var hub = CreateHub(clients, new RecordingGroupManager(), connectionId, sessions,
                matchmakingQueue: ranked ? null : quick,
                playerConnections: connections,
                authenticatedHandle: handle,
                rankedQueue: ranked ? rankedQueue : null,
                clock: clock,
                socialLobby: lobby);
            hub.Context.Items["riftbound:registeredAccount"] = handle;
            return hub;
        }

        public async Task<MatchmakingStatusDto> EnqueueAsync(GameHub hub, string handle, bool rankedQueue)
        {
            return rankedQueue
                ? await hub.EnqueueRankedMatchmaking(handle, await QueueDeckAsync())
                : await hub.EnqueueMatchmaking(handle, await QueueDeckAsync());
        }

        public Task LeaveAsync(GameHub hub, bool signOut) => signOut
            ? hub.SignOut()
            : hub.OnDisconnectedAsync(null);
    }

    private sealed class MatchmakingSignalRServer : IAsyncDisposable
    {
        private readonly WebApplication app;
        private MatchmakingSignalRServer(WebApplication app, string address)
        {
            this.app = app;
            Address = address;
        }

        public string Address { get; }

        public static async Task<MatchmakingSignalRServer> StartAsync()
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            var clock = TimeProvider.System;
            var sessions = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
            var connections = new PlayerConnections();
            var identityStore = new InMemoryPlayerIdentityStore();
            var results = new InMemoryMatchResultStore();
            var lobby = new SocialLobby(clock);
            var queue = new InMemoryMatchmakingQueue(sessions, () => "REAL-QUICK-" + Guid.NewGuid().ToString("N"),
                playerConnections: connections);
            var rankedQueue = new RankedMatchmakingQueue(sessions, results, clock,
                () => "REAL-RANKED-" + Guid.NewGuid().ToString("N"), playerConnections: connections);

            builder.Services.AddSingleton<TimeProvider>(clock);
            builder.Services.AddSingleton<IMatchSessionRegistry>(sessions);
            builder.Services.AddSingleton<IPlayerIdentityStore>(identityStore);
            builder.Services.AddSingleton<PlayerIdentityService>();
            builder.Services.AddSingleton<PlayerConnections>(connections);
            builder.Services.AddSingleton<IMatchResultStore>(results);
            builder.Services.AddSingleton<ILadderStore>(results);
            builder.Services.AddSingleton<SocialLobby>(lobby);
            builder.Services.AddSingleton<IMatchmakingQueue>(queue);
            builder.Services.AddSingleton<RankedMatchmakingQueue>(rankedQueue);
            builder.Services.AddSignalR();

            var app = builder.Build();
            app.UseWebSockets();
            app.MapHub<GameHub>("/hubs/game");
            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>().Features
                .Get<IServerAddressesFeature>()!.Addresses.Single();
            return new(app, address);
        }

        public async Task<SignalRJsonClient> RegisterAsync(string handle)
        {
            var client = await SignalRJsonClient.ConnectAsync(Address);
            var key = "network-match-key-" + handle;
            var result = await client.InvokeAsync("Register", handle, key);
            Assert.True(result.GetProperty("authenticated").GetBoolean(), result.ToString());
            var results = app.Services.GetRequiredService<IMatchResultStore>();
            for (var index = 0; index < 3; index++)
                await results.RecordMatchResultAsync(new($"eligibility-{handle}-{index}",
                    [new(handle, "P1", 8, true), new($"practice-{index}", "P2", 0, false)],
                    handle, DateTimeOffset.UtcNow, MatchModes.Quick), default);
            return client;
        }

        public async Task<SignalRJsonClient> SignInAsync(string handle)
        {
            var client = await SignalRJsonClient.ConnectAsync(Address);
            var result = await client.InvokeAsync("SignIn", handle, "network-match-key-" + handle);
            Assert.True(result.GetProperty("authenticated").GetBoolean(), result.ToString());
            return client;
        }

        public async Task WaitForDisconnectAsync(string handle, int remainingConnections)
        {
            // The WebSocket close handshake can finish before the Hub handles disconnection.
            var connections = app.Services.GetRequiredService<PlayerConnections>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (connections.ConnectionIdsFor(handle).Length != remainingConnections)
                await Task.Delay(TimeSpan.FromMilliseconds(10), timeout.Token);

            // Disconnect removes the connection before finishing queue cleanup under this lock.
            var sessions = app.Services.GetRequiredService<IMatchSessionRegistry>();
            using var account = await sessions.AccountOperations.BeginAsync(timeout.Token, handle);
        }

        public ValueTask DisposeAsync() => app.DisposeAsync();
    }

    private sealed class SignalRJsonClient : IAsyncDisposable
    {
        private readonly ClientWebSocket socket;
        private readonly Channel<JsonElement> incoming = Channel.CreateUnbounded<JsonElement>();
        private readonly List<JsonElement> pending = [];
        private readonly CancellationTokenSource lifetime = new(TimeSpan.FromSeconds(30));
        private Task? reader;
        private int invocationNumber;

        private SignalRJsonClient(ClientWebSocket socket) => this.socket = socket;

        public static async Task<SignalRJsonClient> ConnectAsync(string httpAddress)
        {
            var socket = new ClientWebSocket();
            var address = new UriBuilder(httpAddress) { Scheme = "ws", Path = "/hubs/game" }.Uri;
            await socket.ConnectAsync(address, CancellationToken.None);
            var client = new SignalRJsonClient(socket);
            await client.SendAsync("{\"protocol\":\"json\",\"version\":1}");
            using var handshake = await client.ReceiveOneAsync();
            Assert.False(handshake.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind != JsonValueKind.Null, handshake.RootElement.ToString());
            client.reader = Task.Run(client.ReadLoopAsync);
            return client;
        }

        public async Task<JsonElement> InvokeAsync(string target, params object[] arguments)
        {
            var invocationId = Interlocked.Increment(ref invocationNumber).ToString();
            var invocation = JsonSerializer.Serialize(new
            {
                type = 1,
                invocationId,
                target,
                arguments
            });
            await SendAsync(invocation);

            while (true)
            {
                var message = await incoming.Reader.ReadAsync(lifetime.Token);
                if (message.TryGetProperty("type", out var type) && type.GetInt32() == 3
                    && message.TryGetProperty("invocationId", out var id) && id.GetString() == invocationId)
                {
                    if (message.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
                        throw new InvalidOperationException(error.GetString());
                    return message.TryGetProperty("result", out var result) ? result : default;
                }
                pending.Add(message);
            }
        }

        public async Task<string> WaitForMatchAsync()
        {
            var until = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (DateTime.UtcNow < until)
            {
                for (var index = 0; index < pending.Count; index++)
                {
                    if (TryReadMatchedState(pending[index]) is { } bufferedState)
                    {
                        pending.RemoveAt(index);
                        return bufferedState;
                    }
                }
                var message = await incoming.Reader.ReadAsync(lifetime.Token);
                if (TryReadMatchedState(message) is { } state) return state;
                pending.Add(message);
            }
            throw new TimeoutException("The still-waiting SignalR page did not receive MATCHED.");
        }

        private static string? TryReadMatchedState(JsonElement message)
        {
            if (message.TryGetProperty("type", out var type) && type.GetInt32() == 1
                && message.TryGetProperty("target", out var target) && target.GetString() == "Matchmaking"
                && message.TryGetProperty("arguments", out var arguments)
                && arguments.ValueKind == JsonValueKind.Array && arguments.GetArrayLength() > 0
                && arguments[0].TryGetProperty("payload", out var payload)
                && payload.TryGetProperty("state", out var state)
                && state.GetString() == MatchmakingStates.Matched)
                return state.GetString();
            return null;
        }

        private async Task SendAsync(string json)
        {
            var bytes = Encoding.UTF8.GetBytes(json + '\u001e');
            await socket.SendAsync(bytes, WebSocketMessageType.Text, true, lifetime.Token);
        }

        private async Task ReadLoopAsync()
        {
            var buffer = new byte[8192];
            var pendingText = new StringBuilder();
            try
            {
                while (!lifetime.IsCancellationRequested && socket.State == WebSocketState.Open)
                {
                    var received = await socket.ReceiveAsync(buffer, lifetime.Token);
                    if (received.MessageType == WebSocketMessageType.Close) break;
                    pendingText.Append(Encoding.UTF8.GetString(buffer, 0, received.Count));
                    while (pendingText.ToString().IndexOf('\u001e') is var separator && separator >= 0)
                    {
                        var frame = pendingText.ToString(0, separator);
                        pendingText.Remove(0, separator + 1);
                        using var document = JsonDocument.Parse(frame);
                        incoming.Writer.TryWrite(document.RootElement.Clone());
                    }
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (WebSocketException) { }
            finally
            {
                incoming.Writer.TryComplete();
            }
        }

        private async Task<JsonDocument> ReceiveOneAsync()
        {
            var buffer = new byte[4096];
            using var received = new MemoryStream();
            while (true)
            {
                var result = await socket.ReceiveAsync(buffer, lifetime.Token);
                received.Write(buffer, 0, result.Count);
                var bytes = received.ToArray();
                var end = Array.IndexOf(bytes, (byte)0x1e);
                if (end >= 0) return JsonDocument.Parse(bytes.AsMemory(0, end));
            }
        }

        public async ValueTask DisposeAsync()
        {
            lifetime.Cancel();
            if (socket.State == WebSocketState.Open)
            {
                try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "test complete", CancellationToken.None); }
                catch (WebSocketException) { socket.Abort(); }
            }
            socket.Dispose();
            if (reader is not null)
            {
                try { await reader; }
                catch (OperationCanceledException) { }
            }
            lifetime.Dispose();
        }
    }

    private sealed class RateLimitTestClock : TimeProvider
    {
        private DateTimeOffset utcNow = DateTimeOffset.Parse("2026-12-13T00:00:00Z");
        private long timestamp;

        public override DateTimeOffset GetUtcNow() => utcNow;
        public override long GetTimestamp() => timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public void Advance(TimeSpan duration)
        {
            utcNow += duration;
            timestamp += duration.Ticks;
        }
    }

    private static AntiCheatRateLimitSettings RateLimitSettings(int registrationsPerHour = 3,
        int hubMethodsPerSecond = 20) => new(
        5, 20, TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(15),
        registrationsPerHour, 10, TimeSpan.FromHours(1), TimeSpan.FromDays(1),
        30, TimeSpan.FromMinutes(1), hubMethodsPerSecond, TimeSpan.FromSeconds(1),
        100, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(1),
        120, TimeSpan.FromMinutes(1));
}
