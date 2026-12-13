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
    // Apply runs inside the affected accounts' operation. It updates local state only.
    ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null);
    ValueTask<MatchmakingQueueResult> CancelAsync(string playerId, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null);
    // The caller owns the account while revoking its previous queue entry.
    void ForgetWaiting(string playerId);
    ValueTask RemoveDisconnectedAsync(string playerId, CancellationToken cancellationToken);
    ValueTask<MatchmakingQueueResult?> MatchWaitingAsync(CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null) => ValueTask.FromResult<MatchmakingQueueResult?>(null);
}

public sealed class InMemoryMatchmakingQueue : IMatchmakingQueue
{
    private readonly IMatchSessionRegistry sessions;
    private readonly Func<string> roomIdFactory;
    private readonly PlayerConnections? connections;
    private readonly Func<bool>? canCreateSession;
    private readonly List<Entry> waiting = [];
    private readonly object gate = new();

    private sealed class Entry(string playerId)
    {
        public string PlayerId { get; } = playerId;
    }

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
    }

    public async ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null)
    {
        playerId = NormalizeQueuedPlayer(playerId);
        Entry entry;
        var queued = new MatchmakingQueueResult(MatchmakingStates.Queued, playerId);
        using (await sessions.AccountOperations.BeginAsync(cancellationToken, playerId).ConfigureAwait(false))
        {
            if (connections?.IsConnected(playerId) == false) return new(MatchmakingStates.Idle, playerId);
            lock (gate)
            {
                if (waiting.Any(item => item.PlayerId == playerId)) return queued;
                if (canCreateSession?.Invoke() == false)
                    return new(MatchmakingStates.Rejected, playerId, ErrorCode: ErrorCodes.ServerBusy, Message: RoomCapacity.BusyMessage);
                waiting.Add(entry = new Entry(playerId));
            }
            if (apply is not null) await apply(queued, null).ConfigureAwait(false);
        }

        return await TryMatchAsync(entry, cancellationToken, apply).ConfigureAwait(false) ?? queued;
    }

    public async ValueTask<MatchmakingQueueResult?> MatchWaitingAsync(CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null)
    {
        Entry[] candidates;
        lock (gate) candidates = waiting.Skip(1).ToArray();
        foreach (var candidate in candidates)
            if (await TryMatchAsync(candidate, cancellationToken, apply).ConfigureAwait(false) is { } match) return match;
        return null;
    }

    private async ValueTask<MatchmakingQueueResult?> TryMatchAsync(Entry player, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply)
    {
        if (canCreateSession?.Invoke() == false) return null;
        Entry[] opponents;
        lock (gate) opponents = waiting.Where(item => item.PlayerId != player.PlayerId).ToArray();
        foreach (var opponent in opponents)
        {
            using var accounts = sessions.AccountOperations.TryBegin(player.PlayerId, opponent.PlayerId);
            if (accounts is null) continue;
            if (connections?.IsConnected(player.PlayerId) == false || connections?.IsConnected(opponent.PlayerId) == false)
                continue;
            lock (gate)
                if (!waiting.Contains(player) || !waiting.Contains(opponent)) continue;

            var roomId = NormalizeRoomId(roomIdFactory());
            using var roomOperation = await sessions.RoomOperations.BeginAsync(cancellationToken, roomId).ConfigureAwait(false);
            IMatchSession session;
            try
            {
                session = await sessions.GetOrCreateQuickRoomAsync(roomId, cancellationToken).ConfigureAwait(false);
            }
            catch (MatchSessionException exception) when (exception.Code == ErrorCodes.ServerBusy)
            {
                return null;
            }

            if (session.OpeningRule != OpeningRules.Standard || session.RewindAllowed)
                throw new InvalidOperationException("快速匹配只支持关闭回退的标准开局房间。");
            // The pair owns both queue entries until both seats commit.
            var opponentSession = await session.EnsurePlayerAsync(opponent.PlayerId, CancellationToken.None).ConfigureAwait(false);
            var playerSession = await session.EnsurePlayerAsync(player.PlayerId, CancellationToken.None).ConfigureAwait(false);
            lock (gate)
            {
                waiting.Remove(opponent);
                waiting.Remove(player);
            }
            var match = new MatchmakingQueueResult(MatchmakingStates.Matched, player.PlayerId, roomId,
                opponent.PlayerId, playerSession, opponentSession);
            if (apply is not null) await apply(match, session).ConfigureAwait(false);
            return match;
        }
        return null;
    }

    public async ValueTask<MatchmakingQueueResult> CancelAsync(string playerId, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null)
    {
        playerId = NormalizeQueuedPlayer(playerId);
        using var account = await sessions.AccountOperations.BeginAsync(cancellationToken, playerId).ConfigureAwait(false);
        var result = new MatchmakingQueueResult(RemoveWaiting(playerId) ? MatchmakingStates.Cancelled : MatchmakingStates.Idle, playerId);
        if (apply is not null) await apply(result, null).ConfigureAwait(false);
        return result;
    }

    public async ValueTask RemoveDisconnectedAsync(string playerId, CancellationToken cancellationToken)
    {
        playerId = NormalizeQueuedPlayer(playerId);
        using var account = await sessions.AccountOperations.BeginAsync(cancellationToken, playerId).ConfigureAwait(false);
        if (connections?.IsConnected(playerId) == false) RemoveWaiting(playerId);
    }

    public void ForgetWaiting(string playerId) => RemoveWaiting(playerId);

    private bool RemoveWaiting(string playerId)
    {
        lock (gate) return waiting.RemoveAll(entry => entry.PlayerId == playerId) > 0;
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
