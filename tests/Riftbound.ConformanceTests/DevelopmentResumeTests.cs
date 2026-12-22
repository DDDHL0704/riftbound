using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class DevelopmentResumeTests
{
    [Fact]
    public async Task ResumedPositionKeepsViewerProjectionsAndCanContinueWithFreshReconnectTokens()
    {
        var original = new MatchSession("old-room", new CoreRuleEngine());
        original.EnsurePlayer("dhl");
        original.EnsurePlayer("zzy");
        var seeded = await original.SeedScenarioAsync("dhl", "seed", "basic-play",
            JsonSerializer.SerializeToElement(new { cmdType = "DEV_SEED_SCENARIO", scenarioId = "basic-play" }), default);
        Assert.True(seeded.Accepted, seeded.ErrorMessage);

        var journal = new TestJournal();
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), journal);
        var resumedState = seeded.State with { RoomId = "NEW-ROOM", RuleInputs = RuleInputIdentity.Current };
        var resumed = await registry.CreateDevelopmentResumeAsync("new-room", resumedState, default);
        var firstSeat = await resumed.EnsurePlayerAsync("dhl", default);
        var secondSeat = await resumed.EnsurePlayerAsync("zzy", default);

        Assert.Equal(seeded.State.Seats, resumedState.Seats);
        Assert.Equal("P1", firstSeat.Seat);
        Assert.Equal("P2", secondSeat.Seat);
        foreach (var player in new[] { "dhl", "zzy" })
        {
            Assert.Equal(JsonSerializer.Serialize(original.SnapshotFor(player)), JsonSerializer.Serialize(resumed.SnapshotFor(player)));
            Assert.Equal(JsonSerializer.Serialize(original.PromptFor(player) with { PromptId = null }),
                JsonSerializer.Serialize(resumed.PromptFor(player) with { PromptId = null }));
        }
        Assert.DoesNotContain("P1-UNIT-MIGHTY-FAERIE", JsonSerializer.Serialize(resumed.SnapshotFor("zzy")), StringComparison.Ordinal);
        var source = new DevelopmentMatchCandidate("old-room", MatchStatuses.InProgress, DateTimeOffset.UtcNow,
            seeded.State, [new("dhl", "P1"), new("zzy", "P2")], null);
        Assert.False(source.HasParticipant("intruder"));
        Assert.False(source.CanResume("intruder"));

        var command = new PlayCardCommand("P1-UNIT-MIGHTY-FAERIE", "SFD·125/221", []);
        var continued = await resumed.SubmitAsync("dhl", "continue-play", command,
            JsonSerializer.SerializeToElement(command, new JsonSerializerOptions(JsonSerializerDefaults.Web)), default);
        Assert.True(continued.Accepted, continued.ErrorMessage);
        Assert.Equal(seeded.State.Tick + 1, continued.State.Tick);
        Assert.DoesNotContain("P1-UNIT-MIGHTY-FAERIE", continued.State.PlayerZones["dhl"].Hand);

        var entry = Assert.Single(journal.Entries);
        var recoveredCommand = new RecoveredCommand(entry.PlayerId, entry.ClientIntentId, entry.CommandType, entry.RawCommand,
            entry.StartedTick, entry.CompletedTick, entry.StartedEventSequence, entry.CompletedEventSequence, entry.Accepted,
            entry.ErrorMessage) { TypedCommand = entry.TypedCommand, ErrorCode = entry.ErrorCode };
        var events = entry.Events.Select((item, index) => new RecoveredEvent(index + 1, entry.CompletedTick, index, item)).ToArray();
        var views = entry.Snapshots.ToDictionary(pair => pair.Key, pair => new RecoveredPlayerView(pair.Key,
            entry.CompletedTick, entry.CompletedEventSequence, pair.Value, entry.CompletedTick, entry.CompletedEventSequence,
            entry.Prompts[pair.Key]));
        var frame = new MatchRecoveryFrame(entry.RoomId, entry.CompletedTick, entry.CompletedEventSequence,
            [recoveredCommand], events, views, [], continued.State, resumedState, MatchReplayRedactor.BuildSpectatorFrame(entry))
        {
            IsDevelopmentResume = true,
            OpeningSeed = resumedState.Seed
        };
        Assert.Contains(MatchRecoveryValidator.Validate(frame.RoomId, frame.LastEventSequence, frame.Commands, frame.Events,
            frame.PlayerViews, frame.AuthoritativeState, frame.CurrentTick, frame.SpectatorReplayFrame),
            error => error.Contains("command ticks must be contiguous", StringComparison.Ordinal));
        var restored = await new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance,
            new TestRecoveryStore(frame)).GetOrCreateAsync(resumedState.RoomId, default);
        Assert.Equal(JsonSerializer.Serialize(resumed.SnapshotFor("dhl")), JsonSerializer.Serialize(restored.SnapshotFor("dhl")));
        Assert.Equal(JsonSerializer.Serialize(resumed.PromptFor("zzy")), JsonSerializer.Serialize(restored.PromptFor("zzy")));

        var reconnected = await resumed.ReconnectPlayerAsync("dhl", firstSeat.ReconnectToken, default);
        Assert.NotEqual(firstSeat.ReconnectToken, reconnected.ReconnectToken);
        var reconnectedAgain = await resumed.ReconnectPlayerAsync("dhl", reconnected.ReconnectToken, default);
        Assert.NotEqual(reconnected.ReconnectToken, reconnectedAgain.ReconnectToken);
    }

    // 飓风席卷 asks both players in turn: the second is asked with the first answer already on record. Room and rule version
    // are part of what an answer is checked against.
    [Theory, InlineData(false), InlineData(true)]
    public async Task AMatchSavedInTheMiddleOfAChoiceGoesOnInAnotherRoomUnderALaterVersion(bool opponentHasChosen)
    {
        const string sweep = "OGN·187/298";
        var game = new VenBasicFlowSpellTests.Driver(RadGearTestPosition.Put(
            AloneEnemyBattlefieldTestPosition.Create(), "SPELL", sweep, "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("SPELL", sweep, []));
        await game.Top();
        if (opponentHasChosen) await game.Act("P2", Answer(game.State, "SKIP"));
        var saved = SavedByTheLastRelease(game.State) with {
            PendingRuleChoice = CoreRuleEngine.AskRuleChoiceAgain(game.State.PendingRuleChoice!, SavedByTheLastRelease) };
        Assert.Equal(opponentHasChosen ? 1 : 0, saved.PendingRuleChoice!.Answers.Count);

        var resumed = Assert.IsType<MatchState>(ResumedMatchState.In("NEW-ROOM", saved));
        var snapshots = ResolutionResult.BuildSnapshots(resumed);
        var prompts = ResolutionResult.BuildPrompts(resumed);
        Assert.Empty(MatchRecoveryValidator.ValidateComponentStateAndViews(resumed,
            resumed.Seats.Keys.ToDictionary(player => player, player => new RecoveredPlayerView(player, resumed.Tick, 0,
                snapshots[player], resumed.Tick, 0, prompts[player]), StringComparer.Ordinal),
            MatchReplayRedactor.BuildSpectatorFrame("NEW-ROOM", resumed.Tick, 0, [], resumed)));
        var room = await new InMemoryMatchSessionRegistry(new CoreRuleEngine(), new TestJournal())
            .CreateDevelopmentResumeAsync("NEW-ROOM", resumed, default);
        if (!opponentHasChosen) resumed = await Choose("P2", "SKIP");
        Assert.Contains("ENEMY", (await Choose("P1", "ENEMY")).PlayerZones["P2"].Hand);

        async Task<MatchState> Choose(string player, string option)
        {
            var command = Answer(resumed, option);
            var chosen = await room.SubmitAsync(player, "choose-" + player, command,
                JsonSerializer.SerializeToElement(command, new JsonSerializerOptions(JsonSerializerDefaults.Web)), default);
            Assert.True(chosen.Accepted, chosen.ErrorMessage);
            return chosen.State;
        }

        static MatchState SavedByTheLastRelease(MatchState state) => state with { RoomId = "PAUSED",
            RuleInputs = RuleInputIdentity.Current with { ImplementationSha256 = new string('0', 64) } };

        static PayCostCommand Answer(MatchState state, string option)
            => new(state.PendingRuleChoice!.Request.Id, CoreRuleEngine.RuleChoiceWindow, [option]);
    }

    private sealed class TestJournal : IMatchJournal
    {
        public List<MatchJournalEntry> Entries { get; } = [];

        public ValueTask RecordAsync(MatchJournalEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TestRecoveryStore(MatchRecoveryFrame frame) : IMatchRecoveryStore
    {
        public ValueTask<MatchRecoveryFrame?> LoadAsync(string roomId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<MatchRecoveryFrame?>(frame);
    }
}
