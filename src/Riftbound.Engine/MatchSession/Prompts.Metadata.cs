using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;
internal static partial class ActionPromptBuilder
{

    private static IReadOnlyDictionary<string, int> PendingPaymentResourcePowerByTrait(
        MatchState state,
        PendingPaymentState payment)
    {
        var powerByTrait = CoreRuleEngine.PendingPaymentResourceActionIds(state, payment)
            .Select(choiceId => TryParseRecycleRunePaymentActionId(choiceId, out var objectId)
                && state.CardObjects.TryGetValue(objectId, out var runeState)
                && TryGetRuneTrait(runeState, out var runeTrait)
                    ? runeTrait
                    : string.Empty)
            .Where(trait => !string.IsNullOrWhiteSpace(trait))
            .GroupBy(trait => trait, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.Count() * BasicRuneRecyclePowerGain,
                StringComparer.Ordinal);



        return powerByTrait;
    }

    private static int PendingPaymentResourceTotalPower(MatchState state, PendingPaymentState payment)
    {
        var total = 0;
        foreach (var choiceId in CoreRuleEngine.PendingPaymentResourceActionIds(state, payment))
        {
            if (TryParseRecycleRunePaymentActionId(choiceId, out _))
            {
                total += BasicRuneRecyclePowerGain;
                continue;
            }

        }

        return total;
    }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> PendingPaymentResourcePowerByChoice(
        MatchState state,
        PendingPaymentState payment)
    {
        return CoreRuleEngine.PendingPaymentResourceActionIds(state, payment)
            .ToDictionary(
                choiceId => choiceId,
                choiceId =>
                {
                    var trait = string.Empty;
                    var tap = TryParseTapRunePaymentActionId(choiceId, out _);
                    var power = tap ? 0 : BasicRuneRecyclePowerGain;
                    if (TryParseRecycleRunePaymentActionId(choiceId, out var objectId)
                        && state.CardObjects.TryGetValue(objectId, out var runeState)
                        && TryGetRuneTrait(runeState, out var runeTrait))
                    {
                        trait = runeTrait;
                    }
                    return (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["trait"] = trait,
                        ["mana"] = tap ? BasicRuneTapManaGain : 0,
                        ["power"] = power,
                        ["abilityId"] = tap ? "BASIC_RUNE_EXHAUST_GAIN_1_MANA" : "BASIC_RUNE_RECYCLE_GAIN_TRAIT_POWER",
                        ["powerByTrait"] = new Dictionary<string, int>(StringComparer.Ordinal),
                        ["paymentOnly"] = false
                    };
                },
                StringComparer.Ordinal);
    }

    private static IReadOnlyDictionary<string, int> MergePowerByTrait(
        IReadOnlyDictionary<string, int> current,
        IReadOnlyDictionary<string, int> additional)
    {
        return current
            .Concat(additional)
            .GroupBy(entry => entry.Key, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.Sum(entry => Math.Max(0, entry.Value)),
                StringComparer.Ordinal);
    }

    private static bool IsRecycleRunePaymentActionId(string choiceId)
    {
        return choiceId.StartsWith(RecycleRunePaymentOptionalCostPrefix, StringComparison.Ordinal);
    }

    private static bool TryParseRecycleRunePaymentActionId(string choiceId, out string objectId)
    {
        objectId = string.Empty;
        if (!IsRecycleRunePaymentActionId(choiceId))
        {
            return false;
        }

        objectId = choiceId[RecycleRunePaymentOptionalCostPrefix.Length..].Trim();
        return !string.IsNullOrWhiteSpace(objectId);
    }

    private static string PaymentChoiceLabel(string choiceId)
    {
        if (choiceId == "PAY") return "支付费用";
        if (choiceId == "DECLINE") return "放弃此效果";
        if (choiceId == "UNABLE_TO_PAY") return "无法支付，武装留在原处";
        const string spendManaPrefix = "SPEND_MANA:";
        const string spendPowerPrefix = "SPEND_POWER:";
        if (choiceId.StartsWith(spendManaPrefix, StringComparison.Ordinal))
        {
            return $"支付 {choiceId[spendManaPrefix.Length..]} 法力";
        }

        if (choiceId.StartsWith(spendPowerPrefix, StringComparison.Ordinal))
        {
            return $"支付 {choiceId[spendPowerPrefix.Length..]} 能量";
        }

        if (IsRecycleRunePaymentActionId(choiceId))
        {
            return "回收符文支付资源";
        }

        return choiceId;
    }

    private static IReadOnlyDictionary<string, object?> HideCardMetadataFor(
        IReadOnlyList<HideCardPromptRequirement> requirements)
    {
        var sourceRequirements = requirements
            .Select(HideCardSourceRequirementView)
            .ToArray();
        return new Dictionary<string, object?>
        {
            ["sourcePolicy"] = "implemented-payable-standby-card-only",
            ["destinationPolicy"] = "source-specific-server-filtered-standby-destinations",
            ["optionalCostPolicy"] = "source-specific-server-filtered-standby-costs",
            ["sourceRequirements"] = sourceRequirements
        };
    }

    private static IReadOnlyDictionary<string, object?> RevealCardMetadataFor(MatchState state, string playerId)
    {
        var sourceRequirements = RevealCardSourceRequirements(state, playerId)
            .Select(RevealCardSourceRequirementView)
            .ToArray();
        return new Dictionary<string, object?>
        {
            ["sourcePolicy"] = "face-down-standby-card-only",
            ["modePolicy"] = "source-specific-server-filtered-standby-reveal-mode",
            ["destinationPolicy"] = "source-specific-server-filtered-standby-reveal-destination",
            ["optionalCostPolicy"] = "source-specific-required-standby-reveal-cost",
            ["sourceRequirements"] = sourceRequirements
        };
    }

    private static IReadOnlyDictionary<string, object?> ActivateAbilityMetadataFor(MatchState state, string playerId)
    {
        var sourceRequirements = ActivateAbilitySourceRequirements(state, playerId)
            .Select(requirement => ActivateAbilitySourceRequirementView(state, requirement))
            .ToArray();
        return new Dictionary<string, object?>
        {
            ["sourcePolicy"] = "implemented-activated-ability-only",
            ["abilityPolicy"] = "source-specific-server-filtered-abilities",
            ["targetPolicy"] = "source-specific-server-filtered-targets",
            ["optionalCostPolicy"] = "source-specific-server-filtered-costs",
            ["sourceRequirements"] = sourceRequirements,
            ["manaSpendSelection"] = ManaSpendSelectionRules.Metadata
        };
    }

    private static IReadOnlyDictionary<string, object?> LegendActionMetadataFor(MatchState state, string playerId)
    {
        var sourceRequirements = LegendActionSourceRequirements(state, playerId)
            .Select(LegendActionSourceRequirementView)
            .ToArray();
        return new Dictionary<string, object?>
        {
            ["sourcePolicy"] = "implemented-legend-action-only",
            ["abilityPolicy"] = "source-specific-server-filtered-legend-abilities",
            ["targetPolicy"] = "source-specific-server-filtered-targets",
            ["optionalCostPolicy"] = "source-specific-server-filtered-costs",
            ["sourceRequirements"] = sourceRequirements
        };
    }

    private static IReadOnlyDictionary<string, object?> MoveUnitMetadataFor(
        MatchState state,
        string playerId,
        IReadOnlyList<MoveUnitPromptRequirement> requirements)
    {
        var sourceRequirements = requirements
            .Select(MoveUnitSourceRequirementView)
            .ToArray();
        return new Dictionary<string, object?>
        {
            ["sourcePolicy"] = "implemented-ready-face-up-controlled-non-combat-unit",
            ["destinationPolicy"] = "source-specific-server-filtered-destinations",
            ["optionalCostPolicy"] = "source-specific-server-filtered-costs",
            ["supportsSimultaneousMovement"] = state.BattlefieldStates.Count > 0,
            ["manaPerMoveByDestination"] = state.BattlefieldStates.Keys.ToDictionary(
                id => "BATTLEFIELD:" + id, id => StandardMovementCostRules.ManaPerMove(state, playerId, id)),
            ["powerPerMoveByDestination"] = state.BattlefieldStates.Keys.ToDictionary(
                id => "BATTLEFIELD:" + id, id => StandardMovementCostRules.PowerPerMove(state, playerId, id)),
            ["powerPerExtraUnitByDestination"] = state.BattlefieldStates.Keys.ToDictionary(
                id => "BATTLEFIELD:" + id, id => StandardMovementCostRules.PowerPerExtraUnit(state, playerId, id)),
            ["sourceRequirements"] = sourceRequirements
        };
    }

    internal static IReadOnlyDictionary<string, object?>[] RuneOnlyAssemblyViews(MatchState state, string player)
        => AssembleEquipmentSourceRequirements(state, player)
            .Select(row => AssembleEquipmentSourceRequirement(state, player, row.SourceObjectId, []))
            .Where(row => row.TargetChoices.Count > 0).Select(AssembleEquipmentSourceRequirementView).ToArray();

    private static IReadOnlyDictionary<string, object?> AssembleEquipmentMetadataFor(MatchState state, string playerId)
    {
        var sourceRequirements = AssembleEquipmentSourceRequirements(state, playerId)
            .Select(AssembleEquipmentSourceRequirementView)
            .ToArray();
        return new Dictionary<string, object?>
        {
            ["sourcePolicy"] = "implemented-unattached-controlled-base-equipment",
            ["targetPolicy"] = "source-specific-controlled-unit-hosts",
            ["optionalCostPolicy"] = "source-specific-required-assemble-costs",
            ["sourceRequirements"] = sourceRequirements
        };
    }

    private static IReadOnlyDictionary<string, object?> AssembleEquipmentSourceRequirementView(
        AssembleEquipmentPromptRequirement requirement)
    {
        var view = new Dictionary<string, object?>
        {
            ["sourceObjectId"] = requirement.SourceObjectId,
            ["equipmentCardNo"] = requirement.EquipmentCardNo,
            ["displayName"] = requirement.DisplayName,
            ["targetChoices"] = requirement.TargetChoices,
            ["optionalCostChoices"] = requirement.OptionalCostChoices,
            ["additionalCostChoices"] = requirement.AdditionalCostChoices,
            ["requiredAdditionalCostChoiceCount"] = requirement.RequiredAdditionalCostChoiceCount,
            ["paymentResourceChoices"] = requirement.PaymentResourceChoices,
            ["paymentResourcePowerByChoice"] = requirement.PaymentResourcePowerByChoice,
            ["availablePowerByTrait"] = requirement.AvailablePowerByTrait,
            ["availablePowerByTraitWithPaymentResources"] = requirement.AvailablePowerByTraitWithPaymentResources,
            ["requiredOptionalCosts"] = requirement.RequiredOptionalCosts,
            ["manaCost"] = requirement.ManaCost,
            ["availableMana"] = requirement.AvailableMana,
            ["availableManaWithPaymentResources"] = requirement.AvailableManaWithPaymentResources,
            ["baseManaCost"] = requirement.BaseManaCost,
            ["manaCostByTargetObjectId"] = requirement.ManaCostByTargetObjectId,
            ["targetPowerManaReductionByTargetObjectId"] = requirement.TargetPowerManaReductionByTargetObjectId,
            ["powerCost"] = requirement.PowerCost,
            ["powerCostByTrait"] = requirement.PowerCostByTrait,
            ["availablePower"] = requirement.AvailablePower,
            ["availableRainbowPower"] = requirement.AvailableRainbowPower,
            ["experienceCost"] = requirement.ExperienceCost,
            ["composable"] = requirement.Composable,
            ["unsupportedReason"] = requirement.UnsupportedReason
        };
        if (requirement.AvailableManaBySource is { } mana)
        {
            view["availableManaBySource"] = mana;
            view["manaSpendSelection"] = ManaSpendSelectionRules.Metadata;
        }
        if (requirement.AdditionalCostChoiceIdsByTargetObjectId is { } pairs)
            view["additionalCostChoiceIdsByTargetObjectId"] = pairs;
        if (requirement.HasAlternativeCost)
        {
            view["requiredOptionalCostChoiceCount"] = 1;
            view["costsByChoice"] = requirement.OptionalCostChoices.ToDictionary(c => c.Id, c => (object)new Dictionary<string, object?> {
                ["mana"] = c.Id.StartsWith(CoreRuleEngine.ExhaustFriendlyUnitOptionalCostPrefix, StringComparison.Ordinal) ? 0 : requirement.ManaCost,
                ["power"] = c.Id.StartsWith(CoreRuleEngine.ExhaustFriendlyUnitOptionalCostPrefix, StringComparison.Ordinal) ? 0 : requirement.PowerCost,
                ["experience"] = c.Id.StartsWith(CoreRuleEngine.ExhaustFriendlyUnitOptionalCostPrefix, StringComparison.Ordinal) ? 0 : requirement.ExperienceCost });
        }
        return requirement.PowerReachability is { } reachable ? WithPowerCapacity(view, reachable) : view;
    }

    private static IReadOnlyDictionary<string, object?> MoveUnitSourceRequirementView(
        MoveUnitPromptRequirement requirement)
    {
        var view = new Dictionary<string, object?>
        {
            ["sourceObjectId"] = requirement.SourceObjectId,
            ["origin"] = requirement.Origin,
            ["originLabel"] = requirement.OriginLabel,
            ["mode"] = requirement.Mode,
            ["modeLabel"] = requirement.ModeLabel,
            ["destinationChoices"] = requirement.DestinationChoices,
            ["optionalCostChoices"] = requirement.OptionalCostChoices,
            ["requiredOptionalCosts"] = requirement.RequiredOptionalCosts,
            ["composable"] = requirement.Composable,
            ["unsupportedReason"] = requirement.UnsupportedReason
        };
        if (string.Equals(requirement.Mode, BaronNestMoveStaticPermission, StringComparison.Ordinal))
        {
            view["movementPermission"] = BaronNestMoveStaticPermission;
            view["requiresRoamOptionalCost"] = false;
        }

        return view;
    }

    private static IReadOnlyDictionary<string, object?> PlayCardMetadataFor(MatchState state, string playerId)
        => PlayCardMetadataFor(PlayCardSourceRequirements(state, playerId).ToArray());

    private static Dictionary<string, object?> PlayCardMetadataFor(
        IReadOnlyList<IReadOnlyDictionary<string, object?>> sourceRequirements)
        => new()
        {
            ["sourcePolicy"] = "implemented-card-behavior-only",
            ["targetPolicy"] = "source-specific-server-filtered-targets",
            ["modePolicy"] = "source-specific-server-filtered-modes",
            ["optionalCostPolicy"] = "source-specific-server-filtered-costs",
            ["destinationPolicy"] = "source-specific-server-filtered-destinations",
            ["sourceRequirements"] = sourceRequirements
        };

    internal static ActionPromptCandidateDto PlayDeclarationForRefusal(
        MatchState state, string playerId, ActionPromptCandidateDto play)
    {
        // CN 445.2.a：可以先声明付费落点再拒付，不能按当前余额删掉这条路线。
        var choices = PlayCardChoices(state, playerId);
        var granted = choices.Where(c => CoreRuleEngine.BattlefieldUnitPlayGrants(state, playerId, c.Behavior).Any()).ToArray();
        if (granted.Length == 0) return play;

        var requirements = choices.Select(c => PlayCardSourceRequirement(
            state, playerId, c.SourceObjectId, c.Behavior, refusingPayment: granted.Contains(c))).ToArray();
        IReadOnlyList<ActionPromptChoiceDto>? Choices(string key)
        {
            var options = requirements.SelectMany(r => (IReadOnlyList<ActionPromptChoiceDto>?)r[key] ?? [])
                .DistinctBy(c => c.Id, StringComparer.Ordinal).ToArray();
            return options.Length == 0 ? null : AnnotatePromptChoiceObjectIds(options);
        }
        var destinations = Choices("destinationChoices");
        var costs = Choices("optionalCostChoices");
        var steps = SelectionStepsFor(true, false, play.Sources, play.Targets, destinations,
            play.Modes, costs, play.CommandTemplate);
        return play with { Destinations = destinations, OptionalCosts = costs, SelectionSteps = steps,
            Composer = ComposerFor(steps, play.CommandTemplate),
            Metadata = new Dictionary<string, object?>(play.Metadata!) { ["sourceRequirements"] = requirements } };
    }

    private static IEnumerable<IReadOnlyDictionary<string, object?>> PlayCardSourceRequirements(
        MatchState state,
        string playerId)
        => PlayCardChoices(state, playerId)
            .Select(choice => PlayCardSourceRequirement(state, playerId, choice.SourceObjectId, choice.Behavior));

    internal static IReadOnlyList<(string SourceObjectId, CardBehaviorDefinition Behavior)> PlayCardChoices(
        MatchState state,
        string playerId)
    {
        var cache = BuildCacheFor(state)?.PlayCardChoices;
        if (cache is not null && cache.TryGetValue(playerId, out var cached))
            return cached;
        if (!state.PlayerZones.ContainsKey(playerId))
        {
            return [];
        }

        var choices = CoreRuleEngine.EffectPlaySources(state, playerId)
            .Where(objectId => PromptPlaySourceAllowed(state, playerId, objectId))
            .SelectMany(objectId => PlayCardPromptBehaviorsForSource(state, playerId, objectId)
                .Where(behavior => PromptHasRequiredTargetChoices(state, playerId, behavior, objectId))
                .Select(behavior => (SourceObjectId: objectId, Behavior: behavior)))
            .ToArray();
        cache?.Add(playerId, choices);
        return choices;
    }

    private static bool PromptBattlefieldStaticPreventsUnitPlayToBattlefield(MatchState state, string playerId, string destination) =>
        BattlefieldLocalRules.PreventsUnitPlay(state, destination);

    private static IEnumerable<string> PublicBoardObjects(MatchState state)
    {
        return state.PlayerZones.Values.SelectMany(zones => zones.Base.Concat(zones.Battlefields));
    }

    private static IEnumerable<string> PublicBattlefieldCardObjects(MatchState state)
    {
        return state.PlayerZones
            .OrderBy(entry => state.Seats.GetValueOrDefault(entry.Key), StringComparer.Ordinal)
            .ThenBy(entry => entry.Key, StringComparer.Ordinal)
            .SelectMany(entry => entry.Value.Battlefields)
            .Where(objectId => state.CardObjects.TryGetValue(objectId, out var cardObject)
                && IsPromptBattlefieldCardObject(cardObject));
    }

    private static bool IsPromptBattlefieldCardObject(MatchState state, string objectId)
    {
        return state.CardObjects.TryGetValue(objectId, out var cardObject)
            && IsPromptBattlefieldCardObject(cardObject);
    }

    private static bool IsPromptBattlefieldCardObject(CardObjectState cardObject)
    {
        return !string.IsNullOrWhiteSpace(cardObject.CardNo)
            && IsBattlefieldCardObject(cardObject);
    }

    private static IEnumerable<(string PlayerId, string ObjectId)> OpposingBattlefieldObjects(MatchState state, string playerId)
    {
        return state.PlayerZones
            .Where(entry => !string.Equals(entry.Key, playerId, StringComparison.Ordinal))
            .SelectMany(entry => entry.Value.Battlefields.Select(objectId => (entry.Key, objectId)));
    }

    private static bool IsFaceUpBattlefieldUnitForBattle(MatchState state, string zonePlayerId, string objectId)
    {
        return state.PlayerZones.TryGetValue(zonePlayerId, out var zones)
            && zones.Battlefields.Contains(objectId, StringComparer.Ordinal)
            && state.CardObjects.TryGetValue(objectId, out var cardObject)
            && !string.IsNullOrWhiteSpace(cardObject.CardNo)
            && SourceObjectControlledByPlayerOrLegacyOwned(cardObject, zonePlayerId)
            && !cardObject.IsFaceDown
            && (!cardObject.IsAttacking && !cardObject.IsDefending || CoreRuleEngine.IsEstablishedBattleDuelParticipant(state, objectId))
            && cardObject.Tags.Contains(CardObjectTags.UnitCard, StringComparer.Ordinal);
    }

    private static bool SourceObjectControlledByPlayerOrLegacyOwned(CardObjectState cardObject, string playerId)
    {
        return CardControlRules.IsControlledByPlayerOrLegacyOwned(cardObject, playerId);
    }

    private static IEnumerable<string> ControlledBoardObjects(MatchState state, string playerId)
    {
        return state.PlayerZones.TryGetValue(playerId, out var zones)
            ? zones.Base.Concat(zones.Battlefields)
            : [];
    }

    private static IEnumerable<string> EnemyBoardObjects(MatchState state, string playerId)
    {
        return state.PlayerZones
            .Where(entry => !string.Equals(entry.Key, playerId, StringComparison.Ordinal))
            .SelectMany(entry => entry.Value.Base.Concat(entry.Value.Battlefields));
    }

    private static IEnumerable<string> ControlledLegendActionObjects(MatchState state, string playerId)
    {
        return state.PlayerZones.TryGetValue(playerId, out var zones)
            ? zones.Base.Concat(zones.Battlefields).Concat(zones.ChampionZone)
            : [];
    }

    private static bool PlayerControlsBattlefieldStaticAbility(MatchState state, string playerId, string staticAbilityKind) =>
        BattlefieldLocalRules.ControlledBy(state, playerId).Any(card => BattlefieldStaticAbilitySpecRules.TryGetAbility(
            card.CardNo, ability => ability.Kind == staticAbilityKind, out _));

    private static bool IsControlledObjectWithTag(
        MatchState state,
        string playerId,
        string objectId,
        string tag)
    {
        return state.CardObjects.TryGetValue(objectId, out var cardObject)
            && SourceObjectControlledByPlayerOrLegacyOwned(cardObject, playerId)
            && cardObject.Tags.Contains(tag, StringComparer.Ordinal)
            && TryFindLegendActionFieldObjectLocation(state.PlayerZones, objectId, out var location)
            && string.Equals(location.PlayerId, playerId, StringComparison.Ordinal);
    }

    private static bool IsImplementedActivatedAbilitySource(
        MatchState state,
        string playerId,
        string objectId)
    {
        return ActivateAbilityRequirementsForSource(state, playerId, objectId).Count > 0;
    }

    private static bool HasImplementedLegendActionAbility(string? sourceCardNo, string abilityId)
    {
        return ImplementedLegendActionAbilities()
            .Any(ability => string.Equals(ability.AbilityId, abilityId, StringComparison.Ordinal)
                && ability.SourceCardNos.Contains(sourceCardNo, StringComparer.Ordinal));
    }

    private static bool IsBattlefieldCardObject(CardObjectState cardObject)
    {
        return cardObject.Tags.Contains(P6TokenFactoryCatalog.BattlefieldCardTag, StringComparer.Ordinal)
            || StaticAuraSpecRules.HasBattlefieldKeywordStaticAura(cardObject.CardNo)
            || BattlefieldTriggerSpecRules.HasImplementedBattlefieldTrigger(cardObject.CardNo)
            || BattlefieldStaticAbilitySpecRules.TryGetAbility(
                cardObject.CardNo,
                BattlefieldStaticAbilitySpecRules.IsBattlefieldDestroyedInBattlePayRecallReplacementAbility,
                out _)
            || BattlefieldStaticAbilitySpecRules.TryGetAbility(
                cardObject.CardNo,
                BattlefieldStaticAbilitySpecRules.IsBattlefieldGrantLegendAttachArmamentAbility,
                out _)
            || BattlefieldStaticAbilitySpecRules.TryGetAbility(
                cardObject.CardNo,
                BattlefieldStaticAbilitySpecRules.IsBattlefieldExtraStandbyDestinationAbility,
                out _)
            || StaticAuraSpecRules.HasBattlefieldPowerStaticAura(cardObject.CardNo)
            || StaticAuraSpecRules.HasBattlefieldIsolatedDefenderKeywordModifierStaticAura(cardObject.CardNo)
            || BattlefieldStaticAbilitySpecRules.TryGetAbility(
                cardObject.CardNo,
                BattlefieldStaticAbilitySpecRules.IsBattlefieldWinningScoreIncreaseAbility,
                out _)
            || BattlefieldStaticAbilitySpecRules.TryGetAbility(
                cardObject.CardNo,
                BattlefieldStaticAbilitySpecRules.IsBattlefieldScoreDelayUntilTurnAbility,
                out _)
            || BattlefieldStaticAbilitySpecRules.TryGetAbility(
                cardObject.CardNo,
                BattlefieldStaticAbilitySpecRules.IsBattlefieldPreventMoveToBaseAbility,
                out _)
            || HasBattlefieldAllUnitsGrantedKeywordStaticAura(cardObject.CardNo, MoveUnitRoamKeyword)
            || BattlefieldStaticAbilitySpecRules.TryGetAbility(
                cardObject.CardNo,
                BattlefieldStaticAbilitySpecRules.IsBattlefieldPreventUnitPlayAbility,
                out _)
            || BattlefieldStaticAbilitySpecRules.TryGetAbility(
                cardObject.CardNo,
                BattlefieldStaticAbilitySpecRules.IsBattlefieldEchoCostReductionAbility,
                out _)
            || BattlefieldStaticAbilitySpecRules.TryGetAbility(
                cardObject.CardNo,
                BattlefieldStaticAbilitySpecRules.IsBattlefieldEquipmentCostReductionAbility,
                out _)
            || BattlefieldStaticAbilitySpecRules.TryGetAbility(
                cardObject.CardNo,
                BattlefieldStaticAbilitySpecRules.IsBattlefieldGrantUnitExperienceAbility,
                out _)
            || BattlefieldStaticAbilitySpecRules.TryGetAbility(
                cardObject.CardNo,
                BattlefieldStaticAbilitySpecRules.IsBattlefieldTargetSpellSkillDamageBonusAbility,
                out _);
    }

    private static ActionPromptChoiceDto ObjectChoice(MatchState state, string objectId, string reason)
    {
        var label = state.CardObjects.TryGetValue(objectId, out var cardObject)
            ? string.IsNullOrWhiteSpace(cardObject.CardNo) ? "服务端对象" : cardObject.CardNo
            : "服务端对象";
        return new ActionPromptChoiceDto(objectId, label, reason);
    }

    private static ActionPromptChoiceDto StackItemChoice(MatchState state, string stackItemId, string reason)
    {
        var index = state.StackItems.ToList().FindIndex(item => item.StackItemId == stackItemId);
        if (index < 0) return new(stackItemId, "结算链项目", reason);
        var item = state.StackItems[index];
        var name = CardBehaviorRegistry.TryGetByCardNo(item.CardNo, out var card) ? card.DisplayName : item.CardNo;
        var kind = StackObjectRules.IsAbility(item) ? "技能 · " : string.Empty;
        return new(stackItemId, $"第 {index + 1} 项 · {kind}{name}（{item.ControllerId}）", "越靠后的项目越先结算");
    }

    private static string PromptTargetReasonForScope(string targetScope, int targetIndex, CardBehaviorDefinition behavior)
    {
        return $"{PromptTargetScopeLabel(targetScope, behavior)} / 第 {targetIndex + 1} 个目标";
    }

    private static string PromptTargetScopeForBehavior(CardBehaviorDefinition behavior)
        => IsAgileDirectPlayAttachRepresentative(behavior) ? CardTargetScopes.FriendlyUnit : behavior.TargetScope;

    private static ActionPromptChoiceDto BattlefieldDestinationChoice(MatchState state, string objectId, string reason)
    {
        var choice = ObjectChoice(state, objectId, reason);
        return new ActionPromptChoiceDto($"BATTLEFIELD:{objectId}", choice.Label, choice.Reason);
    }

    private static string LabelFor(string action)
    {
        return action switch
        {
            "READY" => "准备",
            CommandTypes.Unready => "取消准备",
            "SUBMIT_DECK" => "提交卡组",
            CommandTypes.ChoosePlayOrder => "选择先后手",
            CommandTypes.ChooseSeriesBattlefield => "选择战场",
            "MULLIGAN" => "起手调度",
            "WAIT" => "等待",
            "PLAY_CARD" => "打出卡牌",
            "ACTIVATE_ABILITY" => "激活能力",
            "ASSEMBLE_EQUIPMENT" => "装配装备",
            "MOVE_UNIT" => "移动单位",
            "DECLARE_BATTLE" => "声明战斗",
            "HIDE_CARD" => "布置待命",
            "REVEAL_CARD" => "翻开待命",
            "TAP_RUNE" => "横置符文",
            "RECYCLE_RUNE" => "回收符文",
            "PAY_COST" => "支付费用",
            "CHOOSE_HAND_CARDS" => "选择手牌",
            "CHOOSE_CARDS" => "选择卡牌",
            "ASSIGN_COMBAT_DAMAGE" => "分配战斗伤害",
            "ASSIGN_EFFECT_DAMAGE" => "分配技能伤害",
            "ORDER_TRIGGERS" => "排序触发",
            "LEGEND_ACT" => "传奇行动",
            "PASS" => "让过",
            "PASS_PRIORITY" => "让过优先权",
            "PASS_FOCUS" => "让过焦点",
            "END_TURN" => "结束回合",
            "SURRENDER" => "投降",
            _ => IsProtocolActionToken(action) ? "服务端操作" : action
        };
    }

    private static bool IsProtocolActionToken(string action)
    {
        if (string.IsNullOrWhiteSpace(action))
        {
            return false;
        }

        return action.All(character =>
            character is '_' or '-' or ':'
            || (character >= 'A' && character <= 'Z')
            || (character >= '0' && character <= '9'));
    }

    private static string DisabledReasonFor(
        string action,
        string promptReason,
        bool hasRequiredChoices)
    {
        var actionLabel = LabelFor(action);

        if (!hasRequiredChoices)
        {
            return $"{actionLabel} 当前没有服务端可执行候选";
        }

        return string.Equals(action, "WAIT", StringComparison.Ordinal)
            ? promptReason
            : $"当前行动提示不允许执行 {actionLabel}";
    }
}
