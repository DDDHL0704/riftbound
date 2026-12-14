using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class LobbyPresenceTests
{
    [Fact]
    public async Task DisconnectedWaiterIsNeverPairedWithNextPlayer()
    {
        var presence = new PlayerConnections();
        var sessions = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var queue = new InMemoryMatchmakingQueue(sessions, () => "RB-PRESENCE");
        presence.Register("alice-old", "alice");
        Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync("alice", "alice-old", default)).State);
        presence.Disconnect("alice-old");
        await queue.LeaveAsync("alice", "alice-old", default);
        presence.Register("bob", "bob");
        // This must work even before the hub's asynchronous cleanup runs.
        Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync("bob", "bob", default)).State);
    }

    [Fact]
    public async Task OldDisconnectRemovesItsWaitAndReconnectedPageCanQueueAgain()
    {
        var presence = new PlayerConnections();
        var sessions = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var queue = new InMemoryMatchmakingQueue(sessions, () => "RB-PRESENCE");
        presence.Register("alice-old", "alice");
        await queue.EnqueueAsync("alice", "alice-old", default);
        presence.Disconnect("alice-old");
        presence.Register("alice-new", "alice");
        await queue.LeaveAsync("alice", "alice-old", default);
        presence.Register("bob", "bob");
        var waitingBob = await queue.EnqueueAsync("bob", "bob", default);
        Assert.Equal(MatchmakingStates.Queued, waitingBob.State);
        var result = await queue.EnqueueAsync("alice", "alice-new", default);
        Assert.Equal(MatchmakingStates.Matched, result.State);
        Assert.Equal("bob", result.OpponentPlayerId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PairingSkipsAWaitingPageWhoseConnectionHasAlreadyDisconnected(bool ranked)
    {
        var presence = new PlayerConnections();
        var sessions = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var capacityChecks = 0;
        bool CanCreateSession()
        {
            capacityChecks++;
            // Let both entries be inserted, then skip the second enqueue's immediate pairing attempt.
            return capacityChecks != 4;
        }
        IMatchmakingQueue queue = ranked
            ? new RankedMatchmakingQueue(sessions, new InMemoryMatchResultStore(), TimeProvider.System,
                roomIdFactory: () => "RB-RANKED-PRESENCE", canCreateSession: CanCreateSession,
                playerConnections: presence)
            : new InMemoryMatchmakingQueue(sessions, () => "RB-QUICK-PRESENCE", CanCreateSession,
                playerConnections: presence);
        presence.Register("alice-page", "alice");
        presence.Register("bob-page", "bob");
        using var disconnected = new CancellationTokenSource();

        Assert.Equal(MatchmakingStates.Queued,
            (await queue.EnqueueAsync("alice", "alice-page", disconnected.Token)).State);
        Assert.Equal(MatchmakingStates.Queued,
            (await queue.EnqueueAsync("bob", "bob-page", default)).State);

        presence.Disconnect("alice-page");
        disconnected.Cancel();
        Assert.Null(await queue.MatchWaitingAsync(default));

        Assert.False(queue.IsWaiting("alice"));
        Assert.True(queue.IsWaiting("bob"));
        Assert.Equal(0, sessions.ActiveCount);
    }

    [Fact]
    public async Task PublicRoomRequiresHostPresenceInThatSpecificRoom()
    {
        var presence = new PlayerConnections();
        var directory = new InMemoryPublicMatchDirectory(() => DateTimeOffset.UtcNow, presence);
        presence.Register("host", "alice");
        Assert.True(presence.TryEnterRoom("host", "alice", "RB-PUBLIC"));
        await directory.CreateAsync("RB-PUBLIC", "alice", default);
        Assert.Single(await directory.ListOpenAsync(default));
        presence.Disconnect("host");
        Assert.Empty(await directory.ListOpenAsync(default));
        presence.Register("new-host", "alice");
        Assert.Empty(await directory.ListOpenAsync(default));
        Assert.True(presence.TryEnterRoom("new-host", "alice", "RB-OTHER"));
        Assert.Empty(await directory.ListOpenAsync(default));
        Assert.True(presence.TryEnterRoom("new-host", "alice", "RB-PUBLIC"));
        Assert.Single(await directory.ListOpenAsync(default));
        await directory.NotifyPlayerJoinedAsync("RB-PUBLIC", "bob", default);
        Assert.Empty(await directory.ListOpenAsync(default));
    }

    [Fact]
    public void ClosingOneWindowDoesNotMarkOtherWindowOffline()
    {
        var presence = new PlayerConnections();
        presence.Register("a", "alice");
        presence.Register("b", "alice");
        Assert.True(presence.TryEnterRoom("a", "alice", "RB-PUBLIC"));
        Assert.True(presence.TryEnterRoom("b", "alice", "RB-PUBLIC"));
        presence.Disconnect("a");
        Assert.True(presence.IsConnected("alice"));
        Assert.True(presence.IsInRoom("alice", "RB-PUBLIC"));
        presence.Disconnect("b");
        Assert.False(presence.IsConnected("alice"));
    }

    [Fact]
    public void EnteringRoomRequiresTheSameRegisteredConnection()
    {
        var presence = new PlayerConnections();
        presence.Register("tab", "alice");
        Assert.False(presence.TryEnterRoom("tab", "bob", "rb-public"));
        Assert.True(presence.TryEnterRoom("tab", "Alice", "rb-public"));
        Assert.True(presence.IsInRoom("alice", "RB-PUBLIC"));

        Assert.Equal(new[] { "tab" }, presence.Revoke("alice"));
        Assert.False(presence.TryEnterRoom("tab", "alice", "rb-public"));
        Assert.False(presence.IsRegisteredConnection("tab"));
        Assert.Empty(presence.ConnectionIdsInRoom("RB-PUBLIC"));
    }
}
