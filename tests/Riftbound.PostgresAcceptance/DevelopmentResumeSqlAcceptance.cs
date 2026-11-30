using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;

internal static class DevelopmentResumeSqlAcceptance
{
    public static async Task RunAsync(NpgsqlDataSource dataSource, string output)
    {
        Directory.CreateDirectory(output);
        var originalRoom = "N-RESUME-SOURCE-" + Guid.NewGuid().ToString("N");
        var resumedRoom = "N-RESUME-NEW-" + Guid.NewGuid().ToString("N");
        var engine = new CoreRuleEngine();
        var journal = new PostgresMatchJournal(dataSource);
        var players = new PostgresMatchPlayerStore(dataSource);
        var recoveries = new PostgresMatchRecoveryStore(dataSource);
        var store = new PostgresDevelopmentMatchStore(dataSource);
        try
        {
            var original = new MatchSession(originalRoom, engine, journal, players);
            await original.EnsurePlayerAsync("dhl", default);
            await original.EnsurePlayerAsync("zzy", default);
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
            await store.CreateResumeBaselineAsync(baseline, default);
            var registry = NewRegistry();
            var resumed = await registry.CreateDevelopmentResumeAsync(resumedRoom, baseline, default);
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

            var coldRegistry = NewRegistry();
            var cold = await coldRegistry.GetOrCreateAsync(resumedRoom, default);
            Check(JsonSerializer.Serialize(cold.SnapshotFor("dhl")) == JsonSerializer.Serialize(continued.Snapshots["dhl"]),
                "Cold recovery changed the resumed player's current projection.");
            Check(JsonSerializer.Serialize(cold.PromptFor("zzy")) == JsonSerializer.Serialize(continued.Prompts["zzy"]),
                "Cold recovery changed the opponent prompt.");
            var rotated = await cold.ReconnectPlayerAsync("dhl", playerSessions["dhl"].ReconnectToken, default);
            Check(rotated.ReconnectToken != playerSessions["dhl"].ReconnectToken,
                "The participant could not reconnect to the cold-recovered room.");

            var oldHistoryAfter = await ReadHistoryFingerprint(originalRoom);
            Check(oldHistoryAfter == oldHistoryBefore, "Creating a new room changed the original room's event history.");
            await File.WriteAllTextAsync(Path.Combine(output, "receipt.json"), JsonSerializer.Serialize(new
            {
                status = "PASS_DEVELOPMENT_RESUME_SNAPSHOT_PRIVACY_CONTINUATION_AND_COLD_RECOVERY",
                originalRoom,
                resumedRoom,
                sourceHistoryFingerprint = oldHistoryAfter,
                sourceHistoryUnchanged = oldHistoryAfter == oldHistoryBefore,
                promptIdsAreNewRoomScoped = true,
                currentRuleInputs = RuleInputIdentity.Current
            }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));

            IMatchSessionRegistry NewRegistry() => new InMemoryMatchSessionRegistry(engine, journal, recoveries,
                players, MatchSessionOptions.Default);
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
            command.Parameters.AddWithValue("rooms", new[] { originalRoom, resumedRoom });
            await command.ExecuteNonQueryAsync();
        }

        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
