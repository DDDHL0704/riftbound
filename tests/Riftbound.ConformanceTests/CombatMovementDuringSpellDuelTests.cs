using System.Text.Json;
using System.Text.Json.Nodes;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class CombatMovementDuringSpellDuelTests
{
    private const string OldBattlefieldId = "BF-B";
    private const string NewBattlefieldId = "BF-A";
    private const string MovingUnitId = "P1-MOVES";
    private const string StayingUnitId = "P1-STAYS";
    private const string EnteringUnitId = "P2-ENTERS";
    private const string NewBattlefieldDefenderOneId = "P2-A-ONE";
    private const string NewBattlefieldDefenderTwoId = "P2-A-TWO";
    private const string RideTheWindId = "P1-RIDE-THE-WIND";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RideTheWindDuringOneBattleDuelKeepsBothBattlefieldsSequentialAndDamageLocal(
        bool oldBattleStillHasBothSides)
    {
        var engine = new CoreRuleEngine();
        var journal = new RecordingJournal();
        var initial = Position(includeStayingUnit: oldBattleStillHasBothSides);
        var game = new MatchSession(initial, engine, journal);
        game.EnsurePlayer("P1");
        game.EnsurePlayer("P2");
        var state = initial;

        var entered = await Submit(game, "P2", new MoveUnitCommand(
            EnteringUnitId, "BASE", $"BATTLEFIELD:{OldBattlefieldId}"),
            new { sourceObjectId = EnteringUnitId, origin = "BASE", destination = $"BATTLEFIELD:{OldBattlefieldId}" });
        state = entered.State;
        Assert.True(entered.Accepted, entered.ErrorMessage);
        Assert.Equal(OldBattlefieldId, state.SpellDuelState.BattlefieldObjectId);

        var firstFocusPass = await Submit(game, "P2", new PassFocusCommand(), new { });
        state = firstFocusPass.State;
        Assert.True(firstFocusPass.Accepted, firstFocusPass.ErrorMessage);
        Assert.Equal("P1", state.FocusPlayerId);
        Assert.Equal(OldBattlefieldId, state.SpellDuelState.BattlefieldObjectId);

        var rideCommand = new PlayCardCommand(
            RideTheWindId,
            "OGN·173/298",
            [MovingUnitId],
            Destination: $"BATTLEFIELD:{NewBattlefieldId}");
        var ridePrompt = game.PromptFor("P1");
        Assert.NotNull(ridePrompt.PromptId);
        Assert.NotNull(ridePrompt.SnapshotTick);
        var quote = await game.PreviewPlayCardAsync("P1", new PlayCostPreviewRequestDto(
            "ride-the-wind-quote", ridePrompt.PromptId!, ridePrompt.SnapshotTick!.Value, rideCommand), CancellationToken.None);
        Assert.True(quote.IsValid && quote.CanPay, quote.Message);
        var ride = await Submit(game, "P1", rideCommand,
            new
            {
                sourceObjectId = RideTheWindId,
                cardNo = "OGN·173/298",
                targetObjectIds = new[] { MovingUnitId },
                optionalCosts = Array.Empty<string>(),
                destination = $"BATTLEFIELD:{NewBattlefieldId}"
            });
        state = ride.State;
        Assert.True(ride.Accepted, ride.ErrorMessage);
        Assert.Equal(OldBattlefieldId, state.SpellDuelState.BattlefieldObjectId);
        Assert.Contains(state.StackItems, item => item.SourceObjectId == RideTheWindId);

        while (state.StackItems.Count > 0)
        {
            var priorityPlayerId = Assert.IsType<string>(state.PriorityPlayerId);
            var passed = await Submit(game, priorityPlayerId, new PassPriorityCommand(), new { });
            state = passed.State;
            Assert.True(passed.Accepted, passed.ErrorMessage);
        }

        Assert.Equal(NewBattlefieldId, state.ObjectLocations[MovingUnitId].BattlefieldObjectId);
        Assert.Equal(OldBattlefieldId, state.SpellDuelState.BattlefieldObjectId);
        Assert.Equal(OldBattlefieldId, state.BattleState.BattlefieldObjectId);
        Assert.Equal([EnteringUnitId], state.BattleState.AttackerObjectIds);
        Assert.Equal(oldBattleStillHasBothSides ? [StayingUnitId] : Array.Empty<string>(),
            state.BattleState.DefenderObjectIds);
        AssertRestoredProjection(state, engine);

        ResolutionResult? oldDuelClosed = null;
        while (state.SpellDuelState.IsActive
            && string.Equals(state.SpellDuelState.BattlefieldObjectId, OldBattlefieldId, StringComparison.Ordinal))
        {
            var focusPlayerId = Assert.IsType<string>(state.FocusPlayerId);
            var passed = await Submit(game, focusPlayerId, new PassFocusCommand(), new { });
            oldDuelClosed = passed;
            state = passed.State;
            Assert.True(passed.Accepted, passed.ErrorMessage);
        }

        if (oldBattleStillHasBothSides)
        {
            Assert.Equal("BATTLE_TASKS", state.PendingTaskQueue.Phase);
            var battlefieldPrompt = game.PromptFor("P2");
            Assert.Equal(PromptTypes.BattleDeclaration, battlefieldPrompt.View?.Type);
            Assert.Equal(OldBattlefieldId, battlefieldPrompt.View?.RelatedBattlefieldId);

            var oldBattle = await Submit(game, "P2", new DeclareBattleCommand(
                OldBattlefieldId, [EnteringUnitId], [StayingUnitId], ["COMBAT_ASSIGNMENT"]),
                new
                {
                    battlefieldId = OldBattlefieldId,
                    attackerObjectIds = new[] { EnteringUnitId },
                    defenderObjectIds = new[] { StayingUnitId },
                    optionalCosts = new[] { "COMBAT_ASSIGNMENT" },
                    battlefieldTargetObjectIds = Array.Empty<string>()
                });
            state = oldBattle.State;
            Assert.True(oldBattle.Accepted, oldBattle.ErrorMessage);
            Assert.Contains(oldBattle.Events, gameEvent => gameEvent.Kind == "BATTLE_DECLARED"
                && Equals(gameEvent.Payload["battlefieldId"], OldBattlefieldId));

            while (state.StackItems.Count > 0 || !string.IsNullOrWhiteSpace(state.PriorityPlayerId))
            {
                var priorityPlayerId = Assert.IsType<string>(state.PriorityPlayerId);
                var passed = await Submit(game, priorityPlayerId, new PassPriorityCommand(), new { });
                state = passed.State;
                Assert.True(passed.Accepted, passed.ErrorMessage);
            }
        }
        else
        {
            Assert.DoesNotContain(oldDuelClosed!.Events, gameEvent => gameEvent.Kind == "BATTLE_DAMAGE_ASSIGNMENT_OPENED"
                && Equals(gameEvent.Payload.GetValueOrDefault("battlefieldObjectId"), OldBattlefieldId));
            Assert.Contains(oldDuelClosed.Events, gameEvent => gameEvent.Kind == "BATTLE_CLOSED"
                && Equals(gameEvent.Payload.GetValueOrDefault("battlefieldId"), OldBattlefieldId));
        }

        Assert.Equal(NewBattlefieldId, state.SpellDuelState.BattlefieldObjectId);
        Assert.Equal(PromptTypes.SpellDuelFocus, game.PromptFor(state.FocusPlayerId!).View?.Type);

        while (state.SpellDuelState.IsActive
            && string.Equals(state.SpellDuelState.BattlefieldObjectId, NewBattlefieldId, StringComparison.Ordinal))
        {
            var focusPlayerId = Assert.IsType<string>(state.FocusPlayerId);
            var passed = await Submit(game, focusPlayerId, new PassFocusCommand(), new { });
            state = passed.State;
            Assert.True(passed.Accepted, passed.ErrorMessage);
        }

        Assert.Equal("BATTLE_TASKS", state.PendingTaskQueue.Phase);
        var newBattlePrompt = game.PromptFor("P1");
        Assert.Equal(PromptTypes.BattleDeclaration, newBattlePrompt.View?.Type);
        Assert.Equal(NewBattlefieldId, newBattlePrompt.View?.RelatedBattlefieldId);

        var newBattle = await Submit(game, "P1", new DeclareBattleCommand(
            NewBattlefieldId,
            [MovingUnitId],
            [NewBattlefieldDefenderOneId, NewBattlefieldDefenderTwoId],
            ["COMBAT_ASSIGNMENT"]),
            new
            {
                battlefieldId = NewBattlefieldId,
                attackerObjectIds = new[] { MovingUnitId },
                defenderObjectIds = new[] { NewBattlefieldDefenderOneId, NewBattlefieldDefenderTwoId },
                optionalCosts = new[] { "COMBAT_ASSIGNMENT" },
                battlefieldTargetObjectIds = Array.Empty<string>()
            });
        state = newBattle.State;
        Assert.True(newBattle.Accepted, newBattle.ErrorMessage);

        while (state.StackItems.Count > 0 || !string.IsNullOrWhiteSpace(state.PriorityPlayerId))
        {
            var priorityPlayerId = Assert.IsType<string>(state.PriorityPlayerId);
            var passed = await Submit(game, priorityPlayerId, new PassPriorityCommand(), new { });
            state = passed.State;
            Assert.True(passed.Accepted, passed.ErrorMessage);
        }

        Assert.Equal(PromptTypes.AssignCombatDamage, game.PromptFor("P1").View?.Type);
        var attackerDamagePrompt = game.PromptFor("P1");
        var attackerDamageMetadata = attackerDamagePrompt.View!.Metadata!;
        var attackerLegalTargets = Assert.IsAssignableFrom<IReadOnlyDictionary<string, IReadOnlyList<string>>>(
            attackerDamageMetadata["legalTargets"]);
        Assert.Equal([NewBattlefieldDefenderOneId, NewBattlefieldDefenderTwoId], attackerLegalTargets[MovingUnitId]);
        Assert.DoesNotContain(StayingUnitId, attackerLegalTargets[MovingUnitId]);
        Assert.DoesNotContain(EnteringUnitId, attackerLegalTargets.Keys);
        var requiredAssignments = Assert.IsAssignableFrom<IReadOnlyList<IReadOnlyDictionary<string, object?>>>(
            attackerDamageMetadata["requiredAssignments"]);
        var requiredAssignment = Assert.Single(requiredAssignments);
        Assert.Equal(MovingUnitId, requiredAssignment["sourceObjectId"]);
        Assert.Equal([NewBattlefieldDefenderOneId, NewBattlefieldDefenderTwoId],
            Assert.IsAssignableFrom<IReadOnlyList<string>>(requiredAssignment["legalTargetObjectIds"]));

        var beforeInvalidAssignment = MatchStateHasher.Hash(state);
        var invalidAssignment = await Submit(game, "P1", new AssignCombatDamageCommand(
            $"battle:{NewBattlefieldId}", NewBattlefieldId,
            [new(MovingUnitId, StayingUnitId, 3)]),
            new
            {
                battleId = $"battle:{NewBattlefieldId}",
                battlefieldId = NewBattlefieldId,
                assignments = new[] { new { sourceObjectId = MovingUnitId, targetObjectId = StayingUnitId, damage = 3 } }
            });
        Assert.False(invalidAssignment.Accepted);
        Assert.Equal(ErrorCodes.InvalidTarget, invalidAssignment.ErrorCode);
        Assert.Empty(invalidAssignment.Events);
        Assert.Equal(beforeInvalidAssignment, MatchStateHasher.Hash(invalidAssignment.State));
        state = invalidAssignment.State;

        var attackerAssigned = await Submit(game, "P1", new AssignCombatDamageCommand(
            $"battle:{NewBattlefieldId}", NewBattlefieldId,
            [new(MovingUnitId, NewBattlefieldDefenderOneId, 1), new(MovingUnitId, NewBattlefieldDefenderTwoId, 2)]),
            new
            {
                battleId = $"battle:{NewBattlefieldId}",
                battlefieldId = NewBattlefieldId,
                assignments = new[]
                {
                    new { sourceObjectId = MovingUnitId, targetObjectId = NewBattlefieldDefenderOneId, damage = 1 },
                    new { sourceObjectId = MovingUnitId, targetObjectId = NewBattlefieldDefenderTwoId, damage = 2 }
                }
            });
        state = attackerAssigned.State;
        Assert.True(attackerAssigned.Accepted, attackerAssigned.ErrorMessage);
        Assert.Equal("P2", game.PromptFor("P2").View?.Metadata?["assigningPlayerId"]);

        var defenderDamagePrompt = game.PromptFor("P2");
        var defenderDamageMetadata = defenderDamagePrompt.View!.Metadata!;
        var defenderLegalTargets = Assert.IsAssignableFrom<IReadOnlyDictionary<string, IReadOnlyList<string>>>(
            defenderDamageMetadata["legalTargets"]);
        Assert.All(defenderLegalTargets.Values, targets => Assert.Equal([MovingUnitId], targets));
        Assert.DoesNotContain(StayingUnitId, defenderLegalTargets.Keys);
        Assert.DoesNotContain(EnteringUnitId, defenderLegalTargets.Keys);

        var defenderAssigned = await Submit(game, "P2", new AssignCombatDamageCommand(
            $"battle:{NewBattlefieldId}", NewBattlefieldId,
            [new(NewBattlefieldDefenderOneId, MovingUnitId, 1), new(NewBattlefieldDefenderTwoId, MovingUnitId, 1)]),
            new
            {
                battleId = $"battle:{NewBattlefieldId}",
                battlefieldId = NewBattlefieldId,
                assignments = new[]
                {
                    new { sourceObjectId = NewBattlefieldDefenderOneId, targetObjectId = MovingUnitId, damage = 1 },
                    new { sourceObjectId = NewBattlefieldDefenderTwoId, targetObjectId = MovingUnitId, damage = 1 }
                }
            });
        state = defenderAssigned.State;
        Assert.True(defenderAssigned.Accepted, defenderAssigned.ErrorMessage);
        Assert.Contains(defenderAssigned.Events, gameEvent => gameEvent.Kind == "COMBAT_DAMAGE_ASSIGNED");
        Assert.DoesNotContain(state.PendingTaskQueue.Tasks, task => task.Kind is "START_SPELL_DUEL" or "START_BATTLE");
        Assert.Equal([NewBattlefieldId, OldBattlefieldId], state.BattleResolutions.Select(result => result.BattlefieldId));

        var commands = journal.Entries.Select(entry => new RecoveredCommand(
            entry.PlayerId, entry.ClientIntentId, entry.CommandType, entry.RawCommand,
            entry.StartedTick, entry.CompletedTick, entry.StartedEventSequence, entry.CompletedEventSequence,
            entry.Accepted, entry.ErrorMessage)
        {
            ErrorCode = entry.ErrorCode,
            TypedCommand = entry.TypedCommand,
            RuleInputs = entry.RuleInputs
        }).ToArray();
        var events = journal.Entries.SelectMany(entry => entry.Events.Select((gameEvent, index) =>
            new RecoveredEvent(entry.StartedEventSequence + index + 1, entry.CompletedTick, index, gameEvent))).ToArray();
        var replay = await MatchActionLogReplayer.VerifyFinalStateAsync(initial, commands, state, engine, default, events);
        Assert.True(replay.IsMatch, string.Join("; ", replay.Errors));

        AssertRestoredProjection(state, engine);
    }

    [Fact]
    public async Task NewlyContestedEarlierBattlefieldWaitsForTheActiveNonBattleDuel()
    {
        var engine = new CoreRuleEngine();
        var prepared = Position();
        var cards = prepared.CardObjects.ToDictionary(StringComparer.Ordinal);
        cards["BF-B"] = cards["BF-B"] with { ControllerId = "P2" };
        cards["P1-SETUP"] = Unit("P1-SETUP", "P1", 2);
        var zones = prepared.PlayerZones.ToDictionary(StringComparer.Ordinal);
        zones["P1"] = zones["P1"] with { Base = ["P1-SETUP"] };
        zones["P2"] = zones["P2"] with { Base = [], Hand = [EnteringUnitId] };
        var locations = prepared.ObjectLocations.ToDictionary(StringComparer.Ordinal);
        locations["P1-SETUP"] = new("P1", "BASE");
        locations[EnteringUnitId] = new("P2", "HAND");
        var initial = prepared with
        {
            ActivePlayerId = "P1",
            TurnPlayerId = "P1",
            CardObjects = cards,
            PlayerZones = zones,
            ObjectLocations = locations
        };

        var game = new MatchSession(initial, engine, new RecordingJournal());
        game.EnsurePlayer("P1");
        game.EnsurePlayer("P2");
        var entered = await Submit(game, "P1", new MoveUnitCommand(
            "P1-SETUP", "BASE", $"BATTLEFIELD:{OldBattlefieldId}"),
            new { sourceObjectId = "P1-SETUP", origin = "BASE", destination = $"BATTLEFIELD:{OldBattlefieldId}" });
        var state = entered.State;
        Assert.True(entered.Accepted, entered.ErrorMessage);
        Assert.Equal(OldBattlefieldId, state.SpellDuelState.BattlefieldObjectId);
        Assert.False(CoreRuleEngine.IsInitialBattleDuel(state, out _));

        var rideCommand = new PlayCardCommand(
            RideTheWindId,
            "OGN·173/298",
            [MovingUnitId],
            Destination: $"BATTLEFIELD:{NewBattlefieldId}");
        var quotePrompt = game.PromptFor("P1");
        var quote = await game.PreviewPlayCardAsync("P1", new PlayCostPreviewRequestDto(
            "ordinary-duel-ride-quote", quotePrompt.PromptId!, quotePrompt.SnapshotTick!.Value, rideCommand), CancellationToken.None);
        Assert.True(quote.IsValid && quote.CanPay, quote.Message);
        var ride = await Submit(game, "P1", rideCommand,
            new
            {
                sourceObjectId = RideTheWindId,
                cardNo = "OGN·173/298",
                targetObjectIds = new[] { MovingUnitId },
                optionalCosts = Array.Empty<string>(),
                destination = $"BATTLEFIELD:{NewBattlefieldId}"
            });
        state = ride.State;
        Assert.True(ride.Accepted, ride.ErrorMessage);

        while (state.StackItems.Count > 0)
        {
            var priorityPlayerId = Assert.IsType<string>(state.PriorityPlayerId);
            var passed = await Submit(game, priorityPlayerId, new PassPriorityCommand(), new { });
            state = passed.State;
            Assert.True(passed.Accepted, passed.ErrorMessage);
        }

        while (state.SpellDuelState.IsActive
            && string.Equals(state.SpellDuelState.BattlefieldObjectId, OldBattlefieldId, StringComparison.Ordinal))
        {
            var focusPlayerId = Assert.IsType<string>(state.FocusPlayerId);
            var passed = await Submit(game, focusPlayerId, new PassFocusCommand(), new { });
            state = passed.State;
            Assert.True(passed.Accepted, passed.ErrorMessage);
        }

        Assert.Equal(NewBattlefieldId, state.SpellDuelState.BattlefieldObjectId);
        Assert.Equal("SPELL_DUEL_TASKS", state.PendingTaskQueue.Phase);
        Assert.Equal(NewBattlefieldId, game.PromptFor("P1").View?.RelatedBattlefieldId);

        while (state.SpellDuelState.IsActive
            && string.Equals(state.SpellDuelState.BattlefieldObjectId, NewBattlefieldId, StringComparison.Ordinal))
        {
            var focusPlayerId = Assert.IsType<string>(state.FocusPlayerId);
            var passed = await Submit(game, focusPlayerId, new PassFocusCommand(), new { });
            state = passed.State;
            Assert.True(passed.Accepted, passed.ErrorMessage);
        }

        Assert.Equal("BATTLE_TASKS", state.PendingTaskQueue.Phase);
        Assert.Equal(NewBattlefieldId, game.PromptFor("P1").View?.RelatedBattlefieldId);
    }

    private static void AssertRestoredProjection(MatchState state, CoreRuleEngine engine)
    {
        // The journal replay starts from a test position. Hydrate persisted
        // state separately to check the projections while the duel is open.
        var restoredState = JsonSerializer.Deserialize<MatchState>(JsonSerializer.Serialize(state, WebJson), WebJson)!;
        Assert.Equal(MatchStateHasher.Hash(state), MatchStateHasher.Hash(restoredState));
        var restored = new MatchSession(restoredState, engine, new RecordingJournal());
        var snapshots = ResolutionResult.BuildSnapshots(state);
        var prompts = ResolutionResult.BuildPrompts(state);
        foreach (var playerId in state.Seats.Keys)
        {
            restored.EnsurePlayer(playerId);
            Assert.Equal(MatchStateHasher.HashValue(snapshots[playerId]),
                MatchStateHasher.HashValue(restored.SnapshotFor(playerId)));
            Assert.Equal(MatchStateHasher.HashValue(prompts[playerId]),
                MatchStateHasher.HashValue(restored.PromptFor(playerId)));
        }
    }

    private static async Task<ResolutionResult> Submit<TCommand>(
        MatchSession session,
        string playerId,
        TCommand command,
        object wirePayload)
        where TCommand : GameCommand
    {
        var prompt = session.PromptFor(playerId);
        Assert.True(prompt.Actionable, $"{playerId} cannot act on prompt {prompt.View?.Type}.");
        Assert.Contains(command.CmdType, prompt.Actions);
        var payload = JsonSerializer.SerializeToNode(wirePayload, WebJson)!.AsObject();
        payload["cmdType"] = command.CmdType;
        payload["promptId"] = prompt.PromptId;
        payload["snapshotTick"] = prompt.SnapshotTick;
        var rawCommand = JsonSerializer.SerializeToElement(payload, WebJson);
        return await session.SubmitAsync(
            playerId,
            $"movement-duel-{Interlocked.Increment(ref journalCommandNumber)}",
            command,
            rawCommand,
            CancellationToken.None);
    }

    private static int journalCommandNumber;
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private static MatchState Position(bool includeStayingUnit = true)
    {
        var cards = new Dictionary<string, CardObjectState>(StringComparer.Ordinal)
        {
            ["BF-A"] = Battlefield("BF-A"),
            ["BF-B"] = Battlefield("BF-B") with { ControllerId = "P1" },
            [RideTheWindId] = new(RideTheWindId, cardNo: "OGN·173/298", manaCost: 2,
                tags: [CardObjectTags.SpellCard], ownerId: "P1", controllerId: "P1"),
            [MovingUnitId] = Unit(MovingUnitId, "P1", 3),
            [StayingUnitId] = Unit(StayingUnitId, "P1", 2),
            [EnteringUnitId] = Unit(EnteringUnitId, "P2", 2),
            [NewBattlefieldDefenderOneId] = Unit(NewBattlefieldDefenderOneId, "P2", 1),
            [NewBattlefieldDefenderTwoId] = Unit(NewBattlefieldDefenderTwoId, "P2", 1)
        };
        if (!includeStayingUnit)
        {
            cards.Remove(StayingUnitId);
        }
        var locations = new Dictionary<string, ObjectLocationState>(StringComparer.Ordinal)
        {
            ["BF-A"] = new("P2", "BATTLEFIELD", "BF-A"),
            ["BF-B"] = new("P2", "BATTLEFIELD", "BF-B"),
            [MovingUnitId] = new("P1", "BATTLEFIELD", OldBattlefieldId),
            [StayingUnitId] = new("P1", "BATTLEFIELD", OldBattlefieldId),
            [EnteringUnitId] = new("P2", "BASE"),
            [NewBattlefieldDefenderOneId] = new("P2", "BATTLEFIELD", NewBattlefieldId),
            [NewBattlefieldDefenderTwoId] = new("P2", "BATTLEFIELD", NewBattlefieldId)
        };
        if (!includeStayingUnit)
        {
            locations.Remove(StayingUnitId);
        }
        return new MatchState(
            "combat-movement-duel-test",
            0,
            1,
            "P2",
            new Dictionary<string, string>(StringComparer.Ordinal) { ["P1"] = "P1", ["P2"] = "P2" },
            status: MatchStatuses.InProgress,
            readyPlayerIds: ["P1", "P2"],
            turnPlayerId: "P2",
            phase: MatchPhases.Main,
            timingState: TimingStates.NeutralOpen,
            runePools: new Dictionary<string, RunePool>(StringComparer.Ordinal)
            {
                ["P1"] = new(2, 0, new Dictionary<string, int> { [RuneTrait.Purple] = 1 }),
                ["P2"] = RunePool.Empty
            },
            playerZones: new Dictionary<string, PlayerZones>(StringComparer.Ordinal)
            {
                ["P1"] = PlayerZones.Empty with
                {
                    Hand = [RideTheWindId],
                    Battlefields = includeStayingUnit ? [MovingUnitId, StayingUnitId] : [MovingUnitId]
                },
                ["P2"] = PlayerZones.Empty with
                {
                    Base = [EnteringUnitId],
                    Battlefields = ["BF-A", "BF-B", NewBattlefieldDefenderOneId, NewBattlefieldDefenderTwoId]
                }
            },
            cardObjects: cards,
            objectLocations: locations);
    }

    private static CardObjectState Battlefield(string id) => new(
        id,
        cardNo: "OGN·275/298",
        tags: [P6TokenFactoryCatalog.BattlefieldCardTag],
        ownerId: "P2",
        controllerId: "P2");

    private static CardObjectState Unit(string id, string playerId, int power) => new(
        id,
        cardNo: "OGN·175/298",
        power: power,
        tags: [CardObjectTags.UnitCard],
        ownerId: playerId,
        controllerId: playerId);

    private sealed class RecordingJournal : IMatchJournal
    {
        public List<MatchJournalEntry> Entries { get; } = [];

        public ValueTask RecordAsync(MatchJournalEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return ValueTask.CompletedTask;
        }
    }
}
