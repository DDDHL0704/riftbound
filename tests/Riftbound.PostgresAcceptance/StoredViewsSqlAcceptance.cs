using System.Text.Json;
using Npgsql;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;

/// <summary>
/// One real two-player room from its first seat to the end: every step leaves one snapshot and one prompt per seat,
/// recovery after a long game, a rewind and a rename reads them back, and the result commits with the last command.
/// </summary>
internal static class StoredViewsSqlAcceptance
{
    public static async Task RunAsync(NpgsqlDataSource source, string output)
    {
        Directory.CreateDirectory(output);
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var room = "SQL-STORED-VIEWS-" + suffix.ToUpperInvariant();
        var constraint = "qa_stored_views_" + suffix;
        string alice = "views-alice-" + suffix, bob = "views-bob-" + suffix, renamed = "views-carol-" + suffix;
        var results = new PostgresMatchResultStore(source);
        var recovery = new PostgresMatchRecoveryStore(source);
        var identities = new PostgresPlayerIdentityStore(source);
        var engine = new CoreRuleEngine();
        var steps = 0;
        try
        {
            var accounts = new PlayerIdentityService(identities);
            foreach (var player in new[] { alice, bob })
                Check((await accounts.RegisterAsync(player, "stored-views-key-" + suffix, default)).Authenticated, "Could not register " + player);
            var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
            var deck = PreconstructedDeckCatalog.Build(catalog, OfficialDeckFormat.ChinaStandard20260724)
                .Single(item => item.Id == "lillia-lowcurve").Decklist;
            var live = await Registry().GetOrCreatePlayerRoomAsync(room, default);
            foreach (var player in new[] { alice, bob }) await live.EnsurePlayerAsync(player, default);
            foreach (var player in new[] { alice, bob })
                Check((await live.SubmitDeckAsync(player, "deck", new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
                    deck.MainDeck, deck.RuneDeck, deck.Battlefields), null, default)).Accepted, "The deck was rejected.");
            foreach (var player in new[] { alice, bob })
                Check((await live.ReadyAsync(player, "ready", null, default)).Accepted, "Readiness was rejected.");
            var first = live.SnapshotFor(alice).ActivePlayerId!;
            await Act(first, new MulliganCommand([]));
            await Act(first == alice ? bob : alice, new MulliganCommand([]));
            await StoredOnce();
            Check(await Scalar("""
                select count(*) from action_prompts where match_id=@room and payload->>'rebuildDisplay'='true'
                    and payload ? 'candidates' and payload ? 'promptId' and payload ? 'snapshotTick'
                    and not (payload ?| array['view','contract','objectContexts','inspection','serverFlow'])
                """) == 2, "Both seats must keep the original validation inputs without storing display projections.");

            // A long game: both players only end their turns, so the store sees nothing but real accepted steps.
            for (var turn = 0; turn < 20; turn++) await PassTurn();
            var played = await Cold("after twenty turns");
            Check(await Scalar("select count(distinct (state_tick, last_event_sequence)) from state_snapshots where match_id=@room") > 20,
                "Every authoritative step must stay for replays.");

            // A room from before this rule holds one row per step. Recovery reads the last one, and only that one.
            foreach (var (table, tick) in new[] { ("snapshots", "snapshot_tick"), ("action_prompts", "prompt_tick") })
                await Execute($$"""
                    insert into {{table}} (match_id, player_id, {{tick}}, last_event_sequence, ruleset_version, faq_version, rule_inputs, payload)
                    select match_id, player_id, {{tick}} - back, last_event_sequence - back, ruleset_version, faq_version, rule_inputs, '"earlier step"'
                    from {{table}}, generate_series(1, 5) back where match_id=@room
                    """);
            Check(MatchStateHasher.HashValue(played.PlayerViews) == MatchStateHasher.HashValue((await Load()).PlayerViews),
                "Earlier rows changed the recovered views.");
            await Cold("with the rows of an older version");
            await PassTurn();
            await StoredOnce();

            // The step count drops for the players after a rewind, never in the store.
            var beforeRewind = await Load();
            var target = live.ReadRewindTargets(alice).Targets[^4].Step;
            var asked = await Act(alice, new RequestRewindCommand(target));
            await Cold("with a rewind being asked for");
            var rewound = await Act(bob, new AcceptRewindCommand(asked.Snapshots[bob].RewindRequest!.RequestStep));
            Check(rewound.State.TurnNumber < beforeRewind.AuthoritativeState!.TurnNumber && rewound.ServerTick > beforeRewind.CurrentTick,
                "The rewind did not go back to an earlier turn on a later step.");
            await StoredOnce();
            await Cold("after the rewind");
            await PassTurn();
            await Cold("one turn after the rewind");

            // The result is part of the last command: when it cannot be written, the game is not over either.
            var open = await Load();
            await Execute($"alter table match_results add constraint {constraint} check (match_id <> '{room}') not valid");
            try
            {
                await live.SubmitAsync(bob, "resign", new SurrenderCommand(), null, default);
                throw new InvalidOperationException("The match ended without its result.");
            }
            catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.CheckViolation) { }
            finally { await Execute($"alter table match_results drop constraint {constraint}"); }
            var stillOpen = await Load();
            Check(stillOpen.Commands.Count == open.Commands.Count && stillOpen.AuthoritativeState!.Status == MatchStatuses.InProgress
                && live.Status == MatchStatuses.InProgress && await Status() == MatchStatuses.InProgress,
                "A failed result left half of the last command behind.");
            await StoredOnce();

            var finish = await live.SubmitAsync(bob, "resign", new SurrenderCommand(), null, default);
            Check(finish.Accepted && finish.State.Status == MatchStatuses.Finished, finish.ErrorMessage ?? "The match did not end.");
            // No hub took part, so this row can only come from the journal.
            var result = await Result();
            Check(result is { Mode: MatchModes.Friend, Voided: false } && result.WinnerPlayerId == alice
                && result.Players.Select(player => (player.PlayerId, player.Won)).ToHashSet().SetEquals([(alice, true), (bob, false)]),
                "The friend room's result was not written with its last command.");
            var afterEnd = await live.SubmitAsync(alice, "too-late", new RequestRewindCommand(target), null, default);
            Check(!afterEnd.Accepted, "A finished match must not be rewound.");
            await StoredOnce();

            // A client that never saw the receipt sends the command again, here after a restart.
            var retried = await (await Registry().GetOrCreateAsync(room, default))
                .SubmitAsync(bob, "resign", new SurrenderCommand(), null, default);
            Check(MatchResultRecords.IsFinishedResultRetry(retried), "The repeated last command was not recognised.");
            await MatchResultRecords.RecordFinishedRetryAsync(results, retried, TimeProvider.System, default);
            Check(MatchStateHasher.HashValue(await Result()) == MatchStateHasher.HashValue(result)
                && await results.GetPlayerMatchStatsAsync(alice, default) is { TotalMatches: 1, Wins: 1 }
                && await results.GetPlayerMatchStatsAsync(bob, default) is { TotalMatches: 1, Losses: 1 },
                "A repeated last command counted the match again.");

            var beforeRename = await Load();
            Check(await identities.RenameAsync(alice, renamed, default) == PlayerIdentityStatus.Verified, "Rename failed.");
            var replayed = MatchSession.Restore(beforeRename, engine, new PostgresMatchJournal(source));
            var lateRetry = await replayed.SubmitAsync(bob, "resign", new SurrenderCommand(), null, default);
            Check(await MatchResultRecords.RecordFinishedRetryAsync(results, lateRetry, TimeProvider.System, default),
                "A retry of an old frame did not detect the renamed seat.");
            Check((await Result()).WinnerPlayerId == renamed, "Retry restored an old handle.");
            Check(await identities.RenameAsync(renamed, alice, default) == PlayerIdentityStatus.Verified, "Rename back failed.");

            await PlayedUnder("one player renamed", (alice, renamed));
            await PlayedUnder("the players took each other's names", (alice, renamed), (bob, alice));

            await File.WriteAllTextAsync(Path.Combine(output, "receipt.json"), JsonSerializer.Serialize(new
            {
                status = "PASS_ONE_STORED_VIEW_PER_SEAT_AND_RESULT_IN_THE_LAST_COMMAND", room, steps,
                commands = (await Load()).Commands.Count
            }));
            Console.WriteLine($"POSTGRES_STORED_VIEWS_PASS: {steps} steps; long game, rewind, failed and repeated last command, rename");

            // The seats keep the names they were played under. A command after a rename must replace each seat's own row:
            // a second row for a seat, or one under the other seat's name, is in the way when the names go back.
            async Task PlayedUnder(string moment, params (string From, string To)[] names)
            {
                foreach (var (from, to) in names) await Rename(from, to);
                var frame = await Cold(moment);
                Check(frame.PlayerViews.Keys.ToHashSet().SetEquals([alice, bob]), $"{moment}: recovery lost the original seat names.");
                var late = await (await Registry().GetOrCreateAsync(room, default))
                    .SubmitAsync(bob, "late-" + frame.Commands.Count, new RequestRewindCommand(target), null, default);
                Check(!late.Accepted && (await Load()).Commands.Count == frame.Commands.Count + 1,
                    $"{moment}: the refused command was not stored.");
                await StoredOnce();
                await Cold($"{moment}, after a refused command");
                foreach (var (from, to) in names.AsEnumerable().Reverse()) await Rename(to, from);
                await Cold($"{moment}, after the names went back");
                await StoredOnce();

                async Task Rename(string from, string to) => Check(await identities.RenameAsync(from, to, default)
                    == PlayerIdentityStatus.Verified, $"{moment}: could not rename.");
            }

            async Task<ResolutionResult> Act(string player, GameCommand command)
            {
                var done = await live.SubmitAsync(player, "step-" + ++steps, command, null, default);
                Check(done.Accepted, $"{command.CmdType}: {done.ErrorMessage}");
                return done;
            }

            async Task PassTurn()
            {
                var player = live.SnapshotFor(alice).ActivePlayerId!;
                var turn = (await Act(player, new EndTurnCommand())).State;
                Check(turn.ActivePlayerId != player, "The turn did not pass.");
            }

            async Task<MatchRecoveryFrame> Cold(string moment)
            {
                var frame = await Load();
                var errors = frame.ValidationErrors.Concat(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, engine, default));
                Check(!errors.Any(), $"{moment}: {string.Join("; ", errors)}");
                var cold = await Registry().GetOrCreateAsync(room, default);
                Check(frame.PlayerViews.Values.All(view => view.Snapshot is
                    { RewindTargetCount: null, LastRewindTargetStep: null }),
                    $"{moment}: the rewind summary leaked into stored views.");
                foreach (var player in new[] { alice, bob })
                {
                    var read = cold.ReadRewindTargets(player);
                    var snapshot = live.SnapshotFor(player);
                    Check(read.Error is null && read.Tick == snapshot.Tick && read.Targets.Count == snapshot.RewindTargetCount
                        && read.Targets.LastOrDefault()?.Step == snapshot.LastRewindTargetStep
                        && read.Targets.SequenceEqual(live.ReadRewindTargets(player).Targets),
                        $"{moment}: the restored rewind list differs for {player}.");
                    Check(JsonSerializer.Serialize(cold.SnapshotFor(player)) == JsonSerializer.Serialize(snapshot)
                        && JsonSerializer.Serialize(cold.PromptFor(player)) == JsonSerializer.Serialize(live.PromptFor(player)),
                        $"{moment}: a restart changed what {player} sees.");
                    Check(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(frame.PlayerViews[player].Prompt, JsonSerializerOptions.Web),
                        JsonSerializer.SerializeToElement(live.PromptFor(player), JsonSerializerOptions.Web)),
                        $"{moment}: the stored and rebuilt prompt differs from the live prompt for {player}.");
                }
                return frame;
            }
        }
        finally
        {
            await Execute("delete from matches where match_id=@room");
            await using var people = source.CreateCommand("delete from player_identity where handle = any(@handles)");
            people.Parameters.AddWithValue("handles", new[] { alice, bob, renamed });
            await people.ExecuteNonQueryAsync();
        }

        InMemoryMatchSessionRegistry Registry() => new(engine, new PostgresMatchJournal(source), recovery,
            new PostgresMatchPlayerStore(source));

        async Task<MatchRecoveryFrame> Load() => await recovery.LoadAsync(room, default)
            ?? throw new InvalidOperationException("The stored match is missing.");

        async Task<MatchResultRecord> Result() => await results.GetMatchResultAsync(room, default)
            ?? throw new InvalidOperationException("The stored result is missing.");

        async Task StoredOnce()
        {
            var tick = (await Load()).CurrentTick;
            foreach (var (table, column) in new[] { ("snapshots", "snapshot_tick"), ("action_prompts", "prompt_tick") })
                Check(await Scalar($"select count(*) from {table} where match_id=@room") == 2
                    && await Scalar($"select count(*) from {table} where match_id=@room and {column}={tick}") == 2,
                    $"{table} must hold the current step once per seat.");
        }

        async Task<string> Status()
        {
            await using var command = source.CreateCommand("select status from matches where match_id=@room");
            command.Parameters.AddWithValue("room", room);
            return (string)(await command.ExecuteScalarAsync())!;
        }

        async Task<long> Scalar(string sql)
        {
            await using var command = source.CreateCommand(sql);
            command.Parameters.AddWithValue("room", room);
            return (long)(await command.ExecuteScalarAsync())!;
        }

        async Task Execute(string sql)
        {
            await using var command = source.CreateCommand(sql);
            if (sql.Contains("@room", StringComparison.Ordinal)) command.Parameters.AddWithValue("room", room);
            await command.ExecuteNonQueryAsync();
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
