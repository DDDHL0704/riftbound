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

    // 飓风席卷 asks both players in turn: the second is asked with the first answer already on record.
    [Theory, InlineData(false), InlineData(true)]
    public async Task AMatchSavedInTheMiddleOfAChoiceGoesOnInAnotherRoomUnderALaterVersion(bool opponentHasChosen)
    {
        var resumed = Resume(SavedByTheLastRelease(await Sweep(opponentHasChosen)));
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
    }

    // The gold was spent for its power while the choice went on: that has happened, whatever is chosen in the end.
    [Theory, InlineData(true), InlineData(false)]
    public async Task WhatWasPaidDuringTheChoiceStaysPaidInTheResumedMatch(bool saveTheUnit)
    {
        var opened = await OfficialSettReplacementTests.Open(ReplacementResourceTests.AddResource(
            OfficialSettReplacementTests.Position(power: 0), P4ActivatedAbilityCatalog.GoldTokenUnlCardNo));
        var paid = (await ReplacementResourceTests.Resource(opened.State)).State;

        var resumed = Resume(SavedByTheLastRelease(paid));

        Assert.Equal(1, resumed.RunePools["P2"].Power);
        Assert.DoesNotContain("RESOURCE", resumed.CardObjects.Keys);
        var chosen = await OfficialSettReplacementTests.Choose(resumed, saveTheUnit ? "D" : "DECLINE");
        Assert.True(chosen.Accepted, chosen.ErrorMessage);
        Assert.Equal(saveTheUnit, chosen.State.PlayerZones["P2"].Base.Contains("D"));
        Assert.Equal(saveTheUnit ? 0 : 1, chosen.State.RunePools["P2"].Power);
    }

    // An answer only stands for what was chosen while it leads to the question that is open.
    [Theory, InlineData("answer missing"), InlineData("answer too many"), InlineData("other player asked"), InlineData("other position shown")]
    [InlineData("wrong hash")]
    public async Task TheSameVersionRejectsAnInconsistentChoice(string difference)
    {
        var saved = await Sweep(opponentHasChosen: true);
        var pending = saved.PendingRuleChoice!; var question = pending.Request;
        Assert.NotNull(ResumedMatchState.In("NEW-ROOM", saved));

        Assert.Null(ResumedMatchState.In("NEW-ROOM", saved with { PendingRuleChoice = difference switch
        {
            "wrong hash" => pending with { Answers = [pending.Answers[0] with { RequestHash = new string('0', 64) }] },
            "answer missing" => pending with { Answers = [] },
            "answer too many" => pending with { Answers = [.. pending.Answers, pending.Answers[0]] },
            "other player asked" => pending with { Request = question with { PlayerId = "P2" } },
            _ => pending with { Request = question with { Preview = question.Preview! with { TurnNumber = question.Preview.TurnNumber + 1 } } }
        } }));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task AContinuationMustAccountForEveryAcceptedAnswer(bool answered)
    {
        var saved = SavedByTheLastRelease(await Sweep(answered));
        Assert.NotNull(ResumedMatchState.In("NEW-ROOM", saved));
        Assert.Null(ResumedMatchState.In("NEW-ROOM", saved with { Tick = saved.Tick + 1 }));
        Assert.Null(ResumedMatchState.In("NEW-ROOM", saved with { Tick = saved.Tick - 1 }));
    }

    [Fact]
    public async Task APreviewHashFromAnEarlierReleaseRestartsTheOpponentsPassInANewRoom()
    {
        var first = SavedByTheLastRelease(await Sweep(false)).PendingRuleChoice!.Request;
        var saved = SavedByTheLastRelease(await Sweep(true));
        var pending = saved.PendingRuleChoice!;
        var answer = Assert.Single(pending.Answers) with { RequestHash = MatchStateHasher.HashValue(first) };
        saved = saved with { PendingRuleChoice = pending with { Answers = [answer] } };
        var baseline = ReadRollback(saved);
        Assert.NotEqual(pending.Request.PlayerId, pending.Intent.PlayerId);
        var journal = new TestJournal();
        var room = await new InMemoryMatchSessionRegistry(new CoreRuleEngine(), journal)
            .CreateDevelopmentResumeAsync("NEW-ROOM", baseline, default);
        Assert.Empty(journal.Entries);
        room = await Restart(baseline, journal, baseline);
        var asked = await Step(pending.Intent.PlayerId, new PassPriorityCommand());
        Assert.Equal(baseline.Tick, Assert.Single(journal.Entries).StartedTick);
        Assert.Empty(asked.PendingRuleChoice!.Answers);
        var next = await Step("P2", Answer(asked, "SKIP"));
        var done = await Step("P1", Answer(next, "ENEMY"));
        Assert.Contains("ENEMY", done.PlayerZones["P2"].Hand);
        Assert.Equal(3, journal.Entries.Count);
        Assert.Equal(baseline.Tick + 3, done.Tick);

        async Task<MatchState> Step(string player, GameCommand command)
        {
            var result = await room.SubmitAsync(player, "step-" + journal.Entries.Count, command,
                JsonSerializer.SerializeToElement(command, command.GetType(), JsonSerializerOptions.Web), default);
            Assert.True(result.Accepted, result.ErrorMessage);
            room = await Restart(baseline, journal, result.State);
            return result.State;
        }
    }

    [Fact]
    public async Task AChangedQuestionRestoresTheGoldSpentDuringTheOriginalCommand()
    {
        var opened = await OfficialSettReplacementTests.Open(ReplacementResourceTests.AddResource(
            OfficialSettReplacementTests.Position(power: 0), P4ActivatedAbilityCatalog.GoldTokenUnlCardNo));
        var paid = (await ReplacementResourceTests.Resource(opened.State)).State;
        Assert.DoesNotContain("RESOURCE", paid.CardObjects.Keys);
        var saved = SavedByTheLastRelease(paid);
        var pending = saved.PendingRuleChoice!;
        var old = pending with { Request = pending.Request with { Reason = "是否召回？" } };
        var game = new VenBasicFlowSpellTests.Driver(ReadRollback(saved with { PendingRuleChoice = old }));
        Assert.Contains("RESOURCE", game.State.CardObjects.Keys);
        Assert.Equal(0, game.State.RunePools["P2"].TotalPower);
        await game.Act(old.Intent.PlayerId, new PassPriorityCommand());
        var resource = Assert.Single(game.State.PendingRuleChoice!.Request.Options, option => option.Id.StartsWith("RESOURCE:"));
        await game.Act("P2", Answer(game.State, resource.Id));
        await game.ColdCheckpoint();
        await game.Act("P2", Answer(game.State, "SETT:D:LEGEND:ANY"));
        Assert.Contains("D", game.State.PlayerZones["P2"].Base);
        Assert.DoesNotContain("RESOURCE", game.State.CardObjects.Keys);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task AnIncompatibleQuestionCannotAuthorizeAnInvalidOrigin()
    {
        var saved = SavedByTheLastRelease(await Sweep(true));
        var pending = saved.PendingRuleChoice!;
        var invalid = saved with { PendingRuleChoice = pending with
        {
            Origin = pending.Origin with { TurnNumber = -1 },
            Request = pending.Request with { Reason = "旧版提问" }
        } };
        Assert.Null(ResumedMatchState.In("NEW-ROOM", invalid));
        Assert.Equal("SNAPSHOT_INCOMPATIBLE", Read(invalid).Error);
    }

    private static (MatchState? State, string? Error) Read(MatchState saved) =>
        PostgresDevelopmentMatchStore.ReadSnapshot(JsonSerializer.Serialize(saved, JsonSerializerOptions.Web), validateForResume: true);

    internal static MatchState ReadRollback(MatchState saved)
    {
        var row = Read(saved);
        Assert.Null(row.Error);
        Assert.Equal(saved.Tick, row.State!.Tick);
        var resumed = Resume(row.State);
        Assert.Null(resumed.PendingRuleChoice);
        var origin = saved.PendingRuleChoice!.Origin;
        Assert.Equal(origin.Tick, resumed.Tick);
        Assert.Equal(MatchStateHasher.Hash(ResumedMatchState.In("NEW-ROOM", origin)!), MatchStateHasher.Hash(resumed));
        return resumed;
    }

    private static async Task<MatchState> Sweep(bool opponentHasChosen)
    {
        const string sweep = "OGN·187/298";
        var game = new VenBasicFlowSpellTests.Driver(RadGearTestPosition.Put(
            AloneEnemyBattlefieldTestPosition.Create(), "SPELL", sweep, "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("SPELL", sweep, []));
        await game.Top();
        if (opponentHasChosen) await game.Act("P2", Answer(game.State, "SKIP"));
        Assert.Equal(opponentHasChosen ? 1 : 0, game.State.PendingRuleChoice!.Answers.Count);
        return game.State;
    }

    private static PayCostCommand Answer(MatchState state, string option)
        => new(state.PendingRuleChoice!.Request.Id, CoreRuleEngine.RuleChoiceWindow, [option]);

    // A match remembers what was paid and conquered this turn, who fights and whose unit was taken. The new room has no record of
    // how that came about, and still has to find the match again after a restart: at once, and after every later command.
    [Theory, InlineData("spell paid for"), InlineData("battle under way"), InlineData("unit taken")]
    public async Task TheResumedRoomSurvivesARestart(string left)
    {
        var start = Resume(await LeftWith(left));
        var journal = new TestJournal();
        var room = await new InMemoryMatchSessionRegistry(new CoreRuleEngine(), journal).CreateDevelopmentResumeAsync("NEW-ROOM", start, default);
        await AssertRestarts(start);
        var turn = start.TurnNumber;
        for (var step = 0; start.TurnNumber + 1 >= turn; step++)
        {
            Assert.InRange(step, 0, 20);
            var state = step == 0 ? start : journal.Entries[^1].AuthoritativeState!;
            var (player, command) = Next(state);
            var result = await room.SubmitAsync(player, "next-" + step, command, JsonSerializer.SerializeToElement(command, command.GetType(),
                new JsonSerializerOptions(JsonSerializerDefaults.Web)), default);
            Assert.True(result.Accepted, result.ErrorMessage);
            await AssertRestarts(result.State);
            turn = result.State.TurnNumber;
        }

        // The replay from where the match was left still has to lead to the saved position.
        var last = journal.Entries[^1].AuthoritativeState!;
        await Assert.ThrowsAsync<MatchSessionException>(() => Restart(start, journal, last with { PlayerScores =
            last.PlayerScores.ToDictionary(score => score.Key, score => score.Value + 1) }));

        async Task AssertRestarts(MatchState state)
        {
            var restored = await Restart(start, journal, state);
            foreach (var player in state.Seats.Keys)
                Assert.Equal(JsonSerializer.Serialize(room.SnapshotFor(player)), JsonSerializer.Serialize(restored.SnapshotFor(player)));
        }
    }

    [Fact]
    public async Task ResumedAssemblyCanCancelItsFirstAnswerAndThenAssembleNormally()
    {
        var state = RadGearTestPosition.Put(RadGearTestPosition.Create(), "BLADE", "SFD·178/221", "P1", "BASE");
        state = RadGearTestPosition.Put(state, "PORO", "OGN·210/298", "P1", "BASE");
        state = RadGearTestPosition.Put(state, "MORDE", "RAD·020/167", "P1", "BASE");
        var source = new VenBasicFlowSpellTests.Driver(state);
        var assemble = new AssembleEquipmentCommand("BLADE", "PORO", ["ASSEMBLE_YELLOW", "DESTROY_FRIENDLY_UNIT:MORDE"]);
        await source.Act("P1", assemble);
        var start = Resume(source.State);
        var pending = Assert.IsType<RuleChoiceContinuation>(start.PendingRuleChoice);
        var journal = new TestJournal();
        var room = await new InMemoryMatchSessionRegistry(new CoreRuleEngine(), journal)
            .CreateDevelopmentResumeAsync("NEW-ROOM", start, default);

        async Task<MatchState> Step(string player, GameCommand command)
        {
            var id = "assembly-" + journal.Entries.Count;
            var raw = JsonSerializer.SerializeToElement(command, command.GetType(), JsonSerializerOptions.Web);
            var result = await room.SubmitAsync(player, id, command, raw, default);
            Assert.True(result.Accepted, result.ErrorMessage);
            room = await Restart(start, journal, result.State);
            var count = journal.Entries.Count;
            var retry = await room.SubmitAsync(player, id, command, raw, default);
            Assert.True(retry.Accepted, retry.ErrorMessage);
            Assert.Equal(count, journal.Entries.Count);
            Assert.Equal(MatchStateHasher.Hash(result.State), MatchStateHasher.Hash(retry.State));
            return result.State;
        }

        var cancelled = await Step("P1", Answer(start, "SACRIFICE_RECALL:MORDE:PORO"));
        Assert.Equal("ASSEMBLY_CANCELLED", Assert.Single(Assert.Single(journal.Entries).Events).Kind);
        Assert.Equal(MatchStateHasher.Hash(pending.Origin with { Tick = start.Tick + 1 }), MatchStateHasher.Hash(cancelled));
        foreach (var invalid in new RuleChoiceContinuation?[]
        {
            null,
            pending with { Request = null! },
            pending with { Request = pending.Request with { Id = "another-question" } },
            pending with { Request = pending.Request with { PlayerId = "P2" } },
            pending with { Intent = pending.Intent with { PlayerId = "P2" } },
            pending with { Command = JsonSerializer.SerializeToElement(assemble with { SourceObjectId = "OTHER" }, JsonSerializerOptions.Web) },
            pending with { Command = JsonSerializer.SerializeToElement(assemble with { TargetObjectId = "ALLY" }, JsonSerializerOptions.Web) }
        })
        {
            var error = await Assert.ThrowsAsync<MatchSessionException>(() =>
                Restart(start with { PendingRuleChoice = invalid }, journal, cancelled));
            Assert.Contains("cancelled assembly lacks its original command", error.Message);
        }
        var waiting = await Step("P1", assemble);
        var resolving = await Step("P1", Answer(waiting, "DECLINE"));
        resolving = await Step(resolving.PriorityPlayerId!, new PassPriorityCommand());
        var done = await Step(resolving.PriorityPlayerId!, new PassPriorityCommand());
        Assert.Equal("PORO", done.CardObjects["BLADE"].AttachedToObjectId);
    }

    private static async Task<IMatchSession> Restart(MatchState start, TestJournal journal, MatchState state)
    {
        var sequence = journal.Entries.LastOrDefault()?.CompletedEventSequence ?? 0;
        var snapshots = ResolutionResult.BuildSnapshots(state);
        var prompts = ResolutionResult.BuildPrompts(state);
        var frame = new MatchRecoveryFrame("NEW-ROOM", state.Tick, sequence,
            journal.Entries.Select(entry => new RecoveredCommand(entry.PlayerId, entry.ClientIntentId, entry.CommandType, entry.RawCommand,
                entry.StartedTick, entry.CompletedTick, entry.StartedEventSequence, entry.CompletedEventSequence, entry.Accepted,
                entry.ErrorMessage) { TypedCommand = entry.TypedCommand, ErrorCode = entry.ErrorCode, RuleInputs = entry.RuleInputs }).ToArray(),
            journal.Entries.SelectMany(entry => entry.Events.Select((item, index) =>
                new RecoveredEvent(entry.StartedEventSequence + index + 1, entry.CompletedTick, index, item))).ToArray(),
            state.Seats.Keys.ToDictionary(player => player, player => new RecoveredPlayerView(player, state.Tick, sequence,
                snapshots[player], state.Tick, sequence, prompts[player])),
            [], state, start, MatchReplayRedactor.BuildSpectatorFrame("NEW-ROOM", state.Tick, sequence, [], state))
            { IsDevelopmentResume = true, OpeningSeed = start.Seed };
        frame = MatchRecoveryValidator.ValidateStored(frame, []);
        return await new InMemoryMatchSessionRegistry(new CoreRuleEngine(), journal, new TestRecoveryStore(frame))
            .GetOrCreateAsync("NEW-ROOM", default);
    }

    private static async Task<MatchState> LeftWith(string what)
    {
        const string wind = "OGN·173/298", takeover = "SFD·202/221";
        var state = RadGearTestPosition.Put(RadGearTestPosition.Create("OGN·275/298"), "WIND", wind, "P1", "HAND");
        state = RadGearTestPosition.Put(state, "TAKE", takeover, "P1", "HAND");
        if (what != "spell paid for") state = RadUnitEffectTestFixture.Place(state, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        var game = new VenBasicFlowSpellTests.Driver(state);
        await game.Act("P1", what switch
        {
            "spell paid for" => new PlayCardCommand("WIND", wind, ["ALLY"], Destination: "BATTLEFIELD:BF"),
            "battle under way" => new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []),
            _ => new PlayCardCommand("TAKE", takeover, ["ENEMY"])
        });
        if (what != "battle under way") await game.Top();
        Assert.Equal(what == "battle under way", game.State.BattleState.IsActive);
        Assert.Equal(what == "unit taken" ? "P1" : "P2", game.State.CardObjects["ENEMY"].ControllerId);
        return game.State;
    }

    private static (string Player, GameCommand Command) Next(MatchState state)
        => ResolutionResult.HasOpenOrderTriggersWindow(state) ? (ResolutionResult.OrderTriggersOrderingPlayerId(state)!,
                new OrderTriggersCommand(OrderedTriggerIds: CoreRuleEngine.TriggerResolutionOrderIds(state)))
            : state.PriorityPlayerId is { } priority ? (priority, new PassPriorityCommand())
            : state.FocusPlayerId is { } focus ? (focus, new PassFocusCommand())
            : state.BattleState.IsActive ? ("P1", new DeclareBattleCommand(state.BattleState.BattlefieldObjectId!,
                state.BattleState.AttackerObjectIds, state.BattleState.DefenderObjectIds, ["COMBAT_ASSIGNMENT"]))
            : (state.TurnPlayerId!, new EndTurnCommand());

    // Room and rule version change on resume. The answer hash covers the question without its preview.
    internal static MatchState SavedByTheLastRelease(MatchState state)
    {
        var pending = state.PendingRuleChoice!;
        return Old(state) with { PendingRuleChoice = pending with {
            Origin = Old(pending.Origin),
            Request = pending.Request with { Preview = pending.Request.Preview is { } shown ? Old(shown) : null } } };

        static MatchState Old(MatchState state) => state with { RoomId = "PAUSED",
            RuleInputs = RuleInputIdentity.Current with { ImplementationSha256 = new string('0', 64) } };
    }

    private static MatchState Resume(MatchState saved)
    {
        var resumed = Assert.IsType<MatchState>(ResumedMatchState.In("NEW-ROOM", saved));
        var snapshots = ResolutionResult.BuildSnapshots(resumed);
        var prompts = ResolutionResult.BuildPrompts(resumed);
        Assert.Empty(MatchRecoveryValidator.ValidateComponentStateAndViews(resumed,
            resumed.Seats.Keys.ToDictionary(player => player, player => new RecoveredPlayerView(player, resumed.Tick, 0,
                snapshots[player], resumed.Tick, 0, prompts[player]), StringComparer.Ordinal),
            MatchReplayRedactor.BuildSpectatorFrame("NEW-ROOM", resumed.Tick, 0, [], resumed)));
        return resumed;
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
