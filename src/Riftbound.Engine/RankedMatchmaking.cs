using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed class RankedMatchmakingQueue(
    IMatchSessionRegistry sessions, ILadderStore ladder, TimeProvider clock,
    PlayerConnections? connections = null, Func<string>? roomIdFactory = null, IDeckQueueLock? deckQueueLock = null) : IMatchmakingQueue
{
    private sealed record Entry(string PlayerId, DateTimeOffset QueuedAt, string Season, int Rating);

    private readonly List<Entry> waiting = [];
    private readonly Dictionary<string, IDisposable> queueLeases = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim gate = new(1, 1);

    public async ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, CancellationToken cancellationToken)
    {
        playerId = PlayerIdentityService.NormalizeHandle(playerId);
        if (playerId.Length == 0) throw new ArgumentException("请提供玩家名称。", nameof(playerId));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (connections?.IsConnected(playerId) == false) return new(MatchmakingStates.Idle, playerId);
            if (waiting.Any(entry => entry.PlayerId == playerId)) return new(MatchmakingStates.Queued, playerId);

            var now = clock.GetUtcNow();
            var season = LadderRules.SeasonAt(now).Id;
            var standing = await ladder.GetStandingAsync(season, playerId, cancellationToken).ConfigureAwait(false);
            IDisposable? currentLease = deckQueueLock is null
                ? null
                : await deckQueueLock.EnterQueueAsync(playerId, cancellationToken).ConfigureAwait(false);
            waiting.Add(new(playerId, now, season, standing.Rating));
            try
            {
                var match = await TryMatchAsync(waiting.Count - 1, now, cancellationToken).ConfigureAwait(false);
                if (match is not null) return match;
                if (currentLease is not null)
                {
                    queueLeases[playerId] = currentLease;
                    currentLease = null;
                }
                return new(MatchmakingStates.Queued, playerId);
            }
            catch
            {
                waiting.RemoveAt(waiting.Count - 1);
                throw;
            }
            finally { currentLease?.Dispose(); }
        }
        finally { gate.Release(); }
    }

    public async ValueTask<MatchmakingQueueResult?> MatchWaitingAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (connections is not null)
            {
                foreach (var entry in waiting.Where(entry => !connections.IsConnected(entry.PlayerId)).ToArray())
                {
                    waiting.Remove(entry);
                    ReleaseQueueLease(entry.PlayerId);
                }
            }
            var now = clock.GetUtcNow();
            for (var i = 0; i < waiting.Count - 1; i++)
            {
                var match = await TryMatchAsync(i, now, cancellationToken).ConfigureAwait(false);
                if (match is not null) return match;
            }
            return null;
        }
        finally { gate.Release(); }
    }

    public async ValueTask<MatchmakingQueueResult> CancelAsync(string playerId, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var normalized = PlayerIdentityService.NormalizeHandle(playerId);
            var removed = waiting.RemoveAll(entry => entry.PlayerId == normalized);
            if (removed > 0) ReleaseQueueLease(normalized);
            return new(removed == 0 ? MatchmakingStates.Idle : MatchmakingStates.Cancelled, playerId);
        }
        finally { gate.Release(); }
    }

    public async ValueTask RemoveDisconnectedAsync(string playerId, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (connections?.IsConnected(playerId) == false)
                if (waiting.RemoveAll(entry => entry.PlayerId == playerId) > 0) ReleaseQueueLease(playerId);
        }
        finally { gate.Release(); }
    }

    private async ValueTask<MatchmakingQueueResult?> TryMatchAsync(int playerIndex, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (waiting.Count < 2) return null;
        var season = LadderRules.SeasonAt(now).Id;
        for (var i = 0; i < waiting.Count; i++)
        {
            var entry = waiting[i];
            if (entry.Season == season) continue;
            var standing = await ladder.GetStandingAsync(season, entry.PlayerId, cancellationToken).ConfigureAwait(false);
            waiting[i] = entry with { Season = season, Rating = standing.Rating };
        }

        var player = waiting[playerIndex];
        // A new entrant can pair with someone whose waiting time already widened the range.
        var opponent = waiting.Where(entry => entry.PlayerId != player.PlayerId
                && connections?.IsConnected(entry.PlayerId) != false
                && CanPair(player.Rating, entry.Rating, now - (player.QueuedAt < entry.QueuedAt ? player.QueuedAt : entry.QueuedAt)))
            .MinBy(entry => Math.Abs((long)player.Rating - entry.Rating));
        if (opponent is null) return null;

        var roomId = (roomIdFactory?.Invoke() ?? RoomCodeGenerator.NewRoomId()).Trim().ToUpperInvariant();
        // The roster survives a partial seat write. Only these two authenticated
        // players may claim seats even if another request guesses the room code.
        var options = MatchSessionOptions.ForRanked(opponent.PlayerId, player.PlayerId);
        var session = await sessions.GetOrCreateAsync(roomId, options, cancellationToken).ConfigureAwait(false);
        var opponentSession = await session.EnsurePlayerAsync(opponent.PlayerId, cancellationToken).ConfigureAwait(false);
        var playerSession = await session.EnsurePlayerAsync(player.PlayerId, cancellationToken).ConfigureAwait(false);
        waiting.Remove(player);
        waiting.Remove(opponent);
        ReleaseQueueLease(player.PlayerId);
        ReleaseQueueLease(opponent.PlayerId);
        return new(MatchmakingStates.Matched, player.PlayerId, roomId, opponent.PlayerId, playerSession, opponentSession);
    }

    private void ReleaseQueueLease(string playerId)
    {
        if (queueLeases.Remove(playerId, out var lease)) lease.Dispose();
    }

    private static bool CanPair(int rating, int opponentRating, TimeSpan wait)
    {
        var seconds = wait.TotalSeconds;
        return seconds >= 30 || Math.Abs((long)rating - opponentRating) <= 100 + 50 * (int)(Math.Max(0, seconds) / 10);
    }
}
