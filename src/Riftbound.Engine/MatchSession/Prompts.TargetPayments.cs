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
        Func<IReadOnlyList<string>, bool> canPay, bool firstOnly,
        Func<IReadOnlyList<string>, EchoCostRules.Cost, bool>? quoteEcho)
    {
        var payable = minimum == 0 && canPay([]);
        if (firstOnly && payable) return new(choices, [], true);

        var discounts = targetDiscounts
            ? ids.SelectMany(row => row).Distinct(StringComparer.Ordinal).ToDictionary(id => id,
                id => CoreRuleEngine.TargetSpellDiscount(state, player, behavior, id), StringComparer.Ordinal)
            : null;
        var exemptIds = ward?.Where(pair => pair.Value.IgnoresTax).Select(pair => pair.Key).ToArray() ?? [];
        var hasExemption = exemptIds.Length > 0;
        var cheapest = ids.Select(row => row.OrderByDescending(id => ward?[id].IgnoresTax)
            .ThenBy(id => ward?[id].Tax).ToArray()).ToArray();

        // 820.2.a、亥宿 FAQ：各次分别满足位置限制，合并已选目标后再算整次打出的减免。
        var echoes = behavior.TargetsShareLocation && quoteEcho is not null && (hasExemption || targetDiscounts)
            && EchoCostRules.SupportsRepeatResolution(behavior) ? EchoCostRules.Available(state, player, behavior) : [];
        var repeats = new List<IReadOnlyList<string>>();
        if (echoes.Count > 0)
        {
            if (minimum == 0) repeats.Add([]);
            foreach (var id in ids[0])
                if ((ward?[id].IgnoresTax == true || discounts is not null && discounts[id] != default)
                    && Group(0, id, preferExemption: true) is { } group)
                    repeats.Add(group);
        }

        bool CanRepeat(IReadOnlyList<string> selected, EchoCostRules.Cost echo)
            => repeats.Any(other => quoteEcho!([..selected, ..other], echo));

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
        if (firstOnly) return new(choices, [], payable);
        var payableEchoes = echoes.Count == 0 ? null : echoes
            .Where(echo => repeats.Any(first => CanRepeat(first, echo))).Select(echo => echo.Id).ToHashSet(StringComparer.Ordinal);
        var taxes = ward?.Where(pair => pair.Value.Tax > 0).ToDictionary(pair => pair.Key, pair => pair.Value.Tax) ?? [];
        if (taxes.Count == 0 && !hasExemption && discounts is null) return new(choices, [], payable);
        var payment = new Dictionary<string, object?>
        {
            ["spellshieldTaxPowerByTargetObjectId"] = taxes,
            ["ignoresSpellshieldTargetObjectIds"] = exemptIds
        };
        if (discounts is not null)
            payment["discountByTargetObjectId"] = discounts.Where(pair => pair.Value != default)
                .ToDictionary(pair => pair.Key, pair => new { manaOrPower = pair.Value.Flexible,
                    powerField = pair.Value.PowerField, power = pair.Value.PowerField is null ? 0 : 1 });
        return new(choices, [], payable, TargetPayment: payment, PayableEchoIds: payableEchoes);

        bool CanInclude(int index, string id, bool preferExemption)
            => Group(index, id, preferExemption) is { } group
                && (canPay(group) || echoes.Any(echo => CanRepeat(group, echo)));

        IReadOnlyList<string>? Group(int index, string id, bool preferExemption)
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
                    if (slot < required) return null;
                    break;
                }
                if (slot >= required && ward?[next].Tax > 0) break;
                selected.Add(next);
                exempt |= ward?[next].IgnoresTax == true;
            }
            return selected;
        }
    }
}
