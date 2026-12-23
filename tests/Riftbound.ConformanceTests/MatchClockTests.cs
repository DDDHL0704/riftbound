using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class MatchClockTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task StopAtEveryWindowAsLastCommandKeepsThePreviousClockCheckpoint()
    {
        var time = new TestClock();
        var engine = new CoreRuleEngine();
        var opening = await OpenAsync(engine, time);
        var first = opening.Started.State.ActivePlayerId;
        var second = opening.Started.State.OpeningSecondActionPlayerId!;
        time.Advance(800);
        var move = await ActAsync(opening.Session, first, "first", new MulliganCommand([]));
        var setting = new SetStopAtEveryWindowCommand(true);
        time.Advance(300);
        await ActAsync(opening.Session, first, "wait", setting);
        Assert.Null(opening.Journal.Entries[^1].Clock);
        time.Advance(400);
        Assert.Equal(700, opening.Session.SnapshotFor(first).Clock!.PlayerElapsedMs[second]);
        var frame = Frame(opening.Journal, move.State);
        var cold = await new InMemoryMatchSessionRegistry(engine, opening.Journal,
                new RecoveryStore(frame), NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, timeProvider: time)
            .GetOrCreateAsync(frame.RoomId, default);
        Assert.Equal(800, cold.SnapshotFor(first).Clock!.MatchElapsedMs);
        Assert.True(cold.PromptFor(first).StopAtEveryWindow);
        Assert.False(cold.PromptFor(second).StopAtEveryWindow);
        var count = opening.Journal.Entries.Count;
        await ActAsync(cold, first, "wait", setting);
        Assert.Equal(count, opening.Journal.Entries.Count);
    }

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

        // A repeated intent returns the current clock and leaves the current interval alone.
        time.Advance(700);
        var duplicate = await ActAsync(session, first, "turn", new EndTurnCommand());
        Assert.Equal(6800, endTurn.Snapshots[first].Clock!.MatchElapsedMs);
        Assert.Equal(7500, duplicate.Snapshots[first].Clock!.MatchElapsedMs);
        AssertLiveClock(second, 4400, 3100, 7500);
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
        var startedAt = opening.Started.Snapshots[first].Clock!.AsOfUtc.UtcDateTime;
        Assert.Equal(startedAt, Assert.IsType<MatchSession>(cold).LobbyMatch()!.StartedAt);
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

    [Fact]
    public async Task RejectedColdRoomAccessDoesNotCountAsAnActiveRoom()
    {
        var time = new TestClock();
        var engine = new CoreRuleEngine();
        var opening = await OpenAsync(engine, time);
        var frame = Frame(opening.Journal, opening.Started.State);
        var store = new RecoveryStore(frame);
        var seat = await opening.Session.EnsurePlayerAsync("alice", default);
        var credentials = new RecoveryCredentials(ReconnectTokenHasher.Hash(seat.ReconnectToken));
        var registry = new InMemoryMatchSessionRegistry(engine, opening.Journal, store, credentials,
            MatchSessionOptions.Default, timeProvider: time, canCreateSession: () => false);

        var denied = await Assert.ThrowsAsync<MatchSessionException>(
            () => registry.RequirePlayerRoomAsync(frame.RoomId, "outsider", default).AsTask());
        Assert.Equal(ErrorCodes.PlayerNotInRoom, denied.Code);
        Assert.Null(await registry.FindAsync(frame.RoomId, default));

        var invalid = await Assert.ThrowsAsync<MatchSessionException>(
            () => registry.ReconnectAsync(frame.RoomId, "alice", "invalid-token", default).AsTask());
        Assert.Equal(ErrorCodes.InvalidReconnectToken, invalid.Code);
        Assert.Equal(0, registry.ActiveCount);
        Assert.Equal(2, store.Loads);

        var (restored, reconnected) = await registry.ReconnectAsync(frame.RoomId, "alice", seat.ReconnectToken, default);
        Assert.Equal(frame.CurrentTick, restored.SnapshotFor("alice").Tick);
        Assert.NotEqual(seat.ReconnectToken, reconnected.ReconnectToken);
        Assert.Equal(ReconnectTokenHasher.Hash(reconnected.ReconnectToken), credentials.TokenHash);
        Assert.Equal(1, registry.ActiveCount);
        Assert.Equal(3, store.Loads);
        Assert.Same(restored, await registry.RequirePlayerRoomAsync(frame.RoomId, "bob", default));
        Assert.Equal(3, store.Loads);
    }

    internal static async Task<(MatchSession Session, ResolutionResult Started, Journal Journal)> OpenAsync(
        IRuleEngine engine, TestClock time, Journal? journal = null, MatchSession? session = null,
        OfficialDeckFormat format = OfficialDeckFormat.CoreRules,
        string firstPlayer = "alice", string secondPlayer = "bob")
        => await OpenAsyncCore(engine, time, () => time.Advance(10_000), journal, session,
            format, firstPlayer, secondPlayer);

    internal static async Task<(MatchSession Session, ResolutionResult Started, Journal Journal)> OpenAsync(
        IRuleEngine engine, LadderTests.TestClock time, Journal? journal = null, MatchSession? session = null,
        OfficialDeckFormat format = OfficialDeckFormat.CoreRules,
        string firstPlayer = "alice", string secondPlayer = "bob")
        => await OpenAsyncCore(engine, time, () => time.Advance(TimeSpan.FromSeconds(10)), journal, session,
            format, firstPlayer, secondPlayer);

    private static async Task<(MatchSession Session, ResolutionResult Started, Journal Journal)> OpenAsyncCore(
        IRuleEngine engine, TimeProvider time, Action advanceToStart, Journal? journal, MatchSession? session,
        OfficialDeckFormat format, string firstPlayer, string secondPlayer)
    {
        journal ??= new Journal();
        session ??= new MatchSession("match-clock", engine, journal, NoopMatchPlayerStore.Instance,
            MatchSessionOptions.Default, time);
        await session.EnsurePlayerAsync(firstPlayer, default);
        await session.EnsurePlayerAsync(secondPlayer, default);

        var catalog = await OfficialCardCatalog.LoadDefaultAsync();
        var decks = PreconstructedDeckCatalog.Build(catalog, format);
        var deck = format == OfficialDeckFormat.ChinaStandard20260724
            ? decks.Single(item => item.Id == "lillia-lowcurve").Decklist : decks.First().Decklist;
        var submission = new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
            deck.MainDeck, deck.RuneDeck, deck.Battlefields);
        foreach (var player in new[] { firstPlayer, secondPlayer })
            Assert.True((await session.SubmitDeckAsync(player, "deck", submission, null, default)).Accepted);
        Assert.True((await session.ReadyAsync(firstPlayer, "ready", null, default)).Accepted);
        Assert.Null(session.SnapshotFor(firstPlayer).Clock);
        advanceToStart();
        var started = await session.ReadyAsync(secondPlayer, "ready", null, default);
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
        var last = journal.Entries.Last(entry => entry.CommandType != CommandTypes.SetStopAtEveryWindow);
        var commands = journal.Entries.Select(entry => new RecoveredCommand(entry.PlayerId, entry.ClientIntentId,
            entry.CommandType, entry.RawCommand, entry.StartedTick, entry.CompletedTick,
            entry.StartedEventSequence, entry.CompletedEventSequence, entry.Accepted, entry.ErrorMessage)
        {
            TypedCommand = entry.TypedCommand,
            ErrorCode = entry.ErrorCode,
            RuleInputs = entry.RuleInputs,
            Clock = entry.Clock,
            RankedPlayerElapsedTicks = entry.RankedPlayerElapsedTicks
        }).ToArray();
        commands = JsonSerializer.Deserialize<RecoveredCommand[]>(JsonSerializer.Serialize(commands, Json), Json)!;
        var events = journal.Entries.SelectMany(entry => entry.Events.Select((gameEvent, index) =>
            new RecoveredEvent(entry.StartedEventSequence + index + 1, entry.CompletedTick, index, gameEvent))).ToArray();
        var views = last.Snapshots.ToDictionary(pair => pair.Key, pair => new RecoveredPlayerView(pair.Key,
            last.CompletedTick, last.CompletedEventSequence, pair.Value,
            last.CompletedTick, last.CompletedEventSequence, last.Prompts[pair.Key]));
        return new MatchRecoveryFrame(state.RoomId, last.CompletedTick, last.CompletedEventSequence,
            commands, events, views, [], state, MatchState.Create(state.RoomId) with
            {
                Seed = last.OpeningSeed,
                SessionOptions = state.SessionOptions
            },
            MatchReplayRedactor.BuildSpectatorFrame(last)) { OpeningSeed = last.OpeningSeed };
    }

    internal sealed class Journal(Func<MatchJournalEntry, CancellationToken, Task>? beforeRecord = null)
        : IMatchRoomSeatJournal
    {
        private readonly object gate = new();
        public List<MatchJournalEntry> Entries { get; } = [];

        public async ValueTask RecordAsync(MatchJournalEntry entry, CancellationToken cancellationToken)
        {
            if (beforeRecord is not null)
                await beforeRecord(entry, cancellationToken).ConfigureAwait(false);
            lock (gate) Entries.Add(entry);
        }

        public ValueTask RecordRoomSeatAsync(MatchJournalEntry entry, string reconnectTokenHash,
            CancellationToken cancellationToken) => RecordAsync(entry, cancellationToken);

        public async ValueTask RecordRoomSeatsAsync(IReadOnlyList<RoomSeatWrite> seats,
            CancellationToken cancellationToken)
        {
            if (beforeRecord is not null)
                foreach (var seat in seats)
                    await beforeRecord(seat.Entry, cancellationToken).ConfigureAwait(false);
            lock (gate) Entries.AddRange(seats.Select(seat => seat.Entry));
        }
    }

    private sealed class RecoveryStore(MatchRecoveryFrame frame) : IMatchRecoveryStore
    {
        public int Loads { get; private set; }

        public ValueTask<MatchRecoveryFrame?> LoadAsync(string roomId, CancellationToken cancellationToken)
        {
            Loads++;
            return ValueTask.FromResult<MatchRecoveryFrame?>(frame.RoomId == roomId ? frame : null);
        }
    }

    private sealed class RecoveryCredentials(string initialTokenHash) : IMatchPlayerStore
    {
        public string TokenHash { get; private set; } = initialTokenHash;

        public ValueTask<bool> HasReconnectTokenHashAsync(string roomId, string playerId, string reconnectTokenHash,
            CancellationToken cancellationToken) => ValueTask.FromResult(playerId == "alice" && TokenHash == reconnectTokenHash);

        public ValueTask SavePlayerSessionAsync(string roomId, string playerId, string seat, string reconnectTokenHash,
            CancellationToken cancellationToken, long openingSeed = 0)
        {
            TokenHash = reconnectTokenHash;
            return ValueTask.CompletedTask;
        }

        public ValueTask CommitRoomSeatAsync(MatchJournalEntry entry, string reconnectTokenHash,
            IMatchJournal journal, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    internal sealed class TestClock : TimeProvider
    {
        private long ticks;
        public long ReadStepTicks { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp()
        {
            var current = ticks;
            ticks += ReadStepTicks;
            return current;
        }
        public override DateTimeOffset GetUtcNow()
        {
            var current = ticks;
            ticks += ReadStepTicks;
            return DateTimeOffset.UnixEpoch.AddTicks(current);
        }
        public void Advance(long milliseconds) => AdvanceTicks(TimeSpan.FromMilliseconds(milliseconds).Ticks);
        public void AdvanceTicks(long duration) => ticks += duration;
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
