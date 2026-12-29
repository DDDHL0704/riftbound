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
    private readonly Dictionary<string, CancellationToken> waitingConnections = new(StringComparer.Ordinal);

    public MatchmakingQueueEntry(string playerId, MatchmakingDeckDto? deck)
    {
        PlayerId = playerId;
        Deck = deck;
        current = new(MatchmakingStates.Queued, playerId) { Entry = this };
    }

    public string PlayerId { get; }
    public MatchmakingDeckDto? Deck { get; }
    public MatchmakingQueueResult Current => Volatile.Read(ref current);

    // Queue callers hold the owning queue gate while changing these page memberships.
    public void AddWaitingConnection(string connectionId, CancellationToken disconnected) =>
        waitingConnections[connectionId] = disconnected;
    public bool RemoveWaitingConnection(string connectionId) => waitingConnections.Remove(connectionId);
    public bool HasWaitingConnections => waitingConnections.Count > 0;
    public bool HasLiveWaitingConnections => waitingConnections.Values.Any(token => !token.IsCancellationRequested);

    public void Complete(MatchmakingQueueResult result) => Volatile.Write(ref current, result);

    public IReadOnlyDictionary<string, MatchmakingDeckDto>? DecksWith(MatchmakingQueueEntry opponent)
    {
        if (Deck is null && opponent.Deck is null) return null;
        var decks = new Dictionary<string, MatchmakingDeckDto>(StringComparer.Ordinal);
        if (Deck is not null) decks.Add(PlayerId, Deck);
        if (opponent.Deck is not null) decks.Add(opponent.PlayerId, opponent.Deck);
        return decks;
    }
}

// One scan uses one set of handles. A newly queued page gets its own scan.
internal sealed class MatchmakingBatch<T>(T[] players, ITournamentStore? tournaments) where T : MatchmakingQueueEntry
{
    public T[] Players => players;
    private IReadOnlySet<string>? pending;
    private long revision;

    public bool IsCurrent => tournaments is null || revision == tournaments.PendingMatchRevision;

    public T[] OpponentsOf(T player) =>
        players.Where(item => item.PlayerId != player.PlayerId && item.Current.State == MatchmakingStates.Queued).ToArray();

    public async ValueTask<IReadOnlySet<string>?> PendingAsync(CancellationToken cancellationToken)
    {
        if (tournaments is null) return null;
        // Read lazily after the first eligible pair takes its account locks. A round can change between pairs.
        while (pending is null || !IsCurrent)
        {
            revision = tournaments.PendingMatchRevision;
            pending = await tournaments.FindPendingPlayersAsync(players.Select(entry => entry.PlayerId).ToArray(),
                cancellationToken).ConfigureAwait(false);
        }
        return pending;
    }
}

public interface IMatchmakingQueue
{
    // Apply runs inside the affected accounts' operation. It updates local state only.
    ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, string connectionId, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null, Func<bool>? isCurrentConnection = null,
        MatchmakingDeckDto? deck = null);
    ValueTask<MatchmakingQueueResult> CancelAsync(string playerId, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null, Func<bool>? isCurrentConnection = null);
    // The caller owns the account while revoking its previous queue entry.
    void ForgetWaiting(string playerId);
    int QueuedCount => 0;
    bool IsWaiting(string playerId);
    // The caller owns the account while removing a connection and updating its queue status.
    bool LeaveWaitingConnection(string playerId, string connectionId);
    ValueTask<MatchmakingQueueResult?> MatchWaitingAsync(CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null) => ValueTask.FromResult<MatchmakingQueueResult?>(null);
}

public sealed class InMemoryMatchmakingQueue : IMatchmakingQueue
{
    private readonly IMatchSessionRegistry sessions;
    private readonly Func<string> roomIdFactory;
    private readonly Func<bool>? canCreateSession;
    private readonly PlayerConnections? playerConnections;
    private readonly ITournamentStore? tournaments;
    private readonly List<MatchmakingQueueEntry> waiting = [];
    private readonly object gate = new();
    private readonly Dictionary<string, int> enqueuing = new(StringComparer.Ordinal);

    public InMemoryMatchmakingQueue(IMatchSessionRegistry sessions)
        : this(sessions, RoomCodeGenerator.NewRoomId)
    {
    }

    public InMemoryMatchmakingQueue(IMatchSessionRegistry sessions, Func<string> roomIdFactory,
        Func<bool>? canCreateSession = null, PlayerConnections? playerConnections = null,
        ITournamentStore? tournaments = null)
    {
        this.sessions = sessions;
        this.roomIdFactory = roomIdFactory;
        this.canCreateSession = canCreateSession;
        this.playerConnections = playerConnections;
        this.tournaments = tournaments;
    }

    public async ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, string connectionId,
        CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null, Func<bool>? isCurrentConnection = null,
        MatchmakingDeckDto? deck = null)
    {
        playerId = NormalizeQueuedPlayer(playerId);

        MatchmakingQueueEntry? entry = null;
        try
        {
            ValueTask<IDisposable> admission;
            lock (gate)
            {
                enqueuing[playerId] = enqueuing.GetValueOrDefault(playerId) + 1;
                // Reserve the account before a cancellation can observe the unfinished enqueue.
                admission = sessions.AccountOperations.BeginAsync(CancellationToken.None, playerId);
            }
            using (await admission.ConfigureAwait(false))
            {
                if (isCurrentConnection?.Invoke() == false)
                    return new(MatchmakingStates.Rejected, playerId, ErrorCode: ErrorCodes.AuthenticationRequired, Message: "匹配需要先完成身份认证。");
                if (cancellationToken.IsCancellationRequested) return new(MatchmakingStates.Idle, playerId);
                if (tournaments is not null
                    && await TournamentQueueRules.HasPendingMatchAsync(tournaments, playerId, cancellationToken).ConfigureAwait(false))
                    return new(MatchmakingStates.Rejected, playerId, ErrorCode: ErrorCodes.PlayerBusy,
                        Message: TournamentQueueRules.PendingMatchMessage);
                if (await sessions.FindActiveRoomForPlayerAsync(playerId, cancellationToken).ConfigureAwait(false) is not null)
                    return new(MatchmakingStates.Rejected, playerId, ErrorCode: ErrorCodes.PlayerBusy, Message: "请先离开当前房间。");
                if (cancellationToken.IsCancellationRequested) return new(MatchmakingStates.Idle, playerId);
                lock (gate)
                {
                    if (cancellationToken.IsCancellationRequested) return new(MatchmakingStates.Idle, playerId);
                    if (waiting.Find(item => item.PlayerId == playerId) is { } existing)
                    {
                        existing.AddWaitingConnection(connectionId, cancellationToken);
                        return existing.Current;
                    }
                }

                if (canCreateSession?.Invoke() == false)
                    return new(MatchmakingStates.Rejected, playerId, ErrorCode: ErrorCodes.ServerBusy, Message: RoomCapacity.BusyMessage);
                if (cancellationToken.IsCancellationRequested) return new(MatchmakingStates.Idle, playerId);
                entry = new MatchmakingQueueEntry(playerId, deck);
                lock (gate)
                {
                    if (cancellationToken.IsCancellationRequested) return new(MatchmakingStates.Idle, playerId);
                    entry.AddWaitingConnection(connectionId, cancellationToken);
                    waiting.Add(entry);
                }
                if (apply is not null) await apply(entry.Current, null).ConfigureAwait(false);
            }

            return await TryMatchAsync(entry, Candidates(), cancellationToken, apply, rollbackOnFailure: true,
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
        finally
        {
            lock (gate)
            {
                if (enqueuing[playerId] == 1) enqueuing.Remove(playerId);
                else enqueuing[playerId]--;
            }
        }
    }

    private MatchmakingBatch<MatchmakingQueueEntry> Candidates()
    {
        lock (gate) return new(waiting.ToArray(), tournaments);
    }

    public async ValueTask<MatchmakingQueueResult?> MatchWaitingAsync(CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null)
    {
        var batch = Candidates();
        foreach (var candidate in batch.Players.Skip(1))
            if (await TryMatchAsync(candidate, batch, cancellationToken, apply).ConfigureAwait(false) is { } match) return match;
        return null;
    }

    private async ValueTask<MatchmakingQueueResult?> TryMatchAsync(MatchmakingQueueEntry player,
        MatchmakingBatch<MatchmakingQueueEntry> batch, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply, bool rollbackOnFailure = false,
        string? rollbackConnectionId = null)
    {
        if (canCreateSession?.Invoke() == false) return null;
        if (player.Current.State != MatchmakingStates.Queued) return null;
        var opponents = batch.OpponentsOf(player);
        foreach (var opponent in opponents)
        {
            using var accounts = sessions.AccountOperations.TryBegin(player.PlayerId, opponent.PlayerId);
            if (accounts is null) continue;
            bool playerUnavailable;
            bool opponentUnavailable;
            lock (gate)
            {
                if (!waiting.Contains(player) || !waiting.Contains(opponent)) continue;
                // The transport may cancel a waiting page before the Hub runs disconnect cleanup.
                playerUnavailable = !player.HasLiveWaitingConnections || playerConnections?.IsConnected(player.PlayerId) == false;
                opponentUnavailable = !opponent.HasLiveWaitingConnections || playerConnections?.IsConnected(opponent.PlayerId) == false;
            }

            if (await batch.PendingAsync(cancellationToken).ConfigureAwait(false) is { } pending)
            {
                playerUnavailable |= pending.Contains(player.PlayerId);
                opponentUnavailable |= pending.Contains(opponent.PlayerId);
            }
            if (playerUnavailable || opponentUnavailable)
            {
                var playerIdle = playerUnavailable ? RemoveWaiting(player.PlayerId, MatchmakingStates.Idle) : null;
                var opponentIdle = opponentUnavailable ? RemoveWaiting(opponent.PlayerId, MatchmakingStates.Idle) : null;
                if (apply is not null && playerIdle is not null) await apply(playerIdle, null).ConfigureAwait(false);
                if (apply is not null && opponentIdle is not null) await apply(opponentIdle, null).ConfigureAwait(false);
                if (playerUnavailable) return null;
                continue;
            }

            try
            {
                var roomId = NormalizeRoomId(roomIdFactory());
                using var roomOperation = await sessions.RoomOperations.BeginAsync(cancellationToken, roomId).ConfigureAwait(false);
                var playerDisconnected = !player.HasLiveWaitingConnections
                    || playerConnections?.IsConnected(player.PlayerId) == false;
                var opponentDisconnected = !opponent.HasLiveWaitingConnections
                    || playerConnections?.IsConnected(opponent.PlayerId) == false;
                if (playerDisconnected || opponentDisconnected)
                {
                    var removedPlayer = playerDisconnected ? RemoveWaiting(player.PlayerId, MatchmakingStates.Idle) : null;
                    var removedOpponent = opponentDisconnected ? RemoveWaiting(opponent.PlayerId, MatchmakingStates.Idle) : null;
                    if (apply is not null && removedPlayer is not null) await apply(removedPlayer, null).ConfigureAwait(false);
                    if (apply is not null && removedOpponent is not null) await apply(removedOpponent, null).ConfigureAwait(false);
                    if (playerDisconnected) return null;
                    continue;
                }
                PairedRoom room;
                try
                {
                    // A tournament may start while the room is busy. Leave both entries for the next scan.
                    if (!batch.IsCurrent) return null;
                    room = await sessions.CreateQuickPairAsync(roomId, opponent.PlayerId, player.PlayerId,
                        player.DecksWith(opponent), cancellationToken).ConfigureAwait(false);
                }
                catch (MatchSessionException exception) when (exception.Code == ErrorCodes.ServerBusy)
                {
                    return null;
                }
                var (session, opponentSession, playerSession) = room;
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
            catch (PairedSeatWriteException)
            {
                var rejected = new MatchmakingQueueResult(MatchmakingStates.Rejected, player.PlayerId,
                    OpponentPlayerId: opponent.PlayerId, ErrorCode: ErrorCodes.MatchmakingFailed,
                    Message: "双人房间入座失败，请重新排队。");
                lock (gate)
                {
                    waiting.Remove(player);
                    waiting.Remove(opponent);
                    player.Complete(rejected);
                    opponent.Complete(rejected with { PlayerId = opponent.PlayerId, OpponentPlayerId = player.PlayerId });
                }
                if (apply is not null) await apply(rejected, null).ConfigureAwait(false);
                return rejected;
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
        using var account = IsWaitingOrEnqueuing(playerId)
            ? await sessions.AccountOperations.BeginAsync(cancellationToken, playerId).ConfigureAwait(false)
            : null;
        if (isCurrentConnection?.Invoke() == false)
            return new(MatchmakingStates.Rejected, playerId, ErrorCode: ErrorCodes.AuthenticationRequired, Message: "匹配需要先完成身份认证。");
        var cancelled = account is null ? null : RemoveWaiting(playerId, MatchmakingStates.Cancelled);
        if (cancelled is null)
            return sessions.FindActiveMatchmaking(playerId, MatchModes.Quick) ?? new(MatchmakingStates.Idle, playerId);
        if (apply is not null) await apply(cancelled, null).ConfigureAwait(false);
        return cancelled;
    }

    public bool LeaveWaitingConnection(string playerId, string connectionId)
    {
        playerId = NormalizeQueuedPlayer(playerId);
        lock (gate)
        {
            if (waiting.Find(entry => entry.PlayerId == playerId) is not { } entry
                || !entry.RemoveWaitingConnection(connectionId) || entry.HasWaitingConnections)
                return false;

            waiting.Remove(entry);
            entry.Complete(new(MatchmakingStates.Idle, playerId));
            return true;
        }
    }

    public async ValueTask LeaveAsync(string playerId, string connectionId, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null)
    {
        using var account = await sessions.AccountOperations.BeginAsync(cancellationToken, playerId).ConfigureAwait(false);
        if (LeaveWaitingConnection(playerId, connectionId) && apply is not null)
            await apply(new(MatchmakingStates.Idle, NormalizeQueuedPlayer(playerId)), null).ConfigureAwait(false);
    }

    public void ForgetWaiting(string playerId) => RemoveWaiting(playerId, MatchmakingStates.Idle);

    public int QueuedCount
    {
        // One entry per account, even if several pages are waiting for the same match.
        get { lock (gate) return waiting.Count(entry => entry.HasLiveWaitingConnections); }
    }

    public bool IsWaiting(string playerId)
    {
        lock (gate) return waiting.Any(entry => entry.PlayerId == playerId);
    }

    private bool IsWaitingOrEnqueuing(string playerId)
    {
        lock (gate) return enqueuing.ContainsKey(playerId) || waiting.Any(entry => entry.PlayerId == playerId);
    }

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
