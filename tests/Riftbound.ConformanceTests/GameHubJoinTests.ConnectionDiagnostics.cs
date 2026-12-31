using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
    public async Task ConnectionDiagnosticsCorrelatesBothWaysBackToASeatAcrossDevices()
    {
        var log = new ConnectionLog();
        await using var app = await StartDiagnosticServer(log);
        var key = Guid.NewGuid().ToString("N");
        await using var first = await Login(app, "alice", key);
        await using var opponent = await Login(app, "bob", Guid.NewGuid().ToString("N"));
        const string room = "RB-DIAG";
        await app.Services.GetRequiredService<IMatchSessionRegistry>().GetOrCreatePlayerRoomAsync(room, default);
        var seat = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        first.On<JsonElement>("Joined", message => { seat.TrySetResult(message.GetProperty("payload").GetProperty("reconnectToken").GetString()!); });
        var deck = SubmitDeckJson(BuildValidDeck(await OfficialCardCatalog.LoadDefaultAsync(default)));
        foreach (var (client, player) in new[] { (first, "alice"), (opponent, "bob") })
        {
            await client.InvokeAsync("JoinRoom", room, player, (string?)null);
            Assert.True((await client.InvokeAsync<CommandReceiptDto>("SubmitIntent", room, player, player + "-deck", deck)).Accepted);
            Assert.True((await client.InvokeAsync<CommandReceiptDto>("Ready", room, player, player + "-ready")).Accepted);
        }

        var token = await seat.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var oldId = first.ConnectionId!;
        await using var phone = await Login(app, "alice", key, register: false);
        Assert.Equal(HubConnectionState.Connected, first.State);
        await first.StopAsync();
        var closed = await log.Next();
        Assert.Equal(LogLevel.Information, closed.Level);
        Assert.Equal("normal", closed["Reason"]);
        Assert.Equal(oldId, closed["ConnectionId"]);
        Assert.Equal("alice", closed["PlayerId"]);
        Assert.Equal(room, closed["RoomId"]);
        Assert.Equal(true, closed["InProgress"]);
        Assert.Equal("WebSockets", closed["Transport"]);

        var phoneId = phone.ConnectionId;
        await phone.InvokeAsync("Reconnect", room, "alice", token);
        var resumed = await log.Next();
        Assert.Equal(oldId, resumed["PreviousConnectionId"]);
        Assert.Equal(phoneId, resumed["ConnectionId"]);
        Assert.True((long)resumed["GapMs"]! >= 0);
        Assert.Equal("Reconnect", resumed["Method"]);
        await phone.InvokeAsync("ReportDisconnect", new string('x', 257), 1500, true, false, 1);
        await phone.InvokeAsync("ReportDisconnect", "WebSocket closed with status code: 1006 (no reason given).", 1500, true, false, 1);
        await phone.InvokeAsync("ReportDisconnect", "other", 1500, true, false, 2);
        var report = await log.Next();
        Assert.Equal("WebSocket closed with status code: 1006 (no reason given).", report["CloseReason"]);
        Assert.Equal(phoneId, report["ConnectionId"]);
        Assert.Equal(true, report["WasHidden"]);
        Assert.Equal(1, report["RetryCount"]);
        await phone.StopAsync();
        Assert.Equal("normal", (await log.Next())["Reason"]);

        await using var next = await Login(app, "alice", key, register: false);
        await next.InvokeAsync("JoinRoom", room, "alice", (string?)null);
        var rejoined = await log.Next();
        Assert.Equal("JoinRoom", rejoined["Method"]);
        Assert.Equal(phoneId, rejoined["PreviousConnectionId"]);
        await next.InvokeAsync("ReportDisconnect", "transport failed at https://example.invalid/?id=" + token, 3000, false, true, 2);
        Assert.Equal("other", (await log.Next())["CloseReason"]);
        Assert.DoesNotContain(log.All, entry => entry.Values.Contains(token) || entry.Values.Contains(key));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConnectionDiagnosticsSeparatesAbruptSocketLossFromStoppedHeartbeats(bool stopHeartbeats)
    {
        var log = new ConnectionLog();
        await using var app = await StartDiagnosticServer(log);
        using var socket = new ClientWebSocket();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await socket.ConnectAsync(new UriBuilder(app.Urls.Single()) { Scheme = "ws", Path = "/hubs/game" }.Uri, timeout.Token);
        await socket.SendAsync("{\"protocol\":\"json\",\"version\":1}\u001e"u8.ToArray().AsMemory(), WebSocketMessageType.Text, true, timeout.Token);
        await socket.ReceiveAsync(new byte[512].AsMemory(), timeout.Token);
        // The first real SignalR ping enables the server's client timeout.
        await socket.SendAsync("{\"type\":6}\u001e"u8.ToArray().AsMemory(), WebSocketMessageType.Text, true, timeout.Token);
        await Task.Delay(350, timeout.Token);
        await socket.SendAsync("{\"type\":6}\u001e"u8.ToArray().AsMemory(), WebSocketMessageType.Text, true, timeout.Token);
        if (!stopHeartbeats)
        {
            await Task.Delay(150, timeout.Token);
            socket.Abort();
        }
        var closed = await log.Next();
        Assert.Equal(LogLevel.Warning, closed.Level);
        Assert.Equal(stopHeartbeats ? "heartbeat_timeout" : "transport_error", closed["Reason"]);
        Assert.NotNull(closed["ExceptionType"]);
        Assert.NotNull(closed["ExceptionMessage"]);
        Assert.Null(closed["RoomId"]);
        Assert.True((long)closed["DurationMs"]! - (long)closed["LastReceiveMs"]! >= 200);
        Assert.Single(log.All);
    }

    [Theory]
    [InlineData(true, "admin_reset_password")]
    [InlineData(false, "password_changed")]
    public async Task ConnectionDiagnosticsMarksServerRevocationBeforeTheSocketCloses(bool admin, string reason)
    {
        var log = new ConnectionLog();
        await using var app = await StartDiagnosticServer(log);
        var key = Guid.NewGuid().ToString("N");
        await using var first = await Login(app, "alice", key);
        var id = first.ConnectionId;
        await using var other = await Login(app, admin ? "admin" : "alice", key, register: admin);
        var changed = await other.InvokeAsync<PasswordChangeResult>(admin ? "AdminResetPassword" : "ChangePassword",
            admin ? "alice" : key, Guid.NewGuid().ToString("N"));
        Assert.True(changed.Accepted);
        var closed = await log.Next();
        Assert.Equal(LogLevel.Warning, closed.Level);
        Assert.Equal(reason, closed["Reason"]);
        Assert.Equal(id, closed["ConnectionId"]);
        Assert.Equal("alice", closed["PlayerId"]);
        Assert.Single(log.All);
    }

    [Fact]
    public async Task ConnectionDiagnosticsDropsExcessReportsButIdentifiesRateLimitAbort()
    {
        var log = new ConnectionLog();
        await using var app = await StartDiagnosticServer(log, limit: true);
        await using var client = await Login(app, "alice", Guid.NewGuid().ToString("N"));
        await client.InvokeAsync("ReportDisconnect", "other", 1000, true, true, 1);
        Assert.Empty(log.All);
        Assert.NotNull(await Record.ExceptionAsync(() => client.InvokeAsync<bool>("AmIAdmin")));
        var closed = await log.Next();
        Assert.Equal(LogLevel.Warning, closed.Level);
        Assert.Equal("rate_limit", closed["Reason"]);
        Assert.Single(log.All);
    }

    private static async Task<HubConnection> Login(WebApplication app, string handle, string key, bool register = true)
    {
        var client = new HubConnectionBuilder().WithUrl(app.Urls.Single() + "/hubs/game",
            options => options.Transports = HttpTransportType.WebSockets).Build();
        await client.StartAsync();
        Assert.True((await client.InvokeAsync<AuthResultDto>(register ? "Register" : "SignIn", handle, key)).Authenticated);
        return client;
    }

    private static async Task<WebApplication> StartDiagnosticServer(ConnectionLog log, bool limit = false)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Configuration["Riftbound:Admin:Handles:0"] = "admin";
        builder.Logging.ClearProviders().AddProvider(log);
        TransportEvents.Register(builder.Logging);
        builder.Services.AddSingleton<IPlayerIdentityStore, InMemoryPlayerIdentityStore>();
        builder.Services.AddSingleton<PlayerIdentityService>();
        builder.Services.AddSingleton<PlayerConnections>();
        builder.Services.AddSingleton<IMatchSessionRegistry>(new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance));
        var settings = AntiCheatRateLimitSettings.From(builder.Configuration);
        if (limit) settings = settings with { HubMethodsPerTenSeconds = 1, HubDisconnectAfterExcess = TimeSpan.Zero };
        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<InMemoryAntiCheatRateLimiter>();
        builder.Services.AddSignalR().AddHubOptions<GameHub>(options => options.AddFilter<AntiCheatHubFilter>());
        var app = builder.Build();
        app.MapHub<GameHub>("/hubs/game");
        await app.StartAsync();
        return app;
    }

    private sealed class ConnectionLog : ILoggerProvider, ILogger
    {
        public sealed class Entry(LogLevel level, IEnumerable<KeyValuePair<string, object?>> fields)
            : Dictionary<string, object?>(fields)
        {
            public LogLevel Level => level;
        }

        public ConcurrentQueue<Entry> All { get; } = new();
        private readonly System.Threading.Channels.Channel<Entry> entries = System.Threading.Channels.Channel.CreateUnbounded<Entry>();
        public Task<Entry> Next() => entries.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(55));
        public ILogger CreateLogger(string categoryName) => categoryName == typeof(GameHub).FullName ? this : NullLogger.Instance;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Dispose() { }
        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (state is not IEnumerable<KeyValuePair<string, object?>> fields) return;
            var entry = new Entry(level, fields);
            if (entry["{OriginalFormat}"] is not string format || !format.StartsWith("SignalR ", StringComparison.Ordinal)) return;
            All.Enqueue(entry);
            entries.Writer.TryWrite(entry);
        }
    }
}
