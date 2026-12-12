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
    PlayerSessionDto? OpponentSession = null)
{
    public IMatchSession? Room { get; init; }
    public PairedSeatWriteException? SeatFailure { get; init; }

    internal static IReadOnlyDictionary<string, MatchmakingDeckDto>? Decks(
        string first, MatchmakingDeckDto? firstDeck, string second, MatchmakingDeckDto? secondDeck)
    {
        if (firstDeck is null && secondDeck is null) return null;
        var decks = new Dictionary<string, MatchmakingDeckDto>(StringComparer.Ordinal);
        if (firstDeck is not null) decks.Add(first, firstDeck);
        if (secondDeck is not null) decks.Add(second, secondDeck);
        return decks;
    }
}

public interface IMatchmakingQueue
{
    ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, CancellationToken cancellationToken);

    ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, MatchmakingDeckDto? deck,
        CancellationToken cancellationToken);

    ValueTask<MatchmakingQueueResult> CancelAsync(string playerId, CancellationToken cancellationToken);

    ValueTask RemoveDisconnectedAsync(string playerId, CancellationToken cancellationToken);
}

public sealed class InMemoryMatchmakingQueue : IMatchmakingQueue
{
    private readonly IMatchSessionRegistry sessions;
    private readonly Func<string> roomIdFactory;
    private readonly PlayerConnections? connections;
    private readonly IDeckQueueLock? deckQueueLock;
    private sealed record Entry(string PlayerId, MatchmakingDeckDto? Deck, IDisposable? Lease);

    private readonly List<Entry> waiting = [];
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

    public ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, CancellationToken cancellationToken) =>
        EnqueueAsync(playerId, null, cancellationToken);

    public async ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, MatchmakingDeckDto? deck,
        CancellationToken cancellationToken)
    {
        playerId = NormalizeQueuedPlayer(playerId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (connections?.IsConnected(playerId) == false) return new(MatchmakingStates.Idle, playerId);
            if (waiting.Any(entry => entry.PlayerId == playerId)) return new(MatchmakingStates.Queued, playerId);

            var lease = deckQueueLock is null ? null
                : await deckQueueLock.EnterQueueAsync(playerId, cancellationToken).ConfigureAwait(false);
            try
            {
                while (waiting.Count > 0 && connections?.IsConnected(waiting[0].PlayerId) == false)
                    Remove(waiting[0]);

                if (waiting.Count == 0)
                {
                    waiting.Add(new(playerId, deck, lease));
                    lease = null;
                    return new(MatchmakingStates.Queued, playerId);
                }

                var opponent = waiting[0];
                var roomId = NormalizeRoomId(roomIdFactory());
                var decks = MatchmakingQueueResult.Decks(opponent.PlayerId, opponent.Deck, playerId, deck);
                try
                {
                    var room = await sessions.CreateQuickPairAsync(roomId, opponent.PlayerId, playerId, decks, cancellationToken)
                        .ConfigureAwait(false);
                    Remove(opponent);
                    return new(MatchmakingStates.Matched, playerId, roomId, opponent.PlayerId, room.Second, room.First)
                    {
                        Room = room.Session
                    };
                }
                catch (PairedSeatWriteException exception)
                {
                    Remove(opponent);
                    return new(MatchmakingStates.Rejected, playerId, OpponentPlayerId: opponent.PlayerId)
                    {
                        SeatFailure = exception
                    };
                }
            }
            finally { lease?.Dispose(); }
        }
        finally { gate.Release(); }
    }

    public async ValueTask<MatchmakingQueueResult> CancelAsync(string playerId, CancellationToken cancellationToken)
    {
        playerId = NormalizeQueuedPlayer(playerId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var entry = waiting.Find(candidate => candidate.PlayerId == playerId);
            if (entry is null) return new(MatchmakingStates.Idle, playerId);
            Remove(entry);
            return new(MatchmakingStates.Cancelled, playerId);
        }
        finally { gate.Release(); }
    }

    public async ValueTask RemoveDisconnectedAsync(string playerId, CancellationToken cancellationToken)
    {
        playerId = NormalizeQueuedPlayer(playerId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // An older connection closing must leave a newer tab's queue entry alone.
            if (connections?.IsConnected(playerId) == false
                && waiting.Find(candidate => candidate.PlayerId == playerId) is { } entry)
                Remove(entry);
        }
        finally { gate.Release(); }
    }

    private void Remove(Entry entry)
    {
        waiting.Remove(entry);
        entry.Lease?.Dispose();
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
