using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed class RankedMatchmakingQueue(
    IMatchSessionRegistry sessions, ILadderStore ladder, TimeProvider clock,
    PlayerConnections? connections = null, Func<string>? roomIdFactory = null, Func<bool>? canCreateSession = null) : IMatchmakingQueue
{
    private sealed record Entry(string PlayerId, DateTimeOffset QueuedAt, string Season, int Rating);

    private readonly List<Entry> waiting = [];
    private readonly object gate = new();

    public async ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null)
    {
        playerId = PlayerIdentityService.NormalizeHandle(playerId);
        if (playerId.Length == 0) throw new ArgumentException("请提供玩家名称。", nameof(playerId));

        Entry entry;
        var queued = new MatchmakingQueueResult(MatchmakingStates.Queued, playerId);
        using (await sessions.AccountOperations.BeginAsync(cancellationToken, playerId).ConfigureAwait(false))
        {
            if (connections?.IsConnected(playerId) == false) return new(MatchmakingStates.Idle, playerId);
            lock (gate)
                if (waiting.Any(item => item.PlayerId == playerId)) return queued;

            if (canCreateSession?.Invoke() == false)
                return new(MatchmakingStates.Rejected, playerId, ErrorCode: ErrorCodes.ServerBusy, Message: RoomCapacity.BusyMessage);
            var now = clock.GetUtcNow();
            var season = LadderRules.SeasonAt(now).Id;
            var standing = await ladder.GetStandingAsync(season, playerId, cancellationToken).ConfigureAwait(false);
            lock (gate) waiting.Add(entry = new(playerId, now, season, standing.Rating));
            if (apply is not null) await apply(queued, null).ConfigureAwait(false);
        }
        return await TryMatchAsync(entry, cancellationToken, apply).ConfigureAwait(false) ?? queued;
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
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null)
    {
        playerId = PlayerIdentityService.NormalizeHandle(playerId);
        using var account = await sessions.AccountOperations.BeginAsync(cancellationToken, playerId).ConfigureAwait(false);
        var result = new MatchmakingQueueResult(RemoveWaiting(playerId) ? MatchmakingStates.Cancelled : MatchmakingStates.Idle, playerId);
        if (apply is not null) await apply(result, null).ConfigureAwait(false);
        return result;
    }

    public async ValueTask RemoveDisconnectedAsync(string playerId, CancellationToken cancellationToken)
    {
        using var account = await sessions.AccountOperations.BeginAsync(cancellationToken, playerId).ConfigureAwait(false);
        if (connections?.IsConnected(playerId) == false) RemoveWaiting(playerId);
    }

    public void ForgetWaiting(string playerId) => RemoveWaiting(playerId);

    private bool RemoveWaiting(string playerId)
    {
        lock (gate) return waiting.RemoveAll(entry => entry.PlayerId == playerId) > 0;
    }

    private async ValueTask<MatchmakingQueueResult?> TryMatchAsync(Entry player, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply)
    {
        if (canCreateSession?.Invoke() == false || connections?.IsConnected(player.PlayerId) == false) return null;
        Entry[] opponents;
        lock (gate) opponents = waiting.Where(entry => entry.PlayerId != player.PlayerId).ToArray();
        if (opponents.Length == 0) return null;

        var now = clock.GetUtcNow();
        var season = LadderRules.SeasonAt(now).Id;
        var playerRating = await RatingAsync(player).ConfigureAwait(false);
        var candidates = new List<(Entry Entry, long Difference)>();
        foreach (var opponent in opponents)
        {
            if (connections?.IsConnected(opponent.PlayerId) == false) continue;
            var opponentRating = await RatingAsync(opponent).ConfigureAwait(false);
            var firstQueued = player.QueuedAt < opponent.QueuedAt ? player.QueuedAt : opponent.QueuedAt;
            if (CanPair(playerRating, opponentRating, now - firstQueued))
                candidates.Add((opponent, Math.Abs((long)playerRating - opponentRating)));
        }

        foreach (var (opponent, _) in candidates.OrderBy(candidate => candidate.Difference))
        {
            using var accounts = sessions.AccountOperations.TryBegin(player.PlayerId, opponent.PlayerId);
            if (accounts is null || connections?.IsConnected(player.PlayerId) == false
                || connections?.IsConnected(opponent.PlayerId) == false) continue;
            lock (gate)
                if (!waiting.Contains(player) || !waiting.Contains(opponent)) continue;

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
            lock (gate)
            {
                waiting.Remove(player);
                waiting.Remove(opponent);
            }
            var match = new MatchmakingQueueResult(MatchmakingStates.Matched, player.PlayerId, roomId,
                opponent.PlayerId, playerSession, opponentSession);
            if (apply is not null) await apply(match, session).ConfigureAwait(false);
            return match;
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
