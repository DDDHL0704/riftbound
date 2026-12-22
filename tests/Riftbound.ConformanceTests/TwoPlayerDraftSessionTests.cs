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
    private static Run Room(bool mixed = false, bool rewind = false) => new(rewindAllowed: rewind, options: mixed
        ? MatchSessionOptions.ForSealed(null, null, 3, true, ["RAD", "SFD", "RAD", "OGN"])
        : MatchSessionOptions.ForSealed("OGN", null, 3, true));

    private static JsonElement Pick(ActionPromptDto prompt, int number, string id) =>
        JsonSerializer.SerializeToElement(new { cmdType = CommandTypes.DraftPick, pickNumber = number, copyId = id,
            promptId = prompt.PromptId, snapshotTick = prompt.SnapshotTick });

    private static ValueTask<ResolutionResult> Send(Run run, string player, string intent, JsonElement raw) =>
        run.Live.SubmitAsync(player, intent, GameCommandJsonMapper.Map(raw), raw, default);

    [Fact]
    public async Task PrivatePromptsStayOutOfReportsAndConcurrentSeatsAdvanceOneHand()
    {
        var run = Room(rewind: true);
        await run.Join("alice");
        await run.Join("bob");
        var seats = new[] { "alice", "bob" };
        foreach (var seat in seats)
        {
            var capture = await run.Live.CaptureIssuePromptAsync(seat, default);
            Assert.NotNull(capture);
            var prompt = capture.Value.Prompt;
            Assert.True(prompt.Actionable);
            Assert.Null(prompt.Candidates);
            Assert.Null(prompt.PromptId);
            Assert.Equal("轮抽第 1 手", prompt.Reason);
        }
        var commands = seats.Select(player => Pick(run.Live.PromptFor(player), 1, "1-2")).ToArray();
        var results = await Task.WhenAll(seats.Select((player, index) =>
            Send(run, player, "same-id", commands[index]).AsTask()));
        Assert.All(results, result => Assert.True(result.Accepted, result.ErrorMessage));
        Assert.Equal(2, run.State.Draft!.Number);
        Assert.All(run.State.Draft.Picks, picks => Assert.Single(picks));
        Assert.Null(SealedRoomPools.ViewError(run.State, run.Live.SnapshotFor("alice"), "alice"));
        Assert.NotNull(SealedRoomPools.ViewError(run.State, run.Live.SnapshotFor("alice"), "bob"));
        await RestoreAndCompare(run);
    }

    [Fact]
    public void RetiredSharedPoolCannotDeserializeAsAnUnpickedPassDraft()
    {
        const string retired = """{"firstPickSeat":"P1","cards":[],"picks":[]}""";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<PassDraft>(retired, Wire));
    }

    [Theory]
    [InlineData("alice", "bob")]
    [InlineData("bob", "alice")]
    public async Task BothPromptsSurviveEitherOrderAndOnlyOneSelectionPerSeatCommits(string first, string second)
    {
        var run = Room();
        await run.Join("alice");
        await run.Join("bob");
        var state = run.State;
        var chooser = state.SeriesState!.InitialPlayOrderChooserPlayerId;
        var early = await run.Live.SubmitAsync(chooser, "early", new ChoosePlayOrderCommand(true), null, default);
        Assert.Equal(ErrorCodes.PhaseNotAllowed, early.ErrorCode);
        var earlyDeck = new SubmitDeckCommand("", "", [], [], []);
        var submit = await run.Live.SubmitDeckAsync(first, "early-deck", earlyDeck, null, default);
        Assert.Equal(ErrorCodes.PhaseNotAllowed, submit.ErrorCode);
        Assert.False((await run.Live.ReadyAsync(first, "early-ready", null, default)).Accepted);
        var firstPrompt = run.Live.PromptFor(first);
        var prompt = run.Live.PromptFor(second);
        var one = Pick(firstPrompt, 1, "1-1");
        Assert.Equal(ErrorCodes.PromptExpired, (await Send(run, second, "other", one)).ErrorCode);
        Assert.Equal(ErrorCodes.InvalidTarget, (await Send(run, first, "wrong", Pick(firstPrompt, 1, "1-14"))).ErrorCode);
        Assert.Same(state, run.State);
        Assert.True((await Send(run, first, "one", one)).Accepted);
        var waiting = run.State;
        Assert.Equal(prompt.PromptId, run.Live.PromptFor(second).PromptId);
        Assert.Equal(ErrorCodes.PhaseNotAllowed, (await Send(run, first, "again", one)).ErrorCode);
        Assert.True((await Send(run, first, "one", one)).IsDuplicate);
        Assert.Same(waiting, run.State);
        var two = Pick(prompt, 1, "1-2");
        var alternative = Pick(prompt, 1, "1-3");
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
        Assert.Equal(ErrorCodes.PromptExpired, (await Send(run, second, "old", two)).ErrorCode);
        Assert.Equal(ErrorCodes.InvalidTarget, (await Send(run, second, "taken", Pick(next, 2, "1-1"))).ErrorCode);
        Assert.Same(winner.State, run.State);
        Assert.Equal(2, run.State.Draft!.Picks.Sum(p => p.Length));
        Assert.Equal(2, run.Journal.Entries.Count(entry => entry.Accepted && entry.CommandType == CommandTypes.DraftPick));
        await run.Cold();
        Assert.Equal(next.PromptId, run.Live.PromptFor(second).PromptId);
        Assert.True((await Send(run, second, "three", Pick(next, 2, "2-3"))).Accepted);
    }

    [Fact]
    public void WireRequiresExactlyOneChoiceAndItsPrompt()
    {
        var raw = JsonSerializer.SerializeToElement(new { cmdType = CommandTypes.DraftPick, pickNumber = 2, copyId = "2-8", promptId = "R:P1:2:4", snapshotTick = 4 });
        var pick = Assert.IsType<DraftPickCommand>(GameCommandJsonMapper.Map(raw));
        Assert.Equal(new DraftPickCommand(2, "2-8"), pick);
        Assert.True(TypedCommandInput.Capture(pick).TryRestore(out var restored));
        Assert.Equal(pick, restored);
        Assert.True(MatchRecoveryValidator.HasCanonicalRawPayload(CommandTypes.DraftPick, raw));
        foreach (var invalid in new[]
        {
            """{"cmdType":"DRAFT_PICK","pickNumber":2,"copyId":"2-8"}""",
            """{"cmdType":"DRAFT_PICK","pickNumber":2,"copyId":["2-8"],"promptId":"R:P1:2:4","snapshotTick":4}""",
            """{"cmdType":"DRAFT_PICK","pickNumber":2,"copyId":"2-8","copyId":"2-9","promptId":"R:P1:2:4","snapshotTick":4}""",
            """{"cmdType":"DRAFT_PICK","pickNumber":2,"copyId":"2-8","seat":"P1","promptId":"R:P1:2:4","snapshotTick":4}"""
        })
            Assert.Null(DraftPickCommand.Read(JsonSerializer.Deserialize<JsonElement>(invalid)));
        var missing = JsonSerializer.SerializeToElement(new { cmdType = CommandTypes.DraftPick, pickNumber = 2 });
        Assert.IsType<UnsupportedCommand>(GameCommandJsonMapper.Map(missing));
        Assert.False(MatchRecoveryValidator.HasCanonicalRawPayload(CommandTypes.DraftPick, missing));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DraftInstallsBothPoolsInOneCommandAndPlaysThroughBestOfThree(bool mixed)
    {
        var run = Room(mixed, rewind: true);
        await run.Join("alice");
        Assert.True(run.Live.SnapshotFor("alice").TwoPlayerDraft);
        Assert.Null(run.Live.SnapshotFor("alice").Draft);
        Assert.Null(run.Live.SnapshotFor("alice").SealedPool);
        Assert.Equal(["WAIT"], run.Live.PromptFor("alice").Actions);
        Assert.Empty(SealedRoomPools.Validate(run.State));
        await run.Join("bob");
        var sets = run.State.SessionOptions!.DraftSets!;
        var expected = new Dictionary<string, List<string>> { ["alice"] = [], ["bob"] = [] };
        var cursor = run.State.RngCursor;
        var chooser = run.State.SeriesState!.InitialPlayOrderChooserPlayerId;
        for (var number = 1; number <= 52; number++)
        {
            var a = run.Live.SnapshotFor("alice");
            var b = run.Live.SnapshotFor("bob");
            var prompts = expected.Keys.ToDictionary(player => player, run.Live.PromptFor);
            Assert.Null(ResolutionResult.BuildSpectatorSnapshot(run.State).Draft);
            foreach (var player in expected.Keys)
            {
                var snapshot = player == "alice" ? a : b;
                var draft = Assert.IsType<DraftDto>(snapshot.Draft);
                Assert.Equal(sets, snapshot.DraftSets);
                Assert.Null(snapshot.Series);
                Assert.Null(snapshot.Clock);
                Assert.Null(snapshot.SealedPool);
                Assert.Equal((number, 52, (number - 1) / 13 + 1, (number - 1) % 13 + 1),
                    (draft.PickNumber, draft.PicksPerPlayer, draft.PackNumber, draft.PickInPack));
                Assert.False(draft.Confirmed || draft.OpponentConfirmed);
                Assert.Equal(expected[player], draft.Picked.Select(c => c.CardNo));
                Assert.Equal(PassDeck.Current.Count(expected[player], false).MaxMainDeckCount, draft.MaxMainDeckCount);
                Assert.Equal(14 - draft.PickInPack, draft.Cards.Count);
                Assert.All(draft.Cards, c => Assert.Equal(sets[draft.PackNumber - 1], c.SetCode));
                var prompt = prompts[player];
                Assert.True(prompt.Actionable);
                Assert.Equal([CommandTypes.DraftPick], prompt.Actions);
                Assert.Equal(draft.Cards.Select(c => c.CopyId), Assert.Single(prompt.Candidates!).Sources!.Select(c => c.Id));
                var card = draft.Cards[0];
                expected[player].Add(card.CardNo);
                var raw = Pick(prompt, number, card.CopyId);
                var tick = run.State.Tick;
                var result = await Send(run, player, $"pick-{number}", raw);
                Assert.True(result.Accepted, result.ErrorMessage);
                Assert.Equal(tick + 1, result.State.Tick);
                Assert.Equal(cursor, result.State.RngCursor);
                Assert.Equal("DRAFT_PICKED", result.Events[0].Kind);
                Assert.Equal(["pickNumber", "seat"], result.Events[0].Payload.Keys.Order());
                Assert.Equal(run.State.Seats[player], result.Events[0].Payload["seat"]);
                Assert.Empty(SealedRoomPools.Validate(result.State));
                if (player == "alice")
                {
                    var own = result.Snapshots[player].Draft!;
                    Assert.True(own.Confirmed);
                    Assert.Equal(expected[player], own.Picked.Select(c => c.CardNo));
                    Assert.Equal(draft.Cards.Skip(1).Select(c => (c.CardNo, c.Foil)), own.Cards.Select(c => (c.CardNo, c.Foil)));
                    Assert.Equal(["WAIT"], run.Live.PromptFor(player).Actions);
                    Assert.Equal(MatchStateHasher.HashValue(b.Draft! with { OpponentConfirmed = true }),
                        MatchStateHasher.HashValue(result.Snapshots["bob"].Draft));
                }
                if (number == 52 && player == "bob")
                {
                    Assert.Equal(["DRAFT_PICKED", "DRAFT_COMPLETED"], result.Events.Select(item => item.Kind));
                    Assert.True((await Send(run, player, "pick-52", raw)).IsDuplicate);
                }
                else
                {
                    Assert.Single(result.Events);
                    Assert.Null(result.State.PlayerSealedPools);
                }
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
            Assert.Equal(52, selected.Count);
            var size = PassDeck.Current.Count(selected, true);
            Assert.Equal(size.TraitLimit, snapshot.SealedPool.TraitLimit);
            Assert.Equal(size.MaxMainDeckCount, snapshot.SealedPool.MaxMainDeckCount);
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
                await run.Act(player, new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck, deck.RuneDeck, deck.Battlefields));
            }
            await run.Act("alice", new ReadyCommand());
            await run.Act("bob", new ReadyCommand());
            Assert.Equal(MatchPhases.Mulligan, run.State.Phase);
            await run.Act(loser, new SurrenderCommand());
            Assert.Null(run.State.LastCompletedSeriesGame!.State.CompletedDraft);
            Assert.Equal(poolHash, MatchStateHasher.HashValue(run.State.PlayerSealedPools));
            Assert.Empty(SealedRoomPools.Validate(run.State));
        }
        Assert.Equal(sets, run.Live.SnapshotFor("alice").DraftSets);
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
        Assert.Equal(104, entries.Length);
        var state = entries.Sum(entry => Bytes(entry.AuthoritativeState));
        var snapshots = entries.Sum(entry => entry.Snapshots.Values.Sum(Bytes));
        var prompts = entries.Sum(entry => entry.Prompts.Values.Sum(Bytes));
        var total = state + snapshots + prompts;
        var metadata = entries.Sum(entry => (1 + entry.Snapshots.Count + entry.Prompts.Count)
            * (Bytes(entry.RuleInputs) + Bytes(entry.RulesEvidence ?? [])));
        output.WriteLine($"104 picks: state={state}, snapshots={snapshots}, prompts={prompts}, payloadBytes={total}, metadataJson={metadata}");
        Assert.InRange(total + metadata, 1, 5_000_000);
    }
}
