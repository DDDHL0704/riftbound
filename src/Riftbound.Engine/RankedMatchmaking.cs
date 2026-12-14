using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed class RankedMatchmakingQueue(
    IMatchSessionRegistry sessions, ILadderStore ladder, TimeProvider clock,
    Func<string>? roomIdFactory = null, Func<bool>? canCreateSession = null) : IMatchmakingQueue
{
    private sealed class Entry(string playerId, DateTimeOffset queuedAt, string season, int rating) : MatchmakingQueueEntry(playerId)
    {
        public DateTimeOffset QueuedAt { get; } = queuedAt;
        public string Season { get; } = season;
        public int Rating { get; } = rating;
    }

    private readonly List<Entry> waiting = [];
    private readonly object gate = new();

    public async ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, string connectionId,
        CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null, Func<bool>? isCurrentConnection = null)
    {
        playerId = PlayerIdentityService.NormalizeHandle(playerId);
        if (playerId.Length == 0) throw new ArgumentException("请提供玩家名称。", nameof(playerId));

        Entry? entry = null;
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
                var now = clock.GetUtcNow();
                var season = LadderRules.SeasonAt(now).Id;
                var standing = await ladder.GetStandingAsync(season, playerId, cancellationToken).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested) return new(MatchmakingStates.Idle, playerId);
                entry = new Entry(playerId, now, season, standing.Rating);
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
        playerId = PlayerIdentityService.NormalizeHandle(playerId);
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
        var playerRating = await RatingAsync(player).ConfigureAwait(false);
        var candidates = new List<(Entry Entry, long Difference)>();
        foreach (var opponent in opponents)
        {
            var opponentRating = await RatingAsync(opponent).ConfigureAwait(false);
            var firstQueued = player.QueuedAt < opponent.QueuedAt ? player.QueuedAt : opponent.QueuedAt;
            if (CanPair(playerRating, opponentRating, now - firstQueued))
                candidates.Add((opponent, Math.Abs((long)playerRating - opponentRating)));
        }

        foreach (var (opponent, _) in candidates.OrderBy(candidate => candidate.Difference))
        {
            using var accounts = sessions.AccountOperations.TryBegin(player.PlayerId, opponent.PlayerId);
            if (accounts is null) continue;
            lock (gate)
                if (!waiting.Contains(player) || !waiting.Contains(opponent)) continue;

            try
            {
                var roomId = (roomIdFactory?.Invoke() ?? RoomCodeGenerator.NewRoomId()).Trim().ToUpperInvariant();
                using var room = await sessions.RoomOperations.BeginAsync(cancellationToken, roomId).ConfigureAwait(false);
                var options = MatchSessionOptions.ForRanked(opponent.PlayerId, player.PlayerId);
                IMatchSession session;
                try
                {
                    session = await sessions.GetOrCreateAsync(roomId, options, cancellationToken).ConfigureAwait(false);
                }
                catch (MatchSessionException exception) when (exception.Code == ErrorCodes.ServerBusy)
                {
                    return null;
                }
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

        async ValueTask<int> RatingAsync(Entry entry) => entry.Season == season ? entry.Rating
            : (await ladder.GetStandingAsync(season, entry.PlayerId, cancellationToken).ConfigureAwait(false)).Rating;
    }

    private static bool CanPair(int rating, int opponentRating, TimeSpan wait)
    {
        var seconds = wait.TotalSeconds;
        return seconds >= 30 || Math.Abs((long)rating - opponentRating) <= 100 + 50 * (int)(Math.Max(0, seconds) / 10);
    }
}
