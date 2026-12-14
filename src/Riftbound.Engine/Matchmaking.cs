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
    string? Message = null)
{
    internal MatchmakingQueueEntry? Entry { get; init; }
    public bool CreatedMatch { get; internal init; }

    // The entry stays with the in-flight enqueue, so a later cancel or match can
    // update its result even after it has been removed from the waiting list.
    public MatchmakingQueueResult ReadCurrent() => Entry?.Current ?? this;
}

internal class MatchmakingQueueEntry
{
    private MatchmakingQueueResult current;
    private readonly HashSet<string> waitingConnectionIds = new(StringComparer.Ordinal);

    public MatchmakingQueueEntry(string playerId)
    {
        PlayerId = playerId;
        current = new(MatchmakingStates.Queued, playerId) { Entry = this };
    }

    public string PlayerId { get; }
    public MatchmakingQueueResult Current => Volatile.Read(ref current);

    // Queue callers hold the owning queue gate while changing these page memberships.
    public void AddWaitingConnection(string connectionId) => waitingConnectionIds.Add(connectionId);
    public bool RemoveWaitingConnection(string connectionId) => waitingConnectionIds.Remove(connectionId);
    public bool HasWaitingConnections => waitingConnectionIds.Count > 0;

    public void Complete(MatchmakingQueueResult result) => Volatile.Write(ref current, result);
}

public interface IMatchmakingQueue
{
    // Apply runs inside the affected accounts' operation. It updates local state only.
    ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, string connectionId, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null, Func<bool>? isCurrentConnection = null);
    ValueTask<MatchmakingQueueResult> CancelAsync(string playerId, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null, Func<bool>? isCurrentConnection = null);
    // The caller owns the account while revoking its previous queue entry.
    void ForgetWaiting(string playerId);
    ValueTask LeaveAsync(string playerId, string connectionId, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null);
    ValueTask<MatchmakingQueueResult?> MatchWaitingAsync(CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null) => ValueTask.FromResult<MatchmakingQueueResult?>(null);
}

public sealed class InMemoryMatchmakingQueue : IMatchmakingQueue
{
    private readonly IMatchSessionRegistry sessions;
    private readonly Func<string> roomIdFactory;
    private readonly Func<bool>? canCreateSession;
    private readonly List<MatchmakingQueueEntry> waiting = [];
    private readonly object gate = new();

    public InMemoryMatchmakingQueue(IMatchSessionRegistry sessions)
        : this(sessions, RoomCodeGenerator.NewRoomId)
    {
    }

    public InMemoryMatchmakingQueue(IMatchSessionRegistry sessions, Func<string> roomIdFactory,
        Func<bool>? canCreateSession = null)
    {
        this.sessions = sessions;
        this.roomIdFactory = roomIdFactory;
        this.canCreateSession = canCreateSession;
    }

    public async ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, string connectionId,
        CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null, Func<bool>? isCurrentConnection = null)
    {
        playerId = NormalizeQueuedPlayer(playerId);

        MatchmakingQueueEntry? entry = null;
        try
        {
            using (await sessions.AccountOperations.BeginAsync(CancellationToken.None, playerId).ConfigureAwait(false))
            {
                if (isCurrentConnection?.Invoke() == false)
                    return new(MatchmakingStates.Rejected, playerId, ErrorCode: ErrorCodes.AuthenticationRequired, Message: "匹配需要先完成身份认证。");
                if (cancellationToken.IsCancellationRequested) return new(MatchmakingStates.Idle, playerId);
                lock (gate)
                {
                    if (waiting.Find(item => item.PlayerId == playerId) is { } existing)
                    {
                        existing.AddWaitingConnection(connectionId);
                        return existing.Current;
                    }
                }

                if (canCreateSession?.Invoke() == false)
                    return new(MatchmakingStates.Rejected, playerId, ErrorCode: ErrorCodes.ServerBusy, Message: RoomCapacity.BusyMessage);
                if (cancellationToken.IsCancellationRequested) return new(MatchmakingStates.Idle, playerId);
                entry = new MatchmakingQueueEntry(playerId);
                lock (gate)
                {
                    entry.AddWaitingConnection(connectionId);
                    waiting.Add(entry);
                }
                if (apply is not null) await apply(entry.Current, null).ConfigureAwait(false);
            }

            return await TryMatchAsync(entry, cancellationToken, apply, rollbackOnFailure: true,
                rollbackConnectionId: connectionId).ConfigureAwait(false)
                ?? entry.Current;
        }
        catch when (entry is not null)
        {
            using var account = await sessions.AccountOperations.BeginAsync(CancellationToken.None, playerId).ConfigureAwait(false);
            await RollBackAsync(entry, connectionId, apply).ConfigureAwait(false);
            if (entry.Current.State == MatchmakingStates.Matched) return entry.Current;
            throw;
        }
    }

    public async ValueTask<MatchmakingQueueResult?> MatchWaitingAsync(CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null)
    {
        MatchmakingQueueEntry[] candidates;
        lock (gate) candidates = waiting.Skip(1).ToArray();
        foreach (var candidate in candidates)
            if (await TryMatchAsync(candidate, cancellationToken, apply).ConfigureAwait(false) is { } match) return match;
        return null;
    }

    private async ValueTask<MatchmakingQueueResult?> TryMatchAsync(MatchmakingQueueEntry player, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply, bool rollbackOnFailure = false,
        string? rollbackConnectionId = null)
    {
        if (canCreateSession?.Invoke() == false) return null;
        MatchmakingQueueEntry[] opponents;
        lock (gate) opponents = waiting.Where(item => item.PlayerId != player.PlayerId).ToArray();
        foreach (var opponent in opponents)
        {
            using var accounts = sessions.AccountOperations.TryBegin(player.PlayerId, opponent.PlayerId);
            if (accounts is null) continue;
            lock (gate)
                if (!waiting.Contains(player) || !waiting.Contains(opponent)) continue;

            try
            {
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
                var match = new MatchmakingQueueResult(MatchmakingStates.Matched, player.PlayerId, roomId,
                    opponent.PlayerId, playerSession, opponentSession);
                lock (gate)
                {
                    waiting.Remove(player);
                    waiting.Remove(opponent);
                    player.Complete(match);
                    opponent.Complete(new(MatchmakingStates.Matched, opponent.PlayerId, roomId,
                        player.PlayerId, opponentSession, playerSession));
                }
                if (apply is not null) await apply(match, session).ConfigureAwait(false);
                return match with { CreatedMatch = true };
            }
            catch when (rollbackOnFailure)
            {
                // Remove the rejected admission before the background worker can pair it again.
                if (rollbackConnectionId is not null)
                    await RollBackAsync(player, rollbackConnectionId, apply).ConfigureAwait(false);
                throw;
            }
        }
        return null;
    }

    public async ValueTask<MatchmakingQueueResult> CancelAsync(string playerId, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null, Func<bool>? isCurrentConnection = null)
    {
        playerId = NormalizeQueuedPlayer(playerId);
        using var account = await sessions.AccountOperations.BeginAsync(cancellationToken, playerId).ConfigureAwait(false);
        if (isCurrentConnection?.Invoke() == false)
            return new(MatchmakingStates.Rejected, playerId, ErrorCode: ErrorCodes.AuthenticationRequired, Message: "匹配需要先完成身份认证。");
        var result = RemoveWaiting(playerId, MatchmakingStates.Cancelled) ?? new(MatchmakingStates.Idle, playerId);
        if (apply is not null) await apply(result, null).ConfigureAwait(false);
        return result;
    }

    public async ValueTask LeaveAsync(string playerId, string connectionId, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null)
    {
        playerId = NormalizeQueuedPlayer(playerId);
        using var account = await sessions.AccountOperations.BeginAsync(cancellationToken, playerId).ConfigureAwait(false);
        MatchmakingQueueResult? result = null;
        lock (gate)
        {
            if (waiting.Find(entry => entry.PlayerId == playerId) is not { } entry
                || !entry.RemoveWaitingConnection(connectionId)) return;
            if (!entry.HasWaitingConnections)
            {
                waiting.Remove(entry);
                result = new(MatchmakingStates.Idle, playerId);
                entry.Complete(result);
            }
        }

        if (result is not null && apply is not null)
            await apply(result, null).ConfigureAwait(false);
    }

    public void ForgetWaiting(string playerId) => RemoveWaiting(playerId, MatchmakingStates.Idle);

    private MatchmakingQueueResult? RemoveWaiting(string playerId, string state)
    {
        lock (gate)
        {
            if (waiting.Find(entry => entry.PlayerId == playerId) is not { } entry) return null;
            waiting.Remove(entry);
            var result = new MatchmakingQueueResult(state, playerId);
            entry.Complete(result);
            return result;
        }
    }

    private async ValueTask RollBackAsync(MatchmakingQueueEntry entry, string connectionId,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply)
    {
        MatchmakingQueueResult? result = null;
        lock (gate)
        {
            // Roll back only the page whose enqueue failed. Another tab may have joined meanwhile.
            if (!waiting.Contains(entry) || !entry.RemoveWaitingConnection(connectionId)) return;
            if (!entry.HasWaitingConnections)
            {
                waiting.Remove(entry);
                result = new(MatchmakingStates.Idle, entry.PlayerId);
                entry.Complete(result);
            }
        }
        if (result is not null && apply is not null) await apply(result, null).ConfigureAwait(false);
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
