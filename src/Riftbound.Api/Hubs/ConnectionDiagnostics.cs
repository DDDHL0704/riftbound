using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Riftbound.Engine;

namespace Riftbound.Api.Hubs;

public sealed class ConnectionDiagnostics : IDisposable
{
    private sealed class Connection(string? transport)
    {
        // With legacy negotiation the SignalR connection ID itself may authorize a transport.
        public readonly string CorrelationId = RandomNumberGenerator.GetHexString(16);
        public readonly string? Transport = transport;
        public readonly long Started = Stopwatch.GetTimestamp();
        public long LastReceived = Stopwatch.GetTimestamp();
        public volatile Exception? TransportError;
        public volatile string? ServerClose;
        public WeakReference<IMatchSession>? Room;
        public bool Reported;
    }

    private sealed record Departure(string Id, long At);
    private readonly ConcurrentDictionary<string, Connection> live = new();
    private readonly MemoryCache departures = new(new MemoryCacheOptions { SizeLimit = 4096 });

    internal void Connected(HubCallerContext context) =>
        live[context.ConnectionId] = new(context.Features.Get<IHttpTransportFeature>()?.TransportType.ToString());

    internal string? CorrelationId(string id) => live.TryGetValue(id, out var connection) ? connection.CorrelationId : null;

    internal void ServerClosing(string id, string reason)
    {
        if (live.TryGetValue(id, out var connection)) connection.ServerClose = reason;
    }

    internal void Received(string id, Exception? error)
    {
        if (!live.TryGetValue(id, out var connection)) return;
        if (error is null) Volatile.Write(ref connection.LastReceived, Stopwatch.GetTimestamp());
        else connection.TransportError = error;
    }

    internal void Seated(string id, string player, IMatchSession session, bool reconnect, ILogger? logger)
    {
        if (!live.TryGetValue(id, out var connection)) return;
        // Do not keep an evicted match alive for the lifetime of an idle result page.
        connection.Room = new(session);
        var seat = (session.RoomId, player);
        Departure? previous;
        lock (departures)
        {
            if (departures.TryGetValue(seat, out previous)) departures.Remove(seat);
        }
        // After a server restart the credential still works but there is no local timestamp.
        if (previous is null && !reconnect) return;
        long? gap = previous is null ? null : (long)Stopwatch.GetElapsedTime(previous.At).TotalMilliseconds;
        logger?.LogInformation("SignalR seat resumed {CorrelationId} {PlayerId} {RoomId} via {Method} after {GapMs} ms from {PreviousCorrelationId}",
            connection.CorrelationId, player, session.RoomId, reconnect ? nameof(GameHub.Reconnect) : nameof(GameHub.JoinRoom), gap, previous?.Id);
    }

    internal void Disconnected(string id, string? player, string? room, Exception? exception, bool stopping, ILogger? logger)
    {
        if (!live.TryRemove(id, out var connection)) return;
        var now = Stopwatch.GetTimestamp();
        if (player is not null && room is not null)
        {
            lock (departures)
                departures.Set((room, player), new Departure(connection.CorrelationId, now), new MemoryCacheEntryOptions
                    { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(24) });
        }

        var playing = room is not null && connection.Room is { } reference && reference.TryGetTarget(out var session)
            && session.RoomId == room && session.Status == MatchStatuses.InProgress;
        var error = exception ?? connection.TransportError;
        var timeout = error is OperationCanceledException && error.Message.Contains("ClientTimeoutInterval", StringComparison.Ordinal);
        var reason = connection.ServerClose ?? (stopping ? "server_stopping"
            : timeout ? "heartbeat_timeout"
            : error is null ? "no_error"
            : connection.TransportError is not null || error is WebSocketException or IOException ? "transport_error"
            : "connection_error");
        // A client CloseMessage or a binding error can contain arbitrary private data.
        var message = error is null || timeout || error is WebSocketException { WebSocketErrorCode: WebSocketError.ConnectionClosedPrematurely }
            ? error?.Message : "[redacted]";
        logger?.Log(error is null && connection.ServerClose is null ? LogLevel.Information : LogLevel.Warning,
            "SignalR disconnected {CorrelationId} {PlayerId} {RoomId} playing={InProgress} {Transport} duration={DurationMs} ms lastReceive={LastReceiveMs} ms {Reason} {ExceptionType} {ExceptionMessage}",
            connection.CorrelationId, player, room, playing, connection.Transport, (long)Stopwatch.GetElapsedTime(connection.Started, now).TotalMilliseconds,
            (long)Stopwatch.GetElapsedTime(Volatile.Read(ref connection.LastReceived), now).TotalMilliseconds,
            reason, error?.GetType().Name, message);
    }

    // Browser errors can include URLs with query credentials. Keep known messages and WebSocket codes only.
    internal static string? BrowserReason(string? reason)
    {
        if (reason is null or "" or "Server timeout elapsed without receiving a message from the server."
            or "Server returned an error on close: Connection closed with an error."
            or "The underlying connection was closed.") return reason;
        const string prefix = "WebSocket closed with status code: ";
        if (reason.StartsWith(prefix, StringComparison.Ordinal) && reason.Length >= prefix.Length + 4
            && int.TryParse(reason.AsSpan(prefix.Length, 4), out var code) && code is >= 1000 and <= 4999)
            return reason == $"{prefix}{code} (no reason given)." ? reason : prefix + code;
        return "other";
    }

    internal string? StartReport(string id)
    {
        if (!live.TryGetValue(id, out var connection) || connection.Reported) return null;
        connection.Reported = true;
        return connection.CorrelationId;
    }

    public void Dispose() => departures.Dispose();
}

// Hub filters do not see pings. SignalR also consumes an abrupt WebSocket close before calling the hub.
// Read only transport event names and the existing connection scope. Never format or forward trace messages.
internal sealed class TransportEvents(ConnectionDiagnostics diagnostics) : ILoggerProvider, ISupportExternalScope, ILogger
{
    private const string WebSockets = "Microsoft.AspNetCore.Http.Connections.Internal.Transports.WebSocketsTransport";
    private const string Dispatcher = "Microsoft.AspNetCore.Http.Connections.Internal.HttpConnectionDispatcher";
    private IExternalScopeProvider? scopes;

    internal static void Register(ILoggingBuilder logging)
    {
        logging.Services.AddSingleton<ConnectionDiagnostics>();
        logging.Services.AddSingleton<ILoggerProvider, TransportEvents>();
        logging.AddFilter<TransportEvents>(null, LogLevel.None)
            .AddFilter<TransportEvents>(WebSockets, LogLevel.Trace)
            .AddFilter<TransportEvents>(Dispatcher, LogLevel.Trace);
    }

    public void SetScopeProvider(IExternalScopeProvider provider) => scopes = provider;
    public ILogger CreateLogger(string category) => category is WebSockets or Dispatcher ? this : NullLogger.Instance;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel level) => true;
    public void Dispose() { }

    public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (eventId.Name is not ("MessageReceived" or "ReceivedBytes" or "ClosedPrematurely" or "ErrorWritingFrame" or "SendErrored"))
            return;
        scopes?.ForEachScope(static (scope, args) =>
        {
            if (scope is IReadOnlyList<KeyValuePair<string, object?>> { Count: 1 } fields
                && fields[0] is { Key: "TransportConnectionId", Value: string id })
                args.diagnostics.Received(id, args.exception);
        }, (diagnostics, exception));
    }
}
