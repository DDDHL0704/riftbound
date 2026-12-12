using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed class RankedMatchmakingQueue(
    IMatchSessionRegistry sessions, ILadderStore ladder, TimeProvider clock,
    PlayerConnections? connections = null, Func<string>? roomIdFactory = null, IDeckQueueLock? deckQueueLock = null) : IMatchmakingQueue
{
    private sealed record Entry(string PlayerId, DateTimeOffset QueuedAt, string Season, int Rating, MatchmakingDeckDto? Deck, IDisposable? Lease);

    private readonly List<Entry> waiting = [];
    private readonly SemaphoreSlim gate = new(1, 1);

    public ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, CancellationToken cancellationToken) =>
        EnqueueAsync(playerId, null, cancellationToken);

    public async ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, MatchmakingDeckDto? deck,
        CancellationToken cancellationToken)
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
            var lease = deckQueueLock is null ? null
                : await deckQueueLock.EnterQueueAsync(playerId, cancellationToken).ConfigureAwait(false);
            waiting.Add(new(playerId, now, season, standing.Rating, deck, lease));
            var playerIndex = waiting.Count - 1;
            try
            {
                return await TryMatchAsync(playerIndex, now, cancellationToken).ConfigureAwait(false)
                    ?? new(MatchmakingStates.Queued, playerId);
            }
            catch
            {
                Remove(waiting[playerIndex]);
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
            if (connections is not null)
            {
                foreach (var entry in waiting.Where(entry => !connections.IsConnected(entry.PlayerId)).ToArray())
                    Remove(entry);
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
            var entry = waiting.Find(candidate => candidate.PlayerId == normalized);
            if (entry is null) return new(MatchmakingStates.Idle, normalized);
            Remove(entry);
            return new(MatchmakingStates.Cancelled, normalized);
        }
        finally { gate.Release(); }
    }

    public async ValueTask RemoveDisconnectedAsync(string playerId, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            playerId = PlayerIdentityService.NormalizeHandle(playerId);
            if (connections?.IsConnected(playerId) == false
                && waiting.Find(candidate => candidate.PlayerId == playerId) is { } entry)
                Remove(entry);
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
        var options = MatchSessionOptions.ForRanked(opponent.PlayerId, player.PlayerId) with
        {
            MatchmakingDecks = MatchmakingQueueResult.Decks(opponent.PlayerId, opponent.Deck, player.PlayerId, player.Deck)
        };
        try
        {
            var room = await sessions.CreatePairAsync(roomId, options, opponent.PlayerId, player.PlayerId, cancellationToken)
                .ConfigureAwait(false);
            Remove(player);
            Remove(opponent);
            return new(MatchmakingStates.Matched, player.PlayerId, roomId, opponent.PlayerId, room.Second, room.First)
            {
                Room = room.Session
            };
        }
        catch (PairedSeatWriteException exception)
        {
            Remove(player);
            Remove(opponent);
            return new(MatchmakingStates.Rejected, player.PlayerId, OpponentPlayerId: opponent.PlayerId)
            {
                SeatFailure = exception
            };
        }
    }

    private void Remove(Entry entry)
    {
        waiting.Remove(entry);
        entry.Lease?.Dispose();
    }

    private static bool CanPair(int rating, int opponentRating, TimeSpan wait)
    {
        var seconds = wait.TotalSeconds;
        return seconds >= 30 || Math.Abs((long)rating - opponentRating) <= 100 + 50 * (int)(Math.Max(0, seconds) / 10);
    }
}
