using Riftbound.Contracts;

namespace Riftbound.Engine;

internal static partial class ActionPromptBuilder
{
    // 820.2.a、亥宿 FAQ：另一次执行可以选择不同模式，该处目标让整次付款免盾。
    private static bool OtherModeCanIgnoreWard(MatchState state, string player, CardBehaviorDefinition behavior, string? source)
    {
        if (behavior.SpellModes is null && (string.IsNullOrEmpty(behavior.Mode)
            || !EchoCostRules.SupportsRepeatResolution(behavior) || EchoCostRules.Available(state, player, behavior).Count == 0))
            return false;
        foreach (var mode in behavior.SpellModes?.Modes ?? CardBehaviorRegistry.ForCardNo(behavior.CardNo))
        {
            if (mode.Mode == behavior.Mode) continue;
            var count = PromptMaxTargetCount(state, player, mode,
                PromptTargetCountConditionApplies(state, player, mode, source), source, checkPayment: false);
            for (var index = 0; index < count; index++)
                if (PromptTargetChoicesForIndex(state, player, mode, index, source)
                    .Any(c => CoreRuleEngine.TargetIgnoresSpellshield(state, c.Id))) return true;
        }
        return false;
    }

    private static HashSet<string> AffordableTargets(string[] ids,
        IReadOnlyDictionary<string, (bool IgnoresTax, int Tax)>? ward, bool exempt,
        Func<IReadOnlyList<string>, int, bool> canPay, bool priceByTarget)
    {
        // 普通出牌下界只随盾费变化。快捷翻开要求实际免费，仍按具体目标核对。
        var byTax = new Dictionary<int, bool>();
        var allowed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            var tax = exempt ? 0 : ward?[id].Tax ?? 0;
            if (priceByTarget || !byTax.TryGetValue(tax, out var affordable))
                byTax[tax] = affordable = canPay([id], tax);
            if (affordable) allowed.Add(id);
        }
        return allowed;
    }

    private static void LimitSharedLocationTargets(MatchState state, IReadOnlyList<ActionPromptChoiceDto>[] choices, int minimum)
    {
        (string Zone, string Id) Place(string id)
            => state.ObjectLocations.GetValueOrDefault(id) switch {
                { Zone: "BASE" } at => ("BASE", at.PlayerId),
                { Zone: "BATTLEFIELD", BattlefieldObjectId: { Length: > 0 } field } => ("BATTLEFIELD", field),
                _ => ("SINGLE", id)
            };
        var sizes = choices.SelectMany(row => row).Select(c => c.Id).Distinct(StringComparer.Ordinal)
            .GroupBy(Place).ToDictionary(g => g.Key, g => g.Count());
        for (var i = 0; i < choices.Length; i++)
            choices[i] = choices[i].Where(c => sizes[Place(c.Id)] >= Math.Max(minimum, i + 1)).ToArray();
    }

    private static IReadOnlyDictionary<string, object?>? TargetPayment(MatchState state, string player,
        CardBehaviorDefinition behavior, string[] ids, IReadOnlyDictionary<string, (bool IgnoresTax, int Tax)>? ward,
        bool hasDiscount)
    {
        var taxes = ward?.Where(pair => pair.Value.Tax > 0).ToDictionary(pair => pair.Key, pair => pair.Value.Tax) ?? [];
        var exemptIds = ward?.Where(pair => pair.Value.IgnoresTax).Select(pair => pair.Key).ToArray() ?? [];
        // 355.1.a、355.9.b：只有超出原战力上限的目标才要求选中解除上限的额外费用。
        var needsExperience = behavior.RemovesTargetMightLimitIfExperiencePaid && CoreRuleEngine.HasOptionalExperiencePayment(behavior)
            ? ids.Where(id => !IsPromptTargetPowerAllowed(state, id, behavior)).ToArray()
            : [];
        if (taxes.Count == 0 && exemptIds.Length == 0 && !hasDiscount && needsExperience.Length == 0) return null;
        var payment = new Dictionary<string, object?>
        {
            ["spellshieldTaxPowerByTargetObjectId"] = taxes,
            ["ignoresSpellshieldTargetObjectIds"] = exemptIds
        };
        if (needsExperience.Length > 0)
            payment["requiredOptionalCostsByTargetObjectId"] = needsExperience.ToDictionary(id => id,
                _ => new[] { $"SPEND_EXPERIENCE:{behavior.OptionalExperienceCost}" });
        if (hasDiscount)
            payment["discountByTargetObjectId"] = ids.Select(id => (id, cost: CoreRuleEngine.TargetSpellDiscount(state, player, behavior, id)))
                .Where(pair => pair.cost != default).ToDictionary(pair => pair.id, pair => new { mana = pair.cost.Mana, manaOrPower = pair.cost.Flexible,
                    powerField = pair.cost.PowerField, power = pair.cost.PowerField is null ? 0 : 1 });
        return payment;
    }
}
