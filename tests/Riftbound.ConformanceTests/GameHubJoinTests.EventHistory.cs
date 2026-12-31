using System.Diagnostics;
using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Theory]
    [InlineData(false, 4)]
    [InlineData(true, 4)]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    public async Task TranspositionMageKeepsHandEligibilityOutOfOpponentHistoryAndPassReceipt(bool foreignTarget, int power)
    {
        var state = TranspositionMageActivatedAbilityTests.Position(targetOwnedByOpponent: foreignTarget, targetPower: power);
        var journal = new RecordingMatchJournal();
        var session = new MatchSession(state, new CoreRuleEngine(), journal);
        var ability = new ActivateAbilityCommand("MAGE", P4ActivatedAbilityCatalog.TranspositionMageAbilityId, ["TARGET"]);
        Assert.True((await session.SubmitAsync("P1", "activate", ability, null, default)).Accepted);
        Assert.True((await session.SubmitAsync("P1", "pass", new PassPriorityCommand(), null, default)).Accepted);

        // The opponent's pass resolves the skill. The receipt must match their own broadcast.
        var clients = new RecordingHubClients();
        var hub = CreateHub(clients, new RecordingGroupManager(), "connection-2",
            new FixedMatchSessionRegistry(session), authenticatedHandle: "P2");
        var receipt = await hub.SubmitIntent(state.RoomId, "P2", "resolve", CityRaw(new PassPriorityCommand()));
        Assert.True(receipt.Accepted, receipt.Message);
        var opponent = EventsFor(clients, "P2");
        var controller = EventsFor(clients, "P1");
        var entry = journal.Entries[^1];
        Assert.Contains("TARGET", entry.AuthoritativeState.PlayerZones[foreignTarget ? "P2" : "P1"].Hand);
        if (power == 0)
        {
            var reason = Assert.Single(entry.Events, e => e.Kind == "ABILITY_NO_EFFECT");
            Assert.Equal("NO_ELIGIBLE_HAND_UNIT", reason.Payload["reason"]);
            Assert.Equal(reason.Description, Assert.Single(controller, e => e.Kind == reason.Kind).Description);
            Assert.Null(entry.AuthoritativeState.PendingEffectPlay);
        }
        else
        {
            Assert.Empty(Assert.IsType<PendingEffectPlayState>(entry.AuthoritativeState.PendingEffectPlay).Sources);
            Assert.DoesNotContain(entry.Events, e => e.Kind == "ABILITY_NO_EFFECT");
        }
        Assert.Null(entry.AuthoritativeState.PriorityPlayerId);
        Assert.Equal(opponent.Count, receipt.Followup!.EventCount);
        Assert.Equal(opponent.Select(e => e.Kind), receipt.Followup.EventKinds);
        Assert.Equal(opponent.Select((e, index) => (index, e.Kind)), receipt.Followup.EventRefs!.Select(e => (e.Order, e.Kind)));
        EventPrivacyGuard.AssertJournal(journal.Entries);

        var history = await session.ReadEventHistoryAsync("P2", 0, 100, default);
        Assert.Same(opponent, history.Batches[^1].Payload);
        var stored = JsonSerializer.Deserialize<GameEvent[]>(JsonSerializer.Serialize(entry.Events))!;
        var spectator = MatchReplayRedactor.BuildSpectatorFrame(entry with { Events = stored });
        Assert.Equal(entry.CompletedEventSequence, spectator.EventSequence);
        Assert.Equal(controller.Select(e => e.Description),
            GameEventObjectRefProjector.ProjectEvents(stored, entry.AuthoritativeState, "P1").Select(e => e.Description));
        foreach (var visible in new[] { opponent, spectator.Events })
        {
            Assert.Equal(entry.Events.Where(e => e.Kind != "ABILITY_NO_EFFECT").Select(e => e.Kind), visible.Select(e => e.Kind));
            Assert.Contains(visible, e => e.Kind == "UNIT_RETURNED_TO_HAND");
            Assert.DoesNotContain(visible, e => e.Description.Contains("符合战力限制", StringComparison.Ordinal));
            Assert.DoesNotContain("NO_ELIGIBLE_HAND_UNIT", JsonSerializer.Serialize(visible), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task CityReadyBeforeRegistrationStaysRejectedAfterColdReplay()
    {
        var run = await CityRun.Create(OpeningRules.S5CityMode1, practice: false);
        var (deck, reserve) = await CityDeck();
        await CheckColdRetry(run, "alice", new ReadyCommand(), async () =>
        {
            await run.Act("alice", CityCommand(deck, reserve));
            await run.Act(run.Other, CityCommand(deck, reserve));
            Assert.Contains("READY", run.Live.PromptFor("alice").EnabledActions());
        }, ErrorCodes.PhaseNotAllowed);
        await run.Act("alice", new ReadyCommand());
    }

    [Fact]
    public async Task RetryingLastDeckAtSameTickDoesNotSendPreparationOverMulligan()
    {
        var run = await CityRun.Create(OpeningRules.Standard, practice: false);
        var (deck, _) = await CityDeck();
        var submit = new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck, deck.RuneDeck, deck.Battlefields);
        await run.Act("alice", submit);
        await CheckColdRetry(run, run.Other, submit, async () =>
        {
            var tick = run.State.Tick;
            await run.Act("alice", new ReadyCommand());
            await run.Act(run.Other, new ReadyCommand());
            Assert.Equal(tick, run.State.Tick);
            Assert.Equal(MatchPhases.Mulligan, run.State.Phase);
        });
    }

    [Fact]
    public async Task RetryingFirstGameMulliganInGameTwoKeepsOriginalSummary()
    {
        var run = await CityRun.Create(OpeningRules.Standard, practice: false, bestOf: 3);
        var (deck, reserve) = await CityDeck();
        await ChooseCitySeriesOrder(run, "alice");
        foreach (var player in new[] { "alice", run.Other })
        {
            await run.Act(player, CityCommand(deck, reserve));
            await run.Act(player, new ChooseSeriesBattlefieldCommand(deck.Battlefields[0]));
        }
        await run.Act("alice", new ReadyCommand());
        await run.Act(run.Other, new ReadyCommand());
        await CheckColdRetry(run, "alice", new MulliganCommand([]), async () =>
        {
            await run.Act(run.Other, new MulliganCommand([]));
            await run.Act(run.Other, new SurrenderCommand());
            Assert.Equal(2, run.Live.SnapshotFor("alice").Series!.GameNumber);
        });
    }

    private static async Task CheckColdRetry(CityRun run, string player, GameCommand command, Func<Task> advance,
        string? rejection = null)
    {
        Assert.True(run.Live.RewindAllowed);
        var room = run.State.RoomId;
        var raw = CityRaw(command);
        var hub = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "original", run.Registry, authenticatedHandle: player);
        var first = await hub.SubmitIntent(room, player, "original", raw);
        Assert.Equal(rejection is null, first.Accepted);
        Assert.Equal(rejection, first.ErrorCode);
        if (command is MulliganCommand)
        {
            Assert.NotEmpty(first.Followup!.EventRefs!);
            Assert.True(first.Followup.PromptCount > 0);
        }
        await advance();
        await run.Cold();
        var count = run.Journal.Entries.Count;
        var clients = new RecordingHubClients();
        var retry = await CreateHub(clients, new RecordingGroupManager(), "retry", run.Registry, authenticatedHandle: player)
            .SubmitIntent(room, player, "original", raw);
        Assert.Equal(JsonSerializer.Serialize(first), JsonSerializer.Serialize(retry));
        AssertNoCommandPush(clients);
        Assert.Equal(count, run.Journal.Entries.Count);
    }

    [Fact]
    public async Task RestoredNonRewindReceiptKeepsTheOriginalBatchWithoutPublishingAnotherView()
    {
        var engine = new CoreRuleEngine();
        var clock = new MatchClockTests.TestClock();
        var (session, started, journal) = await MatchClockTests.OpenAsync(engine, clock);
        Assert.False(session.RewindAllowed);
        var player = started.State.ActivePlayerId!;
        var room = session.RoomId;
        var raw = CityRaw(new MulliganCommand([]));
        var hub = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "first",
            new FixedMatchSessionRegistry(session), authenticatedHandle: player);
        var receipt = await hub.SubmitIntent(room, player, "keep", raw);
        Assert.True(receipt.Accepted, receipt.Message);
        Assert.NotEmpty(receipt.Followup!.EventRefs!);
        var other = player == "alice" ? "bob" : "alice";
        var later = await session.SubmitAsync(other, "keep", new MulliganCommand([]), null, default);
        Assert.True(later.Accepted, later.ErrorMessage);
        Assert.True(later.ServerTick > receipt.ServerTick);

        var frame = MatchClockTests.Frame(journal, later.State);
        var cold = new InMemoryMatchSessionRegistry(engine, journal, new MatchClockTests.RecoveryStore(frame),
            NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, timeProvider: clock);
        var restored = await cold.GetOrCreateAsync(room, default);
        var count = journal.Entries.Count;
        var clients = new RecordingHubClients();
        var retry = await CreateHub(clients, new RecordingGroupManager(), "retry", cold, authenticatedHandle: player)
            .SubmitIntent(room, player, "keep", raw);
        Assert.Equal(JsonSerializer.Serialize(receipt), JsonSerializer.Serialize(retry));
        AssertNoCommandPush(clients);
        Assert.Equal(later.ServerTick, restored.SnapshotFor(player).Tick);
        Assert.Equal(count, journal.Entries.Count);
    }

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
        var beforeReconnect = await alice.RequestRewindTargets(room);
        Assert.Null(beforeReconnect.Error);

        var reconnectClients = new RecordingHubClients();
        var reconnected = CreateHub(reconnectClients, new RecordingGroupManager(), "alice-reconnected", registry, authenticatedHandle: "alice");
        await reconnected.Reconnect(room, "alice", token);
        Assert.Single(reconnectClients.CallerClient.JoinedMessages);
        Assert.Empty(reconnectClients.CallerClient.EventMessages);

        var targets = await reconnected.RequestRewindTargets(room);
        Assert.Null(targets.Error);
        Assert.NotEmpty(targets.Targets);
        var view = Assert.IsType<SnapshotDto>(Assert.Single(reconnectClients.CallerClient.Snapshots).Payload);
        Assert.Equal(view.Tick, targets.Tick);
        Assert.Equal(beforeReconnect.Targets, targets.Targets);
        Assert.False(JsonSerializer.SerializeToElement(view, CityJson).TryGetProperty("rewindTargets", out _));
        Assert.Equal(targets.Targets.Count, view.RewindTargetCount);
        Assert.Equal(targets.Targets[^1].Step, view.LastRewindTargetStep);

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
        Assert.Equal(ErrorCodes.AuthenticationRequired, (await anonymous.RequestRewindTargets(room)).Error?.Code);
        Assert.Equal(ErrorCodes.PlayerNotInRoom, (await outsider.RequestRewindTargets(room)).Error?.Code);
        Assert.Equal(ErrorCodes.PlayerNotInRoom, (await otherConnection.RequestRewindTargets(room)).Error?.Code);
        Assert.Equal(ErrorCodes.PlayerNotInRoom, (await alice.RequestRewindTargets("unknown")).Error?.Code);
        Assert.Empty((await alice.RequestRewindTargets(room)).Targets);
        Assert.Null(await registry.FindAsync("unknown", default));
        Assert.Equal(before, MatchStateHasher.HashValue(session.SnapshotFor("alice")));
        Assert.Equal(rowCount, journal.Entries.Count);
        Assert.Equal(2, groups.Added.Count);
        Assert.Empty(clients.CallerClient.Errors);
        Assert.Empty(clients.GroupClient.AllEventMessages);
        await alice.LeaveRoom();
        Assert.Equal(ErrorCodes.PlayerNotInRoom, (await alice.RequestRewindTargets(room)).Error?.Code);
        Assert.Equal(ErrorCodes.PlayerNotInRoom, (await alice.RequestEventHistory(room, 0, 100)).Error?.Code);
    }
}
