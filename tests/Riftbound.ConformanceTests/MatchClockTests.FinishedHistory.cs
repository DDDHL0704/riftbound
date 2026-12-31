using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class MatchClockTests
{
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task OnlyAnIndependentlyRecordedFinishCanDeferReplay(bool rewind, bool recorded)
    {
        var time = new TestClock();
        var engine = new CoreRuleEngine();
        var journal = new Journal();
        var session = new MatchSession("RESULT", engine, journal, NoopMatchPlayerStore.Instance,
            MatchSessionOptions.Default with { RewindAllowed = rewind }, time);
        var game = await OpenAsync(engine, time, journal, session);
        var first = game.Started.State.ActivePlayerId;
        var second = game.Started.State.OpeningSecondActionPlayerId!;
        await ActAsync(session, first, "first", new MulliganCommand([]));
        if (rewind)
        {
            var target = session.SnapshotFor(first).LastRewindTargetStep!.Value;
            await ActAsync(session, second, "request", new RequestRewindCommand(target));
            var request = session.SnapshotFor(first).RewindRequest!;
            await ActAsync(session, first, "agree", new AcceptRewindCommand(request.RequestStep));
            await ActAsync(session, first, "again", new MulliganCommand([]));
        }
        await ActAsync(session, second, "second", new MulliganCommand([]));
        time.Advance(1000);
        await ActAsync(session, first, "wait", new SetStopAtEveryWindowCommand(true));
        var finished = await ActAsync(session, second, "end", new SurrenderCommand());
        var frame = Frame(journal, finished.State);
        var results = new InMemoryMatchResultStore();
        if (recorded)
            await results.RecordFinalMatchResultAsync(
                MatchResultRecords.FromFinishedState(finished.State, time.GetUtcNow(), finished.Events), default);

        var counter = new ReplayCounter(engine);
        var registry = new InMemoryMatchSessionRegistry(counter, journal, new RecoveryStore(frame),
            NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, timeProvider: time, matchResultStore: results);
        var denied = await Assert.ThrowsAsync<MatchSessionException>(() =>
            registry.RequirePlayerRoomAsync(session.RoomId, "visitor", default).AsTask());
        Assert.Equal(ErrorCodes.PlayerNotInRoom, denied.Code);
        var cold = await registry.RequirePlayerRoomAsync(session.RoomId, first, default);
        foreach (var viewer in new[] { first, second })
        {
            Assert.Equal(MatchStateHasher.HashValue(session.SnapshotFor(viewer)), MatchStateHasher.HashValue(cold.SnapshotFor(viewer)));
            Assert.Equal(MatchStateHasher.HashValue(session.PromptFor(viewer)), MatchStateHasher.HashValue(cold.PromptFor(viewer)));
            Assert.Empty(cold.ReadRewindTargets(viewer).Targets);
        }
        Assert.Equal(recorded, counter.Commands == 0);

        var pages = await Task.WhenAll(new[] { first, second }.Select(player =>
            cold.ReadEventHistoryAsync(player, 0, 100, default).AsTask()));
        var count = counter.Commands;
        Assert.True(count > 0);
        Assert.Equal(MatchStateHasher.HashValue(await session.ReadEventHistoryAsync(first, 0, 100, default)),
            MatchStateHasher.HashValue(pages[0]));
        Assert.Equal(MatchStateHasher.HashValue(await session.ReadEventHistoryAsync(second, 0, 100, default)),
            MatchStateHasher.HashValue(pages[1]));
        var retry = await ActAsync(cold, second, "end", new SurrenderCommand());
        Assert.True(retry.IsDuplicate);
        Assert.Equal(count, counter.Commands);
        Assert.Equal(frame.Commands.Count, journal.Entries.Count);
    }

    internal sealed class ReplayCounter(CoreRuleEngine engine, Func<ValueTask>? beforeFirst = null) : IRuleEngine
    {
        public int Commands { get; private set; }
        public async ValueTask<ResolutionResult> ResolveAsync(MatchState state, PlayerIntent intent, GameCommand command,
            CancellationToken cancellationToken)
        {
            if (++Commands == 1 && beforeFirst is not null) await beforeFirst();
            return await engine.ResolveAsync(state, intent, command, cancellationToken);
        }
    }
}
