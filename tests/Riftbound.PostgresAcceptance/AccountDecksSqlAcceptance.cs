using Npgsql;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;

internal static class AccountDecksSqlAcceptance
{
    public static async Task RunAsync(NpgsqlDataSource dataSource, string output)
    {
        var handle = $"deck-account-{Guid.NewGuid():N}";
        var identity = new PlayerIdentityService(new PostgresPlayerIdentityStore(dataSource));
        var decks = new PostgresAccountDeckStore(dataSource);
        try
        {
            if (!(await identity.RegisterAsync(handle, "deck-account-key-1234", default)).Authenticated)
                throw new InvalidOperationException("Deck account registration failed.");
            var saved = await decks.SaveAsync(handle, [new DeckDto("one", "Saved", "", "", [], [], [], [], [])], DateTimeOffset.UtcNow, default);
            if (!saved.Accepted || saved.Decks.Count != 1) throw new InvalidOperationException("Deck save failed.");
            var loaded = await decks.ListAsync(handle, default);
            if (loaded.Count != 1 || loaded[0].Name != "Saved") throw new InvalidOperationException("Deck restart read failed.");
            var deleted = await decks.DeleteAsync(handle, "missing", default);
            if (!deleted.Accepted) throw new InvalidOperationException("Deck delete idempotency failed.");
        }
        finally
        {
            await using var command = dataSource.CreateCommand("delete from player_identity where handle=@handle");
            command.Parameters.AddWithValue("handle", handle);
            await command.ExecuteNonQueryAsync();
        }
        Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(output, "receipt.json"), "{\"accountDecks\":\"PASSED\"}");
    }
}
