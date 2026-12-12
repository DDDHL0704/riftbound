using Riftbound.CardCatalog;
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

            await CheckConcurrentWritesAsync(dataSource, decks, handle);
            var deleted = await decks.DeleteAsync(handle, "missing", default);
            if (!deleted.Accepted) throw new InvalidOperationException("Deck delete idempotency failed.");
        }
        finally
        {
            await using var command = dataSource.CreateCommand("delete from player_identity where handle=@handle");
            command.Parameters.AddWithValue("handle", handle);
            await command.ExecuteNonQueryAsync();
        }
        await CheckPairedSeatRollbackAsync(dataSource);
        Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(output, "receipt.json"), "{\"accountDecks\":\"PASSED\"}");
    }

    private static async Task CheckConcurrentWritesAsync(NpgsqlDataSource dataSource, PostgresAccountDeckStore decks, string handle)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        await using var blocker = await dataSource.OpenConnectionAsync(token);
        await using var transaction = await blocker.BeginTransactionAsync(token);
        await using var holdRow = new NpgsqlCommand(
            "select deck_id from account_decks where account_handle=@handle and deck_id='one' for update",
            blocker, transaction);
        holdRow.Parameters.AddWithValue("handle", handle);
        await holdRow.ExecuteScalarAsync(token);

        var firstWrite = Write("Concurrent A");
        // First save holds the account advisory lock while waiting for the deck row.
        var firstSession = await WaitForBlockedSessionAsync(blocker.ProcessID);
        var secondWrite = Write("Concurrent B");
        await WaitForBlockedSessionAsync(firstSession);
        await transaction.CommitAsync(token);
        var results = await Task.WhenAll(firstWrite, secondWrite);
        if (!results[0].Accepted || results[0].Decks.Single(deck => deck.Id == "one").Name != "Concurrent A"
            || !results[1].Accepted || results[1].Decks.Single(deck => deck.Id == "one").Name != "Concurrent B")
            throw new InvalidOperationException("Both concurrent saves must succeed and each return its own committed contents.");
        var final = await decks.ListAsync(handle, token);
        if (final.Count != DeckLimits.MaximumDecksPerAccount || final.Single(deck => deck.Id == "one").Name != "Concurrent B")
            throw new InvalidOperationException("A later concurrent save did not overwrite the first.");

        async Task<int> WaitForBlockedSessionAsync(int blockingPid)
        {
            await using var waiting = dataSource.CreateCommand(
                "select pid from pg_stat_activity where @blocker = any(pg_blocking_pids(pid)) limit 1");
            waiting.Parameters.AddWithValue("blocker", blockingPid);
            while (true)
            {
                if (await waiting.ExecuteScalarAsync(token) is int pid) return pid;
                await Task.Delay(TimeSpan.FromMilliseconds(25), token);
            }
        }

        Task<SaveDecksResultDto> Write(string name) =>
            decks.SaveAsync(handle, [new DeckDto("one", name, "", "", [], [], [], [])], DateTimeOffset.UtcNow, token).AsTask();
    }

    private static async Task CheckPairedSeatRollbackAsync(NpgsqlDataSource dataSource)
    {
        var roomId = $"DECKS-{Guid.NewGuid():N}".ToUpperInvariant();
        const string first = "paired-seat-a";
        const string second = "paired-seat-b";
        var engine = new CoreRuleEngine();
        var journal = new PostgresMatchJournal(dataSource);
        var recovery = new PostgresMatchRecoveryStore(dataSource);
        var players = new PostgresMatchPlayerStore(dataSource);
        var registry = new InMemoryMatchSessionRegistry(engine, journal, recovery, players);
        var queueLock = new InMemoryDeckQueueLock();
        var queue = new RankedMatchmakingQueue(registry, new InMemoryMatchResultStore(), TimeProvider.System,
            roomIdFactory: () => roomId, deckQueueLock: queueLock);
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var legal = PreconstructedDeckCatalog.Build(catalog, OfficialDeckFormat.ChinaStandard20260724)
            .Single(candidate => candidate.Id == "lillia-lowcurve").Decklist;
        var deck = new MatchmakingDeckDto(legal.LegendCardNo, legal.ChampionCardNo, legal.MainDeck,
            legal.RuneDeck, legal.Battlefields, legal.AdditionalLegendCardNos, []);

        if ((await queue.EnqueueAsync(first, deck, default)).State != MatchmakingStates.Queued)
            throw new InvalidOperationException("The first player should wait.");

        var constraint = $"qa_deck_pair_{Guid.NewGuid():N}";
        await Execute($"alter table command_log add constraint {constraint} check (match_id <> '{roomId}' or player_id <> '{second}') not valid");
        try
        {
            var failed = await queue.EnqueueAsync(second, deck, default);
            if (failed.State != MatchmakingStates.Rejected
                || failed.SeatFailure?.InnerException is not PostgresException { SqlState: PostgresErrorCodes.CheckViolation })
                throw new InvalidOperationException("The second seat must fail at the journal SQL write.");
            if (await registry.FindAsync(roomId, default) is not null || await recovery.LoadAsync(roomId, default) is not null)
                throw new InvalidOperationException("The failed pair left a room in memory or PostgreSQL.");
            foreach (var table in new[] { "matches", "match_players", "command_log", "game_events", "state_snapshots", "snapshots", "action_prompts" })
            {
                await using var count = dataSource.CreateCommand($"select count(*) from {table} where match_id=@room");
                count.Parameters.AddWithValue("room", roomId);
                if ((long)(await count.ExecuteScalarAsync())! != 0)
                    throw new InvalidOperationException($"Failed pair left rows in {table}.");
            }

            using var firstEdit = await queueLock.TryEnterEditAsync(first, default);
            using var secondEdit = await queueLock.TryEnterEditAsync(second, default);
            if (firstEdit is null || secondEdit is null)
                throw new InvalidOperationException("Failed pair left at least one player locked.");
        }
        finally { await Execute($"alter table command_log drop constraint {constraint}"); }

        if ((await queue.EnqueueAsync(first, deck, default)).State != MatchmakingStates.Queued)
            throw new InvalidOperationException("The first player could not requeue after failure.");
        var match = await queue.EnqueueAsync(second, deck, default);
        if (match.State != MatchmakingStates.Matched || match.PlayerSession is null || match.OpponentSession is null)
            throw new InvalidOperationException("The pair could not retry after the failed transaction.");
        var frame = await recovery.LoadAsync(roomId, default);
        if (frame is null || !frame.IsConsistent || frame.Commands.Count != 2)
            throw new InvalidOperationException("Retry must persist both seats and their original commands.");
        var coldRegistry = new InMemoryMatchSessionRegistry(engine, journal, recovery, players);
        var cold = await coldRegistry.GetOrCreateAsync(roomId, default);
        await cold.ReconnectPlayerAsync(first, match.OpponentSession.ReconnectToken, default);
        if (cold.SnapshotFor(first).QueuedDeck?.MainDeck.SequenceEqual(deck.MainDeck) != true)
            throw new InvalidOperationException("Cold recovery did not restore the submitted queue deck.");

        async Task Execute(string sql)
        {
            await using var command = dataSource.CreateCommand(sql);
            await command.ExecuteNonQueryAsync();
        }
    }

}
