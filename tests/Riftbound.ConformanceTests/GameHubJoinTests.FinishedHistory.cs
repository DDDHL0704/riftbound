using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetryingSurrenderReplaysOutsideBothAccountsAndCanRetryInterruptedHistory(bool interrupt)
    {
        const string room = "FINISHED-RETRY";
        var clock = new MatchClockTests.TestClock();
        var engine = new CoreRuleEngine();
        var journal = new MatchClockTests.Journal();
        var live = new MatchSession(room, engine, journal, NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, clock);
        await MatchClockTests.OpenAsync(engine, clock, journal, live);
        var command = JsonSerializer.SerializeToElement(new { cmdType = CommandTypes.Surrender });
        var finished = await live.SubmitAsync("alice", "end", new SurrenderCommand(), command, default);
        Assert.True(finished.Accepted, finished.ErrorMessage);
        var frame = MatchClockTests.Frame(journal, finished.State);
        var results = new InMemoryMatchResultStore();
        await results.RecordFinalMatchResultAsync(
            MatchResultRecords.FromFinishedState(finished.State, clock.GetUtcNow(), finished.Events), default);
        var pause = new PausedStoreOperation();
        var replay = new MatchClockTests.ReplayCounter(engine, () => pause.WaitAsync(default));
        var registry = new InMemoryMatchSessionRegistry(replay, journal, new MatchClockTests.RecoveryStore(frame),
            NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, timeProvider: clock, matchResultStore: results);
        var cold = await registry.RequirePlayerRoomAsync(room, "alice", default);
        Assert.Equal(0, replay.Commands);
        var hub = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "alice-page", registry,
            authenticatedHandle: "alice", matchResultStore: results, clock: clock);
        Task<CommandReceiptDto> Retry() => hub.SubmitIntent(room, "alice", "end", command);
        var pending = Retry();
        try
        {
            await pause.Started.Task.WaitAsync(HangLimit);
            if (interrupt)
            {
                pause.Continue.SetCanceled();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
                pending = Retry();
            }
            else
            {
                using var available = registry.AccountOperations.TryBegin("alice", "bob");
                Assert.NotNull(available);
            }
        }
        finally { pause.Continue.TrySetResult(); }

        Assert.True((await pending.WaitAsync(HangLimit)).Accepted);
        Assert.Equal(interrupt ? 2 : 1, replay.Commands);
        var history = await cold.ReadEventHistoryAsync("bob", 0, 100, default);
        Assert.Equal(MatchStateHasher.HashValue(await live.ReadEventHistoryAsync("bob", 0, 100, default)),
            MatchStateHasher.HashValue(history));
        Assert.Equal(frame.Commands.Count, journal.Entries.Count);
    }

    [Fact]
    public async Task ACommittedTournamentResultStillReplaysBeforeAdvancingTheBracket()
    {
        var journal = new TournamentRoomJournal();
        var run = await CreateTournamentRoom(false, journal);
        var session = run.Session;
        foreach (var player in session.Players)
            Assert.True((await session.ReadyAsync(player, "ready", CityRaw(new ReadyCommand()), default)).Accepted);
        var surrender = new SurrenderCommand();
        var finish = await session.SubmitAsync(session.Players[1], "end", surrender, CityRaw(surrender), default);
        Assert.True(finish.Accepted, finish.ErrorMessage);
        var results = new InMemoryMatchResultStore();
        await MatchResultRecords.RecordTournamentFinishAsync(results, finish, TimeProvider.System);
        Assert.NotNull(await results.GetMatchResultAsync(session.RoomId, default));
        var log = new MatchClockTests.Journal();
        log.Entries.AddRange(journal.Entries);
        var frame = MatchClockTests.Frame(log, finish.State);
        var replay = new MatchClockTests.ReplayCounter(new CoreRuleEngine());
        var registry = new InMemoryMatchSessionRegistry(replay, journal, new MatchClockTests.RecoveryStore(frame),
            NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, matchResultStore: results);
        var cold = await registry.RequirePlayerRoomAsync(session.RoomId, session.Players[0], default);
        Assert.Equal(MatchStatuses.Finished, cold.Status);
        Assert.True(replay.Commands > 0);
        Assert.NotNull(Assert.IsType<MatchSession>(cold).GetCommittedTournamentFinish());
    }
}
