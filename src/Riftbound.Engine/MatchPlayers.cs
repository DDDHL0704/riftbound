using System.Security.Cryptography;
using System.Text;

namespace Riftbound.Engine;

public interface IMatchPlayerStore
{
    ValueTask<(DateTimeOffset? CreatedAt, StoredRoomLock? Lock)> ReadRoomMetadataAsync(
        string roomId, CancellationToken cancellationToken) => ValueTask.FromResult<(DateTimeOffset?, StoredRoomLock?)>(default);

    ValueTask CommitLockedHostAsync(MatchJournalEntry entry, string reconnectTokenHash, RoomPassword password,
        IMatchJournal journal, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The player store cannot commit a room password.");

    ValueTask SavePlayerSessionAsync(
        string roomId,
        string playerId,
        string seat,
        string reconnectTokenHash,
        CancellationToken cancellationToken,
        long openingSeed = 0);

    ValueTask CommitRoomSeatAsync(MatchJournalEntry entry, string reconnectTokenHash,
        IMatchJournal journal, CancellationToken cancellationToken);

    ValueTask CommitRoomSeatsAsync(IReadOnlyList<RoomSeatWrite> seats, IMatchJournal journal,
        CancellationToken cancellationToken) =>
        ValueTask.FromException(new InvalidOperationException("The player store cannot commit paired seats atomically."));

    ValueTask<bool> HasReconnectTokenHashAsync(
        string roomId,
        string playerId,
        string reconnectTokenHash,
        CancellationToken cancellationToken);

    ValueTask MarkMatchmakingSeatEnteredAsync(string roomId, string playerId, CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;
}

public sealed class NoopMatchPlayerStore : IMatchPlayerStore
{
    public static NoopMatchPlayerStore Instance { get; } = new();

    private NoopMatchPlayerStore()
    {
    }

    public ValueTask CommitLockedHostAsync(MatchJournalEntry entry, string reconnectTokenHash, RoomPassword password,
        IMatchJournal journal, CancellationToken cancellationToken) =>
        CommitRoomSeatAsync(entry, reconnectTokenHash, journal, cancellationToken);

    public ValueTask CommitRoomSeatAsync(MatchJournalEntry entry, string reconnectTokenHash,
        IMatchJournal journal, CancellationToken cancellationToken)
        => journal.RecordAsync(entry, cancellationToken);

    public ValueTask CommitRoomSeatsAsync(IReadOnlyList<RoomSeatWrite> seats, IMatchJournal journal,
        CancellationToken cancellationToken) => journal switch
        {
            IMatchRoomSeatJournal atomic => atomic.RecordRoomSeatsAsync(seats, cancellationToken),
            NoopMatchJournal => ValueTask.CompletedTask,
            _ => ValueTask.FromException(new InvalidOperationException("The journal cannot commit paired seats atomically."))
        };

    public ValueTask SavePlayerSessionAsync(
        string roomId,
        string playerId,
        string seat,
        string reconnectTokenHash,
        CancellationToken cancellationToken,
        long openingSeed = 0)
    {
        return ValueTask.CompletedTask;
    }

    public ValueTask<bool> HasReconnectTokenHashAsync(
        string roomId,
        string playerId,
        string reconnectTokenHash,
        CancellationToken cancellationToken)
    {
        return ValueTask.FromResult(false);
    }
}

public static class ReconnectTokenHasher
{
    public static string Hash(string reconnectToken)
    {
        var normalized = reconnectToken.Trim();
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return $"sha256:{Convert.ToHexString(bytes).ToLowerInvariant()}";
    }
}
