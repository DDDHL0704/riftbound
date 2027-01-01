using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    // CN 383.2.a.1 / 812.1.b.1: capture the condition once, when the unit enters.
    private static bool HasPendingPermanentPlayAbility(MatchState state, StackItemState item, CardBehaviorDefinition behavior)
        => ((OfficialPrintedTimingRules.HasPlayTrigger(behavior.CardNo, IsStackItemBattlefieldDestination(item))
                || behavior.SourceDrawCountIfOptionalPowerCostPaid > 0
                || IsAgileDirectPlayAttachRepresentative(behavior))
                && TargetCountConditionApplies(behavior, item)
                && (!behavior.GrantsBoonToSourceUnit
                    || ShouldGrantBoonToSourceUnit(state.PlayerZones, state.CardObjects, behavior, item))
                && (behavior.LevelDrawOnPlayCount == 0
                    || ControllerMeetsLevelExperienceThreshold(behavior, item.ControllerId, state.PlayerExperience))
                && (behavior.SourceDrawCountIfOptionalPowerCostPaid == 0
                    || TryResolveSourceUnitOptionalPowerDraw(behavior, item, out _))
                && (behavior.Showcase is null || item.Showcase is not null)
                && !HasImmediateShowcaseResource(behavior)
                && (!behavior.GrantsSourceEphemeralIfOpponentTurn || state.TurnPlayerId != item.ControllerId)
                && SourcePlayDrawSpec(behavior.CardNo) is null
                && PaidUnitStunSpec(behavior.CardNo) is null
                && PaidUnitTriggerSpec(behavior.CardNo, PaidUnitDestroyKind) is null
                && !SourceUnitTokenSpecs.Value.ContainsKey(behavior.CardNo)
                && !ReadyOtherObjectSpecs.Value.ContainsKey(behavior.CardNo)
                && !IsPlayedUnitRuneSpec(UnitEventSpec(behavior.CardNo))
                && !UnitEventTimingMatches(UnitEventSpec(behavior.CardNo)?.Timing, "PLAY")
                && UnitEventSpec(behavior.CardNo)?.Timing != "PLAY_AFTER_ANOTHER_CARD"
                && (behavior.CreatedBaseUnitTokenConditionKind == CardTokenCreationConditionKinds.None
                    || ShouldCreateBaseUnitTokens(behavior, item))
                && behavior.EmpowerInteraction?.Timing is not ("PLAY" or "STANDBY_PLAY")
                && (!behavior.PlayAbilityRequiresPermanentDestructionCost || OptionalPermanentDestructionWasPaid(item))
                && (!behavior.ReadiesSourceAndAddsReturnedEquipmentManaPower || item.ReturnedEquipmentManaCost is not null)
                && (behavior.SourceReadyPowerModifierAdditionalPowerCost <= 0 || SourceOptionalReadyPowerCostWasPaid(behavior, item))
                && (!HasTargetEffectAdditionalCost(behavior) || TargetEffectAdditionalCostPaid(behavior, item.OptionalCosts)))
            || HasStandbyCountedPlayAbility(StandbyDefinition(behavior, item.PlayedFromStandby))
            || HasStandbyAttachmentPlayAbility(StandbyDefinition(behavior, item.PlayedFromStandby))
            || (behavior.MainDeckLookCount > 0 && behavior.RecyclesSelectedMainDeckTargets);

    // CN 359.2: confirming a permanent is part of PLAY_CARD, not a pair of passes.
    private static ResolutionResult ConfirmPlayedPermanent(MatchState before, MatchState paid,
        PlayerIntent intent, IReadOnlyList<GameEvent> playEvents)
    {
        // 支付增益也可能引发清理，此时不能把整批清理都归到进场之后。
        var frame = RuleChoices.Value!;
        frame.CleanedUpBeforeEntry = frame.CleanedUpObjects.Count > 0 || frame.CleanupTriggers.Count > 0;
        var confirmation = ResolvePassPriority(paid with { Tick = before.Tick }, intent, confirmPermanent: true);
        var events = playEvents.Where(e => e.Kind != "STACK_ITEM_ADDED").Concat(confirmation.Events).ToArray();
        return confirmation with { Events = events };
    }

    private static StackResolutionResult PendingPermanentPlayAbility(MatchState state, StackItemState item,
        Dictionary<string, PlayerZones> zones, Dictionary<string, CardObjectState> cards, List<GameEvent> events)
    {
        var ability = item with { SourceConfirmed = true };
        if (CardBehaviorRegistry.TryGetByCardNo(item.CardNo, out var declaration)
            && (declaration.PlayTriggerBanishesGraveyardCardAsCost || declaration.StealsTargetEquipmentUntilSourceLeaves
                || declaration.SourceStaticLimits?.DeclaresSpellNameAndProhibitsItOnEnemyBattlefield == true))
            ability = ability with { PermanentPlaySource = new(item.SourceObjectId, cards[item.SourceObjectId].ObjectGeneration) };
        if (CardBehaviorRegistry.TryGetByCardNo(item.CardNo, out var copyBehavior)
            && copyBehavior.CreatedBaseUnitTokensCopySource)
            ability = ability with { SelfCopySource = new(item.SourceObjectId, cards[item.SourceObjectId].ObjectGeneration) };
        if (CardBehaviorRegistry.TryGetByEffectKind(item.EffectKind, out var targeted)
            && HasIndependentPermanentTargets(StandbyDefinition(
                PermanentPlayDefinition(targeted, IsStackItemBattlefieldDestination(item)), item.PlayedFromStandby)))
        {
            // 124、355.5.b：外层效果可能还会放逐并重打预选单位，入场时先记下原对象。
            var targets = item.TargetObjectIds.Any(string.IsNullOrEmpty) ? [] : item.TargetObjectIds;
            ability = ability with { PermanentPlayTargetsPending = true, TargetObjectIds = targets,
                TargetGenerations = targets.Count == 0 ? null : item.TargetGenerations
                    ?? targets.ToDictionary(id => id, id => state.CardObjects[id].ObjectGeneration) };
        }
        if (targeted?.TargetScope == CardTargetScopes.EnemyUnitAtSourceLocation && IsStackItemBattlefieldDestination(item))
            ability = ability with { PermanentPlaySource = new(item.SourceObjectId, cards[item.SourceObjectId].ObjectGeneration) };
        if (CardBehaviorRegistry.TryGetByCardNo(item.CardNo, out var behavior) && behavior.PlayDamagePerLocation > 0)
            ability = ability with { TargetObjectIds = [], TargetGenerations = null, LocationDamage = new(item.CardNo) };
        events.Add(new("TRIGGER_QUEUED", "入场后的打出技能等待响应", new Dictionary<string, object?>
        { ["sourceObjectId"] = item.SourceObjectId, ["controllerId"] = item.ControllerId,
            ["stackItemId"] = ability.StackItemId, ["effectKind"] = item.EffectKind }));
        var locations = ReconcileObjectLocations(state.ObjectLocations, zones);
        if (IsStackItemBattlefieldDestination(item)) locations[item.SourceObjectId] = new(item.ControllerId, "BATTLEFIELD", PreciseBattlefieldLocationObjectId(item.Destination));
        return new(zones, cards, state.PlayerScores, state.PlayerExperience, state.RunePools,
            state.UntilEndOfTurnEffects, null, events, [],
            state.StackItems.Where(x => x.StackItemId != item.StackItemId).Append(ability).ToArray(),
            [], null, [], state.RngCursor,
            ObjectLocations: locations);
    }
}
