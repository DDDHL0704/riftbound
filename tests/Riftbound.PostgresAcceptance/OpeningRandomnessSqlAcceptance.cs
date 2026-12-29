using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;

internal static class OpeningRandomnessSqlAcceptance
{
    public static async Task RunAsync(NpgsqlDataSource source, string output)
    {
        Directory.CreateDirectory(output);
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        var room = RoomIdentifiers.Canonicalize("postgres-private-opening-" + Guid.NewGuid().ToString("N"));
        var engine = new CoreRuleEngine(); var journal = new PostgresMatchJournal(source);
        var players = new PostgresMatchPlayerStore(source); var store = new PostgresMatchRecoveryStore(source);
        var options = new MatchSessionOptions(false, OfficialDeckFormat.ChinaStandard20260724);
        var clock = new OpeningClock();
        MatchClockDto? lastClock = null;
        InMemoryMatchSessionRegistry Registry() => new(engine, journal, store, players, options, timeProvider: clock);
        IMatchSession session = await Registry().GetOrCreateAsync(room, default);
        var tokens = new Dictionary<string, string>();
        foreach (var player in new[] { "alice", "bob" })
            tokens[player] = (await session.EnsurePlayerAsync(player, default)).ReconnectToken;
        var waiting = await Load();
        Check(waiting.IsConsistent && waiting.Commands.Count == 2 && waiting.CurrentTick == 2
            && waiting.Commands.All(c => c.Accepted && c.CommandType == "ROOM_SEAT")
            && waiting.Commands.Select(c => c.PlayerId).SequenceEqual(new[] { "alice", "bob" })
            && waiting.Commands.Select(c => c.CompletedTick).SequenceEqual(new long[] { 1, 2 }),
            "Fresh production room must persist both original server registrations before client commands.");
        const int originalServerRegistrations = 2;
        Check(waiting.ReplayInitialState is { Status: MatchStatuses.Empty, Seats.Count: 0, CardObjects.Count: 0 },
            "Both original room inputs must replay from the actual empty room.");
        var initial = waiting.AuthoritativeState!; var current = initial; var seed = waiting.OpeningSeed;
        Check(seed != 0 && initial.Seed == seed && initial.CardObjects.Count == 0 && initial.Status == MatchStatuses.Seating,
            "Real private entropy must bind the original empty SEATING input.");
        var seedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed.ToString(CultureInfo.InvariantCulture)))).ToLowerInvariant();
        var checks = new List<object>(); var submitted = 0; var tampered = new List<string>();
        await Cold("before-first-command");
        var catalog = await OfficialCardCatalog.LoadDefaultAsync();
        var deck = PreconstructedDeckCatalog.Build(catalog).First(candidate =>
            OfficialDeckValidator.Validate(candidate.Decklist, catalog, OfficialDeckFormat.ChinaStandard20260724).IsValid).Decklist;
        var submit = new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
            deck.MainDeck, deck.RuneDeck, deck.Battlefields);
        await Act("alice", submit); await Act("bob", submit);
        await Cold("both-decks-before-ready");
        await Ready("alice"); await Ready("bob");
        Check(current.Phase == MatchPhases.Mulligan && current.RngCursor == 7, "All four opening consumers must run.");
        await Cold("private-mulligan-hands");
        await Act(current.ActivePlayerId, new MulliganCommand([]));
        await Cold("second-mulligan-pending");
        await Act(current.OpeningSecondActionPlayerId!, new MulliganCommand([]));
        await Cold("first-turn-started");
        await Act(current.TurnPlayerId, new EndTurnCommand());
        await Cold("next-turn");
        foreach (var mutation in new[] { "missing", "malformed", "noncanonical", "wrong-value" })
        {
            await ChangeSeed(mutation switch {
                "missing" => null, "malformed" => "invalid-private-seed",
                "noncanonical" => " " + seed.ToString(CultureInfo.InvariantCulture),
                _ => (seed ^ 1).ToString(CultureInfo.InvariantCulture)
            });
            try
            {
                var bad = await Load();
                Check(!bad.IsConsistent && bad.ValidationErrors.Any(error => error.Contains("seed", StringComparison.Ordinal)),
                    "SQL-forged private opening input must be rejected independently.");
                var rejected = false;
                try { await Registry().GetOrCreateAsync(room, default); }
                catch (MatchSessionException error) when (error.Code == ErrorCodes.RecoveryInconsistent) { rejected = true; }
                Check(rejected, "Actual cold registry must reject forged SQL opening input.");
                Check(MatchStateHasher.Hash(bad.AuthoritativeState!) == MatchStateHasher.Hash(current),
                    "Rejecting metadata tampering must not rewrite accepted history/state.");
                tampered.Add(mutation);
            }
            finally { await ChangeSeed(seed.ToString(CultureInfo.InvariantCulture)); }
        }
        await Cold("after-tamper-restored");

        var resumes = new PostgresDevelopmentMatchStore(source);
        var paused = lastClock! with { MatchRunning = false, RunningPlayerIds = [] };
        var from = current;
        // The second room has a baseline but no commands of its own when it is resumed again.
        for (var i = 0; i < 2; i++)
        {
            var nextRoom = RoomIdentifiers.Canonicalize("resume-clock-" + Guid.NewGuid().ToString("N"));
            var baseline = ResumedMatchState.In(nextRoom, from)!;
            var imported = await Registry().CreateDevelopmentResumeAsync(nextRoom, baseline,
                token => resumes.CreateResumeBaselineAsync(from.RoomId, baseline, token), default);
            clock.Advance(TimeSpan.FromMinutes(10));
            var restored = await Registry().GetOrCreateAsync(nextRoom, default);
            Check(SameClock(paused, imported.SnapshotFor("alice").Clock) && SameClock(paused, restored.SnapshotFor("bob").Clock),
                "Resuming or reopening before the first command changed the recorded totals.");
            from = baseline;
        }

        var final = await Load();
        await File.WriteAllTextAsync(Path.Combine(output, "receipt.json"), JsonSerializer.Serialize(new {
            status = "REAL_POSTGRES_PRIVATE_OPENING_SEED_COLD_FULL_ORIGINAL_REPLAY_TAMPER_AND_PROJECTION_PASS",
            room, submitted, originalServerRegistrations, allJournalCommands = final.Commands.Count, events = final.Events.Count, originalTick = initial.Tick, originalCards = initial.CardObjects.Count,
            originalSeedSha256 = seedHash, privateSeedRecordedWithFirstServerRegistration = true, privateSeedRecordedBeforeFirstClientCommand = true,
            allFourOpeningConsumers = true, coldCheckpoints = checks, tamperRejections = tampered,
            originalSeedAndAcceptedHistoryNeverRewritten = true, finalHash = MatchStateHasher.Hash(current),
            ruleInputs = current.RuleInputs, databaseRoomRetained = true,
            scope = "Real fresh production entry, CN legal decks, private seed, exact SQL recovery/replay and four metadata mutations; visible score victory and Windows remain separate."
        }, json));
        Console.WriteLine($"POSTGRES_PRIVATE_OPENING_PASS: {submitted} commands, {final.Events.Count} events, {checks.Count} cold checkpoints, {tampered.Count} SQL input mutations rejected; private seed omitted.");

        bool SameClock(MatchClockDto? left, MatchClockDto? right) =>
            JsonNode.DeepEquals(JsonSerializer.SerializeToNode(left, json), JsonSerializer.SerializeToNode(right, json));

        async Task<MatchRecoveryFrame> Load() => await store.LoadAsync(room, default)
            ?? throw new InvalidOperationException("Missing actual SQL private-opening frame.");
        async Task ChangeSeed(string? value)
        {
            await using var connection = await source.OpenConnectionAsync();
            await using var command = new NpgsqlCommand("update matches set seed=@seed where match_id=@room", connection);
            command.Parameters.AddWithValue("room", room);
            command.Parameters.AddWithValue("seed", NpgsqlDbType.Text, (object?)value ?? DBNull.Value);
            Check(await command.ExecuteNonQueryAsync() == 1, "Exactly one isolated SQL room must be mutated.");
        }
        async Task Cold(string label)
        {
            var frame = await Load();
            Check(frame.IsConsistent, string.Join("; ", frame.ValidationErrors));
            Check(frame.OpeningSeed == seed && frame.AuthoritativeState!.Seed == seed
                && frame.Commands.Count == originalServerRegistrations + submitted && MatchStateHasher.Hash(frame.AuthoritativeState) == MatchStateHasher.Hash(current),
                "SQL must retain exact private seed, accepted commands and authoritative state.");
            if (originalServerRegistrations + submitted > 0)
            {
                Check(frame.ReplayInitialState!.Seed == seed && frame.ReplayInitialState.CardObjects.Count == 0,
                    "Replay must begin at the actual original empty input.");
                Check((await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, engine, default)).Count == 0,
                    "Independent full original action/event/state replay must match.");
            }
            Check(SameClock(lastClock, frame.Commands.Last(command => command.Accepted).Clock)
                && SameClock(lastClock, frame.SpectatorReplayFrame!.SpectatorSnapshot.Clock),
                "Command log and spectator replay must contain the same recorded clock.");
            clock.Advance(TimeSpan.FromMinutes(10));
            session = await Registry().GetOrCreateAsync(room, default);
            foreach (var player in tokens.Keys.ToArray())
            {
                tokens[player] = (await session.ReconnectPlayerAsync(player, tokens[player], default)).ReconnectToken;
                var snapshot = session.SnapshotFor(player);
                Check(SameClock(lastClock, snapshot.Clock is { MatchRunning: true } live
                    ? live with { AsOfUtc = lastClock!.AsOfUtc } : snapshot.Clock),
                    "Cold reconnect must resume from the saved clock and exclude the restart gap.");
                var actual = JsonSerializer.Serialize(snapshot with { Clock = null }, json);
                var expected = JsonSerializer.Serialize(ResolutionResult.BuildSnapshots(current)[player], json);
                var equal = JsonNode.DeepEquals(JsonNode.Parse(actual), JsonNode.Parse(expected));
                if (actual != expected)
                    await File.WriteAllTextAsync(Path.Combine(output, label + "-" + player + "-snapshot-comparison.json"),
                        JsonSerializer.Serialize(new { equal, actual, expected,
                            comparison = "JSON object property order ignored; every array position/value retained" }, json));
                Check(equal, "Private snapshot changed on cold reconnect.");
            }
            checks.Add(new { label, tick = current.Tick, commands = frame.Commands.Count, events = frame.Events.Count,
                stateHash = MatchStateHasher.Hash(current), originalSeedSha256 = seedHash });
        }
        async Task Ready(string player)
        {
            var command = new ReadyCommand();
            Record(await session.ReadyAsync(player, "opening-" + submitted, Raw(command), default));
        }
        async Task Act(string player, GameCommand command)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            var id = "opening-" + submitted; var raw = Raw(command);
            Record(command is SubmitDeckCommand deckCommand
                ? await session.SubmitDeckAsync(player, id, deckCommand, raw, default)
                : await session.SubmitAsync(player, id, command, raw, default));
        }
        JsonElement Raw(GameCommand command) => JsonSerializer.SerializeToElement(command, command.GetType(), json);
        void Record(ResolutionResult result)
        {
            Check(result.Accepted, result.ErrorMessage); current = result.State; submitted++;
            lastClock = result.Snapshots["alice"].Clock;
            Check((current.Status == MatchStatuses.InProgress) == (lastClock is not null),
                "The clock starts with the opening mulligan.");
            Check(current.Seed == seed, "Production seed must remain the original private input.");
            var publicPayload = JsonSerializer.Serialize(new { result.Snapshots, result.Prompts, result.Events,
                spectator = MatchReplayRedactor.BuildSpectatorFrame(room, current.Tick, 0, [], current) }, json);
            Check(!publicPayload.Contains(seed.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal), "Public projections exposed the private seed.");
            foreach (var player in current.Seats.Keys)
            {
                var view = JsonSerializer.Serialize(new { snapshot = result.Snapshots[player], prompt = result.Prompts[player] }, json);
                foreach (var other in current.Seats.Keys.Where(other => other != player))
                    foreach (var hidden in current.PlayerZones[other].Hand.Concat(current.PlayerZones[other].MainDeck).Concat(current.PlayerZones[other].RuneDeck))
                        Check(!view.Contains(hidden, StringComparison.Ordinal), "Player view exposed an opponent's hidden opening identity.");
            }
        }
    }

    private sealed class OpeningClock : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => ticks;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(ticks);
        public void Advance(TimeSpan elapsed) => ticks += elapsed.Ticks;
    }

    private static void Check(bool condition, string? message)
    { if (!condition) throw new InvalidOperationException(message); }
}
