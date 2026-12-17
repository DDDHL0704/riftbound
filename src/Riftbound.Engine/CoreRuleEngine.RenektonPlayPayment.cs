using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    private const string RenektonPaymentPrefix = "LEGEND_RESOURCE:";
    internal sealed record RenektonPaymentChoice(
        string Id, string Label, string SourceObjectId, string PowerSpend, RunePool RemainingPool,
        IReadOnlyDictionary<string, int> RequiredRunePower, IReadOnlyDictionary<string, int> RemainingRunePower,
        int RemainingRuneCapacity)
    {
        internal string AutomaticId => $"{RenektonPaymentPrefix}{SourceObjectId}:{RenektonLegendAbilityId}";
    }

    internal static IReadOnlyList<string> RenektonRecyclableRuneActionIds(MatchState state, string player)
        => state.RunePools.GetValueOrDefault(player, RunePool.Empty).HasSupportedAmounts
            && state.PlayerZones.TryGetValue(player, out var zones)
                ? zones.Base.Where(id => CanRecycleRuneForPayment(state, player, id)
                    && !string.IsNullOrWhiteSpace(state.CardObjects[id].CardNo))
                    .Select(id => RecycleRunePaymentOptionalCostPrefix + id)
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()
                : [];

    internal static IReadOnlyDictionary<string, int> RenektonRecyclablePower(MatchState state, string player)
        => RenektonRecyclableRuneActionIds(state, player)
            .Select(action => TryParseRecycleRunePaymentOptionalCost(action, out var id)
                && state.CardObjects.TryGetValue(id, out var rune) && TryGetRuneTrait(rune, out var trait)
                    ? trait : string.Empty)
            .Where(trait => !string.IsNullOrWhiteSpace(trait))
            .GroupBy(trait => trait, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count() * BasicRuneRecyclePowerGain, StringComparer.Ordinal);

    // Enumerate actual wallet allocations, so the same power cannot pay both
    // the legend and the card. Other restricted power is not a legend cost.
    internal static IReadOnlyList<RenektonPaymentChoice> RenektonPlayPaymentChoices(
        MatchState state, string player, RunePool pool, IReadOnlyDictionary<string, int>? possibleRunes = null)
    {
        if (!state.PlayerZones.TryGetValue(player, out var zones)
            || !pool.HasSupportedAmounts || !CanGainSpellOnlyMana(pool, 2)
            || !TryGetLegendAbility(RenektonLegendAbilityId, out var ability)
            || !IsLegendAbilityTimingAllowed(state, player, ability)) return [];

        var candidates = possibleRunes ?? new Dictionary<string, int>(StringComparer.Ordinal);
        if (candidates.Any(pair => pair.Value < 0)) return [];
        var capacity = int.MaxValue - pool.TotalStoredPower;
        var keys = new[] { "A", "blue", "green", "orange", "purple", "red", "yellow" }
            .Where(key => key == "A" ? pool.Power > 0
                : pool.PowerByTrait.GetValueOrDefault(key) > 0 || candidates.GetValueOrDefault(key) > 0).ToArray();
        var result = new List<RenektonPaymentChoice>();
        foreach (var sourceId in zones.LegendZone.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (!state.CardObjects.TryGetValue(sourceId, out var source) || source.ObjectId != sourceId
                || source.IsFaceDown || source.IsExhausted || !SourceObjectControlledByPlayerOrLegacyOwned(source, player)
                || !LegendAbilitySourceHasAbility(state, player, source.CardNo, ability)) continue;
            for (var first = 0; first < keys.Length; first++)
            for (var second = first; second < keys.Length; second++)
            {
                var amounts = new Dictionary<string, int>(StringComparer.Ordinal) { [keys[first]] = 1 };
                amounts[keys[second]] = amounts.GetValueOrDefault(keys[second]) + 1;
                var required = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var (key, amount) in amounts)
                {
                    var present = key == "A" ? pool.Power : pool.PowerByTrait.GetValueOrDefault(key);
                    var missing = Math.Max(0, amount - present);
                    if (missing > 0) required[key] = missing;
                }
                if (required.GetValueOrDefault("A") > 0
                    || required.Any(pair => pair.Value > candidates.GetValueOrDefault(pair.Key))
                    || required.Values.Sum() > capacity) continue;
                var augmentedPower = pool.PowerByTrait.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                foreach (var (trait, amount) in required)
                    augmentedPower[trait] = augmentedPower.GetValueOrDefault(trait) + amount;
                var augmented = pool with { PowerByTrait = augmentedPower };
                var choice = PlayPowerSpendSelectionRules.ChoicePrefix
                    + string.Join(",", amounts.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + ":" + pair.Value));
                if (!PlayPowerSpendSelectionRules.TryExtract([choice], out _, out var spend) || spend is null) continue;
                var remaining = PaymentCostRules.PayPowerCost(augmented, spend.Wildcard, spend.ByTrait, PowerPaymentPurpose.Other);
                var remainingRunes = candidates.ToDictionary(pair => pair.Key,
                    pair => pair.Value - required.GetValueOrDefault(pair.Key), StringComparer.Ordinal);
                var costs = new List<string>();
                foreach (var (trait, amount) in amounts)
                {
                    var color = trait == "A" ? "彩虹" : RuneTraitLabel(trait);
                    var recycle = required.GetValueOrDefault(trait);
                    if (recycle > 0) costs.Add($"回收 {recycle} 枚{color}符文");
                    if (amount > recycle) costs.Add($"支付 {amount - recycle} 点{color}符能");
                }
                result.Add(new($"{RenektonPaymentPrefix}{sourceId}:{RenektonLegendAbilityId}:{choice}",
                    $"{string.Join("、", costs)}并横置传奇，获得 2 点单位专用法力", sourceId, choice, remaining,
                    required, remainingRunes, int.MaxValue - remaining.TotalStoredPower));
            }
        }
        return result;
    }

    private static bool TryExtractRenektonPlayPayment(
        IReadOnlyList<string> costs, out IReadOnlyList<string> remaining, out string? choice)
    {
        var actions = costs.Where(cost => cost.StartsWith(RenektonPaymentPrefix, StringComparison.Ordinal)).ToArray();
        remaining = costs.Where(cost => !cost.StartsWith(RenektonPaymentPrefix, StringComparison.Ordinal)).ToArray();
        choice = actions.Length == 1 ? actions[0] : null;
        return actions.Length <= 1;
    }

    private static IReadOnlyList<string> OrderedRenektonPaymentResources(
        IReadOnlyList<string> costs, IReadOnlyList<string> resources, string? legendAction)
    {
        var recognized = resources.ToHashSet(StringComparer.Ordinal);
        if (legendAction is not null) recognized.Add(legendAction);
        return costs.Where(recognized.Contains).ToArray();
    }

    private static bool TryPreviewOrderedRenektonResources(MatchState state, string player,
        RunePool current, IReadOnlyList<string> actions, out RunePool remaining)
    {
        remaining = current;
        foreach (var action in actions)
        {
            if (TryParseRecycleRunePaymentOptionalCost(action, out var rune))
            {
                if (!remaining.HasSupportedAmounts || remaining.TotalStoredPower == int.MaxValue) return false;
                remaining = ApplyRecycleRunePaymentToPool(remaining, state.CardObjects, [rune]);
                if (!remaining.HasSupportedAmounts) return false;
            }
            else if (action.StartsWith(RenektonPaymentPrefix, StringComparison.Ordinal))
            {
                var pools = state.RunePools.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
                pools[player] = remaining;
                if (!TryResolveRenektonPlayPayment(state with { RunePools = pools }, player, action, out var legend))
                    return false;
                remaining = legend.State.RunePools[player];
            }
        }
        return true;
    }

    private static bool TryApplyOrderedRenektonResources(MatchState state, string player,
        IReadOnlyList<string> actions, Dictionary<string, PlayerZones> zones,
        ref Dictionary<string, CardObjectState> cards, Dictionary<string, ObjectLocationState> locations,
        ref Dictionary<string, RunePool> pools, List<GameEvent> events, string window, string paymentId)
    {
        foreach (var action in actions)
        {
            if (TryParseRecycleRunePaymentOptionalCost(action, out var rune))
            {
                var pool = pools.GetValueOrDefault(player, RunePool.Empty);
                if (!pool.HasSupportedAmounts || pool.TotalStoredPower == int.MaxValue) return false;
                pools = ApplyRecycleRunePaymentResourceActions(pools, zones, cards, locations, player,
                    [rune], events, window, paymentId);
            }
            else if (action.StartsWith(RenektonPaymentPrefix, StringComparison.Ordinal))
            {
                var context = state with { PlayerZones = zones, CardObjects = cards, ObjectLocations = locations, RunePools = pools };
                if (!TryResolveRenektonPlayPayment(context, player, action, out var legend)) return false;
                pools = legend.State.RunePools.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
                cards = legend.State.CardObjects.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
                events.AddRange(legend.Events);
            }
            else if (TryParseLuxSpellOnlyResourceActionId(action, out var luxSource))
            {
                var pool = pools.GetValueOrDefault(player, RunePool.Empty);
                if (!CanGainSpellOnlyMana(pool, P4ActivatedAbilityCatalog.LuxGeneratedMana)) return false;
                pools = ApplyLuxSpellOnlyResourceActions(pools, zones, cards, player, [luxSource], events, paymentId);
            }
        }
        return true;
    }

    private static bool TryResolveRenektonPlayPayment(MatchState state, string player, string choice,
        out ResolutionResult result)
    {
        result = default!;
        var pool = state.RunePools.GetValueOrDefault(player, RunePool.Empty);
        var choices = RenektonPlayPaymentChoices(state, player, pool);
        // CN 135.2.e.5.a: when the chosen runes already determine both colors,
        // there is no second allocation decision. Never guess between balances.
        var selected = choices.Count == 1 && choice == choices[0].AutomaticId
            ? choices[0] : choices.SingleOrDefault(candidate => candidate.Id == choice);
        if (selected is null) return false;
        // The resource ability is resolved in the card's payment window, not
        // as a second player turn or a separately committed command.
        var context = state with { PendingPayment = new("play-card-resource", "PLAY_CARD", player) };
        result = ResolveLegendAct(context, new("play-card-resource", player, CommandTypes.LegendAct),
            new LegendActCommand(selected.SourceObjectId, RenektonLegendAbilityId, [], [selected.PowerSpend]));
        return result.Accepted;
    }
}
