using System.Text.RegularExpressions;
using Riftbound.Contracts;
using Riftbound.Engine;

internal sealed partial class RuleAudit
{
    private readonly HashSet<string> seenCards = [], equipmentPlayed = [], usedSites = [], hasty = [], discarded = [];
    private readonly HashSet<string> equipmentActivated = [], uncertainActivations = [];
    private readonly List<(string Player,string Id)> confirmed = [];
    private readonly HashSet<string> gainedExperience = [], paidFourForSpell = [];
    private readonly Dictionary<string,int> conquests = [];
    private readonly HashSet<string> playedHere = [], lostUnit = [];
    private readonly HashSet<(string Id,long Generation,string Ability)> used = [];

    private void ResetKeywords()
    {
        confirmed.Clear();
        extraPerBoon.Clear();
        turnPlays.Clear();
        conquests.Clear();
        playedHere.Clear();
        lostUnit.Clear();
        equipmentPlayed.Clear();
        equipmentActivated.Clear();
        uncertainActivations.Clear();
        usedSites.Clear();
        used.Clear();
        hasty.Clear();
        discarded.Clear();
        gainedExperience.Clear();
        paidFourForSpell.Clear();
    }

    private int Queued(string id, string effect) => events.Count(e => e.Kind == "TRIGGER_QUEUED"
        && Text(e,"sourceObjectId") == id && Text(e,"effectKind") == effect);

    // CN 317.2.c expires all turn-limited grants together. Longer-lived
    // printed/attached keywords must not count as temporary grants here.
    private static bool HasTemporaryStats(CardObjectState unit) =>
        unit.UntilEndOfTurnPowerModifiers.Count != 0 || Stunned(unit) || Grants(unit).Any()
        || unit.UntilEndOfTurnEffects.Any(t => t.StartsWith("BASE_MIGHT_THIS_TURN:"));

    // 国服 187.12：炸弹带部署，但 RAD 指示物目录没有效果文字。复制时看当前牌面。
    private bool HasDeploy(CardObjectState card) => card.CardNo == "RAD·T02" || Symbol(Printed(card), "部署") > 0;

    // CN 817.1.c / 817.2. Include the entering card's own aura, but not
    // providers entering later in the same instruction.
    private int PredictCount(CardObjectState card, GameEvent entry)
    {
        var count = Symbol(Printed(card), "预知");
        if (!Unit(card)) return count;
        var later = events.SkipWhile(e => e != entry).Skip(1)
            .Where(e => e.Kind is "UNIT_PLAYED_TO_BASE" or "UNIT_PLAYED_TO_BATTLEFIELD")
            .Select(e => Text(e, "sourceObjectId")).ToHashSet();
        var mechanical = cards.GetValueOrDefault(card.CardNo ?? "")?.Tag.Contains("机械") == true;
        foreach (var source in Board(after))
        {
            var host = source.AttachedRuleText?.Unit.ObjectId ?? source.ObjectId;
            if (later.Contains(host) || after.CardObjects[host].ControllerId != card.ControllerId) continue;
            var line = source.AttachedRuleText is { } copy ? cards[copy.CardNo].CardEffect ?? "" : Printed(source);
            if (host != card.ObjectId && line.Contains("其他友方单位获得{{预知}}")) count++;
            if (mechanical && line.Contains("你的“机械”属性单位获得{{预知}}")) count++;
        }
        return count;
    }

    private void Keywords()
    {
        foreach (var c in Board(after))
            if (c.CardNo != null) seenCards.Add(c.CardNo);
        // 315.1.b and 315.2.a.1 are different steps: ready triggers can
        // suspend the start of the turn before ephemeral is due.
        if ((Has("TURN_START_BEGAN") || before.TurnStartStep is "READY" or "START")
            && after.TurnStartStep is not ("READY" or "START") && after.Status == MatchStatuses.InProgress)
        {
            foreach (var c in Board(after).Where(c => c.ControllerId == after.TurnPlayerId && c.AttachedToObjectId == null
                && (Symbol(Printed(c),"瞬息") > 0 || c.Tags.Contains("瞬息"))))
            {
                var suppressed = Field(after,c) is { } at && Board(after).Any(other => other.ControllerId == c.ControllerId
                    && Field(after,other) == at && Printed(other).Contains("你在我所处战场的{{瞬息}}效果不会触发"));
                Check("ephemeral", Queued(c.ObjectId,"CAPTURED_EPHEMERAL_START_DESTROY") == (suppressed ? 0 : 1),c.CardNo ?? "");
            }
        }
        foreach (var e in events)
        {
            var id = Text(e,"sourceObjectId") ?? "";
            var p = Text(e,"playerId") ?? "";
            switch (e.Kind)
            {
                case "TURN_START_BEGAN":
                    ResetKeywords();
                    foreach (var c in Board(after))
                    {
                        if (before.CardObjects.TryGetValue(c.ObjectId,out var old) && old.ObjectGeneration == c.ObjectGeneration
                            && HasTemporaryStats(old))
                            Check("expiry", !HasTemporaryStats(c), c.CardNo ?? "");
                    }
                    break;
                case "BASE_MIGHT_SET_UNTIL_END_OF_TURN" when cards.TryGetValue(Text(e,"cardNo") ?? "", out var change):
                    var printed = Regex.Match(change.CardEffect,@"基础战力在本回合内变为(\d+)");
                    if (printed.Success) Check("baseSet",Number(e,"baseMight") == int.Parse(printed.Groups[1].Value),change.CardNo);
                    break;
                case "STACK_ITEM_RESOLVED" when before.StackItems.FirstOrDefault(t => t.StackItemId == Text(e,"stackItemId")) is { } resolved:
                    ResolvedModifier(resolved);
                    PrintedAmounts(resolved);
                    break;
                case "CARD_DISCARDED":
                    discarded.Add(p);
                    break;
                case "CARD_PLAYED":
                    if (Text(e,"cardNo") is { } no && cards.TryGetValue(no,out var face))
                    {
                        seenCards.Add(no);
                        if (face.CardEffect.Contains("{{鼓舞"))
                        {
                            var receipt = events.FirstOrDefault(t => t.Kind == "COST_PAID" && Text(t,"sourceObjectId") == id
                                && Text(t,"paymentWindow") == "PLAY_CARD");
                            var another = confirmed.Any(c => c.Player == p && c.Id != id);
                            // A separately queued skill has no declaration flag.
                            if (face.CardName is "垃圾场小霸王" or "德莱厄斯" && face.CardEffect.Contains("当你打出我时"))
                                Check("inspire", Queued(id,"CAPTURED_UNIT_EVENT_ABILITY") == (another ? 1 : 0),no);
                            else if (receipt != null && after.StackItems.FirstOrDefault(t => t.StackItemId == Text(receipt,"playId")) is { } item)
                                Check("inspire", item.PlayedAfterAnotherCardThisTurn == another, no);
                        }
                        if (IsGear(face)) equipmentPlayed.Add(p);
                        if ((IsGear(face) || IsUnit(face)) && Text(e,"destination") is { } dest && dest.StartsWith("BATTLEFIELD:"))
                        {
                            if (p == before.TurnPlayerId) usedSites.Add(dest[12..]);
                            playedHere.Add(p);
                        }
                    }
                    confirmed.Add((p,id));
                    break;
                case "EXPERIENCE_GAINED" when Number(e,"amount") > 0:
                    gainedExperience.Add(p);
                    break;
                case "COST_PAID":
                    if (Choices(e).Any(c => c.StartsWith("HASTE_READY"))) hasty.Add(id);
                    // 看本回合单次实际支付，法术后来被无效化也不撤销付款。
                    if (Text(e,"paymentWindow") == "PLAY_CARD" && Number(e,"totalManaCost") >= 4
                        && cards.TryGetValue(Text(e,"cardNo") ?? "", out var spell) && IsSpell(spell))
                        paidFourForSpell.Add(p);
                    break;
                case "ABILITY_ACTIVATED":
                    // Costs runs first. Even a free activation before gaining the Forge consumes the first use.
                    var active = before.CardObjects.GetValueOrDefault(id);
                    if (active is null || active.Tags.Contains("CARD_TYPE:EQUIPMENT"))
                    {
                        var player = Text(e,"playerId") ?? active?.ControllerId;
                        if (player is null) uncertainActivations.UnionWith(before.Seats.Keys);
                        else if (active is null) uncertainActivations.Add(player);
                        else equipmentActivated.Add(player);
                    }
                    if (active is not null && Text(e,"abilityId") is { } ability
                        && active.AttachedRuleText == null && Regex.IsMatch(Printed(active),"每回合仅[可限能]使用一次"))
                        Check("onceSkill", used.Add((id,active.ObjectGeneration,ability)),active.CardNo!);
                    break;
                case "TRIGGER_QUEUED" when before.CardObjects.TryGetValue(id,out var observer):
                    // Mandatory triggers consume the allowance even when countered, 383.3.e.
                    var kind = Text(e,"observerKind") ?? Text(e,"effectKind");
                    if (observer.AttachedRuleText == null && Printed(observer).Contains("每回合") && kind is
                        "UNIT_ENEMY_DESTROYED_HERE_ONCE_PER_TURN_CALL_RUNE" or "SOURCE_BATTLEFIELD_ENEMY_DESTROYED_ONCE_GOLD"
                        or "STANDBY_PLAYED_DRAW_OUTSIDE_TURN_DISCARD")
                        Check("onceSkill", used.Add((id,observer.ObjectGeneration,kind)),observer.CardNo!);
                    break;
                case "EQUIPMENT_PLAYED_TO_BASE" or "EQUIPMENT_PLAYED_TO_BATTLEFIELD" or "UNIT_PLAYED_TO_BASE" or "UNIT_PLAYED_TO_BATTLEFIELD":
                    if (!after.CardObjects.TryGetValue(id,out var card)) break;
                    if (Unit(card) && card.ControllerId != null)
                        foreach (var grant in turnPlays.Where(g => g.Player == card.ControllerId && g.Ready))
                            PrintedCheck("ready", grant.No, 0, e.Payload.GetValueOrDefault("isExhausted") is true ? 1 : 0);
                    var predict = PredictCount(card, e);
                    var actual = events.Count(t => t.Kind == "TRIGGER_QUEUED" && Text(t,"sourceObjectId") == id
                        && Text(t,"effectKind") == "INSIGHT_TRIGGER" && Text(t,"triggeredByEventKind") == e.Kind);
                    if (predict > 0 || actual > 0) Check("predict", actual == predict, $"{card.CardNo} {actual}/{predict}");
                    if (hasty.Remove(id)) Check("hasteReady", e.Payload.GetValueOrDefault("isExhausted") is not true,card.CardNo!);
                    if (HasDeploy(card))
                        Check("deploy", e.Kind == "EQUIPMENT_PLAYED_TO_BATTLEFIELD" && Field(after,card) != null,card.CardNo!);
                    break;
                case "UNIT_DESTROYED" when Text(e,"targetObjectId") is { } victim && before.CardObjects.TryGetValue(victim,out var dead):
                    if (dead.ControllerId != null) lostUnit.Add(dead.ControllerId);
                    LastBreath(dead, e);
                    break;
                case "BATTLEFIELD_CONQUERED" or "BATTLEFIELD_HELD" when after.Status == MatchStatuses.InProgress:
                    if (e.Kind == "BATTLEFIELD_CONQUERED") conquests[p] = conquests.GetValueOrDefault(p) + 1;
                    var field = Text(e,"battlefieldObjectId");
                    if (field == null) break;
                    foreach (var source in Board(after).Where(c => Field(after,c) == field))
                    {
                        if (e.Kind == "BATTLEFIELD_HELD" && source.ControllerId != p && HasDeploy(source))
                            Check("deployHold", events.Count(t => t.Kind == "TRIGGER_QUEUED"
                                && Text(t,"sourceObjectId") == source.ObjectId && Text(t,"controllerId") == source.ControllerId
                                && Text(t,"effectKind") == "HOLD_DEPLOYMENT_OPPONENT_HELD_DESTROY"
                                && Text(t,"triggeredByEventKind") == "BATTLEFIELD_HELD") == 1, source.CardNo!);
                        if (source.ControllerId == p && Unit(source) && Symbol(Printed(source),"狩猎") > 0)
                            Check("huntTrigger", Queued(source.ObjectId,"HOLD_EXPERIENCE") > 0, source.CardNo!);
                    }
                    break;
                case "TRIGGER_RESOLVED" when Text(e,"effectKind") == "HOLD_EXPERIENCE":
                    var stack = before.StackItems.LastOrDefault(t => t.SourceObjectId == id && t.EffectKind == "HOLD_EXPERIENCE");
                    if (stack != null && cards.TryGetValue(stack.CardNo,out var hunter) && Symbol(hunter.CardEffect,"狩猎") is > 0 and var xp
                        && before.CardObjects.TryGetValue(id,out var c0) && c0.AttachedRuleText == null
                        && !Board(before).Any(g => g.AttachedToObjectId == id) && c0.GrantedTags?.Any(t => t.StartsWith("狩猎")) != true)
                        Check("huntXp", events.Any(t => t.Kind == "EXPERIENCE_GAINED" && Text(t,"sourceObjectId") == id
                            && Text(t,"playerId") == stack.ControllerId && Number(t,"amount") == xp),stack.CardNo);
                    break;
            }
        }
    }

    // CN 808.1.d: track signed changes up to death, before attached gear falls off.
    private int? MightAtDeath(string id, GameEvent destruction)
    {
        if (!calculated.TryGetValue(id, out var might)) return null;
        foreach (var e in events)
        {
            if (e == destruction) return might;
            if (e.Kind is "PRIORITY_PASSED" or "STACK_ITEM_RESOLVED" or "DAMAGE_APPLIED"
                or "COMBAT_DAMAGE_ASSIGNED" or "TRIGGER_QUEUED") continue;
            if (e.Kind != "POWER_MODIFIED_UNTIL_END_OF_TURN") return null;
            if (Text(e, "targetObjectId") != id) continue;
            // A displayed zero may already represent negative Might.
            if (calculated[id] == 0 || !e.Payload.ContainsKey("appliedPowerDelta")) return null;
            might += Number(e, "appliedPowerDelta");
        }
        return null;
    }

    // CN 808.1–2. Each independent line triggers, including attached lower text.
    private void LastBreath(CardObjectState dead, GameEvent destruction)
    {
        if (dead.AttachedRuleText != null) return;
        int lines = Regex.Count(Printed(dead),@"(?m)^\s*\{\{绝念>?}}");
        if (dead.EmpowermentCount > 0 && Printed(dead).Contains("{{已强化>}}{{>绝念>}}")) lines++;
        var board = Board(before).ToArray();
        var conditional = false;
        if (lines > 0 && Printed(dead).Contains("如果我为{{强力}}单位"))
        {
            if (MightAtDeath(dead.ObjectId, destruction) is not int might) return;
            conditional = true;
            if (might < 5) lines--;
        }
        if (lines > 0 && (Printed(dead).Contains("未处于落单状态") || Printed(dead).Contains("如果此处没有其他友方单位")))
        {
            conditional = true;
            var alone = !board.Any(c => Unit(c) && c.ObjectId != dead.ObjectId && c.ControllerId == dead.ControllerId
                && SamePlace(before,c,dead));
            if (alone == Printed(dead).Contains("未处于落单状态")) lines--;
        }
        foreach (var gear in board.Where(c => c.AttachedToObjectId == dead.ObjectId))
            if (Lower.Value.TryGetValue(gear.CardNo ?? "",out var box)) lines += Symbol(box.LowerText,"绝念");
        if (lines == 0 && !conditional) return;
        var expected = lines * (1 + board.Count(c => c.ControllerId == dead.ControllerId &&
            (Printed(c).Contains("你的所有{{绝念}}效果") ||
             Field(before,dead) is { } place && Field(before,c) == place && Printed(c).Contains("此处所有友方的{{绝念}}效果额外触发一次"))));
        if (conditional) Sample("conditionalLastBreath");
        if (expected > 1) Sample("multipleLastBreath");
        var actual = events.Count(t => t.Kind == "TRIGGER_QUEUED" && Text(t,"sourceObjectId") == dead.ObjectId
            && Text(t,"triggeredByEventKind") == "UNIT_DESTROYED");
        Check("lastBreath", expected == actual, $"{dead.CardNo} {actual}/{expected}");
    }
}
