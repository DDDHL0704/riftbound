using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class GatekeeperMaduliActivatedAbilityTests
{
    private const string MaduliObjectId = "P1-MADULI";
    private const string PurpleRuneObjectId = "P1-RUNE-PURPLE";
    private const string GreenRuneObjectId = "P1-RUNE-GREEN";
    private const string CapturedBattlefieldObjectId = "P1-BF-CAPTURED";
    private const string LegalBattlefieldObjectId = "P2-BF-LOW";
    private const string StrongBattlefieldObjectId = "P2-BF-STRONG";
    private const string FriendlyBattlefieldObjectId = "P1-BF-FRIENDLY";
    private const string LegalEnemyUnitObjectId = "P2-LOW-UNIT";
    private const string StrongEnemyUnitObjectId = "P2-STRONG-UNIT";

    [Fact]
    public void CatalogExposesGatekeeperMaduliPurpleMoveAbility()
    {
        Assert.True(P4ActivatedAbilityCatalog.TryGetByAbilityId(
            P4ActivatedAbilityCatalog.GatekeeperMaduliMoveAbilityId,
            out var ability));

        Assert.Equal(P4ActivatedAbilityCatalog.GatekeeperMaduliCardNo, ability.SourceCardNo);
        Assert.Equal(P4ActivatedAbilityCatalog.GatekeeperMaduliMoveAbilityEffectKind, ability.EffectKind);
        Assert.Equal(0, ability.ManaCost);
        Assert.Equal(0, ability.PowerCost);
        Assert.Equal(1, ability.RequiredTargetCount);
        Assert.False(ability.ExhaustsSourceAsCost);
        Assert.False(ability.ReactionSpeed);
        var powerCostByTrait = P4ActivatedAbilityCatalog.PowerCostByTraitForAbility(ability);
        Assert.Equal(P4ActivatedAbilityCatalog.GatekeeperMaduliMovePurplePowerCost, powerCostByTrait[RuneTrait.Purple]);
    }

    [Fact]
    public void PromptExposesMaduliRequirementWithPurpleCostLegalBattlefieldTargetAndRecycleChoice()
    {
        var state = BuildMaduliState(
            RunePool.Empty,
            baseObjectIds: [PurpleRuneObjectId],
            extraCardObjects: new Dictionary<string, CardObjectState>(StringComparer.Ordinal)
            {
                [PurpleRuneObjectId] = RuneCard(PurpleRuneObjectId, RuneTrait.Purple)
            });

        var prompt = ResolutionResult.BuildPrompts(state)["P1"];

        var activateCandidate = Assert.Single(
            prompt.Candidates ?? [],
            candidate => string.Equals(candidate.Action, CommandTypes.ActivateAbility, StringComparison.Ordinal));
        Assert.True(activateCandidate.Enabled);
        Assert.Equal([MaduliObjectId], (activateCandidate.Sources ?? []).Select(choice => choice.Id).ToArray());
        var metadata = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(activateCandidate.Metadata);
        var requirement = Assert.Single(
            Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(metadata["sourceRequirements"]),
            entry => string.Equals(entry["abilityId"] as string, P4ActivatedAbilityCatalog.GatekeeperMaduliMoveAbilityId, StringComparison.Ordinal));

        Assert.Equal(MaduliObjectId, requirement["sourceObjectId"]);
        Assert.Equal(P4ActivatedAbilityCatalog.GatekeeperMaduliCardNo, requirement["cardNo"]);
        Assert.Equal(0, requirement["manaCost"]);
        Assert.Equal(0, requirement["powerCost"]);
        var powerCostByTrait = Assert.IsAssignableFrom<IReadOnlyDictionary<string, int>>(requirement["powerCostByTrait"]);
        Assert.Equal(1, powerCostByTrait[RuneTrait.Purple]);
        Assert.Equal(1, requirement["minTargetCount"]);
        Assert.Equal(1, requirement["maxTargetCount"]);
        Assert.False(Assert.IsType<bool>(requirement["exhaustsSource"]));
        Assert.Equal("enemy-controlled-battlefield", requirement["targetScope"]);
        Assert.Equal("move-source-to-target-battlefield", requirement["movePolicy"]);
        Assert.Equal("ordinary-stack-item-before-move", requirement["stackPolicy"]);
        Assert.Equal("payment-plan-typed-purple", requirement["paymentPolicy"]);
        Assert.Equal("implemented", requirement["staticCannotBecomeActivePolicy"]);

        var targetChoicesByIndex = Assert.IsAssignableFrom<IReadOnlyDictionary<string, IReadOnlyList<ActionPromptChoiceDto>>>(
            requirement["targetChoicesByIndex"]);
        Assert.Equal([LegalBattlefieldObjectId, StrongBattlefieldObjectId], targetChoicesByIndex["0"].Select(choice => choice.Id).ToArray());
        Assert.Contains("不会移动", targetChoicesByIndex["0"][1].Reason);

        var paymentResourceChoices = Assert.IsAssignableFrom<IEnumerable<ActionPromptChoiceDto>>(
            requirement["paymentResourceChoices"]).ToArray();
        Assert.Equal([$"RECYCLE_RUNE:{PurpleRuneObjectId}"], paymentResourceChoices.Select(choice => choice.Id).ToArray());
        Assert.DoesNotContain(
            paymentResourceChoices,
            choice => choice.Id.StartsWith("TEMP_PAYMENT_RESOURCE:", StringComparison.Ordinal));
        var paymentResourcePowerByChoice = Assert.IsAssignableFrom<IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>>(
            requirement["paymentResourcePowerByChoice"]);
        Assert.Equal(RuneTrait.Purple, paymentResourcePowerByChoice[$"RECYCLE_RUNE:{PurpleRuneObjectId}"]["trait"]);
        var availablePowerByTraitWithResources = Assert.IsAssignableFrom<IReadOnlyDictionary<string, int>>(
            requirement["availablePowerByTraitWithPaymentResources"]);
        Assert.Equal(1, availablePowerByTraitWithResources[RuneTrait.Purple]);
    }

    [Fact]
    public async Task MaduliCommandPaysPurpleCreatesStackAndResolutionMovesToTargetBattlefield()
    {
        var engine = new CoreRuleEngine();
        var activated = await ActivateMaduliAsync(
            BuildMaduliState(new RunePool(0, 0, new Dictionary<string, int>(StringComparer.Ordinal)
            {
                [RuneTrait.Purple] = 1
            })),
            engine: engine);

        Assert.True(activated.Accepted, activated.ErrorMessage);
        Assert.Equal(["ABILITY_ACTIVATED", "COST_PAID", "STACK_ITEM_ADDED"], activated.Events.Select(gameEvent => gameEvent.Kind).ToArray());
        Assert.Equal(new RunePool(0, 0), activated.State.RunePools["P1"]);
        Assert.False(activated.State.CardObjects[MaduliObjectId].IsExhausted);
        var stackItem = Assert.Single(activated.State.StackItems);
        Assert.Equal(P4ActivatedAbilityCatalog.GatekeeperMaduliMoveAbilityEffectKind, stackItem.EffectKind);
        Assert.Equal([LegalBattlefieldObjectId], stackItem.TargetObjectIds);
        var costEvent = Assert.Single(activated.Events, gameEvent => string.Equals(gameEvent.Kind, "COST_PAID", StringComparison.Ordinal));
        Assert.Equal("ACTIVATE_ABILITY", costEvent.Payload["paymentWindow"]);
        var costPowerByTrait = Assert.IsAssignableFrom<IReadOnlyDictionary<string, int>>(costEvent.Payload["powerByTrait"]);
        Assert.Equal(1, costPowerByTrait[RuneTrait.Purple]);

        var p1Pass = await engine.ResolveAsync(
            activated.State,
            new PlayerIntent("intent-maduli-p1-pass", "P1", CommandTypes.PassPriority),
            new PassPriorityCommand(),
            CancellationToken.None);
        var p2Pass = await engine.ResolveAsync(
            p1Pass.State,
            new PlayerIntent("intent-maduli-p2-pass", "P2", CommandTypes.PassPriority),
            new PassPriorityCommand(),
            CancellationToken.None);

        Assert.True(p2Pass.Accepted, p2Pass.ErrorMessage);
        var defense = Assert.Single(p2Pass.State.StackItems);
        Assert.Equal(StrongEnemyUnitObjectId, defense.SourceObjectId);
        Assert.Equal(UnitEventTimings.PlayerDefend, defense.UnitEvent!.Timing);
        Assert.Equal(LegalBattlefieldObjectId, defense.UnitEvent.DefendedBattlefield!.ObjectId);
        Assert.DoesNotContain(MaduliObjectId, p2Pass.State.PlayerZones["P1"].Base);
        Assert.Contains(MaduliObjectId, p2Pass.State.PlayerZones["P1"].Battlefields);
        Assert.Equal("BATTLEFIELD", p2Pass.State.ObjectLocations[MaduliObjectId].Zone);
        Assert.Equal(LegalBattlefieldObjectId, p2Pass.State.ObjectLocations[MaduliObjectId].BattlefieldObjectId);
        Assert.Contains(p2Pass.Events, gameEvent =>
            string.Equals(gameEvent.Kind, "ABILITY_RESOLVED", StringComparison.Ordinal)
            && string.Equals(gameEvent.Payload["abilityId"] as string, P4ActivatedAbilityCatalog.GatekeeperMaduliMoveAbilityId, StringComparison.Ordinal));
        var moveEvent = Assert.Single(p2Pass.Events, gameEvent => string.Equals(gameEvent.Kind, "UNIT_MOVED_TO_BATTLEFIELD", StringComparison.Ordinal));
        Assert.Equal(MaduliObjectId, moveEvent.Payload["sourceObjectId"]);
        Assert.Equal(LegalBattlefieldObjectId, moveEvent.Payload["battlefieldObjectId"]);
        Assert.Equal("GATEKEEPER_MADULI_PURPLE_MOVE", moveEvent.Payload["movementPermission"]);
        Assert.Equal(6, moveEvent.Payload["sourcePower"]);
        Assert.Equal(3, moveEvent.Payload["enemyUnitPowerSum"]);

        var hound = Assert.IsType<PendingCardChoiceState>(p2Pass.State.PendingCardChoice);
        Assert.Equal("P2", hound.PlayerId); Assert.Equal(["MOVE_SELF"], hound.LegalObjectIds);
        var declined = await engine.ResolveAsync(p2Pass.State,
            new("intent-maduli-decline-hound", "P2", CommandTypes.ChooseCards),
            new ChooseCardsCommand(hound.ChoiceId, hound.ChoiceWindow, []), CancellationToken.None);
        Assert.True(declined.Accepted, declined.ErrorMessage);
        Assert.Empty(declined.State.StackItems);
        Assert.Equal(TimingStates.SpellDuelOpen, declined.State.TimingState);
        Assert.Equal(StrongBattlefieldObjectId, declined.State.ObjectLocations[StrongEnemyUnitObjectId].BattlefieldObjectId);
    }

    [Fact]
    public async Task MaduliMovesToOwnBattlefieldControlledByOpponentAndStartsSpellDuel()
    {
        var state = BuildCapturedBattlefieldState();
        Assert.Equal([CapturedBattlefieldObjectId], MaduliPromptTargets(state));

        var engine = new CoreRuleEngine();
        var activated = await ActivateMaduliAsync(state, engine: engine, target: CapturedBattlefieldObjectId);
        Assert.True(activated.Accepted, activated.ErrorMessage);
        var paid = Assert.Single(activated.Events, e => e.Kind == "COST_PAID");
        Assert.Equal(1, Assert.IsAssignableFrom<IReadOnlyDictionary<string, int>>(paid.Payload["powerByTrait"])[RuneTrait.Purple]);
        Assert.Equal(RunePool.Empty, activated.State.RunePools["P1"]);
        Assert.Equal([CapturedBattlefieldObjectId], Assert.Single(activated.State.StackItems).TargetObjectIds);
        Assert.Contains(MaduliObjectId, activated.State.PlayerZones["P1"].Base);

        var resolved = await PassBothAsync(engine, activated.State);
        var move = Assert.Single(resolved.Events, e => e.Kind == "UNIT_MOVED_TO_BATTLEFIELD");
        Assert.Equal(12, move.Payload["sourcePower"]);
        Assert.Equal(10, move.Payload["enemyUnitPowerSum"]);
        Assert.Equal(CapturedBattlefieldObjectId, resolved.State.ObjectLocations[MaduliObjectId].BattlefieldObjectId);
        Assert.DoesNotContain(MaduliObjectId, resolved.State.PlayerZones["P1"].Base);
        Assert.Contains(resolved.Events, e => e.Kind == "BATTLEFIELD_CONTESTED");
        Assert.True(resolved.State.BattlefieldStates[CapturedBattlefieldObjectId].Contested);
        Assert.Contains(resolved.Events, e => e.Kind == "SPELL_DUEL_STARTED");
        Assert.Equal(TimingStates.SpellDuelOpen, resolved.State.TimingState);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(11)]
    public async Task MaduliCannotMoveToCapturedBattlefieldWithEqualOrGreaterEnemyPower(int secondEnemyPower)
    {
        var state = BuildCapturedBattlefieldState(secondEnemyPower);
        Assert.Equal([CapturedBattlefieldObjectId], MaduliPromptTargets(state));
        var game = new VenBasicFlowSpellTests.Driver(state);
        await game.Act("P1", MaduliCommand([CapturedBattlefieldObjectId]));
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        await game.Top();
        Assert.Contains(MaduliObjectId, game.State.PlayerZones["P1"].Base);
        Assert.Contains(game.Events(), e => e.Event.Kind == "ABILITY_NO_EFFECT");
        await game.Replay();
    }

    [Fact]
    public async Task MaduliDoesNotRefundPurpleWhenEnemyPowerRisesAtCapturedBattlefield()
    {
        var engine = new CoreRuleEngine();
        var activated = await ActivateMaduliAsync(BuildCapturedBattlefieldState(), engine: engine, target: CapturedBattlefieldObjectId);
        Assert.True(activated.Accepted, activated.ErrorMessage);
        Assert.Equal(RunePool.Empty, activated.State.RunePools["P1"]);
        var boosted = activated.State with
        {
            CardObjects = ReplaceCardObject(activated.State.CardObjects, StrongEnemyUnitObjectId,
                activated.State.CardObjects[StrongEnemyUnitObjectId] with { Power = 10 })
        };

        var resolved = await PassBothAsync(engine, boosted);
        Assert.Empty(resolved.State.StackItems);
        Assert.Equal(RunePool.Empty, resolved.State.RunePools["P1"]);
        Assert.Contains(MaduliObjectId, resolved.State.PlayerZones["P1"].Base);
        Assert.Equal("BASE", resolved.State.ObjectLocations[MaduliObjectId].Zone);
        Assert.Contains(resolved.Events, e => e.Kind == "ABILITY_NO_EFFECT"
            && Equals(e.Payload["reason"], "INSUFFICIENT_POWER"));
        Assert.DoesNotContain(resolved.Events, e => e.Kind == "UNIT_MOVED_TO_BATTLEFIELD");
    }

    [Fact]
    public async Task MaduliActivationStalePromptReplayAfterStackPriorityStartsUsesRejectedCacheWithoutMutation()
    {
        var journal = new RecordingMatchJournal();
        var state = BuildMaduliState(new RunePool(0, 0, new Dictionary<string, int>(StringComparer.Ordinal)
        {
            [RuneTrait.Purple] = 1
        }));
        var session = new MatchSession(state, new CoreRuleEngine(), journal);
        session.EnsurePlayer("P1");
        session.EnsurePlayer("P2");

        var prompt = session.PromptFor("P1");
        Assert.True(prompt.Actionable);
        Assert.Contains(CommandTypes.ActivateAbility, prompt.Actions);
        var activateCandidate = Assert.Single(
            prompt.Candidates ?? [],
            candidate => string.Equals(candidate.Action, CommandTypes.ActivateAbility, StringComparison.Ordinal));
        Assert.True(activateCandidate.Enabled);
        Assert.Equal([MaduliObjectId], (activateCandidate.Sources ?? []).Select(choice => choice.Id).ToArray());
        var command = MaduliCommand();
        var staleRawCommand = PromptScopedActivateAbilityRawCommand(command, prompt);
        var changedStaleRawCommand = PromptScopedActivateAbilityRawCommandWithClientNote(command, prompt, "changed-payload");
        const string acceptedClientIntentId = "intent-maduli-before-stale-prompt-replay";
        const string staleClientIntentId = "intent-maduli-stale-prompt-replay";

        var accepted = await session.SubmitAsync(
            "P1",
            acceptedClientIntentId,
            command,
            staleRawCommand,
            CancellationToken.None);

        Assert.True(accepted.Accepted, accepted.ErrorMessage);
        Assert.Equal(["ABILITY_ACTIVATED", "COST_PAID", "STACK_ITEM_ADDED"], accepted.Events.Select(gameEvent => gameEvent.Kind).ToArray());
        Assert.Equal(new RunePool(0, 0), accepted.State.RunePools["P1"]);
        Assert.False(accepted.State.CardObjects[MaduliObjectId].IsExhausted);
        Assert.Equal(TimingStates.NeutralClosed, accepted.State.TimingState);
        Assert.Equal("P1", accepted.State.PriorityPlayerId);
        Assert.Contains(CommandTypes.PassPriority, accepted.Prompts["P1"].Actions);
        Assert.DoesNotContain(CommandTypes.ActivateAbility, accepted.Prompts["P1"].Actions);
        var acceptedStackItem = Assert.Single(accepted.State.StackItems);
        Assert.Equal(P4ActivatedAbilityCatalog.GatekeeperMaduliMoveAbilityEffectKind, acceptedStackItem.EffectKind);
        Assert.Equal([LegalBattlefieldObjectId], acceptedStackItem.TargetObjectIds);
        var acceptedHash = MatchStateHasher.Hash(accepted.State);
        var acceptedPromptsHash = MatchStateHasher.HashValue(accepted.Prompts);
        var acceptedSnapshotsHash = MatchStateHasher.HashValue(accepted.Snapshots);

        var acceptedJournalEntry = Assert.Single(journal.Entries);
        Assert.Equal(state.RoomId, acceptedJournalEntry.RoomId);
        Assert.Equal("P1", acceptedJournalEntry.PlayerId);
        Assert.Equal(acceptedClientIntentId, acceptedJournalEntry.ClientIntentId);
        Assert.Equal(CommandTypes.ActivateAbility, acceptedJournalEntry.CommandType);
        Assert.True(acceptedJournalEntry.Accepted);
        Assert.Null(acceptedJournalEntry.ErrorMessage);
        Assert.True(acceptedJournalEntry.RawCommand.HasValue);
        Assert.Equal(CommandTypes.ActivateAbility, acceptedJournalEntry.RawCommand.Value.GetProperty("cmdType").GetString());
        Assert.Equal(MaduliObjectId, acceptedJournalEntry.RawCommand.Value.GetProperty("sourceObjectId").GetString());
        Assert.Equal(P4ActivatedAbilityCatalog.GatekeeperMaduliMoveAbilityId, acceptedJournalEntry.RawCommand.Value.GetProperty("abilityId").GetString());
        Assert.Equal(
            [LegalBattlefieldObjectId],
            acceptedJournalEntry.RawCommand.Value.GetProperty("targetObjectIds").EnumerateArray().Select(target => target.GetString()!).ToArray());
        Assert.Empty(acceptedJournalEntry.RawCommand.Value.GetProperty("optionalCosts").EnumerateArray());
        Assert.Equal(prompt.PromptId, acceptedJournalEntry.RawCommand.Value.GetProperty("promptId").GetString());
        Assert.Equal(prompt.SnapshotTick, acceptedJournalEntry.RawCommand.Value.GetProperty("snapshotTick").GetInt64());
        Assert.Equal(acceptedHash, MatchStateHasher.Hash(acceptedJournalEntry.AuthoritativeState));
        Assert.Equal(acceptedPromptsHash, MatchStateHasher.HashValue(acceptedJournalEntry.Prompts));
        Assert.Equal(acceptedSnapshotsHash, MatchStateHasher.HashValue(acceptedJournalEntry.Snapshots));

        var replay = await session.SubmitAsync(
            "P1",
            staleClientIntentId,
            command,
            staleRawCommand,
            CancellationToken.None);

        Assert.False(replay.Accepted);
        Assert.Equal(ErrorCodes.PromptExpired, replay.ErrorCode);
        Assert.Empty(replay.Events);
        Assert.Equal(acceptedHash, MatchStateHasher.Hash(replay.State));
        Assert.Equal(accepted.State.Tick, replay.State.Tick);
        Assert.Equal(acceptedPromptsHash, MatchStateHasher.HashValue(replay.Prompts));
        Assert.Equal(acceptedSnapshotsHash, MatchStateHasher.HashValue(replay.Snapshots));
        Assert.Equal(new RunePool(0, 0), replay.State.RunePools["P1"]);
        Assert.False(replay.State.CardObjects[MaduliObjectId].IsExhausted);
        Assert.Equal(TimingStates.NeutralClosed, replay.State.TimingState);
        Assert.Equal("P1", replay.State.PriorityPlayerId);
        Assert.Contains(CommandTypes.PassPriority, replay.Prompts["P1"].Actions);
        Assert.DoesNotContain(CommandTypes.ActivateAbility, replay.Prompts["P1"].Actions);
        var replayStackItem = Assert.Single(replay.State.StackItems);
        Assert.Equal(acceptedStackItem.StackItemId, replayStackItem.StackItemId);
        Assert.Equal(P4ActivatedAbilityCatalog.GatekeeperMaduliMoveAbilityEffectKind, replayStackItem.EffectKind);
        Assert.Equal([LegalBattlefieldObjectId], replayStackItem.TargetObjectIds);

        Assert.Equal(2, journal.Entries.Count);
        var rejectedJournalEntry = journal.Entries[1];
        Assert.Equal(state.RoomId, rejectedJournalEntry.RoomId);
        Assert.Equal("P1", rejectedJournalEntry.PlayerId);
        Assert.Equal(staleClientIntentId, rejectedJournalEntry.ClientIntentId);
        Assert.Equal(CommandTypes.ActivateAbility, rejectedJournalEntry.CommandType);
        Assert.False(rejectedJournalEntry.Accepted);
        Assert.Equal(replay.ErrorMessage, rejectedJournalEntry.ErrorMessage);
        Assert.Empty(rejectedJournalEntry.Events);
        Assert.Equal(acceptedHash, MatchStateHasher.Hash(rejectedJournalEntry.AuthoritativeState));
        Assert.Equal(acceptedPromptsHash, MatchStateHasher.HashValue(rejectedJournalEntry.Prompts));
        Assert.Equal(acceptedSnapshotsHash, MatchStateHasher.HashValue(rejectedJournalEntry.Snapshots));
        Assert.True(rejectedJournalEntry.RawCommand.HasValue);
        Assert.Equal(CommandTypes.ActivateAbility, rejectedJournalEntry.RawCommand.Value.GetProperty("cmdType").GetString());
        Assert.Equal(MaduliObjectId, rejectedJournalEntry.RawCommand.Value.GetProperty("sourceObjectId").GetString());
        Assert.Equal(P4ActivatedAbilityCatalog.GatekeeperMaduliMoveAbilityId, rejectedJournalEntry.RawCommand.Value.GetProperty("abilityId").GetString());
        Assert.Equal(
            [LegalBattlefieldObjectId],
            rejectedJournalEntry.RawCommand.Value.GetProperty("targetObjectIds").EnumerateArray().Select(target => target.GetString()!).ToArray());
        Assert.Empty(rejectedJournalEntry.RawCommand.Value.GetProperty("optionalCosts").EnumerateArray());
        Assert.Equal(prompt.PromptId, rejectedJournalEntry.RawCommand.Value.GetProperty("promptId").GetString());
        Assert.Equal(prompt.SnapshotTick, rejectedJournalEntry.RawCommand.Value.GetProperty("snapshotTick").GetInt64());
        Assert.False(rejectedJournalEntry.RawCommand.Value.TryGetProperty("clientNote", out _));
        var journalHashAfterReplay = MatchStateHasher.HashValue(journal.Entries);

        var duplicateReplay = await session.SubmitAsync(
            "P1",
            staleClientIntentId,
            command,
            staleRawCommand,
            CancellationToken.None);

        Assert.False(duplicateReplay.Accepted);
        Assert.Equal(ErrorCodes.PromptExpired, duplicateReplay.ErrorCode);
        Assert.Equal(replay.ErrorMessage, duplicateReplay.ErrorMessage);
        Assert.Empty(duplicateReplay.Events);
        Assert.Equal(acceptedHash, MatchStateHasher.Hash(duplicateReplay.State));
        Assert.Equal(replay.State.Tick, duplicateReplay.State.Tick);
        Assert.Equal(acceptedPromptsHash, MatchStateHasher.HashValue(duplicateReplay.Prompts));
        Assert.Equal(acceptedSnapshotsHash, MatchStateHasher.HashValue(duplicateReplay.Snapshots));
        Assert.Equal(new RunePool(0, 0), duplicateReplay.State.RunePools["P1"]);
        Assert.False(duplicateReplay.State.CardObjects[MaduliObjectId].IsExhausted);
        Assert.Equal(TimingStates.NeutralClosed, duplicateReplay.State.TimingState);
        Assert.Equal("P1", duplicateReplay.State.PriorityPlayerId);
        Assert.Equal(accepted.State.StackItems, duplicateReplay.State.StackItems);
        Assert.Equal(2, journal.Entries.Count);
        Assert.Equal(journalHashAfterReplay, MatchStateHasher.HashValue(journal.Entries));

        var conflict = await session.SubmitAsync(
            "P1",
            staleClientIntentId,
            command,
            changedStaleRawCommand,
            CancellationToken.None);

        Assert.False(conflict.Accepted);
        Assert.Equal(ErrorCodes.ClientIntentConflict, conflict.ErrorCode);
        Assert.Empty(conflict.Events);
        Assert.Equal(acceptedHash, MatchStateHasher.Hash(conflict.State));
        Assert.Equal(replay.State.Tick, conflict.State.Tick);
        Assert.Equal(acceptedPromptsHash, MatchStateHasher.HashValue(conflict.Prompts));
        Assert.Equal(acceptedSnapshotsHash, MatchStateHasher.HashValue(conflict.Snapshots));
        Assert.Equal(new RunePool(0, 0), conflict.State.RunePools["P1"]);
        Assert.False(conflict.State.CardObjects[MaduliObjectId].IsExhausted);
        Assert.Equal(TimingStates.NeutralClosed, conflict.State.TimingState);
        Assert.Equal("P1", conflict.State.PriorityPlayerId);
        Assert.Equal(accepted.State.StackItems, conflict.State.StackItems);
        Assert.Equal(2, journal.Entries.Count);
        Assert.Equal(journalHashAfterReplay, MatchStateHasher.HashValue(journal.Entries));
        Assert.DoesNotContain(journal.Entries, entry =>
            entry.RawCommand is { } entryRaw
            && entryRaw.TryGetProperty("clientNote", out var clientNote)
            && string.Equals(clientNote.GetString(), "changed-payload", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MaduliCanRecyclePurpleRuneForTypedPurpleShortfall()
    {
        var paymentResourceAction = $"RECYCLE_RUNE:{PurpleRuneObjectId}";
        var state = BuildMaduliState(
            RunePool.Empty,
            baseObjectIds: [PurpleRuneObjectId],
            runeDeckObjectIds: ["P1-RUNE-BOTTOM"],
            extraCardObjects: new Dictionary<string, CardObjectState>(StringComparer.Ordinal)
            {
                [PurpleRuneObjectId] = RuneCard(PurpleRuneObjectId, RuneTrait.Purple),
                ["P1-RUNE-BOTTOM"] = RuneCard("P1-RUNE-BOTTOM", RuneTrait.Green)
            });

        var result = await ActivateMaduliAsync(state, optionalCosts: [paymentResourceAction]);

        Assert.True(result.Accepted, result.ErrorMessage);
        Assert.Equal(["RUNE_RECYCLED", "POWER_GAINED", "ABILITY_ACTIVATED", "COST_PAID", "STACK_ITEM_ADDED"], result.Events.Select(gameEvent => gameEvent.Kind).ToArray());
        Assert.Equal(new RunePool(0, 0), result.State.RunePools["P1"]);
        Assert.DoesNotContain(PurpleRuneObjectId, result.State.PlayerZones["P1"].Base);
        Assert.Equal(["P1-RUNE-BOTTOM", PurpleRuneObjectId], result.State.PlayerZones["P1"].RuneDeck);
        var costEvent = Assert.Single(result.Events, gameEvent => string.Equals(gameEvent.Kind, "COST_PAID", StringComparison.Ordinal));
        Assert.Equal([paymentResourceAction], Assert.IsType<string[]>(costEvent.Payload["paymentResourceActions"]));
        Assert.Equal([PurpleRuneObjectId], Assert.IsType<string[]>(costEvent.Payload["recycledRuneObjectIds"]));
    }

    [Fact]
    public async Task MaduliStackResolutionNoEffectsWhenTargetPowerConditionBecomesStale()
    {
        var engine = new CoreRuleEngine();
        var activated = await ActivateMaduliAsync(
            BuildMaduliState(new RunePool(0, 0, new Dictionary<string, int>(StringComparer.Ordinal)
            {
                [RuneTrait.Purple] = 1
            })),
            engine: engine);
        Assert.True(activated.Accepted, activated.ErrorMessage);
        var staleState = activated.State with
        {
            CardObjects = ReplaceCardObject(
                activated.State.CardObjects,
                LegalEnemyUnitObjectId,
                activated.State.CardObjects[LegalEnemyUnitObjectId] with { Power = 6 })
        };

        var p1Pass = await engine.ResolveAsync(
            staleState,
            new PlayerIntent("intent-maduli-stale-p1-pass", "P1", CommandTypes.PassPriority),
            new PassPriorityCommand(),
            CancellationToken.None);
        var p2Pass = await engine.ResolveAsync(
            p1Pass.State,
            new PlayerIntent("intent-maduli-stale-p2-pass", "P2", CommandTypes.PassPriority),
            new PassPriorityCommand(),
            CancellationToken.None);

        Assert.True(p2Pass.Accepted, p2Pass.ErrorMessage);
        Assert.Empty(p2Pass.State.StackItems);
        Assert.Contains(MaduliObjectId, p2Pass.State.PlayerZones["P1"].Base);
        Assert.Equal("BASE", p2Pass.State.ObjectLocations[MaduliObjectId].Zone);
        Assert.Contains(p2Pass.Events, gameEvent =>
            string.Equals(gameEvent.Kind, "ABILITY_NO_EFFECT", StringComparison.Ordinal)
            && string.Equals(gameEvent.Payload["reason"] as string, "INSUFFICIENT_POWER", StringComparison.Ordinal));
        Assert.DoesNotContain(p2Pass.Events, gameEvent => string.Equals(gameEvent.Kind, "UNIT_MOVED_TO_BATTLEFIELD", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("wrong-timing")]
    [InlineData("hand-source")]
    [InlineData("graveyard-source")]
    [InlineData("face-down-source")]
    [InlineData("enemy-controlled-source")]
    [InlineData("wrong-card-source")]
    [InlineData("dirty-source")]
    [InlineData("friendly-battlefield")]
    [InlineData("uncontrolled-battlefield")]
    [InlineData("non-battlefield-target")]
    [InlineData("dirty-target")]
    [InlineData("stale-target")]
    [InlineData("wrong-trait-recycle")]
    [InlineData("generic-temporary-resource")]
    [InlineData("duplicate-recycle")]
    [InlineData("invalid-recycle")]
    [InlineData("unnecessary-recycle")]
    [InlineData("unsupported-optional-cost")]
    [InlineData("insufficient-purple")]
    public async Task MaduliRejectsInvalidCommandsWithoutMutation(string scenario)
    {
        var state = BuildInvalidScenarioState(scenario);
        var command = scenario switch
        {
            "friendly-battlefield" => MaduliCommand(targetObjectIds: [FriendlyBattlefieldObjectId]),
            "uncontrolled-battlefield" => MaduliCommand(targetObjectIds: ["P2-BF-UNCONTROLLED"]),
            "non-battlefield-target" => MaduliCommand(targetObjectIds: [LegalEnemyUnitObjectId]),
            "dirty-target" => MaduliCommand(targetObjectIds: ["P2-BF-DIRTY"]),
            "stale-target" => MaduliCommand(targetObjectIds: ["P2-BF-STALE"]),
            "wrong-trait-recycle" => MaduliCommand(optionalCosts: [$"RECYCLE_RUNE:{GreenRuneObjectId}"]),
            "generic-temporary-resource" => MaduliCommand(optionalCosts: [RetiredPaymentLedgerTests.ForgedActionId("MALZAHAR:TEMP-MADULI")]),
            "duplicate-recycle" => MaduliCommand(optionalCosts: [$"RECYCLE_RUNE:{PurpleRuneObjectId}", $"RECYCLE_RUNE:{PurpleRuneObjectId}"]),
            "invalid-recycle" => MaduliCommand(optionalCosts: ["RECYCLE_RUNE:P1-RUNE-MISSING"]),
            "unnecessary-recycle" => MaduliCommand(optionalCosts: [$"RECYCLE_RUNE:{PurpleRuneObjectId}"]),
            "unsupported-optional-cost" => MaduliCommand(optionalCosts: ["UNSUPPORTED_OPTIONAL_COST"]),
            _ => MaduliCommand()
        };

        // Retain the original Theory row; CN 164.2.b/430 permits this surplus acquisition.
        if (scenario == "unnecessary-recycle")
        {
            var acquired = await new CoreRuleEngine().ResolveAsync(state,
                new("voluntary-surplus", "P1", "ACTIVATE_ABILITY"), command, default);
            Assert.True(acquired.Accepted, acquired.ErrorMessage);
            Assert.Equal(1, acquired.State.RunePools["P1"].PowerByTrait[RuneTrait.Purple]);
            Assert.DoesNotContain(PurpleRuneObjectId, acquired.State.PlayerZones["P1"].Base);
            Assert.Contains(PurpleRuneObjectId, acquired.State.PlayerZones["P1"].RuneDeck);
            Assert.Single(acquired.Events, e => e.Kind == "RUNE_RECYCLED");
            return;
        }

        if (scenario is "friendly-battlefield" or "dirty-target" or "uncontrolled-battlefield" or "stale-target")
        {
            Assert.Equal([LegalBattlefieldObjectId, StrongBattlefieldObjectId], MaduliPromptTargets(state));
        }

        await AssertRejectedNoMutationAsync(state, command);
    }

    private static string[] MaduliPromptTargets(MatchState state)
    {
        var prompt = ResolutionResult.BuildPrompts(state)["P1"];
        return (prompt.Candidates ?? [])
            .Where(candidate => candidate.Action == CommandTypes.ActivateAbility && candidate.Enabled)
            .SelectMany(candidate => Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(
                candidate.Metadata!["sourceRequirements"]))
            .Where(entry => Equals(entry["abilityId"], P4ActivatedAbilityCatalog.GatekeeperMaduliMoveAbilityId))
            .SelectMany(entry => Assert.IsAssignableFrom<IReadOnlyDictionary<string, IReadOnlyList<ActionPromptChoiceDto>>>(
                entry["targetChoicesByIndex"])["0"])
            .Select(choice => choice.Id)
            .ToArray();
    }

    private static async Task<ResolutionResult> PassBothAsync(CoreRuleEngine engine, MatchState state)
    {
        var first = await engine.ResolveAsync(state,
            new("maduli-pass-p1", "P1", CommandTypes.PassPriority), new PassPriorityCommand(), CancellationToken.None);
        Assert.True(first.Accepted, first.ErrorMessage);
        var second = await engine.ResolveAsync(first.State,
            new("maduli-pass-p2", "P2", CommandTypes.PassPriority), new PassPriorityCommand(), CancellationToken.None);
        Assert.True(second.Accepted, second.ErrorMessage);
        return second;
    }

    private static async Task<ResolutionResult> ActivateMaduliAsync(
        MatchState state,
        IReadOnlyList<string>? optionalCosts = null,
        CoreRuleEngine? engine = null,
        string target = LegalBattlefieldObjectId)
    {
        return await (engine ?? new CoreRuleEngine()).ResolveAsync(
            state,
            new PlayerIntent("intent-maduli-activate", "P1", CommandTypes.ActivateAbility),
            MaduliCommand([target], optionalCosts),
            CancellationToken.None);
    }

    private static ActivateAbilityCommand MaduliCommand(
        IReadOnlyList<string>? targetObjectIds = null,
        IReadOnlyList<string>? optionalCosts = null)
    {
        return new ActivateAbilityCommand(
            MaduliObjectId,
            P4ActivatedAbilityCatalog.GatekeeperMaduliMoveAbilityId,
            targetObjectIds ?? [LegalBattlefieldObjectId],
            optionalCosts);
    }

    private static JsonElement PromptScopedActivateAbilityRawCommand(
        ActivateAbilityCommand command,
        ActionPromptDto prompt)
    {
        return JsonSerializer.SerializeToElement(new
        {
            cmdType = command.CmdType,
            sourceObjectId = command.SourceObjectId,
            abilityId = command.AbilityId,
            targetObjectIds = command.TargetObjectIds,
            optionalCosts = command.OptionalCosts ?? [],
            promptId = prompt.PromptId,
            snapshotTick = prompt.SnapshotTick
        });
    }

    private static JsonElement PromptScopedActivateAbilityRawCommandWithClientNote(
        ActivateAbilityCommand command,
        ActionPromptDto prompt,
        string clientNote)
    {
        return JsonSerializer.SerializeToElement(new
        {
            cmdType = command.CmdType,
            sourceObjectId = command.SourceObjectId,
            abilityId = command.AbilityId,
            targetObjectIds = command.TargetObjectIds,
            optionalCosts = command.OptionalCosts ?? [],
            promptId = prompt.PromptId,
            snapshotTick = prompt.SnapshotTick,
            clientNote
        });
    }

    private static async Task AssertRejectedNoMutationAsync(
        MatchState state,
        ActivateAbilityCommand command)
    {
        var initialHash = MatchStateHasher.Hash(state);
        var result = await new CoreRuleEngine().ResolveAsync(
            state,
            new PlayerIntent("intent-maduli-invalid", "P1", CommandTypes.ActivateAbility),
            command,
            CancellationToken.None);

        Assert.False(result.Accepted);
        Assert.Empty(result.Events);
        Assert.Equal(initialHash, MatchStateHasher.Hash(result.State));
    }

    private static MatchState BuildInvalidScenarioState(string scenario)
    {
        var state = scenario switch
        {
            "wrong-trait-recycle" => BuildMaduliState(
                RunePool.Empty,
                baseObjectIds: [GreenRuneObjectId],
                extraCardObjects: new Dictionary<string, CardObjectState>(StringComparer.Ordinal)
                {
                    [GreenRuneObjectId] = RuneCard(GreenRuneObjectId, RuneTrait.Green)
                }),
            "generic-temporary-resource" => BuildMaduliState(RunePool.Empty),
            "duplicate-recycle" => BuildMaduliState(
                RunePool.Empty,
                baseObjectIds: [PurpleRuneObjectId],
                extraCardObjects: new Dictionary<string, CardObjectState>(StringComparer.Ordinal)
                {
                    [PurpleRuneObjectId] = RuneCard(PurpleRuneObjectId, RuneTrait.Purple)
                }),
            "unnecessary-recycle" => BuildMaduliState(
                new RunePool(0, 0, new Dictionary<string, int>(StringComparer.Ordinal)
                {
                    [RuneTrait.Purple] = 1
                }),
                baseObjectIds: [PurpleRuneObjectId],
                extraCardObjects: new Dictionary<string, CardObjectState>(StringComparer.Ordinal)
                {
                    [PurpleRuneObjectId] = RuneCard(PurpleRuneObjectId, RuneTrait.Purple)
                }),
            _ => BuildMaduliState(new RunePool(0, 0, new Dictionary<string, int>(StringComparer.Ordinal)
            {
                [RuneTrait.Purple] = 1
            }))
        };

        return scenario switch
        {
            "wrong-timing" => state with
            {
                TimingState = TimingStates.NeutralClosed,
                PriorityPlayerId = "P1",
                StackItems =
                [
                    new StackItemState("STACK-PENDING", "P2", "P2-PENDING", "TEST_PENDING", "UNL-001/219")
                ]
            },
            "hand-source" => MoveMaduliToZone(state, hand: true),
            "graveyard-source" => MoveMaduliToZone(state, graveyard: true),
            "face-down-source" => state with
            {
                CardObjects = ReplaceCardObject(
                    state.CardObjects,
                    MaduliObjectId,
                    state.CardObjects[MaduliObjectId] with { IsFaceDown = true, CardNo = null })
            },
            "enemy-controlled-source" => state with
            {
                PlayerZones = ReplacePlayerZones(
                    state.PlayerZones,
                    "P1",
                    state.PlayerZones["P1"] with { Base = [] },
                    "P2",
                    state.PlayerZones["P2"] with { Base = [MaduliObjectId], Battlefields = state.PlayerZones["P2"].Battlefields }),
                CardObjects = ReplaceCardObject(
                    state.CardObjects,
                    MaduliObjectId,
                    state.CardObjects[MaduliObjectId] with { OwnerId = "P2", ControllerId = "P2" }),
                ObjectLocations = ReplaceObjectLocation(
                    state.ObjectLocations,
                    MaduliObjectId,
                    new ObjectLocationState("P2", "BASE"))
            },
            "wrong-card-source" => state with
            {
                CardObjects = ReplaceCardObject(
                    state.CardObjects,
                    MaduliObjectId,
                    state.CardObjects[MaduliObjectId] with { CardNo = "UNL-145/219" })
            },
            "dirty-source" => state with
            {
                CardObjects = ReplaceCardObject(
                    state.CardObjects,
                    MaduliObjectId,
                    state.CardObjects[MaduliObjectId] with { OwnerId = "P2", ControllerId = "P2" })
            },
            "uncontrolled-battlefield" => state,
            "insufficient-purple" => state with
            {
                RunePools = new Dictionary<string, RunePool>(StringComparer.Ordinal)
                {
                    ["P1"] = RunePool.Empty,
                    ["P2"] = RunePool.Empty
                }
            },
            _ => state
        };
    }

    private static MatchState MoveMaduliToZone(MatchState state, bool hand = false, bool graveyard = false)
    {
        var zone = hand ? "HAND" : graveyard ? "GRAVEYARD" : "BASE";
        return state with
        {
            PlayerZones = ReplacePlayerZones(
                state.PlayerZones,
                "P1",
                state.PlayerZones["P1"] with
                {
                    Base = [],
                    Hand = hand ? [MaduliObjectId] : [],
                    Graveyard = graveyard ? [MaduliObjectId] : []
                }),
            ObjectLocations = ReplaceObjectLocation(
                state.ObjectLocations,
                MaduliObjectId,
                new ObjectLocationState("P1", zone))
        };
    }

    private static MatchState BuildCapturedBattlefieldState(int secondEnemyPower = 8)
    {
        var pool = new RunePool(0, 0, new Dictionary<string, int>(StringComparer.Ordinal) { [RuneTrait.Purple] = 1 });
        return BuildMaduliState(pool) with
        {
            PlayerZones = new Dictionary<string, PlayerZones>(StringComparer.Ordinal)
            {
                ["P1"] = PlayerZones.Empty with { Base = [MaduliObjectId], Battlefields = [CapturedBattlefieldObjectId] },
                ["P2"] = PlayerZones.Empty with { Battlefields = [LegalEnemyUnitObjectId, StrongEnemyUnitObjectId] }
            },
            CardObjects = new Dictionary<string, CardObjectState>(StringComparer.Ordinal)
            {
                [MaduliObjectId] = Unit(MaduliObjectId, P4ActivatedAbilityCatalog.GatekeeperMaduliCardNo, "P1", 12),
                [CapturedBattlefieldObjectId] = Battlefield(CapturedBattlefieldObjectId, "P2") with { OwnerId = "P1" },
                [LegalEnemyUnitObjectId] = Unit(LegalEnemyUnitObjectId, "SFD·125/221", "P2", 2),
                [StrongEnemyUnitObjectId] = Unit(StrongEnemyUnitObjectId, "SFD·125/221", "P2", secondEnemyPower)
            },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(StringComparer.Ordinal)
            {
                [MaduliObjectId] = new("P1", "BASE"),
                [CapturedBattlefieldObjectId] = new("P1", "BATTLEFIELD", CapturedBattlefieldObjectId),
                [LegalEnemyUnitObjectId] = new("P2", "BATTLEFIELD", CapturedBattlefieldObjectId),
                [StrongEnemyUnitObjectId] = new("P2", "BATTLEFIELD", CapturedBattlefieldObjectId)
            }
        };
    }

    private static MatchState BuildMaduliState(
        RunePool runePool,
        IReadOnlyList<string>? baseObjectIds = null,
        IReadOnlyList<string>? runeDeckObjectIds = null,
        IReadOnlyDictionary<string, CardObjectState>? extraCardObjects = null)
    {
        var baseIds = new[] { MaduliObjectId }
            .Concat(baseObjectIds ?? [])
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var p2Battlefields = new[]
        {
            LegalBattlefieldObjectId,
            StrongBattlefieldObjectId,
            "P2-BF-UNCONTROLLED",
            "P2-BF-DIRTY",
            LegalEnemyUnitObjectId,
            StrongEnemyUnitObjectId
        };
        var cardObjects = new Dictionary<string, CardObjectState>(StringComparer.Ordinal)
        {
            [MaduliObjectId] = Unit(MaduliObjectId, P4ActivatedAbilityCatalog.GatekeeperMaduliCardNo, "P1", 6),
            [LegalBattlefieldObjectId] = Battlefield(LegalBattlefieldObjectId, "P2"),
            [StrongBattlefieldObjectId] = Battlefield(StrongBattlefieldObjectId, "P2"),
            [FriendlyBattlefieldObjectId] = Battlefield(FriendlyBattlefieldObjectId, "P1"),
            ["P2-BF-UNCONTROLLED"] = Battlefield("P2-BF-UNCONTROLLED", string.Empty),
            ["P2-BF-DIRTY"] = Battlefield("P2-BF-DIRTY", "P1") with { OwnerId = "P2" },
            ["P2-BF-STALE"] = Battlefield("P2-BF-STALE", "P2"),
            [LegalEnemyUnitObjectId] = Unit(LegalEnemyUnitObjectId, "SFD·125/221", "P2", 3),
            [StrongEnemyUnitObjectId] = Unit(StrongEnemyUnitObjectId, "SFD·126/221", "P2", 6)
        };
        foreach (var entry in extraCardObjects ?? new Dictionary<string, CardObjectState>(StringComparer.Ordinal))
        {
            cardObjects[entry.Key] = entry.Value;
        }

        var objectLocations = new Dictionary<string, ObjectLocationState>(StringComparer.Ordinal)
        {
            [MaduliObjectId] = new("P1", "BASE"),
            [LegalBattlefieldObjectId] = new("P2", "BATTLEFIELD", LegalBattlefieldObjectId),
            [StrongBattlefieldObjectId] = new("P2", "BATTLEFIELD", StrongBattlefieldObjectId),
            [FriendlyBattlefieldObjectId] = new("P1", "BATTLEFIELD", FriendlyBattlefieldObjectId),
            ["P2-BF-UNCONTROLLED"] = new("P2", "BATTLEFIELD", "P2-BF-UNCONTROLLED"),
            ["P2-BF-DIRTY"] = new("P2", "BATTLEFIELD", "P2-BF-DIRTY"),
            ["P2-BF-STALE"] = new("P2", "GRAVEYARD"),
            [LegalEnemyUnitObjectId] = new("P2", "BATTLEFIELD", LegalBattlefieldObjectId),
            [StrongEnemyUnitObjectId] = new("P2", "BATTLEFIELD", StrongBattlefieldObjectId)
        };
        foreach (var objectId in baseObjectIds ?? [])
        {
            objectLocations[objectId] = new ObjectLocationState("P1", "BASE");
        }

        foreach (var objectId in runeDeckObjectIds ?? [])
        {
            objectLocations[objectId] = new ObjectLocationState("P1", "RUNE_DECK");
        }

        return new MatchState(
            "room-gatekeeper-maduli",
            0,
            1,
            "P1",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["P1"] = "Alice",
                ["P2"] = "Bob"
            },
            status: MatchStatuses.InProgress,
            turnPlayerId: "P1",
            phase: MatchPhases.Main,
            timingState: TimingStates.NeutralOpen,
            runePools: new Dictionary<string, RunePool>(StringComparer.Ordinal)
            {
                ["P1"] = runePool,
                ["P2"] = RunePool.Empty
            },
            playerZones: new Dictionary<string, PlayerZones>(StringComparer.Ordinal)
            {
                ["P1"] = PlayerZones.Empty with
                {
                    Base = baseIds,
                    Battlefields = [FriendlyBattlefieldObjectId],
                    RuneDeck = runeDeckObjectIds ?? []
                },
                ["P2"] = PlayerZones.Empty with
                {
                    Battlefields = p2Battlefields
                }
            },
            cardObjects: cardObjects,
            objectLocations: objectLocations);
    }

    private static CardObjectState Unit(
        string objectId,
        string? cardNo,
        string playerId,
        int power)
    {
        return new CardObjectState(
            objectId,
            cardNo: cardNo,
            power: power,
            tags: [CardObjectTags.UnitCard],
            ownerId: playerId,
            controllerId: playerId);
    }

    private static CardObjectState Battlefield(string objectId, string controllerId)
    {
        return new CardObjectState(
            objectId,
            cardNo: "UNL·T01",
            power: 0,
            tags: [P6TokenFactoryCatalog.BattlefieldCardTag],
            ownerId: string.IsNullOrWhiteSpace(controllerId) ? string.Empty : controllerId,
            controllerId: controllerId);
    }

    private static CardObjectState RuneCard(string objectId, string trait)
    {
        return new CardObjectState(
            objectId,
            tags: [CardObjectTags.RuneCard, $"COLOR:{trait}"],
            cardNo: $"RUNE-{trait}",
            ownerId: "P1",
            controllerId: "P1");
    }

    private static IReadOnlyDictionary<string, CardObjectState> ReplaceCardObject(
        IReadOnlyDictionary<string, CardObjectState> cardObjects,
        string objectId,
        CardObjectState replacement)
    {
        var next = cardObjects.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        next[objectId] = replacement;
        return next;
    }

    private static IReadOnlyDictionary<string, ObjectLocationState> ReplaceObjectLocation(
        IReadOnlyDictionary<string, ObjectLocationState> objectLocations,
        string objectId,
        ObjectLocationState replacement)
    {
        var next = objectLocations.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        next[objectId] = replacement;
        return next;
    }

    private static IReadOnlyDictionary<string, PlayerZones> ReplacePlayerZones(
        IReadOnlyDictionary<string, PlayerZones> playerZones,
        string playerId,
        PlayerZones zones)
    {
        var next = playerZones.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        next[playerId] = zones;
        return next;
    }

    private static IReadOnlyDictionary<string, PlayerZones> ReplacePlayerZones(
        IReadOnlyDictionary<string, PlayerZones> playerZones,
        string firstPlayerId,
        PlayerZones firstZones,
        string secondPlayerId,
        PlayerZones secondZones)
    {
        var next = playerZones.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        next[firstPlayerId] = firstZones;
        next[secondPlayerId] = secondZones;
        return next;
    }

    private sealed class RecordingMatchJournal : IMatchJournal
    {
        public List<MatchJournalEntry> Entries { get; } = [];

        public ValueTask RecordAsync(MatchJournalEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return ValueTask.CompletedTask;
        }
    }
}
