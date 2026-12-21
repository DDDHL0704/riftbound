using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Fact]
    public async Task StopAtEveryWindowOnlyNotifiesTheOwningSeatAndRetriesDoNotOverwriteLaterChanges()
    {
        const string room = "RB-WINDOWS";
        var journal = new MatchClockTests.Journal();
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), journal);
        var clients = new RecordingHubClients();
        var alice = CreateHub(clients, new RecordingGroupManager(), "a", registry, authenticatedHandle: "alice");
        var bob = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "b", registry, authenticatedHandle: "bob");
        var session = await registry.GetOrCreatePlayerRoomAsync(room, default);
        await alice.JoinRoom(room, "alice");
        await bob.JoinRoom(room, "bob");
        await alice.Ready(room, "alice", "ready");
        var before = session.PromptFor("bob");
        var count = journal.Entries.Count;
        var notifications = clients.GroupClient.Prompts.Count;
        var snapshots = clients.GroupClient.Snapshots.Count;
        var events = clients.GroupClient.AllEventMessages.Count;
        var on = JsonSerializer.SerializeToElement(new { enabled = true });
        var off = JsonSerializer.SerializeToElement(new { enabled = false });
        Assert.False(before.StopAtEveryWindow);
        var saved = await alice.SetStopAtEveryWindow(room, "alice", "z", on);
        Assert.True(saved.Accepted, saved.Message);
        Assert.True(saved.StopAtEveryWindow);
        var message = Assert.Single(clients.GroupClient.Prompts.Skip(notifications));
        Assert.Equal("alice", message.PlayerId);
        Assert.True(Assert.IsType<ActionPromptDto>(message.Payload).StopAtEveryWindow);
        Assert.Equal(snapshots, clients.GroupClient.Snapshots.Count);
        Assert.Equal(events, clients.GroupClient.AllEventMessages.Count);
        Assert.Equal(MatchStateHasher.HashValue(before), MatchStateHasher.HashValue(session.PromptFor("bob")));
        Assert.True((await alice.SetStopAtEveryWindow(room, "alice", "a", off)).Accepted);
        Assert.Equal(saved, await alice.SetStopAtEveryWindow(room, "alice", "z", on));
        Assert.False(session.PromptFor("alice").StopAtEveryWindow);
        Assert.Equal(count + 2, journal.Entries.Count);
        Assert.Equal(notifications + 2, clients.GroupClient.Prompts.Count);

        await alice.SetStopAtEveryWindow(room, "alice", "back-on", on);
        var sent = clients.GroupClient.Prompts.Count;
        await alice.Ready(room, "alice", "ready");
        var replayed = Assert.Single(clients.GroupClient.Prompts.Skip(sent), p => p.PlayerId == "alice");
        Assert.True(Assert.IsType<ActionPromptDto>(replayed.Payload).StopAtEveryWindow);
    }
}

public sealed partial class BattleDamageAssignmentLifecycleTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task StopAtEveryWindowUsesFirstPriorityHolderAndReplaysInWriteOrder(bool attacker, bool defender)
    {
        var initial = BuildNaturalStartBattleState();
        var engine = new CoreRuleEngine();
        var journal = new MatchClockTests.Journal();
        var session = new MatchSession(initial, engine, journal);
        async Task<ResolutionResult> Act(string player, string id, GameCommand command)
        {
            var result = await session.SubmitAsync(player, id, command, null, default);
            Assert.True(result.Accepted, result.ErrorMessage);
            return result;
        }

        await Act("P1", "b", new SetStopAtEveryWindowCommand(attacker));
        // The IDs deliberately sort in the opposite order to these writes at one event boundary.
        await Act("P2", "z", new SetStopAtEveryWindowCommand(!defender));
        await Act("P2", "a", new SetStopAtEveryWindowCommand(defender));
        var result = await Act("P1", "battle", new DeclareBattleCommand(BattlefieldObjectId,
            [AttackerObjectId], [BulwarkDefenderObjectId, BackRowDefenderObjectId], ["COMBAT_ASSIGNMENT"]));
        Assert.Equal(attacker, result.Prompts["P1"].StopAtEveryWindow);
        Assert.Equal(defender, result.Prompts["P2"].StopAtEveryWindow);
        Assert.Equal(defender, result.Events.Any(e => e.Kind == "BATTLE_RESPONSE_PRIORITY_OPENED"));
        if (defender)
        {
            Assert.Equal("P2", result.State.PriorityPlayerId);
            Assert.Equal(PromptTypes.StackPriority, result.Prompts["P2"].View?.Type);
            Assert.Equal([CommandTypes.PassPriority, CommandTypes.Surrender], result.Prompts["P2"].EnabledActions());
            Assert.False(result.Prompts["P1"].Actionable);
            var passed = await Act("P2", "defend", new PassPriorityCommand());
            Assert.Equal("P1", passed.State.PriorityPlayerId);
            result = await Act("P1", "attack", new PassPriorityCommand());
        }
        Assert.Equal(PromptTypes.AssignCombatDamage, result.Prompts["P1"].View?.Type);
        var commands = journal.Entries.Select(e => new RecoveredCommand(e.PlayerId, e.ClientIntentId,
            e.CommandType, e.RawCommand, e.StartedTick, e.CompletedTick, e.StartedEventSequence,
            e.CompletedEventSequence, e.Accepted, e.ErrorMessage) { TypedCommand = e.TypedCommand, ErrorCode = e.ErrorCode }).ToArray();
        var events = journal.Entries.SelectMany(e => e.Events.Select((item, i) =>
            new RecoveredEvent(e.StartedEventSequence + i + 1, e.CompletedTick, i, item))).ToArray();
        var replay = await MatchActionLogReplayer.VerifyFinalStateAsync(initial, commands, result.State, engine, default, events);
        Assert.True(replay.IsMatch, string.Join("\n", replay.Errors));
    }
}

public sealed partial class SealedSubmittedOpeningTests
{
    [Fact]
    public async Task StopAtEveryWindowSurvivesGameChangeAndColdRecoveryWithoutPublicEvents()
    {
        var run = new Run(3);
        await run.Join("alice");
        await run.Join("bob");
        await run.Choose();
        await OpenCurrentGame(run, 3);
        var before = run.Live.PromptFor("alice");
        await run.Act("alice", new SetStopAtEveryWindowCommand(true));
        var entry = run.Journal.Entries[^1];
        Assert.Empty(entry.Events);
        Assert.Empty(entry.Snapshots);
        Assert.Empty(entry.Prompts);
        Assert.Equal(entry.StartedTick, entry.CompletedTick);
        Assert.Equal(entry.StartedEventSequence, entry.CompletedEventSequence);
        Assert.Equal(before.PromptId, run.Live.PromptFor("alice").PromptId);
        var ended = await run.Act("bob", new SurrenderCommand());
        Assert.True(ended.Prompts["alice"].StopAtEveryWindow);
        Assert.False(ended.Prompts["bob"].StopAtEveryWindow);
        Assert.False(run.Journal.Entries[^1].Prompts["alice"].StopAtEveryWindow);
        await run.Cold();
        Assert.True(run.Live.PromptFor("alice").StopAtEveryWindow);
        Assert.False(run.Live.PromptFor("bob").StopAtEveryWindow);
    }
}
