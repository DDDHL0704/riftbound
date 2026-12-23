using Riftbound.CardCatalog;
using Npgsql;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;

internal static class AccountDecksSqlAcceptance
{
    public static async Task RunAsync(NpgsqlDataSource dataSource, string output)
    {
        var handle = $"deck-account-{Guid.NewGuid():N}"[..24];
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
            await CheckConcurrentPairAndRenameAsync(dataSource);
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

    private static async Task CheckConcurrentPairAndRenameAsync(NpgsqlDataSource dataSource)
    {
        var prefix = $"pair-rename-{Guid.NewGuid():N}"[..22];
        var firstSeat = prefix + "-b";
        var secondSeat = prefix + "-a";
        var renameOwner = prefix + "-c";
        var renamedOwner = prefix + "-z";
        var roomId = $"PAIR-{Guid.NewGuid():N}".ToUpperInvariant();
        var pairApplication = $"pair-{Guid.NewGuid():N}";
        var renameApplication = $"rename-{Guid.NewGuid():N}";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        var identity = new PlayerIdentityService(new PostgresPlayerIdentityStore(dataSource));
        var social = new PostgresSocialStore(dataSource);
        try
        {
            foreach (var handle in new[] { firstSeat, secondSeat, renameOwner })
                if (!(await identity.RegisterAsync(handle, "pair-rename-account-key", token)).Authenticated)
                    throw new InvalidOperationException("Could not register the paired-seat and rename race accounts.");
            await social.RequestFriendAsync(renameOwner, firstSeat, DateTimeOffset.UtcNow, token);
            await social.RespondFriendAsync(firstSeat, renameOwner, true, token);
            await social.RequestFriendAsync(renameOwner, secondSeat, DateTimeOffset.UtcNow, token);
            await social.RespondFriendAsync(secondSeat, renameOwner, true, token);

            await using var pairDataSource = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(dataSource.ConnectionString)
            {
                ApplicationName = pairApplication
            }.ConnectionString);
            await using var renameDataSource = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(dataSource.ConnectionString)
            {
                ApplicationName = renameApplication
            }.ConnectionString);
            await using var blocker = await dataSource.OpenConnectionAsync(token);
            await using var blockerTransaction = await blocker.BeginTransactionAsync(token);
            await using (var holdSecondSeat = new NpgsqlCommand(
                "select handle from player_identity where handle=@handle for update", blocker, blockerTransaction))
            {
                holdSecondSeat.Parameters.AddWithValue("handle", firstSeat);
                await holdSecondSeat.ExecuteScalarAsync(token);
            }

            var sessions = new InMemoryMatchSessionRegistry(new CoreRuleEngine(),
                new PostgresMatchJournal(pairDataSource), new PostgresMatchRecoveryStore(pairDataSource),
                new PostgresMatchPlayerStore(pairDataSource));
            var queue = new InMemoryMatchmakingQueue(sessions, () => roomId);
            if ((await queue.EnqueueAsync(firstSeat, firstSeat, token)).State != MatchmakingStates.Queued)
                throw new InvalidOperationException("The first matchmaking account did not enter the queue.");
            var pairing = queue.EnqueueAsync(secondSeat, secondSeat, token).AsTask();
            await WaitForLockWaitAsync(dataSource, pairApplication, token);

            var rename = new PostgresPlayerIdentityStore(renameDataSource)
                .RenameAsync(renameOwner, renamedOwner, token).AsTask();
            await WaitForLockWaitAsync(dataSource, renameApplication, token);
            await blockerTransaction.CommitAsync(token);

            var paired = await pairing;
            var renamed = await rename;
            if (paired.State != MatchmakingStates.Matched || renamed != PlayerIdentityStatus.Verified)
                throw new InvalidOperationException("Concurrent paired-seat persistence and account rename must both succeed.");
        }
        finally
        {
            await using var cleanup = await dataSource.OpenConnectionAsync();
            await using var command = new NpgsqlCommand("""
                delete from matches where match_id=@room;
                delete from player_identity where handle=any(@handles);
                """, cleanup);
            command.Parameters.AddWithValue("room", roomId);
            command.Parameters.AddWithValue("handles", new[] { firstSeat, secondSeat, renameOwner, renamedOwner });
            await command.ExecuteNonQueryAsync();
        }

        static async Task WaitForLockWaitAsync(NpgsqlDataSource observer, string application, CancellationToken cancellationToken)
        {
            await using var command = observer.CreateCommand("""
                select exists (
                    select 1 from pg_stat_activity
                    where application_name=@application and state='active' and wait_event_type='Lock'
                )
                """);
            command.Parameters.AddWithValue("application", application);
            while (await command.ExecuteScalarAsync(cancellationToken) is not true)
                await Task.Delay(TimeSpan.FromMilliseconds(25), cancellationToken);
        }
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
        var queue = new RankedMatchmakingQueue(registry, new InMemoryMatchResultStore(), TimeProvider.System,
            roomIdFactory: () => roomId);
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var legal = PreconstructedDeckCatalog.Build(catalog, OfficialDeckFormat.ChinaStandard20260724)
            .Single(candidate => candidate.Id == "lillia-lowcurve").Decklist;
        var deck = new MatchmakingDeckDto(legal.LegendCardNo, legal.ChampionCardNo, legal.MainDeck,
            legal.RuneDeck, legal.Battlefields, legal.AdditionalLegendCardNos, []);

        if ((await queue.EnqueueAsync(first, first, default, deck: deck)).State != MatchmakingStates.Queued)
            throw new InvalidOperationException("The first player should wait.");

        var constraint = $"qa_deck_pair_{Guid.NewGuid():N}";
        await Execute($"alter table command_log add constraint {constraint} check (match_id <> '{roomId}' or player_id <> '{second}') not valid");
        try
        {
            var failed = await queue.EnqueueAsync(second, second, default, deck: deck);
            if (failed.State != MatchmakingStates.Rejected
                || failed.ErrorCode != ErrorCodes.MatchmakingFailed)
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

            if (queue.IsWaiting(first) || queue.IsWaiting(second))
                throw new InvalidOperationException("Failed pair left at least one player locked.");
        }
        finally { await Execute($"alter table command_log drop constraint {constraint}"); }

        if ((await queue.EnqueueAsync(first, first, default, deck: deck)).State != MatchmakingStates.Queued)
            throw new InvalidOperationException("The first player could not requeue after failure.");
        var match = await queue.EnqueueAsync(second, second, default, deck: deck);
        if (match.State != MatchmakingStates.Matched || match.PlayerSession is null || match.OpponentSession is null)
            throw new InvalidOperationException("The pair could not retry after the failed transaction.");
        var frame = await recovery.LoadAsync(roomId, default);
        if (frame is null || !frame.IsConsistent || frame.Commands.Count != 2)
            throw new InvalidOperationException("Retry must persist both seats and their original commands.");
        var coldRegistry = new InMemoryMatchSessionRegistry(engine, journal, recovery, players);
        var cold = await coldRegistry.GetOrCreateAsync(roomId, default);
        var reconnectedFirst = await cold.ReconnectPlayerAsync(first, match.OpponentSession.ReconnectToken, default);
        if (cold.SnapshotFor(first).QueuedDeck?.MainDeck.SequenceEqual(deck.MainDeck) != true)
            throw new InvalidOperationException("Cold recovery did not restore the submitted queue deck.");
        await cold.MarkMatchmakingSeatEnteredAsync(first);
        await cold.ReconnectPlayerAsync(first, reconnectedFirst.ReconnectToken, default);
        await using (var entered = dataSource.CreateCommand(
            "select connection_state from match_players where match_id=@room and player_id=@player"))
        {
            entered.Parameters.AddWithValue("room", roomId);
            entered.Parameters.AddWithValue("player", first);
            if ((string?)await entered.ExecuteScalarAsync() != "ENTERED")
                throw new InvalidOperationException("Rotating a seated player's reconnect token downgraded its entered marker.");
        }

        async Task Execute(string sql)
        {
            await using var command = dataSource.CreateCommand(sql);
            await command.ExecuteNonQueryAsync();
        }
    }

}
