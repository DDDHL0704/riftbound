using System.Globalization;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    internal const string ResourceConversionAmountKind = "RESOURCE_CONVERSION_AMOUNT";

    // 135.2.e.5.a：转换可按特性分别支付，旧的数字选项仍沿用自动扣费顺序。
    private static FixedPowerAllocation ChooseConversionPower(MatchState state, string player,
        string source, string ability, RunePool pool, int maximum)
    {
        var remaining = maximum;
        int Take(string trait, string label, int available)
        {
            var amount = ChooseBoundedQuantity(state, player, source, ability, "CONVERT:" + trait, 0,
                Math.Min(available, remaining), ResourceConversionAmountKind, $"选择转为法力的{label}符能数量（0 表示保留）。");
            remaining -= amount;
            return amount;
        }

        var wildcard = Take("ANY", "通用", pool.Power);
        var typed = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (trait, count) in pool.PowerByTrait.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var amount = Take(trait, RuneTraitLabel(trait), count);
            if (amount > 0) typed.Add(trait, amount);
        }
        return new(wildcard, typed);
    }

    // Closed integer intervals, including zero. No resource mutation occurs
    // during selection. Even [0,int.MaxValue] takes at most 31 binary choices.
    private static int ChooseBoundedQuantity(MatchState context, string player, string sourceId,
        string ability, string purpose, int minimum, int maximum, string kind, string reason)
    {
        if (minimum < 0 || maximum < minimum) throw new InvalidOperationException("Invalid quantity interval.");
        var generation = context.CardObjects.GetValueOrDefault(sourceId)?.ObjectGeneration.ToString(CultureInfo.InvariantCulture) ?? "NONE";
        var authority = $"QUANTITY:{Uri.EscapeDataString(sourceId)}:{generation}:{Uri.EscapeDataString(ability)}:{Uri.EscapeDataString(purpose)}";
        while (minimum < maximum)
        {
            var midpoint = (int)((long)minimum + ((long)maximum - minimum) / 2);
            var left = $"{authority}:{minimum}:{maximum}:{minimum}:{midpoint}";
            var right = $"{authority}:{minimum}:{maximum}:{midpoint + 1}:{maximum}";
            var selected = RuleChoices.Value!.Choose(player, reason,
                [new(left, $"{minimum}–{midpoint}", [sourceId]), new(right, $"{midpoint + 1}–{maximum}", [sourceId])],
                kind: kind, preview: context with { PendingPayment = null });
            if (selected == left) maximum = midpoint;
            else minimum = midpoint + 1;
        }
        return minimum;
    }
}
