using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    internal const string TriggerTargetCostWindow = "TRIGGER_TARGET_COST";

    internal static bool ValidTriggerTargetPayment(MatchState state, PendingPaymentState payment)
    {
        var item = state.StackItems.FirstOrDefault(i => i.StackItemId == payment.ResolvingStackItemId);
        // A window saved before the timing change must still match the full original fee.
        var legacyCost = payment.PowerCostByTrait.Count > 0 && item?.HighCostPlayObserver is { } observer
            && HighCostPlaysSourceFromGraveyard(observer.CardNo) ? GraveyardAlternativeCost(observer.CardNo) : null;
        var result = item is not null
            && (NeedsLastBreathHereTarget(item) && ValidLastBreathBattlefieldDamageStack(state, item)
                || item.EffectKind == StandbyPlayedEnemyDamageEffect && ValidStandbyUnitObserverStack(state, item)
                || HasTargetedMovementSkill(item) && ValidTargetedMovementStack(state, item)
                || item.EmpowerInteraction is { } interaction
                    && ValidEmpowerInteraction(state, interaction, item.EffectKind, item.SourceObjectId, item.ControllerId, item.CardNo)
                    && (EmpowerInteractionDefinition(interaction.CardNo)!.Effect != "TRANSFER_EMPOWER" || interaction.RemovedEmpower is not null)
                || item.ReadyObjectTrigger is not null && ValidReadyOtherObjectStack(state, item)
                || item.HighCostPlayObserver is { Paid: false, PlayConfirmed: false } && ValidHighCostStack(state, item)
                || item.UnitPlayMight is not null && RengarPlayRecoveryRules.ValidStack(state, item)
                || item.CreatedTokenReady is not null && !CreatedTokenReadyHasPayment(item) && ValidCreatedTokenReadyStack(state, item)
                || item.DamageDistribution is not null && ValidDistributionStack(state, item)
                || item.LocationDamage is not null && ValidLocationDamageStack(state,item)
                || item.ReflexiveDuel is not null && ValidReflexiveDuelStack(state,item)
                || item.UnitConquest is not null && ValidConquestDamageStack(state,item)
                || HasHeldTargetConfirmation(item) && ValidHeldTargetStack(state, item)
                || HasLegendConquestTarget(item) && item.TriggerCost is null && ValidLegendConquest(item.LegendConquest!, item.EffectKind, item.CardNo)
                || item.FieldContext is { } field && (field.Kind is BombDestructionKind or EmpoweredBanishKind or AttackMightDamageKind or CombatMightDamageKind or CombatKeywordDoubleKind or EmpoweredAttackDestroyKind or AttackWeaponDamageKind or AttackRallyKind or DisarmKind or PaidUnitStunKind or PaidUnitDestroyKind || IsStunObserverKind(field.Kind)
                    ? ValidFieldContextState(state, field, item.SourceObjectId, item.ControllerId, item.EffectKind, item.CardNo)
                    : ValidFieldContext(field, item.EffectKind, item.CardNo))
                || item.ReflexiveCopy is { TargetConfirmed: false } copy && ValidReflexiveCopy(copy, item.EffectKind, item.CardNo)
                || item.UnitEvent is not null && NeedsUnitEventTarget(item)
                    && ValidUnitEvent(state, item.UnitEvent, item.EffectKind, item.SourceObjectId, item.CardNo, item.ControllerId)
                    && ValidUnitEventTargets(item)
                || item.PermanentPlayTargetsPending && ValidPermanentPlayTargetStack(state, item))
            && (item.HighCostPlayObserver is not null ? item.TargetObjectIds.Count <= (HighCostPlaySpec(item.CardNo!)!.RuneReadyCount ?? 0)
                : item.CreatedTokenReady is not null || item.LocationDamage is not null || item.DamageDistribution is not null || item.PermanentPlayTargetsPending || item.UnitEvent is not null ? item.TargetObjectIds.Count > 0 : item.TargetObjectIds.Count == 1)
            && item.TargetGenerations is { } generations && generations.Count == item.TargetObjectIds.Count
            && item.TargetObjectIds.All(id => generations.TryGetValue(id, out var generation) && generation >= 0)
            && payment.PaymentId == "TRIGGER-WARD:" + item.StackItemId && payment.PlayerId == item.ControllerId
            && payment.PaymentWindow == TriggerTargetCostWindow
            && payment.ExperienceCost == (item.FieldContext?.Kind == AttackMightDamageKind ? AttackMightDamageSpec(item.FieldContext.CardNo)!.ExperienceCost : 0)
            && (item.FieldContext?.Kind != AttackMightDamageKind || item.FieldContext.AttackMightDamage is { CostPaid: false })
            && (item.FieldContext is { Kind: PaidUnitStunKind, PaidUnitTrigger.CostPaid: false } paid
                ? payment.ManaCost == PaidUnitStunSpec(paid.CardNo)!.ManaCost
                    && payment.PowerCost == ResolveSpellshieldTargetTaxPower(state, item.ControllerId, item.TargetObjectIds, out _)
                : item.FieldContext is { Kind: PaidUnitDestroyKind, PaidUnitTrigger: { CostPaid: false, DiscardCost: not null } }
                    ? payment.ManaCost == 0 && payment.PowerCost > 0
                        && payment.PowerCost == ResolveSpellshieldTargetTaxPower(state, item.ControllerId, item.TargetObjectIds, out _)
                    : item.HighCostPlayObserver is not null
                        ? payment.ManaCost == (legacyCost?.Mana ?? 0) && payment.PowerCost >= 0
                        : payment.ManaCost == 0 && (payment.PowerCost > 0 || payment.ExperienceCost > 0))
            && (item.EmpowerInteraction is null && item.EffectKind != StandbyPlayedEnemyDamageEffect && item.HighCostPlayObserver is null && item.CreatedTokenReady is null && item.LocationDamage is null && item.DamageDistribution is null && !item.PermanentPlayTargetsPending && item.UnitPlayMight is null && item.ReadyObjectTrigger is null && item.UnitEvent is null && !HasTargetedMovementSkill(item) && !NeedsLastBreathHereTarget(item) && item.FieldContext?.Kind is not (EmpoweredBanishKind or AttackMightDamageKind or CombatMightDamageKind or CombatKeywordDoubleKind or EmpoweredAttackDestroyKind or AttackWeaponDamageKind or AttackRallyKind or DisarmKind) || payment.PowerCost == ResolveSpellshieldTargetTaxPower(state, item.ControllerId, item.TargetObjectIds, out _))
            && (legacyCost is null ? payment.PowerCostByTrait.Count == 0
                : payment.PowerCostByTrait.Count == 1 && payment.PowerCostByTrait.GetValueOrDefault(legacyCost.Traits[0]) == legacyCost.Power)
            && payment.PaymentResourceActionIds.Count == 0
            && payment.LegalPaymentChoiceIds.SequenceEqual(["PAY", "DECLINE"])
            && state.PriorityPlayerId is null && state.PendingCardChoice is null;
        return result;
    }

    // The skill families that check one and the same list when a target is confirmed, paid for and resolved.
    // Null for any other item.
    private static string[]? ConfirmedSkillTargets(MatchState state, StackItemState item)
        => item.HighCostPlayObserver is not null ? HighCostRuneTargets(state, item)
            : item.EffectKind == StandbyPlayedEnemyDamageEffect ? StandbyUnitDamageTargets(state, item)
            : NeedsLastBreathHereTarget(item) ? LastBreathHereTargets(state, item)
            : HasTargetedMovementSkill(item) ? TargetedMovementTargets(state, item)
            : item.EmpowerInteraction is not null ? EmpowerInteractionTargets(state, item)
            : item.UnitEvent is not null ? UnitEventInstructionTargets(state, item)
            : item.ReadyObjectTrigger is not null ? ReadyOtherObjectTargets(state, item)
            : item.UnitPlayMight is not null ? UnitPlayMightTargets(state, item.ControllerId)
            : item.CreatedTokenReady is not null ? CreatedTokenReadyTargets(state, item)
            : item.PermanentPlayTargetsPending ? PermanentPlayTargetChoices(state, item)
            : item.DamageDistribution is not null ? DistributionTargets(state, item)
            : item.LocationDamage is not null ? LocationDamageTargets(state,item)
            : item.ReflexiveDuel is not null ? ReflexiveDuelTargets(state,item)
            : item.UnitConquest is not null ? ConquestDamageTargets(state,item)
            : item.ReflexiveCopy is { BattlefieldId: not null } ? ReflexiveCopyTargets(state, item)
            : item.SpellContext is { } spell && NeedsSpellTriggerChoice(spell) ? SpellTriggerChoices(state, item)
            : HasHeldTargetConfirmation(item) ? HeldTargetChoices(state, item)
            : HasLegendConquestTarget(item) ? LegendConquestTargets(state, item)
            : item.FieldContext is not null ? FieldTriggerTargets(state, item) : null;

    // This window names the colored power apart from PowerCost.
    private static PaymentCostRules.PaymentPlan TriggerTargetPaymentPlan(
        MatchState state, PendingPaymentState pending, StackItemState item)
    {
        var purpose = TriggerCostPowerPurpose(state, item);
        // 普通符能能付清时沿用原扣款和事件，避免回放已接受的命令时改花装备专用符能。
        if (purpose == PowerPaymentPurpose.Equipment && PaymentCostRules.CanPayPowerCost(
                state.RunePools.GetValueOrDefault(item.ControllerId, RunePool.Empty), pending.PowerCost,
                pending.PowerCostByTrait, PowerPaymentPurpose.Other))
            purpose = PowerPaymentPurpose.Other;
        return new(pending.PaymentId, pending.PaymentWindow, item.ControllerId,
            baseManaCost: pending.ManaCost, totalManaCost: pending.ManaCost, genericPowerCost: pending.PowerCost,
            totalPowerCost: pending.PowerCost + pending.PowerCostByTrait.Values.Sum(),
            powerCostByTrait: pending.PowerCostByTrait, experienceCost: pending.ExperienceCost, sourceObjectId: item.SourceObjectId,
            manaPurpose: SkillCostManaPurpose(item), powerPurpose: purpose);
    }

    private static ResolutionResult ResolveTriggerTargetPayment(MatchState state, PlayerIntent intent, PendingPaymentState pending,
        IReadOnlyList<string> choices, int rawCount)
    {
        if (!ValidTriggerTargetPayment(state, pending) || rawCount != 1 || choices.Count != 1 || choices[0] is not ("PAY" or "DECLINE"))
            return RejectWithCorePrompts(state, "请选择支付法盾费用或放弃技能。", ErrorCodes.InvalidTarget);
        var item = state.StackItems.Single(i => i.StackItemId == pending.ResolvingStackItemId);
        var next = state with { Tick = state.Tick + 1, PendingPayment = null };
        var legal = ConfirmedSkillTargets(state, item)!;
        if (choices[0] == "DECLINE" || item.TargetObjectIds.Any(id => !legal.Contains(id)
            || item.TargetGenerations![id] != state.CardObjects.GetValueOrDefault(id)?.ObjectGeneration))
            return DiscardUnconfirmedTrigger(new(true, null, next, [], ResolutionResult.BuildSnapshots(next), BuildCorePrompts(next)), item);
        // CN 383.3.a / 356.1.a: accepting the trigger is not paying the card's alternative cost.
        if (item.HighCostPlayObserver is { } observer && HighCostPlaysSourceFromGraveyard(observer.CardNo))
        {
            var accepted = CompleteTriggerTargetConfirmation(next, item with { HighCostPlayObserver = observer with { PlayConfirmed = true } }, []);
            return accepted.Accepted ? accepted : RejectWithCorePrompts(state, accepted.ErrorMessage!, ErrorCodes.InvalidTarget);
        }
        var plan = TriggerTargetPaymentPlan(state, pending, item);
        var committed = PaymentCostRules.TryCommitPayment(plan, state.RunePools, state.PlayerExperience, state: state);
        if (!committed.Accepted) return RejectWithCorePrompts(state, "资源不足；可先使用资源技能或放弃此触发技能。", ErrorCodes.InsufficientCost);
        next = next with { RunePools = committed.RunePools, PlayerExperience = committed.PlayerExperience };
        if (item.FieldContext is { Kind: PaidUnitStunKind, PaidUnitTrigger: { } paid })
            item = item with { FieldContext = item.FieldContext with { PaidUnitTrigger = paid with { CostPaid = true } } };
        var details = item.StandbyObserver?.Unit is not null || item.UnitEvent is not null || item.ReadyObjectTrigger is not null || item.FieldContext?.Kind is PaidUnitStunKind or PaidUnitDestroyKind ? new Dictionary<string, object?> {
                ["sourceObjectId"] = ResolutionResult.VisibleObjectIdForViewer(next, item.SourceObjectId, ProjectionViewers.Spectator) }
            : new Dictionary<string, object?>();
        AddRestrictedResourcesSpent(details, state, committed, item.ControllerId);
        var completed = CompleteTriggerTargetConfirmation(next, item, [new("COST_PAID", "支付触发技能费用",
            PaymentCostRules.BuildCostPaidPayload(plan, committed.RunePools, committed.PlayerExperience, details))]);
        return completed.Accepted ? completed : RejectWithCorePrompts(state, completed.ErrorMessage!, ErrorCodes.InvalidTarget);
    }
}
