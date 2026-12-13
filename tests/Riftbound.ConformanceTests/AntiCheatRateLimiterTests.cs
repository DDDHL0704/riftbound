using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using System.Threading.RateLimiting;
using Riftbound.Api;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class AntiCheatRateLimiterTests
{
    [Fact]
    public void LoginAccountAndIpLocksStartAtTheirConfiguredThresholdsAndExpire()
    {
        var clock = new RateLimitClock();
        var limits = CreateLimiter(clock, accountFailures: 3, ipFailures: 2);

        Assert.Equal(0, limits.RecordLoginFailure("alice", "192.0.2.1"));
        Assert.True(limits.RecordLoginFailure("bob", "192.0.2.1") > 0);
        Assert.Equal(0, limits.RecordLoginFailure("alice", "192.0.2.2"));
        Assert.True(limits.RecordLoginFailure("alice", "192.0.2.3") > 0);
        Assert.True(limits.LoginRetryAfterSeconds("alice", "192.0.2.4") > 0);
        Assert.True(limits.LoginRetryAfterSeconds("charlie", "192.0.2.1") > 0);
        Assert.Equal(0, limits.LoginRetryAfterSeconds("charlie", "192.0.2.4"));

        clock.Advance(TimeSpan.FromMinutes(15));
        Assert.Equal(0, limits.LoginRetryAfterSeconds("alice", "192.0.2.1"));
        Assert.Equal(0, limits.RecordLoginFailure("alice", "192.0.2.1"));
    }

    [Fact]
    public void RegistrationReservationsEnforceHourlyAndDailyLimitsPerIp()
    {
        var clock = new RateLimitClock();
        var limits = CreateLimiter(clock, registrationsPerHour: 2, registrationsPerDay: 3);

        using (var first = limits.ReserveRegistration("192.0.2.1", out var firstWait))
        {
            Assert.NotNull(first);
            Assert.Equal(0, firstWait);
            first!.Complete(registered: true);
        }
        using (var second = limits.ReserveRegistration("192.0.2.1", out var secondWait))
        {
            Assert.NotNull(second);
            Assert.Equal(0, secondWait);
            second!.Complete(registered: true);
        }

        Assert.Null(limits.ReserveRegistration("192.0.2.1", out var retryAfter));
        Assert.InRange(retryAfter, 1, 3600);
        using (var otherIp = limits.ReserveRegistration("192.0.2.2", out var otherIpWait))
        {
            Assert.NotNull(otherIp);
            Assert.Equal(0, otherIpWait);
        }

        clock.Advance(TimeSpan.FromHours(1));
        using var afterHour = limits.ReserveRegistration("192.0.2.1", out var afterHourWait);
        Assert.NotNull(afterHour);
        Assert.Equal(0, afterHourWait);

        var dailyLimits = CreateLimiter(clock, registrationsPerHour: 5, registrationsPerDay: 2);
        for (var registrationIndex = 0; registrationIndex < 2; registrationIndex++)
        {
            using var reservation = dailyLimits.ReserveRegistration("192.0.2.3", out var wait);
            Assert.NotNull(reservation);
            Assert.Equal(0, wait);
            reservation!.Complete(registered: true);
        }
        Assert.Null(dailyLimits.ReserveRegistration("192.0.2.3", out var dailyWait));
        Assert.InRange(dailyWait, 1, 86400);
        clock.Advance(TimeSpan.FromDays(1));
        using var afterDay = dailyLimits.ReserveRegistration("192.0.2.3", out var afterDayWait);
        Assert.NotNull(afterDay);
        Assert.Equal(0, afterDayWait);
    }

    [Fact]
    public void HubMethodThresholdsArePerConnectionAndExcessCanDisconnect()
    {
        var clock = new RateLimitClock();
        var limits = CreateLimiter(clock, hubMethodsPerSecond: 2, hubMethodsPerTenSeconds: 3,
            disconnectAfter: TimeSpan.FromSeconds(2));

        Assert.True(limits.TryHubMethod("connection-a", "192.0.2.1", "JoinRoom").Allowed);
        Assert.True(limits.TryHubMethod("connection-a", "192.0.2.1", "SendChat").Allowed);
        Assert.False(limits.TryHubMethod("connection-a", "192.0.2.1", "InvitePlayer").Allowed);
        Assert.True(limits.TryHubMethod("connection-b", "192.0.2.1", "JoinRoom").Allowed);

        var tenSecondLimits = CreateLimiter(clock, hubMethodsPerSecond: 10, hubMethodsPerTenSeconds: 3);
        Assert.True(tenSecondLimits.TryHubMethod("window", "192.0.2.3", "JoinRoom").Allowed);
        Assert.True(tenSecondLimits.TryHubMethod("window", "192.0.2.3", "SendChat").Allowed);
        Assert.True(tenSecondLimits.TryHubMethod("window", "192.0.2.3", "InvitePlayer").Allowed);
        Assert.False(tenSecondLimits.TryHubMethod("window", "192.0.2.3", "InvitePlayer").Allowed);

        var intermittent = CreateLimiter(clock, hubMethodsPerSecond: 1, hubMethodsPerTenSeconds: 50,
            disconnectAfter: TimeSpan.FromSeconds(60));
        for (var interval = 0; interval < 7; interval++)
        {
            Assert.True(intermittent.TryHubMethod("intermittent", "192.0.2.8", "JoinRoom").Allowed);
            var rejected = intermittent.TryHubMethod("intermittent", "192.0.2.8", "JoinRoom");
            Assert.False(rejected.Allowed);
            Assert.False(rejected.Disconnect);
            clock.Advance(TimeSpan.FromSeconds(9));
        }

        var sustained = CreateLimiter(clock, hubMethodsPerSecond: 10, hubMethodsPerTenSeconds: 1,
            hubMethodWindow: TimeSpan.FromMinutes(2), disconnectAfter: TimeSpan.FromSeconds(2));
        Assert.True(sustained.TryHubMethod("busy", "192.0.2.9", "JoinRoom").Allowed);
        Assert.False(sustained.TryHubMethod("busy", "192.0.2.9", "JoinRoom").Disconnect);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(sustained.TryHubMethod("busy", "192.0.2.9", "JoinRoom").Disconnect);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(sustained.TryHubMethod("busy", "192.0.2.9", "JoinRoom").Disconnect);

        var minuteLong = CreateLimiter(clock, hubMethodsPerSecond: 10, hubMethodsPerTenSeconds: 1,
            disconnectAfter: TimeSpan.FromMinutes(1), hubMethodWindow: TimeSpan.FromMinutes(2));
        Assert.True(minuteLong.TryHubMethod("minute", "192.0.2.10", "JoinRoom").Allowed);
        for (var second = 1; second <= 61; second++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            var decision = minuteLong.TryHubMethod("minute", "192.0.2.10", "JoinRoom");
            Assert.False(decision.Allowed);
            Assert.Equal(second == 61, decision.Disconnect);
        }
    }

    [Fact]
    public void HubConnectionLimitIsPerIpAndExpiresOnItsWindow()
    {
        var clock = new RateLimitClock();
        var limits = CreateLimiter(clock, hubConnectionsPerMinute: 2);

        Assert.True(limits.AllowHubConnection("192.0.2.1", out _));
        Assert.True(limits.AllowHubConnection("192.0.2.1", out _));
        Assert.False(limits.AllowHubConnection("192.0.2.1", out var retryAfter));
        Assert.InRange(retryAfter, 1, 60);
        Assert.True(limits.AllowHubConnection("192.0.2.2", out _));

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(limits.AllowHubConnection("192.0.2.1", out _));
    }

    [Fact]
    public void PublicHttpLimiterReturnsLeasesAtTheConfiguredPerIpThreshold()
    {
        var settings = Settings(publicRequestsPerMinute: 2);
        var windows = new PublicHttpRateLimitWindowTracker(new RateLimitClock());
        var options = new RateLimiterOptions();
        AntiCheatHttpRateLimiting.Configure(options, settings, windows);
        using var limiter = options.GlobalLimiter!;
        var firstIp = new DefaultHttpContext();
        firstIp.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1");
        firstIp.Request.Path = "/ladder";
        var otherIp = new DefaultHttpContext();
        otherIp.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.2");
        otherIp.Request.Path = "/ladder";

        Assert.True(limiter.AttemptAcquire(firstIp).IsAcquired);
        Assert.True(limiter.AttemptAcquire(firstIp).IsAcquired);
        Assert.False(limiter.AttemptAcquire(firstIp).IsAcquired);
        Assert.True(limiter.AttemptAcquire(otherIp).IsAcquired);

        firstIp.Request.Path = "/hubs/game/negotiate";
        Assert.True(limiter.AttemptAcquire(firstIp).IsAcquired);
    }

    [Fact]
    public async Task PublicHttpLimiterReplenishesAtTheConfiguredWindowBoundary()
    {
        var settings = Settings(publicRequestsPerMinute: 1, publicRequestWindow: TimeSpan.FromMilliseconds(100));
        var windows = new PublicHttpRateLimitWindowTracker(TimeProvider.System);
        var options = new RateLimiterOptions();
        AntiCheatHttpRateLimiting.Configure(options, settings, windows);
        using var limiter = options.GlobalLimiter!;
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.3");
        context.Request.Path = "/ladder";

        Assert.True(limiter.AttemptAcquire(context).IsAcquired);
        Assert.False(limiter.AttemptAcquire(context).IsAcquired);
        await Task.Delay(TimeSpan.FromMilliseconds(250));
        Assert.True(limiter.AttemptAcquire(context).IsAcquired);
    }

    [Fact]
    public async Task HubFilterRejectsBeforeCallingStateChangingMethodAndExemptsSnapshots()
    {
        var clock = new RateLimitClock();
        var limits = CreateLimiter(clock, hubMethodsPerSecond: 1, hubMethodsPerTenSeconds: 2);
        var filter = new AntiCheatHubFilter(limits);
        var hub = new GameHub(new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance));
        using var services = new ServiceCollection().BuildServiceProvider();
        var context = new RateLimitHubCallerContext("connection-a", IPAddress.Parse("192.0.2.1"));
        var sendChat = new HubInvocationContext(context, services, hub,
            typeof(GameHub).GetMethod(nameof(GameHub.SendLobbyChat))!, []);
        var nextCalls = 0;
        ValueTask<object?> Next(HubInvocationContext _) { nextCalls++; return ValueTask.FromResult<object?>(null); }

        await filter.InvokeMethodAsync(sendChat, Next);
        var rejected = await Assert.ThrowsAsync<HubException>(async () =>
            await filter.InvokeMethodAsync(sendChat, Next));
        using var error = System.Text.Json.JsonDocument.Parse(rejected.Message);
        Assert.Equal(ErrorCodes.RateLimited, error.RootElement.GetProperty("code").GetString());
        Assert.True(error.RootElement.GetProperty("retryAfterSeconds").GetInt32() > 0);
        Assert.Equal(1, nextCalls);

        var snapshot = new HubInvocationContext(context, services, hub,
            typeof(GameHub).GetMethod(nameof(GameHub.RequestSnapshot))!, []);
        await filter.InvokeMethodAsync(snapshot, Next);
        Assert.Equal(2, nextCalls);
    }

    [Fact]
    public async Task HubConnectionFilterLimitsEachIpAndAllowsOtherIps()
    {
        var limits = CreateLimiter(new RateLimitClock(), hubConnectionsPerMinute: 1);
        var filter = new AntiCheatHubFilter(limits);
        var hub = new GameHub(new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance));
        using var services = new ServiceCollection().BuildServiceProvider();
        var sameIp = new HubLifetimeContext(
            new RateLimitHubCallerContext("first", IPAddress.Parse("192.0.2.1")), services, hub);
        var anotherConnection = new HubLifetimeContext(
            new RateLimitHubCallerContext("second", IPAddress.Parse("192.0.2.1")), services, hub);
        var anotherIp = new HubLifetimeContext(
            new RateLimitHubCallerContext("third", IPAddress.Parse("192.0.2.2")), services, hub);
        var nextCalls = 0;
        Task Next(HubLifetimeContext _) { nextCalls++; return Task.CompletedTask; }

        await filter.OnConnectedAsync(sameIp, Next);
        var rejected = await Assert.ThrowsAsync<HubException>(async () =>
            await filter.OnConnectedAsync(anotherConnection, Next));
        using var error = System.Text.Json.JsonDocument.Parse(rejected.Message);
        Assert.Equal(ErrorCodes.RateLimited, error.RootElement.GetProperty("code").GetString());
        Assert.True(error.RootElement.GetProperty("retryAfterSeconds").GetInt32() > 0);
        await filter.OnConnectedAsync(anotherIp, Next);
        Assert.Equal(2, nextCalls);
    }

    [Fact]
    public async Task Http429ReturnsTheWindowRemainderInTheHeaderAndBody()
    {
        var clock = new RateLimitClock();
        var limiter = CreateLimiter(clock);
        using var services = new ServiceCollection().AddSingleton(limiter).BuildServiceProvider();
        var windows = new PublicHttpRateLimitWindowTracker(clock);
        var context = new DefaultHttpContext { RequestServices = services };
        context.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.10");
        context.Request.Path = "/ladder";
        context.Response.Body = new MemoryStream();
        var options = new RateLimiterOptions();
        AntiCheatHttpRateLimiting.Configure(options, Settings(publicRequestsPerMinute: 2), windows);
        using var partitionedLimiter = options.GlobalLimiter!;
        Assert.True(partitionedLimiter.AttemptAcquire(context).IsAcquired);
        Assert.True(partitionedLimiter.AttemptAcquire(context).IsAcquired);
        using var failedLease = partitionedLimiter.AttemptAcquire(context);
        Assert.False(failedLease.IsAcquired);
        clock.Advance(TimeSpan.FromMilliseconds(49_500));
        var rejection = new OnRejectedContext
        {
            HttpContext = context,
            Lease = failedLease
        };

        await options.OnRejected!(rejection, default);

        Assert.Equal("11", context.Response.Headers.RetryAfter);
        context.Response.Body.Position = 0;
        using var body = await System.Text.Json.JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal(ErrorCodes.RateLimited, body.RootElement.GetProperty("code").GetString());
        Assert.Equal(11, body.RootElement.GetProperty("retryAfterSeconds").GetInt32());
    }

    [Fact]
    public void ExitAndRecoveryHubMethodsShareOneExemptionList()
    {
        Assert.True(AntiCheatHubFilter.IsExemptHubMethod("Reconnect"));
        Assert.True(AntiCheatHubFilter.IsExemptHubMethod("RequestSnapshot"));
        Assert.True(AntiCheatHubFilter.IsExemptHubMethod("LeaveRoom"));
        Assert.True(AntiCheatHubFilter.IsExemptHubMethod("CancelMatchmaking"));
        Assert.True(AntiCheatHubFilter.IsExemptHubMethod("CancelRankedMatchmaking"));
        Assert.True(AntiCheatHubFilter.IsExemptHubMethod("SignOut"));
        Assert.False(AntiCheatHubFilter.IsExemptHubMethod("SubmitIntent"));
    }

    private static InMemoryAntiCheatRateLimiter CreateLimiter(RateLimitClock clock,
        int accountFailures = 5, int ipFailures = 20,
        int registrationsPerHour = 3, int registrationsPerDay = 10,
        int hubConnectionsPerMinute = 30,
        int hubMethodsPerSecond = 10, int hubMethodsPerTenSeconds = 50,
        TimeSpan? disconnectAfter = null, TimeSpan? hubMethodWindow = null) => new(clock,
        Settings(accountFailures, ipFailures, registrationsPerHour, registrationsPerDay,
            hubConnectionsPerMinute, hubMethodsPerSecond, hubMethodsPerTenSeconds, disconnectAfter,
            hubMethodWindow: hubMethodWindow),
        NullLogger<InMemoryAntiCheatRateLimiter>.Instance);

    private static AntiCheatRateLimitSettings Settings(int accountFailures = 5, int ipFailures = 20,
        int registrationsPerHour = 3, int registrationsPerDay = 10, int hubConnectionsPerMinute = 30,
        int hubMethodsPerSecond = 10, int hubMethodsPerTenSeconds = 50, TimeSpan? disconnectAfter = null,
        int publicRequestsPerMinute = 120, TimeSpan? hubMethodWindow = null,
        TimeSpan? publicRequestWindow = null) => new(
        accountFailures, ipFailures, TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(15),
        registrationsPerHour, registrationsPerDay, TimeSpan.FromHours(1), TimeSpan.FromDays(1),
        hubConnectionsPerMinute, TimeSpan.FromMinutes(1), hubMethodsPerSecond, TimeSpan.FromSeconds(1),
        hubMethodsPerTenSeconds, hubMethodWindow ?? TimeSpan.FromSeconds(10), disconnectAfter ?? TimeSpan.FromMinutes(1),
        publicRequestsPerMinute, publicRequestWindow ?? TimeSpan.FromMinutes(1));

    private sealed class RateLimitClock : TimeProvider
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

    private sealed class RateLimitHubCallerContext(string connectionId, IPAddress remoteAddress) : HubCallerContext
    {
        private readonly FeatureCollection features = CreateFeatures(remoteAddress);

        public override string ConnectionId => connectionId;
        public override string? UserIdentifier => null;
        public override ClaimsPrincipal? User => null;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features => features;
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() { }

        private static FeatureCollection CreateFeatures(IPAddress address)
        {
            var context = new DefaultHttpContext();
            context.Connection.RemoteIpAddress = address;
            var features = new FeatureCollection();
            features.Set<IHttpContextFeature>(new TestHttpContextFeature(context));
            return features;
        }

        private sealed class TestHttpContextFeature(HttpContext httpContext) : IHttpContextFeature
        {
            public HttpContext? HttpContext { get; set; } = httpContext;
        }
    }

}
