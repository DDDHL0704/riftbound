using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class SourceObjectLevelPowerStaticAuraTests
{
    private const string CrystalhandHunterObjectId = "P1-CRYSTALHAND-HUNTER";
    private const string CrystalhandHunterCardNo = "UNL-094/219";
    private const string BattlefieldObjectId = "P1-CRYSTALHAND-HUNTER-BATTLEFIELD";
    private const string DefenderObjectId = "P2-CRYSTALHAND-HUNTER-DEFENDER";
    private const string MossStepperObjectId = "P1-MOSS-STEPPER-MATERIALIZED";
    private const string MossStepperCardNo = "UNL-047/219";
    private const string MossStepperBattlefieldObjectId = "P1-MOSS-STEPPER-BATTLEFIELD";
    private const string MossStepperDefenderObjectId = "P2-MOSS-STEPPER-DEFENDER";
    private const string MossStepperLevelSpellshieldObjectId = "P2-MOSS-STEPPER-LEVEL-SPELLSHIELD";
    private const string SpellObjectId = "P1-SPELL-INCINERATE";
    private const string WindrunnerObjectId = "P1-WINDRUNNER-LEVEL-KEYWORD";
    private const string WindrunnerCardNo = "UNL-075/219";
    private const string WindrunnerOriginBattlefieldObjectId = "P1-WINDRUNNER-ORIGIN";
    private const string WindrunnerDestinationBattlefieldObjectId = "P1-WINDRUNNER-DESTINATION";

    [Fact]
    public void CrystalhandHunterLevelStaticPowerProjectsSourceObjectAuraAtRequiredExperience()
    {
        var state = BuildState(playerOneExperience: 6);

        var staticAura = Assert.Single(
            state.ContinuousEffects,
            effect => string.Equals(effect.Layer, ContinuousEffectLayers.StaticAura, StringComparison.Ordinal)
                && string.Equals(effect.SourceObjectId, CrystalhandHunterObjectId, StringComparison.Ordinal));

        Assert.Equal("STATIC_AURA:SOURCE_OBJECT_POWER:P1-CRYSTALHAND-HUNTER", staticAura.EffectId);
        Assert.Equal("OBJECT", staticAura.Scope);
        Assert.Equal("WHILE_SOURCE_ON_PUBLIC_FIELD", staticAura.Duration);
        Assert.Equal(CrystalhandHunterObjectId, staticAura.TargetObjectId);
        Assert.Equal(CrystalhandHunterObjectId, staticAura.SourceObjectId);
        Assert.Equal(1, staticAura.PowerDelta);
        Assert.Equal(2, staticAura.BasePower);
        Assert.Equal(3, staticAura.EffectivePower);
        Assert.Equal(StaticAuraKinds.SourceObjectPower, staticAura.EffectKind);
        Assert.Equal(CrystalhandHunterCardNo, staticAura.SourceCardNo);
        Assert.Equal("CoreRuleEngine.ResolveSourceObjectPowerBonus", staticAura.SourcePath);
        Assert.True(staticAura.IsLayerEngineFoundationOnly);
        Assert.Equal("SOURCE_PUBLIC_FIELD_UNIT_AND_CONTROLLER_EXPERIENCE", staticAura.Condition);
        Assert.Equal("RECOMPUTED_FROM_CURRENT_CONTROLLER_EXPERIENCE", staticAura.Lifecycle);
        Assert.Equal([CrystalhandHunterObjectId], staticAura.ParticipantObjectIds);
        Assert.Equal([CrystalhandHunterObjectId], staticAura.SourceDependencyObjectIds);
        Assert.Equal([CrystalhandHunterObjectId], staticAura.TargetDependencyObjectIds);
        Assert.Equal([CrystalhandHunterObjectId], staticAura.ParticipantDependencyObjectIds);
    }

    [Fact]
    public void CrystalhandHunterLevelStaticPowerDoesNotProjectBelowRequiredExperience()
    {
        var state = BuildState(playerOneExperience: 5);

        Assert.DoesNotContain(
            state.ContinuousEffects,
            effect => string.Equals(effect.EffectKind, StaticAuraKinds.SourceObjectPower, StringComparison.Ordinal)
                && string.Equals(effect.SourceObjectId, CrystalhandHunterObjectId, StringComparison.Ordinal));
    }

    [Fact]
    public void WindrunnerLevelRoamProjectsSourceObjectKeywordAuraAtRequiredExperience()
    {
        var state = BuildWindrunnerLevelKeywordState(playerOneExperience: 3);

        var keywordAura = Assert.Single(
            state.ContinuousEffects,
            effect => string.Equals(effect.Layer, ContinuousEffectLayers.RuleText, StringComparison.Ordinal)
                && string.Equals(effect.EffectKind, StaticAuraKinds.SourceObjectLevelKeyword, StringComparison.Ordinal)
                && string.Equals(effect.SourceObjectId, WindrunnerObjectId, StringComparison.Ordinal));

        Assert.Equal($"RULE_TEXT:SOURCE_OBJECT_LEVEL_KEYWORD:{WindrunnerObjectId}:{CardCombatKeywordNames.Roam}", keywordAura.EffectId);
        Assert.Equal("OBJECT", keywordAura.Scope);
        Assert.Equal("WHILE_SOURCE_ON_PUBLIC_FIELD", keywordAura.Duration);
        Assert.Equal(WindrunnerObjectId, keywordAura.TargetObjectId);
        Assert.Equal(WindrunnerObjectId, keywordAura.SourceObjectId);
        Assert.Equal(0, keywordAura.PowerDelta);
        Assert.Equal(3, keywordAura.BasePower);
        Assert.Equal(3, keywordAura.EffectivePower);
        Assert.Equal(WindrunnerCardNo, keywordAura.SourceCardNo);
        Assert.Equal("CoreRuleEngine.HasSourceObjectLevelStaticKeyword", keywordAura.SourcePath);
        Assert.True(keywordAura.IsLayerEngineFoundationOnly);
        Assert.Equal("SOURCE_PUBLIC_FIELD_UNIT_AND_CONTROLLER_EXPERIENCE", keywordAura.Condition);
        Assert.Equal("RECOMPUTED_FROM_CURRENT_CONTROLLER_EXPERIENCE", keywordAura.Lifecycle);
        Assert.Equal([WindrunnerObjectId], keywordAura.ParticipantObjectIds);
        Assert.Equal([WindrunnerObjectId], keywordAura.SourceDependencyObjectIds);
        Assert.Equal([WindrunnerObjectId], keywordAura.TargetDependencyObjectIds);
        Assert.Equal([WindrunnerObjectId], keywordAura.ParticipantDependencyObjectIds);
    }

    [Fact]
    public void WindrunnerLevelRoamDoesNotProjectBelowRequiredExperience()
    {
        var state = BuildWindrunnerLevelKeywordState(playerOneExperience: 2);

        Assert.DoesNotContain(
            state.ContinuousEffects,
            effect => string.Equals(effect.EffectKind, StaticAuraKinds.SourceObjectLevelKeyword, StringComparison.Ordinal)
                && string.Equals(effect.SourceObjectId, WindrunnerObjectId, StringComparison.Ordinal));
    }

    [Fact]
    public void MossStepperLevelSpellshieldProjectsSourceObjectKeywordAuraAtRequiredExperience()
    {
        var state = BuildMossStepperLevelSpellshieldTaxState(playerTwoExperience: 3, mana: 2, wardPower: 1);

        var keywordAura = Assert.Single(
            state.ContinuousEffects,
            effect => string.Equals(effect.Layer, ContinuousEffectLayers.RuleText, StringComparison.Ordinal)
                && string.Equals(effect.EffectKind, StaticAuraKinds.SourceObjectLevelKeyword, StringComparison.Ordinal)
                && string.Equals(effect.SourceObjectId, MossStepperLevelSpellshieldObjectId, StringComparison.Ordinal));

        Assert.Equal(
            $"RULE_TEXT:SOURCE_OBJECT_LEVEL_KEYWORD:{MossStepperLevelSpellshieldObjectId}:{CardResourceKeywordNames.Spellshield}",
            keywordAura.EffectId);
        Assert.Equal(MossStepperLevelSpellshieldObjectId, keywordAura.TargetObjectId);
        Assert.Equal(MossStepperLevelSpellshieldObjectId, keywordAura.SourceObjectId);
        Assert.Equal(MossStepperCardNo, keywordAura.SourceCardNo);
        Assert.Equal("CoreRuleEngine.HasSourceObjectLevelStaticKeyword", keywordAura.SourcePath);
    }

    [Fact]
    public async Task MossStepperLevelSpellshieldAddsEnemySpellTargetTaxWithoutMaterializedTag()
    {
        var state = BuildMossStepperLevelSpellshieldTaxState(playerTwoExperience: 3, mana: 2, wardPower: 1);
        Assert.DoesNotContain(CardObjectTags.Spellshield, state.CardObjects[MossStepperLevelSpellshieldObjectId].Tags);

        var result = await new CoreRuleEngine().ResolveAsync(
            state,
            new PlayerIntent("intent-moss-stepper-level-spellshield-tax", "P1", CommandTypes.PlayCard),
            new PlayCardCommand(
                SpellObjectId,
                "OGS·003/024",
                [MossStepperLevelSpellshieldObjectId]),
            CancellationToken.None);

        Assert.True(result.Accepted, result.ErrorMessage);
        var costPaidEvent = Assert.Single(result.Events, gameEvent => gameEvent.Kind == "COST_PAID");
        Assert.Equal(2, costPaidEvent.Payload["mana"]);
        Assert.Equal(2, costPaidEvent.Payload["baseManaCost"]);
        Assert.Equal(2, costPaidEvent.Payload["totalManaCost"]);
        Assert.Equal(1, costPaidEvent.Payload["spellshieldTaxPower"]);
        Assert.Equal(
            [MossStepperLevelSpellshieldObjectId],
            Assert.IsType<string[]>(costPaidEvent.Payload["spellshieldTaxTargetObjectIds"]));
    }

    [Fact]
    public async Task MossStepperLevelSpellshieldDoesNotTaxBelowRequiredExperience()
    {
        var state = BuildMossStepperLevelSpellshieldTaxState(playerTwoExperience: 2, mana: 2);

        var result = await new CoreRuleEngine().ResolveAsync(
            state,
            new PlayerIntent("intent-moss-stepper-level-spellshield-tax-below-level", "P1", CommandTypes.PlayCard),
            new PlayCardCommand(
                SpellObjectId,
                "OGS·003/024",
                [MossStepperLevelSpellshieldObjectId]),
            CancellationToken.None);

        Assert.True(result.Accepted, result.ErrorMessage);
        var costPaidEvent = Assert.Single(result.Events, gameEvent => gameEvent.Kind == "COST_PAID");
        Assert.Equal(2, costPaidEvent.Payload["mana"]);
        Assert.Equal(0, costPaidEvent.Payload["spellshieldTaxPower"]);
        Assert.Empty(Assert.IsType<string[]>(costPaidEvent.Payload["spellshieldTaxTargetObjectIds"]));
    }

    [Fact]
    public void MossStepperLevelSpellshieldTaxFiltersPlayCardPromptWhenTaxPowerIsMissing()
    {
        var insufficientState = BuildMossStepperLevelSpellshieldTaxState(playerTwoExperience: 3, mana: 2);

        var insufficientPrompt = ResolutionResult.BuildPrompts(insufficientState)["P1"];
        var insufficientPlayCandidate = Assert.Single(
            insufficientPrompt.Candidates ?? [],
            candidate => string.Equals(candidate.Action, CommandTypes.PlayCard, StringComparison.Ordinal));
        Assert.False(insufficientPlayCandidate.Enabled);
        Assert.Empty(insufficientPlayCandidate.Sources ?? []);
        var insufficientMetadata = Assert.IsType<Dictionary<string, object?>>(insufficientPlayCandidate.Metadata);
        Assert.Empty(Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(
            insufficientMetadata["sourceRequirements"]));

        var payableState = BuildMossStepperLevelSpellshieldTaxState(playerTwoExperience: 3, mana: 2, wardPower: 1);

        var payablePrompt = ResolutionResult.BuildPrompts(payableState)["P1"];
        var payablePlayCandidate = Assert.Single(
            payablePrompt.Candidates ?? [],
            candidate => string.Equals(candidate.Action, CommandTypes.PlayCard, StringComparison.Ordinal));
        Assert.True(payablePlayCandidate.Enabled);
        Assert.Equal([SpellObjectId], (payablePlayCandidate.Sources ?? []).Select(source => source.Id).ToArray());

        var payableMetadata = Assert.IsType<Dictionary<string, object?>>(payablePlayCandidate.Metadata);
        var sourceRequirement = Assert.Single(Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(
            payableMetadata["sourceRequirements"]));
        Assert.Equal(SpellObjectId, Assert.IsType<string>(sourceRequirement["sourceObjectId"]));
        var targetChoicesByIndex = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            sourceRequirement["targetChoicesByIndex"]);
        var targetChoices = Assert.IsAssignableFrom<IEnumerable<ActionPromptChoiceDto>>(
            targetChoicesByIndex["0"]).ToArray();
        Assert.Equal([MossStepperLevelSpellshieldObjectId], targetChoices.Select(choice => choice.Id).ToArray());
        var legalTargetSelections = Assert.IsAssignableFrom<IEnumerable<IReadOnlyList<string>>>(
                sourceRequirement["legalTargetSelections"])
            .Select(selection => selection.ToArray())
            .ToArray();
        Assert.Contains(
            legalTargetSelections,
            selection => selection.SequenceEqual([MossStepperLevelSpellshieldObjectId]));
    }

    [Fact]
    public async Task WindrunnerLevelRoamAllowsPreciseBattlefieldMovementWithoutPrintedRoamTag()
    {
        var state = BuildWindrunnerLevelKeywordMoveState(playerOneExperience: 3);
        Assert.DoesNotContain(CardCombatKeywordNames.Roam, state.CardObjects[WindrunnerObjectId].Tags);

        var result = await new CoreRuleEngine().ResolveAsync(
            state,
            new PlayerIntent("intent-windrunner-level-roam", "P1", CommandTypes.MoveUnit),
            new MoveUnitCommand(
                WindrunnerObjectId,
                $"BATTLEFIELD:{WindrunnerOriginBattlefieldObjectId}",
                $"BATTLEFIELD:{WindrunnerDestinationBattlefieldObjectId}",
                ["ROAM"]),
            CancellationToken.None);

        Assert.True(result.Accepted, result.ErrorMessage);
        Assert.Equal(
            WindrunnerDestinationBattlefieldObjectId,
            result.State.ObjectLocations[WindrunnerObjectId].BattlefieldObjectId);
        Assert.DoesNotContain(CardCombatKeywordNames.Roam, result.State.CardObjects[WindrunnerObjectId].Tags);
    }

    [Fact]
    public async Task CrystalhandHunterLevelStaticPowerAppliesToBattleDamage()
    {
        var state = BuildBattleState(playerOneExperience: 6);

        var result = await new CoreRuleEngine().ResolveAsync(
            state,
            new PlayerIntent("intent-crystalhand-hunter-level-source-static-power", "P1", CommandTypes.DeclareBattle),
            new DeclareBattleCommand(
                BattlefieldObjectId,
                [CrystalhandHunterObjectId],
                [DefenderObjectId],
                ["COMBAT_ASSIGNMENT"]),
            CancellationToken.None);

        Assert.True(result.Accepted, result.ErrorMessage);
        var damageEvent = Assert.Single(result.Events, gameEvent =>
            string.Equals(gameEvent.Kind, "DAMAGE_APPLIED", StringComparison.Ordinal)
            && string.Equals(gameEvent.Payload["sourceObjectId"] as string, CrystalhandHunterObjectId, StringComparison.Ordinal));
        Assert.Equal(2, damageEvent.Payload["basePower"]);
        Assert.Equal(1, damageEvent.Payload["staticPowerBonus"]);
        Assert.Equal(3, damageEvent.Payload["combatPower"]);
        Assert.Equal(3, damageEvent.Payload["damage"]);
    }

    [Fact]
    public async Task MaterializedLevelStaticPowerDoesNotDoubleCountBattleDamage()
    {
        var state = BuildMaterializedMossStepperBattleState();

        Assert.Single(
            state.ContinuousEffects,
            effect => string.Equals(effect.EffectKind, StaticAuraKinds.SourceObjectPower, StringComparison.Ordinal)
                && string.Equals(effect.SourceObjectId, MossStepperObjectId, StringComparison.Ordinal));

        var result = await new CoreRuleEngine().ResolveAsync(
            state,
            new PlayerIntent("intent-moss-stepper-materialized-level-source-static-power", "P1", CommandTypes.DeclareBattle),
            new DeclareBattleCommand(
                MossStepperBattlefieldObjectId,
                [MossStepperObjectId],
                [MossStepperDefenderObjectId],
                ["COMBAT_ASSIGNMENT"]),
            CancellationToken.None);

        Assert.True(result.Accepted, result.ErrorMessage);
        var damageEvent = Assert.Single(result.Events, gameEvent =>
            string.Equals(gameEvent.Kind, "DAMAGE_APPLIED", StringComparison.Ordinal)
            && string.Equals(gameEvent.Payload["sourceObjectId"] as string, MossStepperObjectId, StringComparison.Ordinal));
        Assert.Equal(3, damageEvent.Payload["basePower"]);
        Assert.Equal(1, damageEvent.Payload["staticPowerBonus"]);
        Assert.Equal(4, damageEvent.Payload["combatPower"]);
        Assert.Equal(4, damageEvent.Payload["damage"]);
    }

    private static MatchState BuildState(int playerOneExperience)
    {
        return new MatchState(
            "source-object-level-power-static-aura-room",
            tick: 1,
            turnNumber: 1,
            activePlayerId: "P1",
            seats: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["P1"] = "P1",
                ["P2"] = "P2"
            },
            status: MatchStatuses.InProgress,
            readyPlayerIds: ["P1", "P2"],
            turnPlayerId: "P1",
            phase: MatchPhases.Main,
            timingState: TimingStates.NeutralOpen,
            playerExperience: new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["P1"] = playerOneExperience,
                ["P2"] = 0
            },
            playerZones: new Dictionary<string, PlayerZones>(StringComparer.Ordinal)
            {
                ["P1"] = PlayerZones.Empty with
                {
                    Base = [CrystalhandHunterObjectId]
                },
                ["P2"] = PlayerZones.Empty
            },
            cardObjects: new Dictionary<string, CardObjectState>(StringComparer.Ordinal)
            {
                [CrystalhandHunterObjectId] = CrystalhandHunter(CrystalhandHunterObjectId)
            });
    }

    private static MatchState BuildWindrunnerLevelKeywordState(int playerOneExperience)
    {
        return new MatchState(
            "source-object-level-keyword-static-aura-room",
            tick: 1,
            turnNumber: 1,
            activePlayerId: "P1",
            seats: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["P1"] = "P1",
                ["P2"] = "P2"
            },
            status: MatchStatuses.InProgress,
            readyPlayerIds: ["P1", "P2"],
            turnPlayerId: "P1",
            phase: MatchPhases.Main,
            timingState: TimingStates.NeutralOpen,
            playerExperience: new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["P1"] = playerOneExperience,
                ["P2"] = 0
            },
            playerZones: new Dictionary<string, PlayerZones>(StringComparer.Ordinal)
            {
                ["P1"] = PlayerZones.Empty with
                {
                    Base = [WindrunnerObjectId]
                },
                ["P2"] = PlayerZones.Empty
            },
            cardObjects: new Dictionary<string, CardObjectState>(StringComparer.Ordinal)
            {
                [WindrunnerObjectId] = Windrunner(WindrunnerObjectId)
            });
    }

    private static MatchState BuildMossStepperLevelSpellshieldTaxState(int playerTwoExperience, int mana, int wardPower = 0)
    {
        return new MatchState(
            "source-object-level-spellshield-tax-room",
            tick: 1,
            turnNumber: 1,
            activePlayerId: "P1",
            seats: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["P1"] = "P1",
                ["P2"] = "P2"
            },
            status: MatchStatuses.InProgress,
            readyPlayerIds: ["P1", "P2"],
            turnPlayerId: "P1",
            phase: MatchPhases.Main,
            timingState: TimingStates.NeutralOpen,
            runePools: new Dictionary<string, RunePool>(StringComparer.Ordinal)
            {
                ["P1"] = new(mana, wardPower),
                ["P2"] = RunePool.Empty
            },
            playerExperience: new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["P1"] = 0,
                ["P2"] = playerTwoExperience
            },
            playerZones: new Dictionary<string, PlayerZones>(StringComparer.Ordinal)
            {
                ["P1"] = PlayerZones.Empty with
                {
                    Hand = [SpellObjectId]
                },
                ["P2"] = PlayerZones.Empty with
                {
                    Battlefields = [MossStepperLevelSpellshieldObjectId]
                }
            },
            cardObjects: new Dictionary<string, CardObjectState>(StringComparer.Ordinal)
            {
                [SpellObjectId] = new(
                    SpellObjectId,
                    cardNo: "OGS·003/024",
                    ownerId: "P1",
                    controllerId: "P1"),
                [MossStepperLevelSpellshieldObjectId] = new(
                    MossStepperLevelSpellshieldObjectId,
                    cardNo: MossStepperCardNo,
                    power: 3,
                    tags: [CardObjectTags.UnitCard, "犬形", "狩猎2"],
                    ownerId: "P2",
                    controllerId: "P2")
            });
    }

    private static MatchState BuildWindrunnerLevelKeywordMoveState(int playerOneExperience)
    {
        return new MatchState(
            "source-object-level-keyword-static-aura-move-room",
            tick: 1,
            turnNumber: 1,
            activePlayerId: "P1",
            seats: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["P1"] = "P1",
                ["P2"] = "P2"
            },
            status: MatchStatuses.InProgress,
            readyPlayerIds: ["P1", "P2"],
            turnPlayerId: "P1",
            phase: MatchPhases.Main,
            timingState: TimingStates.NeutralOpen,
            playerExperience: new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["P1"] = playerOneExperience,
                ["P2"] = 0
            },
            playerZones: new Dictionary<string, PlayerZones>(StringComparer.Ordinal)
            {
                ["P1"] = PlayerZones.Empty with
                {
                    Battlefields = [WindrunnerOriginBattlefieldObjectId, WindrunnerDestinationBattlefieldObjectId, WindrunnerObjectId]
                },
                ["P2"] = PlayerZones.Empty
            },
            cardObjects: new Dictionary<string, CardObjectState>(StringComparer.Ordinal)
            {
                [WindrunnerObjectId] = Windrunner(WindrunnerObjectId),
                [WindrunnerOriginBattlefieldObjectId] = Battlefield(WindrunnerOriginBattlefieldObjectId, "P1"),
                [WindrunnerDestinationBattlefieldObjectId] = Battlefield(WindrunnerDestinationBattlefieldObjectId, "P1")
            },
            objectLocations: new Dictionary<string, ObjectLocationState>(StringComparer.Ordinal)
            {
                [WindrunnerObjectId] = new("P1", "BATTLEFIELD", WindrunnerOriginBattlefieldObjectId),
                [WindrunnerOriginBattlefieldObjectId] = new("P1", "BATTLEFIELD", WindrunnerOriginBattlefieldObjectId),
                [WindrunnerDestinationBattlefieldObjectId] = new("P1", "BATTLEFIELD", WindrunnerDestinationBattlefieldObjectId)
            });
    }

    private static MatchState BuildBattleState(int playerOneExperience)
    {
        return new MatchState(
            "source-object-level-power-static-aura-battle-room",
            tick: 1,
            turnNumber: 1,
            activePlayerId: "P1",
            seats: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["P1"] = "P1",
                ["P2"] = "P2"
            },
            status: MatchStatuses.InProgress,
            readyPlayerIds: ["P1", "P2"],
            turnPlayerId: "P1",
            phase: MatchPhases.Main,
            timingState: TimingStates.NeutralOpen,
            playerExperience: new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["P1"] = playerOneExperience,
                ["P2"] = 0
            },
            playerZones: new Dictionary<string, PlayerZones>(StringComparer.Ordinal)
            {
                ["P1"] = PlayerZones.Empty with
                {
                    Battlefields = [BattlefieldObjectId, CrystalhandHunterObjectId]
                },
                ["P2"] = PlayerZones.Empty with
                {
                    Battlefields = [DefenderObjectId]
                }
            },
            cardObjects: new Dictionary<string, CardObjectState>(StringComparer.Ordinal)
            {
                [BattlefieldObjectId] = Battlefield(BattlefieldObjectId, "P1"),
                [CrystalhandHunterObjectId] = CrystalhandHunter(CrystalhandHunterObjectId),
                [DefenderObjectId] = new(
                    DefenderObjectId,
                    cardNo: "SFD·125/221",
                    power: 6,
                    tags: [CardObjectTags.UnitCard],
                    ownerId: "P2",
                    controllerId: "P2")
            },
            objectLocations: new Dictionary<string, ObjectLocationState>(StringComparer.Ordinal)
            {
                [BattlefieldObjectId] = new("P1", "BATTLEFIELD", BattlefieldObjectId),
                [CrystalhandHunterObjectId] = new("P1", "BATTLEFIELD", BattlefieldObjectId),
                [DefenderObjectId] = new("P2", "BATTLEFIELD", BattlefieldObjectId)
            },
            untilEndOfTurnEffects: [BattlefieldTaskMarkers.SpellDuelCompleted(BattlefieldObjectId)]);
    }

    private static MatchState BuildMaterializedMossStepperBattleState()
    {
        return new MatchState(
            "source-object-level-power-materialized-battle-room",
            tick: 1,
            turnNumber: 1,
            activePlayerId: "P1",
            seats: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["P1"] = "P1",
                ["P2"] = "P2"
            },
            status: MatchStatuses.InProgress,
            readyPlayerIds: ["P1", "P2"],
            turnPlayerId: "P1",
            phase: MatchPhases.Main,
            timingState: TimingStates.NeutralOpen,
            playerExperience: new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["P1"] = 3,
                ["P2"] = 0
            },
            playerZones: new Dictionary<string, PlayerZones>(StringComparer.Ordinal)
            {
                ["P1"] = PlayerZones.Empty with
                {
                    Battlefields = [MossStepperBattlefieldObjectId, MossStepperObjectId]
                },
                ["P2"] = PlayerZones.Empty with
                {
                    Battlefields = [MossStepperDefenderObjectId]
                }
            },
            cardObjects: new Dictionary<string, CardObjectState>(StringComparer.Ordinal)
            {
                [MossStepperBattlefieldObjectId] = Battlefield(MossStepperBattlefieldObjectId, "P1"),
                [MossStepperObjectId] = new(
                    MossStepperObjectId,
                    cardNo: MossStepperCardNo,
                    power: 4,
                    tags: [CardObjectTags.UnitCard, "犬形", "狩猎2", CardObjectTags.Spellshield],
                    ownerId: "P1",
                    controllerId: "P1"),
                [MossStepperDefenderObjectId] = new(
                    MossStepperDefenderObjectId,
                    cardNo: "SFD·125/221",
                    power: 6,
                    tags: [CardObjectTags.UnitCard],
                    ownerId: "P2",
                    controllerId: "P2")
            },
            objectLocations: new Dictionary<string, ObjectLocationState>(StringComparer.Ordinal)
            {
                [MossStepperBattlefieldObjectId] = new("P1", "BATTLEFIELD", MossStepperBattlefieldObjectId),
                [MossStepperObjectId] = new("P1", "BATTLEFIELD", MossStepperBattlefieldObjectId),
                [MossStepperDefenderObjectId] = new("P2", "BATTLEFIELD", MossStepperBattlefieldObjectId)
            },
            untilEndOfTurnEffects: [BattlefieldTaskMarkers.SpellDuelCompleted(MossStepperBattlefieldObjectId)]);
    }

    private static CardObjectState CrystalhandHunter(string objectId)
    {
        return new CardObjectState(
            objectId,
            cardNo: CrystalhandHunterCardNo,
            power: 2,
            tags: [CardObjectTags.UnitCard, "约德尔人", "狩猎"],
            ownerId: "P1",
            controllerId: "P1");
    }

    private static CardObjectState Windrunner(string objectId)
    {
        return new CardObjectState(
            objectId,
            cardNo: WindrunnerCardNo,
            power: 3,
            tags: [CardObjectTags.UnitCard, "犬形", "狩猎2"],
            ownerId: "P1",
            controllerId: "P1");
    }

    private static CardObjectState Battlefield(string objectId, string playerId)
    {
        return new CardObjectState(
            objectId,
            cardNo: "OGN·275/298",
            tags: [P6TokenFactoryCatalog.BattlefieldCardTag],
            ownerId: playerId,
            controllerId: playerId);
    }
}
