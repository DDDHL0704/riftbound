using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class RoomCapacityTests
{
    [Fact]
    public async Task CapacityRejectsNewRoomsButKeepsQueuedPlayersUntilASlotOpens()
    {
        var registryCanCreate = true;
        var queueCanAccept = true;
        var connections = new PlayerConnections();
        connections.Register("alice-connection", "alice");
        connections.Register("bob-connection", "bob");
        var sessions = new InMemoryMatchSessionRegistry(
            new CoreRuleEngine(), NoopMatchJournal.Instance, NoopMatchRecoveryStore.Instance,
            NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, canCreateSession: () => registryCanCreate);
        var queue = new InMemoryMatchmakingQueue(sessions, () => "quick-room", () => queueCanAccept);

        Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync("alice", "alice-connection", default)).State);
        queueCanAccept = false;
        var rejected = await queue.EnqueueAsync("bob", "bob-connection", default);
        Assert.Equal(MatchmakingStates.Rejected, rejected.State);
        Assert.Equal("SERVER_BUSY", rejected.ErrorCode);
        Assert.Equal(0, sessions.ActiveCount);

        queueCanAccept = true;
        registryCanCreate = false;
        Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync("bob", "bob-connection", default)).State);
        registryCanCreate = true;
        var matched = await queue.MatchWaitingAsync(default);
        Assert.Equal(MatchmakingStates.Matched, matched!.State);
        Assert.Equal("QUICK-ROOM", matched.RoomId);
        Assert.Equal(1, sessions.ActiveCount);
        var existing = await sessions.GetOrCreateAsync("quick-room", default);
        Assert.Same(existing, await sessions.GetOrCreateAsync("quick-room", default));
    }

    [Fact]
    public async Task RecoveringAndReusingExistingRoomDoesNotConsumeAnotherSlot()
    {
        var mayCreate = true;
        var sessions = new InMemoryMatchSessionRegistry(
            new CoreRuleEngine(), NoopMatchJournal.Instance, NoopMatchRecoveryStore.Instance,
            NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, canCreateSession: () => mayCreate);
        var first = await sessions.GetOrCreateAsync("existing-room", default);
        mayCreate = false;
        Assert.Same(first, await sessions.GetOrCreateAsync("existing-room", default));
        var error = await Assert.ThrowsAsync<MatchSessionException>(async () =>
            await sessions.GetOrCreateAsync("new-room", default));
        Assert.Equal("SERVER_BUSY", error.Code);
    }
}
