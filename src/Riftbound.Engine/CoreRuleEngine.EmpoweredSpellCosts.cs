using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    private const string SpellPowerReductionPrefix = "SPELL_POWER_REDUCTION:";
    internal sealed record SpellPowerReductionOption(string ChoiceId, int GenericPower,
        IReadOnlyDictionary<string, int> TypedPower, int Reduction);

    private static IReadOnlyList<EmpoweredSpellCostReductionSpec> EmpoweredSpellCostReducers(
        MatchState state, string player, CardBehaviorDefinition behavior)
        => !IsSpellPlayBehavior(behavior) || EffectPlayIgnoresAllCosts(state, player) ? []
            : PublicStaticAuraSourceObjectIds(state.PlayerZones)
                .Where(id => state.CardObjects.TryGetValue(id, out var card) && card.IsEmpowered && !card.IsFaceDown
                    && EffectiveFieldControllerId(state.PlayerZones, id, card) == player)
                .SelectMany(id => AttachedRuleTextRules.Instances(state, state.CardObjects[id]))
                .SelectMany(instance => EmpowerRules.SpellCostReductions(instance.CardNo)).ToArray();

    private static bool IsSpellPowerReductionChoice(string choice)
        => choice.StartsWith(SpellPowerReductionPrefix, StringComparison.Ordinal);

    // CN356.4: a total A reduction can remove either generic or typed power,
    // including additional costs. Keep every legal distribution for the payer.
    internal static IReadOnlyList<SpellPowerReductionOption> ReduceSpellPower(
        int generic, IReadOnlyDictionary<string, int> typed, int reduction)
    {
        if (reduction <= 0) return [new("", generic, typed, 0)];
        var dimensions = new[] { new KeyValuePair<string, int>("any", generic) }
            .Concat(typed.OrderBy(p => p.Key, StringComparer.Ordinal)).Where(p => p.Value > 0).ToArray();
        var amount = (int)Math.Min(reduction, (long)generic + typed.Values.Sum(v => (long)v));
        if (amount == 0) return [new("", generic, typed, 0)];
        var results = new List<SpellPowerReductionOption>(); var removed = new Dictionary<string, int>();
        void Visit(int index, int remaining)
        {
            if (index == dimensions.Length)
            {
                if (remaining != 0) return;
                var id = SpellPowerReductionPrefix + string.Join(",", removed.OrderBy(p => p.Key, StringComparer.Ordinal)
                    .Where(p => p.Value > 0).Select(p => $"{p.Key}:{p.Value}"));
                results.Add(new(id, generic - removed.GetValueOrDefault("any"),
                    typed.Where(p => p.Value > removed.GetValueOrDefault(p.Key))
                        .ToDictionary(p => p.Key, p => p.Value - removed.GetValueOrDefault(p.Key), StringComparer.Ordinal), amount));
                return;
            }
            var dimension = dimensions[index];
            for (var count = 0; count <= Math.Min(remaining, dimension.Value); count++)
            {
                removed[dimension.Key] = count; Visit(index + 1, remaining - count);
            }
            removed.Remove(dimension.Key);
        }
        Visit(0, amount); return results;
    }

    private static IReadOnlyList<SpellPowerReductionOption> SpellPlayPowerOptions(
        MatchState state, string player, CardBehaviorDefinition behavior, string? printedChoice,
        int extraGeneric, IReadOnlyDictionary<string, int> extraTyped,
        IReadOnlyList<string>? additionalPrinted = null, int sacrificeReduction = 0,
        int optionalPlayReduction = 0, IReadOnlyList<string>? targets = null, int targetedReduction = 0)
    {
        var reduction = EmpoweredSpellCostReducers(state, player, behavior).Sum(s => s.GenericPower)
            + optionalPlayReduction + targetedReduction
            + SourceNextSpellCostReductionEffects(state, player)
                .Where(s => s.AppliesToAllCards || IsSpellPlayBehavior(behavior)).Sum(s => s.GenericPower)
            + (behavior.PlaysSourceToBaseAsUnit ? TimeAssassinNextUnitReductions(state, player).Count : 0)
            + BattlefieldFriendlyTargetSpellPowerReduction(state, player, behavior, targets)
            + FriendlyCombatSpellCostReducers(state, player, behavior).Sum(source => source.FriendlyGenericPowerReduction);
        extraGeneric += OpponentSpellCostIncreases(state, player, behavior).Power
            + BattlefieldReactionPowerIncrease(state, player, behavior);
        return PrintedPowerCostRules.OptionsForPlay(behavior, printedChoice, extraGeneric, extraTyped, additionalPrinted)
            .SelectMany(a => ReduceSpellPower(a.GenericPower,
                ConditionalPlayPowerCost(state, player, behavior, ApplyBoonPlayPowerReduction(behavior, ApplySacrificePowerReduction(a.TypedPower, sacrificeReduction))), reduction))
            .DistinctBy(a => (a.ChoiceId, a.GenericPower, PrintedPowerCostRules.ChoiceId(a.TypedPower))).ToArray();
    }

    internal static bool TrySelectPlayPowerCost(MatchState state, string player, CardBehaviorDefinition behavior,
        string? printedChoice, RunePool pool, int extraGeneric, IReadOnlyDictionary<string, int> extraTyped,
        out int generic, out IReadOnlyDictionary<string, int> typed,
        IReadOnlyList<string>? additionalPrinted = null, int optionalPlayReduction = 0,
        IReadOnlyList<string>? targets = null)
    {
        var selected = SpellPlayPowerOptions(state, player, behavior, printedChoice, extraGeneric, extraTyped, additionalPrinted,
                optionalPlayReduction: optionalPlayReduction, targets: targets)
            .OrderBy(a => PaymentCostRules.PowerDeficit(pool, a.GenericPower, a.TypedPower)).FirstOrDefault();
        generic = selected?.GenericPower ?? extraGeneric; typed = selected?.TypedPower ?? extraTyped;
        return selected is not null;
    }

    private static int AvailablePlayPowerReduction(MatchState state, string player, CardBehaviorDefinition behavior)
        => AvailableOptionalPlayPowerReduction(state, player, behavior) + AvailableTargetedSpellReduction(state, player, behavior);

    internal static bool CanReachPlayPowerCost(MatchState state, string player, CardBehaviorDefinition behavior,
        RunePaymentReachability reachability, int extraGeneric, IReadOnlyDictionary<string, int> extraTyped,
        IReadOnlyList<string>? additionalPrinted = null, int componentReduction = 0)
    {
        // 提示允许把灵活减费分别计入两个维度的下界，不枚举法力和符能的分配组合。
        var reduction = AvailablePlayPowerReduction(state, player, behavior) + componentReduction;
        return SpellPlayPowerOptions(state, player, behavior, null, extraGeneric, extraTyped,
                additionalPrinted, optionalPlayReduction: reduction)
            .Any(option => reachability.CanPay(option.GenericPower, option.TypedPower));
    }

    // Nothing to pay and nothing to name: an optional reduction only counts once the player chooses it. Among the prices left, a play
    // that names none is charged the first its player can pay, even if a later one is free.
    internal static bool CostsNothingToPlay(MatchState state, string player, CardBehaviorDefinition behavior, string source,
        IReadOnlyList<string> targets, int spellshieldPower)
    {
        if (!TryTargetedSpellReductions(state, player, behavior, targets, [], out var reductions)) return false;
        var mana = CalculatePlayManaCost(state, player, behavior, targets: targets, sourceObjectId: source).Total;
        var pool = state.RunePools.GetValueOrDefault(player, RunePool.Empty);
        var available = PaymentCostRules.AvailableMana(pool, ManaPurposeForPlay(behavior), state);
        foreach (var reduction in reductions)
        {
            // CN 356.4：目标减费也能抵消增费，必须按同一次分配核对法力和符能。
            var due = Math.Max(0, mana - reduction.Mana);
            if (due > available) continue;
            foreach (var power in SpellPlayPowerOptions(state, player, behavior, null, spellshieldPower,
                new Dictionary<string, int>(), targets: targets, targetedReduction: reduction.Power))
                if (PaymentCostRules.CanPayPowerCost(pool, power.GenericPower, power.TypedPower, PowerPurposeForPlay(behavior)))
                    return due == 0 && power.GenericPower == 0 && power.TypedPower.Values.Sum() == 0;
        }
        return false;
    }

    // Target enumeration already handles spellshield separately. These are the
    // other target-dependent adjustments used by the mana and power quotes.
    internal static bool HasTargetDependentPlayPayment(MatchState state, string player,
        CardBehaviorDefinition behavior, IReadOnlyList<string> possibleTargets)
        => !string.IsNullOrEmpty(behavior.TargetTraitsManaReductionTags)
            || BattlefieldFriendlyTargetSpellPowerReduction(state, player, behavior, possibleTargets) > 0
            || TargetedSpellReducers(state, player, behavior, possibleTargets).Count != 0;

    // Repeatedly targeting one reducer or several units on one discount battlefield
    // still earns each of those reductions only once.
    internal static (int Flexible, string? PowerField, int Mana) TargetSpellDiscount(MatchState state, string player,
        CardBehaviorDefinition behavior, string id)
        => (TargetedSpellReducers(state, player, behavior, [id]).Sum(source => source.Amount),
            BattlefieldFriendlyTargetSpellPowerReduction(state, player, behavior, [id]) > 0
                ? state.ObjectLocations[id].BattlefieldObjectId : null,
            MatchesManaReductionTrait(state, behavior, id) ? behavior.TargetTraitsManaReduction : 0);

    private static IReadOnlyList<ActionPromptChoiceDto> SpellPowerChoices(IReadOnlyList<SpellPowerReductionOption> options)
        => options.Where(a => a.ChoiceId.Length > 0).DistinctBy(a => a.ChoiceId)
            .Select(a => new ActionPromptChoiceDto(a.ChoiceId, "减去 " + SpellPowerReductionLabel(a.ChoiceId),
                "指定总费用中被减去的符能；不选择时按可支付分配计算。")).ToArray();

    private static string SpellPowerReductionLabel(string choice)
        => string.Join("＋", choice[SpellPowerReductionPrefix.Length..].Split(',').Select(part => {
            var pair = part.Split(':');
            var trait = pair[0] == "any" ? "任意" : RuneTraitLabel(pair[0]);
            return pair[1] + trait + "符能";
        }));

    internal static IReadOnlyList<ActionPromptChoiceDto> SpellPowerReductionChoices(
        MatchState state, string player, CardBehaviorDefinition behavior)
        => SpellPowerChoices(SpellPlayPowerOptions(state, player, behavior, null,
            SourceReplayPowerCost(state, player), new Dictionary<string, int>(),
            optionalPlayReduction: AvailableOptionalPlayPowerReduction(state, player, behavior)));
}
