using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;

internal sealed partial class RuleAudit
{
    private GameCommand declaration = null!;
    private (string Id, IReadOnlyDictionary<string, object?> Cost)? quotedWindow;

    public void PaymentStep(int game, MatchState prior, string player, GameCommand command, ResolutionResult result)
    {
        declaration = command;
        Step(game, prior, player, command, result);
        // CN 164.2: basic runes emit their own activation events, including when paid inline.
        foreach (var e in result.Events.Where(e => e.Kind is "RUNE_TAPPED" or "RUNE_RECYCLED"))
            CountCard(e.Kind == "RUNE_TAPPED" ? "runeTap" : "runeRecycle", Text(e, "cardNo"));
        if (prior.TurnNumber != after.TurnNumber) return;
        // 185.2.a, 350.2. A token can be the first permanent played
        // here even though no corresponding CARD_PLAYED event exists.
        foreach (var e in result.Events.Where(e => e.Kind is "UNIT_TOKEN_CREATED" or "EQUIPMENT_TOKEN_CREATED"))
        {
            if (Text(e,"playerId") is not { } p) continue;
            // Ornn’s Forge explicitly excludes tokens from its own discount.
            if (Text(e,"destinationZone") != "BATTLEFIELD") continue;
            playedHere.Add(p);
            if (p == prior.TurnPlayerId && (Text(e,"battlefieldObjectId") ?? Text(e,"battlefieldId")) is { } field)
                usedSites.Add(field);
        }
    }

    private static readonly string[] Domains = ["red", "orange", "yellow", "green", "blue", "purple"];
    private static readonly IReadOnlyDictionary<string, int> NoColors = new Dictionary<string, int>();
    private static IReadOnlyDictionary<string, int> Map(GameEvent e, string key) =>
        e.Payload.GetValueOrDefault(key) as IReadOnlyDictionary<string, int> ?? NoColors;
    private static int ManaFee(GameEvent e) => Number(e, e.Payload.ContainsKey("totalManaCost") ? "totalManaCost" : "mana");
    private static int PowerFee(GameEvent e) => Number(e, e.Payload.ContainsKey("totalPowerCost") ? "totalPowerCost" : "power");
    private static bool SameAmounts(IReadOnlyDictionary<string, int> a, IReadOnlyDictionary<string, int> b) =>
        a.Keys.Union(b.Keys).All(k => a.GetValueOrDefault(k) == b.GetValueOrDefault(k));

    // Freeze the relevant values before the call. Comparing two references to the
    // same mutated object would miss an in-place change on a rejected attempt.
    private static byte[] Position(MatchState state) => JsonSerializer.SerializeToUtf8Bytes(new {
        state.RunePools, state.PlayerExperience, state.PlayerZones,
        locations = state.ObjectLocations.OrderBy(p => p.Key, StringComparer.Ordinal),
        resources = state.CardObjects.Values.Where(c => c.IsExhausted || c.IsFaceDown)
            .OrderBy(c => c.ObjectId, StringComparer.Ordinal).Select(c => new { c.ObjectId, c.IsExhausted, c.IsFaceDown })
    });

    internal Action<ResolutionResult> InspectPayment(MatchState state, ActionPromptDto prompt,
        GameCommand command, PlayCostQuoteDto? quote)
    {
        var frozen = Position(state);
        return result =>
        {
            context = $"t{state.TurnNumber}/{steps+1}/{command.CmdType}";
            events = result.Events;
            if (command is PlayCardCommand attempt)
                CountCard(result.Accepted ? "legal" : result.ErrorCode switch
                {
                    ErrorCodes.InsufficientCost => "unfunded",
                    ErrorCodes.InvalidTarget => "invalidTarget",
                    _ => "otherRejection"
                }, attempt.CardNo);
            if (!result.Accepted)
            {
                Check("payRejected", frozen.AsSpan().SequenceEqual(Position(result.State))
                    && frozen.AsSpan().SequenceEqual(Position(state)) && !Has("COST_PAID"));
            }
            // 358.5, 405.2. Declining is itself legal. A resumed parent may
            // immediately move a card or settle a different bill.
            else if (command is RefusePlayPaymentCommand or PayCostCommand { PaymentChoiceIds: ["DECLINE" or "UNABLE_TO_PAY"] })
            {
                var id = state.PendingPayment?.PaymentId;
                Check("payDecline", !events.Any(e => e.Kind == "COST_PAID" && id != null && Text(e, "paymentId") == id));
                if (events.All(e => e.Kind is "PAYMENT_DECLINED" or "PAYMENT_CANCELLED" or "RULE_CHOICE_REQUESTED"
                    or "TRIGGER_PAYMENT_DECLINED" or "PAYMENT_WINDOW_CLOSED" or "EFFECT_PLAY_PAYMENT_REFUSED"
                    or "PAYMENT_REQUESTED" or "EFFECT_PLAY_DECLINED" or "STACK_ITEM_RESOLVED"))
                    Check("payCancelUnchanged", frozen.AsSpan().SequenceEqual(Position(result.State)));
            }

            if (command is PlayCardCommand play && quote is { IsValid: true, RequiresTargetSelection: false, Cost: { } cost })
                Quote(state, prompt.PlayerId, play, quote, cost, result);
            if (result.Accepted && command is ActivateAbilityCommand or AssembleEquipmentCommand or LegendActCommand)
                SkillQuote(command,prompt);
            if (result.Accepted && command is PayCostCommand && state.PendingPayment is { } bill)
            {
                // A follow-up choice can publish the original payment. Its own prompt quotes only the choice.
                if (state.PendingRuleChoice is null)
                {
                    var metadata = prompt.Candidates?.FirstOrDefault(c => c.Action == command.CmdType)?.Metadata;
                    quotedWindow = metadata?.GetValueOrDefault("paymentId") is string id
                        && metadata.GetValueOrDefault("cost") is IReadOnlyDictionary<string, object?> costView
                        ? (id, costView) : null;
                }
                foreach (var e in events.Where(e => e.Kind == "COST_PAID" && Text(e,"paymentId") == bill.PaymentId))
                {
                    if (quotedWindow is not { } original || original.Id != bill.PaymentId)
                    {
                        Check("payWindowQuote", false, bill.PaymentWindow + " missing quote");
                        continue;
                    }
                    var view = original.Cost;
                    var typed = view["powerByTrait"] as IReadOnlyDictionary<string,int> ?? NoColors;
                    // A trigger cost includes its colors. The ordinary payment
                    // and target-tax windows list them beside generic power.
                    var power = Convert.ToInt32(view["power"]);
                    if (bill.PaymentWindow != "TRIGGER_COST_CONFIRMATION")
                        power += typed.Values.Sum();
                    Check("payWindowQuote", ManaFee(e) == Convert.ToInt32(view["mana"]) && PowerFee(e) == power
                        && SameAmounts(typed, Map(e,"powerByTrait"))
                        && Number(e,"experienceCost") == Convert.ToInt32(view.GetValueOrDefault("experience")), bill.PaymentWindow);
                }
            }
        };
    }

    private void Quote(MatchState state, string player, PlayCardCommand play, PlayCostQuoteDto quote,
        PlayCostBreakdownDto cost, ResolutionResult result)
    {
        // CN 135.2.e.5. First reserve a matching source for every fixed
        // requirement. A wildcard used for a deficit cannot be spent again.
        var missing = cost.PowerByTrait.Sum(t => Math.Max(0, t.Value - cost.AvailablePowerByTrait.GetValueOrDefault(t.Key)));
        var power = cost.GenericPower + cost.PowerByTrait.Values.Sum();
        var deficit = Math.Max(0, Math.Max(missing, power - cost.AvailablePowerByTrait.Values.Sum()) - cost.AvailableRainbowPower);
        Check("payQuoteDeficit", deficit == cost.MissingPower && Math.Max(0, cost.Mana - cost.AvailableMana) == cost.MissingMana);
        var resources = deficit == 0 && cost.Mana <= cost.AvailableMana && cost.Experience <= state.PlayerExperience.GetValueOrDefault(player);
        var options = play.OptionalCosts ?? [];
        Check("payQuoteXp", cost.MissingExperience == Math.Max(0,cost.Experience - state.PlayerExperience.GetValueOrDefault(player)));
        if (cards.TryGetValue(play.CardNo,out var card) && state.RunePools.TryGetValue(player,out var pool)
            && !options.Any(c => c.StartsWith("ACTIVATE_") || c.StartsWith("LEGEND_") || c.StartsWith("RESOURCE_"))
            && cost.PaymentResourceActions == null)
        {
            var unit = card.CardCategoryNameList.Any(t => t is "英雄单位" or "单位");
            var spell = card.CardCategoryName is "法术" or "专属法术";
            var equipment = card.CardCategoryNameList.Any(t => t is "装备" or "专属装备");
            var mana = pool.Mana + (spell ? pool.SpellOnlyMana : 0) + (unit ? pool.UnitPlayOrUnitAbilityOnlyMana : 0)
                + (state.TurnWindow.IsSpellDuel ? pool.DuelOnlyMana : 0);
            var wildcard = pool.Power + (spell ? pool.SpellOnlyPower : 0) + (equipment ? pool.EquipmentOnlyPower : 0)
                + (unit || equipment ? pool.UnitOrEquipmentPlayOnlyPower : 0);
            var typed = new Dictionary<string,int>(pool.PowerByTrait);
            foreach (var option in options)
            {
                if (option.StartsWith("TAP_RUNE:")) mana++;
                const string lux = "LUX_SPELL_ONLY_RESOURCE:";
                if (option.StartsWith(lux) && state.CardObjects.TryGetValue(option[lux.Length..],out var skill))
                {
                    var text = Printed(skill);
                    Check("paySpellSource", spell && !skill.IsExhausted && skill.ControllerId == player
                        && text.Contains("用于打出法术"));
                    if (spell) mana += Symbols(text,"获得")?.Mana ?? 0;
                }
                if (option.StartsWith("RECYCLE_RUNE:") && state.CardObjects.TryGetValue(option[13..],out var rune)
                    && cards.TryGetValue(rune.CardNo ?? "",out var face))
                {
                    var trait = Trait(face);
                    typed[trait] = typed.GetValueOrDefault(trait) + 1;
                }
            }
            Check("payQuoteSources", mana == cost.AvailableMana && wildcard == cost.AvailableRainbowPower
                && SameAmounts(typed,cost.AvailablePowerByTrait), $"{mana}/{cost.AvailableMana} {wildcard}/{cost.AvailableRainbowPower}");
        }
        foreach (var option in options.Where(c => c.StartsWith("POWER_SPEND:") || c.StartsWith("POWER_SOURCE:") || c.StartsWith("MANA_SOURCE:")))
        {
            var selection = Allocation(option);
            if (option.StartsWith("POWER_SPEND:"))
            {
                var rainbow = selection.GetValueOrDefault("A");
                resources &= selection.Values.Sum() == power && rainbow <= cost.AvailableRainbowPower
                    && selection.All(t => t.Key == "A" || t.Value <= cost.AvailablePowerByTrait.GetValueOrDefault(t.Key))
                    && cost.PowerByTrait.Sum(t => Math.Max(0,t.Value - selection.GetValueOrDefault(t.Key))) <= rainbow;
            }
            else if (option.StartsWith("POWER_SOURCE:"))
                resources &= selection.All(t => t.Value <= (cost.AvailableWildcardSources ?? NoColors).GetValueOrDefault(t.Key));
            else
            {
                var limits = ManaPool(state.RunePools[player]);
                limits[Ordinary] = cost.AvailableMana - cost.AvailableUnitPlayOrUnitAbilityOnlyMana
                    - cost.AvailableSpellOnlyMana - cost.AvailableDuelOnlyMana;
                limits[Spell] = cost.AvailableSpellOnlyMana;
                limits[Duel] = cost.AvailableDuelOnlyMana;
                limits[UnitMana] = cost.AvailableUnitPlayOrUnitAbilityOnlyMana;
                resources &= selection.Values.Sum() == cost.Mana && selection.All(t => t.Value <= limits.GetValueOrDefault(t.Key));
            }
        }
        Check("payQuoteFunds", resources == quote.CanPay, quote.ErrorCode ?? "");
        if (quote.CanPay || result.Accepted || result.ErrorCode == ErrorCodes.InsufficientCost)
            Check(quote.CanPay ? "payQuoteYes" : "payQuoteNo", quote.CanPay == result.Accepted, result.ErrorCode ?? "");
        else Sample("paymentOtherRejection");
        if (!result.Accepted) return;
        var receipts = events.Where(e => e.Kind == "COST_PAID" && Text(e,"paymentWindow") == "PLAY_CARD"
            && Text(e,"sourceObjectId") == play.SourceObjectId).ToArray();
        if (events.Any(e => e.Kind == "CARD_PLAYED" && Text(e,"sourceObjectId") == play.SourceObjectId))
            Check("payQuoteReceipt", receipts.Length == 1);
        foreach (var e in receipts)
        {
            Check("payQuotePrice", cost.Mana == ManaFee(e) && power == PowerFee(e)
                && SameAmounts(cost.PowerByTrait, Map(e,"powerByTrait")) && cost.Experience == Number(e,"experienceCost"));
            if (cost.RemainingPowerByTrait is { } left)
                Check("payQuoteRemainder", SameAmounts(left, Map(e,"remainingPowerByTrait"))
                    && cost.RemainingMana == Number(e,"remainingMana")
                        + (cost.AvailableDuelOnlyMana > 0 ? Number(e,"remainingDuelOnlyMana") : 0)
                        + (cost.AvailableSpellOnlyMana > 0 ? Number(e,"remainingSpellOnlyMana") : 0)
                        + (cost.AvailableUnitPlayOrUnitAbilityOnlyMana > 0 ? Number(e,"remainingUnitPlayOrUnitAbilityOnlyMana") : 0)
                    && (cost.RemainingOrdinaryMana == null || cost.RemainingOrdinaryMana == Number(e,"remainingMana")));
        }
    }

    private void SkillQuote(GameCommand command, ActionPromptDto prompt)
    {
        (string id, string? ability, IReadOnlyList<string> targets, IReadOnlyList<string> options) = command switch
        {
            AssembleEquipmentCommand c => (c.SourceObjectId,null,[c.TargetObjectId],c.OptionalCosts ?? []),
            ActivateAbilityCommand c => (c.SourceObjectId,c.AbilityId,c.TargetObjectIds,c.OptionalCosts ?? []),
            LegendActCommand c => (c.SourceObjectId,c.AbilityId,c.TargetObjectIds,c.OptionalCosts ?? []),
            _ => throw new ArgumentException()
        };
        if (prompt.Candidates?.FirstOrDefault(c => c.Action == command.CmdType)?.Metadata?.GetValueOrDefault("sourceRequirements")
            is not IEnumerable<IReadOnlyDictionary<string,object?>> rows) return;
        var matching = rows.Where(r => r.GetValueOrDefault("sourceObjectId") as string == id
            && (ability == null || r.GetValueOrDefault("abilityId") as string == ability)).ToArray();
        if (matching.Length != 1 || options.Any(c => c.StartsWith("EXHAUST_FRIENDLY_UNIT:"))) return;
        var row = matching[0];
        if (row.ContainsKey("costsByChoice") || !row.ContainsKey("manaCost")) return;
        IReadOnlyDictionary<string,int> Values(string key) => row.GetValueOrDefault(key) as IReadOnlyDictionary<string,int> ?? NoColors;
        var mana = Convert.ToInt32(row["manaCost"]);
        if (targets.Count == 1 && Values("manaCostByTargetObjectId").TryGetValue(targets[0],out var amount)) mana = amount;
        var typed = Values("powerCostByTrait");
        var power = Convert.ToInt32(row.GetValueOrDefault("powerCost"))
            + (command is AssembleEquipmentCommand ? 0 : typed.Values.Sum())
            + targets.Sum(t => Values("spellshieldTaxPowerByTargetObjectId").GetValueOrDefault(t));
        foreach (var e in events.Where(e => e.Kind == "COST_PAID" && Text(e,"sourceObjectId") == id
            && (ability == null || Text(e,"abilityId") == ability)))
            Check("paySkillQuote", ManaFee(e) == mana && PowerFee(e) == power && SameAmounts(typed,Map(e,"powerByTrait")),
                $"{Text(e,"paymentWindow")} {ManaFee(e)}+{PowerFee(e)}/{mana}+{power}");
    }
}
