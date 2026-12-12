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
            var saved = await decks.SaveAsync(handle, [new DeckDto("one", "Saved", "", "", [], [], [], [], null)], DateTimeOffset.UtcNow, default);
            if (!saved.Accepted || saved.Decks.Count != 1) throw new InvalidOperationException("Deck save failed.");
            var loaded = await decks.ListAsync(handle, default);
            if (loaded.Count != 1 || loaded[0].Name != "Saved") throw new InvalidOperationException("Deck restart read failed.");
            var originalUpdatedAt = loaded[0].UpdatedAtUtc;
            var same = await decks.SaveAsync(handle, [new DeckDto("one", "Saved", "", "", [], [], [], [], null)],
                originalUpdatedAt.AddMinutes(1), default);
            if (!same.Accepted || same.Decks.Single().UpdatedAtUtc != originalUpdatedAt)
                throw new InvalidOperationException("An idempotent deck save changed updated_at.");

            var initial = Enumerable.Range(0, DeckLimits.MaximumDecksPerAccount - 1)
                .Select(index => new DeckDto($"deck-{index}", "Initial", "", "", [], [], [], [], null))
                .ToArray();
            if (!(await decks.SaveAsync(handle, initial[..DeckLimits.MaximumBatchSize], DateTimeOffset.UtcNow, default)).Accepted
                || !(await decks.SaveAsync(handle, initial[DeckLimits.MaximumBatchSize..], DateTimeOffset.UtcNow, default)).Accepted)
                throw new InvalidOperationException("Deck limit fixture setup failed.");
            var overLimit = await decks.SaveAsync(handle,
                [new DeckDto("deck-0", "Should not change", "", "", [], [], [], [], null),
                 new DeckDto("deck-new", "Should not insert", "", "", [], [], [], [], null)],
                DateTimeOffset.UtcNow.AddMinutes(2), default);
            if (overLimit.Accepted || overLimit.ErrorCode != ErrorCodes.DeckLimit)
                throw new InvalidOperationException("Deck limit did not reject the whole batch.");
            var afterLimit = await decks.ListAsync(handle, default);
            if (afterLimit.Count != DeckLimits.MaximumDecksPerAccount
                || afterLimit.Single(deck => deck.Id == "deck-0").Name != "Initial"
                || afterLimit.Any(deck => deck.Id == "deck-new"))
                throw new InvalidOperationException("Deck limit rejection changed stored rows.");

            var concurrentFirst = decks.SaveAsync(handle,
                [new DeckDto("one", "Concurrent A", "", "", [], [], [], [], null)],
                DateTimeOffset.UtcNow.AddMinutes(3), default).AsTask();
            var concurrentSecond = decks.SaveAsync(handle,
                [new DeckDto("one", "Concurrent B", "", "", [], [], [], [], null)],
                DateTimeOffset.UtcNow.AddMinutes(4), default).AsTask();
            await Task.WhenAll(concurrentFirst, concurrentSecond);
            var afterConcurrent = await decks.ListAsync(handle, default);
            if (afterConcurrent.Count != DeckLimits.MaximumDecksPerAccount
                || afterConcurrent.Single(deck => deck.Id == "one").Name is not ("Concurrent A" or "Concurrent B"))
                throw new InvalidOperationException("Concurrent deck writes did not serialize.");
            var later = await decks.SaveAsync(handle,
                [new DeckDto("one", "Later write", "", "", [], [], [], [], null)],
                DateTimeOffset.UtcNow.AddMinutes(5), default);
            if (!later.Accepted || later.Decks.Single(deck => deck.Id == "one").Name != "Later write")
                throw new InvalidOperationException("A later deck write did not replace the earlier value.");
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
