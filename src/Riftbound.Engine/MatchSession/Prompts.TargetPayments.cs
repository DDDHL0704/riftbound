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
        Func<IReadOnlyList<string>, bool> canPay, bool firstOnly)
    {
        var payable = minimum == 0 && canPay([]);
        if (firstOnly && payable) return new(choices, [], true);

        var discounts = targetDiscounts
            ? ids.SelectMany(row => row).Distinct(StringComparer.Ordinal).ToDictionary(id => id,
                id => CoreRuleEngine.TargetSpellDiscount(state, player, behavior, id), StringComparer.Ordinal)
            : null;
        var hasExemption = ward?.Values.Any(cost => cost.IgnoresTax) == true;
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
        return new(choices, [], payable);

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
            return canPay(selected);
        }
    }
}
