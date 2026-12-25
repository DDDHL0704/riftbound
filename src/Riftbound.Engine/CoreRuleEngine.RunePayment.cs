using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    // The skill payments whose resolver takes one answer, so runes recycled for their power are recycled before it runs.
    internal static bool RecyclesRunesBeforePaying(PendingPaymentState payment)
        => payment.PaymentWindow is TriggerCostWindow or TriggerTargetCostWindow;

    // The power such a payment asks for beyond what the pool covers.
    internal static int PendingPowerShortfall(MatchState state, PendingPaymentState payment)
        => RecyclesRunesBeforePaying(payment)
            ? PendingPowerShortfall(state, payment, state.RunePools.GetValueOrDefault(payment.PlayerId, RunePool.Empty)) : 0;

    // One window counts the colored power in PowerCost, the other names it apart.
    private static int PendingPowerShortfall(MatchState state, PendingPaymentState payment, RunePool pool)
        => payment.PaymentWindow == TriggerCostWindow
            ? PaymentCostRules.PowerDeficit(PaymentCostRules.PowerPoolForPurpose(pool, TriggerCostPowerPurpose(state,
                    state.StackItems.FirstOrDefault(item => item.StackItemId == payment.ResolvingStackItemId))),
                payment.PowerCost - payment.PowerCostByTrait.Values.Sum(), payment.PowerCostByTrait)
            : PaymentCostRules.PowerDeficit(pool, payment.PowerCost, payment.PowerCostByTrait);

    // CN 445.2.c, 430.3: the runes that bring such a payment closer when recycled, so none of another color for a colored
    // cost and none once the pool covers it. Runes that pay it together come first, exhausted ones before those that can
    // still make mana.
    private static IReadOnlyList<string> PendingPowerRecycles(MatchState state, PendingPaymentState payment)
    {
        if (!RecyclesRunesBeforePaying(payment)) return [];
        var pool = state.RunePools.GetValueOrDefault(payment.PlayerId, RunePool.Empty);
        string Rune(string action) => action[RecycleRunePaymentOptionalCostPrefix.Length..];
        RunePool With(string action) => ApplyRecycleRunePaymentToPool(pool, state.CardObjects, [Rune(action)]);
        bool Helps(string action) => PendingPowerShortfall(state, payment, With(action)) < PendingPowerShortfall(state, payment, pool);
        var useful = RecycleRunePaymentResourceActionIds(state, payment.PlayerId).Where(Helps)
            .OrderByDescending(action => state.CardObjects[Rune(action)].IsExhausted).ToArray();
        var together = new List<string>();
        foreach (var action in useful.Where(Helps))
        {
            pool = With(action);
            together.Add(action);
        }
        return together.Concat(useful.Except(together)).ToArray();
    }

    // Every view of a pending payment offers these resource actions: prompts, snapshots and the spectator check.
    internal static IReadOnlyList<string> PendingPaymentResourceActionIds(MatchState state, PendingPaymentState payment)
        => payment.PaymentResourceActionIds
            .Concat(payment.LegalPaymentChoiceIds.Where(IsRecycleRunePaymentResourceActionId))
            .Where(action => !string.IsNullOrWhiteSpace(action))
            .Concat(payment.PaymentWindow == RuleChoiceWindow ? [] : TapRunePaymentResourceActionIds(state, payment.PlayerId))
            .Concat(PendingPowerRecycles(state, payment))
            .Distinct(StringComparer.Ordinal).ToArray();

    private static ResolutionResult ResolvePendingPayCostWithRuneResources(MatchState state, PlayerIntent intent,
        PendingPaymentState payment, IReadOnlyList<string> choices, int rawCount)
    {
        IReadOnlyList<string> recycledRunes = [];
        if (choices.Count != rawCount || choices.Distinct(StringComparer.Ordinal).Count() != rawCount
            || choices.Contains(DeclinePaymentChoiceId, StringComparer.Ordinal)
            || !TryExtractTapRunePaymentResourceActions(state, intent.PlayerId, choices,
                out var otherChoices, out _, out var tappedRunes)
            // A payment recycles no more runes than it needs. Taking more is a separate action.
            || RecyclesRunesBeforePaying(payment) && (!TryExtractRecycleRunePaymentResourceActions(state, intent.PlayerId,
                    otherChoices, out otherChoices, out _, out recycledRunes)
                || recycledRunes.Count > PendingPowerShortfall(state, payment))
            || !TryPreviewOrderedPaymentResources(state, intent.PlayerId,
                state.RunePools.GetValueOrDefault(intent.PlayerId, RunePool.Empty),
                choices.Where(c => IsTapRunePaymentResourceActionId(c) || IsRecycleRunePaymentResourceActionId(c)).ToArray(), out _))
            return RejectWithCorePrompts(state, "所选资源动作无法用于本次支付。", ErrorCodes.InvalidTarget);

        // Stage resource acquisition together with the existing payment resolver. A failed
        // choice or payment returns the original state, including unexhausted runes.
        var zones = state.PlayerZones.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        var cards = state.CardObjects.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        var locations = state.ObjectLocations.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        var resourceEvents = new List<GameEvent>();
        var pools = ApplyTapRunePaymentResourceActions(state.RunePools, zones, cards, intent.PlayerId,
            tappedRunes, resourceEvents, payment.PaymentWindow, payment.PaymentId);
        pools = ApplyRecycleRunePaymentResourceActions(pools, zones, cards, locations, intent.PlayerId,
            recycledRunes, resourceEvents, payment.PaymentWindow, payment.PaymentId);
        var staged = state with { PlayerZones = zones, CardObjects = cards, ObjectLocations = locations, RunePools = pools };
        var result = ResolvePendingPayCost(staged, intent, payment, payment.PaymentId, payment.PaymentWindow, otherChoices);
        if (!result.Accepted)
            return RejectWithCorePrompts(state, result.ErrorMessage ?? "支付失败。", result.ErrorCode ?? ErrorCodes.InvalidTarget);

        var events = result.Events.Select(e =>
        {
            if (e.Kind != "COST_PAID") return e;
            var payload = new Dictionary<string, object?>(e.Payload, StringComparer.Ordinal)
            {
                ["paymentChoiceIds"] = choices.ToArray(),
                ["tappedRuneObjectIds"] = tappedRunes.ToArray(),
                ["paymentResourceActions"] = choices.Where(c => IsTapRunePaymentResourceActionId(c)
                    || IsRecycleRunePaymentResourceActionId(c)).ToArray()
            };
            if (recycledRunes.Count > 0) payload["recycledRuneObjectIds"] = recycledRunes.ToArray();
            return e with { Payload = payload };
        });
        return result with { Events = resourceEvents.Concat(events).ToArray() };
    }

    private static bool TryExtractTapRunePaymentResourceActions(
        MatchState state,
        string playerId,
        IReadOnlyList<string> normalizedOptionalCosts,
        out IReadOnlyList<string> behaviorOptionalCosts,
        out IReadOnlyList<string> paymentResourceActions,
        out IReadOnlyList<string> tappedRuneObjectIds)
    {
        var behaviorCosts = new List<string>();
        var paymentActions = new List<string>();
        var runeObjectIds = new List<string>();
        var seenRuneObjectIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var optionalCost in normalizedOptionalCosts)
        {
            if (TryParseTapRunePaymentOptionalCost(optionalCost, out var runeObjectId))
            {
                if (!seenRuneObjectIds.Add(runeObjectId)
                    || !CanTapRuneForPayment(state, playerId, runeObjectId))
                {
                    behaviorOptionalCosts = [];
                    paymentResourceActions = [];
                    tappedRuneObjectIds = [];
                    return false;
                }

                paymentActions.Add(optionalCost);
                runeObjectIds.Add(runeObjectId);
                continue;
            }

            if (optionalCost.StartsWith(TapRunePaymentOptionalCostPrefix, StringComparison.Ordinal))
            {
                behaviorOptionalCosts = [];
                paymentResourceActions = [];
                tappedRuneObjectIds = [];
                return false;
            }

            behaviorCosts.Add(optionalCost);
        }

        var currentPool = state.RunePools.GetValueOrDefault(playerId, RunePool.Empty);
        if (!currentPool.HasSupportedAmounts
            || runeObjectIds.Count > int.MaxValue - currentPool.TotalStoredMana)
        {
            behaviorOptionalCosts = [];
            paymentResourceActions = [];
            tappedRuneObjectIds = [];
            return false;
        }

        behaviorOptionalCosts = behaviorCosts;
        paymentResourceActions = paymentActions;
        tappedRuneObjectIds = runeObjectIds;
        return true;
    }

    private static string ParseTapRunePaymentObjectId(string actionId)
    {
        return TryParseTapRunePaymentOptionalCost(actionId, out var objectId) ? objectId : string.Empty;
    }

    private static bool TryParseTapRunePaymentOptionalCost(
        string optionalCost,
        out string runeObjectId)
    {
        runeObjectId = string.Empty;
        if (string.IsNullOrWhiteSpace(optionalCost)
            || !optionalCost.StartsWith(TapRunePaymentOptionalCostPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        runeObjectId = optionalCost[TapRunePaymentOptionalCostPrefix.Length..].Trim();
        return !string.IsNullOrWhiteSpace(runeObjectId);
    }

    private static bool IsTapRunePaymentResourceActionId(string choiceId)
    {
        return choiceId.StartsWith(TapRunePaymentOptionalCostPrefix, StringComparison.Ordinal);
    }

    private static bool CanTapRuneForPayment(
        MatchState state,
        string playerId,
        string runeObjectId)
    {
        return state.PlayerZones.TryGetValue(playerId, out var zones)
            && zones.Base.Contains(runeObjectId, StringComparer.Ordinal)
            && state.CardObjects.TryGetValue(runeObjectId, out var runeState)
            && runeState.Tags.Contains(CardObjectTags.RuneCard, StringComparer.Ordinal)
            && SourceObjectControlledByPlayerOrLegacyOwned(runeState, playerId)
            && !runeState.IsFaceDown
            && !runeState.IsExhausted
            && !string.IsNullOrWhiteSpace(runeState.CardNo);
    }

    internal static IReadOnlyList<string> TapRunePaymentResourceActionIds(MatchState state, string playerId)
    {
        var pool = state.RunePools.GetValueOrDefault(playerId, RunePool.Empty);
        if (!pool.HasSupportedAmounts || pool.TotalStoredMana >= int.MaxValue
            || !state.PlayerZones.TryGetValue(playerId, out var zones))
        {
            return [];
        }

        var capacity = int.MaxValue - pool.TotalStoredMana;
        return zones.Base
            .Where(id => CanTapRuneForPayment(state, playerId, id))
            .Take(capacity)
            .Select(id => TapRunePaymentOptionalCostPrefix + id)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    private static RunePool ApplyTapRunePaymentToPool(
        RunePool currentPool,
        IReadOnlyList<string> tappedRuneObjectIds)
    {
        var mana = checked(currentPool.Mana + tappedRuneObjectIds.Count);
        return currentPool with { Mana = mana };
    }

    private static Dictionary<string, RunePool> ApplyTapRunePaymentResourceActions(
        IReadOnlyDictionary<string, RunePool> currentRunePools,
        Dictionary<string, PlayerZones> playerZones,
        Dictionary<string, CardObjectState> cardObjects,
        string playerId,
        IReadOnlyList<string> tappedRuneObjectIds,
        List<GameEvent> events,
        string paymentWindow,
        string? paymentId)
    {
        var runePools = currentRunePools.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        if (tappedRuneObjectIds.Count == 0)
        {
            return runePools;
        }

        var currentPool = runePools.GetValueOrDefault(playerId, RunePool.Empty);
        foreach (var runeObjectId in tappedRuneObjectIds)
        {
            if (!playerZones.TryGetValue(playerId, out var zones)
                || !zones.Base.Contains(runeObjectId, StringComparer.Ordinal)
                || !cardObjects.TryGetValue(runeObjectId, out var runeState)
                || !runeState.Tags.Contains(CardObjectTags.RuneCard, StringComparer.Ordinal)
                || !SourceObjectControlledByPlayerOrLegacyOwned(runeState, playerId)
                || runeState.IsFaceDown
                || runeState.IsExhausted
                || string.IsNullOrWhiteSpace(runeState.CardNo))
            {
                throw new InvalidOperationException("Validated rune payment source is unavailable.");
            }

            cardObjects[runeObjectId] = runeState with { IsExhausted = true };
            currentPool = currentPool with { Mana = checked(currentPool.Mana + BasicRuneTapManaGain) };
            runePools[playerId] = currentPool;
            events.Add(new GameEvent(
                "RUNE_TAPPED",
                $"{playerId} 横置符文获得 1 点法力",
                new Dictionary<string, object?>
                {
                    ["playerId"] = playerId,
                    ["sourceObjectId"] = runeObjectId,
                    ["cardNo"] = runeState.CardNo,
                    ["abilityId"] = BasicRuneTapAbilityId,
                    ["mana"] = BasicRuneTapManaGain,
                    ["manaAfter"] = currentPool.Mana,
                    ["paymentWindow"] = paymentWindow,
                    ["paymentId"] = paymentId
                }));
            events.Add(new GameEvent(
                "MANA_GAINED",
                $"{playerId} 通过支付资源动作获得 1 点法力",
                new Dictionary<string, object?>
                {
                    ["playerId"] = playerId,
                    ["sourceObjectId"] = runeObjectId,
                    ["abilityId"] = BasicRuneTapAbilityId,
                    ["mana"] = BasicRuneTapManaGain,
                    ["manaAfter"] = currentPool.Mana,
                    ["paymentWindow"] = paymentWindow,
                    ["paymentId"] = paymentId
                }));
        }

        return runePools;
    }

    private static bool TryPreviewOrderedPaymentResources(MatchState state, string player,
        RunePool current, IReadOnlyList<string> actions, out RunePool remaining)
    {
        remaining = current;
        var tapped = new HashSet<string>(StringComparer.Ordinal);
        var recycled = new HashSet<string>(StringComparer.Ordinal);
        foreach (var action in actions)
        {
            if (TryParseTapRunePaymentOptionalCost(action, out var tapRune))
            {
                if (!remaining.HasSupportedAmounts || remaining.TotalStoredMana == int.MaxValue
                    || recycled.Contains(tapRune) || !tapped.Add(tapRune)
                    || !CanTapRuneForPayment(state, player, tapRune)) return false;
                remaining = ApplyTapRunePaymentToPool(remaining, [tapRune]);
                if (!remaining.HasSupportedAmounts) return false;
            }
            else if (TryParseRecycleRunePaymentOptionalCost(action, out var rune))
            {
                if (!remaining.HasSupportedAmounts || remaining.TotalStoredPower == int.MaxValue
                    || !recycled.Add(rune) || !CanRecycleRuneForPayment(state, player, rune)) return false;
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

    private static bool TryApplyOrderedPaymentResources(MatchState state, string player,
        IReadOnlyList<string> actions, Dictionary<string, PlayerZones> zones,
        ref Dictionary<string, CardObjectState> cards, Dictionary<string, ObjectLocationState> locations,
        ref Dictionary<string, RunePool> pools, List<GameEvent> events, string window, string paymentId)
    {
        foreach (var action in actions)
        {
            if (TryParseTapRunePaymentOptionalCost(action, out var tapRune))
            {
                var pool = pools.GetValueOrDefault(player, RunePool.Empty);
                if (!pool.HasSupportedAmounts || pool.TotalStoredMana == int.MaxValue
                    || !CanTapRuneForPayment(state with { PlayerZones = zones, CardObjects = cards }, player, tapRune)) return false;
                pools = ApplyTapRunePaymentResourceActions(pools, zones, cards, player,
                    [tapRune], events, window, paymentId);
            }
            else if (TryParseRecycleRunePaymentOptionalCost(action, out var rune))
            {
                var pool = pools.GetValueOrDefault(player, RunePool.Empty);
                if (!pool.HasSupportedAmounts || pool.TotalStoredPower == int.MaxValue
                    || !CanRecycleRuneForPayment(state with { PlayerZones = zones, CardObjects = cards }, player, rune)) return false;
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

}
