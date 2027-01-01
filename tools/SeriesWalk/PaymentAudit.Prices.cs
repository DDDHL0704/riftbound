using System.Text.RegularExpressions;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;

internal sealed partial class RuleAudit
{
    // Keep [A] and [C] distinct until the receipt is compared. For a card
    // with two domains, each [C] can independently use either printed domain.
    private sealed record Part(int Mana, List<string> Symbols);
    private static Part? Symbols(string text, string keyword)
    {
        // The catalog has both {{装配绿色}} and {{装配}}{{绿色}}.
        text = Regex.Replace(text, @"\{\{" + keyword + @"}}((?:\{\{(?:[0-9]+|A|[红蓝黄绿紫橙]色)}})+)",
            match => "{{" + keyword + match.Groups[1].Value.Replace("{{","").Replace("}}","") + "}}");
        var m = Regex.Match(text, @"\{\{" + keyword + @"(\d*)((?:A|[红蓝黄绿紫橙]色)*)}}");
        if (!m.Success || m.Groups[1].Length + m.Groups[2].Length == 0) return null;
        var symbols = Regex.Matches(m.Groups[2].Value,"A|[红蓝黄绿紫橙]色")
            .Select(t => t.Value == "A" ? "A" : RuneTrait.Normalize(t.Value)).ToList();
        return new(m.Groups[1].Length == 0 ? 0 : int.Parse(m.Groups[1].Value), symbols);
    }

    private static string Trait(OfficialCard face)
    {
        var domains = face.CardColorList.Select(RuneTrait.Normalize).Where(Domains.Contains);
        var colors = string.Join("|", domains);
        return colors.Length == 0 ? "A" : colors;
    }

    private static Part PrintedPart(OfficialCard face) =>
        new(face.Energy ?? 0, Enumerable.Repeat(Trait(face), face.ReturnEnergy ?? 0).ToList());

    // A general reduction can remove a symbol, never recolor one. Consume
    // fixed requirements before the more flexible multicolor ones.
    private void CompareSymbols(GameEvent e, string label, List<string> symbols, int reduction)
    {
        var paid = Map(e, "powerByTrait");
        var generic = PowerFee(e) - paid.Values.Sum();
        var remaining = new List<string>(symbols.OrderBy(t => t.Length));
        bool Take(string color)
        {
            int index = remaining.FindIndex(t => t.Split('|').Contains(color));
            if (index < 0) return false;
            remaining.RemoveAt(index);
            return true;
        }
        var ok = PowerFee(e) == Math.Max(0, symbols.Count - reduction) && generic >= 0
            && paid.All(t => t.Value >= 0 && Enumerable.Range(0, t.Value).All(_ => Take(t.Key)))
            && Enumerable.Range(0, generic).All(_ => Take("A"));
        Check(label, ok, $"{Text(e,"paymentWindow")} {Text(e,"cardNo")} {generic}A+{string.Join(",",paid)}/{string.Join(",",symbols)}-{reduction}");
    }

    private static bool Funding(string option) => option.StartsWith("TAP_RUNE:") || option.StartsWith("RECYCLE_RUNE:")
        || option.StartsWith("LUX_SPELL_ONLY_RESOURCE:") || option.StartsWith("LEGEND_RESOURCE:")
        || option.StartsWith("MANA_SOURCE:") || option.StartsWith("POWER_SPEND:") || option.StartsWith("POWER_SOURCE:");

    private static bool KnownOption(string choice, string text) => choice.Split(':')[0] switch {
        "SPELL_MANA_ALTERNATIVE_COST" => choice == "SPELL_MANA_ALTERNATIVE_COST:4:1:blue",
        "HASTE_READY" or "ECHO" or "OPTIONAL_COST_REDUCTION" or "TARGETED_SPELL_REDUCTION"
            or "FLOW_COST" or "PRINTED_POWER" or "STANDBY_REVEAL_0" or "SPEND_POWER" or "SPEND_MANA" => true,
        "EXHAUST_FRIENDLY_UNIT" or "DESTROY_FRIENDLY_POWERFUL_UNIT" or "SHOWCASE" => !text.Contains("费用减少"),
        "DESTROY_FRIENDLY_UNIT" when text.Contains("每用这个方法摧毁一个友方单位") => true,
        "RETURN_FRIENDLY_EQUIPMENT" when text.Contains("若如此做，则我的费用减少{{2}}") => true,
        "DESTROY_FRIENDLY_UNIT" or "DESTROY_FRIENDLY_EQUIPMENT" or "DISCARD_HAND_CARD" or "RETURN_FRIENDLY_UNIT"
            or "RECYCLE_GRAVEYARD_CARD" or "RETURN_FRIENDLY_EQUIPMENT" => !text.Contains("费用减少") && !text.Contains("无视此牌的费用"),
        "BOON_PLAY_COST" => text.Contains("无视此法术的费用"),
        _ => false
    };

    private Part? Components(OfficialCard face, string[] choices, bool reveal, bool flow, bool alternative, int echoDiscount)
    {
        var basis = reveal ? new Part(0, []) : alternative ? new Part(0, ["blue"])
            : flow ? Symbols(face.CardEffect,"流转") : PrintedPart(face);
        if (basis == null) return null;
        if (choices.Any(c => c.StartsWith("BOON_PLAY_COST:"))) basis = new(0, []);
        if (before.PendingEffectPlay?.IgnoreBaseMana == true) basis = basis with { Mana = 0 };
        if (before.PendingEffectPlay?.IgnoreBasePower == true) basis.Symbols.Clear();
        if (choices.FirstOrDefault(c => c.StartsWith("PRINTED_POWER:")) is { } specified)
        {
            var allocation = Allocation(specified);
            Check("payPrintedChoice", allocation.Values.Sum() == basis.Symbols.Count &&
                allocation.All(p => p.Value >= 0 && Trait(face).Split('|').Contains(p.Key)));
            basis = basis with { Symbols = allocation.SelectMany(p => Enumerable.Repeat(p.Key,Math.Max(0,p.Value))).ToList() };
        }
        var extras = new Dictionary<string,Part>();
        if (choices.Any(c => c.StartsWith("SPEND_POWER:") || c.StartsWith("SPEND_MANA:")))
        {
            var printed = Regex.Match(face.CardEffect,@"(?:可以选择|可以|选择)(?:额外)?支付((?:和?\{\{(?:\d+|A|[红蓝黄绿紫橙]色)}})+)");
            if (!printed.Success || Symbols("{{费用}}" + printed.Groups[1].Value.Replace("和",""),"费用") is not { } additional)
                return null;
            extras["ADDITIONAL"] = additional;
        }
        foreach (var choice in choices)
        {
            if (choice.StartsWith("HASTE_READY"))
            {
                var color = choice.Contains(':') ? choice.Split(':')[1] : Trait(face);
                Check("payHasteDomain", color == Trait(face) || Trait(face).Split('|').Contains(color));
                extras["HASTE_READY"] = new(1,[color]);
            }
            if (choice == "ECHO" || choice.StartsWith("ECHO:"))
            {
                var echo = choice.StartsWith("ECHO:SOURCE:") ? new Part(2,["purple"])
                    : choice.StartsWith("ECHO:GRANTED:") || !face.CardEffect.Contains("{{回响")
                        ? PrintedPart(face) : Symbols(face.CardEffect,"回响");
                if (echo == null) return null;
                extras[choice] = echo with { Mana = Math.Max(0, echo.Mana - echoDiscount) };
            }
        }
        // CN 356.4.c. A reduction of one optional cost must stop there.
        var reducers = new HashSet<string>();
        foreach (var reduction in choices.Where(c => c.StartsWith("OPTIONAL_COST_REDUCTION:")))
        {
            var fields = reduction.Split(':');
            var source = Uri.UnescapeDataString(fields[1]);
            var key = Uri.UnescapeDataString(fields[3]);
            if (key == "ADDITIONAL" && extras.Count == 1) key = extras.Keys.Single();
            if (!extras.TryGetValue(key,out var part)) return null;
            var mode = fields[4];
            var valid = reducers.Add(source) && before.CardObjects.TryGetValue(source,out var reducer)
                && Printed(reducer).Contains("其他卡牌的可选额外费用减少");
            if (mode == "MANA") extras[key] = part with { Mana = Math.Max(0, part.Mana - 1) };
            else
            {
                var color = mode == "POWER-any" ? "A" : mode["POWER-".Length..];
                var index = part.Symbols.FindIndex(s => s.Split('|').Contains(color));
                if (index < 0) valid = false;
                else part.Symbols.RemoveAt(index);
            }
            Check("payOptionalReduction", valid);
        }
        return new(basis.Mana + extras.Values.Sum(p => p.Mana),
            [..basis.Symbols, ..extras.Values.SelectMany(p => p.Symbols)]);
    }

    private void SkillPrice(GameEvent e, string id, string? window)
    {
        if (window is "HIDE_CARD" or "TRIGGER_TARGET_COST")
        {
            CompareSymbols(e, "payAnyOnly", Enumerable.Repeat("A",PowerFee(e)).ToList(), 0);
            return;
        }
        if (window is "ACTIVATE_ABILITY" or "LEGEND_ACT" or "TRIGGER_COST_CONFIRMATION" or "TRIGGER_PAYMENT")
        {
            if (!before.CardObjects.TryGetValue(id,out var source)) return;
            var text = Printed(source);
            var activation = window is "ACTIVATE_ABILITY" or "LEGEND_ACT";
            Part part;
            // An ability granted to a legend has its own cost, independent of the legend's printed ability.
            if (declaration is ActivateAbilityCommand use && use.SourceObjectId == id
                && after.StackItems.LastOrDefault(i => i.SourceObjectId == id && i.TargetedPowerAbility?.AbilityId == use.AbilityId)
                    ?.TargetedPowerAbility?.Grant is { } grant)
            {
                var provider = grant.Origin?.CardNo ?? before.CardObjects.GetValueOrDefault(grant.Source.ObjectId)?.CardNo;
                var printed = cards.GetValueOrDefault(provider ?? "")?.CardEffect ?? "";
                if (!printed.Contains("具有“{{T}}：") && !printed.Contains("具有“{{横置}}：")) return;
                Sample("grantedTapPrice");
                part = new(0, []);
            }
            else
            {
                if (activation && (source.AttachedRuleText != null || text.Contains("{{强化")
                    || text.Contains("{{装配") || text.Contains("费用减少"))) return;
                // A unique, literal price on the cost side of the colon. Never
                // count a later instruction to pay as an activation fee.
                const string tokens = @"((?:和?\{\{(?:[0-9]+|A|[红蓝黄绿紫橙]色)}})+)";
                var matches = Regex.Matches(text,"支付" + tokens + (activation ? @"(?=[^。；：\n]*：)" : ""));
                if (matches.Count != 1) return;
                part = Symbols("{{费用}}" + matches[0].Groups[1].Value.Replace("和",""),"费用")!;
            }
            IReadOnlyList<string> targets = declaration switch {
                ActivateAbilityCommand a when a.SourceObjectId == id => a.TargetObjectIds,
                LegendActCommand a when a.SourceObjectId == id => a.TargetObjectIds,
                // Trigger targets were chosen before this payment command.
                _ when !activation && before.PendingPayment is { } bill && bill.PaymentId == Text(e, "paymentId")
                    => before.StackItems.FirstOrDefault(s => s.StackItemId == bill.ResolvingStackItemId
                        && s.SourceObjectId == id)?.TargetObjectIds ?? [],
                _ => []
            };
            if (Shield(Text(e,"playerId") ?? "",targets) is not int tax) return;
            part.Symbols.AddRange(Enumerable.Repeat("A", tax));
            Check("paySkillMana", ManaFee(e) == part.Mana, window);
            // For an explicit legend allocation the nested receipt names
            // the actual debits, not the two [A] requirements. The ledger
            // checks those colors against separate pool movements.
            if (window == "LEGEND_ACT" && part.Symbols.All(t => t == "A"))
            {
                Check("payLegendAny",PowerFee(e) == part.Symbols.Count);
                var options = declaration switch {
                    PlayCardCommand c => c.OptionalCosts, ActivateAbilityCommand c => c.OptionalCosts,
                    LegendActCommand c => c.OptionalCosts, _ => null
                };
                var allocation = options?.FirstOrDefault(c => c.StartsWith("LEGEND_RESOURCE:") && c.Contains(":POWER_SPEND:")
                    || declaration is LegendActCommand && c.StartsWith("POWER_SPEND:"));
                if (allocation != null)
                {
                    var selected = Allocation(allocation[allocation.IndexOf("POWER_SPEND:",StringComparison.Ordinal)..]);
                    selected.Remove("A",out var rainbow);
                    Check("payLegendAllocation", rainbow == Number(e,"genericPower") && SameAmounts(selected,Map(e,"powerByTrait")));
                }
            }
            else CompareSymbols(e,"paySkillColors",part.Symbols,0);
            return;
        }
        var tempered = window == "TEMPERED_EQUIPMENT_PAYMENT";
        if (tempered || window == "ASSEMBLE_EQUIPMENT")
        {
            var gearId = tempered ? Text(e,"equipmentObjectId") : id;
            if (!before.CardObjects.TryGetValue(gearId ?? "",out var gear)) return;
            var text = Printed(gear);
            var cost = Symbols(text,"装配");
            if (cost == null || Choices(e).Any(c => c.Contains("EXHAUST"))) return;
            var mana = cost.Mana;
            if (text.Contains("所选单位的战力"))
            {
                var target = tempered ? id : (declaration as AssembleEquipmentCommand)?.TargetObjectId;
                if (!calculated.TryGetValue(target ?? "",out var might)) return;
                mana = Math.Max(0, mana - might);
            }
            Check("payEquipMana", ManaFee(e) == mana);
            CompareSymbols(e, tempered ? "payTempered" : "payEquip", cost.Symbols, tempered ? 1 : 0);
        }
    }
}
