using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed class RankedMatchmakingQueue(
    IMatchSessionRegistry sessions, ILadderStore ladder, TimeProvider clock,
    PlayerConnections? connections = null, Func<string>? roomIdFactory = null, Func<bool>? canCreateSession = null) : IMatchmakingQueue
{
    private readonly AccountOperations accountOperations = sessions.AccountOperations;
    private sealed record Entry(string PlayerId, DateTimeOffset QueuedAt, string Season, int Rating);

    private readonly List<Entry> waiting = [];
    private readonly SemaphoreSlim gate = new(1, 1);

    public async ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, CancellationToken cancellationToken)
    {
        playerId = PlayerIdentityService.NormalizeHandle(playerId);
        if (playerId.Length == 0) throw new ArgumentException("请提供玩家名称。", nameof(playerId));
        using var accountOperation = await accountOperations.BeginAsync(cancellationToken, playerId).ConfigureAwait(false);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (connections?.IsConnected(playerId) == false) return new(MatchmakingStates.Idle, playerId);
            if (waiting.Any(entry => entry.PlayerId == playerId)) return new(MatchmakingStates.Queued, playerId);
            if (canCreateSession?.Invoke() == false) return new(MatchmakingStates.Rejected, playerId, ErrorCode: ErrorCodes.ServerBusy, Message: RoomCapacity.BusyMessage);

            var now = clock.GetUtcNow();
            var season = LadderRules.SeasonAt(now).Id;
            var standing = await ladder.GetStandingAsync(season, playerId, cancellationToken).ConfigureAwait(false);
            waiting.Add(new(playerId, now, season, standing.Rating));
            accountOperation.Dispose();
            try
            {
                return await TryMatchAsync(waiting.Count - 1, now, cancellationToken).ConfigureAwait(false)
                    ?? new(MatchmakingStates.Queued, playerId);
            }
            catch
            {
                waiting.RemoveAt(waiting.Count - 1);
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
            if (connections is not null) waiting.RemoveAll(entry => !connections.IsConnected(entry.PlayerId));
            if (canCreateSession?.Invoke() == false) return null;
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
                waiting.RemoveAll(entry => entry.PlayerId == playerId);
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

        using var operation = accountOperations.TryBegin(player.PlayerId, opponent.PlayerId);
        if (operation is null || connections?.IsConnected(player.PlayerId) == false
            || connections?.IsConnected(opponent.PlayerId) == false) return null;

        var roomId = (roomIdFactory?.Invoke() ?? RoomCodeGenerator.NewRoomId()).Trim().ToUpperInvariant();
        // The roster survives a partial seat write. Only these two authenticated
        // players may claim seats even if another request guesses the room code.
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
        var opponentSession = await session.EnsurePlayerAsync(opponent.PlayerId, cancellationToken).ConfigureAwait(false);
        var playerSession = await session.EnsurePlayerAsync(player.PlayerId, cancellationToken).ConfigureAwait(false);
        waiting.Remove(player);
        waiting.Remove(opponent);
        return new(MatchmakingStates.Matched, player.PlayerId, roomId, opponent.PlayerId, playerSession, opponentSession);
    }

    private static bool CanPair(int rating, int opponentRating, TimeSpan wait)
    {
        var seconds = wait.TotalSeconds;
        return seconds >= 30 || Math.Abs((long)rating - opponentRating) <= 100 + 50 * (int)(Math.Max(0, seconds) / 10);
    }
}
