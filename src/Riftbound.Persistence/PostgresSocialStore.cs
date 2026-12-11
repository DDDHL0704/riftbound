using Npgsql;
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
        await using (var lockPair = new NpgsqlCommand("select pg_advisory_xact_lock(hashtextextended(@pair, 0))", connection, transaction))
        {
            lockPair.Parameters.AddWithValue("pair", $"{Min(from, to)}:{Max(from, to)}");
            await lockPair.ExecuteNonQueryAsync(cancellationToken);
        }
        if (!await ExistsAsync(connection, "select exists(select 1 from player_identity where handle=@handle and is_registered is true)", to, cancellationToken, transaction))
            return FriendRequestResult.UnknownHandle;
        if (await ExistsPairAsync(connection, from, to, cancellationToken, transaction)) return FriendRequestResult.AlreadyExists;
        await using var reverse = new NpgsqlCommand("delete from friend_requests where player_id=@to and handle=@from", connection, transaction);
        reverse.Parameters.AddWithValue("from", from); reverse.Parameters.AddWithValue("to", to);
        if (await reverse.ExecuteNonQueryAsync(cancellationToken) > 0)
        {
            await using var add = new NpgsqlCommand("insert into friends(player_id, handle) values(@from,@to) on conflict do nothing", connection, transaction);
            add.Parameters.AddWithValue("from", Min(from, to)); add.Parameters.AddWithValue("to", Max(from, to));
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
        await using var remove = new NpgsqlCommand("delete from friend_requests where player_id=@from and handle=@to", connection, transaction);
        remove.Parameters.AddWithValue("from", requester); remove.Parameters.AddWithValue("to", owner);
        if (await remove.ExecuteNonQueryAsync(cancellationToken) == 0) return FriendResponseResult.NotFound;
        if (accept)
        {
            await using var add = new NpgsqlCommand("insert into friends(player_id,handle) values(@a,@b) on conflict do nothing", connection, transaction);
            add.Parameters.AddWithValue("a", Min(owner, requester)); add.Parameters.AddWithValue("b", Max(owner, requester));
            await add.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return accept ? FriendResponseResult.Accepted : FriendResponseResult.Declined;
    }

    public async ValueTask<bool> RemoveFriendAsync(string owner, string other, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("delete from friends where player_id=@a and handle=@b", connection);
        command.Parameters.AddWithValue("a", Min(owner, other)); command.Parameters.AddWithValue("b", Max(owner, other));
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    public async ValueTask<bool> AreFriendsAsync(string owner, string other, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await ExistsPairAsync(connection, owner, other, cancellationToken);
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

    public async ValueTask<(DirectMessageDto? Message, bool Duplicate, bool IsFriend)> SendDirectMessageAsync(string from, string to, string clientMessageId, string text, DateTimeOffset sentAtUtc, CancellationToken cancellationToken)
    {
        from = Normalize(from); to = Normalize(to);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var lockPair = new NpgsqlCommand("select pg_advisory_xact_lock(hashtextextended(@pair, 0))", connection, transaction))
        {
            lockPair.Parameters.AddWithValue("pair", $"{Min(from, to)}:{Max(from, to)}");
            await lockPair.ExecuteNonQueryAsync(cancellationToken);
        }
        if (!await ExistsPairAsync(connection, from, to, cancellationToken, transaction))
            return (null, false, false);
        await using var command = new NpgsqlCommand("""
            insert into direct_messages(player_id,handle,client_message_id,text,sent_at)
            values(@from,@to,@client,@text,@sent) on conflict(player_id,handle,client_message_id) do nothing returning message_id,text,sent_at;
            """, connection, transaction);
        command.Parameters.AddWithValue("from", from); command.Parameters.AddWithValue("to", to); command.Parameters.AddWithValue("client", clientMessageId); command.Parameters.AddWithValue("text", text); command.Parameters.AddWithValue("sent", sentAtUtc);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            await reader.DisposeAsync();
            await using var existing = new NpgsqlCommand("select message_id,text,sent_at from direct_messages where player_id=@from and handle=@to and client_message_id=@client", connection, transaction);
            existing.Parameters.AddWithValue("from", from); existing.Parameters.AddWithValue("to", to); existing.Parameters.AddWithValue("client", clientMessageId);
            await using var existingReader = await existing.ExecuteReaderAsync(cancellationToken);
            await existingReader.ReadAsync(cancellationToken);
            var duplicateMessage = new DirectMessageDto(existingReader.GetInt64(0), from, to, existingReader.GetString(1), existingReader.GetFieldValue<DateTimeOffset>(2));
            await existingReader.DisposeAsync();
            await transaction.CommitAsync(cancellationToken);
            return (duplicateMessage, true, true);
        }
        var message = new DirectMessageDto(reader.GetInt64(0), from, to, reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2));
        await reader.DisposeAsync();
        await using var trim = new NpgsqlCommand("delete from direct_messages where message_id in (select message_id from direct_messages where (player_id=@a and handle=@b) or (player_id=@b and handle=@a) order by message_id desc offset 200)", connection, transaction);
        trim.Parameters.AddWithValue("a", Min(from, to)); trim.Parameters.AddWithValue("b", Max(from, to));
        await trim.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (message, false, true);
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
        command.Parameters.AddWithValue("owner", owner); command.Parameters.AddWithValue("other", other); command.Parameters.AddWithValue("before", (object?)beforeMessageId ?? DBNull.Value); command.Parameters.AddWithValue("limit", limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<DirectMessageDto>();
        while (await reader.ReadAsync(cancellationToken)) result.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetFieldValue<DateTimeOffset>(4)));
        return new(result, result.Count == limit ? result[^1].MessageId : null);
    }

    public async ValueTask MarkDirectMessagesReadAsync(string owner, string other, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("update direct_messages set read_at=now() where player_id=@other and handle=@owner and read_at is null", connection);
        command.Parameters.AddWithValue("owner", Normalize(owner)); command.Parameters.AddWithValue("other", Normalize(other));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<bool> ExistsAsync(NpgsqlConnection connection, string sql, string handle, CancellationToken cancellationToken, NpgsqlTransaction? transaction = null)
    { await using var command = new NpgsqlCommand(sql, connection, transaction); command.Parameters.AddWithValue("handle", Normalize(handle)); return (bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false); }
    private static async Task<bool> ExistsPairAsync(NpgsqlConnection connection, string first, string second, CancellationToken cancellationToken, NpgsqlTransaction? transaction = null)
    { await using var command = new NpgsqlCommand("select exists(select 1 from friends where player_id=@a and handle=@b)", connection, transaction); command.Parameters.AddWithValue("a", Min(first, second)); command.Parameters.AddWithValue("b", Max(first, second)); return (bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false); }
    private static async Task<IReadOnlyList<FriendRequestDto>> ReadRequestsAsync(NpgsqlConnection connection, string ownerColumn, string otherColumn, string owner, CancellationToken cancellationToken)
    { await using var command = new NpgsqlCommand($"select {otherColumn},created_at from friend_requests where {ownerColumn}=@owner order by created_at", connection); command.Parameters.AddWithValue("owner", owner); await using var reader = await command.ExecuteReaderAsync(cancellationToken); var result = new List<FriendRequestDto>(); while (await reader.ReadAsync(cancellationToken)) result.Add(new(reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1))); return result; }
    private static string Normalize(string handle) => PlayerIdentityService.NormalizeHandle(handle);
    private static string Min(string first, string second) => string.CompareOrdinal(Normalize(first), Normalize(second)) <= 0 ? Normalize(first) : Normalize(second);
    private static string Max(string first, string second) => string.CompareOrdinal(Normalize(first), Normalize(second)) <= 0 ? Normalize(second) : Normalize(first);
}
