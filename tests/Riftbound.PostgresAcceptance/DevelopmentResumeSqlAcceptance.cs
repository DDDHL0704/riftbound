using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;

internal static class DevelopmentResumeSqlAcceptance
{
    public static async Task RunAsync(NpgsqlDataSource dataSource, string output)
    {
        Directory.CreateDirectory(output);
        var originalRoom = "N-RESUME-SOURCE-" + Guid.NewGuid().ToString("N").ToUpperInvariant();
        var resumedRoom = "N-RESUME-NEW-" + Guid.NewGuid().ToString("N").ToUpperInvariant();
        var evictionRoom = "N-FINISHED-EVICTION-" + Guid.NewGuid().ToString("N").ToUpperInvariant();
        var seriesRoom = RoomIdentifiers.Canonicalize("series-" + Guid.NewGuid().ToString("N"));
        var betweenRoom = RoomIdentifiers.Canonicalize("between-" + Guid.NewGuid().ToString("N"));
        var engine = new CoreRuleEngine();
        var journal = new PostgresMatchJournal(dataSource);
        var players = new PostgresMatchPlayerStore(dataSource);
        var recoveries = new PostgresMatchRecoveryStore(dataSource);
        var results = new PostgresMatchResultStore(dataSource);
        var store = new PostgresDevelopmentMatchStore(dataSource);
        try
        {
            await ResumeBetweenGames();
            var input = Guid.NewGuid().ToString("N");
            var password = RoomPassword.Create(new(Access: "password") { Password = input })!;
            var unsupported = new InMemoryMatchSessionRegistry(engine, NoopMatchJournal.Instance, recoveries, players);
            try
            {
                await unsupported.CreatePlayerRoomAsync(originalRoom, "dhl", MatchSessionOptions.Default, default, password);
                throw new InvalidOperationException("A locked host was accepted without an atomic journal.");
            }
            catch (MatchSessionException e) when (e.Code == ErrorCodes.RecoveryInconsistent) { }
            Check(unsupported.ActiveCount == 0 && await unsupported.FindAsync(originalRoom, default) is null
                && await recoveries.LoadAsync(originalRoom, default) is null,
                "Failed host registration left a published room or durable seat.");
            var host = await NewRegistry().CreatePlayerRoomAsync(originalRoom, "dhl", MatchSessionOptions.Default, default, password);
            var locked = NewRegistry();
            var preview = await locked.PreviewRoomAsync(originalRoom, "zzy", default);
            Check(host.Session.HasPassword && preview is { HasPassword: true, RequiresJoinPassword: true }
                && preview.CreatedAt == host.Session.CreatedAtUtc,
                "The lock or creation time changed after the first seat commit.");
            foreach (var attempt in new[] { null, Guid.NewGuid().ToString("N") })
            {
                try
                {
                    await locked.PrepareRoomJoinAsync(originalRoom, "zzy", attempt, default);
                    throw new InvalidOperationException("Cold admission accepted missing or incorrect credentials.");
                }
                catch (MatchSessionException e) when (e.Code == (attempt is null
                    ? ErrorCodes.RoomPasswordRequired : ErrorCodes.RoomPasswordInvalid)) { }
            }
            Check(await locked.FindAsync(originalRoom, default) is null, "Rejected admission published a cold room.");
            var approval = await locked.PrepareRoomJoinAsync(originalRoom, "zzy", input, default);
            var (original, _) = await locked.JoinPlayerRoomAsync(originalRoom, "zzy", default, approval);
            Check(original.CreatedAtUtc == preview.CreatedAt, "Cold admission reset the room creation time.");
            var frame = await recoveries.LoadAsync(originalRoom, default);
            var encoded = password.EncodeForStorage();
            var history = JsonSerializer.Serialize(frame);
            Check(frame is { IsConsistent: true } && encoded.Split(':').Skip(1).Append(input).All(s => !history.Contains(s)),
                "The recovered game includes room credentials or lost consistency.");
            var seeded = await original.SeedScenarioAsync("dhl", "resume-seed", "basic-play",
                JsonSerializer.SerializeToElement(new { cmdType = "DEV_SEED_SCENARIO", scenarioId = "basic-play" }), default);
            Check(seeded.Accepted, "Source game setup was rejected.");

            Check((await store.FindUnfinishedAsync(originalRoom, default))?.UsesCurrentRuleInputs == true,
                "The original room should be a direct recovery candidate before the build changes.");
            var oldHistoryBefore = await ReadHistoryFingerprint(originalRoom);
            await Execute($"update matches set ruleset_version = 'older-build', faq_version = 'older-build' where match_id = '{originalRoom}'");
            var listed = await store.ListUnfinishedForPlayerAsync("dhl", default);
            var candidate = listed.Single(match => match.RoomId == originalRoom);
            Check(!candidate.UsesCurrentRuleInputs, "The old build fingerprint should require a new room.");
            Check(candidate.CanResume("dhl"), "An original player could not resume the latest state snapshot.");
            Check((await store.ListUnfinishedForPlayerAsync("intruder", default)).All(match => match.RoomId != originalRoom),
                "A nonparticipant appeared in the player's unfinished match list.");

            var baseline = seeded.State with { RoomId = resumedRoom, RuleInputs = RuleInputIdentity.Current };
            await store.CreateResumeBaselineAsync(originalRoom, baseline, default);
            // A copied baseline still uses the original full prompt format until the first new command.
            var copied = await recoveries.LoadAsync(resumedRoom, default);
            Check(copied is { IsConsistent: true } && copied.PlayerViews.Count == 2
                && copied.PlayerViews.Values.All(view => view.Prompt?.Inspection is not null),
                "Cold recovery lost a full prompt on the copied baseline.");
            var registry = NewRegistry();
            var resumed = await registry.CreateDevelopmentResumeAsync(resumedRoom, baseline, default);
            Check(resumed.HasPassword && (await players.ReadRoomMetadataAsync(resumedRoom, default)).Lock is not null,
                "The resumed room did not retain the original lock.");
            await registry.VerifySpectatorPasswordAsync(resumed, "viewer", input, default);
            var playerSessions = new Dictionary<string, PlayerSessionDto>(StringComparer.Ordinal)
            {
                ["dhl"] = await resumed.EnsurePlayerAsync("dhl", default),
                ["zzy"] = await resumed.EnsurePlayerAsync("zzy", default)
            };
            foreach (var player in new[] { "dhl", "zzy" })
            {
                Check(JsonSerializer.Serialize(original.SnapshotFor(player)) == JsonSerializer.Serialize(resumed.SnapshotFor(player)),
                    $"Resumed snapshot differs for {player}.");
                Check(JsonSerializer.Serialize(original.PromptFor(player) with { PromptId = null })
                    == JsonSerializer.Serialize(resumed.PromptFor(player) with { PromptId = null }),
                    $"Resumed prompt differs for {player} apart from its room-scoped ID.");
            }
            Check(!JsonSerializer.Serialize(resumed.SnapshotFor("zzy")).Contains("P1-UNIT-MIGHTY-FAERIE", StringComparison.Ordinal),
                "Opponent projection exposed the private hand card.");

            var command = new PlayCardCommand("P1-UNIT-MIGHTY-FAERIE", "SFD·125/221", []);
            var continued = await resumed.SubmitAsync("dhl", "resume-continue", command,
                JsonSerializer.SerializeToElement(command, new JsonSerializerOptions(JsonSerializerDefaults.Web)), default);
            Check(continued.Accepted, continued.ErrorMessage ?? "The resumed game rejected its first normal action.");

            await using (var stored = dataSource.CreateCommand("""
                select (select count(*) from snapshots where match_id=@room), (select count(*) from action_prompts where match_id=@room)
                """))
            {
                stored.Parameters.AddWithValue("room", resumedRoom);
                await using var rows = await stored.ExecuteReaderAsync();
                Check(await rows.ReadAsync() && rows.GetInt64(0) == 2 && rows.GetInt64(1) == 2,
                    "The copied starting views stayed beside those of the first new step.");
            }

            var coldRegistry = NewRegistry();
            var cold = await coldRegistry.GetOrCreateAsync(resumedRoom, default);
            Check(cold.HasPassword && cold.CreatedAtUtc == resumed.CreatedAtUtc, "Cold recovery lost the resumed room lock or creation time.");
            Check(JsonSerializer.Serialize(cold.SnapshotFor("dhl")) == JsonSerializer.Serialize(continued.Snapshots["dhl"]),
                "Cold recovery changed the resumed player's current projection.");
            Check(JsonSerializer.Serialize(cold.PromptFor("zzy")) == JsonSerializer.Serialize(continued.Prompts["zzy"]),
                "Cold recovery changed the opponent prompt.");
            var rotated = await cold.ReconnectPlayerAsync("dhl", playerSessions["dhl"].ReconnectToken, default);
            Check(rotated.ReconnectToken != playerSessions["dhl"].ReconnectToken,
                "The participant could not reconnect to the cold-recovered room.");

            var oldHistoryAfter = await ReadHistoryFingerprint(originalRoom);
            Check(oldHistoryAfter == oldHistoryBefore, "Creating a new room changed the original room's event history.");
            await VerifyCleanupAsync(dataSource, store, originalRoom, resumedRoom);
            Check(await store.FindRoomAsync(originalRoom, default) is null,
                "The resumed source room remained in PostgreSQL after removal.");
            Check(await store.FindResumedRoomAsync(originalRoom, default) == resumedRoom,
                "Removing the source room lost its resumed target mapping.");

            var evictionState = baseline with { RoomId = evictionRoom };
            await store.CreateResumeBaselineAsync(evictionState, default);
            var evictionRegistry = NewRegistry();
            var finishedSession = await evictionRegistry.CreateDevelopmentResumeAsync(evictionRoom, evictionState, default);
            var evictionPlayer = await finishedSession.EnsurePlayerAsync("dhl", default);
            await finishedSession.EnsurePlayerAsync("zzy", default);
            const string terminalIntent = "finished-session-eviction-terminal";
            var surrender = new SurrenderCommand();
            var terminal = await finishedSession.SubmitAsync("dhl", terminalIntent, surrender,
                JsonSerializer.SerializeToElement(surrender, new JsonSerializerOptions(JsonSerializerDefaults.Web)), default);
            Check(terminal.Accepted && terminal.State.Status == MatchStatuses.Finished,
                terminal.ErrorMessage ?? "The eviction fixture did not finish.");
            var savedResult = MatchResultRecords.FromFinishedState(terminal.State, DateTimeOffset.UtcNow, terminal.Events);
            await results.RecordFinalMatchResultAsync(savedResult, default);
            var historyBeforeEviction = await ReadHistoryFingerprint(evictionRoom);
            var resultBeforeEviction = await results.GetMatchResultAsync(evictionRoom, default)
                ?? throw new InvalidOperationException("The finished result was not persisted before eviction.");

            // Every read returns a player list of its own, which a comparison of two records takes for a difference.
            async Task<bool> ResultUnchanged() => await results.GetMatchResultAsync(evictionRoom, default) is { } now
                && now.Players.SequenceEqual(resultBeforeEviction.Players)
                && now with { Players = resultBeforeEviction.Players } == resultBeforeEviction;

            Check(await evictionRegistry.EvictExpiredFinishedSessionsAsync(default) == 1,
                "The persisted, offline finished session was not evicted.");
            Check(await evictionRegistry.FindAsync(evictionRoom, default) is null,
                "The evicted finished session remained in the in-memory registry.");
            Check(await ReadHistoryFingerprint(evictionRoom) == historyBeforeEviction,
                "Eviction changed persisted journal history.");
            Check(await ResultUnchanged(),
                "Eviction changed the persisted final result.");

            var recoveredRegistry = NewRegistry();
            var recovered = await recoveredRegistry.GetOrCreateAsync(evictionRoom, default);
            Check(recovered.Status == MatchStatuses.Finished,
                "A finished session could not be loaded from PostgreSQL after eviction.");
            var reconnected = await recovered.ReconnectPlayerAsync("dhl", evictionPlayer.ReconnectToken, default);
            Check(reconnected.ReconnectToken != evictionPlayer.ReconnectToken,
                "A participant could not reconnect to the PostgreSQL-recovered finished session.");
            var retry = await recovered.SubmitAsync("dhl", terminalIntent, surrender,
                JsonSerializer.SerializeToElement(surrender, new JsonSerializerOptions(JsonSerializerDefaults.Web)), default);
            Check(retry.Accepted && retry.ServerTick == terminal.ServerTick && retry.State.Status == MatchStatuses.Finished,
                "A terminal retry after eviction did not return the persisted receipt.");
            await MatchResultRecords.RecordFinishedRetryAsync(results, retry, TimeProvider.System, default);
            Check(await ReadHistoryFingerprint(evictionRoom) == historyBeforeEviction,
                "Reconnect or terminal retry changed the persisted journal history.");
            Check(await ResultUnchanged(),
                "Reconnect or terminal retry changed the persisted final result.");
            await File.WriteAllTextAsync(Path.Combine(output, "receipt.json"), JsonSerializer.Serialize(new
            {
                status = "PASS_DEVELOPMENT_RESUME_MAPPING_SNAPSHOT_PRIVACY_CONTINUATION_COLD_RECOVERY_AND_FINISHED_SESSION_EVICTION",
                originalRoom,
                resumedRoom,
                evictionRoom,
                sourceHistoryFingerprint = oldHistoryAfter,
                sourceHistoryUnchanged = oldHistoryAfter == oldHistoryBefore,
                finishedSessionEvicted = true,
                journalAndResultPreserved = true,
                reconnectAndTerminalRetryRecovered = true,
                promptIdsAreNewRoomScoped = true,
                currentRuleInputs = RuleInputIdentity.Current
            }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));

            IMatchSessionRegistry NewRegistry() => new InMemoryMatchSessionRegistry(engine, journal, recoveries,
                players, MatchSessionOptions.Default, matchResultStore: results, isRoomInUse: _ => false,
                finishedSessionRetention: TimeSpan.Zero);
            async Task Execute(string sql)
            {
                await using var connection = await dataSource.OpenConnectionAsync();
                await using var command = new NpgsqlCommand(sql, connection);
                await command.ExecuteNonQueryAsync();
            }
            async Task<string> ReadHistoryFingerprint(string room)
            {
                await using var connection = await dataSource.OpenConnectionAsync();
                var parts = new List<string>();
                foreach (var table in new[] { "game_events", "command_log", "state_snapshots", "snapshots", "action_prompts" })
                {
                    await using var command = new NpgsqlCommand($"select coalesce(string_agg(to_jsonb(row_value)::text, '' order by id), '') from {table} row_value where match_id=@room", connection);
                    command.Parameters.AddWithValue("room", room);
                    parts.Add((string)(await command.ExecuteScalarAsync() ?? string.Empty));
                }
                return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', parts))));
            }
        }
        finally
        {
            await using var connection = await dataSource.OpenConnectionAsync();
            await using var command = new NpgsqlCommand("delete from matches where match_id = any(@rooms)", connection);
            command.Parameters.AddWithValue("rooms", new[] { originalRoom, resumedRoom, evictionRoom, seriesRoom, betweenRoom });
            await command.ExecuteNonQueryAsync();
        }

        async Task ResumeBetweenGames()
        {
            var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
            var deck = PreconstructedDeckCatalog.Build(catalog, OfficialDeckFormat.ChinaStandard20260724)
                .First(d => OfficialDeckValidator.Validate(d.Decklist, catalog, OfficialDeckFormat.ChinaStandard20260724).IsValid)
                .Decklist;
            InMemoryMatchSessionRegistry Registry() => new(engine, journal, recoveries, players,
                MatchSessionOptions.Default, timeProvider: TimeProvider.System);
            var session = await Registry().GetOrCreateAsync(seriesRoom, MatchSessionOptions.ForConstructedSeries(), default);
            string[] seats = ["alice", "bob"];
            foreach (var p in seats) await session.EnsurePlayerAsync(p, default);
            var step = 0;
            var chooser = session.SnapshotFor("alice").Series!.PlayOrderChooserPlayerId!;
            await Act(chooser, new ChoosePlayOrderCommand(chooser == "alice"));
            foreach (var p in seats) await Act(p, new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
                deck.MainDeck, deck.RuneDeck, deck.Battlefields));
            foreach (var p in seats) await Act(p, new ChooseSeriesBattlefieldCommand(deck.Battlefields[0]));
            foreach (var p in seats) await Act(p, new ReadyCommand());
            foreach (var p in seats) await Act(p, new MulliganCommand([]));
            await Act("bob", new SurrenderCommand());
            await Act("bob", new ChoosePlayOrderCommand(true));
            var clock = session.SnapshotFor("alice").Clock;
            Check(clock is { MatchRunning: false, MatchElapsedMs: > 0, RunningPlayerIds.Count: 0 },
                "Game one should have a stopped clock during sideboarding.");

            var saved = await store.FindUnfinishedAsync(seriesRoom, default);
            Check(saved?.CanResume("alice") == true, "Could not resume the series between games.");
            var moved = ResumedMatchState.In(betweenRoom, saved!.State!)!;
            var resumed = await Registry().CreateDevelopmentResumeAsync(betweenRoom, moved,
                token => store.CreateResumeBaselineAsync(seriesRoom, moved, token), default);
            var cold = await Registry().GetOrCreateAsync(betweenRoom, default);
            foreach (var room in new[] { resumed, cold })
            foreach (var p in seats)
                Check(MatchStateHasher.HashValue(clock) == MatchStateHasher.HashValue(room.SnapshotFor(p).Clock),
                    "The imported room lost the paused game clock.");

            async Task Act(string player, GameCommand command)
            {
                var raw = JsonSerializer.SerializeToElement(command, command.GetType(), JsonSerializerOptions.Web);
                var id = $"series-{++step}";
                var result = command switch
                {
                    SubmitDeckCommand submit => await session.SubmitDeckAsync(player, id, submit, raw, default),
                    ReadyCommand => await session.ReadyAsync(player, id, raw, default),
                    _ => await session.SubmitAsync(player, id, command, raw, default)
                };
                Check(result.Accepted, result.ErrorMessage ?? command.CmdType);
            }
        }

        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    private static async Task VerifyCleanupAsync(NpgsqlDataSource dataSource, PostgresDevelopmentMatchStore store,
        string sourceRoom, string resumedRoom)
    {
        var finishedRoom = RoomIdentifiers.Canonicalize("N-CLEANUP-FINISHED-" + Guid.NewGuid().ToString("N"));
        var resultRoom = RoomIdentifiers.Canonicalize("N-CLEANUP-RESULT-" + Guid.NewGuid().ToString("N"));
        var oldRoom = RoomIdentifiers.Canonicalize("N-CLEANUP-OLD-" + Guid.NewGuid().ToString("N"));
        var currentRoom = RoomIdentifiers.Canonicalize("N-CLEANUP-CURRENT-" + Guid.NewGuid().ToString("N"));
        var fixtureRooms = new[] { finishedRoom, resultRoom, oldRoom, currentRoom };
        var now = DateTimeOffset.UtcNow;
        await using var connection = await dataSource.OpenConnectionAsync();
        try
        {
            const string setupSql = """
                insert into matches (match_id, status, updated_at) values
                    (@finished, 'FINISHED', @stale), (@result, 'IN_PROGRESS', @stale), (@old, 'IN_PROGRESS', @now);
                insert into matches (match_id, status, updated_at, ruleset_version, faq_version)
                    values (@current, 'IN_PROGRESS', @now, @ruleset, @faq);
                insert into match_players (match_id, player_id, seat)
                    values (@finished, 'cleanup-player', 'P1'), (@result, 'cleanup-player', 'P1'),
                           (@old, 'cleanup-player', 'P1'), (@current, 'cleanup-player', 'P1');
                insert into match_results (match_id, winner_player_id, finished_at)
                    values (@result, 'cleanup-player', @stale);
                """;
            await using (var command = new NpgsqlCommand(setupSql, connection))
            {
                command.Parameters.AddWithValue("finished", finishedRoom);
                command.Parameters.AddWithValue("result", resultRoom);
                command.Parameters.AddWithValue("old", oldRoom);
                command.Parameters.AddWithValue("current", currentRoom);
                command.Parameters.AddWithValue("now", now);
                command.Parameters.AddWithValue("stale", now.AddDays(-5));
                command.Parameters.AddWithValue("ruleset", RuleInputIdentity.Current.IdentitySha256);
                command.Parameters.AddWithValue("faq", RuleInputIdentity.Current.AuthoritySha256);
                await command.ExecuteNonQueryAsync();
            }

            var cleanup = await store.ListCleanupCandidatesAsync(now.AddHours(-1), now.AddDays(-3), default);
            var old = cleanup.Single(candidate => candidate.RoomId == oldRoom);
            Check(!old.UsesCurrentRuleInputs && old.ResumeErrorFor("cleanup-player") == "SNAPSHOT_MISSING",
                "An older save without a snapshot was not marked unreadable.");
            Check(cleanup.All(candidate => candidate.RoomId != currentRoom && candidate.RoomId != resultRoom
                && candidate.RoomId != finishedRoom), "Cleanup selected a protected or current room.");
            var listed = await store.ListUnfinishedForPlayerAsync("cleanup-player", default);
            Check(listed.All(candidate => candidate.RoomId != resultRoom && candidate.RoomId != finishedRoom),
                "A protected room appeared in the unfinished list.");
            Check(!await store.DeleteUnfinishedAsync(finishedRoom, null, default), "Cleanup deleted a finished room.");
            Check(!await store.DeleteUnfinishedAsync(resultRoom, null, default), "Cleanup deleted a recorded result.");
            Check(await new PostgresMatchResultStore(dataSource).GetMatchResultAsync(resultRoom, default) is not null,
                "The protected result disappeared.");

            var source = await store.FindRemovalCandidateAsync(sourceRoom, default)
                ?? throw new InvalidOperationException("Resume source was missing before cleanup.");
            Check(await store.FindRoomAsync(sourceRoom.ToLowerInvariant(), default) is null,
                "Development room lookup matched a different room-ID casing.");
            Check(!await store.DeleteUnfinishedAsync(sourceRoom.ToLowerInvariant(), null, default),
                "Development room cleanup deleted a room with a different room-ID casing.");
            Check(await store.FindRoomAsync(sourceRoom, default) is not null,
                "A mismatched-case cleanup removed the canonical development room.");
            Check(!await store.DeleteUnfinishedAsync(sourceRoom, source.UpdatedAt.AddSeconds(-1), default),
                "Cleanup deleted a match updated after candidate selection.");
            Check(await store.DeleteUnfinishedAsync(sourceRoom, source.UpdatedAt, default),
                "Cleanup did not remove the original resumed room.");
            Check(await store.FindRoomAsync(sourceRoom, default) is null, "The deleted room was still visible.");
            Check(await store.FindRoomAsync(resumedRoom, default) is not null, "Cleanup deleted the resumed room.");
            await using var history = new NpgsqlCommand("""
                select exists (select 1 from match_players where match_id = @room)
                    or exists (select 1 from state_snapshots where match_id = @room)
                    or exists (select 1 from command_log where match_id = @room);
                """, connection);
            history.Parameters.AddWithValue("room", sourceRoom);
            Check(await history.ExecuteScalarAsync() is false, "Dependent room rows were left behind.");

            var recovery = new PostgresMatchRecoveryStore(dataSource);
            // Cold recovery checks the canonical closure even when the requested ID has different casing.
            foreach (var id in new[] { sourceRoom, sourceRoom.ToLowerInvariant() })
            {
                try
                {
                    await recovery.LoadAsync(id, default);
                    throw new InvalidOperationException("A cold lookup of a deleted room allowed reuse of its code.");
                }
                catch (MatchSessionException exception) when (exception.Code == ErrorCodes.MatchNotFound) { }
            }
        }
        finally
        {
            await using var cleanup = new NpgsqlCommand("""
                delete from development_removed_rooms where room_id = @source;
                delete from matches where match_id = any(@rooms);
                """, connection);
            cleanup.Parameters.AddWithValue("source", sourceRoom);
            cleanup.Parameters.AddWithValue("rooms", fixtureRooms);
            await cleanup.ExecuteNonQueryAsync();
        }

        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

}
