using System.Diagnostics;
using System.Text.Json;
using Npgsql;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;

// Invoked by the existing sealed-series SQL partition, after the loopback-only
// acceptance database guard and migrations. Only a run ID crosses the process boundary.
internal static class TwoPlayerDraftSqlAcceptance
{
    private static string Room(Guid id) => RoomIdentifiers.Canonicalize($"DRAFT-{id:N}");

    internal static async Task PrepareAsync(NpgsqlDataSource source, Guid id)
    {
        var initial = MatchState.Create(Room(id)) with
        {
            Seed = 424242,
            SessionOptions = MatchSessionOptions.ForSealed("OGN", 3) with { TwoPlayerDraftVersion = "two-player-draft-v1" }
        };
        var session = new MatchSession(initial, new CoreRuleEngine(), new PostgresMatchJournal(source),
            new PostgresMatchPlayerStore(source));
        await session.EnsurePlayerAsync("alice", default);
        await session.EnsurePlayerAsync("bob", default);
        for (var number = 1; number <= 71; number++) await PickAsync(session, number);
    }

    internal static async Task RunAsync(NpgsqlDataSource source, string output)
    {
        var id = Guid.NewGuid();
        var room = Room(id);
        var resumedRoom = Room(Guid.NewGuid());
        try
        {
            // The writer must exit before the reader loads its first checkpoint.
            using var writer = Process.Start(new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false,
                ArgumentList = { typeof(TwoPlayerDraftSqlAcceptance).Assembly.Location, "--draft-before-restart", id.ToString("N") }
            }) ?? throw new InvalidOperationException("Draft writer could not start.");
            await writer.WaitForExitAsync();
            Check(writer.ExitCode == 0, "Draft writer failed.");

            var recovery = new PostgresMatchRecoveryStore(source);
            var store = new PostgresDevelopmentMatchStore(source);
            var engine = new CoreRuleEngine();
            var journal = new PostgresMatchJournal(source);
            var players = new PostgresMatchPlayerStore(source);
            InMemoryMatchSessionRegistry Registry() => new(engine, journal, recovery, players);

            var original = await Registry().GetOrCreateAsync(room, default);
            var prior = original.SnapshotFor("alice").Draft;
            Check(prior is { PickNumber: 72, Picks.Count: 71 }, "Restart lost the final selection.");
            var candidate = await store.FindUnfinishedAsync(room, default);
            Check(candidate?.CanResume("alice") == true, "A draft in progress must allow resume.");
            var baseline = candidate!.State! with { RoomId = resumedRoom };
            var resumed = await Registry().CreateDevelopmentResumeAsync(resumedRoom, baseline,
                token => store.CreateResumeBaselineAsync(room, baseline, token), default);
            var alice = await resumed.EnsurePlayerAsync("alice", default);
            await resumed.EnsurePlayerAsync("bob", default);
            Check(MatchStateHasher.HashValue(prior) == MatchStateHasher.HashValue(resumed.SnapshotFor("bob").Draft),
                "Resume changed the remaining pool or pick order.");
            await PickAsync(resumed, 72);

            var frame = await recovery.LoadAsync(resumedRoom, default)
                ?? throw new InvalidOperationException("Missing resumed draft frame.");
            Check(frame.IsConsistent && frame.IsDevelopmentResume && frame.Commands is [{ CommandType: CommandTypes.DraftPick }]
                && frame.Events.Select(e => e.Event.Kind).SequenceEqual(["DRAFT_PICKED", "DRAFT_COMPLETED"]),
                "Only the final selection and its two events belong to the resumed journal.");
            Check((await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, engine, default)).Count == 0,
                "The final selection did not replay from its imported checkpoint.");
            var cold = await Registry().GetOrCreateAsync(resumedRoom, default);
            await cold.ReconnectPlayerAsync("alice", alice.ReconnectToken, default);
            foreach (var player in new[] { "alice", "bob" })
            {
                var view = cold.SnapshotFor(player);
                Check(view.Draft is null && view.SealedPool is { Packs.Count: 0 } pool && pool.Pool.Sum(row => row.Count) == 36
                    && MatchStateHasher.HashValue(view) == MatchStateHasher.HashValue(resumed.SnapshotFor(player)),
                    "Restart changed a private draft pool.");
            }
            var completed = await store.FindUnfinishedAsync(resumedRoom, default);
            Check(completed?.CanResume("bob") == true && !completed.HasReusableSealedPools(),
                "A completed draft can resume but its pools cannot be reused.");
            await File.WriteAllTextAsync(Path.Combine(output, "draft-recovery.json"),
                JsonSerializer.Serialize(new { status = "PASSED", picksBeforeRestart = 71, resumedPicks = 1, poolSize = 36 }));
        }
        finally
        {
            await using var command = source.CreateCommand("delete from matches where match_id = any(@rooms)");
            command.Parameters.AddWithValue("rooms", new[] { room, resumedRoom });
            await command.ExecuteNonQueryAsync();
        }
    }

    private static async Task PickAsync(IMatchSession session, int number)
    {
        var draft = session.SnapshotFor("alice").Draft!;
        Check(draft.PickNumber == number, "Unexpected draft step.");
        var player = draft.ActiveSeat == "P1" ? "alice" : "bob";
        var prompt = session.PromptFor(player);
        var raw = JsonSerializer.SerializeToElement(new { cmdType = CommandTypes.DraftPick, pickNumber = number,
            copyId = prompt.Candidates!.Single().Sources!.First().Id, promptId = prompt.PromptId, snapshotTick = prompt.SnapshotTick });
        var result = await session.SubmitAsync(player, $"pick-{number}", GameCommandJsonMapper.Map(raw), raw, default);
        Check(result.Accepted, "A prompted draft pick was rejected.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
