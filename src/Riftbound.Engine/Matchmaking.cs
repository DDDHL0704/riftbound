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
    PlayerSessionDto? OpponentSession = null);

public interface IMatchmakingQueue
{
    ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, CancellationToken cancellationToken);

    ValueTask<MatchmakingQueueResult> CancelAsync(string playerId, CancellationToken cancellationToken);

    ValueTask RemoveDisconnectedAsync(string playerId, CancellationToken cancellationToken);
}

public sealed class InMemoryMatchmakingQueue : IMatchmakingQueue
{
    private readonly IMatchSessionRegistry sessions;
    private readonly Func<string> roomIdFactory;
    private readonly PlayerConnections? connections;
    private readonly IDeckQueueLock? deckQueueLock;
    private readonly Queue<string> waitingOrder = new();
    private readonly HashSet<string> waitingPlayers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IDisposable> queueLeases = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim gate = new(1, 1);

    public InMemoryMatchmakingQueue(IMatchSessionRegistry sessions)
        : this(sessions, RoomCodeGenerator.NewRoomId)
    {
    }

    public InMemoryMatchmakingQueue(IMatchSessionRegistry sessions, Func<string> roomIdFactory, PlayerConnections? connections = null, IDeckQueueLock? deckQueueLock = null)
    {
        this.sessions = sessions;
        this.roomIdFactory = roomIdFactory;
        this.connections = connections;
        this.deckQueueLock = deckQueueLock;
    }

    public async ValueTask<MatchmakingQueueResult> EnqueueAsync(
        string playerId,
        CancellationToken cancellationToken)
    {
        var normalizedPlayerId = NormalizeQueuedPlayer(playerId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (connections is not null && !connections.IsConnected(normalizedPlayerId))
            {
                return new MatchmakingQueueResult(MatchmakingStates.Idle, normalizedPlayerId);
            }

            if (waitingPlayers.Contains(normalizedPlayerId))
            {
                return new MatchmakingQueueResult(MatchmakingStates.Queued, normalizedPlayerId);
            }

            IDisposable? currentLease = deckQueueLock is null
                ? null
                : await deckQueueLock.EnterQueueAsync(normalizedPlayerId, cancellationToken).ConfigureAwait(false);
            try
            {
                while (waitingOrder.Count > 0)
                {
                    var opponentPlayerId = waitingOrder.Peek();
                    if (!waitingPlayers.Contains(opponentPlayerId)
                        || (connections is not null && !connections.IsConnected(opponentPlayerId))
                        || string.Equals(opponentPlayerId, normalizedPlayerId, StringComparison.Ordinal))
                    {
                        waitingOrder.Dequeue();
                        waitingPlayers.Remove(opponentPlayerId);
                        ReleaseQueueLease(opponentPlayerId);
                        continue;
                    }

                    var roomId = NormalizeRoomId(roomIdFactory());
                    var session = await sessions.GetOrCreateQuickRoomAsync(roomId, cancellationToken).ConfigureAwait(false);
                    if (session.OpeningRule != OpeningRules.Standard || session.RewindAllowed)
                        throw new InvalidOperationException("快速匹配只支持关闭回退的标准开局房间。");
                    var opponentSession = await session.EnsurePlayerAsync(opponentPlayerId, cancellationToken)
                        .ConfigureAwait(false);
                    var playerSession = await session.EnsurePlayerAsync(normalizedPlayerId, cancellationToken)
                        .ConfigureAwait(false);

                    waitingOrder.Dequeue();
                    waitingPlayers.Remove(opponentPlayerId);
                    ReleaseQueueLease(opponentPlayerId);
                    currentLease?.Dispose();
                    currentLease = null;
                    return new MatchmakingQueueResult(
                        MatchmakingStates.Matched,
                        normalizedPlayerId,
                        roomId,
                        opponentPlayerId,
                        playerSession,
                        opponentSession);
                }

                waitingPlayers.Add(normalizedPlayerId);
                waitingOrder.Enqueue(normalizedPlayerId);
                if (currentLease is not null)
                {
                    queueLeases[normalizedPlayerId] = currentLease;
                    currentLease = null;
                }
                return new MatchmakingQueueResult(MatchmakingStates.Queued, normalizedPlayerId);
            }
            finally
            {
                currentLease?.Dispose();
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public async ValueTask<MatchmakingQueueResult> CancelAsync(
        string playerId,
        CancellationToken cancellationToken)
    {
        var normalizedPlayerId = NormalizeQueuedPlayer(playerId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!waitingPlayers.Remove(normalizedPlayerId))
                return new MatchmakingQueueResult(MatchmakingStates.Idle, normalizedPlayerId);
            ReleaseQueueLease(normalizedPlayerId);
            return new MatchmakingQueueResult(MatchmakingStates.Cancelled, normalizedPlayerId);
        }
        finally
        {
            gate.Release();
        }
    }

    public async ValueTask RemoveDisconnectedAsync(string playerId, CancellationToken cancellationToken)
    {
        var normalizedPlayerId = NormalizeQueuedPlayer(playerId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Recheck inside the queue lock: an older connection closing must not
            // cancel a newer connection's queue entry.
            if (connections is not null && !connections.IsConnected(normalizedPlayerId))
            {
                if (waitingPlayers.Remove(normalizedPlayerId)) ReleaseQueueLease(normalizedPlayerId);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private void ReleaseQueueLease(string playerId)
    {
        if (queueLeases.Remove(playerId, out var lease)) lease.Dispose();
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
