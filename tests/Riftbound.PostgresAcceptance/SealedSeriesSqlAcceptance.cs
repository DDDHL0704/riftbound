using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;

internal static class SealedSeriesSqlAcceptance
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly string[] HistoryTables = ["command_log", "game_events", "state_snapshots", "snapshots", "action_prompts"];

    public static async Task RunAsync(NpgsqlDataSource source, string output, bool poolReuseOnly = false)
    {
        Check(!Directory.Exists(output), "Fresh sealed SQL output required.");
        Directory.CreateDirectory(output);
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        if (poolReuseOnly)
        {
            await RunPoolReuse();
            return;
        }
        await SeriesHistoryBoundarySqlAcceptance.RunAsync(source, Path.Combine(output, "constructed-series-history"), catalog);
        await Run("OGN", 1);
        await Run("SFD", 3);
        await Run("MIXED-OGN-SFD", 1, [new("OGN", 3), new("SFD", 3)]);
        await RunPoolReuse();
        await TwoPlayerDraftSqlAcceptance.RunAsync(source, output);

        async Task RunPoolReuse()
        {
            var folder = Path.Combine(output, "pool-reuse");
            Directory.CreateDirectory(folder);
            var sourceRoom = RoomIdentifiers.Canonicalize("sealed-pool-source-" + Guid.NewGuid().ToString("N"));
            var newRoom = RoomIdentifiers.Canonicalize("sealed-pool-reuse-" + Guid.NewGuid().ToString("N"));
            var renamedRoom = RoomIdentifiers.Canonicalize("sealed-pool-renamed-" + Guid.NewGuid().ToString("N"));
            var suffix = Guid.NewGuid().ToString("N")[..8];
            string alice = "pool-alice-" + suffix, bob = "pool-bob-" + suffix, carol = "pool-carol-" + suffix, dave = "pool-dave-" + suffix;
            var identities = new PostgresPlayerIdentityStore(source);
            var accounts = new PlayerIdentityService(identities);
            var engine = new CoreRuleEngine();
            var players = new PostgresMatchPlayerStore(source);
            var sourceJournal = new CapturingJournal(new PostgresMatchJournal(source));
            try
            {
                foreach (var player in new[] { alice, bob })
                    Check((await accounts.RegisterAsync(player, "sealed-pool-key-" + suffix, default)).Authenticated, "Could not register " + player);
                var original = new MatchSession(MatchState.Create(sourceRoom) with
                {
                    Seed = 424242,
                    SessionOptions = MatchSessionOptions.ForSealed("OGN")
                }, engine, sourceJournal, players);
                await original.EnsurePlayerAsync(alice, default);
                await original.EnsurePlayerAsync(bob, default);
                var sourceState = sourceJournal.Entries[^1].AuthoritativeState;
                var sourcePools = sourceState.PlayerSealedPools!;
                var decks = sourcePools.ToDictionary(entry => entry.Key, entry =>
                    Deck(entry.Value, catalog, 1, withLegend: false, withChampion: false, useRealBattlefield: false));
                var originalOpening = await Open(original, decks);
                var sourceFingerprint = await HistoryFingerprint(sourceRoom);
                var available = await new PostgresDevelopmentMatchStore(source).FindRoomAsync(sourceRoom, default)
                    ?? throw new InvalidOperationException("Persistent sealed room could not be found for reuse.");
                Check(available.HasParticipant(alice) && available.State?.SessionOptions?.DeckFormat == OfficialDeckFormat.Sealed
                    && available.State.PlayerSealedPools is not null,
                    "Pool reuse source must retain the sealed room participants and authoritative pools.");

                var options = MatchSessionOptions.ForSealed("OGN") with
                {
                    RewindAllowed = true,
                    SealedPoolOverridesByPlayer = available.ReusableSealedPools()
                };
                var newJournal = new CapturingJournal(new PostgresMatchJournal(source));
                var live = new MatchSession(newRoom, engine, newJournal, players, options);
                var seated = await live.EnsurePlayerAsync(alice, default);
                await live.EnsurePlayerAsync(bob, default);
                var newPools = newJournal.Entries[^1].AuthoritativeState.PlayerSealedPools!;
                foreach (var player in new[] { alice, bob })
                    Check(MatchStateHasher.HashValue(sourcePools[player]) == MatchStateHasher.HashValue(newPools[player]),
                        $"New room changed {player}'s original sealed pool.");
                Check(sourceJournal.Entries[0].OpeningSeed != newJournal.Entries[0].OpeningSeed,
                    "Pool reuse must keep the new room's opening seed, shuffle and play order independent.");
                var newOpening = await Open(live, decks);
                Check(decks.Keys.Any(player => !OpeningOrder(originalOpening, player).SequenceEqual(OpeningOrder(newOpening, player))),
                    "Opening deck order must be shuffled independently of the reused pools.");
                Check(await HistoryFingerprint(sourceRoom) == sourceFingerprint,
                    "Pool reuse changed the original room's persisted event history.");

                var recovery = new PostgresMatchRecoveryStore(source);
                var frame = await recovery.LoadAsync(newRoom, default)
                    ?? throw new InvalidOperationException("New room did not persist a recovery frame.");
                Check(frame.IsConsistent, string.Join("; ", frame.ValidationErrors));
                Check((await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, engine, default)).Count == 0,
                    "The new room action log did not replay from the copied sealed pools.");
                var cold = MatchSession.Restore(frame, engine, NoopMatchJournal.Instance, players);
                await cold.ReconnectPlayerAsync(alice, seated.ReconnectToken, default);
                foreach (var player in new[] { alice, bob })
                {
                    Check(JsonSerializer.Serialize(cold.SnapshotFor(player).SealedPool, Json)
                        == JsonSerializer.Serialize(live.SnapshotFor(player).SealedPool, Json),
                        $"Cold recovery changed {player}'s reused pool.");
                    var liveHistory = await live.ReadEventHistoryAsync(player, 0, 100, default);
                    var coldHistory = await cold.ReadEventHistoryAsync(player, 0, 100, default);
                    Check(liveHistory.Batches.Count > 0
                        && JsonSerializer.Serialize(liveHistory, Json) == JsonSerializer.Serialize(coldHistory, Json),
                        $"Cold recovery changed {player}'s event history.");
                }
                await RunAfterRename(original, live);
                await File.WriteAllTextAsync(Path.Combine(folder, "receipt.json"), JsonSerializer.Serialize(new
                {
                    status = "PASSED_SEALED_POOL_REUSE_AND_COLD_RECOVERY",
                    sourceRoom,
                    newRoom,
                    sourceHistoryFingerprint = sourceFingerprint,
                    sourceHistoryUnchanged = true,
                    newOpeningSeed = newJournal.Entries[0].OpeningSeed,
                    sourceOpeningSeed = sourceJournal.Entries[0].OpeningSeed,
                    actualRuleInputs = RuleInputIdentity.Current
                }, Json));
            }
            finally
            {
                await using var connection = await source.OpenConnectionAsync();
                await using var command = new NpgsqlCommand("delete from matches where match_id = any(@rooms)", connection);
                command.Parameters.AddWithValue("rooms", new[] { sourceRoom, newRoom, renamedRoom });
                await command.ExecuteNonQueryAsync();
                await using var people = new NpgsqlCommand("delete from player_identity where handle = any(@handles)", connection);
                people.Parameters.AddWithValue("handles", new[] { alice, bob, carol, dave });
                await people.ExecuteNonQueryAsync();
            }

            // alice changes the account name twice and bob only the shown one. Both still get their own pool,
            // under today's names, and the room they come from keeps the names it was played with.
            async Task RunAfterRename(MatchSession original, MatchSession live)
            {
                foreach (var session in new[] { original, live })
                    Check((await session.SubmitAsync(bob, "resign", new SurrenderCommand(), Raw(new SurrenderCommand()), default)).Accepted,
                        "A rename needs both rooms finished.");
                var played = original.SnapshotFor(alice).SealedPool;
                Check(await identities.RenameAsync(alice, carol, default) == PlayerIdentityStatus.Verified
                    && await identities.RenameAsync(carol, dave, default) == PlayerIdentityStatus.Verified, "Could not rename twice.");
                Check(await identities.SetDisplayNameAsync(bob, PlayerKeyHasher.Hash("sealed-pool-key-" + suffix), "池友" + suffix, default)
                    == PlayerIdentityStatus.Verified, "Could not change the display name.");
                var history = await HistoryFingerprint(sourceRoom);
                var stored = await new PostgresDevelopmentMatchStore(source).FindRoomAsync(sourceRoom, default);
                Check(stored is not null && stored.HasParticipant(dave) && !stored.HasParticipant(alice), "The renamed player lost the seat.");
                var pools = stored!.ReusableSealedPools()
                    ?? throw new InvalidOperationException("A rename lost the reusable pools.");
                var journal = new CapturingJournal(new PostgresMatchJournal(source));
                var again = new MatchSession(renamedRoom, engine, journal, players,
                    MatchSessionOptions.ForSealed("OGN") with { SealedPoolOverridesByPlayer = pools });
                await again.EnsurePlayerAsync(bob, default);
                await again.EnsurePlayerAsync(dave, default);
                Check(JsonSerializer.Serialize(again.SnapshotFor(dave).SealedPool, Json) == JsonSerializer.Serialize(played, Json)
                    && JsonSerializer.Serialize(again.SnapshotFor(bob).SealedPool, Json)
                        == JsonSerializer.Serialize(original.SnapshotFor(bob).SealedPool, Json), "A rename changed who owns which pool.");
                var recovered = await new PostgresMatchRecoveryStore(source).LoadAsync(renamedRoom, default);
                Check(recovered is { IsConsistent: true }
                    && (await MatchActionLogReplayer.ValidateRecoveryFrameAsync(recovered, engine, default)).Count == 0,
                    "The room opened after the rename does not recover.");
                Check(await HistoryFingerprint(sourceRoom) == history, "Reuse after a rename changed the original room.");
            }

            async Task<MatchState> Open(MatchSession session, IReadOnlyDictionary<string, OfficialDecklist> decks)
            {
                var chooser = session.SnapshotFor(alice).Series!.PlayOrderChooserPlayerId!;
                var order = new ChoosePlayOrderCommand(true);
                Check((await session.SubmitAsync(chooser, "choose", order, Raw(order), default)).Accepted,
                    "The opening order choice was rejected.");
                foreach (var (player, deck) in decks)
                {
                    var submission = new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
                        deck.MainDeck, deck.RuneDeck, deck.Battlefields);
                    var result = await session.SubmitDeckAsync(player, "deck", submission, Raw(submission), default);
                    Check(result.Accepted, result.ErrorMessage ?? "The original pool deck was rejected.");
                }
                var ready = new ReadyCommand();
                Check((await session.ReadyAsync(alice, "ready", Raw(ready), default)).Accepted, "Alice could not ready.");
                var started = await session.ReadyAsync(bob, "ready", Raw(ready), default);
                Check(started.Accepted && started.State.Phase == MatchPhases.Mulligan, "The reused deck game did not start.");
                return started.State;
            }

            async Task<string> HistoryFingerprint(string room)
            {
                await using var connection = await source.OpenConnectionAsync();
                var rows = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var table in HistoryTables)
                {
                    await using var command = new NpgsqlCommand(
                        $"select coalesce(string_agg(to_jsonb(row_value)::text, '' order by id), '') from {table} row_value where match_id=@room",
                        connection);
                    command.Parameters.AddWithValue("room", room);
                    rows[table] = (string)(await command.ExecuteScalarAsync() ?? string.Empty);
                }
                return MatchStateHasher.HashValue(rows);
            }

            static IEnumerable<string> OpeningOrder(MatchState state, string player)
            {
                var zones = state.PlayerZones[player];
                return zones.Hand.Concat(zones.MainDeck).Select(id => state.CardObjects[id].CardNo!);
            }

            static JsonElement Raw(GameCommand command) => JsonSerializer.SerializeToElement(command, command.GetType(), Json);

        }

        async Task Run(string name, int bestOf, IReadOnlyList<SealedPackChoiceDto>? packs = null)
        {
            var setCode = packs is null ? name : null;
            var roomOptions = packs is null ? MatchSessionOptions.ForSealed(setCode!, bestOf)
                : MatchSessionOptions.ForSealed(packs, bestOf) with { AllowSpectators = false };
            var expectedPackSetCodes = packs is null
                ? Enumerable.Repeat(setCode!, SealedPackGenerator.PacksPerPlayer).ToArray()
                : packs.SelectMany(choice => Enumerable.Repeat(choice.SetCode, choice.Count)).ToArray();
            var folder = Path.Combine(output, $"{name}-best-of-{bestOf}");
            Directory.CreateDirectory(folder);
            var room = RoomIdentifiers.Canonicalize("sealed-series-sql-" + Guid.NewGuid().ToString("N"));
            var engine = new CoreRuleEngine();
            var journal = new CapturingJournal(new PostgresMatchJournal(source));
            var players = new PostgresMatchPlayerStore(source);
            var recovery = new PostgresMatchRecoveryStore(source);
            var results = new PostgresMatchResultStore(source);
            var replayReader = new MatchReplayReader(NullLogger<MatchReplayReader>.Instance, source);
            var adjudications = new MatchTournamentAdjudicationService(results);
            IMatchSession session = new MatchSession(MatchState.Create(room) with
            {
                Seed = 424242, SessionOptions = roomOptions
            }, engine, journal, players);
            var tokens = new Dictionary<string, string>(StringComparer.Ordinal);
            var coldCount = 0;
            var nextInput = 0;
            string? originalPools = null;
            var gameReplays = new List<object>();
            MatchState State() => journal.Entries[^1].AuthoritativeState;

            tokens["alice"] = (await session.EnsurePlayerAsync("alice", default)).ReconnectToken;
            var firstPool = MatchStateHasher.HashValue(session.SnapshotFor("alice").SealedPool);
            await Cold("first-seat");
            tokens["bob"] = (await session.EnsurePlayerAsync("bob", default)).ReconnectToken;
            Check(firstPool == MatchStateHasher.HashValue(session.SnapshotFor("alice").SealedPool), "Second seat changed the first player's pool.");
            originalPools = MatchStateHasher.HashValue(State().PlayerSealedPools);
            await Cold("both-seats-before-order");
            Check((await replayReader.DirectoryAsync(room, "alice", default)).ErrorCode == "REPLAY_NOT_FINISHED",
                "An active room opened as a finished replay.");

            var losers = bestOf == 1 ? new[] { "bob" } : new[] { "bob", "alice", "bob" };
            for (var game = 1; game <= losers.Length; game++)
            {
                var series = session.SnapshotFor("alice").Series!;
                var chooser = series.PlayOrderChooserPlayerId!;
                Check(game == 1 || chooser == losers[game - 2], "The previous loser must choose the next play order.");
                await Act(chooser, new ChoosePlayOrderCommand(game % 2 == 1));
                foreach (var player in new[] { "alice", "bob" })
                {
                    var deck = Deck(State().PlayerSealedPools![player], catalog, bestOf,
                        withLegend: game > 1, withChampion: game == 3, useRealBattlefield: game == 1);
                    await Act(player, new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck, deck.RuneDeck, deck.Battlefields));
                    await Cold($"game-{game}-{player}-secret-submission");
                    Check(State().SealedBattlefieldHistory?.Count == game - 1 || game == 1 && State().SealedBattlefieldHistory is null,
                        "A private submission consumed or revealed a battlefield before both players were ready.");
                }
                await Act("alice", new ReadyCommand());
                await Cold($"game-{game}-one-ready");
                await Act("bob", new ReadyCommand());
                Check(State().Phase == MatchPhases.Mulligan && State().SealedBattlefieldHistory!.Count == game,
                    "Both ready inputs must reveal exactly one battlefield per player and enter core 110.");
                await Cold($"game-{game}-battlefield-reveal");
                var first = State().ActivePlayerId;
                var second = State().OpeningSecondActionPlayerId!;
                await Act(first, new MulliganCommand([]));
                await Act(second, new MulliganCommand([]));
                await Cold($"game-{game}-playing");

                if (game < losers.Length)
                {
                    await Act(losers[game - 1], new SurrenderCommand());
                    Check(await results.GetMatchResultAsync(room, default) is null, "An unfinished series wrote public match history.");
                    await VerifyGame(game);
                    await Cold($"game-{game}-intergame-wait");
                    continue;
                }

                // Fail the actual result INSERT inside the last command's transaction. Nothing of that command
                // may stay: the match goes on, and the same command ends it once the result can be written.
                var finalId = "final-result-original-input";
                string[] allTables = ["matches", "match_players", .. HistoryTables, "match_results", "match_result_players"];
                var beforeFinal = await Rows(allTables);
                var constraint = "qa_sealed_result_" + Guid.NewGuid().ToString("N");
                await Execute($"alter table match_results add constraint {constraint} check (match_id <> '{room}') not valid");
                var failed = false;
                try
                {
                    try { await Finish(finalId); }
                    catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.CheckViolation) { failed = true; }
                }
                finally { await Execute($"alter table match_results drop constraint {constraint}"); }
                var failedRows = await Rows(allTables);
                await Save("original-nine-tables-after-result-rollback.json.gz", failedRows);
                Check(failed && MatchStateHasher.HashValue(beforeFinal) == MatchStateHasher.HashValue(failedRows),
                    "A result that could not be written left part of the last command in the database.");
                Check(session.Status == MatchStatuses.InProgress && State().Status == MatchStatuses.InProgress,
                    "A result that could not be written ended the match in memory.");
                Check((await replayReader.DirectoryAsync(room, "alice", default)).ErrorCode == "REPLAY_NOT_FINISHED",
                    "A failed last command published a replay.");

                var finish = await Finish(finalId);
                Check(finish.Events.Count > 0 && session.Status == MatchStatuses.Finished && State().Status == MatchStatuses.Finished,
                    "The same last command did not end the match once its result could be written.");
                await VerifyGame(game);
                await Cold("final-state-with-its-result");
                var history = await Rows(HistoryTables);
                var retries = await Task.WhenAll(Finish(finalId), Finish(finalId));
                Check(retries.All(retried => retried.Accepted && retried.Events.Count == 0),
                    "Concurrent cold retries must return the restored receipt without another ending.");
                Check(MatchStateHasher.HashValue(history) == MatchStateHasher.HashValue(await Rows(HistoryTables)),
                    "Repeating the last command rewrote original authoritative history.");
                var recorded = await results.GetMatchResultAsync(room, default) ?? throw new InvalidOperationException("Final public result missing after the last command.");
                await VerifyReplay(replayReader, room, bestOf, losers);
                Check(recorded.BestOf == bestOf && recorded.WinnerPlayerId == "alice"
                    && recorded.Players.Single(p => p.PlayerId == "alice").Score == (bestOf == 1 ? 1 : 2)
                    && recorded.Players.Single(p => p.PlayerId == "bob").Score == (bestOf == 1 ? 0 : 1), "Public result contains core points instead of series wins.");
                var beforeDuplicate = await Rows(["matches", "match_results", "match_result_players"]);
                await Task.WhenAll(Enumerable.Range(1, 8).Select(index => new PostgresMatchResultStore(source)
                    .RecordFinalMatchResultAsync(recorded with { FinishedAtUtc = recorded.FinishedAtUtc.AddSeconds(index) }, default).AsTask()));
                var conflicting = false;
                try
                {
                    await new PostgresMatchResultStore(source).RecordFinalMatchResultAsync(recorded with
                    {
                        Players = recorded.Players.Select(player => player with { Score = player.Score + 1 }).ToArray()
                    }, default);
                }
                catch (MatchSessionException error) when (error.Code == ErrorCodes.RecoveryInconsistent) { conflicting = true; }
                Check(conflicting, "A conflicting final score must be rejected without overwriting the original SQL result.");
                await Finish(finalId);
                Check(MatchStateHasher.HashValue(beforeDuplicate) == MatchStateHasher.HashValue(await Rows(["matches", "match_results", "match_result_players"])),
                    "Duplicate result retry changed the original result or finish time.");
                var recent = (await results.ListMatchResultsForPlayerAsync("alice", 100, default)).Single(r => r.RoomId == room);
                Check(recent.BestOf == bestOf && recent.Players.SequenceEqual(recorded.Players),
                    "Public match history must preserve the series format and both scores.");
                var ownHistory = new PlayerHistoryQuery("alice", 50, null, null, null, true);
                var again = (await results.ReadHistoryAsync(ownHistory, default)).Items.Single(row => row.Result.RoomId == room).Result.Settings;
                Check(again is not null && PublicMatchCreation.InvitedRoom(again) == MatchSessionOptions.ForSealed(setCode, packs, bestOf, false) with
                    { AllowSpectators = roomOptions.EffectiveAllowSpectators },
                    "The player's own history must carry the settings that open the same table again.");
                await Cold("completed-result");
                await Save("original-nine-tables-final.json.gz", await Rows(["matches", "match_players", .. HistoryTables, "match_results", "match_result_players"]));
                await Save("receipt.json.gz", new
                {
                    status = "PASSED_REAL_SEALED_SQL_SERIES_RECOVERY_AND_ATOMIC_FINAL_RESULT", room, setCode, packs, bestOf,
                    originalPools, coldRecoveries = coldCount, gameReplays, commands = journal.Entries.Count, tick = State().Tick,
                    actualRuleInputs = RuleInputIdentity.Current, result = recorded,
                    realResultCheckViolation = failed, lastCommandRolledBack = true, concurrentFinalAdmission = true,
                    completeScoringGameCoverage = false
                });

                async Task<ResolutionResult> Finish(string id) => bestOf == 3
                    ? await adjudications.ApplyGameLossAsync((IMatchTournamentAdjudicator)session, id, new(game, losers[game - 1]), default)
                    : await Act(losers[game - 1], new SurrenderCommand(), id);
            }

            async Task<ResolutionResult> Act(string player, GameCommand command, string? intentId = null)
            {
                var id = intentId ?? "sealed-sql-input-" + ++nextInput;
                var raw = JsonSerializer.SerializeToElement(command, command.GetType(), Json);
                var result = command switch
                {
                    SubmitDeckCommand deck => await session.SubmitDeckAsync(player, id, deck, raw, default),
                    ReadyCommand => await session.ReadyAsync(player, id, raw, default),
                    _ => await session.SubmitAsync(player, id, command, raw, default)
                };
                Check(result.Accepted, result.ErrorMessage ?? "Sealed SQL input was rejected.");
                await MatchResultRecords.RecordFinishedSeriesAsync(results, result, default);
                return result;
            }

            async Task VerifyGame(int number)
            {
                var frame = await Load();
                Check(frame.AuthoritativeState!.LastCompletedSeriesGame?.GameNumber == number, "The SQL frame lost the original completed core game.");
                var replay = await MatchActionLogReplayer.VerifyFinalStateAsync(frame.ReplayInitialState!, frame.Commands,
                    frame.AuthoritativeState, engine, default, frame.Events);
                Check(replay.IsMatch, string.Join("; ", replay.Errors));
                var receipt = new { gameNumber = number, replay.ReplayedStateHash, replay.ExpectedStateHash,
                    coreHash = MatchStateHasher.Hash(frame.AuthoritativeState.LastCompletedSeriesGame!.State) };
                gameReplays.Add(receipt);
                await Save($"game-{number}-original-terminal-replay.json.gz", new { receipt, frame });
            }

            async Task Cold(string label)
            {
                var frame = await Load();
                var history = await Rows(HistoryTables);
                await Save($"cold-{++coldCount:D2}-{label}-original-frame.json.gz", frame);
                session = await new InMemoryMatchSessionRegistry(engine, journal, recovery, players).GetOrCreateAsync(room, default);
                Check(session.AllowSpectators == roomOptions.EffectiveAllowSpectators, "Cold recovery changed the spectator setting.");
                foreach (var player in tokens.Keys.ToArray())
                {
                    tokens[player] = (await session.ReconnectPlayerAsync(player, tokens[player], default)).ReconnectToken;
                    var savedView = frame.PlayerViews[player];
                    var checkpoint = $"room '{room}' at '{label}', tick {frame.CurrentTick}, event {frame.LastEventSequence}, for '{player}'";
                    Check(MatchStateHasher.HashValue(session.SnapshotFor(player)) == MatchStateHasher.HashValue(savedView.Snapshot),
                        $"Cold private snapshot differs in {checkpoint}.");
                    // Stored metadata is already camel-case JSON. Apply the same policy to live prompt DTOs.
                    var savedPrompt = JsonSerializer.SerializeToNode(savedView.Prompt, Json);
                    var coldPrompt = JsonSerializer.SerializeToNode(session.PromptFor(player), Json);
                    Check(JsonNode.DeepEquals(savedPrompt, coldPrompt), $"Cold private prompt differs in {checkpoint}.");
                }
                Check(MatchStateHasher.HashValue(history) == MatchStateHasher.HashValue(await Rows(HistoryTables)), "Cold recovery rewrote original history tables.");
            }

            async Task<MatchRecoveryFrame> Load()
            {
                var frame = await recovery.LoadAsync(room, default) ?? throw new InvalidOperationException("Sealed SQL recovery frame missing.");
                Check(frame.IsConsistent, string.Join("; ", frame.ValidationErrors));
                Check(frame.OpeningSeed == 424242 && frame.ReplayInitialState!.Seats.Count == 0
                    && frame.ReplayInitialState.PlayerSealedPools is null && frame.ReplayInitialState.SessionOptions == roomOptions,
                    "Original empty-room replay input, private seed or room options changed.");
                Check(originalPools is null || originalPools == MatchStateHasher.HashValue(frame.AuthoritativeState!.PlayerSealedPools), "SQL recovery changed a sealed pool.");
                foreach (var (player, view) in frame.PlayerViews)
                {
                    Check(MatchStateHasher.HashValue(view.Snapshot.SealedPool) == MatchStateHasher.HashValue(SealedRoomPools.ViewFor(frame.AuthoritativeState!, player)),
                        "A private SQL view contains another player's pool.");
                    var pool = view.Snapshot.SealedPool;
                    Check(pool is not null && pool.SetCode == (setCode ?? string.Empty)
                        && pool.Packs.Select(pack => pack.SetCode).SequenceEqual(expectedPackSetCodes)
                        && pool.Packs.All(pack => pack.Cards.All(card =>
                            card.CardNo.StartsWith(pack.SetCode + "·", StringComparison.Ordinal)))
                        && MatchStateHasher.HashValue(view.Snapshot.SealedPacks) == MatchStateHasher.HashValue(roomOptions.SealedPacks),
                        "SQL cold recovery changed the ordered mixed-pack contract or pack series.");
                }
                Check(frame.SpectatorReplayFrame!.SpectatorSnapshot.SealedPool is null, "SQL spectator replay exposed a private pool.");
                return frame;
            }

            async Task<Dictionary<string, string[]>> Rows(IEnumerable<string> tables)
            {
                var value = new Dictionary<string, string[]>(StringComparer.Ordinal);
                await using var connection = await source.OpenConnectionAsync();
                await using var transaction = await connection.BeginTransactionAsync();
                await new NpgsqlCommand("set transaction read only", connection, transaction).ExecuteNonQueryAsync();
                foreach (var table in tables)
                {
                    var rows = new List<string>();
                    await using var query = new NpgsqlCommand($"select row_to_json(t)::text from {table} t where match_id=@room order by row_to_json(t)::text", connection, transaction);
                    query.Parameters.AddWithValue("room", room);
                    await using var reader = await query.ExecuteReaderAsync();
                    while (await reader.ReadAsync()) rows.Add(reader.GetString(0));
                    value.Add(table, rows.ToArray());
                }
                await transaction.CommitAsync();
                return value;
            }

            async Task Execute(string sql)
            {
                await using var connection = await source.OpenConnectionAsync();
                await new NpgsqlCommand(sql, connection).ExecuteNonQueryAsync();
            }

            async Task Save(string name, object value)
            {
                await using var file = new FileStream(Path.Combine(folder, name), FileMode.CreateNew);
                await using var gzip = new GZipStream(file, CompressionLevel.SmallestSize);
                await JsonSerializer.SerializeAsync(gzip, value, value.GetType(), Json);
            }
        }
    }

    private static async Task VerifyReplay(MatchReplayReader reader, string room, int bestOf, string[] losers)
    {
        var result = await reader.DirectoryAsync(room, "alice", default);
        var directory = result.Value ?? throw new InvalidOperationException($"Missing replay directory: {result.ErrorCode}");
        Check(directory.BestOf == bestOf && directory.Format == MatchFormats.Sealed && directory.Games.Count == losers.Length
            && directory.SelfSeat == directory.Players.Single(p => p.PlayerId == "alice").Seat, "Wrong replay directory.");
        foreach (var game in directory.Games)
        {
            var number = game.GameNumber;
            Check(game.FrameCount == 4 && game.StartKind == "opening"
                && game.WinnerSeat == directory.Players.Single(p => p.PlayerId != losers[number - 1]).Seat,
                "Expected opening, both mulligans and the game result.");
            var first = await Page("alice", 0, 1);
            Check(first.NextFrom == 1 && first.Frames.Single().Index == 0, "First replay step skipped a frame.");
            var other = await Page("bob", 0, 1);
            var overlap = await Page("alice", 0, 2);
            Check(overlap.NextFrom == 2 && overlap.Frames.Select(f => f.Index).SequenceEqual([0, 1])
                && JsonElement.DeepEquals(first.Frames[0].Frame, overlap.Frames[0].Frame),
                "A mixed cache hit changed the first player's view or lost the second frame.");
            foreach (var (page, viewer) in new[] { (overlap, "alice"), (other, "bob") })
            {
                var table = Board(page).Snapshot!.Table;
                Check(page.View == "self" && table.ViewerPlayerId == viewer
                    && table.Players.Single(p => p.PlayerId == viewer).Zones.Hand.Count > 0
                    && table.Players.Single(p => p.PlayerId != viewer).Zones.Hand.Count == 0,
                    "Replay hands did not follow the authorized seat.");
            }
            var end = await Page("bob", game.FrameCount - 1, 8);
            Check(end.NextFrom is null && end.Frames.Single().Index == game.FrameCount - 1
                && Board(end).Phase == (number == losers.Length ? "matchEnded" : "gameEnded"),
                "Replay selected a different game's terminal snapshot.");

            async Task<ReplayPage> Page(string player, int from, int limit)
            {
                var page = await reader.PageAsync(room, player, directory.ReplayId, number, from, limit);
                return page.Value ?? throw new InvalidOperationException($"Missing replay game {number}, frame {from}: {page.ErrorCode}");
            }
        }

        static ViewingFrameDto Board(ReplayPage page) => page.Frames[0].Frame.Deserialize<ViewingFrameDto>(Json)!;
    }

    private static OfficialDecklist Deck(SealedPoolGeneration pool, OfficialCardCatalog catalog, int bestOf,
        bool withLegend, bool withChampion, bool useRealBattlefield)
    {
        var cards = catalog.Cards.ToDictionary(card => card.CardNo, StringComparer.Ordinal);
        var owned = pool.Pool.Keys.Select(no => cards[no]).OrderBy(card => card.CardNo, StringComparer.Ordinal).ToArray();
        var traits = new[] { RuneTrait.Red, RuneTrait.Green, RuneTrait.Blue, RuneTrait.Orange, RuneTrait.Purple, RuneTrait.Yellow };
        for (var a = 0; a < traits.Length; a++)
        for (var b = a + 1; b < traits.Length; b++)
        for (var c = b + 1; c < traits.Length; c++)
        {
            var allowed = new[] { traits[a], traits[b], traits[c] };
            bool Fits(OfficialCard card) => card.CardColorList.Select(RuneTrait.Normalize).All(trait => trait == "colorless" || allowed.Contains(trait));
            var legend = withLegend ? owned.FirstOrDefault(card => card.CardCategoryName == "传奇" && Fits(card)) : null;
            var champion = withChampion ? owned.FirstOrDefault(card => card.CardCategoryName == "英雄单位" && Fits(card)) : null;
            if (withLegend && legend is null || withChampion && champion is null) continue;
            var main = owned.Where(card => Fits(card) && card.CardCategoryName is "单位" or "英雄单位" or "法术" or "专属法术" or "装备")
                .SelectMany(card => Enumerable.Repeat(card.CardNo, pool.Pool[card.CardNo])).ToList();
            if (main.Count < 25) continue;
            if (champion is not null) { main.Remove(champion.CardNo); main.Insert(0, champion.CardNo); }
            var rune = catalog.Cards.First(card => SealedDeckRules.IsBasicRune(card) && Fits(card));
            var count = bestOf == 3 ? 1 : 3;
            var field = useRealBattlefield ? owned.FirstOrDefault(card => card.CardCategoryName == "战场" && Fits(card))?.CardNo : null;
            var battlefields = Enumerable.Repeat(SealedDeckRules.BlankBattlefieldCardNo, count).ToArray();
            if (field is not null) battlefields[0] = field;
            var deck = new OfficialDecklist(legend?.CardNo ?? "", champion?.CardNo ?? "", main.Take(25).ToArray(), Enumerable.Repeat(rune.CardNo, 12).ToArray(), battlefields);
            Check(OfficialDeckValidator.Validate(deck, catalog, OfficialDeckFormat.Sealed, new(pool.Pool, bestOf)).IsValid,
                "SQL fixture must submit an unmodified pool's legal 25-card configuration.");
            return deck;
        }
        throw new InvalidOperationException("The actual server-generated six packs must support this fixture's legal role configuration.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class CapturingJournal(IMatchRoomSeatJournal inner) : IMatchRoomSeatJournal
    {
        public List<MatchJournalEntry> Entries { get; } = [];
        public async ValueTask RecordAsync(MatchJournalEntry entry, CancellationToken cancellationToken)
        {
            await inner.RecordAsync(entry, cancellationToken);
            Entries.Add(entry);
        }
        public async ValueTask RecordRoomSeatAsync(MatchJournalEntry entry, string reconnectTokenHash, CancellationToken cancellationToken)
        {
            await inner.RecordRoomSeatAsync(entry, reconnectTokenHash, cancellationToken);
            Entries.Add(entry);
        }
    }
}
