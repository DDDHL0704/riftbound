using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class MatchClockTests
{
    [Fact]
    public async Task DevelopmentResumeKeepsBothTotalsAcrossWaitingRestartAndReplay()
    {
        var engine = new CoreRuleEngine();
        var time = new TestClock();
        var opening = await OpenAsync(engine, time);
        var first = opening.Started.State.ActivePlayerId;
        var second = opening.Started.State.OpeningSecondActionPlayerId!;
        time.Advance(700);
        await ActAsync(opening.Session, first, "first", new MulliganCommand([]));
        time.Advance(1200);
        var main = await ActAsync(opening.Session, second, "second", new MulliganCommand([]));
        var start = ResumedMatchState.In("RESUMED", main.State)!;
        var clocks = Checkpoints(opening.Journal);
        var saved = PostgresDevelopmentMatchStore.ReadResumeClock(start, clocks[start.Tick]);

        var owner = new ReplayOwner("version", first, first, start.Seats[first]);
        var game = new ReplayGameIndex(1, ReplayStartKind.Resumed, null, [new(start.Tick, 0, 0)]);
        var page = new ReplayPageReader(start.RoomId, owner, game, 0, 1, new ReplayCache(time), NullLogger.Instance);
        var firstFrame = page.Project(0, start.Tick, 0, JsonSerializer.SerializeToUtf8Bytes(start, Json),
            "[]"u8.ToArray(), clocks[start.Tick]);
        var replay = JsonSerializer.Deserialize<ViewingFrameDto>(Assert.IsType<byte[]>(firstFrame.Value), Json)!;
        var journal = new Journal();
        time.Advance(300_000);
        var room = MatchSession.CreateDevelopmentResume(start, engine, journal, NoopMatchPlayerStore.Instance, time, saved);
        var views = start.Seats.Keys.ToDictionary(id => id, id => new RecoveredPlayerView(id, start.Tick, 0,
            room.SnapshotFor(id), start.Tick, 0, room.PromptFor(id)));
        var initial = new MatchRecoveryFrame(start.RoomId, start.Tick, 0, [], [], views, [], start, start)
            { IsDevelopmentResume = true, OpeningSeed = start.Seed };
        var cold = await Restart(initial);
        time.Advance(90_000);
        foreach (var clock in new[] { room.SnapshotFor(first).Clock, cold.SnapshotFor(second).Clock, replay.Snapshot!.Clock })
        {
            var paused = Assert.IsType<MatchClockDto>(clock);
            Assert.False(paused.MatchRunning);
            Assert.Empty(paused.RunningPlayerIds);
            Assert.Equal(700, paused.PlayerElapsedMs[first]);
            Assert.Equal(1200, paused.PlayerElapsedMs[second]);
            Assert.Equal(1900, paused.MatchElapsedMs);
        }

        await ActAsync(cold, first, "first-turn", new EndTurnCommand());
        time.Advance(2100);
        var next = await ActAsync(cold, second, "second-turn", new EndTurnCommand());
        var frame = Frame(journal, next.State) with { ReplayInitialState = start, IsDevelopmentResume = true };
        Assert.Empty(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, engine, default));
        time.Advance(60_000);
        cold = await Restart(frame);
        time.Advance(600);
        var live = Assert.IsType<MatchClockDto>(cold.SnapshotFor(second).Clock);
        Assert.Equal(1300, live.PlayerElapsedMs[first]);
        Assert.Equal(3300, live.PlayerElapsedMs[second]);
        Assert.Equal(4600, live.MatchElapsedMs);

        async Task<IMatchSession> Restart(MatchRecoveryFrame frame) =>
            await new InMemoryMatchSessionRegistry(engine, journal,
                new RecoveryStore(MatchRecoveryValidator.ValidateStored(frame, [])), NoopMatchPlayerStore.Instance,
                MatchSessionOptions.Default, timeProvider: time).GetOrCreateAsync(start.RoomId, default);
    }

    [Fact]
    public async Task DevelopmentResumeUsesTheClockBeforeTheCommandOnlyWhenTheQuestionHasChanged()
    {
        const string sweep = "OGN·187/298";
        var time = new TestClock();
        var journal = new Journal();
        var initial = RadGearTestPosition.Put(AloneEnemyBattlefieldTestPosition.Create(), "SPELL", sweep, "P1", "HAND");
        var engine = new CoreRuleEngine();
        var source = MatchSession.CreateDevelopmentResume(initial, engine, journal, NoopMatchPlayerStore.Instance, time);
        await ActAsync(source, "P1", "play", new PlayCardCommand("SPELL", sweep, []));
        time.Advance(1200);
        await ActAsync(source, "P1", "pass", new PassPriorityCommand());
        time.Advance(2300);
        var asked = await ActAsync(source, "P2", "pass", new PassPriorityCommand());
        time.Advance(400);
        var answer = new PayCostCommand(asked.State.PendingRuleChoice!.Request.Id, CoreRuleEngine.RuleChoiceWindow, ["SKIP"]);
        var chosen = await ActAsync(source, "P2", "skip", answer);
        var saved = DevelopmentResumeTests.SavedByTheLastRelease(chosen.State);
        var clocks = Checkpoints(journal);
        var continued = ResumedMatchState.In("CONTINUE", saved)!;
        Assert.NotNull(continued.PendingRuleChoice);
        Assert.Equal(3900, PostgresDevelopmentMatchStore.ReadResumeClock(continued, clocks[continued.Tick])!.MatchElapsedMs);

        var pending = saved.PendingRuleChoice!;
        var changed = saved with { PendingRuleChoice = pending with { Request = pending.Request with { Reason = "旧版提问" } } };
        var restart = DevelopmentResumeTests.ReadRollback(changed);
        var paused = PostgresDevelopmentMatchStore.ReadResumeClock(restart, clocks[restart.Tick])!;
        Assert.Equal(1200, paused.MatchElapsedMs);
        Assert.Equal(0, paused.PlayerElapsedMs["P2"]);
        time.Advance(600_000);
        var room = MatchSession.CreateDevelopmentResume(restart, engine, new Journal(), NoopMatchPlayerStore.Instance, time, paused);
        var again = await ActAsync(room, "P2", "again", new PassPriorityCommand());
        Assert.Empty(again.State.PendingRuleChoice!.Answers);
        Assert.Equal(1200, room.SnapshotFor("P1").Clock!.MatchElapsedMs);
    }

    private static Dictionary<long, string> Checkpoints(Journal journal) =>
        journal.Entries.Where(e => e.Clock is not null).ToDictionary(e => e.AuthoritativeState.Tick, e => JsonSerializer.Serialize(e.Clock, Json));

    [Fact]
    public async Task DevelopmentResumeStartsANewClockForTheNextGame()
    {
        var deck = FullGameEndToEndTests.ConstructedSeriesDeck(await OfficialCardCatalog.LoadRuntimeAsync(),
            "OGN·263/298", "OGN·121/298");
        var series = RuleChoiceRuneCapacityTests.Series(deck, [])(ConquestLifecycleRegressionTests.State("OGN·296/298", 0));
        var time = new TestClock();
        var room = MatchSession.CreateDevelopmentResume(ResumedMatchState.In("RESUMED", series)!,
            new CoreRuleEngine(), new Journal(), NoopMatchPlayerStore.Instance, time);
        await ActAsync(room, "P1", "move", new MoveUnitCommand("UNIT", "BASE", "BATTLEFIELD:BF", []));
        time.Advance(1000);
        await ActAsync(room, "P2", "surrender", new SurrenderCommand());
        Assert.Equal(1000, room.SnapshotFor("P1").Clock!.MatchElapsedMs);
        var chooser = room.SnapshotFor("P1").Series!.PlayOrderChooserPlayerId!;
        await ActAsync(room, chooser, "order", new ChoosePlayOrderCommand(chooser == "P1"));
        foreach (var player in room.Players)
        {
            var fields = Assert.Single(room.PromptFor(player).Candidates!, c => c.Action == CommandTypes.ChooseSeriesBattlefield);
            await ActAsync(room, player, "field", new ChooseSeriesBattlefieldCommand(fields.Sources![0].Id));
        }
        time.Advance(5000);
        foreach (var player in room.Players)
            Assert.True((await room.ReadyAsync(player, "ready", null, default)).Accepted);
        var next = room.SnapshotFor("P1");
        Assert.Equal(2, next.Series!.GameNumber);
        Assert.True(next.Clock!.MatchRunning);
        Assert.Equal(0, next.Clock.MatchElapsedMs);
        Assert.All(next.Clock.PlayerElapsedMs.Values, elapsed => Assert.Equal(0, elapsed));
    }

    [Theory]
    [InlineData("unreadable")]
    [InlineData("missing")]
    [InlineData("incomplete")]
    [InlineData("wrong-player")]
    public async Task DevelopmentResumeDiscardsAnUnusableClockForBothSeats(string problem)
    {
        var time = new TestClock();
        var engine = new CoreRuleEngine();
        var opening = await OpenAsync(engine, time);
        var first = opening.Started.State.ActivePlayerId;
        var second = opening.Started.State.OpeningSecondActionPlayerId!;
        time.Advance(700);
        await ActAsync(opening.Session, first, "first", new MulliganCommand([]));
        time.Advance(1200);
        var main = await ActAsync(opening.Session, second, "second", new MulliganCommand([]));
        var start = ResumedMatchState.In("RESUMED", main.State)!;
        var stored = JsonNode.Parse(Checkpoints(opening.Journal)[start.Tick])!;
        var totals = stored["playerElapsedMs"]!.AsObject();
        if (problem == "unreadable") totals[first] = "invalid";
        else if (problem == "missing") stored["playerElapsedMs"] = null;
        else
        {
            totals.Remove(second);
            if (problem == "wrong-player") totals["other"] = 1200;
        }

        var saved = PostgresDevelopmentMatchStore.ReadResumeClock(start, stored.ToJsonString());
        Assert.Null(saved);
        var room = MatchSession.CreateDevelopmentResume(start, engine, new Journal(), NoopMatchPlayerStore.Instance, time, saved);
        await ActAsync(room, first, "turn", new EndTurnCommand());
        time.Advance(345);
        var running = Assert.IsType<MatchClockDto>(room.SnapshotFor(second).Clock);
        Assert.Equal(345, running.MatchElapsedMs);
        Assert.Equal(0, running.PlayerElapsedMs[first]);
        Assert.Equal(345, running.PlayerElapsedMs[second]);
    }

    [Fact]
    public async Task DevelopmentResumeWithoutASavedClockWaitsForTheFirstAcceptedAction()
    {
        var engine = new CoreRuleEngine();
        var time = new TestClock();
        var opening = await OpenAsync(engine, time);
        var first = opening.Started.State.ActivePlayerId;
        var second = opening.Started.State.OpeningSecondActionPlayerId!;
        await ActAsync(opening.Session, first, "first", new MulliganCommand([]));
        var main = await ActAsync(opening.Session, second, "second", new MulliganCommand([]));
        var start = ResumedMatchState.In("RESUMED", main.State)!;
        var room = await new InMemoryMatchSessionRegistry(engine, new Journal(), NoopMatchRecoveryStore.Instance,
            NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, timeProvider: time)
            .CreateDevelopmentResumeAsync(start.RoomId, start, default);

        time.Advance(60_000);
        await ActAsync(room, first, "wait", new SetStopAtEveryWindowCommand(true));
        Assert.False((await room.SubmitAsync(second, "early", new EndTurnCommand(), null, default)).Accepted);
        var paused = Assert.IsType<MatchClockDto>(room.SnapshotFor(second).Clock);
        Assert.False(paused.MatchRunning);
        Assert.Empty(paused.RunningPlayerIds);
        Assert.All(paused.PlayerElapsedMs.Values, elapsed => Assert.Equal(0, elapsed));
        time.Advance(5000);
        await ActAsync(room, first, "turn", new EndTurnCommand());
        time.Advance(345);
        var running = Assert.IsType<MatchClockDto>(room.SnapshotFor(first).Clock);
        Assert.True(running.MatchRunning);
        Assert.Equal(345, running.MatchElapsedMs);
        Assert.Equal(0, running.PlayerElapsedMs[first]);
        Assert.Equal(345, running.PlayerElapsedMs[second]);
    }
}
