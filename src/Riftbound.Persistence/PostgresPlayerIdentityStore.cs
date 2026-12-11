using Npgsql;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public sealed class PostgresPlayerIdentityStore(NpgsqlDataSource dataSource) : IPlayerIdentityStore
{
    public async ValueTask<bool> IsRegisteredAsync(string normalizedHandle, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand("select exists(select 1 from player_identity where handle = @handle and is_registered)", connection);
        command.Parameters.AddWithValue("handle", normalizedHandle);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? false);
    }

    public async ValueTask<PlayerIdentityStatus> ClaimOrVerifyAsync(
        string normalizedHandle,
        string keyHash,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        if (await TryInsertAsync(connection, normalizedHandle, keyHash, false, cancellationToken).ConfigureAwait(false))
        {
            return PlayerIdentityStatus.Registered;
        }

        var status = await CheckKeyAsync(connection, normalizedHandle, keyHash, cancellationToken).ConfigureAwait(false);
        return status == PlayerIdentityStatus.Verified
            ? PlayerIdentityStatus.Verified
            : PlayerIdentityStatus.HandleClaimed;
    }

    public async ValueTask<PlayerIdentityStatus> RegisterAsync(
        string normalizedHandle, string keyHash, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await TryInsertAsync(connection, normalizedHandle, keyHash, true, cancellationToken).ConfigureAwait(false)
            ? PlayerIdentityStatus.Registered
            : PlayerIdentityStatus.HandleClaimed;
    }

    public async ValueTask<PlayerIdentityStatus> SignInAsync(
        string normalizedHandle, string keyHash, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var status = await CheckKeyAsync(connection, normalizedHandle, keyHash, cancellationToken,
            accountSignIn: true).ConfigureAwait(false);
        if (status != PlayerIdentityStatus.Verified) return status;

        // Before the account flag existed, Register and Authenticate wrote the
        // same row. Explicit sign-in confirms the account without promoting bots
        // that continue to use Authenticate.
        await using var promote = new NpgsqlCommand(
            "update player_identity set is_registered = true where handle = @handle and is_registered is null", connection);
        promote.Parameters.AddWithValue("handle", normalizedHandle);
        await promote.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return status;
    }

    public async ValueTask<bool> VerifyAsync(string normalizedHandle, string keyHash, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await CheckKeyAsync(connection, normalizedHandle, keyHash, cancellationToken).ConfigureAwait(false)
            == PlayerIdentityStatus.Verified;
    }

    private static async Task<bool> TryInsertAsync(NpgsqlConnection connection, string normalizedHandle, string keyHash, bool isRegistered,
        CancellationToken cancellationToken)
    {
        // Let the unique handle constraint pick one winner without updating the existing key.
        await using var insert = new NpgsqlCommand(
            "insert into player_identity (handle, key_hash, is_registered) values (@handle, @keyHash, @isRegistered) "
            + "on conflict (handle) do nothing",
            connection);
        insert.Parameters.AddWithValue("handle", normalizedHandle);
        insert.Parameters.AddWithValue("keyHash", keyHash);
        insert.Parameters.AddWithValue("isRegistered", isRegistered);
        return await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    private static async Task<PlayerIdentityStatus> CheckKeyAsync(
        NpgsqlConnection connection, string normalizedHandle, string keyHash,
        CancellationToken cancellationToken, bool accountSignIn = false)
    {
        await using var select = new NpgsqlCommand(accountSignIn
            ? "select key_hash from player_identity where handle = @handle and is_registered is distinct from false"
            : "select key_hash from player_identity where handle = @handle",
            connection);
        select.Parameters.AddWithValue("handle", normalizedHandle);
        var stored = (string?)await select.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (stored is null)
        {
            return PlayerIdentityStatus.UnknownHandle;
        }

        return string.Equals(stored, keyHash, StringComparison.Ordinal)
            ? PlayerIdentityStatus.Verified
            : PlayerIdentityStatus.WrongKey;
    }
}
