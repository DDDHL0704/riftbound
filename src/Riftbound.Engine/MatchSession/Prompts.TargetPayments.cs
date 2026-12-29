using Riftbound.Contracts;

namespace Riftbound.Engine;

internal static partial class ActionPromptBuilder
{
    // Fix one candidate and fill the other required positions at minimum cost.
    // The wire list stays empty: only the submitted choices need an exact quote.
    private static PlayTargetOptions AffordableTargetChoices(
        MatchState state, string player, CardBehaviorDefinition behavior,
        IReadOnlyList<ActionPromptChoiceDto>[] choices, string[][] ids, int minimum,
        IReadOnlyDictionary<string, (bool IgnoresTax, int Tax)>? ward, bool targetDiscounts,
        Func<IReadOnlyList<string>, bool> canPay, bool firstOnly, string? source,
        Func<IReadOnlyList<string>, int, bool> quote)
    {
        var payable = minimum == 0 && canPay([]);
        if (firstOnly && payable) return new(choices, [], true);

        var discounts = targetDiscounts
            ? ids.SelectMany(row => row).Distinct(StringComparer.Ordinal).ToDictionary(id => id,
                id => CoreRuleEngine.TargetSpellDiscount(state, player, behavior, id), StringComparer.Ordinal)
            : null;
        var exemptIds = ward?.Where(pair => pair.Value.IgnoresTax).Select(pair => pair.Key).ToArray() ?? [];
        var hasExemption = exemptIds.Length > 0;
        // 820.2.a、亥宿 FAQ：各次可选不同位置，但任一次的免法盾适用于整次打出。
        var echoExemption = hasExemption && behavior.TargetsShareLocation && ward!.Values.Any(cost => cost.Tax > 0)
            && PlayCardOptionalCostChoicesForBehavior(state, player, behavior, source,
                paymentResourceChoices: PlayCardPaymentResourceChoicesForBehavior(state, player, behavior, source))
                .Any(choice => EchoCostRules.IsEcho(choice.Id));
        var cheapest = ids.Select(row => row.OrderByDescending(id => ward?[id].IgnoresTax)
            .ThenBy(id => ward?[id].Tax).ToArray()).ToArray();

        for (var index = 0; index < ids.Length; index++)
        {
            var allowed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in ids[index])
            {
                if (!CanInclude(index, id, preferExemption: true)
                    && !(hasExemption && targetDiscounts && CanInclude(index, id, preferExemption: false)))
                    continue;
                if (firstOnly) return new(choices, [], true);
                allowed.Add(id);
                payable = true;
            }
            choices[index] = choices[index].Where(choice => allowed.Contains(choice.Id)).ToArray();
        }
        if (firstOnly || ward is null || !ward.Values.Any(cost => cost.Tax > 0)) return new(choices, [], payable);

        // 809.1.c：每次选择都收法盾。用同一报价函数求上限，避免展开六个目标的排列。
        var taxes = ward.Where(pair => pair.Value.Tax > 0).ToDictionary(pair => pair.Key, pair => pair.Value.Tax);
        var upper = (int)Math.Min(int.MaxValue, (long)taxes.Values.Max() * ids.Length);
        var lower = 0;
        var sources = discounts?.Where(p => p.Value != default).Select(p => p.Key).ToArray() ?? [];
        while (lower < upper)
        {
            var mid = lower + (upper - lower) / 2 + 1;
            if (quote(sources, mid)) lower = mid;
            else upper = mid - 1;
        }
        return new(choices, [], payable, TargetPayment: new Dictionary<string, object?>
        {
            ["maxSpellshieldPower"] = lower,
            ["spellshieldTaxPowerByTargetObjectId"] = taxes,
            ["ignoresSpellshieldTargetObjectIds"] = exemptIds
        });

        bool CanInclude(int index, string id, bool preferExemption)
        {
            var selected = new List<string>(ids.Length) { id };
            var required = Math.Max(minimum, index + 1);
            var exempt = ward?[id].IgnoresTax == true;
            for (var slot = 0; slot < ids.Length; slot++)
            {
                if (slot == index) continue;
                if (slot >= required && discounts is null && (exempt || !hasExemption)) break;
                var candidates = cheapest[slot].Where(candidate =>
                    (behavior.AllowsRepeatedTargets || !selected.Contains(candidate))
                    && (!behavior.TargetsShareLocation || CoreRuleEngine.HasValidTargetGroup(state, behavior, [..selected, candidate])));
                // A Ward exemption and a mana discount can compete for the last
                // slot. Check both ways if the first price cannot be paid.
                var next = discounts is null ? candidates.FirstOrDefault() : candidates.MaxBy(candidate =>
                {
                    var (flexible, field) = discounts[candidate];
                    return (preferExemption && !exempt && ward?[candidate].IgnoresTax == true,
                        selected.Contains(candidate) ? 0 : flexible,
                        field is not null && !selected.Any(other => discounts[other].PowerField == field));
                });
                if (next is null)
                {
                    if (slot < required) return false;
                    break;
                }
                if (slot >= required && ward?[next].Tax > 0) break;
                selected.Add(next);
                exempt |= ward?[next].IgnoresTax == true;
            }
            return canPay(selected) || echoExemption && canPay([..selected, exemptIds[0]]);
        }
    }
}
