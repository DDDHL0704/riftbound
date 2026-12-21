using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;
using Xunit;
using Run = Riftbound.ConformanceTests.SealedSubmittedOpeningTests.Run;

namespace Riftbound.ConformanceTests;

public sealed class MatchReplayIndexTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FinalBranchKeepsOriginalCheckpointsAndMatchesLiveHistory(bool undo)
    {
        var run = await StartRoom(MatchSessionOptions.ForOpeningRule(OpeningRules.Standard));
        await RegisterDecks(run);
        var opening = await Ready(run);
        var first = run.State.ActivePlayerId;
        var second = first == "alice" ? "bob" : "alice";
        await run.Act(first, new MulliganCommand(run.State.PlayerZones[first].Hand.Take(2).ToArray()));
        var original = run.Journal.Entries[^1];
        await Rewind(run, second, first, original);
        var agreement = run.Journal.Entries[^1];
        await run.Act(first, new MulliganCommand([]));
        var alternative = run.Journal.Entries[^1];
        if (undo) await Rewind(run, second, first, agreement);
        await run.Act(second, new SurrenderCommand());
        var terminal = run.Journal.Entries[^1];

        var game = Assert.Single(Index(run.Journal.Entries));
        Assert.Equal(ReplayStartKind.Opening, game.StartKind);
        Assert.Equal(first, game.WinnerPlayerId);
        Assert.Equal([Position(opening), Position(undo ? original : alternative), Position(terminal)], game.Frames);
        Assert.True(terminal.CompletedTick > terminal.AuthoritativeState.Tick);
        Assert.Equal(terminal.CompletedTick, Frame(game, 2, terminal).Snapshot!.Tick);
        Assert.True(opening.Events.Count > 1);

        var history = await run.Live.ReadEventHistoryAsync(first, 0, 100, default);
        var byStep = history.Batches.ToDictionary(message => message.EventPosition!.Step);
        var live = new List<long>();
        for (var step = history.HeadStep; step != 0; step = byStep[step].EventPosition!.PreviousStep)
        {
            var events = Assert.IsAssignableFrom<IReadOnlyList<GameEvent>>(byStep[step].Payload);
            if (!events.Any(e => e.Kind is "MATCH_REWOUND" or "REWIND_REQUESTED"))
                live.Add(step);
            if (step == opening.StartedEventSequence + 1) break;
        }
        live.Reverse();
        Assert.Equal(live, game.Frames.Select(frame => frame.StartedEventSequence + 1));
    }

    [Fact]
    public async Task ReopeningAfterRewindDropsTheOriginalOpeningAndNegotiation()
    {
        var run = await StartRoom(MatchSessionOptions.ForOpeningRule(OpeningRules.Standard));
        await RegisterDecks(run);
        var original = await Ready(run);
        await Rewind(run, "alice", "bob", original);
        Assert.Equal(MatchStatuses.Seating, run.State.Status);
        await run.Act("bob", new ReadyCommand());
        var replacement = run.Journal.Entries[^1];
        Assert.Contains(replacement.Events, e => e.Kind == "MATCH_STARTED");

        var step = replacement.StartedEventSequence + 1;
        await run.Act("alice", new RequestRewindCommand(step));
        var pending = run.Live.SnapshotFor("bob").RewindRequest!;
        await run.Act("bob", new RejectRewindCommand(pending.RequestStep));
        await run.Act("alice", new RequestRewindCommand(step));
        pending = run.Live.SnapshotFor("alice").RewindRequest!;
        await run.Act("alice", new CancelRewindCommand(pending.RequestStep));
        await run.Act("alice", new SurrenderCommand());

        var game = Assert.Single(Index(run.Journal.Entries));
        Assert.Equal([Position(replacement), Position(run.Journal.Entries[^1])], game.Frames);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SeriesKeepsTheWinningBatchInItsOwnGame(bool sealedDeck, bool threeGames)
    {
        var run = await StartRoom(sealedDeck ? MatchSessionOptions.ForSealed("OGN", 3)
            : MatchSessionOptions.ForConstructedSeries());
        string[] losers = threeGames ? ["bob", "alice", "bob"] : ["bob", "bob"];
        var openings = new List<MatchJournalEntry>();
        var finishes = new List<MatchJournalEntry>();
        foreach (var loser in losers)
        {
            openings.Add(await OpenSeriesGame(run, sealedDeck));
            await run.Act(loser, new SurrenderCommand());
            finishes.Add(run.Journal.Entries[^1]);
        }

        Assert.Equal(MatchStatuses.Finished, run.State.Status);
        var games = Index(run.Journal.Entries);
        Assert.Equal(losers.Length, games.Count);
        for (var i = 0; i < games.Count; i++)
        {
            var game = games[i];
            Assert.Equal(i + 1, game.GameNumber);
            Assert.Equal(ReplayStartKind.Opening, game.StartKind);
            var archive = finishes[i].AuthoritativeState.LastCompletedSeriesGame!;
            Assert.Equal(game.GameNumber, archive.GameNumber);
            Assert.Equal(archive.State.WinnerPlayerId, game.WinnerPlayerId);
            Assert.Equal([Position(openings[i]), Position(finishes[i]) with { UseCompletedSeriesGame = true }], game.Frames);
            var opening = Frame(game, 0, openings[i]);
            Assert.Equal("playing", opening.Phase);
            Assert.Equal(i, opening.Wins!.Values.Sum());
            var end = Frame(game, 1, finishes[i]);
            Assert.Equal(i + 1, end.GameNumber);
            Assert.Equal(i + 1, end.Wins!.Values.Sum());
            Assert.Equal(i + 1 == games.Count ? "matchEnded" : "gameEnded", end.Phase);
            Assert.Equal(3, end.Snapshot!.BestOf);
            Assert.Equal(sealedDeck ? MatchFormats.Sealed : MatchFormats.Constructed, end.Snapshot.Format);
            Assert.Equal(archive.State.WinnerPlayerId, end.Snapshot.Timing["winnerPlayerId"]);
            var winKind = i + 1 == games.Count ? "MATCH_WON" : "GAME_WON";
            var lines = end.Events.Where(e => e.Kind is "PLAYER_SURRENDERED" or "GAME_WON" or "MATCH_WON"
                or "SERIES_GAME_COMPLETED").ToArray();
            Assert.Equal(new[] { "PLAYER_SURRENDERED", winKind, "SERIES_GAME_COMPLETED" }, lines.Select(e => e.Kind));
            Assert.Equal($"{losers[i]} 认输", lines[0].Description);
            Assert.Equal(losers[i], lines[0].Payload["playerId"]);
            Assert.Contains(game.WinnerPlayerId!, lines[1].Description);
            Assert.Equal("单局结果已记入比赛", lines[2].Description);
            Assert.NotEqual(lines[1].Description, lines[2].Description);
            Assert.DoesNotContain(finishes[i].Events, e => e.Kind == "PLAYER_SURRENDERED");
            if (i + 1 < games.Count)
            {
                var waiting = ResolutionResult.BuildViewingFrame(finishes[i].AuthoritativeState, finishes[i].Events,
                    i + 2, finishes[i].CompletedTick);
                Assert.Equal("betweenGames", waiting.Phase);
                Assert.Null(waiting.Snapshot);
                Assert.Empty(waiting.Events);
            }
        }
    }

    [Fact]
    public async Task UnplayedPenaltyCountsButHasNoFrames()
    {
        var run = await StartRoom(MatchSessionOptions.ForSealed("OGN", 3));
        var judge = Assert.IsAssignableFrom<IMatchTournamentAdjudicator>(run.Live);
        var penalty = await judge.ApplyGameLossAsync("first-penalty", new(1, "bob"), default);
        Assert.True(penalty.Accepted, penalty.ErrorMessage);
        var opening = await OpenSeriesGame(run, sealedDeck: true);
        await run.Act("bob", new SurrenderCommand());

        var games = Index(run.Journal.Entries);
        Assert.Equal(2, games.Count);
        Assert.Equal(ReplayStartKind.Skipped, games[0].StartKind);
        Assert.Equal("alice", games[0].WinnerPlayerId);
        Assert.Empty(games[0].Frames);
        Assert.Equal(2, games[1].GameNumber);
        Assert.Equal(Position(opening), games[1].Frames[0]);
    }

    [Fact]
    public async Task MidGameResumeStartsAtTheImportedBoardWithoutReusingThePreviousRoom()
    {
        var run = await StartRoom(MatchSessionOptions.ForConstructedSeries());
        await OpenSeriesGame(run, sealedDeck: false);
        await run.Act("bob", new SurrenderCommand());
        await OpenSeriesGame(run, sealedDeck: false);
        const string room = "REPLAY-RESUME";
        var archive = run.State.LastCompletedSeriesGame!;
        var imported = run.State with
        {
            RoomId = room,
            LastCompletedSeriesGame = archive with { State = archive.State with { RoomId = room } }
        };
        var journal = new SealedSubmittedOpeningTests.Journal();
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), journal);
        var resumed = await registry.CreateDevelopmentResumeAsync(room, imported, default);
        await resumed.EnsurePlayerAsync("alice", default);
        await resumed.EnsurePlayerAsync("bob", default);
        var result = await resumed.SubmitAsync("bob", "finish", new SurrenderCommand(), null, default);
        Assert.True(result.Accepted, result.ErrorMessage);
        Assert.Equal(MatchStatuses.Finished, result.State.Status);

        var games = Index(journal.Entries, new(imported.Tick, true, imported.SeriesState!.Games));
        Assert.Equal(ReplayStartKind.Unavailable, games[0].StartKind);
        Assert.Empty(games[0].Frames);
        Assert.Equal(2, games[1].GameNumber);
        Assert.Equal(ReplayStartKind.Resumed, games[1].StartKind);
        Assert.Equal([new ReplayFramePosition(imported.Tick, 0, 0),
            Position(Assert.Single(journal.Entries)) with { UseCompletedSeriesGame = true }], games[1].Frames);
    }

    [Fact]
    public async Task MissingTailIsNotReplacedByTheLastAvailableFrame()
    {
        var run = await StartRoom(MatchSessionOptions.ForOpeningRule(OpeningRules.Standard));
        await RegisterDecks(run);
        await Ready(run);
        await run.Act("bob", new SurrenderCommand());
        var journal = run.Journal.Entries;
        var last = journal[^1].CompletedEventSequence;
        var room = run.State.RoomId;
        var log = new ReplayLogs();
        var game = Assert.Single(Index(journal));
        Unavailable(MatchReplayIndex.Read(room, log, Commands(journal), Events(journal).SkipLast(1), last));
        Unavailable(MatchReplayIndex.Read(room, log, Commands(journal).SkipLast(1), Events(journal), last));
        Unavailable(ReplayRead.Frame(room, log, game, 1, null, journal[^1].Events));
        Unavailable(ReplayRead.Frame(room, log, game, 1, Checkpoint(journal[^1]), []));
        // Both READY actions have the same tick, but only the latter opened the game.
        Assert.Equal(journal[^3].CompletedTick, journal[^2].CompletedTick);
        Unavailable(ReplayRead.Frame(room, log, game, 0, Checkpoint(journal[^3]), journal[^2].Events));
        Assert.Equal(5, log.Messages.Count);
        Assert.All(log.Messages, message =>
        {
            Assert.Contains(room, message);
            Assert.Contains("REPLAY_INCONSISTENT", message);
            Assert.DoesNotContain("alice", message);
            Assert.DoesNotContain("bob", message);
        });
        Assert.Contains("index", log.Messages[0]);
        Assert.Contains("frame", log.Messages[2]);

        static void Unavailable<T>(ReplayReadResult<T> result) where T : class
        {
            Assert.Null(result.Value);
            Assert.Equal("REPLAY_INCONSISTENT", result.ErrorCode);
            Assert.Equal("这场回放不可用", result.Message);
        }
    }

    [Fact]
    public async Task MissingSeriesFieldIsIncompatibleAndMissingArchiveCannotUseTheNextBoard()
    {
        var run = await StartRoom(MatchSessionOptions.ForConstructedSeries());
        await OpenSeriesGame(run, sealedDeck: false);
        await run.Act("bob", new SurrenderCommand());
        var terminal = run.Journal.Entries[^1];
        await OpenSeriesGame(run, sealedDeck: false);
        await run.Act("bob", new SurrenderCommand());
        var journal = run.Journal.Entries;
        var log = new ReplayLogs();
        var missingNumber = Events(journal).Select(row => row.Kind == "SERIES_GAME_COMPLETED"
            ? row with { GameNumber = null } : row);
        var result = MatchReplayIndex.Read(run.State.RoomId, log, Commands(journal), missingNumber, journal[^1].CompletedEventSequence);
        Assert.Null(result.Value);
        Assert.Equal("REPLAY_INCOMPATIBLE", result.ErrorCode);
        Assert.Equal("版本不兼容", result.Message);
        Assert.Contains(run.State.RoomId, Assert.Single(log.Messages));
        var game = Index(journal)[0];
        var checkpoint = Checkpoint(terminal);
        var missing = ReplayRead.Frame(run.State.RoomId, log, game, 1,
            checkpoint with { State = checkpoint.State with { LastCompletedSeriesGame = null } }, terminal.Events);
        Assert.Null(missing.Value);
        Assert.Equal("REPLAY_INCONSISTENT", missing.ErrorCode);
        var forbidden = ReplayRead.Frame(run.State.RoomId, log, game, 1, checkpoint,
            terminal.Events, "outsider");
        Assert.Null(forbidden.Value);
        Assert.Equal("REPLAY_VIEW_FORBIDDEN", forbidden.ErrorCode);
    }

    private sealed class ReplayLogs : ILogger
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? error,
            Func<TState, Exception?, string> formatter)
        {
            Assert.Null(error);
            Assert.Equal(LogLevel.Warning, level);
            Messages.Add(formatter(state, error));
        }
    }

    private static ReplayCheckpoint Checkpoint(MatchJournalEntry entry) =>
        new(entry.CompletedTick, entry.CompletedEventSequence, entry.AuthoritativeState);

    private static ViewingFrameDto Frame(ReplayGameIndex game, int index, MatchJournalEntry entry) =>
        Assert.IsType<ViewingFrameDto>(ReplayRead.Frame(entry.RoomId, NullLogger.Instance, game, index,
            Checkpoint(entry), entry.Events, clock: entry.Clock).Value);

    internal static async Task<(ReplayGameIndex Game, MatchJournalEntry Opening, MatchJournalEntry Final)> FinishedOpening()
    {
        var run = await StartRoom(MatchSessionOptions.ForOpeningRule(OpeningRules.Standard));
        await RegisterDecks(run);
        var opening = await Ready(run);
        await run.Act("bob", new SurrenderCommand());
        return (Assert.Single(Index(run.Journal.Entries)), opening, run.Journal.Entries[^1]);
    }

    private static async Task<Run> StartRoom(MatchSessionOptions options)
    {
        var run = new Run(options: options, rewindAllowed: true);
        await run.Join("alice");
        await run.Join("bob");
        return run;
    }

    private static async Task RegisterDecks(Run run)
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var deck = PreconstructedDeckCatalog.Build(catalog, OfficialDeckFormat.ChinaStandard20260724)[0].Decklist;
        foreach (var player in new[] { "alice", "bob" })
            await run.Act(player, new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
                deck.MainDeck, deck.RuneDeck, deck.Battlefields));
    }

    private static async Task<MatchJournalEntry> OpenSeriesGame(Run run, bool sealedDeck)
    {
        await run.Choose();
        if (!sealedDeck && run.State.PlayerDecklists.Count == 0) await RegisterDecks(run);
        foreach (var player in new[] { "alice", "bob" })
        {
            if (sealedDeck)
            {
                var deck = await SealedSubmittedOpeningTests.Deck(run.State.PlayerSealedPools![player], false, false, 1);
                await run.Act(player, new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
                    deck.MainDeck, deck.RuneDeck, deck.Battlefields));
            }
            else
            {
                var choice = Assert.Single(run.Live.PromptFor(player).Candidates!,
                    candidate => candidate.Action == CommandTypes.ChooseSeriesBattlefield);
                await run.Act(player, new ChooseSeriesBattlefieldCommand(choice.Sources![0].Id));
            }
        }
        return await Ready(run);
    }

    private static async Task<MatchJournalEntry> Ready(Run run)
    {
        await run.Act("alice", new ReadyCommand());
        var first = run.Journal.Entries[^1];
        await run.Act("bob", new ReadyCommand());
        var opening = run.Journal.Entries[^1];
        Assert.Equal(first.CompletedTick, opening.CompletedTick);
        Assert.Contains(opening.Events, item => item.Kind == "MATCH_STARTED");
        return opening;
    }

    private static async Task Rewind(Run run, string requester, string responder, MatchJournalEntry target)
    {
        await run.Act(requester, new RequestRewindCommand(target.StartedEventSequence + 1));
        var request = run.Live.SnapshotFor(responder).RewindRequest!;
        await run.Act(responder, new AcceptRewindCommand(request.RequestStep));
    }

    private static ReplayFramePosition Position(MatchJournalEntry entry) =>
        new(entry.CompletedTick, entry.StartedEventSequence, entry.CompletedEventSequence);

    private static IReadOnlyList<ReplayGameIndex> Index(List<MatchJournalEntry> entries, ReplayBaseline? baseline = null) =>
        Assert.IsAssignableFrom<IReadOnlyList<ReplayGameIndex>>(MatchReplayIndex.Read(entries[0].RoomId,
            NullLogger.Instance, Commands(entries), Events(entries), entries[^1].CompletedEventSequence, baseline).Value);

    private static IEnumerable<ReplayCommandSpan> Commands(List<MatchJournalEntry> entries) =>
        entries.Select(entry => new ReplayCommandSpan(entry.CommandType, entry.Accepted, entry.CompletedTick,
            entry.StartedEventSequence, entry.CompletedEventSequence));

    private static IEnumerable<ReplayEventHeader> Events(List<MatchJournalEntry> entries) =>
        entries.SelectMany(entry => entry.Events.Select((item, index) => new ReplayEventHeader(
            entry.StartedEventSequence + index + 1, item.Kind, item.Payload.GetValueOrDefault("gameNumber") as int?,
            item.Payload.GetValueOrDefault("targetStep") as long?, item.Payload.GetValueOrDefault("skipped") as bool?,
            item.Payload.GetValueOrDefault("winnerPlayerId") as string)));
}
