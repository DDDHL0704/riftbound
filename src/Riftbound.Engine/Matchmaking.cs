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

    public MatchmakingQueueEntry(string playerId, MatchmakingDeckDto? deck)
    {
        PlayerId = playerId;
        Deck = deck;
        current = new(MatchmakingStates.Queued, playerId) { Entry = this };
    }

    public string PlayerId { get; }
    public MatchmakingDeckDto? Deck { get; }
    public MatchmakingQueueResult Current => Volatile.Read(ref current);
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

public interface IMatchmakingQueue
{
    // Apply runs inside the affected accounts' operation. It updates local state only.
    ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null, Func<bool>? isCurrentConnection = null,
        MatchmakingDeckDto? deck = null);
    ValueTask<MatchmakingQueueResult> CancelAsync(string playerId, CancellationToken cancellationToken,
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null, Func<bool>? isCurrentConnection = null);
    // The caller owns the account while revoking its previous queue entry.
    void ForgetWaiting(string playerId);
    bool IsWaiting(string playerId);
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
    private readonly List<MatchmakingQueueEntry> waiting = [];
    private readonly object gate = new();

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
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null, Func<bool>? isCurrentConnection = null,
        MatchmakingDeckDto? deck = null)
    {
        playerId = NormalizeQueuedPlayer(playerId);

        MatchmakingQueueEntry? entry = null;
        try
        {
            using (await sessions.AccountOperations.BeginAsync(cancellationToken, playerId).ConfigureAwait(false))
            {
                if (isCurrentConnection?.Invoke() == false)
                    return new(MatchmakingStates.Rejected, playerId, ErrorCode: ErrorCodes.AuthenticationRequired, Message: "匹配需要先完成身份认证。");
                if (connections?.IsConnected(playerId) == false) return new(MatchmakingStates.Idle, playerId);
                if (await sessions.FindActiveRoomForPlayerAsync(playerId, cancellationToken).ConfigureAwait(false) is not null)
                    return new(MatchmakingStates.Rejected, playerId, ErrorCode: ErrorCodes.PlayerBusy, Message: "请先离开当前房间。");
                lock (gate)
                    if (waiting.Find(item => item.PlayerId == playerId) is { } existing) return existing.Current;

                if (canCreateSession?.Invoke() == false)
                    return new(MatchmakingStates.Rejected, playerId, ErrorCode: ErrorCodes.ServerBusy, Message: RoomCapacity.BusyMessage);
                entry = new MatchmakingQueueEntry(playerId, deck);
                lock (gate) waiting.Add(entry);
                if (apply is not null) await apply(entry.Current, null).ConfigureAwait(false);
            }

            return await TryMatchAsync(entry, cancellationToken, apply, rollbackOnFailure: true).ConfigureAwait(false)
                ?? entry.Current;
        }
        catch when (entry is not null)
        {
            using var account = await sessions.AccountOperations.BeginAsync(CancellationToken.None, playerId).ConfigureAwait(false);
            await RollBackAsync(entry, apply).ConfigureAwait(false);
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
        Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply, bool rollbackOnFailure = false)
    {
        if (canCreateSession?.Invoke() == false) return null;
        MatchmakingQueueEntry[] opponents;
        lock (gate) opponents = waiting.Where(item => item.PlayerId != player.PlayerId).ToArray();
        foreach (var opponent in opponents)
        {
            using var accounts = sessions.AccountOperations.TryBegin(player.PlayerId, opponent.PlayerId);
            if (accounts is null) continue;
            if (connections?.IsConnected(player.PlayerId) == false || connections?.IsConnected(opponent.PlayerId) == false)
                continue;
            lock (gate)
                if (!waiting.Contains(player) || !waiting.Contains(opponent)) continue;

            try
            {
                var roomId = NormalizeRoomId(roomIdFactory());
                using var roomOperation = await sessions.RoomOperations.BeginAsync(cancellationToken, roomId).ConfigureAwait(false);
                PairedRoom room;
                try
                {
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
                await RollBackAsync(player, apply).ConfigureAwait(false);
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
        var cancelled = RemoveWaiting(playerId, MatchmakingStates.Cancelled);
        if (cancelled is null && sessions.FindActiveMatchmaking(playerId, MatchModes.Quick) is { } match)
            return match;
        var result = cancelled ?? new(MatchmakingStates.Idle, playerId);
        if (apply is not null) await apply(result, null).ConfigureAwait(false);
        return result;
    }

    public async ValueTask RemoveDisconnectedAsync(string playerId, CancellationToken cancellationToken)
    {
        playerId = NormalizeQueuedPlayer(playerId);
        using var account = await sessions.AccountOperations.BeginAsync(cancellationToken, playerId).ConfigureAwait(false);
        if (connections?.IsConnected(playerId) == false) ForgetWaiting(playerId);
    }

    public void ForgetWaiting(string playerId) => RemoveWaiting(playerId, MatchmakingStates.Idle);

    public bool IsWaiting(string playerId)
    {
        lock (gate) return waiting.Any(entry => entry.PlayerId == playerId);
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

    private async ValueTask RollBackAsync(MatchmakingQueueEntry entry, Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply)
    {
        var result = new MatchmakingQueueResult(MatchmakingStates.Idle, entry.PlayerId);
        lock (gate)
        {
            // An earlier request can fail after this account has cancelled and rejoined.
            if (!waiting.Remove(entry)) return;
            entry.Complete(result);
        }
        if (apply is not null) await apply(result, null).ConfigureAwait(false);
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
