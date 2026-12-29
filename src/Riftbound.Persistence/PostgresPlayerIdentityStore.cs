using Npgsql;
using NpgsqlTypes;
using System.Text;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public sealed class PostgresPlayerIdentityStore(NpgsqlDataSource dataSource, TimeProvider? timeProvider = null) : IPlayerIdentityStore
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    public async ValueTask<bool> IsRegisteredAsync(string normalizedHandle, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand("select exists(select 1 from player_identity where handle = @handle and is_registered)", connection);
        command.Parameters.AddWithValue("handle", normalizedHandle);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? false);
    }

    public async ValueTask<IReadOnlyDictionary<string, PlayerPrivacyDto>> ReadPrivacyAsync(string[] handles, CancellationToken cancellationToken)
    {
        const string sql = """
            select handle, allow_friend_spectators, invite_policy, show_in_online_list
            from player_identity where handle = any(@handles) and is_registered
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("handles", handles);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new Dictionary<string, PlayerPrivacyDto>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(reader.GetString(0), new(reader.GetBoolean(1), reader.GetString(2), reader.GetBoolean(3)));
        return result;
    }

    public async ValueTask<PlayerPrivacyDto?> UpdatePrivacyAsync(string handle, PlayerPrivacyUpdateDto update, CancellationToken cancellationToken)
    {
        const string sql = """
            update player_identity
            set allow_friend_spectators = coalesce(@spectate, allow_friend_spectators),
                invite_policy = coalesce(@invites, invite_policy),
                show_in_online_list = coalesce(@visible, show_in_online_list)
            where handle = @handle and is_registered
            returning allow_friend_spectators, invite_policy, show_in_online_list
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("handle", handle);
        command.Parameters.Add("spectate", NpgsqlDbType.Boolean).Value = (object?)update.FriendsMaySpectate ?? DBNull.Value;
        command.Parameters.Add("invites", NpgsqlDbType.Text).Value = (object?)update.InvitesFrom ?? DBNull.Value;
        command.Parameters.Add("visible", NpgsqlDbType.Boolean).Value = (object?)update.ShowInOnlineList ?? DBNull.Value;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new(reader.GetBoolean(0), reader.GetString(1), reader.GetBoolean(2)) : null;
    }

    public async ValueTask<PlayerIdentityStatus> ClaimOrVerifyAsync(string handle, string keyHash, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        if (await InsertAsync(connection, handle, keyHash, false, cancellationToken)) return PlayerIdentityStatus.Registered;
        var status = await CheckAsync(connection, handle, keyHash, cancellationToken);
        return status is PlayerIdentityStatus.Verified or PlayerIdentityStatus.Banned ? status : PlayerIdentityStatus.HandleClaimed;
    }

    public async ValueTask<PlayerIdentityStatus> RegisterAsync(string handle, string keyHash, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await InsertAsync(connection, handle, keyHash, true, cancellationToken)
            ? PlayerIdentityStatus.Registered : PlayerIdentityStatus.HandleClaimed;
    }

    public async ValueTask<PlayerIdentityStatus> SignInAsync(string handle, string keyHash, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var status = await CheckAsync(connection, handle, keyHash, cancellationToken,
            accountSignIn: true, transaction: transaction);
        if (status == PlayerIdentityStatus.Verified)
        {
            // Keep the row lock through binding's identity check so a rename cannot
            // complete between credential verification and this account update.
            await using var promote = new NpgsqlCommand(
                "update player_identity set is_registered = true where handle = @handle and is_registered is null",
                connection, transaction);
            promote.Parameters.AddWithValue("handle", handle);
            await promote.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return status;
    }

    public async ValueTask<bool> VerifyAsync(string handle, string keyHash, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await CheckAsync(connection, handle, keyHash, cancellationToken) == PlayerIdentityStatus.Verified;
    }

    public async ValueTask<IReadOnlyDictionary<string, string>> GetDisplayNamesAsync(string[] handles, CancellationToken cancellationToken)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        if (handles.Length == 0) return names;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "select handle, display_name from player_identity where handle = any(@handles) and display_name is not null", connection);
        command.Parameters.AddWithValue("handles", handles);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            names.Add(reader.GetString(0), reader.GetString(1));
        return names;
    }

    public async ValueTask<PlayerIdentityStatus> SetDisplayNameAsync(string handle, string keyHash, string displayName,
        CancellationToken cancellationToken)
    {
        var key = PlayerIdentityService.NormalizeHandle(displayName);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await LockNameAsync(connection, transaction, key, cancellationToken);
        if (await CheckAsync(connection, handle, keyHash, cancellationToken, transaction: transaction, registeredWrite: true)
            != PlayerIdentityStatus.Verified)
            return PlayerIdentityStatus.WrongKey;
        if (await NameTakenAsync(connection, transaction, key, handle, writingHandle: false, cancellationToken))
            return PlayerIdentityStatus.HandleClaimed;

        await using var update = new NpgsqlCommand(
            "update player_identity set display_name=@name, display_name_key=@key where handle=@handle",
            connection, transaction);
        update.Parameters.AddWithValue("handle", handle);
        update.Parameters.AddWithValue("name", displayName);
        update.Parameters.AddWithValue("key", key);
        await update.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return PlayerIdentityStatus.Verified;
    }

    public async ValueTask<PlayerIdentityStatus> ResetKeyAsync(string handle, string keyHash, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("update player_identity set key_hash=@key where handle=@handle", connection);
        command.Parameters.AddWithValue("handle", handle);
        command.Parameters.AddWithValue("key", keyHash);
        cancellationToken.ThrowIfCancellationRequested();
        return await command.ExecuteNonQueryAsync(CancellationToken.None) == 1 ? PlayerIdentityStatus.Verified : PlayerIdentityStatus.UnknownHandle;
    }

    public async ValueTask<PlayerIdentityStatus> ChangeKeyAsync(string handle, string oldHash, string newHash, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        // The hub must revoke the other sessions after a password change.
        cancellationToken.ThrowIfCancellationRequested();
        cancellationToken = CancellationToken.None;
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        string hash;
        bool banned;
        DateTimeOffset? until;
        await using (var account = new NpgsqlCommand(
            "select key_hash, banned, ban_until_utc from player_identity where handle=@handle for update",
            connection, transaction))
        {
            account.Parameters.AddWithValue("handle", handle);
            await using var reader = await account.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return PlayerIdentityStatus.WrongKey;
            hash = reader.GetString(0);
            banned = reader.GetBoolean(1);
            until = reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2);
        }
        if (hash != oldHash || PlayerIdentityService.IsBanActive(banned, until, clock.GetUtcNow()))
            return PlayerIdentityStatus.WrongKey;
        await using var update = new NpgsqlCommand(
            "update player_identity set key_hash=@new where handle=@handle", connection, transaction);
        update.Parameters.AddWithValue("handle", handle);
        update.Parameters.AddWithValue("new", newHash);
        await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return PlayerIdentityStatus.Verified;
    }

    public async ValueTask<PlayerIdentityStatus> RenameAsync(string handle, string newHandle, CancellationToken cancellationToken)
    {
        if (handle == newHandle)
            return await FindAsync(handle, cancellationToken) is null
                ? PlayerIdentityStatus.UnknownHandle : PlayerIdentityStatus.Verified;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        // The hub also renames live seats and revokes connections under the old handle.
        cancellationToken.ThrowIfCancellationRequested();
        cancellationToken = CancellationToken.None;
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await LockNameAsync(connection, transaction, newHandle, cancellationToken);
            if (await NameTakenAsync(connection, transaction, newHandle, handle, writingHandle: true, cancellationToken))
                return PlayerIdentityStatus.HandleClaimed;
            var related = await LoadSocialRenameParticipantsAsync(connection, transaction, handle, cancellationToken)
                .ConfigureAwait(false);
            foreach (var participant in SocialPair.OrderForLocks(related.Append(handle)))
            {
                await using var accountLock = new NpgsqlCommand(
                    "select handle from player_identity where handle=@handle for update", connection, transaction);
                accountLock.Parameters.AddWithValue("handle", participant);
                await accountLock.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var account = new NpgsqlCommand("update player_identity set handle=@new, key_salt_handle=coalesce(key_salt_handle, handle) where handle=@old", connection, transaction))
            {
                account.Parameters.AddWithValue("old", handle);
                account.Parameters.AddWithValue("new", newHandle);
                if (await account.ExecuteNonQueryAsync(cancellationToken) != 1) return PlayerIdentityStatus.UnknownHandle;
            }

            // Check durable seats too, including rooms that have not been loaded since restart.
            await using (var active = new NpgsqlCommand($"""
                select exists (
                    select 1 from match_players p join matches m using (match_id)
                    where p.player_id = @old and m.status <> 'FINISHED'
                      and {PostgresTournamentStore.NotInterrupted}
                )
                """, connection, transaction))
            {
                active.Parameters.AddWithValue("old", handle);
                if (await active.ExecuteScalarAsync(cancellationToken) is true)
                    return PlayerIdentityStatus.PlayerInMatch;
            }

            // Update ownership and preserve the IDs consumed by deterministic replay.
            string[] updates =
            [
                "update account_decks set account_handle=@new where account_handle=@old",
                "update published_decks set account_handle=@new where account_handle=@old",
                "update matches set winner_player_id=@new where winner_player_id=@old",
                "update match_results set winner_player_id=@new where winner_player_id=@old",
                "update command_log set player_id=@new, replay_player_id=coalesce(replay_player_id, player_id) where player_id=@old",
                "update match_players set player_id=@new, replay_player_id=coalesce(replay_player_id, player_id) where player_id=@old",
                "update snapshots set player_id=@new, replay_player_id=coalesce(replay_player_id, player_id) where player_id=@old",
                "update action_prompts set player_id=@new, replay_player_id=coalesce(replay_player_id, player_id) where player_id=@old",
                "update match_result_players set player_id=@new where player_id=@old",
                "update ladder_standings set player_id=@new where player_id=@old",
                "update player_avatars set player_id=@new where player_id=@old",
                "update issue_reports set reporter=@new where reporter=@old",
                "update issue_reports set resolved_by=@new where resolved_by=@old",
                // Friendships have one key per unordered pair. A rename can move either end.
                """
                update friends
                set player_id=least(@new collate "C", handle collate "C"),
                    handle=greatest(@new collate "C", handle collate "C")
                where player_id=@old
                """,
                """
                update friends
                set player_id=least(@new collate "C", player_id collate "C"),
                    handle=greatest(@new collate "C", player_id collate "C")
                where handle=@old
                """,
                "update friend_requests set player_id=@new where player_id=@old",
                "update friend_requests set handle=@new where handle=@old",
                "update direct_messages set player_id=@new where player_id=@old",
                "update direct_messages set handle=@new where handle=@old",
                "update direct_message_receipts set player_id=@new where player_id=@old",
                "update direct_message_receipts set handle=@new where handle=@old",
                "update match_result_players set rating_change=jsonb_set(rating_change, '{playerId}', to_jsonb(@new::text)) where player_id=@new and rating_change is not null"
            ];
            foreach (var sql in updates)
            {
                await using var update = new NpgsqlCommand(sql, connection, transaction);
                update.Parameters.AddWithValue("old", handle);
                update.Parameters.AddWithValue("new", newHandle);
                await update.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            return PlayerIdentityStatus.Verified;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return PlayerIdentityStatus.HandleClaimed;
        }
    }

    public async ValueTask<PlayerIdentityStatus> SetBannedAsync(string handle, bool banned, string? reason,
        CancellationToken cancellationToken, DateTimeOffset? untilUtc = null, string? actor = null)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("update player_identity set banned=@banned, ban_reason=@reason, ban_until_utc=@until, ban_set_by=@actor where handle=@handle", connection, transaction);
        command.Parameters.AddWithValue("handle", handle);
        command.Parameters.AddWithValue("banned", banned);
        command.Parameters.AddWithValue("reason", NpgsqlDbType.Text, (object?)reason ?? DBNull.Value);
        command.Parameters.AddWithValue("until", NpgsqlDbType.TimestampTz, (object?)untilUtc?.ToUniversalTime() ?? DBNull.Value);
        command.Parameters.AddWithValue("actor", NpgsqlDbType.Text, (object?)actor ?? DBNull.Value);
        cancellationToken.ThrowIfCancellationRequested();
        if (await command.ExecuteNonQueryAsync(CancellationToken.None) != 1) return PlayerIdentityStatus.UnknownHandle;
        if (actor is not null)
            await PostgresAdminAuditStore.RecordAsync(connection, transaction, banned ? "ban" : "unban", actor, handle,
                banned ? $"{reason}; untilUtc={untilUtc?.ToUniversalTime():O}" : "管理员解除封禁", CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);
        return PlayerIdentityStatus.Verified;
    }

    public async ValueTask<IReadOnlyList<PlayerIdentityRecord>> ListAsync(string[] onlineHandles, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        const string sql = "select handle, claimed_at, banned, ban_reason, key_salt_handle, ban_until_utc, ban_set_by from player_identity where is_registered order by case when handle = any(@online) then 0 else 1 end, handle";
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("online", onlineHandles);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var accounts = new List<PlayerIdentityRecord>();
        while (await reader.ReadAsync(cancellationToken))
            accounts.Add(ReadAccount(reader));
        return accounts;
    }

    public async ValueTask<PlayerIdentityRecord?> FindAsync(string handle, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("select handle, claimed_at, banned, ban_reason, key_salt_handle, ban_until_utc, ban_set_by from player_identity where handle=@handle", connection);
        command.Parameters.AddWithValue("handle", handle);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadAccount(reader) : null;
    }

    private static async Task<string[]> LoadSocialRenameParticipantsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string handle, CancellationToken cancellationToken)
    {
        const string sql = """
            select player_id from friends where handle=@handle
            union select handle from friends where player_id=@handle
            union select player_id from friend_requests where handle=@handle
            union select handle from friend_requests where player_id=@handle
            union select player_id from direct_messages where handle=@handle
            union select handle from direct_messages where player_id=@handle
            union select player_id from direct_message_receipts where handle=@handle
            union select handle from direct_message_receipts where player_id=@handle
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("handle", handle);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var handles = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            handles.Add(reader.GetString(0));
        return handles.ToArray();
    }

    // Separate unique indexes cannot stop a handle and a nickname from claiming the same key.
    // Take the lock before reading: a new statement sees the previous holder's commit.
    private static async Task LockNameAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string key, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "select pg_advisory_xact_lock(hashtextextended(@name, 2))", connection, transaction);
        command.Parameters.AddWithValue("name", key);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<bool> NameTakenAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string key, string owner, bool writingHandle, CancellationToken cancellationToken)
    {
        // On rename the PK update must wait for an in-flight release of the target handle.
        // A plain SELECT can still see that old row and would incorrectly reject the rename.
        var sql = writingHandle
            ? "select exists (select 1 from player_identity where display_name_key = @name and handle <> @owner)"
            : "select exists (select 1 from player_identity where (handle = @name or display_name_key = @name) and handle <> @owner)";
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("name", key);
        command.Parameters.AddWithValue("owner", owner);
        return await command.ExecuteScalarAsync(cancellationToken) is true;
    }

    private static async Task<bool> InsertAsync(NpgsqlConnection connection, string handle, string keyHash, bool isRegistered, CancellationToken cancellationToken)
    {
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await LockNameAsync(connection, transaction, handle, cancellationToken);
        const string sql = """
            insert into player_identity(handle,key_hash,key_salt_handle,is_registered)
            select @handle,@key,@handle,@registered
            where not exists (select 1 from player_identity where display_name_key=@handle)
            on conflict(handle) do nothing
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("handle", handle);
        command.Parameters.AddWithValue("key", keyHash);
        command.Parameters.AddWithValue("registered", isRegistered);
        var inserted = await command.ExecuteNonQueryAsync(cancellationToken) == 1;
        await transaction.CommitAsync(cancellationToken);
        return inserted;
    }

    private async Task<PlayerIdentityStatus> CheckAsync(NpgsqlConnection connection, string handle, string keyHash,
        CancellationToken cancellationToken, bool accountSignIn = false, NpgsqlTransaction? transaction = null,
        bool registeredWrite = false)
    {
        await using var command = new NpgsqlCommand(
            "select key_hash, banned, is_registered, ban_until_utc from player_identity where handle=@handle"
                + (registeredWrite ? " and is_registered for update" : accountSignIn ? " for key share" : string.Empty), connection, transaction);
        command.Parameters.AddWithValue("handle", handle);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return PlayerIdentityStatus.UnknownHandle;
        var until = reader.IsDBNull(3) ? (DateTimeOffset?)null : reader.GetFieldValue<DateTimeOffset>(3);
        if (PlayerIdentityService.IsBanActive(reader.GetBoolean(1), until, clock.GetUtcNow()))
            return PlayerIdentityStatus.Banned;
        if (accountSignIn && !reader.IsDBNull(2) && !reader.GetBoolean(2)) return PlayerIdentityStatus.UnknownHandle;
        return reader.GetString(0) == keyHash ? PlayerIdentityStatus.Verified : PlayerIdentityStatus.WrongKey;
    }

    private PlayerIdentityRecord ReadAccount(NpgsqlDataReader reader)
    {
        DateTimeOffset? until = reader.FieldCount > 5 && !reader.IsDBNull(5)
            ? reader.GetFieldValue<DateTimeOffset>(5) : null;
        var active = PlayerIdentityService.IsBanActive(reader.GetBoolean(2), until, clock.GetUtcNow());
        return new(reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1), active,
            active && !reader.IsDBNull(3) ? reader.GetString(3) : null,
            reader.IsDBNull(4) ? reader.GetString(0) : reader.GetString(4), active ? until : null,
            active && reader.FieldCount > 6 && !reader.IsDBNull(6) ? reader.GetString(6) : null);
    }
}
