using Riftbound.Contracts;
using LegendPayment = Riftbound.Engine.CoreRuleEngine.RenektonPaymentChoice;

namespace Riftbound.Engine;

internal static partial class ActionPromptBuilder
{
    private static IReadOnlyList<LegendPayment> PromptRenektonPaymentChoices(MatchState state, string player)
    {
        var cache = BuildCacheFor(state)?.LegendPayments;
        if (cache is not null && cache.TryGetValue(player, out var cached)) return cached;
        var choices = CoreRuleEngine.RenektonPlayPaymentChoices(state, player,
            state.RunePools.GetValueOrDefault(player, RunePool.Empty),
            CoreRuleEngine.RenektonRecyclablePower(state, player));
        cache?.Add(player, choices);
        return choices;
    }

    private static RunePaymentReachability RemainingPower(LegendPayment choice, PowerPaymentPurpose purpose)
        => new(PaymentCostRules.PowerPoolForPurpose(choice.RemainingPool, purpose),
            choice.RemainingRunePower, choice.RemainingRuneCapacity);

    private static IReadOnlyList<ActionPromptChoiceDto> LegendPaymentOptions(
        IReadOnlyList<LegendPayment> funded, PowerPaymentPurpose purpose, int generic, IReadOnlyDictionary<string, int> typed)
    {
        if (funded.Count == 0) return [];
        var options = new List<ActionPromptChoiceDto>();
        foreach (var group in funded.GroupBy(c => c.SourceObjectId, StringComparer.Ordinal))
        {
            // If only recycled runes fund the legend, picking the physical runes
            // already selects their colors. Do not ask the player a second time.
            if (generic == 0 && typed.Count == 0 && group.Skip(1).Any()
                && group.All(c => c.RequiredRunePower.Values.Sum() == 2))
            {
                options.Add(new(group.First().AutomaticId, "回收 2 枚符文并横置传奇，获得 2 点单位专用法力"));
                continue;
            }

            var outcomes = new HashSet<string>(StringComparer.Ordinal);
            var cost = generic + typed.Values.Sum(n => (long)n);
            foreach (var choice in group)
            {
                var pool = choice.RemainingPool;
                if (cost == PaymentCostRules.AvailablePower(pool, purpose) + choice.RemainingRunePower.Values.Sum(n => (long)n))
                {
                    // Every available rune and point of power must be spent.
                    // Which of the two fees consumes a color cannot change the result.
                    if (!outcomes.Add("all")) continue;
                }
                else if (PaymentCostRules.CanPayPowerCost(pool, generic, typed, purpose))
                {
                    // Compare the balance after both payments. Different recycled
                    // runes or restricted balances still represent real choices.
                    var after = PaymentCostRules.PayPowerCost(pool, generic, typed, purpose);
                    var key = $"{after.Power}/{after.UnitOrEquipmentPlayOnlyPower}/{PowerKey(after.PowerByTrait)}/{PowerKey(choice.RequiredRunePower)}";
                    if (!outcomes.Add(key)) continue;
                }
                options.Add(new(choice.Id, choice.Label, "仅可支付单位或单位主动技能的法力费用"));
            }
        }
        return options;

        static string PowerKey(IReadOnlyDictionary<string, int> amounts)
            => string.Join(",", amounts.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}:{p.Value}"));
    }

    private static IReadOnlyList<string> RequiredLegendCosts(MatchState state, string player,
        IReadOnlyList<ActionPromptChoiceDto> choices)
    {
        var legends = choices.Where(c => c.Id.StartsWith("LEGEND_RESOURCE:", StringComparison.Ordinal)).ToArray();
        if (legends.Length != 1) return [];
        var id = legends[0].Id;
        var legend = PromptRenektonPaymentChoices(state, player).FirstOrDefault(c => c.Id == id);
        if (legend is null) return [];
        var required = new List<string>();
        foreach (var (trait, count) in legend.RequiredRunePower)
        {
            var runes = choices.Where(c => c.Id.StartsWith(RecycleRunePaymentOptionalCostPrefix, StringComparison.Ordinal)
                && TryGetRuneTrait(state.CardObjects[c.Id[RecycleRunePaymentOptionalCostPrefix.Length..]], out var color)
                && color == trait).ToArray();
            if (runes.Length != count) return [];
            required.AddRange(runes.Select(r => r.Id));
        }
        required.Add(id);
        return required;
    }

    private static IReadOnlyDictionary<string, object?> LegendPaymentMetadata(
        IReadOnlyList<LegendPayment> legends, string id)
    {
        var legend = legends.First(c => c.Id == id || c.AutomaticId == id);
        var result = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["mana"] = 2, ["unitPlayOrUnitAbilityOnly"] = true, ["powerCost"] = 2,
            ["sourceObjectId"] = legend.SourceObjectId, ["resourceLifecycle"] = "rune-pool"
        };
        if (id == legend.AutomaticId)
            result["requiredRecycleRuneCount"] = 2;
        else
        {
            result["powerSpend"] = legend.PowerSpend;
            result["requiredRecycleRunePowerByTrait"] = legend.RequiredRunePower;
        }
        return result;
    }
}
