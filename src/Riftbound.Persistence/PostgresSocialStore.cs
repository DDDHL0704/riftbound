using System.Text.Json;
using System.Text;
using Npgsql;
using NpgsqlTypes;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public sealed class PostgresSocialStore(NpgsqlDataSource dataSource) : ISocialStore
{
    public async ValueTask<FriendRequestResult> RequestFriendAsync(string from, string to, DateTimeOffset createdAtUtc, CancellationToken cancellationToken)
    {
        from = Normalize(from); to = Normalize(to);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (!await LockRegisteredAccountsAsync(connection, transaction, cancellationToken, from, to).ConfigureAwait(false))
            return FriendRequestResult.UnknownHandle;
        await LockPairAsync(connection, transaction, from, to, cancellationToken);
        if (!await ExistsAsync(connection, "select exists(select 1 from player_identity where handle=@handle and is_registered is true)", to, cancellationToken, transaction))
            return FriendRequestResult.UnknownHandle;
        if (await ExistsPairAsync(connection, from, to, cancellationToken, transaction)) return FriendRequestResult.AlreadyExists;
        await using var reverse = new NpgsqlCommand("delete from friend_requests where player_id=@to and handle=@from", connection, transaction);
        reverse.Parameters.AddWithValue("from", from); reverse.Parameters.AddWithValue("to", to);
        if (await reverse.ExecuteNonQueryAsync(cancellationToken) > 0)
        {
            await using var add = new NpgsqlCommand("insert into friends(player_id, handle) values(@a,@b) on conflict do nothing", connection, transaction);
            AddPair(add, from, to);
            await add.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return FriendRequestResult.BecameFriends;
        }
        await using var request = new NpgsqlCommand("insert into friend_requests(player_id,handle,created_at) values(@from,@to,@created) on conflict do nothing", connection, transaction);
        request.Parameters.AddWithValue("from", from); request.Parameters.AddWithValue("to", to); request.Parameters.AddWithValue("created", createdAtUtc);
        var inserted = await request.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return inserted == 1 ? FriendRequestResult.Added : FriendRequestResult.AlreadyPending;
    }

    public async ValueTask<FriendResponseResult> RespondFriendAsync(string owner, string requester, bool accept, CancellationToken cancellationToken)
    {
        owner = Normalize(owner); requester = Normalize(requester);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (!await LockRegisteredAccountsAsync(connection, transaction, cancellationToken, owner, requester).ConfigureAwait(false))
            return FriendResponseResult.NotFound;
        await LockPairAsync(connection, transaction, owner, requester, cancellationToken);
        await using var remove = new NpgsqlCommand("delete from friend_requests where player_id=@from and handle=@to", connection, transaction);
        remove.Parameters.AddWithValue("from", requester); remove.Parameters.AddWithValue("to", owner);
        if (await remove.ExecuteNonQueryAsync(cancellationToken) == 0)
            return accept && await ExistsPairAsync(connection, owner, requester, cancellationToken, transaction)
                ? FriendResponseResult.AlreadyFriends : FriendResponseResult.NotFound;
        if (accept)
        {
            await using var add = new NpgsqlCommand("insert into friends(player_id,handle) values(@a,@b) on conflict do nothing", connection, transaction);
            AddPair(add, owner, requester);
            await add.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return accept ? FriendResponseResult.Accepted : FriendResponseResult.Declined;
    }

    public async ValueTask<bool> RemoveFriendAsync(string owner, string other, CancellationToken cancellationToken)
    {
        owner = Normalize(owner); other = Normalize(other);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (!await LockRegisteredAccountsAsync(connection, transaction, cancellationToken, owner, other).ConfigureAwait(false))
            return false;
        await LockPairAsync(connection, transaction, owner, other, cancellationToken);
        await using var command = new NpgsqlCommand("delete from friends where player_id=@a and handle=@b", connection, transaction);
        AddPair(command, owner, other);
        var removed = await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        await transaction.CommitAsync(cancellationToken);
        return removed;
    }

    public async ValueTask<bool> AreFriendsAsync(string owner, string other, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await ExistsPairAsync(connection, Normalize(owner), Normalize(other), cancellationToken);
    }

    public async ValueTask<IReadOnlyList<FriendRecord>> ListFriendsAsync(string owner, CancellationToken cancellationToken)
    {
        owner = Normalize(owner);
        const string sql = """
            select case when f.player_id=@owner then f.handle else f.player_id end,
                   (select count(*)::int from direct_messages m where m.player_id=case when f.player_id=@owner then f.handle else f.player_id end and m.handle=@owner and m.read_at is null)
            from friends f where f.player_id=@owner or f.handle=@owner order by 1;
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection); command.Parameters.AddWithValue("owner", owner);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<FriendRecord>();
        while (await reader.ReadAsync(cancellationToken)) result.Add(new(reader.GetString(0), reader.GetInt32(1)));
        return result;
    }

    public async ValueTask<FriendRequestsDto> ListFriendRequestsAsync(string owner, CancellationToken cancellationToken)
    {
        owner = Normalize(owner);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var incoming = await ReadRequestsAsync(connection, "handle", "player_id", owner, cancellationToken);
        var outgoing = await ReadRequestsAsync(connection, "player_id", "handle", owner, cancellationToken);
        return new(incoming, outgoing);
    }

    public async ValueTask<DirectMessageWriteResult> SendDirectMessageAsync(string from, string to, string clientMessageId,
        Func<string?> prepareText, DateTimeOffset sentAtUtc, CancellationToken cancellationToken)
    {
        from = Normalize(from);
        to = Normalize(to);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (!await LockRegisteredAccountsAsync(connection, transaction, cancellationToken, from, to).ConfigureAwait(false))
            return new(NotFriends: true);
        await LockPairAsync(connection, transaction, from, to, cancellationToken);

        await using var existing = new NpgsqlCommand("""
            select message_id from direct_message_receipts
            where player_id=@from and handle=@to and client_message_id=@client
            """, connection, transaction);
        existing.Parameters.AddWithValue("from", from);
        existing.Parameters.AddWithValue("to", to);
        existing.Parameters.AddWithValue("client", clientMessageId);
        if (await existing.ExecuteScalarAsync(cancellationToken) is long previousId) return new(previousId);

        if (!await ExistsPairAsync(connection, from, to, cancellationToken, transaction))
            return new(NotFriends: true);
        var text = prepareText();
        if (text is null) return new();

        await using var insert = new NpgsqlCommand("""
            insert into direct_messages(player_id, handle, text, sent_at)
            values(@from, @to, @text, @sent) returning message_id
            """, connection, transaction);
        insert.Parameters.AddWithValue("from", from);
        insert.Parameters.AddWithValue("to", to);
        insert.Parameters.AddWithValue("text", text);
        insert.Parameters.AddWithValue("sent", sentAtUtc);
        var messageId = (long)(await insert.ExecuteScalarAsync(cancellationToken))!;

        // Keep the receipt without the message body so a retry still succeeds
        // after the original message has aged out of the visible history.
        await using var receipt = new NpgsqlCommand("""
            insert into direct_message_receipts(player_id, handle, client_message_id, message_id)
            values(@from, @to, @client, @id)
            """, connection, transaction);
        receipt.Parameters.AddWithValue("from", from);
        receipt.Parameters.AddWithValue("to", to);
        receipt.Parameters.AddWithValue("client", clientMessageId);
        receipt.Parameters.AddWithValue("id", messageId);
        await receipt.ExecuteNonQueryAsync(cancellationToken);

        await using var trim = new NpgsqlCommand("""
            delete from direct_messages where message_id in (
                select message_id from direct_messages
                where (player_id=@from and handle=@to) or (player_id=@to and handle=@from)
                order by message_id desc offset 200
            )
            """, connection, transaction);
        trim.Parameters.AddWithValue("from", from);
        trim.Parameters.AddWithValue("to", to);
        await trim.ExecuteNonQueryAsync(cancellationToken);
        // Finishing a send must not depend on the caller's tab staying connected.
        await transaction.CommitAsync(CancellationToken.None);
        return new(messageId, new DirectMessageDto(messageId, from, to, text, sentAtUtc));
    }

    public async ValueTask<DirectMessagesPageDto> GetDirectMessagesAsync(string owner, string other, long? beforeMessageId, int limit, CancellationToken cancellationToken)
    {
        owner = Normalize(owner); other = Normalize(other); limit = Math.Clamp(limit, 1, 50);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            select message_id,player_id,handle,text,sent_at from direct_messages
            where ((player_id=@owner and handle=@other) or (player_id=@other and handle=@owner)) and (@before is null or message_id < @before)
            order by message_id desc limit @limit;
            """, connection);
        command.Parameters.AddWithValue("owner", owner); command.Parameters.AddWithValue("other", other);
        command.Parameters.Add("before", NpgsqlDbType.Bigint).Value = (object?)beforeMessageId ?? DBNull.Value;
        command.Parameters.AddWithValue("limit", limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<DirectMessageDto>();
        while (await reader.ReadAsync(cancellationToken)) result.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetFieldValue<DateTimeOffset>(4)));
        return new(result, result.Count == limit ? result[^1].MessageId : null);
    }

    public async ValueTask MarkDirectMessagesReadAsync(string owner, string other, CancellationToken cancellationToken)
    {
        owner = Normalize(owner);
        other = Normalize(other);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (!await LockRegisteredAccountsAsync(connection, transaction, cancellationToken, owner, other).ConfigureAwait(false))
            return;
        await LockPairAsync(connection, transaction, owner, other, cancellationToken);
        await using var command = new NpgsqlCommand("update direct_messages set read_at=now() where player_id=@other and handle=@owner and read_at is null", connection, transaction);
        command.Parameters.AddWithValue("owner", owner); command.Parameters.AddWithValue("other", other);
        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task<bool> LockRegisteredAccountsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellationToken,
        params string[] handles)
    {
        foreach (var handle in handles.Distinct(StringComparer.Ordinal)
            .OrderBy(handle => Encoding.UTF8.GetBytes(handle), Utf8Comparer.Instance))
        {
            await using var command = new NpgsqlCommand(
                "select handle from player_identity where handle=@handle and is_registered is true for key share",
                connection, transaction);
            command.Parameters.AddWithValue("handle", handle);
            if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is null)
                return false;
        }
        return true;
    }

    private sealed class Utf8Comparer : IComparer<byte[]>
    {
        public static Utf8Comparer Instance { get; } = new();

        public int Compare(byte[]? left, byte[]? right) =>
            (left ?? []).AsSpan().SequenceCompareTo(right ?? []);
    }

    private static async Task<bool> ExistsAsync(NpgsqlConnection connection, string sql, string handle,
        CancellationToken cancellationToken, NpgsqlTransaction transaction)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("handle", handle);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false);
    }

    private static async Task<bool> ExistsPairAsync(NpgsqlConnection connection, string first, string second,
        CancellationToken cancellationToken, NpgsqlTransaction? transaction = null)
    {
        await using var command = new NpgsqlCommand("select exists(select 1 from friends where player_id=@a and handle=@b)",
            connection, transaction);
        AddPair(command, first, second);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false);
    }

    private static async Task<IReadOnlyList<FriendRequestDto>> ReadRequestsAsync(NpgsqlConnection connection,
        string ownerColumn, string otherColumn, string owner, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"select {otherColumn},created_at from friend_requests where {ownerColumn}=@owner order by created_at", connection);
        command.Parameters.AddWithValue("owner", owner);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<FriendRequestDto>();
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new(reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1)));
        return result;
    }

    private static string Normalize(string handle) => PlayerIdentityService.NormalizeHandle(handle);

    private static void AddPair(NpgsqlCommand command, string first, string second)
    {
        var pair = SocialPair.Ordered(first, second);
        command.Parameters.AddWithValue("a", pair.First);
        command.Parameters.AddWithValue("b", pair.Second);
    }

    private static async Task LockPairAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string first, string second, CancellationToken cancellationToken)
    {
        // The same transaction lock orders requests, responses, removals and sends
        // for this pair through commit, even across API processes.
        var pair = SocialPair.Ordered(first, second);
        await using var command = new NpgsqlCommand(
            "select pg_advisory_xact_lock(hashtextextended(@pair, 0))", connection, transaction);
        command.Parameters.AddWithValue("pair", JsonSerializer.Serialize(new[] { pair.First, pair.Second }));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
