using System.Diagnostics;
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
        await registry.GetOrCreatePlayerRoomAsync(room, default);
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
        var journal = new RecordingMatchJournal();
        var engine = new PlaceholderRuleEngine();
        var session = new MatchSession(state, engine, journal);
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

        var lastEntry = journal.Entries[^1];
        var commands = journal.Entries.Select(entry => new RecoveredCommand(entry.PlayerId, entry.ClientIntentId,
            entry.CommandType, entry.RawCommand, entry.StartedTick, entry.CompletedTick,
            entry.StartedEventSequence, entry.CompletedEventSequence, entry.Accepted, entry.ErrorMessage)
            { ErrorCode = entry.ErrorCode, TypedCommand = entry.TypedCommand }).ToArray();
        var events = journal.Entries.SelectMany(entry => entry.Events.Select((gameEvent, index) =>
            new RecoveredEvent(entry.StartedEventSequence + index + 1, entry.CompletedTick, index, gameEvent))).ToArray();
        var views = lastEntry.Snapshots.ToDictionary(view => view.Key, view => new RecoveredPlayerView(view.Key,
            lastEntry.CompletedTick, lastEntry.CompletedEventSequence, view.Value, lastEntry.CompletedTick,
            lastEntry.CompletedEventSequence, lastEntry.Prompts[view.Key]));
        var frame = new MatchRecoveryFrame(state.RoomId, lastEntry.CompletedTick, lastEntry.CompletedEventSequence,
            commands, events, views, [], lastEntry.AuthoritativeState, state) { OpeningSeed = state.Seed };
        var start = Stopwatch.GetTimestamp();
        var errors = MatchRecoveryValidator.Validate(state.RoomId, lastEntry.CompletedEventSequence, commands, events,
            views, lastEntry.AuthoritativeState, lastEntry.CompletedTick);
        var validated = Stopwatch.GetTimestamp();
        Assert.Empty(errors);
        var replayResult = await MatchActionLogReplayer.VerifyFinalStateAsync(state, commands,
            lastEntry.AuthoritativeState, engine, default, events);
        var replayedDirectly = Stopwatch.GetTimestamp();
        Assert.True(replayResult.IsMatch, string.Join("; ", replayResult.Errors));
        MatchSession? replayedSession = null;
        var replayErrors = await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, engine, default,
            replayed => replayedSession = replayed);
        var replayAuditCompleted = Stopwatch.GetTimestamp();
        Assert.Empty(replayErrors);
        var restored = MatchSession.Restore(frame, engine, NoopMatchJournal.Instance, NoopMatchPlayerStore.Instance,
            MatchSessionOptions.Default, replayedSession, null);
        var restoredAt = Stopwatch.GetTimestamp();
        foreach (var (player, view) in views)
            Assert.Equal(MatchStateHasher.HashValue(view.Snapshot), MatchStateHasher.HashValue(restored.SnapshotFor(player)));
        var restoredTail = await restored.ReadEventHistoryAsync("alice", step - 1, 1, default);
        var checkedViews = Stopwatch.GetTimestamp();
        Assert.Single(restoredTail.Batches);
        Assert.Null(restoredTail.NextAfterStep);
        if (Environment.GetEnvironmentVariable("RIFTBOUND_LONG_RECOVERY_TIMINGS") is { Length: > 0 } path)
            await File.AppendAllTextAsync(path, JsonSerializer.Serialize(new
            {
                commands = commands.Length,
                events = events.Length,
                validationMilliseconds = Stopwatch.GetElapsedTime(start, validated).TotalMilliseconds,
                replayMilliseconds = Stopwatch.GetElapsedTime(validated, replayedDirectly).TotalMilliseconds,
                fullRecoveryAuditMilliseconds = Stopwatch.GetElapsedTime(validated, replayAuditCompleted).TotalMilliseconds,
                sessionRestoreMilliseconds = Stopwatch.GetElapsedTime(replayAuditCompleted, restoredAt).TotalMilliseconds,
                restoredHistoryMilliseconds = Stopwatch.GetElapsedTime(restoredAt, checkedViews).TotalMilliseconds
            }) + Environment.NewLine);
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
        await registry.GetOrCreatePlayerRoomAsync(room, default);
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
