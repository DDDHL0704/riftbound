using System.Text.Json;
using System.Text.RegularExpressions;
using Riftbound.Engine;

internal sealed partial class RuleAudit
{
    // The public catalog has no armament Might field. Read the transcribed CN
    // lower boxes, independently of the engine's equip profiles.
    private sealed record LowerBox(string CardNo, string LowerText, int BaseMightBonus);
    private static readonly Lazy<Dictionary<string, LowerBox>> Lower = new(() =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, "data", "official", "armament-text.zh-CN.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.GetProperty("records").Deserialize<LowerBox[]>(JsonSerializerOptions.Web)!
            .ToDictionary(c => c.CardNo);
    });

    private static IEnumerable<CardObjectState> Board(MatchState s) => s.CardObjects.Values.Where(c =>
        !c.IsFaceDown && s.ObjectLocations.GetValueOrDefault(c.ObjectId)?.Zone is "BATTLEFIELD" or "BASE" or "LEGEND");
    private static string? Field(MatchState s, CardObjectState c) =>
        s.ObjectLocations.GetValueOrDefault(c.ObjectId)?.BattlefieldObjectId;
    // CN 107.1.a, 198.1: players have separate bases but share each battlefield.
    private static bool SamePlace(MatchState state, CardObjectState a, CardObjectState b)
    {
        if (!state.ObjectLocations.TryGetValue(a.ObjectId, out var left)
            || !state.ObjectLocations.TryGetValue(b.ObjectId, out var right)) return false;
        return left.BattlefieldObjectId is { } field ? field == right.BattlefieldObjectId
            : left.Zone == "BASE" && right.Zone == "BASE" && left.PlayerId == right.PlayerId;
    }
    private static bool Stunned(CardObjectState c) => c.UntilEndOfTurnEffects.Contains("STUNNED") || c.Tags.Contains("眩晕");
    private static int Amount(string digits) => digits.Length == 0 ? 1 : int.Parse(digits);
    // Standalone symbols, not reminder text or references in another ability.
    private static int Symbol(string text, string name) =>
        Regex.Matches(text, @"(?:^|[\n，])\s*\{\{" + name + @"(\d*)\}\}").Sum(m => Amount(m.Groups[1].Value));

    // Combat and snapshot grants are separate applications. Read only the
    // declared keyword, not the materialized sum on the unit.
    private static IEnumerable<string> Grants(CardObjectState u)
    {
        foreach (var effect in u.UntilEndOfTurnEffects)
            if (effect.StartsWith("COMBAT_KEYWORD:") || effect.StartsWith("SNAPSHOT_KEYWORD:"))
                yield return Uri.UnescapeDataString(effect.Split(':')[1]);
    }

    private static int Granted(CardObjectState u, string keyword) => Grants(u)
        .Select(t => Regex.Match(t, "^" + keyword + @"(\d*)$")).Where(m => m.Success).Sum(m => Amount(m.Groups[1].Value));

    private bool HasRank(CardObjectState unit, string rank) =>
        Symbol(Printed(unit),rank) > 0 || Grants(unit).Contains(rank) || unit.Tags.Contains(rank);

    private readonly Dictionary<string,int> samples = [];
    private void Sample(string key) => samples[key] = samples.GetValueOrDefault(key) + 1;
    private Dictionary<string,int> calculated = [];
    private readonly Dictionary<string,int> steadfast = [], extraPerBoon = [];

    private void ResolvedModifier(StackItemState item)
    {
        if (!cards.TryGetValue(item.FieldContext?.CardNo ?? item.CardNo ?? "", out var card)) return;
        if (card.CardEffect.Contains("所有增益可额外给予友方单位{{S}}+1"))
        {
            var copies = item.EffectRepeatCount;
            var grants = events.Where(e => e.Kind == "BOON_MIGHT_AMPLIFIER_CREATED"
                && Text(e,"sourceObjectId") == item.SourceObjectId).ToArray();
            Check("boonMight", grants.Length == copies && grants.All(e => Number(e,"powerDeltaPerBoon") == 1
                && Text(e,"controllerId") == item.ControllerId), card.CardNo);
            extraPerBoon[item.ControllerId] = extraPerBoon.GetValueOrDefault(item.ControllerId) + copies;
        }

        // CN 433.1.a adds the value at resolution once. Later increases
        // do not retroactively change that amount.
        if (!card.CardEffect.Contains("{{坚守}}数值翻倍") || item.TargetObjectIds.Count != 1) return;
        var id = item.TargetObjectIds[0];
        if (!steadfast.TryGetValue(id,out var prior) || !before.CardObjects.TryGetValue(id,out var target)
            || target.ObjectGeneration != item.TargetGenerations?.GetValueOrDefault(id)
            || target.ControllerId != item.ControllerId || Field(before,target) != item.FieldContext?.BattlefieldId) return;
        Check("doubleSteadfast", events.Where(e => e.Kind == "STATUS_EFFECT_APPLIED" && Text(e,"targetObjectId") == id)
            .Sum(e => Number(e,"keywordBonus")) == prior, card.CardNo);
    }

    private void BoardMight(ResolutionResult result)
    {
        var previous = calculated;
        calculated = [];
        steadfast.Clear();
        if (!ReferenceEquals(after, result.State) || result.Snapshots.Count == 0) return;
        // A suspended instruction stores its checkpoint and the intermediate
        // board being shown. Compare the projection with that same instant.
        var state = after.PendingRuleChoice?.Request.Preview ?? after;
        var board = Board(state).ToArray();
        var visible = Might(result.Snapshots);
        foreach (var unit in board.Where(Unit))
        {
            var id = unit.ObjectId;
            if (before.PendingRuleChoice == null && after.PendingRuleChoice == null && previous.TryGetValue(id, out var prior)) ModifierSnapshot(unit, prior);
            if (PrintedMight(state, unit, board) is not int expected)
            {
                Sample("unmodeledUnit");
                continue;
            }
            calculated[id] = expected;
            if (unit.TokenFactoryCardNo != null) Sample("tokenMight");
            CountCard("might", unit.CardNo);
            foreach (var gear in board.Where(c => c.AttachedToObjectId == id)) CountCard("attached", gear.CardNo);
            var present = visible.TryGetValue(id, out var shown);
            Check("displayMight", present && shown == expected, $"{unit.CardNo} {shown}/{expected}");
            if (unit.BoonCount > 0) Sample("boon");
            if (unit.Damage > 0 && AtRest(after) && after.Status == MatchStatuses.InProgress)
                Check("printedLethal", unit.Damage < expected, $"{unit.CardNo} {unit.Damage}/{expected}");
        }
    }

    // CN 479.4.b: a restricted non-passive modifier remembers the amount
    // applied on resolution, even if a static bonus changes afterwards.
    private void ModifierSnapshot(CardObjectState u, int prior)
    {
        if (!before.CardObjects.TryGetValue(u.ObjectId,out var old) || u.ObjectGeneration != old.ObjectGeneration
            || u.BoonCount != old.BoonCount || u.IsAttacking != old.IsAttacking || u.IsDefending != old.IsDefending
            || u.UntilEndOfTurnPowerModifiers.Count != old.UntilEndOfTurnPowerModifiers.Count + 1) return;
        var delta = u.UntilEndOfTurnPowerModifiers[^1];
        if (delta.ChosenNegativeMight != null || !cards.TryGetValue(delta.SourceCardNo ?? "",out var source)
            || !IsSpell(source)) return;
        var match = Regex.Match(source.CardEffect,@"(?:让|给予)(?:一名|两名)(?:友方|敌方)?单位在?本回合内\{\{S}}([+-]\d+)");
        if (!match.Success || Regex.Count(source.CardEffect,@"\{\{S}}[+-]") != 1) return;
        var expected = int.Parse(match.Groups[1].Value);
        if (source.CardEffect.Contains("不得低于1")) expected = Math.Max(expected,Math.Min(0,1-prior));
        Check("modifierSnapshot", delta.PowerDelta == expected,$"{source.CardNo} {delta.PowerDelta}/{expected}");
    }

    // CN 143.2, 427, 475–481. Start with ink, add counters, temporary effects,
    // active text and each lower box. Never read Power or the resolved bonus tags.
    private int? PrintedMight(MatchState state, CardObjectState u, CardObjectState[] board)
    {
        int? Skip(string reason)
        {
            Sample("mightSkip/" + reason);
            CountCard("mightSkip/" + reason, u.CardNo);
            return null;
        }

        if (u.CopyFaceTransitions?.Count > 0 || u.TokenFactoryCardNo is { } original && original != u.CardNo)
            return Skip("copy");
        if (u.AttachedRuleText != null) return Skip("extraText");
        if (u.GrantedTags?.Any(t => t.StartsWith("强攻") || t.StartsWith("坚守")) == true)
            return Skip("grantedRank");
        var no = u.CardNo ?? "";
        var face = cards.GetValueOrDefault(no);
        // CN 185.3.a.1, 187.1–12: use the token's rules text even when it has no gallery entry.
        var printed = u.TokenFactoryCardNo switch
        {
            null => u.LegendEquipmentUnit is null ? face?.Power : face?.Energy,
            "OGN·271/298" or "OGN·272/298" or "OGN·273/298" or "VEN·T04" or "VEN·T06" or "UNL·T02" => 1,
            "SFD·T02" => 2,
            "OGN·274/298" or "UNL·T07" or "SFD·T01" or "VEN·T03" => 3,
            "VEN·T05" or "UNL·T06" => 0,
            "SFD·T03" or "UNL·T05" or "VEN·T02" or "RAD·T02" when u.LegendEquipmentUnit != null => 0,
            _ => null
        };
        if (printed is not int ink) return Skip("unknownBase");
        var text = face?.CardEffect ?? "";
        var change = u.UntilEndOfTurnEffects.FirstOrDefault(t => t.StartsWith("BASE_MIGHT_THIS_TURN:"));
        if (change != null)
        {
            ink = int.Parse(change.Split(':')[1]);
            Sample("baseSet");
        }
        var p = u.ControllerId!;
        var field = Field(state,u);
        var xp = state.PlayerExperience.GetValueOrDefault(p);
        bool Here(CardObjectState c) => SamePlace(state,u,c);
        bool Ally(CardObjectState c) => c.ControllerId == p;
        var friends = board.Where(c => Unit(c) && Ally(c)).ToArray();
        var others = friends.Where(c => c != u && Here(c)).ToArray();
        var gear = board.Where(c => c.AttachedToObjectId == u.ObjectId).ToArray();
        var equipment = board.Count(c => Ally(c) && c.Tags.Contains("CARD_TYPE:EQUIPMENT"));
        var mechanical = no is "SFD·T01" or "VEN·T03" || face?.Tag.Contains("机械") == true;
        var attack = Symbol(text,"强攻") + Granted(u,"强攻");
        var guard = Symbol(text,"坚守") + Granted(u,"坚守");
        if (text.Contains("如果你本回合内已经弃置过手牌") && discarded.Contains(p)) attack++;
        if (u.EmpowermentCount > 0)
        {
            var role = Regex.Match(text,@"\{\{已强化>}}\s*我获得(?:\{\{法盾}}和)?\{\{(强攻|坚守)(\d*)}}");
            if (role.Success && role.Groups[1].Value == "强攻") attack += Amount(role.Groups[2].Value);
            if (role.Success && role.Groups[1].Value == "坚守") guard += Amount(role.Groups[2].Value);
        }
        int bonus = text.Contains("把你的分数加到我的战力上") ? state.PlayerScores.GetValueOrDefault(p) : 0;
        if (text.Contains("数值等同于你废牌堆的卡牌数量")) bonus += state.PlayerZones[p].Graveyard.Count;
        if (text.Contains("如果你至少支付了{{A}}{{A}}，则我获得{{S}}+2") && state.RunePools[p].PaidPowerThisTurn >= 2) bonus += 2;
        if (text.Contains("如果你已在本回合内获得了经验值，则我获得{{S}}+1") && gainedExperience.Contains(p)) bonus++;
        if (text.Contains("消耗了不低于{{4}}的费用来打出一个法术，则我获得{{S}}+4") && paidFourForSpell.Contains(p)) bonus += 4;
        foreach (var item in gear)
        {
            if (!Lower.Value.TryGetValue(item.CardNo ?? "", out var box)) return Skip("armament");
            // CN 136.2.c: the lower box can also grant the trait checked by an aura.
            mechanical |= box.LowerText.Contains("我拥有“机械”属性");
            attack += Symbol(box.LowerText,"强攻");
            guard += Symbol(box.LowerText,"坚守");
            bonus += box.BaseMightBonus * (text.Contains("武装提供双倍基础战力加成") ? 2 : 1);
            if (box.LowerText.Contains("如果此牌是在本回合贴附到我身上的") &&
                item.UntilEndOfTurnEffects.Contains("ARMAMENT_ATTACHED_THIS_TURN")) bonus += 2;
            if (box.CardNo == "UNL-039/219" && xp >= 3) bonus++;
            if (box.CardNo == "VEN·027" && field != null && others.Length == 1) bonus += 2;
        }
        var level = Regex.Match(text, @"\{\{等级(\d+)>}}[\s]*我获得\{\{S}}\+(\d+)");
        if (level.Success && xp >= int.Parse(level.Groups[1].Value)) bonus += int.Parse(level.Groups[2].Value);
        var empowered = Regex.Match(text, @"\{\{已强化>}}\s*我获得\{\{S}}\+(\d+)");
        if (empowered.Success && u.EmpowermentCount > 0) bonus += int.Parse(empowered.Groups[1].Value);
        if (text.Contains("我每拥有1个") && face?.CardName == "凯尔") bonus += 2 * u.EmpowermentCount;
        if (text.Contains("如果我拥有增益，则我额外获得") && u.BoonCount > 0) bonus++;
        if (text.Contains("如果我独自进攻或防守") && (u.IsAttacking || u.IsDefending) && others.Length == 0) bonus += 2;
        if (text.Contains("如果我和另一名单位一起进攻") && u.IsAttacking && others.Any(c => c.IsAttacking)) bonus += 2;
        if (text.Contains("如果你在此处有其他单位") && others.Length > 0) bonus++;
        if (text.Contains("我拥有等同于此处敌方单位数量")) attack += board.Count(c => Unit(c) && !Ally(c) && Here(c));
        if (text.Contains("我拥有等同于你控制装备数量")) attack += equipment;
        if (text.Contains("每有一件友方装备，我便获得")) bonus += equipment;
        if (Regex.IsMatch(text,"你每控制一[名个]指示物单位，我便获得")) bonus += friends.Count(c => c.TokenFactoryCardNo != null);
        if (text.Contains("你每控制一名其他休眠的单位")) bonus += friends.Count(c => c != u && c.IsExhausted);
        if (text.Contains("如果你拥有不少于八枚符文") && board.Count(c => Ally(c) && c.Tags.Contains("CARD_TYPE:RUNE")) >= 8) bonus += 4;
        if (text.Contains("如果此处有一名被眩晕的敌方单位") && board.Any(c => !Ally(c) && Here(c) && Stunned(c))) bonus += 2;
        if (text.Contains("你在此处每控制一名和我同名的其他单位"))
            bonus += others.Count(c => cards.GetValueOrDefault(c.CardNo ?? "")?.CardName == face?.CardName);
        if (field != null)
        {
            if (face?.CardName == "慎的弟子" && others.Length == 1) guard += 3;
            if (text.Contains("我所处的战场每有一名拥有增益")) bonus += friends.Count(c => Here(c) && c.BoonCount > 0);
            if (text.Contains("我所处的战场你每有一名拥有")) bonus += friends.Count(c => Here(c) && c.Tags.Contains("瞬息"));
            if (face?.CardName == "满载的旅人" && board.Any(c => Here(c) && Ally(c) && HasDeploy(c))) bonus++;
            if (face?.CardName == "坚定游骑" && board.Count(c => c != u && Here(c) && Ally(c)
                && (Unit(c) || c.Tags.Contains("CARD_TYPE:EQUIPMENT"))) >= 2) bonus += 2;
        }
        var aura = 0;
        foreach (var source in board.Where(c => Ally(c) && c.AttachedToObjectId == null))
        {
            var line = Printed(source);
            if (source != u && Here(source))
            {
                if (line.Contains("此处的其他友方单位获得{{强攻}}") || line.Contains("此处的友方单位具有{{强攻}}")) attack++;
                if (line.Contains("此处的其他友方单位获得{{坚守}}")) guard++;
                if (line.Contains("此处的友方单位具有{{坚守2}}")) guard += 2;
                if (line.Contains("此处的其他友方单位获得{{S}}+1")) aura++;
                if (line.Contains("我所在战场上其他拥有增益") && field != null && u.BoonCount > 0) aura += 2;
            }
            if (source != u && line.Contains("其他友方单位获得{{S}}+2") && line.Contains("男爵巢穴")) aura += 2;
            if (line.Contains("你的所有单位具有{{S}}+2")) aura += 2;
            if (u.TokenFactoryCardNo != null && line.Contains("你的指示物单位获得{{S}}+1"))
            {
                aura++;
                Sample("tokenAura");
            }
            if (line.Contains("你的单位获得{{S}}+1。如果我{{已强化}}")) aura += source.EmpowermentCount > 0 ? 2 : 1;
            if (line.Contains("你的{{已强化}}单位获得") && source.EmpowermentCount > 0 && u.EmpowermentCount > 0) aura += 2;
            if (line.Contains("{{等级6>}} 你的单位获得") && xp >= 6) aura++;
            if (line.Contains("如果你只有一名友方单位防守") && u.IsDefending && others.Length == 0) aura += 2;
            if (mechanical && line.Contains("你的“机械”属性单位获得"))
            {
                if (line.Contains("{{强攻}}")) attack++;
                else if (line.Contains("{{坚守}}")) guard++;
                else if (line.Contains("{{S}}+1")) aura++;
            }
            if (line.Contains("你的每件武装都会提供")) attack += gear.Length;
        }
        if (field != null && state.CardObjects.TryGetValue(field, out var site))
        {
            var line = Printed(site);
            if (line.Contains("此处的所有单位获得{{S}}+1")) aura++;
            if (line.Contains("此处的英雄单位具有") && face?.CardCategoryName == "英雄单位") aura++;
            if (line.Contains("此处拥有{{壁垒}}的单位获得") && HasRank(u,"壁垒")) aura++;
            if (line.Contains("此处拥有{{瞬息}}的单位获得") && u.Tags.Contains("瞬息")) guard++;
            if (line.Contains("如果防守此处的单位落单") && u.IsDefending && others.Length == 0) aura -= 2;
            // CN 187.8–9: the nest changes movement only. Brush grants one bonus even with several traits.
            if (site.TokenFactoryCardNo == "UNL·T03")
            {
                if (no == "UNL·T02" || face?.Hero == "艾翁"
                    || face?.Tag.Split('|').Any(t => t is "鸟类" or "猫科" or "犬形" or "魄罗") == true) aura++;
                Sample("brushMight");
            }
            else if (site.TokenFactoryCardNo == "UNL·T01") Sample("nestMight");
            else if (site.TokenFactoryCardNo != null) return Skip("unknownSite");
        }
        attack += guard * Grants(u).Count(t => t == "强攻等同于坚守");

        if (gear.Length > 0) Sample("attached");
        if (aura != 0) Sample("aura");
        if (attack > 0 && u.IsAttacking) Sample("assault");
        if (guard > 0 && u.IsDefending) Sample("steadfast");
        if (level.Success && xp >= int.Parse(level.Groups[1].Value)) Sample("level");
        if (u.EmpowermentCount > 0 && text.Contains("已强化")) Sample("empowered");
        steadfast[u.ObjectId] = guard;
        bonus += extraPerBoon.GetValueOrDefault(p) * u.BoonCount;
        var temporary = u.UntilEndOfTurnPowerModifiers.Sum(m => m.PowerDelta);
        Check("temporaryLedger", temporary == u.UntilEndOfTurnPowerModifier, no);
        var value = ink + u.BoonCount + bonus + temporary + aura + (u.IsAttacking ? attack : 0) + (u.IsDefending ? guard : 0);
        if (u.IsDefending && text.Contains("如果我变为{{强力}}单位") && value >= 5) value++;
        if (Stunned(u))
        {
            var reductions = board.Count(c => Here(c) && !Ally(c) && Printed(c).Contains("此处被眩晕的敌方单位{{S}}-8,不得低于1"));
            if (reductions > 0)
            {
                // CN 479.4.e, 482: a second reduction may apply on the other side of the floor.
                if (aura < 0 || u.UntilEndOfTurnPowerModifiers.Any(m => m.PowerDelta < 0)) return Skip("mixedFloor");
                if (value > 0) value = Math.Max(1, value - 8 * reductions);
                Sample("stunFloor");
            }
        }
        return Math.Max(0, value);
    }
}
