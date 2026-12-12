using Riftbound.Contracts;

namespace Riftbound.Engine;

public static class MatchmakingStates
{
    public const string Queued = "QUEUED";
    public const string Matched = "MATCHED";
    public const string Cancelled = "CANCELLED";
    public const string Idle = "IDLE";
    public const string Rejected = "REJECTED";
}

public sealed record MatchmakingQueueResult(
    string State,
    string PlayerId,
    string? RoomId = null,
    string? OpponentPlayerId = null,
    PlayerSessionDto? PlayerSession = null,
    PlayerSessionDto? OpponentSession = null,
    string? ErrorCode = null,
    string? Message = null);

public interface IMatchmakingQueue
{
    ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, CancellationToken cancellationToken);

    ValueTask<MatchmakingQueueResult> CancelAsync(string playerId, CancellationToken cancellationToken);

    ValueTask RemoveDisconnectedAsync(string playerId, CancellationToken cancellationToken);
    ValueTask<MatchmakingQueueResult?> MatchWaitingAsync(CancellationToken cancellationToken) => ValueTask.FromResult<MatchmakingQueueResult?>(null);
}

public sealed class InMemoryMatchmakingQueue : IMatchmakingQueue
{
    private readonly IMatchSessionRegistry sessions;
    private readonly Func<string> roomIdFactory;
    private readonly PlayerConnections? connections;
    private readonly Func<bool>? canCreateSession;
    private readonly AccountOperations accountOperations;
    private readonly List<string> waiting = [];
    private readonly SemaphoreSlim gate = new(1, 1);

    public InMemoryMatchmakingQueue(IMatchSessionRegistry sessions)
        : this(sessions, RoomCodeGenerator.NewRoomId)
    {
    }

    public InMemoryMatchmakingQueue(IMatchSessionRegistry sessions, Func<string> roomIdFactory, PlayerConnections? connections = null, Func<bool>? canCreateSession = null)
    {
        this.sessions = sessions;
        this.roomIdFactory = roomIdFactory;
        this.connections = connections;
        this.canCreateSession = canCreateSession;
        accountOperations = sessions.AccountOperations;
    }

    public async ValueTask<MatchmakingQueueResult> EnqueueAsync(
        string playerId,
        CancellationToken cancellationToken)
    {
        var normalizedPlayerId = NormalizeQueuedPlayer(playerId);
        using var accountOperation = await accountOperations.BeginAsync(cancellationToken, normalizedPlayerId).ConfigureAwait(false);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (connections is not null && !connections.IsConnected(normalizedPlayerId))
            {
                return new MatchmakingQueueResult(MatchmakingStates.Idle, normalizedPlayerId);
            }

            if (waiting.Contains(normalizedPlayerId, StringComparer.Ordinal))
                return new(MatchmakingStates.Queued, normalizedPlayerId);
            if (canCreateSession?.Invoke() == false)
                return new(MatchmakingStates.Rejected, normalizedPlayerId, ErrorCode: ErrorCodes.ServerBusy,
                    Message: RoomCapacity.BusyMessage);

            waiting.Add(normalizedPlayerId);
            accountOperation.Dispose();
            try
            {
                return await TryMatchAsync(normalizedPlayerId, cancellationToken).ConfigureAwait(false)
                    ?? new(MatchmakingStates.Queued, normalizedPlayerId);
            }
            catch
            {
                waiting.Remove(normalizedPlayerId);
                throw;
            }
        }
        finally { gate.Release(); }
    }

    public async ValueTask<MatchmakingQueueResult?> MatchWaitingAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (canCreateSession?.Invoke() == false) return null;
            RemoveOfflinePlayers();
            return waiting.Count < 2 ? null : await TryMatchAsync(waiting[1], cancellationToken).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    private async ValueTask<MatchmakingQueueResult?> TryMatchAsync(string playerId, CancellationToken cancellationToken)
    {
        RemoveOfflinePlayers();
        if (!waiting.Contains(playerId, StringComparer.Ordinal)) return new(MatchmakingStates.Idle, playerId);
        var opponent = waiting.FirstOrDefault(candidate => candidate != playerId);
        if (opponent is null) return null;

        using var operation = accountOperations.TryBegin(playerId, opponent);
        if (operation is null || connections?.IsConnected(playerId) == false
            || connections?.IsConnected(opponent) == false) return null;

        var roomId = NormalizeRoomId(roomIdFactory());
        IMatchSession session;
        try
        {
            session = await sessions.GetOrCreateQuickRoomAsync(roomId, cancellationToken).ConfigureAwait(false);
        }
        catch (MatchSessionException exception) when (exception.Code == ErrorCodes.ServerBusy)
        {
            // A room can claim the final slot after enqueue. Leave both entries in order for the retry.
            return null;
        }

        if (session.OpeningRule != OpeningRules.Standard || session.RewindAllowed)
            throw new InvalidOperationException("快速匹配只支持关闭回退的标准开局房间。");
        var opponentSession = await session.EnsurePlayerAsync(opponent, cancellationToken).ConfigureAwait(false);
        var playerSession = await session.EnsurePlayerAsync(playerId, cancellationToken).ConfigureAwait(false);
        waiting.Remove(opponent);
        waiting.Remove(playerId);
        return new(MatchmakingStates.Matched, playerId, roomId, opponent, playerSession, opponentSession);
    }

    public async ValueTask<MatchmakingQueueResult> CancelAsync(string playerId, CancellationToken cancellationToken)
    {
        var normalizedPlayerId = NormalizeQueuedPlayer(playerId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return new(waiting.Remove(normalizedPlayerId) ? MatchmakingStates.Cancelled : MatchmakingStates.Idle,
                normalizedPlayerId);
        }
        finally { gate.Release(); }
    }

    public async ValueTask RemoveDisconnectedAsync(string playerId, CancellationToken cancellationToken)
    {
        var normalizedPlayerId = NormalizeQueuedPlayer(playerId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (connections?.IsConnected(normalizedPlayerId) == false) waiting.Remove(normalizedPlayerId);
        }
        finally { gate.Release(); }
    }

    private void RemoveOfflinePlayers()
    {
        if (connections is not null) waiting.RemoveAll(player => !connections.IsConnected(player));
    }

    private static string NormalizeQueuedPlayer(string playerId)
    {
        var normalizedPlayerId = PlayerIdentityService.NormalizeHandle(playerId);
        if (normalizedPlayerId.Length == 0)
        {
            throw new ArgumentException("请提供玩家名称。");
        }

        return normalizedPlayerId;
    }

    private static string NormalizeRoomId(string roomId)
    {
        var normalized = (roomId ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized.Length == 0)
        {
            throw new InvalidOperationException("暂时无法创建匹配房间。");
        }

        return normalized;
    }

}
