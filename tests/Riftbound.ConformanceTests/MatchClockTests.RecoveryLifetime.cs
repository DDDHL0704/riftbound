using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class MatchClockTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADisconnectedSeatLeavesOneRecoveryForOtherWaiters(bool reconnect)
    {
        var time = new TestClock();
        var engine = new CoreRuleEngine();
        var journal = new Journal();
        const string room = "RECOVERY-LIFETIME";
        var session = new MatchSession(room, engine, journal, NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, time);
        var opening = await OpenAsync(engine, time, journal, session);
        var seat = await session.EnsurePlayerAsync("alice", default);
        var original = ReconnectTokenHasher.Hash(seat.ReconnectToken);
        var credentials = new RecoveryCredentials(original);
        var store = new PausedRead(Frame(journal, opening.Started.State));
        var registry = new InMemoryMatchSessionRegistry(engine, journal, store, credentials,
            MatchSessionOptions.Default, timeProvider: time);
        using var first = new CancellationTokenSource();
        using var other = new CancellationTokenSource();
        var entering = reconnect
            ? registry.ReconnectAsync(room, "alice", seat.ReconnectToken, first.Token).AsTask()
            : registry.JoinPlayerRoomAsync(room, "alice", first.Token, identityVerified: true).AsTask();
        await store.Reading.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var leaving = registry.RequirePlayerRoomAsync(room, "bob", other.Token).AsTask();
        var waiting = reconnect ? registry.RequirePlayerRoomAsync(room, "bob", default).AsTask() : null;
        try
        {
            first.Cancel();
            other.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => entering);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leaving);
            if (waiting is not null) Assert.False(waiting.IsCompleted);
            Assert.Null(await registry.FindAsync("UNRELATED", default).AsTask().WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.Equal(1, store.Loads);
        }
        finally { store.Resume.SetResult(); }

        var restored = waiting is null
            ? await registry.FindAsync(room, default).AsTask().WaitAsync(TimeSpan.FromSeconds(15))
            : await waiting.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.NotNull(restored);
        Assert.Equal(original, credentials.TokenHash);
        Assert.Equal(opening.Started.State.Tick, restored.SnapshotFor("bob").Tick);
        var (same, player) = await registry.ReconnectAsync(room, "alice", seat.ReconnectToken, default);
        Assert.Same(restored, same);
        Assert.NotEqual(seat.ReconnectToken, player.ReconnectToken);
        Assert.Equal(1, store.Loads);
    }

    [Fact]
    public async Task ShutdownCancelsTheDetachedReadAndLeavesNoSession()
    {
        using var stopping = new CancellationTokenSource();
        using var caller = new CancellationTokenSource();
        var store = new PausedRead(null);
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), new Journal(), store,
            NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, applicationStopping: stopping.Token);
        var reading = registry.RequirePlayerRoomAsync("STOP", "alice", caller.Token).AsTask();
        await store.Reading.Task.WaitAsync(TimeSpan.FromSeconds(10));
        caller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
        stopping.Cancel();
        Assert.Null(await registry.FindAsync("STOP", default).AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
    }

    private sealed class PausedRead(MatchRecoveryFrame? frame) : IMatchRecoveryStore
    {
        public int Loads { get; private set; }
        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<MatchRecoveryFrame?> LoadAsync(string roomId, CancellationToken cancellationToken)
        {
            Loads++;
            Reading.TrySetResult();
            await Resume.Task.WaitAsync(cancellationToken);
            return frame;
        }
    }
}
