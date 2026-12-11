using System.Text.Json;
using Npgsql;
using Riftbound.Engine;
using Riftbound.Persistence;

internal static class PlayerAccountsSqlAcceptance
{
    private const string AccountKey = "test-account-key-1234";
    private const string OtherKey = "other-account-key-5678";

    public static async Task RunAsync(NpgsqlDataSource dataSource, string output)
    {
        var registrationHandle = $"注册-{Guid.NewGuid():N}";
        var signInHandle = $"登录-{Guid.NewGuid():N}";
        try
        {
            await CheckRegistrationAsync(dataSource, registrationHandle);
            await CheckSignInAsync(dataSource, signInHandle);
        }
        finally
        {
            await using var connection = await dataSource.OpenConnectionAsync();
            await using var command = new NpgsqlCommand("delete from player_identity where handle = any(@handles)", connection);
            command.Parameters.AddWithValue("handles", new[] { registrationHandle, signInHandle });
            await command.ExecuteNonQueryAsync();
        }

        Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(output, "receipt.json"), JsonSerializer.Serialize(new
        {
            registration = "PASSED",
            signIn = "PASSED"
        }));
    }

    private static async Task CheckRegistrationAsync(NpgsqlDataSource dataSource, string handle)
    {
        var first = new PlayerIdentityService(new PostgresPlayerIdentityStore(dataSource));
        var second = new PlayerIdentityService(new PostgresPlayerIdentityStore(dataSource));

        // Separate store instances can only agree on the winner through the database.
        var results = await Task.WhenAll(
            first.RegisterAsync(handle, AccountKey, default).AsTask(),
            second.RegisterAsync(handle, OtherKey, default).AsTask());
        Check(results.Count(result => result is { Authenticated: true, Status: PlayerIdentityStatus.Registered }) == 1
            && results.Count(result => result is { Authenticated: false, Status: PlayerIdentityStatus.HandleClaimed }) == 1,
            "Concurrent PostgreSQL registration must have exactly one winner.");

        var winnerKey = results[0].Authenticated ? AccountKey : OtherKey;
        var loserKey = results[0].Authenticated ? OtherKey : AccountKey;
        Check(await first.RegisterAsync(handle, winnerKey, default)
            == new PlayerIdentityResult(false, PlayerIdentityStatus.HandleClaimed, handle),
            "PostgreSQL accepted duplicate registration with the winning key.");
        Check(await second.VerifyAsync(handle, winnerKey, default)
            && !await second.VerifyAsync(handle, loserKey, default),
            "PostgreSQL registration did not preserve the winning key.");
    }

    private static async Task CheckSignInAsync(NpgsqlDataSource dataSource, string handle)
    {
        var identity = new PlayerIdentityService(new PostgresPlayerIdentityStore(dataSource));
        Check(await identity.SignInAsync(handle, OtherKey, default)
            == new PlayerIdentityResult(false, PlayerIdentityStatus.UnknownHandle, handle),
            "PostgreSQL sign-in did not report an unknown handle.");
        Check(await identity.RegisterAsync(handle, AccountKey, default)
            == new PlayerIdentityResult(true, PlayerIdentityStatus.Registered, handle),
            "PostgreSQL sign-in claimed an unknown handle.");

        var returning = new PlayerIdentityService(new PostgresPlayerIdentityStore(dataSource));
        Check(await returning.SignInAsync($"  {handle.ToUpperInvariant()}  ", AccountKey, default)
            == new PlayerIdentityResult(true, PlayerIdentityStatus.Verified, handle),
            "A fresh PostgreSQL store did not verify the persisted account.");
        Check(await returning.SignInAsync(handle, OtherKey, default)
            == new PlayerIdentityResult(false, PlayerIdentityStatus.WrongKey, handle),
            "PostgreSQL sign-in did not reject the wrong key.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
