using System.Globalization;
using Npgsql;
using NpgsqlTypes;
using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public sealed class PostgresMatchPlayerStore(NpgsqlDataSource dataSource) : IMatchPlayerStore
{
    public async ValueTask<(DateTimeOffset? CreatedAt, StoredRoomLock? Lock)> ReadRoomMetadataAsync(
        string roomId, CancellationToken cancellationToken)
    {
        // No game commands, events, pool contents or projections cross this boundary.
        const string sql = """
            select m.created_at, m.room_password_hash, m.status,
                case when m.room_password_hash is not null then
                    array(select player_id from match_players where match_id = m.match_id) end,
                case when m.room_password_hash is not null and m.status = 'SEATING' then (
                    select array_agg(owner_id) from jsonb_object_keys((
                        select payload->'sessionOptions'->'sealedPoolOverridesByPlayer'
                        from state_snapshots where match_id = m.match_id
                        order by last_event_sequence desc, state_tick desc limit 1
                    )) as owners(owner_id)
                ) end
            from matches m where m.match_id = @room
              and not exists (select 1 from development_removed_rooms where room_id = m.match_id)
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("room", roomId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return default;
        return (reader.GetFieldValue<DateTimeOffset>(0), reader.IsDBNull(1) ? null :
            new StoredRoomLock(RoomPassword.FromStorage(reader.GetString(1)), reader.GetString(2),
                reader.GetFieldValue<string[]>(3), reader.IsDBNull(4) ? null : reader.GetFieldValue<string[]>(4)));
    }

    public ValueTask CommitLockedHostAsync(MatchJournalEntry entry, string reconnectTokenHash, RoomPassword password,
        IMatchJournal journal, CancellationToken cancellationToken)
    {
        if (journal is not PostgresMatchJournal atomic)
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, "room lock requires an atomic seat commit");
        return atomic.RecordRoomSeatsAsync([new(entry, reconnectTokenHash)], cancellationToken, password);
    }

    public async ValueTask SavePlayerSessionAsync(
        string roomId,
        string playerId,
        string seat,
        string reconnectTokenHash,
        CancellationToken cancellationToken,
        long openingSeed = 0)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        // The live seat must publish the same reconnect token that PostgreSQL accepts.
        cancellationToken.ThrowIfCancellationRequested();
        cancellationToken = CancellationToken.None;
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await SavePlayerSessionInTransactionAsync(connection, transaction, roomId, playerId, seat,
            reconnectTokenHash, cancellationToken, openingSeed).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public ValueTask CommitRoomSeatAsync(MatchJournalEntry entry, string reconnectTokenHash,
        IMatchJournal journal, CancellationToken cancellationToken)
    {
        if (journal is not IMatchRoomSeatJournal atomic)
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent,
                "durable room seats require an atomic player-session and journal commit");
        return atomic.RecordRoomSeatAsync(entry, reconnectTokenHash, cancellationToken);
    }

    public ValueTask CommitRoomSeatsAsync(IReadOnlyList<RoomSeatWrite> seats, IMatchJournal journal,
        CancellationToken cancellationToken)
    {
        if (journal is not IMatchRoomSeatJournal atomic)
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent,
                "durable room seats require an atomic player-session and journal commit");
        return atomic.RecordRoomSeatsAsync(seats, cancellationToken);
    }

    internal static async Task SavePlayerSessionInTransactionAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, string roomId, string playerId, string seat,
        string reconnectTokenHash, CancellationToken cancellationToken, long openingSeed,
        bool identityLockAlreadyHeld = false, DateTimeOffset? createdAt = null)
    {
        if (!identityLockAlreadyHeld)
            await LockRegisteredIdentityAsync(connection, transaction, playerId, cancellationToken).ConfigureAwait(false);
        await AcquireMatchPlayerSeatLockAsync(connection, transaction, roomId, cancellationToken).ConfigureAwait(false);
        await EnsureMatchAsync(connection, transaction, roomId, openingSeed, createdAt, cancellationToken).ConfigureAwait(false);
        try
        {
            await UpsertPlayerAsync(
                    connection,
                    transaction,
                    roomId,
                    playerId,
                    seat,
                    reconnectTokenHash,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw PlayerSeatConflict(roomId, playerId, seat, exception);
        }
    }

    internal static async Task LockRegisteredIdentitiesInOrderAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, IEnumerable<string> playerIds, CancellationToken cancellationToken)
    {
        foreach (var playerId in SocialPair.OrderForLocks(playerIds))
            await LockRegisteredIdentityAsync(connection, transaction, playerId, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> HasReconnectTokenHashAsync(
        string roomId,
        string playerId,
        string reconnectTokenHash,
        CancellationToken cancellationToken)
    {
        const string sql = """
            select exists (
                select 1
                from match_players
                where match_id = @match_id
                  and player_id = @player_id
                  and reconnect_token_hash = @reconnect_token_hash
            );
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("match_id", roomId);
        command.Parameters.AddWithValue("player_id", playerId);
        command.Parameters.AddWithValue("reconnect_token_hash", reconnectTokenHash);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? false);
    }

    public async ValueTask MarkMatchmakingSeatEnteredAsync(string roomId, string playerId, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand("""
            update match_players set connection_state='ENTERED', updated_at=now()
            where match_id=@room and player_id=@player
            """, connection);
        command.Parameters.AddWithValue("room", roomId);
        command.Parameters.AddWithValue("player", playerId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task EnsureMatchAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string roomId,
        long openingSeed,
        DateTimeOffset? createdAt,
        CancellationToken cancellationToken)
    {
        const string sql = """
            insert into matches (match_id, status, updated_at, rule_inputs, ruleset_version, faq_version, seed, created_at)
            values (@match_id, 'SEATING', now(), @rule_inputs, @ruleset_version, @faq_version, @seed, coalesce(@created, now()))
            on conflict (match_id) do update
            set updated_at = now()
            where matches.rule_inputs = excluded.rule_inputs
              and matches.ruleset_version = excluded.ruleset_version
              and matches.faq_version = excluded.faq_version
              and matches.seed = excluded.seed;
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("match_id", roomId);
        command.Parameters.AddWithValue("seed", openingSeed.ToString(CultureInfo.InvariantCulture));
        command.Parameters.Add("created", NpgsqlDbType.TimestampTz).Value = (object?)createdAt?.ToUniversalTime() ?? DBNull.Value;
        command.Parameters.AddWithValue("rule_inputs", NpgsqlDbType.Jsonb,
            JsonSerializer.Serialize(RuleInputIdentity.Current, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        command.Parameters.AddWithValue("ruleset_version", RuleInputIdentity.Current.IdentitySha256);
        command.Parameters.AddWithValue("faq_version", RuleInputIdentity.Current.AuthoritySha256);
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent,
                "stored room rule input identity or opening seed differs from running inputs");
    }

    private static async Task LockRegisteredIdentityAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string playerId, CancellationToken cancellationToken)
    {
        const string sql = "select handle from player_identity where handle=@handle for key share";
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("handle", playerId);
        await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task AcquireMatchPlayerSeatLockAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string roomId,
        CancellationToken cancellationToken)
    {
        const string sql = "select pg_advisory_xact_lock(hashtextextended(@match_id, 0::bigint));";
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("match_id", roomId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task UpsertPlayerAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string roomId,
        string playerId,
        string seat,
        string reconnectTokenHash,
        CancellationToken cancellationToken)
    {
        const string sql = """
            insert into match_players (
                match_id, player_id, seat, reconnect_token_hash, connection_state, updated_at
            )
            select
                @match_id, @player_id, @seat, @reconnect_token_hash, 'CONNECTED', now()
            where not exists (
                select 1
                from match_players
                where match_id = @match_id
                  and seat = @seat
                  and player_id <> @player_id
            )
            on conflict (match_id, player_id) do update
            set reconnect_token_hash = excluded.reconnect_token_hash,
                connection_state = case when match_players.connection_state = 'ENTERED'
                    then match_players.connection_state else excluded.connection_state end,
                updated_at = now()
            where match_players.seat = excluded.seat;
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("match_id", roomId);
        command.Parameters.AddWithValue("player_id", playerId);
        command.Parameters.AddWithValue("seat", seat);
        command.Parameters.AddWithValue("reconnect_token_hash", reconnectTokenHash);
        var changed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (changed == 0)
        {
            throw PlayerSeatConflict(roomId, playerId, seat);
        }
    }

    private static InvalidOperationException PlayerSeatConflict(
        string roomId,
        string playerId,
        string seat,
        Exception? innerException = null)
    {
        return new InvalidOperationException(
            $"Postgres match player store rejected duplicate seat or player seat drift for room '{roomId}', player '{playerId}', seat '{seat}'.",
            innerException);
    }
}
