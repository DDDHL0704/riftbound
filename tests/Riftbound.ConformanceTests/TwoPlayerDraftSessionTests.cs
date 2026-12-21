using System.Text.Encodings.Web;
using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Xunit.Abstractions;
using Run = Riftbound.ConformanceTests.SealedSubmittedOpeningTests.Run;

namespace Riftbound.ConformanceTests;

public sealed partial class TwoPlayerDraftSessionTests(ITestOutputHelper output)
{
    private static Run Room(bool mixed = false, bool rewind = false) => new(rewindAllowed: rewind, options: (mixed
        ? MatchSessionOptions.ForSealed([new("RAD", 4), new("SFD", 4), new("OGN", 4)], 3)
        : MatchSessionOptions.ForSealed("OGN", 3)) with { TwoPlayerDraftVersion = TwoPlayerDraft.Version });

    private static JsonElement Pick(ActionPromptDto prompt, int number, string id) =>
        JsonSerializer.SerializeToElement(new { cmdType = CommandTypes.DraftPick, pickNumber = number, copyId = id,
            promptId = prompt.PromptId, snapshotTick = prompt.SnapshotTick });

    private static ValueTask<ResolutionResult> Send(Run run, string player, string intent, JsonElement raw) =>
        run.Live.SubmitAsync(player, intent, GameCommandJsonMapper.Map(raw), raw, default);

    [Fact]
    public async Task OnlyTheCurrentPickCanCommitEvenWhenTheSamePlayerPicksTwice()
    {
        var run = Room();
        await run.Join("alice");
        await run.Join("bob");
        var first = run.Live.SnapshotFor("alice").Draft!.ActiveSeat == "P1" ? "alice" : "bob";
        var second = first == "alice" ? "bob" : "alice";
        var state = run.State;
        var chooser = state.SeriesState!.InitialPlayOrderChooserPlayerId;
        var early = await run.Live.SubmitAsync(chooser, "early", new ChoosePlayOrderCommand(true), null, default);
        Assert.Equal(ErrorCodes.PhaseNotAllowed, early.ErrorCode);
        var earlyDeck = new SubmitDeckCommand("", "", [], [], []);
        var submit = await run.Live.SubmitDeckAsync(first, "early-deck", earlyDeck, null, default);
        Assert.Equal(ErrorCodes.PhaseNotAllowed, submit.ErrorCode);
        Assert.False((await run.Live.ReadyAsync(first, "early-ready", null, default)).Accepted);
        var firstPrompt = run.Live.PromptFor(first);
        var firstId = Assert.Single(firstPrompt.Candidates!).Sources![0].Id;
        var wrong = await Send(run, second, "other", Pick(run.Live.PromptFor(second), 1, firstId));
        Assert.Equal(ErrorCodes.PhaseNotAllowed, wrong.ErrorCode);
        Assert.Same(state, run.State);
        var one = Pick(firstPrompt, 1, firstId);
        Assert.True((await Send(run, first, "one", one)).Accepted);

        var prompt = run.Live.PromptFor(second);
        var sources = Assert.Single(prompt.Candidates!).Sources!;
        var two = Pick(prompt, 2, sources[0].Id);
        var alternative = Pick(prompt, 2, sources[1].Id);
        var results = await Task.WhenAll(Send(run, second, "two", two).AsTask(),
            Send(run, second, "other-two", alternative).AsTask());
        var winner = Assert.Single(results, result => result.Accepted);
        Assert.Equal(ErrorCodes.PromptExpired, Assert.Single(results, result => !result.Accepted).ErrorCode);
        var id = results[0].Accepted ? "two" : "other-two";
        var retry = await Send(run, second, id, results[0].Accepted ? two : alternative);
        Assert.True(retry.IsDuplicate);
        Assert.Equal(winner.ServerTick, retry.ServerTick);
        var conflict = await Send(run, second, id, results[0].Accepted ? alternative : two);
        Assert.Equal(ErrorCodes.ClientIntentConflict, conflict.ErrorCode);
        var next = run.Live.PromptFor(second);
        Assert.NotEqual(prompt.PromptId, next.PromptId);
        Assert.Equal(ErrorCodes.PromptExpired, (await Send(run, second, "old", Pick(next, 2, sources[2].Id))).ErrorCode);
        Assert.Equal(ErrorCodes.InvalidTarget, (await Send(run, second, "taken", Pick(next, 3, firstId))).ErrorCode);
        Assert.Same(winner.State, run.State);
        Assert.Equal(2, run.State.Draft!.Picks.Length);
        Assert.Equal(2, run.Journal.Entries.Count(entry => entry.Accepted && entry.CommandType == CommandTypes.DraftPick));
        await run.Cold();
        Assert.Equal(next.PromptId, run.Live.PromptFor(second).PromptId);
        Assert.True((await Send(run, second, "three", Pick(next, 3, sources[2].Id))).Accepted);
    }

    [Fact]
    public void BothWireAndTypedInputsKeepThePhysicalIdAndGlobalPickNumber()
    {
        var raw = JsonSerializer.SerializeToElement(new { cmdType = CommandTypes.DraftPick, pickNumber = 2, copyId = "p03-s08" });
        var pick = Assert.IsType<DraftPickCommand>(GameCommandJsonMapper.Map(raw));
        Assert.Equal(new DraftPickCommand(2, "p03-s08"), pick);
        Assert.True(TypedCommandInput.Capture(pick).TryRestore(out var restored));
        Assert.Equal(pick, restored);
        Assert.True(MatchRecoveryValidator.HasCanonicalRawPayload(CommandTypes.DraftPick, raw));
        var missing = JsonSerializer.SerializeToElement(new { cmdType = CommandTypes.DraftPick, pickNumber = 2 });
        Assert.IsType<UnsupportedCommand>(GameCommandJsonMapper.Map(missing));
        Assert.False(MatchRecoveryValidator.HasCanonicalRawPayload(CommandTypes.DraftPick, missing));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DraftInstallsBothPoolsInOneCommandAndPlaysThroughBestOfThree(bool mixed)
    {
        var run = Room(mixed);
        await run.Join("alice");
        Assert.True(run.Live.SnapshotFor("alice").TwoPlayerDraft);
        Assert.Null(run.Live.SnapshotFor("alice").Draft);
        Assert.Null(run.Live.SnapshotFor("alice").SealedPool);
        Assert.Equal(["WAIT"], run.Live.PromptFor("alice").Actions);
        Assert.Empty(SealedRoomPools.Validate(run.State));
        await run.Join("bob");
        var initial = run.Live.SnapshotFor("alice").Draft!;
        var expected = new Dictionary<string, List<string>> { ["alice"] = [], ["bob"] = [] };
        var used = new HashSet<string>();
        var cursor = run.State.RngCursor;
        var chooser = run.State.SeriesState!.InitialPlayOrderChooserPlayerId;
        var order = Enumerable.Repeat(new[] { "P1", "P2", "P2", "P1" }, 18).SelectMany(block => block).ToArray();
        for (var number = 1; number <= 72; number++)
        {
            var snapshot = run.Live.SnapshotFor("alice");
            var draft = Assert.IsType<DraftDto>(snapshot.Draft);
            Assert.Null(snapshot.Series);
            Assert.Null(snapshot.Clock);
            Assert.Null(snapshot.SealedPool);
            Assert.Equal(MatchStateHasher.HashValue(draft), MatchStateHasher.HashValue(run.Live.SnapshotFor("bob").Draft));
            Assert.Null(ResolutionResult.BuildSpectatorSnapshot(run.State).Draft);
            Assert.Equal(number, draft.PickNumber);
            Assert.Equal(number - 1, draft.Picks.Count);
            Assert.Equal(used.Order(), draft.Picks.Select(item => item.CopyId).Order());
            Assert.Equal(order[number - 1] == "P1" ? initial.FirstPickSeat : initial.FirstPickSeat == "P1" ? "P2" : "P1",
                draft.ActiveSeat);
            var player = draft.ActiveSeat == "P1" ? "alice" : "bob";
            var other = player == "alice" ? "bob" : "alice";
            var prompt = run.Live.PromptFor(player);
            Assert.True(prompt.Actionable);
            Assert.Equal([CommandTypes.DraftPick], prompt.Actions);
            Assert.False(run.Live.PromptFor(other).Actionable);
            Assert.Equal(["WAIT"], run.Live.PromptFor(other).Actions);
            if (number is 3 or 5) Assert.Contains("仍由你选", prompt.Reason);
            var sources = Assert.Single(prompt.Candidates!).Sources!;
            Assert.Equal(draft.Cards.Where(card => run.State.Draft!.LegalCopyIds.Contains(card.CopyId))
                .Select(card => card.CopyId), sources.Select(choice => choice.Id));
            var id = sources[0].Id;
            Assert.True(used.Add(id));
            var card = initial.Cards.Single(item => item.CopyId == id);
            expected[player].Add(card.CardNo);
            var raw = Pick(prompt, number, id);
            var result = await Send(run, player, $"pick-{number}", raw);
            Assert.True(result.Accepted, result.ErrorMessage);
            Assert.Equal(snapshot.Tick + 1, result.State.Tick);
            Assert.Equal(cursor, result.State.RngCursor);
            Assert.Equal("DRAFT_PICKED", result.Events[0].Kind);
            Assert.Equal(card.CardNo, result.Events[0].Payload["cardNo"]);
            Assert.Equal(draft.ActiveSeat, result.Events[0].Payload["seat"]);
            Assert.Empty(SealedRoomPools.Validate(result.State));
            if (number < 72)
            {
                Assert.Single(result.Events);
                Assert.Null(result.State.PlayerSealedPools);
                Assert.Equal(new DraftPickDto(number, draft.ActiveSeat, id), result.Snapshots[player].Draft!.Picks[^1]);
            }
            else
            {
                Assert.Equal(["DRAFT_PICKED", "DRAFT_COMPLETED"], result.Events.Select(item => item.Kind));
                var duplicate = await Send(run, player, "pick-72", raw);
                Assert.True(duplicate.IsDuplicate);
            }
        }

        MeasureCheckpoints(run);
        if (!mixed) await run.Cold();
        Assert.Null(run.State.Draft);
        Assert.Equal(chooser, run.Live.SnapshotFor("alice").Series!.PlayOrderChooserPlayerId);
        Assert.Equal([CommandTypes.ChoosePlayOrder], run.Live.PromptFor(chooser).Actions);
        Assert.Null(ResolutionResult.BuildSpectatorSnapshot(run.State).SealedPool);
        foreach (var (player, selected) in expected)
        {
            var snapshot = run.Live.SnapshotFor(player);
            Assert.Null(snapshot.Draft);
            Assert.Empty(snapshot.SealedPool!.Packs);
            Assert.Equal(36, selected.Count);
            Assert.Equal(selected.Order(), snapshot.SealedPool.Pool
                .SelectMany(row => Enumerable.Repeat(row.CardNo, row.Count)).Order());
        }

        var poolHash = MatchStateHasher.HashValue(run.State.PlayerSealedPools);
        foreach (var loser in new[] { "bob", "alice", "bob" })
        {
            await run.Choose();
            foreach (var player in expected.Keys)
            {
                var deck = await SealedSubmittedOpeningTests.Deck(run.State.PlayerSealedPools![player], false, false, 1);
                await run.Act(player, new SubmitDeckCommand("", "", deck.MainDeck, deck.RuneDeck, deck.Battlefields));
            }
            await run.Act("alice", new ReadyCommand());
            await run.Act("bob", new ReadyCommand());
            Assert.Equal(MatchPhases.Mulligan, run.State.Phase);
            await run.Act(loser, new SurrenderCommand());
            Assert.Null(run.State.LastCompletedSeriesGame!.State.CompletedDraft);
            Assert.Equal(poolHash, MatchStateHasher.HashValue(run.State.PlayerSealedPools));
            Assert.Empty(SealedRoomPools.Validate(run.State));
        }
        Assert.Equal("alice", run.State.WinnerPlayerId);
        Assert.Equal(MatchStatuses.Finished, run.State.Status);
        var history = new InMemoryMatchResultStore();
        await history.RecordFinalMatchResultAsync(MatchResultRecords.FromFinishedState(run.State, DateTimeOffset.UtcNow), default);
        Assert.Equal(MatchModes.Sealed, Assert.Single(await history.ListMatchResultsForPlayerAsync("alice", 20, default)).Mode);
        var draftHistory = await history.ReadHistoryAsync(new("alice", 20, null, "draft", true, true), default);
        Assert.Equal("draft", Assert.Single(draftHistory.Items).Result.Mode);
        Assert.Empty((await history.ReadHistoryAsync(new("alice", 20, null, "sealed", null, true), default)).Items);
    }

    private void MeasureCheckpoints(Run run)
    {
        // Same compact UTF-8 JSON as PostgresMatchJournal.AddJson. Ordinary sealed has
        // no pick commands, so all five payloads per pick are incremental checkpoints.
        var json = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };
        int Bytes(object? value) => JsonSerializer.SerializeToUtf8Bytes(value, json).Length;
        var entries = run.Journal.Entries.Where(entry => entry.CommandType == CommandTypes.DraftPick).ToArray();
        Assert.Equal(72, entries.Length);
        var state = entries.Sum(entry => Bytes(entry.AuthoritativeState));
        var snapshots = entries.Sum(entry => entry.Snapshots.Values.Sum(Bytes));
        var prompts = entries.Sum(entry => entry.Prompts.Values.Sum(Bytes));
        var total = state + snapshots + prompts;
        var metadata = entries.Sum(entry => (1 + entry.Snapshots.Count + entry.Prompts.Count)
            * (Bytes(entry.RuleInputs) + Bytes(entry.RulesEvidence ?? [])));
        output.WriteLine($"72 picks: state={state}, snapshots={snapshots}, prompts={prompts}, payloadBytes={total}, metadataJson={metadata}");
        Assert.InRange(total + metadata, 1, 5_000_000);
    }
}
