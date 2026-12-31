using System.Collections.Generic;
using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using System.Threading.RateLimiting;

namespace Riftbound.Api;

public sealed record AntiCheatRateLimitSettings(
    int LoginAccountFailures,
    int LoginIpFailures,
    TimeSpan LoginWindow,
    TimeSpan LoginLock,
    int RegistrationsPerHour,
    int RegistrationsPerDay,
    TimeSpan RegistrationHour,
    TimeSpan RegistrationDay,
    int HubConnectionsPerMinute,
    TimeSpan HubConnectionWindow,
    int HubMethodsPerSecond,
    TimeSpan HubMethodSecond,
    int HubMethodsPerTenSeconds,
    TimeSpan HubMethodTenSeconds,
    TimeSpan HubDisconnectAfterExcess,
    int PublicRequestsPerMinute,
    TimeSpan PublicRequestWindow)
{
    public static AntiCheatRateLimitSettings From(IConfiguration configuration)
    {
        var section = configuration.GetSection("Riftbound:AntiCheat");
        static int Number(IConfigurationSection section, string key, int fallback) => Math.Max(1, section.GetValue(key, fallback));
        static TimeSpan Duration(IConfigurationSection section, string key, int fallbackSeconds) =>
            TimeSpan.FromSeconds(Number(section, key, fallbackSeconds));
        return new(
            Number(section, "LoginAccountFailures", 5), Number(section, "LoginIpFailures", 20),
            Duration(section, "LoginWindowSeconds", 900), Duration(section, "LoginLockSeconds", 900),
            Number(section, "RegistrationsPerHour", 3), Number(section, "RegistrationsPerDay", 10),
            Duration(section, "RegistrationHourSeconds", 3600), Duration(section, "RegistrationDaySeconds", 86400),
            Number(section, "HubConnectionsPerMinute", 30), Duration(section, "HubConnectionWindowSeconds", 60),
            Number(section, "HubMethodsPerSecond", 20), Duration(section, "HubMethodSecondSeconds", 1),
            Number(section, "HubMethodsPerTenSeconds", 100), Duration(section, "HubMethodTenSeconds", 10),
            Duration(section, "HubDisconnectAfterExcessSeconds", 60),
            Number(section, "PublicRequestsPerMinute", 120), Duration(section, "PublicRequestWindowSeconds", 60));
    }
}

internal readonly record struct HubRateLimitDecision(bool Allowed, int RetryAfterSeconds, bool Disconnect);

public sealed class InMemoryAntiCheatRateLimiter(TimeProvider clock, AntiCheatRateLimitSettings settings,
    ILogger<InMemoryAntiCheatRateLimiter>? logger = null)
{
    private sealed class FailureBucket
    {
        public Queue<long> Failures { get; } = new();
        public long LockedUntil { get; set; }
    }

    private sealed class RegistrationBucket
    {
        public Queue<long> Hourly { get; } = new();
        public Queue<long> Daily { get; } = new();
        public int Pending { get; set; }
    }

    private sealed class HubConnectionBucket
    {
        public Queue<long> Calls { get; } = new();
        public long? ExcessSince { get; set; }
        public long? LastRejectedAt { get; set; }
    }

    private readonly object gate = new();
    private readonly Dictionary<string, FailureBucket> loginByAccount = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FailureBucket> loginByIp = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RegistrationBucket> registrationsByIp = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HttpFixedWindowRateLimiter> hubAdmissionsByIp = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HubConnectionBucket> methodsByConnection = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> lastLogByKey = new(StringComparer.Ordinal);
    private long lastCleanup;

    public int LoginRetryAfterSeconds(string account, string ip)
    {
        lock (gate)
        {
            var now = clock.GetTimestamp();
            CleanupIfDue(now);
            var accountWait = LockRemaining(loginByAccount.GetValueOrDefault(account), now);
            var ipWait = LockRemaining(loginByIp.GetValueOrDefault(ip), now);
            if (accountWait > 0) LogLimited("login", account, "账号");
            if (ipWait > 0) LogLimited("login", ip, "IP");
            return Math.Max(accountWait, ipWait);
        }
    }

    public int RecordLoginFailure(string account, string ip)
    {
        lock (gate)
        {
            var now = clock.GetTimestamp();
            CleanupIfDue(now);
            var accountWait = AddFailure(loginByAccount, account, settings.LoginAccountFailures, now);
            var ipWait = AddFailure(loginByIp, ip, settings.LoginIpFailures, now);
            if (accountWait > 0) LogLimited("login", account, "账号");
            if (ipWait > 0) LogLimited("login", ip, "IP");
            return Math.Max(accountWait, ipWait);
        }
    }

    private int AddFailure(Dictionary<string, FailureBucket> counters, string key, int limit, long now)
    {
        if (!counters.TryGetValue(key, out var bucket)) counters.Add(key, bucket = new());
        Prune(bucket.Failures, settings.LoginWindow, now);
        bucket.Failures.Enqueue(now);
        if (bucket.Failures.Count >= limit)
            bucket.LockedUntil = Math.Max(bucket.LockedUntil, Add(now, settings.LoginLock));
        return LockRemaining(bucket, now);
    }

    private int LockRemaining(FailureBucket? bucket, long now)
    {
        if (bucket is null || bucket.LockedUntil <= now) return 0;
        return SecondsRemaining(bucket.LockedUntil, now);
    }

    internal RegistrationReservation? ReserveRegistration(string ip, out int retryAfterSeconds)
    {
        lock (gate)
        {
            var now = clock.GetTimestamp();
            CleanupIfDue(now);
            if (!registrationsByIp.TryGetValue(ip, out var bucket)) registrationsByIp.Add(ip, bucket = new());
            Prune(bucket.Hourly, settings.RegistrationHour, now);
            Prune(bucket.Daily, settings.RegistrationDay, now);
            var hourlyWait = bucket.Hourly.Count + bucket.Pending >= settings.RegistrationsPerHour
                ? ExpiryWait(bucket.Hourly, settings.RegistrationHour, now) : 0;
            var dailyWait = bucket.Daily.Count + bucket.Pending >= settings.RegistrationsPerDay
                ? ExpiryWait(bucket.Daily, settings.RegistrationDay, now) : 0;
            retryAfterSeconds = Math.Max(hourlyWait, dailyWait);
            if (retryAfterSeconds > 0)
            {
                LogLimited("registration", ip, "IP");
                return null;
            }
            // Count in-flight registrations while holding the same lock so parallel requests cannot pass together.
            bucket.Pending++;
            return new RegistrationReservation(this, ip);
        }
    }

    internal HubRateLimitDecision TryHubMethod(string connectionId, string ip, string methodName)
    {
        lock (gate)
        {
            var now = clock.GetTimestamp();
            CleanupIfDue(now);
            if (!methodsByConnection.TryGetValue(connectionId, out var bucket)) methodsByConnection.Add(connectionId, bucket = new());
            Prune(bucket.Calls, settings.HubMethodTenSeconds, now);
            var recentSecond = bucket.Calls.Count(call => clock.GetElapsedTime(call, now) < settings.HubMethodSecond);
            var allowed = recentSecond < settings.HubMethodsPerSecond
                && bucket.Calls.Count < settings.HubMethodsPerTenSeconds;
            if (allowed)
            {
                bucket.Calls.Enqueue(now);
                if (bucket.LastRejectedAt is { } lastRejected
                    && clock.GetElapsedTime(lastRejected, now) >= settings.HubMethodTenSeconds)
                {
                    // A full ten-second span without a rejected call ends the continuous excess period.
                    bucket.ExcessSince = null;
                    bucket.LastRejectedAt = null;
                }
                return new(true, 0, false);
            }

            if (methodName == nameof(GameHub.ReportDisconnect)) return new(false, 0, false);

            // Rejected calls affect the excess timer but never consume rolling-window permits.
            if (bucket.LastRejectedAt is not { } previousRejection
                || clock.GetElapsedTime(previousRejection, now) > settings.HubMethodTenSeconds)
                bucket.ExcessSince = now;
            bucket.ExcessSince ??= now;
            bucket.LastRejectedAt = now;
            LogLimited("hub-method", ip, $"连接 {connectionId} 方法 {methodName}");
            var secondWindowWait = recentSecond >= settings.HubMethodsPerSecond
                ? ExpiryWait(bucket.Calls.First(call =>
                    clock.GetElapsedTime(call, now) < settings.HubMethodSecond), settings.HubMethodSecond, now)
                : 0;
            var tenSecondWindowWait = bucket.Calls.Count >= settings.HubMethodsPerTenSeconds
                ? ExpiryWait(bucket.Calls.Peek(), settings.HubMethodTenSeconds, now)
                : 0;
            var disconnect = clock.GetElapsedTime(bucket.ExcessSince.Value, now) >= settings.HubDisconnectAfterExcess;
            return new(false, Math.Max(1, Math.Max(secondWindowWait, tenSecondWindowWait)), disconnect);
        }
    }

    internal int HubConnectionRetryAfterSeconds(string ip)
    {
        lock (gate)
        {
            CleanupIfDue(clock.GetTimestamp());
            if (!hubAdmissionsByIp.TryGetValue(ip, out var limiter))
                hubAdmissionsByIp.Add(ip, limiter = new(settings.HubConnectionsPerMinute, settings.HubConnectionWindow, clock));
            using var lease = limiter.AttemptAcquire(1);
            if (lease.IsAcquired) return 0;
            lease.TryGetMetadata(MetadataName.RetryAfter, out var remaining);
            LogLimited("hub-connect", ip, "IP");
            return Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));
        }
    }

    internal void RemoveConnection(string connectionId)
    {
        lock (gate) methodsByConnection.Remove(connectionId);
    }

    public void LogLimited(string type, string key, string objectType)
    {
        lock (gate)
        {
            var now = clock.GetTimestamp();
            CleanupIfDue(now);
            var logKey = $"{type}:{key}";
            if (lastLogByKey.TryGetValue(logKey, out var last)
                && clock.GetElapsedTime(last, now) < TimeSpan.FromMinutes(1)) return;
            lastLogByKey[logKey] = now;
            if (type is "hub-connect" or "hub-method" or "hub-disconnect")
                logger?.LogWarning("Rate limit {RateLimitType} for {ObjectType}", type, objectType);
            else
                logger?.LogWarning("Rate limit {RateLimitType} for {ObjectType} {Key}", type, objectType, key);
        }
    }

    private void CompleteRegistration(string ip, bool registered)
    {
        lock (gate)
        {
            var now = clock.GetTimestamp();
            if (!registrationsByIp.TryGetValue(ip, out var bucket)) return;
            bucket.Pending = Math.Max(0, bucket.Pending - 1);
            if (registered)
            {
                bucket.Hourly.Enqueue(now);
                bucket.Daily.Enqueue(now);
            }
        }
    }

    private int ExpiryWait(Queue<long> calls, TimeSpan window, long now) =>
        calls.Count == 0 ? Math.Max(1, (int)Math.Ceiling(window.TotalSeconds))
            : ExpiryWait(calls.Peek(), window, now);

    private int ExpiryWait(long call, TimeSpan window, long now)
    {
        var remaining = window - clock.GetElapsedTime(call, now);
        return Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));
    }

    private void Prune(Queue<long> calls, TimeSpan window, long now)
    {
        while (calls.Count > 0 && clock.GetElapsedTime(calls.Peek(), now) >= window) calls.Dequeue();
    }

    private long Add(long timestamp, TimeSpan duration) =>
        timestamp + (long)(duration.TotalSeconds * clock.TimestampFrequency);

    private int SecondsRemaining(long deadline, long now) =>
        Math.Max(1, (int)Math.Ceiling(clock.GetElapsedTime(now, deadline).TotalSeconds));

    private void CleanupIfDue(long now)
    {
        if (lastCleanup != 0 && clock.GetElapsedTime(lastCleanup, now) < TimeSpan.FromMinutes(1)) return;
        lastCleanup = now;
        // Expired counters are swept periodically so one-off IPs and disconnected connections do not accumulate.
        CleanupFailures(loginByAccount, settings.LoginWindow, now);
        CleanupFailures(loginByIp, settings.LoginWindow, now);
        foreach (var pair in registrationsByIp.ToArray())
        {
            Prune(pair.Value.Hourly, settings.RegistrationHour, now);
            Prune(pair.Value.Daily, settings.RegistrationDay, now);
            if (pair.Value.Hourly.Count == 0 && pair.Value.Daily.Count == 0 && pair.Value.Pending == 0)
                registrationsByIp.Remove(pair.Key);
        }
        foreach (var pair in hubAdmissionsByIp.ToArray())
        {
            if (pair.Value.IdleDuration is not null)
            {
                hubAdmissionsByIp.Remove(pair.Key);
                pair.Value.Dispose();
            }
        }
        foreach (var pair in methodsByConnection.ToArray())
        {
            Prune(pair.Value.Calls, settings.HubMethodTenSeconds, now);
            if (pair.Value.Calls.Count == 0)
            {
                pair.Value.ExcessSince = null;
                methodsByConnection.Remove(pair.Key);
            }
        }
        foreach (var key in lastLogByKey.Where(pair => clock.GetElapsedTime(pair.Value, now) >= TimeSpan.FromMinutes(1))
                     .Select(pair => pair.Key).ToArray()) lastLogByKey.Remove(key);
    }

    internal void SweepExpiredCounters()
    {
        lock (gate) CleanupIfDue(clock.GetTimestamp());
    }

    private void CleanupFailures(Dictionary<string, FailureBucket> counters, TimeSpan window, long now)
    {
        foreach (var pair in counters.ToArray())
        {
            Prune(pair.Value.Failures, window, now);
            if (pair.Value.Failures.Count == 0 && pair.Value.LockedUntil <= now) counters.Remove(pair.Key);
        }
    }

    internal sealed class RegistrationReservation(InMemoryAntiCheatRateLimiter owner, string ip) : IDisposable
    {
        private bool completed;
        public void Complete(bool registered)
        {
            if (completed) return;
            completed = true;
            owner.CompleteRegistration(ip, registered);
        }
        public void Dispose()
        {
            if (!completed) Complete(false);
        }
    }
}

internal sealed class AntiCheatHubFilter(InMemoryAntiCheatRateLimiter limits, ConnectionDiagnostics? diagnostics = null) : IHubFilter
{
    private static readonly HashSet<string> ExemptMethods = new(StringComparer.Ordinal)
    {
        "Reconnect",
        "RequestSnapshot",
        "LeaveRoom",
        "LeaveRoomConnection",
        "LeaveSpectator",
        "CancelMatchmaking",
        "CancelRankedMatchmaking",
        "SignOut"
    };

    internal static bool IsExemptHubMethod(string methodName) => ExemptMethods.Contains(methodName);

    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext invocation,
        Func<HubInvocationContext, ValueTask<object?>> next)
    {
        if (!IsExemptHubMethod(invocation.HubMethodName))
        {
            var ip = ClientIp(invocation.Context.GetHttpContext()?.Connection.RemoteIpAddress);
            var decision = limits.TryHubMethod(invocation.Context.ConnectionId, ip, invocation.HubMethodName);
            if (!decision.Allowed)
            {
                if (invocation.HubMethodName == nameof(GameHub.ReportDisconnect)) return null;
                // The filter runs before the Hub method body, leaving application state untouched on rejection.
                if (decision.Disconnect)
                {
                    limits.LogLimited("hub-disconnect", ip,
                        $"连接 {invocation.Context.ConnectionId} 方法 {invocation.HubMethodName}");
                    diagnostics?.ServerClosing(invocation.Context.ConnectionId, "rate_limit");
                    invocation.Context.Abort();
                }
                throw RateLimited(decision.RetryAfterSeconds);
            }
        }
        return await next(invocation).ConfigureAwait(false);
    }

    public Task OnConnectedAsync(HubLifetimeContext context, Func<HubLifetimeContext, Task> next)
    {
        // SignalR may negotiate again when an earlier transport never reached the Hub handshake.
        var ip = ClientIp(context.Context.GetHttpContext()?.Connection.RemoteIpAddress);
        var retryAfter = limits.HubConnectionRetryAfterSeconds(ip);
        if (retryAfter > 0) throw RateLimited(retryAfter);
        return next(context);
    }

    public async Task OnDisconnectedAsync(HubLifetimeContext context, Exception? exception,
        Func<HubLifetimeContext, Exception?, Task> next)
    {
        try
        {
            await next(context, exception).ConfigureAwait(false);
        }
        finally
        {
            limits.RemoveConnection(context.Context.ConnectionId);
        }
    }

    internal static string ClientIp(IPAddress? address) => address?.ToString() ?? "unknown";

    private static HubException RateLimited(int retryAfterSeconds) =>
        new($"{ErrorCodes.RateLimited}:{Math.Max(1, retryAfterSeconds)}");
}

public sealed class AntiCheatRateLimitCleanupService(InMemoryAntiCheatRateLimiter limits, TimeProvider clock)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            limits.SweepExpiredCounters();
    }
}

internal sealed class HttpFixedWindowRateLimiter(int permitLimit, TimeSpan window, TimeProvider clock) : RateLimiter
{
    private readonly object gate = new();
    private readonly long startedAt = clock.GetTimestamp();
    private readonly int limit = permitLimit;
    private long? lastAttempt;
    private long currentWindow;
    private int available = permitLimit;

    public override TimeSpan? IdleDuration
    {
        get
        {
            lock (gate)
            {
                var idle = clock.GetElapsedTime(lastAttempt ?? startedAt);
                // A partition may be evicted only when all permits would be available.
                return idle >= window ? idle : null;
            }
        }
    }

    public override RateLimiterStatistics? GetStatistics() => null;

    protected override RateLimitLease AttemptAcquireCore(int permitCount)
    {
        lock (gate)
        {
            var now = clock.GetTimestamp();
            lastAttempt = now;
            var elapsedTicks = clock.GetElapsedTime(startedAt, now).Ticks;
            var windowIndex = elapsedTicks / window.Ticks;
            if (currentWindow != windowIndex)
            {
                currentWindow = windowIndex;
                available = limit;
            }

            if (available != 0 && available >= permitCount)
            {
                available -= permitCount;
                return HttpLease.Acquired;
            }

            return new HttpLease(TimeSpan.FromTicks(window.Ticks - elapsedTicks % window.Ticks));
        }
    }

    protected override ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken) =>
        ValueTask.FromResult(AttemptAcquireCore(permitCount));

    private sealed class HttpLease(TimeSpan? remaining) : RateLimitLease
    {
        internal static readonly HttpLease Acquired = new(null);
        public override bool IsAcquired => remaining is null;
        public override IEnumerable<string> MetadataNames =>
            IsAcquired ? [] : [MetadataName.RetryAfter.Name];

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            metadata = metadataName == MetadataName.RetryAfter.Name ? remaining : null;
            return metadata is not null;
        }
    }
}

public static class AntiCheatHttpRateLimiting
{
    private const string SignalRPath = "/hubs/game";
    private const string PublicHttpPartition = "http-public";
    private const string HubHandshakePartition = "hub-handshake";

    public static void Configure(RateLimiterOptions options, AntiCheatRateLimitSettings settings,
        TimeProvider clock)
    {
        // Protect the HTTP endpoints separately and allow retries across SignalR's three transports.
        var handshakeLimit = (int)Math.Min(int.MaxValue, 3L * settings.HubConnectionsPerMinute);
        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        {
            var ip = AntiCheatHubFilter.ClientIp(context.Connection.RemoteIpAddress);
            if (IsHubConnectionRequest(context))
            {
                return RateLimitPartition.Get(PartitionKey(HubHandshakePartition, ip), _ =>
                    new HttpFixedWindowRateLimiter(handshakeLimit, settings.HubConnectionWindow, clock));
            }

            if (context.Request.Path.StartsWithSegments(SignalRPath))
                return RateLimitPartition.GetNoLimiter("signalr");

            return RateLimitPartition.Get(PartitionKey(PublicHttpPartition, ip), _ =>
                new HttpFixedWindowRateLimiter(settings.PublicRequestsPerMinute, settings.PublicRequestWindow, clock));
        });
        options.OnRejected = async (context, cancellationToken) =>
        {
            var ip = AntiCheatHubFilter.ClientIp(context.HttpContext.Connection.RemoteIpAddress);
            var hubConnection = IsHubConnectionRequest(context.HttpContext);
            var partition = hubConnection ? HubHandshakePartition : PublicHttpPartition;
            var window = hubConnection ? settings.HubConnectionWindow : settings.PublicRequestWindow;
            context.HttpContext.RequestServices.GetRequiredService<InMemoryAntiCheatRateLimiter>()
                .LogLimited(partition, ip, "IP");
            context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            var remaining = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter) ? retryAfter : window;
            var retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));
            context.HttpContext.Response.Headers.RetryAfter = retryAfterSeconds.ToString();
            await context.HttpContext.Response.WriteAsJsonAsync(new
            {
                code = ErrorCodes.RateLimited,
                retryAfterSeconds
            }, cancellationToken).ConfigureAwait(false);
        };
    }

    private static string PartitionKey(string category, string ip) => $"{category}:{ip}";

    private static bool IsHubConnectionRequest(HttpContext context) =>
        string.Equals(context.Request.Path.Value, $"{SignalRPath}/negotiate", StringComparison.OrdinalIgnoreCase)
        || string.Equals(context.Request.Path.Value, SignalRPath, StringComparison.OrdinalIgnoreCase)
        && IsWebSocketUpgradeRequest(context);

    private static bool IsWebSocketUpgradeRequest(HttpContext context) =>
        HttpMethods.IsGet(context.Request.Method)
        && string.Equals(context.Request.Headers.Upgrade, "websocket", StringComparison.OrdinalIgnoreCase)
        && context.Request.Headers.Connection.ToString().Split(',').Any(value =>
            string.Equals(value.Trim(), "Upgrade", StringComparison.OrdinalIgnoreCase))
        // The negotiation already counted this transport's HTTP handshake.
        && !context.Request.Query.ContainsKey("id");
}
