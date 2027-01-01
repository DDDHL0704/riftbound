using System.Text.RegularExpressions;
using Riftbound.Contracts;
using Riftbound.Engine;

internal sealed partial class RuleAudit
{
    // Separate counters for fungible resources, the six domains, and each
    // restricted source. No default order of spending is assumed.
    private const string Ordinary = "UNRESTRICTED", Spell = "SPELL_ONLY", Duel = "DUEL_ONLY",
        Equipment = "EQUIPMENT_ONLY", Permanent = "UNIT_OR_EQUIPMENT_PLAY_ONLY",
        UnitMana = "UNIT_PLAY_OR_UNIT_ABILITY_ONLY";

    private static Dictionary<string,int> ManaPool(RunePool p) => new() {
        [Ordinary] = p.Mana, [Spell] = p.SpellOnlyMana, [Duel] = p.DuelOnlyMana,
        [UnitMana] = p.UnitPlayOrUnitAbilityOnlyMana
    };
    private static Dictionary<string,int> PowerPool(RunePool p) => new(p.PowerByTrait) {
        [Ordinary] = p.Power, [Spell] = p.SpellOnlyPower, [Equipment] = p.EquipmentOnlyPower,
        [Permanent] = p.UnitOrEquipmentPlayOnlyPower
    };

    private static Dictionary<string,int> Spent(Dictionary<string,int> funded, Dictionary<string,int> remaining) =>
        funded.Keys.Union(remaining.Keys).ToDictionary(k => k, k => funded.GetValueOrDefault(k) - remaining.GetValueOrDefault(k));

    private sealed record Bill(int Mana, int Power, IReadOnlyDictionary<string,int> Typed,
        bool SpellPlay = false, bool UnitPlay = false, bool GearPlay = false, bool UnitSkill = false, bool GearSkill = false)
    {
        public bool Allows(string source) => source switch {
            Spell => SpellPlay, Equipment => GearPlay || GearSkill, UnitMana => UnitPlay || UnitSkill,
            Permanent => UnitPlay || GearPlay, _ => true
        };
    }

    private Bill ReadBill(GameEvent e)
    {
        var id = Text(e, "sourceObjectId") ?? "";
        var source = before.CardObjects.GetValueOrDefault(id);
        var window = Text(e, "paymentWindow");
        var face = cards.GetValueOrDefault(Text(e, "cardNo") ?? source?.CardNo ?? "");
        var play = window == "PLAY_CARD";
        var activation = events.Any(a => a.Kind == "ABILITY_ACTIVATED" && Text(a,"sourceObjectId") == id);
        var gear = source?.Tags.Contains("CARD_TYPE:EQUIPMENT") == true;
        var bill = new Bill(ManaFee(e), PowerFee(e), Map(e,"powerByTrait"),
            play && face?.CardCategoryName is "法术" or "专属法术", play && face?.CardCategoryNameList.Any(t => t is "英雄单位" or "单位") == true,
            play && face?.CardCategoryNameList.Any(t => t is "装备" or "专属装备") == true, !play && activation && source != null && Unit(source),
            !play && (gear || face?.CardCategoryName == "装备" || window == "TEMPERED_EQUIPMENT_PAYMENT"));
        Check("payBreakdown", bill.Mana >= 0 && bill.Power >= 0
            && bill.Typed.All(t => Domains.Contains(t.Key) && t.Value >= 0)
            && bill.Typed.Values.Sum() <= bill.Power
            && (!e.Payload.ContainsKey("genericPower") || Number(e,"genericPower") + bill.Typed.Values.Sum() == bill.Power),
            window ?? "");
        return bill;
    }

    // Assign actual debits to cost symbols, not vice versa. Each debit can
    // match at most one symbol, even across two bills in the same command.
    private static bool Assign(Dictionary<string,int> spent, List<Bill> bills, bool mana, bool inDuel)
    {
        if (spent.Any(x => x.Value < 0) || spent.Values.Sum() != bills.Sum(b => mana ? b.Mana : b.Power)) return false;
        var sources = spent.SelectMany(k => Enumerable.Repeat(k.Key, k.Value)).ToArray();
        var slots = bills.SelectMany(b => (mana ? Enumerable.Repeat("", b.Mana)
            : b.Typed.SelectMany(t => Enumerable.Repeat(t.Key, t.Value))
                .Concat(Enumerable.Repeat("", Math.Max(0, b.Power - b.Typed.Values.Sum())))).Select(t => (Bill: b, Trait: t))).ToArray();
        var used = Enumerable.Repeat(-1, sources.Length).ToArray();
        bool Match(int index, bool[] visited)
        {
            var (bill, trait) = slots[index];
            for (int i = 0; i < sources.Length; i++)
            {
                string source = sources[i];
                if (visited[i] || !bill.Allows(source) || source == Duel && !inDuel
                    || trait != "" && Domains.Contains(source) && trait != source) continue;
                visited[i] = true;
                if (used[i] == -1 || Match(used[i], visited)) { used[i] = index; return true; }
            }
            return false;
        }
        return slots.Length == sources.Length && Enumerable.Range(0, slots.Length).All(i => Match(i, new bool[sources.Length]));
    }

    private void PaymentLedger(GameCommand command)
    {
        foreach (var (player, start) in before.RunePools)
        {
            if (!after.RunePools.TryGetValue(player, out var finish)) continue;
            var mana = ManaPool(start);
            var power = PowerPool(start);
            var bills = new List<Bill>();
            var paid = new List<GameEvent>();
            var own = events.Where(e => Text(e,"playerId") == player).ToArray();
            var gains = false;
            foreach (var e in events)
            {
                if (e.Kind == "RUNE_POOL_CLEARED")
                {
                    // 167. The balance discarded here cannot be inferred from
                    // the later main phase. Audit the post-clear interval anew.
                    if (bills.Count != 0) Sample("paymentBeforeClear");
                    mana.Clear(); power.Clear(); bills.Clear(); paid.Clear();
                    gains = true;
                    continue;
                }
                if (Text(e,"playerId") != player) continue;
                if (e.Kind == "COST_PAID")
                {
                    paid.Add(e);
                    bills.Add(ReadBill(e));
                    // Validate each receipt prefix as well as the final state.
                    // A later gain or a phase reset must not mask an overdraft.
                    if (e.Payload.ContainsKey("remainingMana"))
                    {
                        var left = new Dictionary<string,int> {
                            [Ordinary] = Number(e,"remainingMana"), [Duel] = Number(e,"remainingDuelOnlyMana"),
                            [Spell] = Number(e,"remainingSpellOnlyMana"), [UnitMana] = Number(e,"remainingUnitPlayOrUnitAbilityOnlyMana")
                        };
                        Check("payManaReceipt", Assign(Spent(mana,left), bills, true, before.TurnWindow.IsSpellDuel));
                    }
                    // The receipt omits restricted wildcard balances. Those
                    // are always accounted for against the resulting state.
                    if (e.Payload.ContainsKey("remainingPower") && power.GetValueOrDefault(Spell) == 0
                        && power.GetValueOrDefault(Permanent) == 0 && power.GetValueOrDefault(Equipment) == 0)
                    {
                        var left = new Dictionary<string,int>(Map(e,"remainingPowerByTrait")) { [Ordinary] = Number(e,"remainingPower") };
                        Check("payPowerReceipt", Assign(Spent(power,left), bills, false, before.TurnWindow.IsSpellDuel));
                    }
                }
                if (e.Kind is "POWER_GAINED" or "MANA_GAINED")
                {
                    gains = true;
                    AddIncome(player, e, mana, power, bills);
                }
            }

            RuneSources(player, own, command);
            if (paid.Count > 1) Sample("paymentMultiple");
            var m = Spent(mana, ManaPool(finish));
            var p = Spent(power, PowerPool(finish));
            if (paid.Count == 0 && !gains && m.Values.All(v => v == 0) && p.Values.All(v => v == 0)) continue;
            var duelWindow = before.TurnWindow.IsSpellDuel;
            var correctMana = Assign(m, bills, true, duelWindow);
            var correctPower = Assign(p, bills, false, duelWindow);
            // Count points separately from assertions and quote probes.
            // Record the actual pool used, including colored power spent on [A].
            foreach (var (key,amount) in m.Where(entry => entry.Value > 0))
                samples["manaSpent/" + key] = samples.GetValueOrDefault("manaSpent/" + key) + amount;
            foreach (var (key,amount) in p.Where(entry => entry.Value > 0))
                samples["powerSpent/" + key] = samples.GetValueOrDefault("powerSpent/" + key) + amount;
            Check("payManaBalance", correctMana, $"{m.Values.Sum()}/{bills.Sum(b => b.Mana)}");
            Check("payPowerBalance", correctPower, $"{p.Values.Sum()}/{bills.Sum(b => b.Power)}");
            foreach (var color in Domains.Where(c => p.GetValueOrDefault(c) != 0 || bills.Any(b => b.Typed.GetValueOrDefault(c) > 0)))
                Check("payDomain/" + color, correctPower);
            if (p[Ordinary] != 0 || bills.Any(b => b.Power > b.Typed.Values.Sum())) Check("payWildcard", correctPower);
            if (m[Spell] != 0 || m[Duel] != 0 || m[UnitMana] != 0 || p[Spell] != 0 || p[Equipment] != 0 || p[Permanent] != 0)
                Check("payPurpose", correctMana && correctPower);
            if (paid.Count == 1 && bills.Count == 1)
            {
                var charge = paid[0];
                if (charge.Payload.ContainsKey("selectedManaSources"))
                    Check("payManaSelection", SameAmounts(m, Map(charge,"selectedManaSources")));
                if (charge.Payload.ContainsKey("selectedPowerSources"))
                    Check("payPowerSelection", SameAmounts(p.Where(k => !Domains.Contains(k.Key)).ToDictionary(),
                        Map(charge,"selectedPowerSources")));
                if (command is PlayCardCommand play && Text(charge,"paymentWindow") == "PLAY_CARD")
                    CheckSelections(play.OptionalCosts ?? [], m, p);
            }
        }
    }

    private void CheckSelections(IReadOnlyList<string> options, Dictionary<string,int> mana, Dictionary<string,int> power)
    {
        foreach (var choice in options)
        {
            var kind = choice.Split(':')[0];
            if (kind is not ("POWER_SPEND" or "POWER_SOURCE" or "MANA_SOURCE")) continue;
            var specified = Allocation(choice);
            var observed = kind switch {
                "MANA_SOURCE" => mana,
                "POWER_SOURCE" => power.Where(k => !Domains.Contains(k.Key)).ToDictionary(),
                _ => power.Where(k => Domains.Contains(k.Key)).Append(new("A", power.Where(k => !Domains.Contains(k.Key)).Sum(k => k.Value))).ToDictionary()
            };
            Check("payChosen/" + kind, SameAmounts(observed, specified));
        }
    }

    private static Dictionary<string,int> Allocation(string choice) =>
        choice[(choice.IndexOf(':')+1)..].Split(',').Select(c => c.Split(':')).ToDictionary(p => p[0], p => int.Parse(p[1]));

    private void AddIncome(string player, GameEvent e, Dictionary<string,int> mana, Dictionary<string,int> power, List<Bill> bills)
    {
        bool money = e.Kind == "MANA_GAINED";
        string generated = money ? "generatedMana" : "generatedPower";
        var amount = Number(e, e.Payload.ContainsKey(generated) ? generated : e.Payload.ContainsKey("amount") ? "amount"
            : money ? "mana" : "power");
        var id = Text(e,"sourceObjectId") ?? "";
        var source = before.CardObjects.GetValueOrDefault(id);
        var text = source == null ? "" : Printed(source);
        var restriction = Text(e,"resourceRestriction") ?? Text(e, money ? "manaRestriction" : "powerPurpose");
        var wallet = restriction switch {
            "PLAY_SPELLS_ONLY" or "SPELL" or "PLAY_SPELL" => Spell, "EQUIPMENT" => Equipment,
            "DUEL" or "SPELL_DUEL" => Duel, "UNIT" or "UNIT_PLAY_OR_UNIT_ABILITY" => UnitMana,
            "PERMANENT_PLAY" or "UNIT_OR_EQUIPMENT_PLAY_ONLY" => Permanent,
            _ => Text(e,"trait") ?? Ordinary
        };
        if (text.Contains("仅可在法术对决期间消耗")) Check("payDuelIncome", wallet == Duel);
        if (text.Contains("用于打出法术")) Check("paySpellIncome", wallet == Spell);
        if (text.Contains("用于打出装备或使用装备技能")) Check("payGearIncome", wallet == Equipment);
        if (text.Contains("用于打出单位或单位的主动技能")) Check("payUnitIncome", wallet == UnitMana);
        if (text.Contains("用于打出单位或装备")) Check("payPermanentIncome", wallet == Permanent);
        var gold = Text(e,"abilityId")?.StartsWith("GOLD_TOKEN_") == true;
        if (gold && !money)
        {
            var goal = 8 + Fields(before).Count(field => Printed(before.CardObjects[field]).Contains("使赢得游戏所需的分数+1"));
            var bonus = before.PlayerScores.GetValueOrDefault(player) >= goal - 3 && before.PlayerZones[player].LegendZone
                .Any(legend => Printed(before.CardObjects[legend]).Contains("金币”装备指示物的{{获得}}效果额外产生{{1}}"));
            Check("payGold", amount == 1 && wallet == Ordinary && source is { IsExhausted: false }
                && before.PlayerZones[player].Base.Concat(before.PlayerZones[player].Battlefields).Contains(id)
                && !after.PlayerZones[player].Base.Concat(after.PlayerZones[player].Battlefields).Contains(id)
                && events.Where(g => g.Kind == "MANA_GAINED" && Text(g,"sourceObjectId") == id)
                    .Sum(g => Number(g,"generatedMana")) == (bonus ? 1 : 0));
        }
        if (!gold && source != null && Text(e,"abilityId") != null && text.Contains("{{获得}}")
            && !text.Contains("改为") && !text.Contains("每有") && !text.Contains("如果我已"))
        {
            var printed = Regex.Matches(text,@"\{\{获得}}((?:\{\{(?:\d+|A|[红蓝黄绿紫橙]色)}})+)");
            if (printed.Count == 1 && Symbols(printed[0].Value,"获得") is { } part)
            {
                var typed = part.Symbols.Where(t => t != "A").GroupBy(t => t).ToDictionary(g => g.Key,g => g.Count());
                Check("payPrintedIncome", money ? amount == part.Mana :
                    amount == part.Symbols.Count(t => t == "A") && SameAmounts(typed,Map(e,"generatedPowerByTrait")));
            }
        }
        if (declaration is ActivateAbilityCommand activation && activation.SourceObjectId == id
            && activation.OptionalCosts?.FirstOrDefault(c => c.StartsWith("CONVERT_")) is { } choice
            && int.TryParse(choice.Split(':')[1], out var selected))
            Check("payConversion", amount == selected && wallet == Ordinary && source is { IsExhausted: false }
                && after.CardObjects[id].IsExhausted && (money ? text.Contains("获得}}等量的法力") : text.Contains("支付任意数量的法力来")));
        if (money && (text.Contains("获得}}等量的法力") || Text(e,"conversionKind") == "POWER_TO_MANA"))
        {
            bills.Add(new(0, amount, NoColors));
            Sample("powerToMana");
        }
        if (!money && (text.Contains("支付任意数量的法力来") || Text(e,"conversionKind") == "MANA_TO_POWER"))
        {
            bills.Add(new(amount, 0, NoColors));
            Sample("manaToPower");
        }
        var pool = money ? mana : power;
        pool[wallet] = pool.GetValueOrDefault(wallet) + amount;
        if (!money)
            foreach (var (color, gain) in Map(e, "generatedPowerByTrait"))
                power[color] = power.GetValueOrDefault(color) + gain;
    }

    private void RuneSources(string player, GameEvent[] own, GameCommand command)
    {
        var tapped = new HashSet<string>();
        var recycled = new HashSet<string>();
        foreach (var e in own.Where(e => e.Kind is "RUNE_TAPPED" or "RUNE_RECYCLED"))
        {
            var id = Text(e,"sourceObjectId")!;
            var tap = e.Kind == "RUNE_TAPPED";
            var gain = own.Where(g => g.Kind == (tap ? "MANA_GAINED" : "POWER_GAINED") && Text(g,"sourceObjectId") == id).ToArray();
            var source = before.CardObjects.GetValueOrDefault(id);
            var valid = source != null && before.PlayerZones[player].Base.Contains(id)
                && source.Tags.Contains("CARD_TYPE:RUNE") && !recycled.Contains(id);
            if (tap)
                Check("payTap", valid && !source!.IsExhausted && tapped.Add(id)
                    && gain.Length == 1 && Number(gain[0],"mana") == 1
                    && (after.CardObjects.GetValueOrDefault(id)?.IsExhausted == true || after.PlayerZones[player].RuneDeck.Contains(id)));
            else
            {
                var trait = cards.GetValueOrDefault(source?.CardNo ?? "")?.CardColorList.Select(RuneTrait.Normalize).FirstOrDefault();
                Check("payRecycle", valid && recycled.Add(id) && after.PlayerZones[player].RuneDeck.Contains(id)
                    && gain.Length == 1 && Number(gain[0],"power") == 1 && Text(gain[0],"trait") == trait);
                if (tapped.Contains(id)) Sample("tapThenRecycle");
            }
        }
        if (player != actor) return;
        IReadOnlyList<string> actions = command switch {
            PlayCardCommand c => c.OptionalCosts ?? [], ActivateAbilityCommand c => c.OptionalCosts ?? [],
            AssembleEquipmentCommand c => c.OptionalCosts ?? [], LegendActCommand c => c.OptionalCosts ?? [],
            HideCardCommand c => c.OptionalCosts ?? [], PayCostCommand c => c.PaymentChoiceIds ?? [], _ => []
        };
        IReadOnlyList<string> taps = command is TapRuneCommand t ? t.SourceObjectIds is { Count: > 0 } ts ? ts : [t.SourceObjectId]
            : actions.Where(x => x.StartsWith("TAP_RUNE:")).Select(x => x[9..]).ToArray();
        IReadOnlyList<string> returns = command is RecycleRuneCommand r ? r.SourceObjectIds is { Count: > 0 } rs ? rs : [r.SourceObjectId]
            : actions.Where(x => x.StartsWith("RECYCLE_RUNE:")).Select(x => x[13..]).ToArray();
        if (taps.Count + returns.Count > 0 && after.PendingRuleChoice == null && before.PendingRuleChoice == null)
            Check("payRuneIds", tapped.SetEquals(taps) && recycled.SetEquals(returns));
    }
}
