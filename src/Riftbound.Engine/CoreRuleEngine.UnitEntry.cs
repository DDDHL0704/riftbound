using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    private sealed record UnitEntry(
        CardObjectState UnitState,
        bool HasteReadyOptionalCostPaid,
        bool SourceReadyOptionalCostPaid,
        int FriendlyEquipmentPowerBonus,
        StaticAbilitySpec? AppliedEntryStaticAbility,
        string AppliedEntryStaticAbilitySourceObjectId,
        string? AppliedEntryStaticAbilitySourceCardNo);

    // Normal plays and effect-driven plays share printed keywords, current
    // level/aura conditions, power and the CN 143.4 exhausted-entry default.
    private static UnitEntry PrepareUnitEntry(
        Dictionary<string, PlayerZones> playerZones,
        Dictionary<string, CardObjectState> cardObjects,
        CardBehaviorDefinition behavior,
        StackItemState stackItem,
        int turnNumber,
        IReadOnlyDictionary<string, int> playerExperience,
        IReadOnlyList<string> destroyedUnitOwnerIdsThisTurn,
        IReadOnlyList<string> untilEndOfTurnEffects,
        bool countsAsPlay = true,
        IReadOnlyDictionary<string, int>? playerScores = null)
    {
        var zones = playerZones[stackItem.ControllerId];
        var existingState = cardObjects.TryGetValue(stackItem.SourceObjectId, out var sourceState)
            ? sourceState
            : new CardObjectState(stackItem.SourceObjectId);
        var baseUnitPower = behavior.SourceUnitPower > 0
            ? behavior.SourceUnitPower
            : existingState.Power;
        var unitPower = baseUnitPower;
        var friendlyEquipmentPowerBonus = ResolveFriendlyEquipmentStaticPowerBonus(
            behavior,
            playerZones,
            cardObjects,
            stackItem.ControllerId);
        var levelApplies = ControllerMeetsLevelExperienceThreshold(
            behavior,
            stackItem.ControllerId,
            playerExperience);
        if (levelApplies)
        {
            unitPower += behavior.LevelSourceUnitPowerBonus;
        }
        unitPower += friendlyEquipmentPowerBonus;

        var hasteReadyOptionalCostPaid = IsHasteReadyOptionalCostPaidForPlayUnit(
            behavior,
            stackItem.OptionalCosts);
        var exhaustsForUnpaidHasteReady = HasHasteReadyEntryCost(behavior) && !hasteReadyOptionalCostPaid;
        var sourceReadyOptionalCostPaid = IsSourceReadyOptionalCostPaid(
            behavior,
            stackItem.OptionalCosts,
            stackItem.ControllerId,
            untilEndOfTurnEffects);
        var entersReadyFromSourceUnitStaticAbility =
            TryGetSourceUnitEnterReadyStaticAbility(
                behavior,
                playerZones,
                cardObjects,
                stackItem.SourceObjectId,
                stackItem.ControllerId,
                playerExperience,
                destroyedUnitOwnerIdsThisTurn,
                IsStackItemBattlefieldDestination(stackItem),
                playerScores,
                out var sourceUnitEntryStaticAbility);
        var entersReadyFromOtherFriendlyStaticAbility =
            TryGetFriendlyUnitEnterReadyStaticAbilitySource(
                playerZones,
                cardObjects,
                stackItem.ControllerId,
                stackItem.SourceObjectId,
                behavior.CardNo,
                playerExperience,
                TryParseBattlefieldDestination(stackItem.Destination, out var entryBattlefieldId) ? entryBattlefieldId : null,
                countsAsPlay,
                out var entryStaticAbilitySourceObjectId,
                out var entryStaticAbilitySourceState,
                out var entryStaticAbility);
        var entersReadyFromGlobalUnitAbility = cardObjects.Values.Any(candidate => candidate.ObjectId != stackItem.SourceObjectId
                && !candidate.IsFaceDown
                && candidate.Tags.Contains(CardObjectTags.UnitCard, StringComparer.Ordinal)
                && IsObjectOnField(playerZones, candidate.ObjectId)
                && CardBehaviorRegistry.TryGetByCardNo(candidate.CardNo ?? string.Empty, out var candidateBehavior)
                && candidateBehavior.OtherUnitsEnterReady);
        var appliedEntryStaticAbility = entersReadyFromSourceUnitStaticAbility
            ? sourceUnitEntryStaticAbility
            : entersReadyFromOtherFriendlyStaticAbility
                ? entryStaticAbility
                : null;
        var appliedEntryStaticAbilitySourceObjectId = entersReadyFromSourceUnitStaticAbility
            ? stackItem.SourceObjectId
            : entryStaticAbilitySourceObjectId;
        var appliedEntryStaticAbilitySourceCardNo = entersReadyFromSourceUnitStaticAbility
            ? behavior.CardNo
            : entryStaticAbilitySourceState.CardNo;
        var readyWithMovementProhibition = behavior.MayEnterReadyWithMovementProhibition
            && (stackItem.OptionalCosts.Contains(ReadyRestrictedEntryChoice)
                || !countsAsPlay && RuleChoices.Value!.Choose(stackItem.ControllerId, "选择单位的进场状态",
                    [new("ENTER_EXHAUSTED", "以休眠状态进场"), new(ReadyRestrictedEntryChoice, "以活跃状态进场，本回合无法移动")],
                    kind: "UNIT_ENTRY_STATE") == ReadyRestrictedEntryChoice);
        var unitState = existingState with
        {
            ControllerId = stackItem.ControllerId,
            Power = unitPower,
            IsExhausted = behavior.SourceReadyWhenWinningScoreDistanceExceeds is { } distance
                    && playerScores is not null
                    && EffectiveWinningScore(playerZones, cardObjects) - playerScores.GetValueOrDefault(stackItem.ControllerId) > distance
                    && !CardStaticAbilitySpecRules.CardCannotBecomeActive(behavior.CardNo)
                || entersReadyFromSourceUnitStaticAbility
                || entersReadyFromOtherFriendlyStaticAbility
                || entersReadyFromGlobalUnitAbility
                || countsAsPlay && ActiveUnitPlayGrants(untilEndOfTurnEffects, stackItem.ControllerId, "READY_ENTRY").Count > 0
                || behavior.EntersReadyWhenOpponentControlsStunnedUnit
                    && OpponentControlsStunnedUnit(playerZones, cardObjects, stackItem.ControllerId)
                || behavior.EntersReadyAfterFriendlyPermanentDestroyed
                    && FriendlyPermanentDestroyedThisTurn(stackItem.ControllerId, turnNumber)
                || behavior.EntersReadyAfterFriendlyStartPhaseUnitDestroyed
                    && FriendlyStartPhaseUnitDestroyedThisTurn(stackItem.ControllerId, turnNumber)
                || countsAsPlay && behavior.Showcase?.ReadyEntry == true && stackItem.Showcase is not null
                || readyWithMovementProhibition
                || sourceReadyOptionalCostPaid
                || hasteReadyOptionalCostPaid
                    ? false
                    : existingState.IsExhausted || behavior.SourceUnitIsExhausted || exhaustsForUnpaidHasteReady,
            CardNo = string.IsNullOrWhiteSpace(existingState.CardNo) ? behavior.CardNo : existingState.CardNo,
            Tags = existingState.Tags
                .Concat([CardObjectTags.UnitCard])
                .Concat(ParseDelimitedValues(behavior.SourceUnitTags))
                .Concat(levelApplies ? ParseDelimitedValues(behavior.LevelSourceUnitTags) : [])
                .Distinct(StringComparer.Ordinal)
                .OrderBy(tag => tag, StringComparer.Ordinal)
                .ToArray()
        };
        if (readyWithMovementProhibition)
            unitState = unitState with { UntilEndOfTurnEffects = unitState.UntilEndOfTurnEffects
                .Concat(playerZones.Keys.Select(MovementRestrictionRules.ForPlayer)).Distinct().Order(StringComparer.Ordinal).ToArray() };
        if (EntryTimingScope.Current is { } entryScope)
        {
            if (countsAsPlay) unitState = entryScope.Adjust(unitState, stackItem);
            var perGear = entryScope.CountersPerFriendlyEquipmentDeath(behavior.CardNo);
            if (perGear > 0 && stackItem.PlayedFromStandby is null)
            {
                var deaths = FriendlyEquipmentDeathsAtEntry(stackItem.ControllerId, turnNumber);
                if (deaths > 0) unitState = MightCounterRules.Put(unitState, perGear * deaths);
            }
        }
        return new(unitState, hasteReadyOptionalCostPaid, sourceReadyOptionalCostPaid,
            friendlyEquipmentPowerBonus, appliedEntryStaticAbility,
            appliedEntryStaticAbilitySourceObjectId, appliedEntryStaticAbilitySourceCardNo);
    }

    private static CardObjectState InitializeEffectPlayedUnit(
        MatchState context,
        Dictionary<string, PlayerZones> playerZones,
        Dictionary<string, CardObjectState> cardObjects,
        CardObjectState previous,
        string ownerId,
        string controllerId,
        bool toBattlefield = false,
        string statusEffectId = "",
        int crossedZones = 1,
        bool countsAsPlay = false)
    {
        var unit = PrintedCardFactory.TryRestoreOutsidePlay(previous, ownerId, out var printed)
            ? printed : previous with
            {
                Damage = 0, DamageMarkedByPlayerIds = null,
                Power = previous.Power - previous.UntilEndOfTurnPowerModifier,
                UntilEndOfTurnEffects = [], BanishReplacementOrigins = null, UntilEndOfTurnPowerModifier = 0,
                UntilEndOfTurnPowerModifiers = [], AttachedToObjectId = null,
                IsAttacking = false, IsDefending = false
            };
        unit = unit with { OwnerId = ownerId, ControllerId = controllerId, IsExhausted = true,
            ObjectGeneration = checked(previous.ObjectGeneration + crossedZones) };
        cardObjects[unit.ObjectId] = unit;
        if (CardBehaviorRegistry.TryGetByCardNo(unit.CardNo ?? string.Empty, out var behavior))
        {
            // Entry calculation only. Optional costs, destinations and nested
            // play triggers must still be handled by the enclosing play flow.
            var entry = PrepareUnitEntry(playerZones, cardObjects, behavior,
                new StackItemState(controllerId: controllerId, sourceObjectId: unit.ObjectId,
                    cardNo: unit.CardNo, destination: toBattlefield ? "BATTLEFIELD:ENTRY" : "BASE"),
                context.TurnNumber, context.PlayerExperience, context.DestroyedUnitOwnerIdsThisTurn, context.UntilEndOfTurnEffects, countsAsPlay,
                context.PlayerScores);
            unit = entry.UnitState;
        }
        if (!string.IsNullOrWhiteSpace(statusEffectId))
            unit = unit with { UntilEndOfTurnEffects = [statusEffectId] };
        cardObjects[unit.ObjectId] = unit;
        return unit;
    }
}
