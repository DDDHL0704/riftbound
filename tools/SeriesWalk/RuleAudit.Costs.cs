using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;

internal sealed partial class RuleAudit
{
    public int SkillShields => counts.GetValueOrDefault("skillShield");

    private static string[] Choices(GameEvent e) =>
        (e.Payload.GetValueOrDefault("optionalCosts") as IEnumerable<string>)?.ToArray() ?? [];

    // Printed CN symbols, e.g. {{回响2红色}}, {{强化2AA}}, {{装配绿色}}.
    // Blank symbols followed by a textual cost are not zero-cost activations.
    private static (int Mana,int Power)? Price(string text, string keyword) =>
        Symbols(text,keyword) is { } p ? (p.Mana,p.Symbols.Count) : null;

    private void Costs(GameCommand command)
    {
        PaymentLedger(command);
        foreach (var e in events.Where(e => e.Kind == "COST_PAID"))
        {
            Sample("payment/" + Text(e,"paymentWindow"));
            var mana = ManaFee(e);
            var power = PowerFee(e);
            Check("floor", mana >= 0 && power >= 0 && Number(e,"experienceCost") >= 0);
            if (Text(e,"paymentWindow") == "TRIGGER_TARGET_COST" && before.PendingPayment is { } pending
                && before.StackItems.FirstOrDefault(s => s.StackItemId == pending.ResolvingStackItemId) is { HighCostPlayObserver: null } trigger
                && Shield(trigger.ControllerId,trigger.TargetObjectIds) is int ward && (power > 0 || ward > 0))
                Check("triggerShield", power == ward, $"{power}/{ward}");
            if (Text(e,"sourceObjectId") is not { } id) continue;
            var options = Choices(e);
            var window = Text(e,"paymentWindow");
            if (window != "PLAY_CARD") SkillPrice(e,id,window);
            if (window != "PLAY_CARD" && e.Payload.ContainsKey("spellshieldTaxPower")
                && Text(e,"playerId") is { } payer && e.Payload.GetValueOrDefault("targetObjectIds") is IEnumerable<string> selected
                && Shield(payer,selected) is int shield && (shield > 0 || Number(e,"spellshieldTaxPower") > 0))
                Check("skillShield", Number(e,"spellshieldTaxPower") == shield, $"{Number(e,"spellshieldTaxPower")}/{shield}");
            if (window == "HIDE_CARD")
            {
                var expected = options.SingleOrDefault() switch {
                    "STANDBY_A" => (0,1), "STANDBY_TEEMO_MANA" => (1,0), "STANDBY_FREE" => (0,0), _ => (-1,-1) };
                Check("hideCost", (mana,power) == expected && after.CardObjects.GetValueOrDefault(id)?.IsFaceDown == true);
            }
            if (window == "TEMPERED_EQUIPMENT_PAYMENT" && Text(e,"equipmentObjectId") is { } target
                && before.CardObjects.TryGetValue(target, out var gear)
                && Price(Printed(gear),"装配") is { } equip && !Printed(gear).Contains("减少"))
                Check("tempered", (mana,power) == (equip.Mana,Math.Max(0,equip.Power-1)), gear.CardNo!);
            if (events.Any(a => a.Kind == "ABILITY_ACTIVATED" && Text(a,"sourceObjectId") == id
                && Text(a,"effectKind") == "EMPOWER_ACTIVATION" && Text(a,"abilityId") == Text(e,"abilityId"))
                && before.CardObjects.TryGetValue(id, out var source) && Price(Printed(source),"强化") is { } price)
            {
                if (Printed(source).Contains("你每控制一枚符文"))
                    price.Mana = Math.Max(0,price.Mana - Board(before).Count(c => c.ControllerId == source.ControllerId
                        && c.Tags.Contains("CARD_TYPE:RUNE")));
                if (Printed(source).Contains("如果你控制的符文数量不超过四枚") && Board(before).Count(c =>
                    c.ControllerId == source.ControllerId && c.Tags.Contains("CARD_TYPE:RUNE")) <= 4)
                    price.Mana = Math.Max(0,price.Mana-3);
                var altar = Field(before,source) is { } site && Printed(before.CardObjects[site]).Contains("强化}}费用减少");
                // CN 827.1, 404.3: empower is an activation. The Forge reduces mana only.
                var player = Text(e,"playerId") ?? source.ControllerId ?? actor;
                var forge = source.Tags.Contains("CARD_TYPE:EQUIPMENT") && !equipmentActivated.Contains(player)
                    ? Fields(before).Select(key => before.CardObjects[key]).Count(f => f.ControllerId == player
                        && Printed(f).Contains("每回合首次打出的友方装备的主动技能")) : 0;
                bool Matches(int cost) => !altar ? (mana,power) == (cost,price.Power) :
                    (mana,power) == (Math.Max(0,cost-1),price.Power) ||
                    (mana,power) == (cost,Math.Max(0,price.Power-1));
                var discounted = Math.Max(0,price.Mana-forge);
                var allowFull = forge > 0 && uncertainActivations.Contains(player);
                var reducedPower = altar && power < price.Power && (mana == discounted || allowFull && mana == price.Mana);
                CompareSymbols(e,"payEmpower", Symbols(Printed(source),"强化")!.Symbols, reducedPower ? 1 : 0);
                Check("empowerCost", Matches(discounted) || allowFull && Matches(price.Mana), source.CardNo!);
            }
            if (window != "PLAY_CARD" || !cards.TryGetValue(Text(e,"cardNo") ?? "", out var face)) continue;
            var item = after.StackItems.FirstOrDefault(i => i.StackItemId == Text(e,"playId"));
            Sample("playsPaid");
            // Permanents confirm immediately and need not leave a stack item.
            var priced = counts.GetValueOrDefault("payPrintedColors") + counts.GetValueOrDefault("payFree");
            // CN 356.1.a. An alternative replaces the printed base, not the optional extras.
            var alternative = command is PlayCardCommand play && play.SourceObjectId == id
                && play.OptionalCosts?.Contains("SPELL_MANA_ALTERNATIVE_COST:4:1:blue") == true;
            PlayCost(e, id, item, face, options, mana, power, alternative);
            if (priced == counts.GetValueOrDefault("payPrintedColors") + counts.GetValueOrDefault("payFree"))
                Sample("unpriced/" + face.CardNo);
        }
    }

    // CN 355–357. Use original declarations, including repeated selections.
    // Receipt amounts and engine-provided target tax lists are never tax inputs.
    private int? Shield(string player, IEnumerable<string> targets)
    {
        int sum = 0;
        foreach (var id in targets)
        {
            if (!before.CardObjects.TryGetValue(id,out var c) || c.ControllerId == player || c.IsFaceDown) continue;
            if (Field(before,c) is { } at && Printed(before.CardObjects[at]).Contains("无视{{法盾}}")) continue;
            var text = Printed(c);
            // 国服 187.7：战鹰的法盾可直接从指示物牌面核对。
            if (c.TokenFactoryCardNo != null && c.CardNo != "UNL·T02") return null;
            if (c.AttachedRuleText != null || c.GrantedTags?.Any(t => t.StartsWith("法盾")) == true
                || text.Contains("如果我变为{{强力}}单位")) return null;
            var value = Symbol(text,"法盾") + Granted(c,"法盾");
            if (text.Contains("等级3>}} 我获得{{S}}+1和{{法盾}}") && before.PlayerExperience.GetValueOrDefault(c.ControllerId!) >= 3) value++;
            if (c.EmpowermentCount > 0 && text.Contains("已强化>}} 我获得{{S}}+1和{{法盾2}}")) value += 2;
            if (c.EmpowermentCount > 0 && text.Contains("已强化>}} 我获得{{法盾}}")) value++;
            if (c.EmpowermentCount == 3 && text.Contains("则我获得{{法盾3}}")) value += 3;
            foreach (var gear in Board(before).Where(g => g.AttachedToObjectId == id))
                if (Lower.Value.TryGetValue(gear.CardNo ?? "",out var box)) value += Symbol(box.LowerText,"法盾");
            var friendly = Board(before).Where(g => g.ControllerId == c.ControllerId).ToArray();
            if (Unit(c))
            {
                value += friendly.Count(g => Printed(g).Contains("友方单位获得{{法盾}}"));
                if (Field(before,c) is { } location)
                    value += friendly.Count(g => g.ObjectId != id && Field(before,g) == location
                        && Printed(g).Contains("你此处的其他单位获得{{法盾}}"));
                if (cards.GetValueOrDefault(c.CardNo ?? "")?.Tag.Contains("机械") == true)
                    value += friendly.Count(g => Printed(g).Contains("你的“机械”属性单位获得{{法盾}}"));
                if (value == 0 && c.BoonCount > 0 && friendly.Any(g => Printed(g).Contains("友方单位如未拥有{{法盾}}"))) value++;
            }
            if (c.Tags.Contains("CARD_TYPE:EQUIPMENT"))
                value += friendly.Count(g => Printed(g).Contains("你的装备具有{{法盾}}"));
            sum += value;
        }
        return sum;
    }

    private void PlayCost(GameEvent e, string sourceId, StackItemState? item, OfficialCard face, string[] choices, int mana, int power, bool alternative)
    {
        if (Text(e,"playerId") is not { } player) return;
        var submitted = declaration as PlayCardCommand;
        if (submitted?.SourceObjectId != sourceId) submitted = null;
        if (submitted != null) choices = (submitted.OptionalCosts ?? []).Where(c => !Funding(c)).ToArray();
        var flow = choices.Any(c => c.StartsWith("FLOW_COST:")) || before.PendingEffectPlay == null
            && before.PlayerZones[player].Graveyard.Contains(sourceId) && face.CardEffect.Contains("{{流转");
        var echo = choices.Where(c => c == "ECHO" || c.StartsWith("ECHO:")).ToArray();
        var discardEcho = face.CardEffect.Contains("{{回响}} — 弃置一张手牌") &&
            choices.Any(c => c.StartsWith("DISCARD_HAND_CARD:")) ? 1 : 0;
        var repeats = 1 + echo.Length + discardEcho;
        var haste = choices.Any(c => c.StartsWith("HASTE_READY"));
        var reveal = choices.Contains("STANDBY_REVEAL_0") || before.CardObjects.GetValueOrDefault(sourceId)?.IsFaceDown == true;
        var spell = IsSpell(face);
        var unit = IsUnit(face);
        var no = face.CardNo;
        if (echo.Length > 0 || spell && face.CardEffect.Contains("{{回响"))
            Check("echoRepeats", item?.EffectRepeatCount == repeats && echo.Distinct().Count() == echo.Length, no);
        if (before.PendingEffectPlay is { IgnoreAllCosts: true })
        {
            Check("payFree", mana == 0 && power == 0);
            return;
        }
        if (!before.CardObjects.TryGetValue(sourceId,out var source)
            || (before.ObjectLocations.GetValueOrDefault(source.ObjectId)?.Zone is not ("HAND" or "CHAMPION")
                && !reveal && !flow && before.PendingEffectPlay == null)) return;
        if (flow) Check("payFlowZone", before.PlayerZones[player].Graveyard.Contains(sourceId));
        var selected = item?.ModeExecutions?.SelectMany(m => m.Execution.TargetObjectIds)
            ?? item?.RepeatExecutions?.SelectMany(r => r.TargetObjectIds)
            ?? Enumerable.Range(0,repeats).SelectMany(_ => item?.TargetObjectIds ?? []);
        var targets = submitted is { RepeatChoices: null, ModeChoices: null }
            ? Enumerable.Range(0,repeats).SelectMany(_ => submitted.TargetObjectIds).ToArray()
            : selected.ToArray();
        var tax = spell && !face.CardEffect.Contains("无视{{法盾}}") ? Shield(player,targets) : 0;
        if (spell && tax != null && (tax > 0 || Number(e,"spellshieldTaxPower") > 0))
            Check("shield", Number(e,"spellshieldTaxPower") == tax, $"{no} {Number(e,"spellshieldTaxPower")}/{tax}");
        if (!reveal && !flow && before.PendingEffectPlay == null && !face.CardEffect.Contains("基础费用") && !face.CardEffect.Contains("替代费用"))
            Check("printedMana", Number(e,"baseMana") == (face.Energy ?? 0), no);
        // An unselected optional extra (including a sacrifice or discard)
        // does not change the printed fee. Do not skip the entire card.
        if (tax == null || choices.Any(c => !KnownOption(c,face.CardEffect))) return;

        var fields = Fields(before).Select(id => before.CardObjects[id]).ToArray();
        int Owned(string line) => fields.Count(f => f.ControllerId == player && Printed(f).Contains(line));
        var price = Components(face,choices,reveal,flow,alternative,Owned("友方{{回响}}的费用减少"));
        if (price == null) return;
        var increase = unit ? before.UntilEndOfTurnEffects.Count(t => t.StartsWith("BATTLEFIELD_HELD_NON_TOKEN_UNIT_COST_INCREASE:" + player)) : 0;
        int discount = IsGear(face) && !equipmentPlayed.Contains(player) ? Owned("每回合打出的第一件友方") : 0;
        if (unit || IsGear(face))
            foreach (var field in fields.Where(f => Printed(f).Contains("该玩家在其回合内在此处打出的首个")))
                if (before.TurnPlayerId == player && !usedSites.Contains(field.ObjectId) && events.Any(a => a.Kind == "CARD_PLAYED"
                    && Text(a,"sourceObjectId") == sourceId && Text(a,"destination") == "BATTLEFIELD:" + field.ObjectId)) discount++;
        discount += before.PendingEffectPlay?.ManaReduction ?? 0;
        var reaction = fields.Count(f => f.ObjectId == duel
            && Printed(f).Contains("拥有{{反应}}的卡牌费用增加") && (reveal || face.CardEffect.Contains("{{反应}}")));
        var targetDiscount = spell ? fields.Count(f => Printed(f).Contains("同为友方的一名或多名单位")
            && targets.Any(id => before.CardObjects.TryGetValue(id,out var t) && Unit(t)
                && t.ControllerId == player && Field(before,t) == f.ObjectId)) : 0;

        var fieldModifier = increase + discount + reaction + targetDiscount > 0;
        // 356.4.c–e: only the reduction with a printed minimum stops at one.
        // Applying another discount before or after it can give two legal totals.
        var board = Board(before).ToArray();
        var own = board.Where(c => c.ControllerId == player && c.AttachedToObjectId == null).ToArray();
        var friends = own.Where(Unit).ToArray();
        var text = face.CardEffect;
        if (alternative)
            Check("spellAlternative", paidFourForSpell.Contains(player)
                && text.Contains("消耗了不低于{{4}}的费用来打出一个法术，则你可以选择支付{{蓝色}}来将我打出"), no);
        var xp = before.PlayerExperience.GetValueOrDefault(player);
        var floorOne = 0;
        var morePower = 0;
        int Markers(string prefix) => before.UntilEndOfTurnEffects.Count(x => x.StartsWith(prefix + ":" + player + ":"));
        var heron = Markers("HERON_NEXT_CARD_COST_REDUCTION");
        discount += 2 * heron;
        targetDiscount += 2 * heron;
        if (spell)
        {
            var selectable = targets.Distinct().Count(t => before.CardObjects.TryGetValue(t,out var c) && c.ControllerId == player
                && Printed(c).Contains("你以我为目标的法术费用减少"));
            var reductions = choices.Where(c => c.StartsWith("TARGETED_SPELL_REDUCTION:")).ToArray();
            if (selectable != reductions.Length) return;
            discount += reductions.Count(c => c.EndsWith(":MANA"));
            targetDiscount += reductions.Count(c => c.EndsWith(":POWER"));
            discount += 5 * Markers("RAGING_DRAKE_NEXT_SPELL_COST_REDUCTION");
            if (flow) floorOne += 2 * friends.Count(c => Printed(c).Contains("你从你的废牌堆中打出的{{流转}}法术费用减少{{2}}，不得低于{{1}}"));
            floorOne += friends.Count(c => Field(before,c) != null && Printed(c).Contains("则你打出法术所需的法力费用减少"));
            foreach (var c in board.Where(c => c.AttachedToObjectId == null))
            {
                var line = Printed(c);
                if (c.ControllerId != player && line.Contains("对手的法术费用增加"))
                {
                    increase++;
                    if (c.EmpowermentCount > 0) morePower++;
                }
                if (c.ControllerId == player && c.EmpowermentCount > 0 && line.Contains("已强化>}} 你的法术费用减少"))
                {
                    floorOne++;
                    targetDiscount++;
                }
                if ((c.IsAttacking || c.IsDefending) && line.Contains("则所有友方法术的费用减少"))
                {
                    if (c.ControllerId == player) { floorOne++; targetDiscount++; }
                    else { increase++; morePower++; }
                }
            }
        }
        if (unit && face.Tag.Contains("龙")) floorOne += 2 * friends.Count(c => Printed(c).Contains("你的“龙”属性单位法力费用减少"));
        if (unit && before.UntilEndOfTurnEffects.Any(t => t.StartsWith("TIME_ASSASSIN_NEXT_UNIT|"))) return;
        if (text.Contains("每打出过一张牌，我的费用")) floorOne += confirmed.Count(c => c.Player == player);
        if (text.Contains("{{鼓舞}}—我的费用减少") && confirmed.Any(c => c.Player == player && c.Id != source.ObjectId)) discount += 2;
        if (text.Contains("你每控制一名休眠的单位")) discount += friends.Count(c => c.IsExhausted);
        if (text.Contains("你每控制一件装备，我的费用")) discount += board.Count(c => c.ControllerId == player && c.Tags.Contains("CARD_TYPE:EQUIPMENT"));
        if (text.Contains("你的废牌堆中每有一张牌，我的费用")) discount += before.PlayerZones[player].Graveyard.Count;
        if (text.Contains("每有一张和我同名的卡牌，我的费用")) discount += 2 * before.PlayerZones[player].Graveyard.Count(id =>
            cards.GetValueOrDefault(before.CardObjects[id].CardNo ?? "")?.CardName == face.CardName);
        if (text.Contains("你在本回合内每征服过一处战场")) discount += 2 * conquests.GetValueOrDefault(player);
        if (text.Contains("如果你已在本回合内将单位或装备打出过到战场") && playedHere.Contains(player)) discount += 2;
        if (text.Contains("如果本回合内有一名敌方单位被摧毁") && lostUnit.Any(p => p != player)) discount += 2;
        if (text.Contains("如果你控制着{{已强化}}的物体") && own.Any(c => c.EmpowermentCount > 0)) discount += 2;
        if (text.Contains("如果你控制着“机械”属性单位") && friends.Any(c => cards.GetValueOrDefault(c.CardNo ?? "")?.Tag.Contains("机械") == true)) discount += 2;
        if (text.Contains("如果对手控制着一名被眩晕的单位") && board.Any(c => Unit(c) && c.ControllerId != player && Stunned(c))) discount += 2;
        if (text.Contains("如果你控制着一处有且仅有两名单位的战场") && fields.Any(f => f.ControllerId == player
            && board.Count(c => Unit(c) && Field(before,c) == f.ObjectId) == 2)) { discount += 2; targetDiscount++; }
        if (text.Contains("改为我的费用减少") && text.Contains("{{等级11>}}"))
        {
            int tier = xp >= 11 ? 3 : xp >= 6 ? 2 : xp >= 3 ? 1 : 0;
            discount += 2 * tier;
            targetDiscount += tier;
        }
        if (text.Contains("改为此牌的费用减少") && text.Contains("{{等级11>}}")) discount += xp >= 11 ? 4 : xp >= 6 ? 2 : 0;
        if (text.Contains("你所控制单位中的最高战力值") || text.Contains("你每控制一名{{强力}}单位，我的费用便减少{{2}}"))
        {
            if (friends.Any(c => !calculated.ContainsKey(c.ObjectId))) return;
            var values = friends.Select(c => calculated[c.ObjectId]);
            discount += text.Contains("最高战力值") ? values.DefaultIfEmpty().Max() : 2 * values.Count(v => v >= 5);
        }
        if (text.Contains("如果对手得分距离胜利得分不超过3分，则此法术的费用减少{{2}}") && before.PlayerScores.Any(p =>
            p.Key != player && p.Value >= 5 + fields.Count(f => Printed(f).Contains("使赢得游戏所需的分数+1")))) discount += 2;
        if (text.Contains("若如此做，则我的费用减少{{2}}") && choices.Any(c => c.StartsWith("RETURN_FRIENDLY_EQUIPMENT:")))
            discount += 2;
        if (face.CardName is "超大型约德尔人" or "忠诚不渝" or "小菊！") return;
        // CN 206. Use the face immediately before the sacrifice, including
        // a copied face. Neither combat might nor its old payment is relevant.
        var yellow = 0;
        foreach (var option in choices.Where(c => c.StartsWith("DESTROY_FRIENDLY_UNIT:")))
        {
            var victim = before.CardObjects.GetValueOrDefault(option["DESTROY_FRIENDLY_UNIT:".Length..]);
            if (text.Contains("该单位每有1点法力费用"))
            {
                var printed = cards.GetValueOrDefault(victim?.CardNo ?? "");
                discount += printed?.Energy ?? 0;
                yellow += printed?.ReturnEnergy ?? 0;
            }
            if (text.Contains("每用这个方法摧毁一个友方单位")) yellow++;
        }
        for (int i = 0; i < yellow; i++) price.Symbols.Remove("yellow");
        var gross = price.Mana + increase;
        int Reduce(int value) => Math.Max(0,value - Math.Min(floorOne,Math.Max(0,value-1)));
        var m = Math.Max(0,Reduce(gross) - discount);
        price.Symbols.AddRange(Enumerable.Repeat("A", tax.Value + reaction + morePower));
        var r = Math.Max(0,price.Symbols.Count - targetDiscount);
        CompareSymbols(e,"payPrintedColors",price.Symbols,targetDiscount);
        var ok = (m == mana || Reduce(gross-discount) == mana) && r == power;
        var detail = $"{no} {mana}+{power}/{m}+{r}";
        Check(increase+discount+floorOne+morePower+targetDiscount+reaction == 0 ? "printedPrice" : "modifiedPrice",ok,detail);
        if (floorOne > 0) Check("discountFloor",ok,detail);
        if (fieldModifier) Check("fieldPrice",ok,detail);
        if (flow) Check("payFlowPrice",ok,detail);
        if (reveal) Check("standbyPrice",ok,detail);
        if (haste) Check("hastePrice",ok,detail);
        if (repeats > 1) Check("echoPrice",ok,detail);
        if (choices.Any(c => c.StartsWith("SPEND_MANA:") || c.StartsWith("SPEND_POWER:")))
            Check("payExtraPrice",ok,detail);
    }
}
