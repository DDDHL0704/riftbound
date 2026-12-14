using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.SignalR;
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
            30, TimeSpan.FromMinutes(1), 10, TimeSpan.FromSeconds(1),
            50, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(1),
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
            30, TimeSpan.FromMinutes(1), 10, TimeSpan.FromSeconds(1),
            50, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(1),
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
        var quick = new InMemoryMatchmakingQueue(registry, () => "RATE-LIMIT-QUICK", connections);
        var ranked = new RankedMatchmakingQueue(registry, new InMemoryMatchResultStore(), clock, connections);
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

        Assert.Equal(MatchmakingStates.Queued, (await hub.EnqueueMatchmaking("alice")).State);
        limits.TryHubMethod("alice-connection", "unknown", "CountedMethod");
        await InvokeAsync(nameof(GameHub.CancelMatchmaking), "alice");
        Assert.Equal(MatchmakingStates.Cancelled, Assert.IsType<MatchmakingStatusDto>(
            clients.CallerClient.MatchmakingMessages.Last().Payload).State);
        Assert.False(limits.TryHubMethod("alice-connection", "unknown", "CountedMethod").Allowed);

        Assert.Equal(MatchmakingStates.Queued, (await hub.EnqueueRankedMatchmaking("alice")).State);
        await InvokeAsync(nameof(GameHub.CancelRankedMatchmaking), "alice");
        Assert.Equal(MatchmakingStates.Cancelled, Assert.IsType<MatchmakingStatusDto>(
            clients.CallerClient.MatchmakingMessages.Last().Payload).State);
        Assert.False(limits.TryHubMethod("alice-connection", "unknown", "CountedMethod").Allowed);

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

        var quick = new InMemoryMatchmakingQueue(registry, () => "SIGNOUT-OTHER-TAB", connections);
        var aliceTabA = CreateHub(aliceClients, new RecordingGroupManager(), "alice-tab-a", registry,
            matchmakingQueue: quick, playerConnections: connections, authenticatedHandle: "alice", socialLobby: lobby);
        var aliceTabB = CreateHub(aliceOtherTabClients, new RecordingGroupManager(), "alice-tab-b", registry,
            matchmakingQueue: quick, playerConnections: connections, authenticatedHandle: "alice", socialLobby: lobby);
        aliceTabA.Context.Items["riftbound:registeredAccount"] = "alice";
        aliceTabB.Context.Items["riftbound:registeredAccount"] = "alice";

        Assert.Equal(MatchmakingStates.Queued, (await aliceTabA.EnqueueMatchmaking("alice")).State);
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

        var paired = await bob.EnqueueMatchmaking("bob");
        Assert.Equal(MatchmakingStates.Matched, paired.State);
        Assert.Equal("alice", paired.OpponentPlayerId);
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
        int hubMethodsPerSecond = 10) => new(
        5, 20, TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(15),
        registrationsPerHour, 10, TimeSpan.FromHours(1), TimeSpan.FromDays(1),
        30, TimeSpan.FromMinutes(1), hubMethodsPerSecond, TimeSpan.FromSeconds(1),
        50, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(1),
        120, TimeSpan.FromMinutes(1));
}
