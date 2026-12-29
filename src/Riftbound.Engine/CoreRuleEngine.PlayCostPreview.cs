using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    internal static ManaPaymentPurpose ManaPurposeForPlay(CardBehaviorDefinition behavior)
        => IsSpellPlayBehavior(behavior) ? ManaPaymentPurpose.PlaySpell
            : behavior.PlaysSourceToBaseAsUnit ? ManaPaymentPurpose.PlayUnit : ManaPaymentPurpose.Other;

    internal static PowerPaymentPurpose PowerPurposeForPlay(CardBehaviorDefinition behavior)
        => IsSpellPlayBehavior(behavior) ? PowerPaymentPurpose.PlaySpell
            : behavior.PlaysSourceToBaseAsEquipment ? PowerPaymentPurpose.PlayEquipment
            : behavior.PlaysSourceToBaseAsUnit ? PowerPaymentPurpose.PlayUnit : PowerPaymentPurpose.Other;

    public PlayCostQuoteDto PreviewPlayCard(MatchState state, string playerId, PlayCostPreviewRequestDto request)
    {
        if (CommandObjectIds.HasBlank(request.Command))
            return PlayCostQuoteDto.Rejected(request, state.Tick, ErrorCodes.InvalidTarget, CommandObjectIds.Message);
        state = RecomputeRuleDerivedKeywords(state);
        if (state.Status != MatchStatuses.InProgress || state.PendingPayment is not null
            || state.PendingHandChoice is not null || state.PendingCardChoice is not null
            || ResolutionResult.HasBlockingPendingTaskQueue(state))
            return PlayCostQuoteDto.Rejected(request, state.Tick, ErrorCodes.PhaseNotAllowed, "请先完成当前对局步骤。");

        if (CardBehaviorRegistry.TryGetByCardNoAndMode(request.Command.CardNo, request.Command.Mode, out var behavior)
            && CardPermissionKeywordRules.IsPlayProhibited(state, playerId, behavior))
            return PlayCostQuoteDto.Rejected(request, state.Tick, ErrorCodes.PhaseNotAllowed,
                CardPermissionKeywordRules.PlayProhibitionMessage(state, playerId, behavior));

        if (MustReturnAnotherUnit(state, playerId, request.Command))
            return PlayCostQuoteDto.Rejected(request, state.Tick, ErrorCodes.InvalidTarget, ReturnAnotherUnitMessage);

        var previewWithoutTargets = NormalizeTargetObjectIds(request.Command.TargetObjectIds).Count == 0
            && (request.Command.RepeatChoices?.Count ?? 0) == 0;
        var affordable = TryBuildPlayCardPlan(state, new("COST_PREVIEW", playerId, CommandTypes.PlayCard),
            request.Command, out var plan, out var rejection, includeRejectionProjections: false,
            previewWithoutTargets: previewWithoutTargets);
        if (plan is null)
            return PlayCostQuoteDto.Rejected(request, state.Tick, rejection.ErrorCode ?? ErrorCodes.InvalidTarget,
                rejection.ErrorMessage ?? "当前选择无效，请按最新提示重试。");

        var incompleteTargets = plan.RequiresTargetSelection;
        var accepted = affordable && !incompleteTargets;
        var pool = plan.AvailablePool;
        var powerPool = PaymentCostRules.PowerPoolForPurpose(pool, plan.Payment.PowerPurpose);
        var availableMana = PaymentCostRules.AvailableMana(pool, plan.Payment.ManaPurpose, state: state);
        var missingMana = Math.Max(0, plan.TotalManaCost - availableMana);
        var missingPower = PaymentCostRules.PowerDeficit(powerPool, plan.AnyPowerCost, plan.PowerCostByTrait);
        var missingExperience = Math.Max(0, plan.TotalExperienceCost - plan.AvailableExperience);
        var debit = plan.PowerSpend is { } spend ? PlayPowerSpendSelectionRules.DebitPlan(plan.Payment, spend) : plan.Payment;
        var remaining = accepted ? PaymentCostRules.PayPowerCost(powerPool, debit.GenericPowerCost, debit.PowerCostByTrait) : default;
        var remainingMana = accepted ? PaymentCostRules.SpendMana(pool, plan.TotalManaCost, plan.Payment.ManaPurpose, state,
            plan.Payment.ManaSourceSelection) : null;
        var sourceBalances = PaymentCostRules.AvailablePowerSources(pool, plan.Payment.PowerPurpose);
        var showSources = pool.UnitOrEquipmentPlayOnlyPower > 0 || sourceBalances.Count > 1 || debit.PowerSourceSelection is not null;
        var remainingPool = accepted && showSources ? PaymentCostRules.PayPowerCost(pool, debit.GenericPowerCost,
            debit.PowerCostByTrait, debit.PowerPurpose, debit.PowerSourceSelection) : null;
        var adjustments = new List<PlayCostAdjustmentDto>();
        void Adjust(string label, int mana, int power = 0)
        {
            if (mana != 0 || power != 0) adjustments.Add(new(label, mana, power));
        }
        if (plan.Behavior.AppliedSpellManaAlternativeCost is { } alternative && !EffectPlayIgnoresAllCosts(state, playerId))
            Adjust("法术付款条件替代基础费用", -plan.Behavior.ManaCost,
                alternative.Power - PrintedPowerCostRules.ForCard(plan.Behavior.CardNo).Amount);
        else if (EffectPlayIgnoresAllCosts(state, playerId))
            Adjust("效果忽略一切费用", -plan.Behavior.ManaCost, -PrintedPowerCostRules.ForCard(plan.Behavior.CardNo).Amount);
        else if (plan.Behavior.StandbyPlayFrom is not null)
            Adjust("待命忽略基础费用", -plan.Behavior.ManaCost, -PrintedPowerCostRules.ForCard(plan.Behavior.CardNo).Amount);
        else
        {
            if (state.PendingEffectPlay is { IgnoreBaseMana: true } effect && effect.PlayerId == playerId)
                Adjust("效果忽略基础法力", -plan.Behavior.ManaCost);
            if (plan.Behavior.AppliedEquipmentPlayGrant is not null)
                Adjust("装备打出权限忽略基础法力", -plan.Behavior.ManaCost);
            if (plan.Behavior.IgnorePrintedPowerCost)
                Adjust("效果忽略基础符能", 0, -PrintedPowerCostRules.ForCard(plan.Behavior.CardNo).Amount);
        }
        Adjust("效果替代基础费用", 0, SourceReplayPowerCost(state, playerId));
        if (plan.Behavior.AppliedSpellManaAlternativeCost is null && plan.Behavior.AppliedSelfGraveyardPlay is { } graveyard)
            Adjust("废牌堆打出替代费用", graveyard.Mana - plan.Behavior.ManaCost,
                graveyard.Power - PrintedPowerCostRules.ForCard(plan.Behavior.CardNo).Amount);
        if (plan.Behavior.AppliedSpellManaAlternativeCost is null && plan.Behavior.AppliedFlowCost is { } flow)
            Adjust("流转替代费用", flow.Mana - plan.Behavior.ManaCost,
                flow.Power - PrintedPowerCostRules.ForCard(plan.Behavior.CardNo).Amount);
        Adjust("额外费用", plan.AdditionalManaCost, plan.OptionalPowerCost);
        Adjust("可选额外费用减免", -(plan.OptionalAdditionalReductions?.ManaReduction ?? 0),
            -(plan.OptionalAdditionalReductions?.PowerReduction ?? 0));
        Adjust("卡牌减费", -plan.CostReductionMana);
        Adjust("所选额外费用带来的减免", -plan.OptionalCostManaReduction, -plan.OptionalCostPowerReduction);
        Adjust("回响部分减费", -plan.BattlefieldEchoCostReductionMana);
        Adjust("装备减费", -plan.BattlefieldEquipmentCostReductionMana);
        Adjust("单位静态减费", -plan.DragonUnitCostReductionMana);
        Adjust("下次法术减费", -plan.NextSpellCostReductionMana, -plan.NextSpellCostReductionPower);
        Adjust("下次单位减费", -plan.TimeAssassinCostReductionMana, -plan.TimeAssassinCostReductionPower);
        Adjust("战场法术减费", -plan.BattlefieldSpellCostReductionMana);
        Adjust("已强化法术减费", -plan.EmpoweredSpellCostReductionMana, -plan.EmpoweredSpellCostReductionPower);
        Adjust("战斗中单位法术减费", -plan.CombatSpellCostReductionMana, -plan.CombatSpellCostReductionPower);
        Adjust("可选打出减费", -plan.OptionalPlayCostReductionMana, -plan.OptionalPlayCostReductionPower);
        Adjust("目标减费", -plan.TargetedSpellCostReductionMana, -plan.TargetedSpellCostReductionPower);
        Adjust("战场增费", plan.BattlefieldHeldUnitCostIncreaseMana);
        Adjust("对手法术增费", plan.OpponentSpellCostIncreaseMana, plan.OpponentSpellCostIncreasePower);
        Adjust("战场反应增费", 0, plan.BattlefieldReactionPowerIncrease);
        Adjust("战场友方目标减费", 0, -plan.BattlefieldSpellPowerReduction);
        Adjust("法盾费用", 0, plan.SpellshieldTaxPower);
        var cost = new PlayCostBreakdownDto(plan.Behavior.ManaCost, PrintedPowerCostRules.ForCard(plan.Behavior.CardNo).Amount,
            plan.TotalManaCost, plan.AnyPowerCost, plan.PowerCostByTrait, plan.TotalExperienceCost,
            availableMana, powerPool.Power, powerPool.PowerByTrait, missingMana, missingPower, missingExperience,
            accepted ? availableMana - plan.TotalManaCost : null,
            accepted ? remaining.AnyPower : null, accepted ? remaining.PowerByTrait : null, adjustments) {
                AvailableSpellOnlyMana = plan.Payment.ManaPurpose == ManaPaymentPurpose.PlaySpell ? pool.SpellOnlyMana : 0,
                RemainingSpellOnlyMana = !accepted ? null : plan.Payment.ManaPurpose == ManaPaymentPurpose.PlaySpell
                    ? remainingMana!.SpellOnlyMana : 0,
                AvailableDuelOnlyMana = PaymentCostRules.IsSpellDuel(state) ? pool.DuelOnlyMana : 0,
                RemainingDuelOnlyMana = !accepted ? null : PaymentCostRules.IsSpellDuel(state) ? remainingMana!.DuelOnlyMana : 0,
                AvailableUnitPlayOrUnitAbilityOnlyMana = plan.Payment.ManaPurpose == ManaPaymentPurpose.PlayUnit
                    ? pool.UnitPlayOrUnitAbilityOnlyMana : 0,
                RemainingUnitPlayOrUnitAbilityOnlyMana = !accepted ? null : plan.Payment.ManaPurpose == ManaPaymentPurpose.PlayUnit
                    ? remainingMana!.UnitPlayOrUnitAbilityOnlyMana : 0,
                RemainingOrdinaryMana = accepted && (pool.UnitPlayOrUnitAbilityOnlyMana > 0 || plan.Payment.ManaSourceSelection is not null)
                    ? remainingMana!.Mana : null,
                SpellPowerReductionChoices = plan.SpellPowerReductionChoices,
                AvailableWildcardSources = showSources ? sourceBalances : null,
                RemainingWildcardSources = remainingPool is null ? null
                    : PaymentCostRules.AvailablePowerSources(remainingPool, debit.PowerPurpose),
                PaymentResourceActions = plan.RenektonResourceAction is { } action
                    ? [new(action, 2, 2)] : null };
        return new(request.RequestId, request.PromptId, state.Tick, true, accepted,
            incompleteTargets ? "请选择目标；以下是当前已知费用，目标可能改变最终费用。"
                : accepted ? "费用已核对，可以确认打出。" : rejection.ErrorMessage ?? "所选资源不足，请补充资源或调整额外费用。",
            incompleteTargets ? ErrorCodes.InvalidTarget : accepted ? null : rejection.ErrorCode, cost)
            { RequiresTargetSelection = incompleteTargets, TargetDependentCosts = incompleteTargets };
    }
}
