using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;
using Xunit;
using Run = Riftbound.ConformanceTests.SealedSubmittedOpeningTests.Run;

namespace Riftbound.ConformanceTests;

public sealed partial class TwoPlayerDraftSessionTests
{
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task RestoredPicksAndPrivateDecksSurviveTheGameBoundary()
    {
        var run = Room(mixed: true, rewind: true);
        await run.Join("alice");
        await RestoreAndCompare(run);
        Assert.Null(run.Live.SnapshotFor("alice").Draft);
        await run.Join("bob");
        for (var number = 1; number <= 72; number++)
        {
            var (player, raw) = NextPick(run.Live);
            var result = await Send(run, player, $"pick-{number}", raw);
            Assert.True(result.Accepted, result.ErrorMessage);
            if (number is not (2 or 4 or 71 or 72)) continue;
            Assert.Null(run.Live.SnapshotFor(player).RewindTargets);
            await RestoreAndCompare(run);
            var retry = await Send(run, player, $"pick-{number}", raw);
            Assert.True(retry.IsDuplicate && retry.Accepted);
            Assert.Equal(result.ServerTick, retry.ServerTick);
            Assert.Equal(number + 2, run.Journal.Entries.Count);
            if (number < 72)
                Assert.Equal(number + 1, run.Live.SnapshotFor(player).Draft!.PickNumber);
        }

        var completed = run.State;
        Assert.Null(completed.Draft);
        var completedDraft = Assert.IsType<CompletedDraft>(completed.CompletedDraft);
        // Another real opening with the same pack mix and first picker must not
        // authenticate this table's copies, even though all slot IDs still fit.
        var otherOpening = TwoPlayerDraft.Create(await OfficialCardCatalog.LoadRuntimeAsync(),
            completedDraft.FirstPickSeat == "P1" ? 2 : 1, completed.SessionOptions!);
        Assert.Equal(completedDraft.FirstPickSeat, otherOpening.FirstPickSeat);
        Assert.False(completedDraft.MatchesOpening(otherOpening));
        Assert.False(Candidate(completed).HasReusableSealedPools());
        Assert.NotNull(SealedRoomPools.OptionError(MatchSessionOptions.ForSealed(completed.SessionOptions!.SealedPacks!, 3)
            with { SealedPoolOverridesByPlayer = completed.PlayerSealedPools }));
        await run.Choose();
        await SubmitDeck(run, "alice");
        await RestoreAndCompare(run);
        var own = run.Live.SnapshotFor("alice");
        var other = run.Live.SnapshotFor("bob");
        var observer = ResolutionResult.BuildSpectatorSnapshot(run.State);
        Assert.NotNull(own.OpeningSetup!.OwnDeck);
        Assert.Null(other.OpeningSetup);
        Assert.Null(observer.OpeningSetup);
        Assert.Null(observer.SealedPool);
        Assert.Null(observer.Draft);
        Assert.Equal(MatchStateHasher.HashValue(SealedRoomPools.ViewFor(completed, "bob")),
            MatchStateHasher.HashValue(other.SealedPool));
        Assert.NotNull(SealedRoomPools.ViewError(run.State, own, "bob"));
        var submitted = Assert.Single(run.Journal.Entries[^1].Events);
        Assert.Equal("DECK_SUBMITTED", submitted.Kind);
        Assert.Equal(["battlefieldCount", "mainDeckCount", "playerId", "runeDeckCount"], submitted.Payload.Keys.Order());

        await SubmitDeck(run, "bob");
        await Ready(run);
        await run.Act("bob", new SurrenderCommand());
        await RestoreAndCompare(run);
        Assert.Equal(2, run.Live.SnapshotFor("alice").Series!.GameNumber);
        Assert.Equal(MatchStateHasher.HashValue(completed.PlayerSealedPools), MatchStateHasher.HashValue(run.State.PlayerSealedPools));
        Assert.Null(run.State.LastCompletedSeriesGame!.State.CompletedDraft);
        Assert.DoesNotContain(CommandTypes.DraftPick, run.Live.PromptFor("bob").Actions);
    }

    [Fact]
    public async Task ResumeUsesTheOriginalSeedAndOnlyRecordsNewPicks()
    {
        var run = Room();
        await run.Join("alice");
        await run.Join("bob");
        await PickThrough(run, 4);
        var baseline = run.Frame().AuthoritativeState! with { RoomId = "DRAFT-RESUMED" };
        Assert.True(Candidate(baseline).CanResume("bob"));
        Assert.False(Candidate(baseline).HasReusableSealedPools());
        var journal = new SealedSubmittedOpeningTests.Journal();
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), journal);
        var resumed = await registry.CreateDevelopmentResumeAsync(baseline.RoomId, baseline, default);
        foreach (var player in new[] { "alice", "bob" })
        {
            var seat = await resumed.EnsurePlayerAsync(player, default);
            Assert.Equal(run.State.Seats[player], seat.Seat);
            Assert.Equal(MatchStateHasher.HashValue(run.Live.SnapshotFor(player)), MatchStateHasher.HashValue(resumed.SnapshotFor(player)));
            Assert.NotEqual(run.Live.PromptFor(player).PromptId, resumed.PromptFor(player).PromptId);
        }

        var (actor, raw) = NextPick(resumed);
        Assert.Equal(5, resumed.SnapshotFor(actor).Draft!.PickNumber);
        var result = await resumed.SubmitAsync(actor, "pick-5", GameCommandJsonMapper.Map(raw), raw, default);
        Assert.True(result.Accepted, result.ErrorMessage);
        var entry = Assert.Single(journal.Entries);
        Assert.Equal(0, entry.StartedEventSequence);
        Assert.Equal(1, entry.CompletedEventSequence);
        await PickThrough(run, 5);
        Assert.Equal(MatchStateHasher.HashValue(run.State.Draft), MatchStateHasher.HashValue(result.State.Draft));
        Assert.Equal(run.State.Seed, entry.OpeningSeed);
    }

    [Fact]
    public async Task ReplayStartsAtOpeningAndFollowsOnlyTheRetainedBranch()
    {
        var run = Room(rewind: true);
        await run.Join("alice");
        await run.Join("bob");
        await PickThrough(run, 72);
        var poolHash = MatchStateHasher.HashValue(run.State.PlayerSealedPools);
        await run.Choose();
        await SubmitDeck(run, "alice");
        await SubmitDeck(run, "bob");
        await Ready(run);
        var opening = run.Journal.Entries[^1];
        var first = run.State.ActivePlayerId;
        var second = first == "alice" ? "bob" : "alice";
        await run.Act(first, new MulliganCommand(run.State.PlayerZones[first].Hand.Take(1).ToArray()));
        var original = run.Journal.Entries[^1];
        var targets = run.Live.SnapshotFor(second).RewindTargets!;
        Assert.All(targets, target => Assert.True(target.Step > opening.StartedEventSequence));
        await run.Act(second, new RequestRewindCommand(original.StartedEventSequence + 1));
        await run.Act(first, new AcceptRewindCommand(run.Live.SnapshotFor(first).RewindRequest!.RequestStep));
        await run.Act(first, new MulliganCommand([]));
        var alternate = run.Journal.Entries[^1];
        await run.Act(second, new SurrenderCommand());
        var end = run.Journal.Entries[^1];
        Assert.Equal(poolHash, MatchStateHasher.HashValue(run.State.PlayerSealedPools));
        await RestoreAndCompare(run);

        var waiting = ResolutionResult.BuildViewingFrame(end.AuthoritativeState, end.Events, 2, end.CompletedTick);
        Assert.Equal("betweenGames", waiting.Phase);
        Assert.Null(waiting.Snapshot);
        Assert.Empty(waiting.Events);

        // The replay index requires the entire finished series, including pregame batches.
        await run.Choose();
        await SubmitDeck(run, "alice");
        await SubmitDeck(run, "bob");
        await Ready(run);
        var secondOpening = run.Journal.Entries[^1];
        await run.Act(second, new SurrenderCommand());
        var terminal = run.Journal.Entries[^1];
        Assert.Equal(MatchStatuses.Finished, terminal.AuthoritativeState.Status);
        var entries = run.Journal.Entries;
        var commands = entries.Select(e => new ReplayCommandSpan(e.CommandType, e.Accepted, e.CompletedTick,
            e.StartedEventSequence, e.CompletedEventSequence));
        var events = entries.SelectMany(e => e.Events.Select((item, i) => new ReplayEventHeader(
            e.StartedEventSequence + i + 1, item.Kind, item.Payload.GetValueOrDefault("gameNumber") as int?,
            item.Payload.GetValueOrDefault("targetStep") as long?, item.Payload.GetValueOrDefault("skipped") as bool?,
            item.Payload.GetValueOrDefault("winnerPlayerId") as string)));
        var index = MatchReplayIndex.Read(end.RoomId, NullLogger.Instance, commands, events, terminal.CompletedEventSequence);
        Assert.Null(index.ErrorCode);
        var games = Assert.IsAssignableFrom<IReadOnlyList<ReplayGameIndex>>(index.Value);
        Assert.Equal([1, 2], games.Select(game => game.GameNumber));
        CheckFrames(games[0], [opening, alternate, end]);
        CheckFrames(games[1], [secondOpening, terminal]);
    }

    private static void CheckFrames(ReplayGameIndex game, MatchJournalEntry[] retained)
    {
        Assert.Equal(ReplayStartKind.Opening, game.StartKind);
        Assert.Equal(retained.Select(e => e.StartedEventSequence), game.Frames.Select(f => f.StartedEventSequence));
        Assert.Contains(retained[0].Events, item => item.Kind == "MATCH_STARTED");
        for (var index = 0; index < retained.Length; index++)
        {
            var entry = retained[index];
            var checkpoint = new ReplayCheckpoint(entry.CompletedTick, entry.CompletedEventSequence, entry.AuthoritativeState);
            var board = RoomMatchSeries.EventState(entry.AuthoritativeState);
            foreach (var viewer in new string?[] { null, "alice", "bob" })
            {
                var frame = Assert.IsType<ViewingFrameDto>(ReplayRead.Frame(entry.RoomId, NullLogger.Instance,
                    game, index, checkpoint, entry.Events, viewer).Value);
                var json = JsonSerializer.Serialize(frame, Wire);
                Assert.DoesNotContain(frame.Events, item => item.Kind.StartsWith("DRAFT_", StringComparison.Ordinal));
                foreach (var key in new[] { "draft", "copyId", "sealedPool", "openingSetup", "mainDeck", "sideboard",
                    "promptId", "rawCommand", "seed" })
                    Assert.DoesNotContain($"\"{key}\":", json);
                foreach (var seat in frame.Snapshot!.Table.Players)
                {
                    var zones = board.PlayerZones[seat.PlayerId];
                    Assert.Equal(seat.PlayerId == viewer ? zones.Hand : [], seat.Zones.Hand);
                    var hidden = zones.MainDeck.Concat(zones.RuneDeck).Concat(seat.PlayerId == viewer ? [] : zones.Hand);
                    Assert.All(hidden, id => Assert.DoesNotContain(JsonSerializer.Serialize(id, Wire), json));
                }
            }
        }
    }

    private static DevelopmentMatchCandidate Candidate(MatchState state) =>
        new(state.RoomId, state.Status, DateTimeOffset.UtcNow, state,
            state.Seats.Select(seat => new DevelopmentMatchPlayer(seat.Key, seat.Value)).ToArray(), null);

    private static (string Player, JsonElement Raw) NextPick(IMatchSession session)
    {
        var draft = session.SnapshotFor("alice").Draft!;
        var player = draft.ActiveSeat == "P1" ? "alice" : "bob";
        var prompt = session.PromptFor(player);
        return (player, Pick(prompt, draft.PickNumber, Assert.Single(prompt.Candidates!).Sources![0].Id));
    }

    private static async Task PickThrough(Run run, int last)
    {
        while (run.State.Draft is { } draft && draft.Picks.Length < last)
        {
            var (player, raw) = NextPick(run.Live);
            await run.Act(player, GameCommandJsonMapper.Map(raw), raw);
        }
    }

    private static async Task SubmitDeck(Run run, string player)
    {
        var deck = await SealedSubmittedOpeningTests.Deck(run.State.PlayerSealedPools![player], false, false, 1);
        await run.Act(player, new SubmitDeckCommand("", "", deck.MainDeck, deck.RuneDeck, deck.Battlefields));
    }

    private static async Task Ready(Run run)
    {
        await run.Act("alice", new ReadyCommand());
        await run.Act("bob", new ReadyCommand());
        Assert.Equal(MatchPhases.Mulligan, run.State.Phase);
    }

    private static async Task RestoreAndCompare(Run run)
    {
        async Task<string> Views(MatchState state)
        {
            var views = new List<object> { ResolutionResult.BuildSpectatorSnapshot(state) };
            foreach (var player in run.State.Seats.Keys)
            {
                views.Add(run.Live.SnapshotFor(player));
                views.Add(run.Live.PromptFor(player));
                views.Add(await run.Live.ReadEventHistoryAsync(player, 0, 100, default));
            }
            return MatchStateHasher.HashValue(JsonSerializer.SerializeToElement(views, Wire));
        }
        var live = await Views(run.State);
        await run.Cold();
        Assert.Equal(live, await Views(run.Frame().AuthoritativeState!));
    }
}
