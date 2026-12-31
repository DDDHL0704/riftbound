using System.Net;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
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

        var defaultWindows = new InMemoryAntiCheatRateLimiter(clock,
            AntiCheatRateLimitSettings.From(new ConfigurationBuilder().Build()));
        var sustainedDisconnect = false;
        for (var call = 0; call < 61 * 40; call++)
        {
            var decision = defaultWindows.TryHubMethod("minute", "192.0.2.10", "JoinRoom");
            if (decision.Disconnect)
            {
                sustainedDisconnect = true;
                break;
            }
            clock.Advance(TimeSpan.FromMilliseconds(25));
        }
        Assert.True(sustainedDisconnect);
    }

    [Fact]
    public void DefaultHubQuotaAllowsTwentyCallsPerSecondAndOneHundredPerTenSeconds()
    {
        var clock = new RateLimitClock();
        var settings = AntiCheatRateLimitSettings.From(new ConfigurationBuilder().Build());
        var limits = new InMemoryAntiCheatRateLimiter(clock, settings);
        const string ip = "192.0.2.1";

        // Five full one-second bursts use the rolling quota.
        for (var second = 0; second < 5; second++)
        {
            for (var call = 0; call < 20; call++)
                Assert.True(limits.TryHubMethod("lobby", ip, "ListOnlinePlayers").Allowed);
            if (second == 0)
                Assert.Equal(new HubRateLimitDecision(false, 1, false),
                    limits.TryHubMethod("lobby", ip, "ListOnlinePlayers"));
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(new HubRateLimitDecision(false, 5, false),
            limits.TryHubMethod("lobby", ip, "ListOnlinePlayers"));
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.True(limits.TryHubMethod("lobby", ip, "ListOnlinePlayers").Allowed);
    }

    [Fact]
    public void IntermittentAcceptedCallsWithinTenSecondsDoNotResetContinuousExcess()
    {
        var clock = new RateLimitClock();
        var limits = CreateLimiter(clock, disconnectAfter: TimeSpan.FromSeconds(60));

        var burstAllowed = 0;
        var burstRejected = 0;
        for (var burstCall = 0; burstCall < 25; burstCall++)
        {
            var burst = limits.TryHubMethod("bursts", "192.0.2.11", "JoinRoom");
            if (burst.Allowed) burstAllowed++;
            else burstRejected++;
        }
        Assert.Equal(20, burstAllowed);
        Assert.Equal(5, burstRejected);

        var disconnected = false;
        for (var second = 1; second <= 120; second++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            var decision = limits.TryHubMethod("bursts", "192.0.2.11", "JoinRoom");
            Assert.True(decision.Allowed);
            disconnected |= decision.Disconnect;
        }

        Assert.False(disconnected);
    }

    [Fact]
    public void RejectionsSeparatedByMoreThanTheDefaultWindowStartNewExcessPeriods()
    {
        var clock = new RateLimitClock();
        var limits = CreateLimiter(clock);

        for (var burstIndex = 0; burstIndex < 12; burstIndex++)
        {
            HubRateLimitDecision? rejected = null;
            for (var call = 0; call < 21; call++)
            {
                var decision = limits.TryHubMethod("intermittent", "192.0.2.12", "JoinRoom");
                if (!decision.Allowed) rejected = decision;
            }

            Assert.NotNull(rejected);
            Assert.False(rejected.Value.Disconnect);
            clock.Advance(TimeSpan.FromSeconds(11));
        }
    }

    [Fact]
    public void PublicHttpLimiterReturnsLeasesAtTheConfiguredPerIpThreshold()
    {
        var settings = Settings(publicRequestsPerMinute: 2);
        var clock = new RateLimitClock();
        var options = new RateLimiterOptions();
        AntiCheatHttpRateLimiting.Configure(options, settings, clock);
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

        var hubSettings = Settings(hubConnectionsPerMinute: 1, publicRequestsPerMinute: 2);
        var hubOptions = new RateLimiterOptions();
        AntiCheatHttpRateLimiting.Configure(hubOptions, hubSettings, clock);
        using var hubLimiter = hubOptions.GlobalLimiter!;
        var negotiate = new DefaultHttpContext();
        negotiate.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.7");
        negotiate.Request.Path = "/hubs/game/negotiate";
        Assert.True(hubLimiter.AttemptAcquire(negotiate).IsAcquired);

        var upgrade = new DefaultHttpContext();
        upgrade.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.7");
        upgrade.Request.Path = "/hubs/game";
        upgrade.Request.Method = "GET";
        upgrade.Request.Headers.Connection = "Upgrade";
        upgrade.Request.Headers.Upgrade = "websocket";
        upgrade.Request.Headers.SecWebSocketVersion = "13";
        upgrade.Request.Headers.SecWebSocketKey = Convert.ToBase64String(new byte[16]);
        upgrade.Request.QueryString = new QueryString("?id=negotiated-token");
        Assert.True(hubLimiter.AttemptAcquire(upgrade).IsAcquired);
        Assert.True(hubLimiter.AttemptAcquire(negotiate).IsAcquired);
        Assert.True(hubLimiter.AttemptAcquire(negotiate).IsAcquired);
        Assert.False(hubLimiter.AttemptAcquire(negotiate).IsAcquired);

        var anotherIp = new DefaultHttpContext();
        anotherIp.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.8");
        anotherIp.Request.Path = "/hubs/game";
        anotherIp.Request.Method = "GET";
        anotherIp.Request.Headers.Connection = "Upgrade";
        anotherIp.Request.Headers.Upgrade = "websocket";
        Assert.True(hubLimiter.AttemptAcquire(anotherIp).IsAcquired);
    }

    [Fact]
    public void PublicHttpLimiterReplenishesAtTheConfiguredWindowBoundary()
    {
        var settings = Settings(publicRequestsPerMinute: 1, publicRequestWindow: TimeSpan.FromMilliseconds(100));
        var clock = new RateLimitClock();
        var options = new RateLimiterOptions();
        AntiCheatHttpRateLimiting.Configure(options, settings, clock);
        using var limiter = options.GlobalLimiter!;
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.3");
        context.Request.Path = "/ladder";

        Assert.True(limiter.AttemptAcquire(context).IsAcquired);
        Assert.False(limiter.AttemptAcquire(context).IsAcquired);
        clock.Advance(TimeSpan.FromMilliseconds(99));
        using var lastLease = limiter.AttemptAcquire(context);
        Assert.False(lastLease.IsAcquired);
        Assert.True(lastLease.TryGetMetadata(MetadataName.RetryAfter, out var remaining));
        Assert.Equal(TimeSpan.FromMilliseconds(1), remaining);
        clock.Advance(TimeSpan.FromMilliseconds(1));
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
        var retry = Regex.Match(rejected.Message, $@"{ErrorCodes.RateLimited}:(\d+)");
        Assert.True(retry.Success, rejected.Message);
        Assert.Equal(1, int.Parse(retry.Groups[1].Value));
        Assert.Equal(1, nextCalls);

        var snapshot = new HubInvocationContext(context, services, hub,
            typeof(GameHub).GetMethod(nameof(GameHub.RequestSnapshot))!, []);
        await filter.InvokeMethodAsync(snapshot, Next);
        Assert.Equal(2, nextCalls);
    }

    [Fact]
    public void RejectedHubCallsDoNotCountAndRetryWaitsForBothWindows()
    {
        var clock = new RateLimitClock();
        var limits = CreateLimiter(clock, hubMethodsPerSecond: 1, hubMethodsPerTenSeconds: 2);

        Assert.True(limits.TryHubMethod("windows", "192.0.2.1", "Invoke").Allowed);
        var firstRejected = limits.TryHubMethod("windows", "192.0.2.1", "Invoke");
        Assert.False(firstRejected.Allowed);
        Assert.Equal(1, firstRejected.RetryAfterSeconds);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(limits.TryHubMethod("windows", "192.0.2.1", "Invoke").Allowed);
        var secondRejected = limits.TryHubMethod("windows", "192.0.2.1", "Invoke");
        var repeatedRejected = limits.TryHubMethod("windows", "192.0.2.1", "Invoke");
        Assert.False(secondRejected.Allowed);
        Assert.Equal(9, secondRejected.RetryAfterSeconds);
        Assert.False(repeatedRejected.Allowed);
        Assert.Equal(9, repeatedRejected.RetryAfterSeconds);

        clock.Advance(TimeSpan.FromSeconds(secondRejected.RetryAfterSeconds));
        Assert.True(limits.TryHubMethod("windows", "192.0.2.1", "Invoke").Allowed);
    }

    [Fact]
    public async Task Http429ReturnsTheWindowRemainderInTheHeaderAndBody()
    {
        var clock = new RateLimitClock();
        var limiter = CreateLimiter(clock);
        using var services = new ServiceCollection().AddSingleton(limiter).BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.10");
        context.Request.Path = "/ladder";
        context.Response.Body = new MemoryStream();
        var options = new RateLimiterOptions();
        AntiCheatHttpRateLimiting.Configure(options, Settings(publicRequestsPerMinute: 2), clock);
        using var partitionedLimiter = options.GlobalLimiter!;
        Assert.True(partitionedLimiter.AttemptAcquire(context).IsAcquired);
        Assert.True(partitionedLimiter.AttemptAcquire(context).IsAcquired);
        clock.Advance(TimeSpan.FromMilliseconds(59_500));
        using var failedLease = partitionedLimiter.AttemptAcquire(context);
        Assert.False(failedLease.IsAcquired);
        // The response can cross the boundary after admission has made its decision.
        clock.Advance(TimeSpan.FromMilliseconds(500));
        var rejection = new OnRejectedContext
        {
            HttpContext = context,
            Lease = failedLease
        };

        await options.OnRejected!(rejection, default);

        Assert.Equal("1", context.Response.Headers.RetryAfter);
        context.Response.Body.Position = 0;
        using var body = await System.Text.Json.JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal(ErrorCodes.RateLimited, body.RootElement.GetProperty("code").GetString());
        Assert.Equal(1, body.RootElement.GetProperty("retryAfterSeconds").GetInt32());
    }

    [Fact]
    public async Task SignalRNegotiationIsRejectedWithHttp429AndRetryAfterAtTheIpLimit()
    {
        var (app, address) = await StartSignalRRateLimitAppAsync(hubConnectionsPerMinute: 1,
            rateLimitClock: new RateLimitClock());
        await using (app)
        using (var client = new HttpClient())
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                using var accepted = await client.PostAsync($"{address}/hubs/game/negotiate?negotiateVersion=1", null);
                Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
            }

            using var rejected = await client.PostAsync($"{address}/hubs/game/negotiate?negotiateVersion=1", null);
            Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
            Assert.True(rejected.Headers.RetryAfter?.Delta?.TotalSeconds > 0);
            using var body = await System.Text.Json.JsonDocument.ParseAsync(await rejected.Content.ReadAsStreamAsync());
            Assert.Equal(ErrorCodes.RateLimited, body.RootElement.GetProperty("code").GetString());
            Assert.Equal((int)rejected.Headers.RetryAfter!.Delta!.Value.TotalSeconds,
                body.RootElement.GetProperty("retryAfterSeconds").GetInt32());
        }
    }

    [Fact]
    public async Task OfficialSignalRMessagePackClientReceivesHubMethodRetryAfter()
    {
        var (app, address) = await StartSignalRRateLimitAppAsync(hubConnectionsPerMinute: 30,
            hubMethodsPerSecond: 1, rateLimitClock: new RateLimitClock());
        await using var server = app;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var connection = new HubConnectionBuilder()
            .WithUrl($"{address}/hubs/game").AddMessagePackProtocol().Build();
        await connection.StartAsync(timeout.Token);
        Assert.Empty(await connection.InvokeAsync<PublicMatchDto[]>("ListPublicMatches", timeout.Token));

        var rejected = await Assert.ThrowsAsync<HubException>(() =>
            connection.InvokeAsync<PublicMatchDto[]>("ListPublicMatches", timeout.Token));
        Assert.Matches($@"{ErrorCodes.RateLimited}:[1-9]\d*\b", rejected.Message);
    }

    [Fact]
    public async Task OfficialSignalRTransportFallbackUsesOnlyOneHubConnectionPermit()
    {
        var (app, address) = await StartSignalRRateLimitAppAsync(hubConnectionsPerMinute: 1,
            rateLimitClock: new RateLimitClock());
        await using var server = app;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var negotiations = new NegotiationObserver();
        int webSocketAttempts = 0;
        await using var connection = new HubConnectionBuilder()
            .WithUrl($"{address}/hubs/game", options =>
            {
                options.Transports = HttpTransportType.WebSockets | HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = handler =>
                {
                    negotiations.InnerHandler = handler;
                    return negotiations;
                };
                options.WebSocketFactory = (_, _) =>
                {
                    Interlocked.Increment(ref webSocketAttempts);
                    return ValueTask.FromException<WebSocket>(new WebSocketException("WebSocket transport unavailable in this test."));
                };
            }).AddMessagePackProtocol().Build();
        await connection.StartAsync(timeout.Token);
        Assert.Empty(await connection.InvokeAsync<PublicMatchDto[]>("ListPublicMatches", timeout.Token));

        Assert.Equal(1, webSocketAttempts);
        Assert.Equal(2, negotiations.Count);
        var limits = app.Services.GetRequiredService<InMemoryAntiCheatRateLimiter>();
        Assert.True(limits.HubConnectionRetryAfterSeconds(IPAddress.Loopback.ToString()) > 0);
    }

    private sealed class NegotiationObserver : DelegatingHandler
    {
        public int Count { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post && request.RequestUri?.AbsolutePath.EndsWith("/negotiate", StringComparison.Ordinal) == true)
                Count++;
            return base.SendAsync(request, cancellationToken);
        }
    }

    [Fact]
    public async Task SignalRClientParsesHubMethodRateLimitFromServerException()
    {
        var (app, address) = await StartSignalRRateLimitAppAsync(hubConnectionsPerMinute: 30,
            hubMethodsPerSecond: 1, hubMethodsPerTenSeconds: 2, rateLimitClock: new RateLimitClock());
        await using (app)
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
        using (var socket = new ClientWebSocket())
        {
            var websocketAddress = new UriBuilder(address) { Scheme = "ws", Path = "/hubs/game" }.Uri;
            await socket.ConnectAsync(websocketAddress, timeout.Token);
            await SendSignalRMessageAsync(socket, "{\"protocol\":\"json\",\"version\":1}", timeout.Token);
            using var handshake = await ReceiveSignalRMessageAsync(socket, timeout.Token);
            Assert.False(handshake.RootElement.TryGetProperty("error", out var handshakeError)
                && handshakeError.ValueKind != System.Text.Json.JsonValueKind.Null,
                handshake.RootElement.ToString());

            await SendSignalRMessageAsync(socket,
                "{\"type\":1,\"invocationId\":\"1\",\"target\":\"ListPublicMatches\",\"arguments\":[]}",
                timeout.Token);
            using var accepted = await ReceiveSignalRMessageAsync(socket, timeout.Token);
            Assert.Equal(3, accepted.RootElement.GetProperty("type").GetInt32());
            Assert.False(accepted.RootElement.TryGetProperty("error", out _));

            await SendSignalRMessageAsync(socket,
                "{\"type\":1,\"invocationId\":\"2\",\"target\":\"ListPublicMatches\",\"arguments\":[]}",
                timeout.Token);
            using var rejected = await ReceiveSignalRMessageAsync(socket, timeout.Token);
            var message = rejected.RootElement.GetProperty("error").GetString()!;
            var retry = Regex.Match(message, $@"{ErrorCodes.RateLimited}:(\d+)");
            Assert.True(retry.Success, message);
            Assert.True(int.Parse(retry.Groups[1].Value) > 0);
        }
    }

    [Fact]
    public void ExitAndRecoveryHubMethodsShareOneExemptionList()
    {
        Assert.True(AntiCheatHubFilter.IsExemptHubMethod("Reconnect"));
        Assert.True(AntiCheatHubFilter.IsExemptHubMethod("RequestSnapshot"));
        Assert.True(AntiCheatHubFilter.IsExemptHubMethod("LeaveRoom"));
        Assert.True(AntiCheatHubFilter.IsExemptHubMethod("LeaveRoomConnection"));
        Assert.True(AntiCheatHubFilter.IsExemptHubMethod("LeaveSpectator"));
        Assert.False(AntiCheatHubFilter.IsExemptHubMethod("JoinSpectator"));
        Assert.True(AntiCheatHubFilter.IsExemptHubMethod("CancelMatchmaking"));
        Assert.True(AntiCheatHubFilter.IsExemptHubMethod("CancelRankedMatchmaking"));
        Assert.True(AntiCheatHubFilter.IsExemptHubMethod("SignOut"));
        Assert.False(AntiCheatHubFilter.IsExemptHubMethod("SubmitIntent"));
    }

    private static InMemoryAntiCheatRateLimiter CreateLimiter(RateLimitClock clock,
        int accountFailures = 5, int ipFailures = 20,
        int registrationsPerHour = 3, int registrationsPerDay = 10,
        int hubConnectionsPerMinute = 30,
        int hubMethodsPerSecond = 20, int hubMethodsPerTenSeconds = 100,
        TimeSpan? disconnectAfter = null, TimeSpan? hubMethodWindow = null) => new(clock,
        Settings(accountFailures, ipFailures, registrationsPerHour, registrationsPerDay,
            hubConnectionsPerMinute, hubMethodsPerSecond, hubMethodsPerTenSeconds, disconnectAfter,
            hubMethodWindow: hubMethodWindow),
        NullLogger<InMemoryAntiCheatRateLimiter>.Instance);

    private static AntiCheatRateLimitSettings Settings(int accountFailures = 5, int ipFailures = 20,
        int registrationsPerHour = 3, int registrationsPerDay = 10, int hubConnectionsPerMinute = 30,
        int hubMethodsPerSecond = 20, int hubMethodsPerTenSeconds = 100, TimeSpan? disconnectAfter = null,
        int publicRequestsPerMinute = 120, TimeSpan? hubMethodWindow = null,
        TimeSpan? publicRequestWindow = null) => new(
        accountFailures, ipFailures, TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(15),
        registrationsPerHour, registrationsPerDay, TimeSpan.FromHours(1), TimeSpan.FromDays(1),
        hubConnectionsPerMinute, TimeSpan.FromMinutes(1), hubMethodsPerSecond, TimeSpan.FromSeconds(1),
        hubMethodsPerTenSeconds, hubMethodWindow ?? TimeSpan.FromSeconds(10), disconnectAfter ?? TimeSpan.FromMinutes(1),
        publicRequestsPerMinute, publicRequestWindow ?? TimeSpan.FromMinutes(1));

    private static async Task<(WebApplication App, string Address)> StartSignalRRateLimitAppAsync(
        int hubConnectionsPerMinute, int hubMethodsPerSecond = 20, int hubMethodsPerTenSeconds = 100,
        TimeProvider? rateLimitClock = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        var settings = Settings(hubConnectionsPerMinute: hubConnectionsPerMinute,
            hubMethodsPerSecond: hubMethodsPerSecond, hubMethodsPerTenSeconds: hubMethodsPerTenSeconds);
        var clock = rateLimitClock ?? TimeProvider.System;
        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton(new InMemoryAntiCheatRateLimiter(clock, settings,
            NullLogger<InMemoryAntiCheatRateLimiter>.Instance));
        builder.Services.AddSingleton<IMatchSessionRegistry>(new InMemoryMatchSessionRegistry(
            new PlaceholderRuleEngine(), NoopMatchJournal.Instance));
        builder.Services.AddRateLimiter(options => AntiCheatHttpRateLimiting.Configure(options, settings, clock));
        builder.Services.AddSignalR().AddMessagePackProtocol(options =>
                options.SerializerOptions = GameMessagePackResolver.Configure(
                    options.SerializerOptions, System.Text.Json.JsonSerializerOptions.Web))
            .AddHubOptions<GameHub>(options => options.AddFilter<AntiCheatHubFilter>());

        var app = builder.Build();
        app.UseRateLimiter();
        app.MapHub<GameHub>("/hubs/game");
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features
            .Get<IServerAddressesFeature>()!.Addresses.Single();
        return (app, address);
    }

    private static async Task SendSignalRMessageAsync(ClientWebSocket socket, string message,
        CancellationToken cancellationToken)
    {
        var payload = Encoding.UTF8.GetBytes(message + '\u001e');
        await socket.SendAsync(payload, WebSocketMessageType.Text, true, cancellationToken);
    }

    private static async Task<System.Text.Json.JsonDocument> ReceiveSignalRMessageAsync(ClientWebSocket socket,
        CancellationToken cancellationToken)
    {
        var received = new List<byte>();
        var buffer = new byte[4096];
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, cancellationToken);
            Assert.Equal(WebSocketMessageType.Text, result.MessageType);
            received.AddRange(buffer.AsSpan(0, result.Count).ToArray());
            var end = received.IndexOf(0x1e);
            if (end >= 0) return System.Text.Json.JsonDocument.Parse(received.Take(end).ToArray());
        }
    }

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
