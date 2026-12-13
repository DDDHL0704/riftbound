using Microsoft.Extensions.Logging.Abstractions;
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
}
