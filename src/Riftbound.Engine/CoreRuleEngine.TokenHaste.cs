using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    // CN805 / DOC14p19: this is the unborn unit's optional cost, independent
    // of its parent instruction. Each token has its own decision and payment.
    private static bool ChooseTokenHaste(MatchState state, string player, string parentSource,
        CardObjectState token, Dictionary<string, PlayerZones> zones, Dictionary<string, CardObjectState> cards,
        Dictionary<string, RunePool> pools, List<GameEvent> events)
    {
        if (!HasNextUnitHasteGrant(state, player)
            && !HasOutsideHandHasteGrant(ReplacementResourceContext(state, zones, cards, pools, player), player)) return false;
        return ChooseUnitHaste(state, player, token, zones, cards, pools, events, parentSource);
    }

    private static bool ChooseUnitHaste(MatchState state, string player, CardObjectState unit,
        Dictionary<string, PlayerZones> zones, Dictionary<string, CardObjectState> cards,
        Dictionary<string, RunePool> pools, List<GameEvent> events, string? tokenParent = null)
    {
        var fromHand = tokenParent is null;
        var kind = fromHand ? "UNIT_HASTE_PAYMENT" : "TOKEN_HASTE_PAYMENT";
        var traits = PrintedPowerCostRules.ForCard(unit.CardNo ?? "").Traits;
        var reason = $"即将打出{OfficialCardSourceIdentityGroups.DisplayName(unit.CardNo ?? "")}：可额外支付 1 法力和 1 符能，以活跃状态进场。";
        while (true)
        {
            var context = ReplacementResourceContext(state, zones, cards, pools, player);
            var pool = pools.GetValueOrDefault(player) ?? RunePool.Empty;
            var options = new List<RuleChoiceOption> { new("DECLINE", "不支付急速费用，按原状态进场") };
            // CN 356.4.c / 805: the same optional-cost reductions and restricted pools apply to every unit.
            var reducers = OptionalCostReducers(context, player, unit.ObjectId);
            var prices = OptionalCostPriceVariants(new(HasteOptionalCostNames.HasteReady, 1, 1, new Dictionary<string, int>()), reducers.Count, 0);
            var available = PaymentCostRules.PowerPoolForPurpose(pool, PowerPaymentPurpose.PlayUnit);
            var mana = PaymentCostRules.AvailableMana(pool, ManaPaymentPurpose.PlayUnit, context);
            foreach (var price in prices.Where(price => price.Mana <= mana))
            {
                if (price.GenericPower == 0)
                {
                    options.Add(price.Mana == 0 ? new("PAY:FREE", "选择急速，减免后免费") : new("PAY:MANA_ONLY", "支付急速：1 法力"));
                    continue;
                }
                var label = price.Mana == 0 ? "支付急速：1 点" : "支付急速：1 法力和 1 点";
                if (available.Power > 0 && traits.Count == 0) options.Add(new("PAY:ANY", label + "通用符能"));
                var colors = pool.PowerByTrait.Where(t => t.Value > 0 && (traits.Count == 0 || traits.Contains(t.Key))).Select(t => t.Key);
                if (available.Power > 0) colors = colors.Union(traits);
                foreach (var trait in colors.Order(StringComparer.Ordinal))
                    options.Add(new("PAY:TRAIT:" + trait, label + RuneTraitLabel(trait) + "符能"));
            }
            var runes = zones[player].Base.Where(id => cards.TryGetValue(id, out var card)
                && card.Tags.Contains(CardObjectTags.RuneCard) && !card.IsFaceDown
                && SourceObjectControlledByPlayerOrLegacyOwned(card, player) && TryGetRuneTrait(card, out _))
                .Order(StringComparer.Ordinal).ToArray();
            foreach (var rune in runes)
            {
                if (!cards[rune].IsExhausted && CanGainSpellOnlyMana(pool, 1)) options.Add(new("TAP_RUNE:" + rune, "横置符文，获得 1 法力，之后继续选择", [rune]));
                if (pool.HasSupportedAmounts && (long)pool.TotalStoredPower + 1 <= int.MaxValue)
                    options.Add(new("RECYCLE_RUNE:" + rune, "回收符文，获得 1 符能，之后继续选择", [rune]));
            }
            var resources = ReplacementResourceActions(context, player);
            options.AddRange(resources.Select(r => r.Choice));
            var selected = RuleChoices.Value!.Choose(player, fromHand ? DiscardReplacementPublicReason : reason,
                options, powerCost: prices.Min(price => price.GenericPower), kind: kind, preview: context with { PendingPayment = null },
                privateReason: fromHand ? reason : null, manaCost: prices.Min(price => price.Mana));
            if (selected == "DECLINE") return false;
            if (resources.FirstOrDefault(r => r.Choice.Id == selected) is { } resource)
            {
                ApplyReplacementResourceAction(context, zones, cards, pools, player, resource, events); continue;
            }
            if (selected.StartsWith("TAP_RUNE:", StringComparison.Ordinal))
            {
                ApplyRuleChoiceTapRuneResource(context, zones, cards, pools, player, selected[9..], events); continue;
            }
            if (selected.StartsWith("RECYCLE_RUNE:", StringComparison.Ordinal))
            {
                ApplyRuleChoiceRecycleRuneResource(context, zones, cards, pools, player, selected[13..], events, RuleChoiceWindow);
                continue;
            }
            var spentTraits = selected.StartsWith("PAY:TRAIT:", StringComparison.Ordinal)
                ? new Dictionary<string, int> { [selected[10..]] = 1 } : new Dictionary<string, int>();
            var powerPaid = selected is "PAY:MANA_ONLY" or "PAY:FREE" ? 0 : 1;
            var manaPaid = selected == "PAY:FREE" ? 0 : selected == "PAY:MANA_ONLY" ? 1 : prices.Single(price => price.GenericPower == 1).Mana;
            var paymentCapture = fromHand ? null : BeginRuleChoiceResourceStep(context, player, selected);
            var paymentEventStart = events.Count;
            var power = PaymentCostRules.PayPowerCost(pool, selected == "PAY:ANY" ? 1 : 0, spentTraits, PowerPaymentPurpose.PlayUnit);
            pools[player] = PaymentCostRules.SpendMana(power, manaPaid, ManaPaymentPurpose.PlayUnit, context);
            var paymentId = PaymentCostRules.BuildPaymentId(paymentCapture?.Tick ?? RuleChoices.Value!.CompletionTick,
                RuleChoiceWindow, player, unit.ObjectId, reason: kind);
            events.Add(new("COST_PAID", fromHand ? "支付单位急速费用" : "支付指示物急速费用",
                PaymentCostRules.BuildCostPaidPayload(paymentId, RuleChoiceWindow, player, pools, context.PlayerExperience,
                new Dictionary<string, object?> {
                    ["sourceObjectId"] = unit.ObjectId, ["parentSourceObjectId"] = tokenParent,
                    ["mana"] = manaPaid, ["power"] = powerPaid, ["powerByTrait"] = spentTraits,
                    ["optionalCosts"] = new[] { HasteOptionalCostNames.HasteReady }, ["reason"] = kind })));
            CompleteRuleChoiceResourceStep(paymentCapture, context with { RunePools = pools },
                events.Skip(paymentEventStart).ToArray());
            return true;
        }
    }

    private static void AddTokenHastePayload(Dictionary<string, object?> payload, bool paid)
    {
        if (!paid) return;
        payload["hasteReadyOptionalCostPaid"] = true;
        payload["isExhausted"] = false;
    }
}
