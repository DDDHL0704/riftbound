using Riftbound.Contracts;

namespace Riftbound.Engine;

internal static partial class ActionPromptBuilder
{
    private static IReadOnlyList<ActionPromptChoiceDto> AbilityTapRunePaymentChoices(
        MatchState state, string playerId, string reason = "获得 1 点法力并继续支付技能费用")
        => CoreRuleEngine.TapRunePaymentResourceActionIds(state, playerId).Select(id =>
        {
            var source = ObjectChoice(state, id[TapRunePaymentOptionalCostPrefix.Length..], "技能付款资源");
            return new ActionPromptChoiceDto(id, $"横置符文支付：{source.Label}", reason);
        }).ToArray();

    private static int AbilityAvailableManaWithRuneTaps(MatchState state, string playerId,
        RunePool pool, ManaPaymentPurpose purpose)
    {
        var available = PaymentCostRules.AvailableMana(pool, purpose, state);
        var gain = Math.Min(CoreRuleEngine.TapRunePaymentResourceActionIds(state, playerId).Count,
            Math.Max(0, int.MaxValue - pool.TotalStoredMana));
        return checked(available + gain);
    }

    private static bool CanPaySharedAbilityFee(MatchState state, string playerId, string sourceObjectId,
        P4ActivatedAbilityDefinition ability, int genericPower, IReadOnlyDictionary<string, int> typedPower)
    {
        var manaPurpose = CoreRuleEngine.ManaPurposeForActivatedAbility(state, sourceObjectId);
        var powerPurpose = CoreRuleEngine.PowerPurposeForActivatedAbility(ability);
        var pool = state.RunePools.GetValueOrDefault(playerId, RunePool.Empty);
        var mana = AbilityAvailableManaWithRuneTaps(state, playerId, pool, manaPurpose);
        return mana >= ability.ManaCost && new RunePaymentReachability(
                PaymentCostRules.PowerPoolForPurpose(pool, powerPurpose),
                ActivateAbilityPaymentResourcePowerByTrait(state, playerId, ability)).CanPay(genericPower, typedPower)
            || manaPurpose == ManaPaymentPurpose.UnitAbility && mana + 2L >= ability.ManaCost
                && PromptRenektonPaymentChoices(state, playerId).Any(c =>
                    RemainingPower(c, powerPurpose).CanPay(genericPower, typedPower));
    }

    private static PowerPaymentPurpose AbilityPowerPurpose(MatchState state, ActivateAbilityPromptRequirement requirement)
        => P4ActivatedAbilityCatalog.TryGetByAbilityId(requirement.AbilityId, out var ability)
            ? CoreRuleEngine.PowerPurposeForActivatedAbility(ability)
            : (requirement.AbilityId.StartsWith("BORROWED:", StringComparison.Ordinal)
                    || requirement.AbilityId.StartsWith("EMPOWER:", StringComparison.Ordinal)
                    || requirement.AbilityId.StartsWith(CoreRuleEngine.TemporaryActivationIdPrefix, StringComparison.Ordinal))
                && state.CardObjects.TryGetValue(requirement.SourceObjectId, out var source)
                ? CoreRuleEngine.PowerPurposeForActivatedAbility(source) : PowerPaymentPurpose.Other;

    private static int MinimumAbilityPower(ActivateAbilityPromptRequirement requirement)
        => requirement.PowerCost + (requirement.MinTargetCount == 1
            && requirement.SpellshieldTaxPowerByTargetObjectId is { Count: > 0 } taxes ? taxes.Values.Min() : 0);

    private static bool CanPayActivateAbilityRequirement(
        MatchState state, string playerId, ActivateAbilityPromptRequirement requirement)
    {
        // Check the ordinary route independently. The legend must never
        // supply a second copy of the power already counted here.
        var pool = state.RunePools.GetValueOrDefault(playerId, RunePool.Empty);
        var power = PaymentCostRules.PowerPoolForPurpose(pool, AbilityPowerPurpose(state, requirement));
        return requirement.AvailableManaWithPaymentResources >= requirement.ManaCost
            && new RunePaymentReachability(power, CandidatePowerByTrait(requirement.PaymentResourcePowerByChoice))
                .CanPay(MinimumAbilityPower(requirement), requirement.PowerCostByTrait);
    }

    private static ActivateAbilityPromptRequirement? WithAbilityRunePaymentResources(
        MatchState state, string playerId, ActivateAbilityPromptRequirement requirement)
    {
        if (state.PlayerExperience.GetValueOrDefault(playerId) < requirement.ExperienceCost) return null;
        var pool = state.RunePools.GetValueOrDefault(playerId, RunePool.Empty);
        var purpose = CoreRuleEngine.ManaPurposeForActivatedAbility(state, requirement.SourceObjectId);
        var availableMana = PaymentCostRules.AvailableMana(pool, purpose, state);
        var taxed = requirement.SpellshieldTaxPowerByTargetObjectId?.Values.Any(amount => amount > 0) == true;
        var recycles = taxed ? RecycleRunePaymentResourceChoices(state, playerId, "支付目标的法盾费用") : [];
        var powerPurpose = AbilityPowerPurpose(state, requirement);
        var mana = AbilityAvailableManaWithRuneTaps(state, playerId, pool, purpose);
        var powerPool = PaymentCostRules.PowerPoolForPurpose(pool, powerPurpose);
        ActivateAbilityPromptRequirement WithRunes(IReadOnlyList<ActionPromptChoiceDto> actions) => requirement with {
            AvailableManaWithPaymentResources = mana,
            PaymentResourcePowerByChoice = actions.Count > 0 ? ActivateAbilityPaymentResourcePowerByChoice(state,
                requirement.PaymentResourceChoices.Concat(actions).DistinctBy(c => c.Id).ToArray())
                : requirement.PaymentResourcePowerByChoice
        };
        var payment = WithRunes(recycles);
        var normal = CanPayActivateAbilityRequirement(state, playerId, payment);
        var options = requirement.OptionalCostChoices;
        // 回响付不起时仍可发动原技能，只展示原技能需要的产费动作。
        if (requirement.SkillRepeat is { } repeat)
        {
            var forRepeat = RecycleRunePaymentResourceChoices(state, playerId, "支付技能费用");
            var repeated = WithRunes(forRepeat) with {
                ManaCost = requirement.ManaCost + repeat.Mana,
                PowerCost = requirement.PowerCost + repeat.GenericPower
            };
            if (CanPayActivateAbilityRequirement(state, playerId, repeated))
            {
                payment = repeated;
                recycles = forRepeat;
                options = [.. options, new(repeat.Id,
                    $"{repeat.SourceName}回响：{repeat.Mana} 法力 + {repeat.GenericPower} 任意符能", "另选一次技能目标")];
            }
        }
        // 164.2、430.3：支付法盾符能时也可先横置再回收同一枚符文，法力留在池中。
        var taps = taxed || payment.ManaCost > availableMana
            || requirement.Conversion is { ManaToPower: true } conversion && conversion.WithPaymentResources > conversion.Maximum
                ? AbilityTapRunePaymentChoices(state, playerId) : [];
        var generic = MinimumAbilityPower(requirement);
        var typed = requirement.PowerCostByTrait;
        var supportsLegend = P4ActivatedAbilityCatalog.TryGetByAbilityId(requirement.AbilityId, out var ability)
                && ability.UsesSharedPayment
            || requirement.AbilityId.StartsWith("BORROWED:", StringComparison.Ordinal)
            || requirement.AbilityId.StartsWith("EMPOWER:", StringComparison.Ordinal)
            || requirement.AbilityId.StartsWith("SELF-MIGHT:", StringComparison.Ordinal)
            || requirement.AbilityId.StartsWith("NAMED-UNIT-SWAP:", StringComparison.Ordinal);
        var legendMana = (int)Math.Min(mana + 2L, (long)availableMana + int.MaxValue - pool.TotalStoredMana);
        var funded = supportsLegend && purpose == ManaPaymentPurpose.UnitAbility && legendMana >= requirement.ManaCost
            && (requirement.ManaCost > 0 || !normal && (generic > 0 || typed.Count > 0))
                ? PromptRenektonPaymentChoices(state, playerId)
                    .Where(c => RemainingPower(c, powerPurpose).CanPay(generic, typed)).ToArray() : [];
        if (!normal && funded.Length == 0) return null;
        var legends = LegendPaymentOptions(funded, powerPurpose, generic, typed);
        if (funded.Length > 0)
            recycles = RecycleRunePaymentResourceChoices(state, playerId, "回收符文支付传奇或技能费用", afterLegend: true);
        var resources = taps.Concat(recycles).Concat(legends).ToArray();
        var choices = requirement.PaymentResourceChoices.Concat(resources).DistinctBy(c => c.Id).ToArray();
        var balances = funded.Select(c => RemainingPower(c, powerPurpose)).ToList();
        if (normal) balances.Add(new(powerPool, CandidatePowerByTrait(payment.PaymentResourcePowerByChoice)));
        // 809.1.c：最低法盾费只能证明技能可发动，单目标还要用同一份余额核对每档法盾费。
        if (taxed && requirement is { MinTargetCount: 1, MaxTargetCount: 1, SpellshieldTaxPowerByTargetObjectId: { } taxes })
        {
            var unpaid = taxes.Values.Distinct().Where(tax => tax > 0
                && !balances.Any(b => b.CanPay(requirement.PowerCost + tax, typed))).ToHashSet();
            if (unpaid.Count > 0)
                requirement = requirement with {
                    TargetChoicesByIndex = new Dictionary<string, IReadOnlyList<ActionPromptChoiceDto>> {
                        ["0"] = requirement.TargetChoicesByIndex["0"].Where(c => !unpaid.Contains(taxes.GetValueOrDefault(c.Id))).ToArray() },
                    SpellshieldTaxPowerByTargetObjectId = taxes.Where(t => !unpaid.Contains(t.Value)).ToDictionary()
                };
        }
        return requirement with {
            OptionalCostChoices = options.Concat(resources).DistinctBy(c => c.Id).ToArray(),
            PaymentResourceChoices = choices,
            RequiredOptionalCosts = normal ? requirement.RequiredOptionalCosts
                : [.. requirement.RequiredOptionalCosts, .. RequiredLegendCosts(state, playerId, choices)],
            PaymentResourcePowerByChoice = ActivateAbilityPaymentResourcePowerByChoice(state, playerId, choices),
            AvailableMana = availableMana,
            AvailableManaWithPaymentResources = funded.Length == 0 ? mana : legendMana,
            AvailablePowerWithPaymentResources = balances.Max(wallet => wallet.MaximumTotal),
            AvailablePowerByTraitWithPaymentResources = MaximumPowerByTrait(balances)
        };
    }

    private static IReadOnlyDictionary<string, int> MaximumPowerByTrait(IEnumerable<RunePaymentReachability> balances)
        => balances.SelectMany(wallet => wallet.TraitUpperBounds())
            .GroupBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Max(pair => pair.Value), StringComparer.Ordinal);

    private static LegendActionPromptRequirement WithLegendRunePaymentResources(
        MatchState state, string playerId, LegendActionPromptRequirement requirement)
    {
        var pool = state.RunePools.GetValueOrDefault(playerId, RunePool.Empty);
        var availableMana = PaymentCostRules.AvailableMana(pool, ManaPaymentPurpose.Other, state);
        var taxed = requirement.SpellshieldTaxPowerByTargetObjectId?.Values.Any(amount => amount > 0) == true;
        var taps = taxed || requirement.ManaCost > availableMana ? AbilityTapRunePaymentChoices(state, playerId) : [];
        var recycles = requirement.PowerCost > 0 || taxed
                ? RecycleRunePaymentResourceChoices(state, playerId, "支付传奇技能费用") : [];
        var choices = taps.Concat(recycles).ToArray();
        var powerPool = PaymentCostRules.PowerPoolForPurpose(pool, PowerPaymentPurpose.Other);
        return requirement with {
            PaymentResourceChoices = choices,
            PaymentResourcePowerByChoice = ActivateAbilityPaymentResourcePowerByChoice(state, choices),
            AvailablePower = powerPool.TotalPower,
            AvailablePowerWithPaymentResources = new RunePaymentReachability(powerPool,
                ActivateAbilityPaymentResourcePowerByTrait(state, playerId, choices)).MaximumTotal,
            AvailableMana = PaymentCostRules.AvailableMana(pool, ManaPaymentPurpose.Other, state),
            AvailableManaWithPaymentResources = AbilityAvailableManaWithRuneTaps(state, playerId, pool, ManaPaymentPurpose.Other)
        };
    }
}
