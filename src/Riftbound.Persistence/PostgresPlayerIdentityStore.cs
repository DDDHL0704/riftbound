using Npgsql;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public sealed class PostgresPlayerIdentityStore(NpgsqlDataSource dataSource) : IPlayerIdentityStore
{
    public async ValueTask<PlayerIdentityStatus> ClaimOrVerifyAsync(
        string normalizedHandle,
        string keyHash,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        if (await TryInsertAsync(connection, normalizedHandle, keyHash, cancellationToken).ConfigureAwait(false))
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
        return await TryInsertAsync(connection, normalizedHandle, keyHash, cancellationToken).ConfigureAwait(false)
            ? PlayerIdentityStatus.Registered
            : PlayerIdentityStatus.HandleClaimed;
    }

    public async ValueTask<PlayerIdentityStatus> SignInAsync(
        string normalizedHandle, string keyHash, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await CheckKeyAsync(connection, normalizedHandle, keyHash, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> VerifyAsync(string normalizedHandle, string keyHash, CancellationToken cancellationToken)
    {
        return await SignInAsync(normalizedHandle, keyHash, cancellationToken).ConfigureAwait(false)
            == PlayerIdentityStatus.Verified;
    }

    private static async Task<bool> TryInsertAsync(NpgsqlConnection connection, string normalizedHandle, string keyHash,
        CancellationToken cancellationToken)
    {
        // Let the unique handle constraint pick one winner without updating the existing key.
        await using var insert = new NpgsqlCommand(
            "insert into player_identity (handle, key_hash) values (@handle, @keyHash) "
            + "on conflict (handle) do nothing",
            connection);
        insert.Parameters.AddWithValue("handle", normalizedHandle);
        insert.Parameters.AddWithValue("keyHash", keyHash);
        return await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    private static async Task<PlayerIdentityStatus> CheckKeyAsync(
        NpgsqlConnection connection, string normalizedHandle, string keyHash,
        CancellationToken cancellationToken)
    {
        await using var select = new NpgsqlCommand(
            "select key_hash from player_identity where handle = @handle",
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
