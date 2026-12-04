using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Fact]
    public async Task EventHistoryMatchesLiveBatchesAndPaginatesAcrossMatchingTicks()
    {
        const string room = "event-history-live";
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var clients = new RecordingHubClients();
        var alice = CreateHub(clients, new RecordingGroupManager(), "alice", registry, authenticatedHandle: "alice");
        var bob = CreateHub(clients, new RecordingGroupManager(), "bob", registry, authenticatedHandle: "bob");
        await alice.JoinRoom(room, "alice");
        var token = Assert.IsType<PlayerSessionDto>(Assert.Single(clients.CallerClient.JoinedMessages).Payload).ReconnectToken;
        await bob.JoinRoom(room, "bob");
        Assert.True((await alice.Ready(room, "alice", "ready-a")).Accepted);
        Assert.True((await bob.Ready(room, "bob", "ready-b")).Accepted);
        Assert.True((await alice.EndTurn(room, "alice", "end-turn")).Accepted);

        var live = clients.GroupClient.AllEventMessages.Where(message => message.PlayerId == "alice").ToArray();
        Assert.Equal(new[] { MessageType.READY, MessageType.START, MessageType.EVENTS }, live.Select(message => message.Type));
        Assert.Equal(live[0].ServerTick, live[1].ServerTick);

        var reconnectClients = new RecordingHubClients();
        var reconnected = CreateHub(reconnectClients, new RecordingGroupManager(), "alice-reconnected", registry, authenticatedHandle: "alice");
        await reconnected.Reconnect(room, "alice", token);
        Assert.Single(reconnectClients.CallerClient.JoinedMessages);
        Assert.Empty(reconnectClients.CallerClient.EventMessages);

        var first = await reconnected.RequestEventHistory(room, 0, 1);
        Assert.Null(first.Error);
        Assert.Equal(1, first.GameNumber);
        Assert.Equal(live[^1].EventPosition!.Step, first.HeadStep);
        Assert.Equal(live[0].EventPosition!.Step, first.NextAfterStep);
        var rest = await reconnected.RequestEventHistory(room, first.NextAfterStep!.Value, 100);
        Assert.Null(rest.Error);
        Assert.Null(rest.NextAfterStep);
        Assert.Equal(JsonSerializer.Serialize(live), JsonSerializer.Serialize(first.Batches.Concat(rest.Batches)));
        Assert.Empty((await alice.RequestEventHistory(room, rest.HeadStep, 100)).Batches);
        Assert.Empty((await alice.RequestEventHistory(room, long.MaxValue, 100)).Batches);
        Assert.Equal(1, live[^1].EventPosition!.TurnNumber);
        Assert.Equal("alice", live[^1].EventPosition!.TurnPlayerId);
        Assert.Equal(2, live[^1].EventPosition!.NextTurnNumber);
        Assert.Equal("bob", live[^1].EventPosition!.NextTurnPlayerId);
    }

    [Fact]
    public async Task EventHistoryReadsATailPageFromThousandsOfEvents()
    {
        var state = MatchReplayInitialStateBuilder.FromSeats("event-history-long",
            new Dictionary<string, string> { ["alice"] = "P1", ["bob"] = "P2" });
        var session = new MatchSession(state, new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        await session.ReadyAsync("alice", "ready-a", null, default);
        await session.ReadyAsync("bob", "ready-b", null, default);

        var last = Array.Empty<WsServerMessage>();
        for (var turn = 0; turn < 420; turn++)
        {
            var player = turn % 2 == 0 ? "alice" : "bob";
            var result = await session.SubmitAsync(player, $"end-{turn}", new EndTurnCommand(), null, default);
            Assert.True(result.Accepted);
            last = result.EventMessages.ToArray();
        }

        var live = Assert.Single(last, message => message.PlayerId == "alice");
        var step = live.EventPosition!.Step;
        Assert.True(step > 2000);
        var tail = await session.ReadEventHistoryAsync("alice", step - 1, 1, default);
        Assert.Same(live, Assert.Single(tail.Batches));
        Assert.Null(tail.NextAfterStep);
    }

    [Fact]
    public async Task EventHistoryRequiresAuthenticationAndJoinedSeatWithoutWriting()
    {
        const string room = "event-history-auth";
        var journal = new RecordingMatchJournal();
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), journal);
        var groups = new RecordingGroupManager();
        var clients = new RecordingHubClients();
        var alice = CreateHub(clients, groups, "alice", registry, authenticatedHandle: "alice");
        await alice.JoinRoom(room, "alice");
        var session = (await registry.FindAsync(room, default))!;
        var before = MatchStateHasher.HashValue(session.SnapshotFor("alice"));
        var rowCount = journal.Entries.Count;

        var anonymous = CreateHub(clients, groups, "anonymous", registry);
        Assert.Equal(ErrorCodes.AuthenticationRequired, (await anonymous.RequestEventHistory(room, 0, 100)).Error?.Code);
        var outsider = CreateHub(clients, groups, "outsider", registry, authenticatedHandle: "outsider");
        var rejected = await outsider.RequestEventHistory(room, 0, 100);
        Assert.Equal(ErrorCodes.PlayerNotInRoom, rejected.Error?.Code);
        Assert.Empty(rejected.Batches);
        var otherConnection = CreateHub(clients, groups, "other", registry, authenticatedHandle: "alice");
        Assert.Equal(ErrorCodes.PlayerNotInRoom, (await otherConnection.RequestEventHistory(room, 0, 100)).Error?.Code);
        Assert.Equal(ErrorCodes.PlayerNotInRoom, (await alice.RequestEventHistory("unknown", 0, 100)).Error?.Code);
        Assert.Equal(ErrorCodes.InvalidPayload, (await alice.RequestEventHistory(room, -1, 100)).Error?.Code);
        Assert.Equal(ErrorCodes.InvalidPayload, (await alice.RequestEventHistory(room, 0, 101)).Error?.Code);
        Assert.Null(await registry.FindAsync("unknown", default));
        Assert.Equal(before, MatchStateHasher.HashValue(session.SnapshotFor("alice")));
        Assert.Equal(rowCount, journal.Entries.Count);
        Assert.Equal(2, groups.Added.Count);
        Assert.Empty(clients.CallerClient.Errors);
        Assert.Empty(clients.GroupClient.AllEventMessages);
        await alice.LeaveRoom();
        Assert.Equal(ErrorCodes.PlayerNotInRoom, (await alice.RequestEventHistory(room, 0, 100)).Error?.Code);
    }
}
