using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed class RankedMatchmakingQueue(
    IMatchSessionRegistry sessions, ILadderStore ladder, TimeProvider clock,
    Func<string>? roomIdFactory = null, Func<bool>? canCreateSession = null,
    PlayerConnections? playerConnections = null, ITournamentStore? tournaments = null) : IMatchmakingQueue
{
    private sealed record PairingData(string Season, long Revision, int Rating, string? LatestOpponent);

    private sealed class Entry(string playerId, DateTimeOffset queuedAt, PairingData data, MatchmakingDeckDto? deck)
        : MatchmakingQueueEntry(playerId, deck)
    {
        public DateTimeOffset QueuedAt { get; } = queuedAt;
        public PairingData Data { get; set; } = data;
    }

    private readonly List<Entry> waiting = [];
    private readonly object gate = new();
    private readonly Dictionary<string, int> enqueuing = new(StringComparer.Ordinal);
    private readonly ITournamentStore? tournamentStore = tournaments;

    public async ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, string connectionId,
        CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null, Func<bool>? isCurrentConnection = null,
        MatchmakingDeckDto? deck = null)
    {
        playerId = PlayerIdentityService.NormalizeHandle(playerId);
        if (playerId.Length == 0) throw new ArgumentException("请提供玩家名称。", nameof(playerId));

        Entry? entry = null;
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
                if (tournamentStore is not null
                    && await TournamentQueueRules.HasPendingMatchAsync(tournamentStore, playerId, cancellationToken).ConfigureAwait(false))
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
                var now = clock.GetUtcNow();
                var season = LadderRules.SeasonAt(now).Id;
                var data = await ReadPairingDataAsync(playerId, season, ladder.PairingRevision, cancellationToken).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested) return new(MatchmakingStates.Idle, playerId);
                entry = new Entry(playerId, now, data, deck);
                lock (gate)
                {
                    if (cancellationToken.IsCancellationRequested) return new(MatchmakingStates.Idle, playerId);
                    entry.AddWaitingConnection(connectionId, cancellationToken);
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
        finally
        {
            lock (gate)
            {
                if (enqueuing[playerId] == 1) enqueuing.Remove(playerId);
                else enqueuing[playerId]--;
            }
        }
    }

    public async ValueTask<MatchmakingQueueResult?> MatchWaitingAsync(CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null)
    {
        Entry[] candidates;
        lock (gate) candidates = waiting.ToArray();
        foreach (var candidate in candidates)
            if (await TryMatchAsync(candidate, cancellationToken, apply).ConfigureAwait(false) is { } match) return match;
        return null;
    }

    public async ValueTask<MatchmakingQueueResult> CancelAsync(string playerId, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null, Func<bool>? isCurrentConnection = null)
    {
        playerId = PlayerIdentityService.NormalizeHandle(playerId);
        using var account = IsWaitingOrEnqueuing(playerId)
            ? await sessions.AccountOperations.BeginAsync(cancellationToken, playerId).ConfigureAwait(false)
            : null;
        if (isCurrentConnection?.Invoke() == false)
            return new(MatchmakingStates.Rejected, playerId, ErrorCode: ErrorCodes.AuthenticationRequired, Message: "匹配需要先完成身份认证。");
        var cancelled = account is null ? null : RemoveWaiting(playerId, MatchmakingStates.Cancelled);
        if (cancelled is null)
            return sessions.FindActiveMatchmaking(playerId, MatchModes.Ranked) ?? new(MatchmakingStates.Idle, playerId);
        if (apply is not null) await apply(cancelled, null).ConfigureAwait(false);
        return cancelled;
    }

    public bool LeaveWaitingConnection(string playerId, string connectionId)
    {
        playerId = PlayerIdentityService.NormalizeHandle(playerId);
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

    public ValueTask LeaveAsync(string playerId, string connectionId, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null) =>
        LeaveAsyncCompat(playerId, connectionId, cancellationToken, apply);

    private async ValueTask LeaveAsyncCompat(string playerId, string connectionId, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply)
    {
        using var account = await sessions.AccountOperations.BeginAsync(cancellationToken, playerId).ConfigureAwait(false);
        if (LeaveWaitingConnection(playerId, connectionId) && apply is not null)
            await apply(new(MatchmakingStates.Idle, PlayerIdentityService.NormalizeHandle(playerId)), null).ConfigureAwait(false);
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

    private async ValueTask RollBackAsync(Entry entry, string connectionId,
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

    private async ValueTask<MatchmakingQueueResult?> TryMatchAsync(Entry player, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply, bool rollbackOnFailure = false,
        string? rollbackConnectionId = null)
    {
        if (canCreateSession?.Invoke() == false) return null;
        Entry[] opponents;
        lock (gate) opponents = waiting.Where(entry => entry.PlayerId != player.PlayerId).ToArray();
        if (opponents.Length == 0) return null;

        var now = clock.GetUtcNow();
        var season = LadderRules.SeasonAt(now).Id;
        var revision = ladder.PairingRevision;
        bool StillCurrent() => revision == ladder.PairingRevision && season == LadderRules.SeasonAt(clock.GetUtcNow()).Id;
        var current = await DataAsync(player).ConfigureAwait(false);
        var candidates = new List<(Entry Entry, long Difference, bool Rematch)>();
        foreach (var opponent in opponents)
        {
            var other = await DataAsync(opponent).ConfigureAwait(false);
            var firstQueued = player.QueuedAt < opponent.QueuedAt ? player.QueuedAt : opponent.QueuedAt;
            if (CanPair(current.Rating, other.Rating, now - firstQueued))
                candidates.Add((opponent, Math.Abs((long)current.Rating - other.Rating),
                    current.LatestOpponent == opponent.PlayerId || other.LatestOpponent == player.PlayerId));
        }

        foreach (var (opponent, _, _) in candidates
            .OrderBy(candidate => candidate.Rematch)
            .ThenBy(candidate => candidate.Difference))
        {
            using var accounts = sessions.AccountOperations.TryBegin(player.PlayerId, opponent.PlayerId);
            if (accounts is null) continue;
            if (!StillCurrent()) return null;
            bool playerUnavailable;
            bool opponentUnavailable;
            lock (gate)
            {
                if (!waiting.Contains(player) || !waiting.Contains(opponent)) continue;
                // The transport may cancel a waiting page before the Hub runs disconnect cleanup.
                playerUnavailable = !player.HasLiveWaitingConnections || playerConnections?.IsConnected(player.PlayerId) == false;
                opponentUnavailable = !opponent.HasLiveWaitingConnections || playerConnections?.IsConnected(opponent.PlayerId) == false;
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
                var roomId = (roomIdFactory?.Invoke() ?? RoomCodeGenerator.NewRoomId()).Trim().ToUpperInvariant();
                using var room = await sessions.RoomOperations.BeginAsync(cancellationToken, roomId).ConfigureAwait(false);
                PairedRoom? paired = null;
                using (var pairing = tournamentStore is null ? null :
                    await TournamentQueueRules.BeginPairingAsync(cancellationToken).ConfigureAwait(false))
                {
                    var pending = tournamentStore is null ? null : await tournamentStore.FindPendingPlayersAsync(
                        [player.PlayerId, opponent.PlayerId], cancellationToken).ConfigureAwait(false);
                    playerUnavailable = pending?.Contains(player.PlayerId) == true || !player.HasLiveWaitingConnections
                        || playerConnections?.IsConnected(player.PlayerId) == false;
                    opponentUnavailable = pending?.Contains(opponent.PlayerId) == true || !opponent.HasLiveWaitingConnections
                        || playerConnections?.IsConnected(opponent.PlayerId) == false;
                    if (!playerUnavailable && !opponentUnavailable)
                    {
                        if (!StillCurrent()) return null;
                        var options = MatchSessionOptions.ForRanked(opponent.PlayerId, player.PlayerId) with
                        {
                            MatchmakingDecks = player.DecksWith(opponent)
                        };
                        try
                        {
                            paired = await sessions.CreatePairAsync(roomId, options, opponent.PlayerId, player.PlayerId,
                                cancellationToken).ConfigureAwait(false);
                        }
                        catch (MatchSessionException exception) when (exception.Code == ErrorCodes.ServerBusy)
                        {
                            return null;
                        }
                    }
                }
                if (paired is null)
                {
                    var removedPlayer = playerUnavailable ? RemoveWaiting(player.PlayerId, MatchmakingStates.Idle) : null;
                    var removedOpponent = opponentUnavailable ? RemoveWaiting(opponent.PlayerId, MatchmakingStates.Idle) : null;
                    if (apply is not null && removedPlayer is not null) await apply(removedPlayer, null).ConfigureAwait(false);
                    if (apply is not null && removedOpponent is not null) await apply(removedOpponent, null).ConfigureAwait(false);
                    if (playerUnavailable) return null;
                    continue;
                }
                var (session, opponentSession, playerSession) = paired;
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

        async ValueTask<PairingData> DataAsync(Entry entry)
        {
            bool Fresh() => entry.Data.Season == season && entry.Data.Revision == revision;
            lock (gate) if (Fresh()) return entry.Data;

            using var account = await sessions.AccountOperations.BeginAsync(cancellationToken, entry.PlayerId).ConfigureAwait(false);
            lock (gate) if (Fresh()) return entry.Data;

            var data = await ReadPairingDataAsync(entry.PlayerId, season, revision, cancellationToken).ConfigureAwait(false);
            lock (gate)
            {
                // A late scan cannot roll the cache back across a season change or a void.
                if (string.CompareOrdinal(season, entry.Data.Season) >= 0 && revision >= entry.Data.Revision)
                    entry.Data = data;
            }
            return data;
        }
    }

    private async ValueTask<PairingData> ReadPairingDataAsync(string playerId, string season, long revision,
        CancellationToken cancellationToken)
    {
        var standing = await ladder.GetStandingAsync(season, playerId, cancellationToken).ConfigureAwait(false);
        var latest = await ladder.GetLatestRankedOpponentAsync(playerId, cancellationToken).ConfigureAwait(false);
        return new(season, revision, standing.Rating, latest);
    }

    private static bool CanPair(int rating, int opponentRating, TimeSpan wait)
    {
        var seconds = wait.TotalSeconds;
        return seconds >= 30 || Math.Abs((long)rating - opponentRating) <= 100 + 50 * (int)(Math.Max(0, seconds) / 10);
    }
}
