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
            await store.CreateResumeBaselineAsync(originalRoom, baseline, default);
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
            Check(await store.FindResumedRoomAsync(originalRoom, default) == resumedRoom,
                "The source room did not retain the resumed target mapping.");
            await VerifyCleanupAsync(dataSource, store, originalRoom, resumedRoom);
            Check(await store.FindRoomAsync(originalRoom, default) is null,
                "The resumed source room remained in PostgreSQL after removal.");
            Check(await store.FindResumedRoomAsync(originalRoom, default) == resumedRoom,
                "Removing the source room lost its resumed target mapping.");
            await File.WriteAllTextAsync(Path.Combine(output, "receipt.json"), JsonSerializer.Serialize(new
            {
                status = "PASS_DEVELOPMENT_RESUME_MAPPING_SNAPSHOT_PRIVACY_CONTINUATION_AND_COLD_RECOVERY",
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

    private static async Task VerifyCleanupAsync(NpgsqlDataSource dataSource, PostgresDevelopmentMatchStore store,
        string sourceRoom, string resumedRoom)
    {
        var finishedRoom = "N-CLEANUP-FINISHED-" + Guid.NewGuid().ToString("N");
        var resultRoom = "N-CLEANUP-RESULT-" + Guid.NewGuid().ToString("N");
        var oldRoom = "N-CLEANUP-OLD-" + Guid.NewGuid().ToString("N");
        var currentRoom = "N-CLEANUP-CURRENT-" + Guid.NewGuid().ToString("N");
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
            Check(await recovery.LoadAsync(sourceRoom.ToLowerInvariant(), default) is null,
                "A recovery lookup matched a removed room with different casing.");
            try
            {
                await recovery.LoadAsync(sourceRoom, default);
                throw new InvalidOperationException("A cold lookup of a deleted room allowed reuse of its code.");
            }
            catch (MatchSessionException exception) when (exception.Code == ErrorCodes.MatchNotFound) { }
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
