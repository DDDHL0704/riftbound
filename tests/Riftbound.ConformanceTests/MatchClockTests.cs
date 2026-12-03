using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class MatchClockTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task NormalOpeningAndTurnsFollowTheActionablePromptsAndFreezeAtGameEnd()
    {
        var time = new TestClock();
        var opening = await OpenAsync(new CoreRuleEngine(), time);
        var session = opening.Session;
        var first = opening.Started.State.ActivePlayerId;
        var second = opening.Started.State.OpeningSecondActionPlayerId!;
        AssertLiveClock(first, 0, 0, 0);

        time.Advance(1300);
        AssertLiveClock(first, 1300, 0, 1300);
        var rejected = await session.SubmitAsync(second, "early", new MulliganCommand([]), null, default);
        Assert.False(rejected.Accepted);
        AssertLiveClock(first, 1300, 0, 1300);

        await ActAsync(session, first, "first", new MulliganCommand([]));
        AssertLiveClock(second, 1300, 0, 1300);
        time.Advance(2400);
        await ActAsync(session, second, "second", new MulliganCommand([]));
        AssertLiveClock(first, 1300, 2400, 3700);
        time.Advance(3100);
        var endTurn = await ActAsync(session, first, "turn", new EndTurnCommand());
        AssertLiveClock(second, 4400, 2400, 6800);

        // A repeated intent returns its original clock and leaves the current interval alone.
        time.Advance(700);
        var duplicate = await ActAsync(session, first, "turn", new EndTurnCommand());
        Assert.Equal(endTurn.Snapshots[first].Clock, duplicate.Snapshots[first].Clock);
        var finished = await ActAsync(session, second, "done", new SurrenderCommand());
        var final = Assert.IsType<MatchClockDto>(finished.Snapshots[first].Clock);
        Assert.False(final.MatchRunning);
        Assert.Empty(final.RunningPlayerIds);
        Assert.Equal(4400, final.PlayerElapsedMs[first]);
        Assert.Equal(3100, final.PlayerElapsedMs[second]);
        Assert.Equal(7500, final.MatchElapsedMs);
        time.Advance(60_000);
        Assert.Equal(final, session.SnapshotFor(first).Clock);
        Assert.Equal(final, session.SnapshotFor(second).Clock);
        Assert.Equal(time.GetUtcNow().AddMinutes(-1), final.AsOfUtc);

        void AssertLiveClock(string actor, long firstMs, long secondMs, long matchMs)
        {
            foreach (var viewer in new[] { first, second })
            {
                var snapshot = session.SnapshotFor(viewer);
                var prompt = session.PromptFor(viewer);
                Assert.Equal(snapshot.Tick, prompt.SnapshotTick);
                Assert.Equal(viewer == actor, prompt.Actionable);
                var clock = Assert.IsType<MatchClockDto>(snapshot.Clock);
                Assert.Equal(new[] { actor }, clock.RunningPlayerIds);
                Assert.True(clock.MatchRunning);
                Assert.Equal(firstMs, clock.PlayerElapsedMs[first]);
                Assert.Equal(secondMs, clock.PlayerElapsedMs[second]);
                Assert.Equal(matchMs, clock.MatchElapsedMs);
                Assert.Equal(time.GetUtcNow(), clock.AsOfUtc);
            }
        }
    }

    [Fact]
    public async Task BothActionablePromptsRunAndAutomaticResolutionPausesBothPlayerClocks()
    {
        var time = new TestClock();
        var engine = new PromptEngine();
        var opening = await OpenAsync(engine, time);
        var session = opening.Session;
        var first = opening.Started.State.ActivePlayerId;
        var second = opening.Started.State.OpeningSecondActionPlayerId!;

        // The normal opening is sequential. Use a two-prompt result to exercise a simultaneous choice.
        engine.Project = result => result with
        {
            Prompts = result.Prompts.ToDictionary(pair => pair.Key,
                pair => pair.Value with { Actionable = true })
        };
        time.Advance(500);
        await ActAsync(session, first, "first", new MulliganCommand([]));
        time.Advance(1200);
        var both = Assert.IsType<MatchClockDto>(session.SnapshotFor(first).Clock);
        Assert.Equal(new[] { "alice", "bob" }, both.RunningPlayerIds);
        Assert.Equal(1700, both.PlayerElapsedMs[first]);
        Assert.Equal(1200, both.PlayerElapsedMs[second]);

        engine.Project = result =>
        {
            time.Advance(4200);
            var resolving = Assert.IsType<MatchClockDto>(session.SnapshotFor(second).Clock);
            Assert.Empty(resolving.RunningPlayerIds);
            Assert.Equal(1700, resolving.PlayerElapsedMs[first]);
            Assert.Equal(1200, resolving.PlayerElapsedMs[second]);
            Assert.Equal(5900, resolving.MatchElapsedMs);
            return result;
        };
        var settled = await ActAsync(session, second, "second", new MulliganCommand([]));
        var after = Assert.IsType<MatchClockDto>(settled.Snapshots[first].Clock);
        Assert.Equal(1700, after.PlayerElapsedMs[first]);
        Assert.Equal(1200, after.PlayerElapsedMs[second]);
        Assert.Equal(5900, after.MatchElapsedMs);
        Assert.Equal(new[] { first }, after.RunningPlayerIds);
    }

    [Fact]
    public async Task ColdRecoveryResumesFromTheSavedTotalsAndReplayKeepsEachRecordedTime()
    {
        var time = new TestClock();
        var engine = new CoreRuleEngine();
        var opening = await OpenAsync(engine, time);
        var first = opening.Started.State.ActivePlayerId;
        var second = opening.Started.State.OpeningSecondActionPlayerId!;
        time.Advance(800);
        var before = await ActAsync(opening.Session, first, "first", new MulliganCommand([]));
        var saved = Assert.IsType<MatchClockDto>(before.Snapshots[first].Clock);
        var frame = Frame(opening.Journal, before.State);

        time.Advance(300_000);
        var cold = await new InMemoryMatchSessionRegistry(engine, opening.Journal,
                new RecoveryStore(frame), NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, timeProvider: time)
            .GetOrCreateAsync(frame.RoomId, default);
        var resumed = Assert.IsType<MatchClockDto>(cold.SnapshotFor(first).Clock);
        Assert.Equal(saved.PlayerElapsedMs.OrderBy(pair => pair.Key), resumed.PlayerElapsedMs.OrderBy(pair => pair.Key));
        Assert.Equal(saved.RunningPlayerIds, resumed.RunningPlayerIds);
        Assert.Equal(saved.MatchElapsedMs, resumed.MatchElapsedMs);
        Assert.Equal(time.GetUtcNow(), resumed.AsOfUtc);

        time.Advance(2100);
        var after = await ActAsync(cold, second, "second", new MulliganCommand([]));
        var final = Assert.IsType<MatchClockDto>(after.Snapshots[second].Clock);
        Assert.Equal(800, final.PlayerElapsedMs[first]);
        Assert.Equal(2100, final.PlayerElapsedMs[second]);
        Assert.Equal(2900, final.MatchElapsedMs);
        await AssertReplayClock(frame, saved);
        await AssertReplayClock(Frame(opening.Journal, after.State), final);

        async Task AssertReplayClock(MatchRecoveryFrame replayFrame, MatchClockDto expected)
        {
            MatchSession? replay = null;
            Assert.Empty(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(replayFrame, engine, default,
                session => replay = session));
            var serialized = JsonSerializer.Serialize(expected, Json);
            Assert.Equal(serialized, JsonSerializer.Serialize(replay!.SnapshotFor(first).Clock, Json));
            Assert.Equal(serialized, JsonSerializer.Serialize(replayFrame.SpectatorReplayFrame!.SpectatorSnapshot.Clock, Json));
        }
    }

    private static async Task<(MatchSession Session, ResolutionResult Started, Journal Journal)> OpenAsync(
        IRuleEngine engine, TestClock time)
    {
        var journal = new Journal();
        var session = new MatchSession("match-clock", engine, journal, NoopMatchPlayerStore.Instance,
            MatchSessionOptions.Default, time);
        await session.EnsurePlayerAsync("alice", default);
        await session.EnsurePlayerAsync("bob", default);

        var catalog = await OfficialCardCatalog.LoadDefaultAsync();
        var deck = PreconstructedDeckCatalog.Build(catalog).First().Decklist;
        var submission = new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
            deck.MainDeck, deck.RuneDeck, deck.Battlefields);
        foreach (var player in new[] { "alice", "bob" })
            Assert.True((await session.SubmitDeckAsync(player, "deck", submission, null, default)).Accepted);
        Assert.True((await session.ReadyAsync("alice", "ready", null, default)).Accepted);
        Assert.Null(session.SnapshotFor("alice").Clock);
        time.Advance(10_000);
        var started = await session.ReadyAsync("bob", "ready", null, default);
        Assert.True(started.Accepted, started.ErrorMessage);
        Assert.Equal(MatchPhases.Mulligan, started.State.Phase);
        return (session, started, journal);
    }

    private static async Task<ResolutionResult> ActAsync(IMatchSession session, string actor, string id, GameCommand command)
    {
        var result = await session.SubmitAsync(actor, id, command, null, default);
        Assert.True(result.Accepted, result.ErrorMessage);
        return result;
    }

    private static MatchRecoveryFrame Frame(Journal journal, MatchState state)
    {
        var last = journal.Entries[^1];
        var commands = journal.Entries.Select(entry => new RecoveredCommand(entry.PlayerId, entry.ClientIntentId,
            entry.CommandType, entry.RawCommand, entry.StartedTick, entry.CompletedTick,
            entry.StartedEventSequence, entry.CompletedEventSequence, entry.Accepted, entry.ErrorMessage)
        {
            TypedCommand = entry.TypedCommand,
            ErrorCode = entry.ErrorCode,
            RuleInputs = entry.RuleInputs,
            Clock = entry.Clock
        }).ToArray();
        commands = JsonSerializer.Deserialize<RecoveredCommand[]>(JsonSerializer.Serialize(commands, Json), Json)!;
        var events = journal.Entries.SelectMany(entry => entry.Events.Select((gameEvent, index) =>
            new RecoveredEvent(entry.StartedEventSequence + index + 1, entry.CompletedTick, index, gameEvent))).ToArray();
        var views = last.Snapshots.ToDictionary(pair => pair.Key, pair => new RecoveredPlayerView(pair.Key,
            last.CompletedTick, last.CompletedEventSequence, pair.Value,
            last.CompletedTick, last.CompletedEventSequence, last.Prompts[pair.Key]));
        return new MatchRecoveryFrame(state.RoomId, last.CompletedTick, last.CompletedEventSequence,
            commands, events, views, [], state, MatchState.Create(state.RoomId) with { Seed = last.OpeningSeed },
            MatchReplayRedactor.BuildSpectatorFrame(last)) { OpeningSeed = last.OpeningSeed };
    }

    private sealed class Journal : IMatchJournal
    {
        public List<MatchJournalEntry> Entries { get; } = [];

        public ValueTask RecordAsync(MatchJournalEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecoveryStore(MatchRecoveryFrame frame) : IMatchRecoveryStore
    {
        public ValueTask<MatchRecoveryFrame?> LoadAsync(string roomId, CancellationToken cancellationToken)
            => ValueTask.FromResult<MatchRecoveryFrame?>(frame);
    }

    private sealed class TestClock : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => ticks;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(ticks);
        public void Advance(long milliseconds) => ticks += TimeSpan.FromMilliseconds(milliseconds).Ticks;
    }

    private sealed class PromptEngine : IRuleEngine
    {
        private readonly CoreRuleEngine core = new();
        public Func<ResolutionResult, ResolutionResult> Project { get; set; } = result => result;

        public async ValueTask<ResolutionResult> ResolveAsync(MatchState state, PlayerIntent intent,
            GameCommand command, CancellationToken cancellationToken)
            => Project(await core.ResolveAsync(state, intent, command, cancellationToken));
    }
}
