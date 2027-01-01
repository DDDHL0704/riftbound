using System.Text.RegularExpressions;
using Riftbound.Engine;

internal sealed partial class RuleAudit
{
    private void PrintedCheck(string kind, string no, int expected, int actual)
    {
        CountCard("ink/" + kind, no);
        Check("ink/" + kind, expected == actual, $"{no} {actual}/{expected}");
    }

    private readonly List<(string Player, string Source, string No, bool Ready)> turnPlays = [];

    // CN 383, 420.4: start with the plays, so a completely missing trigger is observable.
    private void PrintedObservers()
    {
        // CN 420.4.a: a spell only counts for triggers once it finishes resolving.
        var plays = after.CardPlays.Resolved.ExceptBy(before.CardPlays.Resolved.Select(p => p.PlayId), p => p.PlayId).ToArray();
        if (plays.Length == 0 && !Has("UNIT_PLAYED_TO_BASE") && !Has("UNIT_PLAYED_TO_BATTLEFIELD")) return;
        var entered = events.Where(e => e.Kind is "UNIT_PLAYED_TO_BASE" or "UNIT_PLAYED_TO_BATTLEFIELD")
            .Select(e => after.CardObjects.GetValueOrDefault(Text(e,"sourceObjectId") ?? "")).OfType<CardObjectState>().ToArray();
        foreach (var group in turnPlays.Where(g => !g.Ready).GroupBy(g => g.Source))
        {
            var grant = group.First();
            var n = entered.Count(u => u.ControllerId == grant.Player);
            if (n > 0) PrintedCheck("teamBoon", grant.No, n * group.Count(), Queued(grant.Source, "DELAYED_FRIENDLY_UNIT_PLAYED_BOON"));
        }
        foreach (var c in Board(before).Where(Unit))
        {
            if (c.CardNo == null || c.AttachedRuleText != null || !after.CardObjects.TryGetValue(c.ObjectId, out var now)
                || now.ObjectGeneration != c.ObjectGeneration || now.CardNo != c.CardNo || now.ControllerId != c.ControllerId) continue;
            var line = Printed(c);
            int n;
            if (line.Contains("当你打出另一名单位时，"))
                n = entered.Count(u => u.ObjectId != c.ObjectId && u.ControllerId == c.ControllerId);
            else if (line.Contains("每当你打出一张法术牌时，") || line.Contains("每当你打出一个法术时，"))
                n = plays.Count(p => p.PlayerId == c.ControllerId && cards.TryGetValue(p.CardNo, out var f) && IsSpell(f));
            else continue;
            if (n > 0) PrintedCheck("observer", c.CardNo, n, events.Count(e => e.Kind == "TRIGGER_QUEUED"
                && Text(e,"sourceObjectId") == c.ObjectId));
        }
    }

    private static int Quantity(string text) => text switch
    {
        "一" => 1, "两" or "二" => 2, "三" => 3, "四" => 4, _ => int.Parse(text)
    };

    // One completed instruction with a literal amount. The event ledger alone
    // cannot catch a missing instruction or a wrong amount shared by state and event.
    private void PrintedAmounts(StackItemState item)
    {
        if (!cards.TryGetValue(item.CardNo, out var card) || item.EffectRepeatCount != 1
            || item.ModeExecutions != null || events.Count(e => e.Kind == "STACK_ITEM_RESOLVED") != 1) return;
        var p = item.ControllerId;
        var no = card.CardNo;
        var text = Regex.Replace(card.CardEffect, "（[^）]*）", "").Trim();
        var spell = IsSpell(card);
        // A delayed trigger may carry the same card number as the spell that created it.
        if (spell && !after.CardPlays.Resolved.Any(play => play.PlayId == item.StackItemId)) return;
        if (!spell && !item.SourceConfirmed)
        {
            if (item.EffectKind.Contains("_SCORE_") && Regex.Match(text, @"：获得(\d+)分。") is { Success: true } points)
                PrintedCheck("score", no, Quantity(points.Groups[1].Value), after.PlayerScores[p] - before.PlayerScores[p]);
            return;
        }
        if (!spell)
        {
            var entry = Regex.Match(text, @"(?:^|\n)当你打出(?:我|此牌)时，([^\n]+)");
            if (!entry.Success) return;
            text = entry.Groups[1].Value;
        }
        if (text.Contains("在本回合内，你打出的所有单位以活跃状态进场") || text.Contains("在本回合内，友方单位以活跃状态进场"))
            turnPlays.Add((p, item.SourceObjectId, no, true));
        if (text.Contains("在本回合内，每当一名友方单位被打出时，给予其增益"))
            turnPlays.Add((p, item.SourceObjectId, no, false));
        if (Regex.IsMatch(text, "如果其中|如果你亮出|改为|弃置|如果你从|你可以选择|每控制|每有|若如此|选择一项|请选择|额外伤害|改成|再次打出")) return;
        var targets = item.TargetObjectIds;
        var board = Board(before).ToArray();
        var units = board.Where(Unit).ToArray();
        var live = units.Where(u => targets.Contains(u.ObjectId)
            && (item.TargetGenerations?.GetValueOrDefault(u.ObjectId) ?? u.ObjectGeneration) == u.ObjectGeneration).ToArray();
        if (targets.Count > 0 && live.Length != targets.Count) return;
        if (text.Contains("战场上") && live.Any(u => Field(before,u) == null)) return;
        if (text.Contains("友方单位") && live.Any(u => u.ControllerId != p)) return;
        if (text.Contains("敌方单位") && live.Any(u => u.ControllerId == p)) return;

        var old = before.PlayerZones[p];
        var next = after.PlayerZones[p];
        var call = Regex.Match(text, @"(?:^|\n)召出([一两二三四\d]+)枚休眠的符文。");
        if (call.Success)
        {
            var n = Math.Min(Quantity(call.Groups[1].Value), old.RuneDeck.Count);
            PrintedCheck("call", no, n, old.RuneDeck.Take(n).Count(id => next.Base.Contains(id) && after.CardObjects[id].IsExhausted));
            PrintedCheck("runeDeck", no, n, old.RuneDeck.Count - next.RuneDeck.Count);
        }
        var draw = Regex.Match(text, @"(?:^|[。\n]|，然后)抽([一两二三四\d]+)张牌。$");
        if (draw.Success && !text.Contains("如果你无法") && !Has("BURNOUT_APPLIED"))
        {
            var n = Quantity(draw.Groups[1].Value);
            if (old.MainDeck.Count >= n)
            {
                PrintedCheck("draw", no, n, next.Hand.Count - old.Hand.Count);
                if (!text.Contains("洞察")) PrintedCheck("top", no, n, old.MainDeck.Take(n).Count(next.Hand.Contains));
            }
        }
        if (Regex.Match(text, @"^获得(\d+)经验。$") is { Success: true } xp)
            PrintedCheck("xp", no, Quantity(xp.Groups[1].Value),
                after.PlayerExperience.GetValueOrDefault(p) - before.PlayerExperience.GetValueOrDefault(p));

        if (Regex.IsMatch(text, @"(?:^|\n)给予(?:另一名|一名|最多两名其他)友方单位增益。"))
            foreach (var u in live)
                if (after.CardObjects.TryGetValue(u.ObjectId, out var now) && now.ObjectGeneration == u.ObjectGeneration)
                    PrintedCheck("boon", no, 1, now.BoonCount);
        if (text.Contains("让一名友方单位返回其所属的手牌，然后"))
            foreach (var u in live.Where(u => u.TokenFactoryCardNo == null && u.OwnerId != null))
                PrintedCheck("return", no, 1, after.PlayerZones[u.OwnerId!].Hand.Contains(u.ObjectId) ? 1 : 0);
        if (Regex.IsMatch(text, @"(?:^|\n)摧毁(?:战场上|战场中)?的?一名(?:敌方)?单位。$")
            && !Has("UNIT_RECALLED_TO_BASE") && !events.Any(e => e.Payload.ContainsKey("replacementEffectId")))
            foreach (var u in live)
            {
                var gone = u.TokenFactoryCardNo != null ? !after.CardObjects.ContainsKey(u.ObjectId)
                    : after.PlayerZones[u.OwnerId!].Graveyard.Contains(u.ObjectId);
                PrintedCheck("destroy", no, 1, gone ? 1 : 0);
            }

        var hit = Regex.Match(text, @"(?:^|\n|，然后)对(所有战场上的|所有基地里的所有|(?:战场上的|同一位置的)?(?:一名|最多[一两二三四]名)(?:敌方)?)单位各?造成(\d+)点伤害");
        if (!hit.Success || text.Contains("不得") || text.Contains("作为打出此牌的额外费用") || board.Any(c => Printed(c).Contains("下一个法术造成的伤害"))) return;
        IEnumerable<CardObjectState> recipients = hit.Groups[1].Value switch
        {
            "所有战场上的" => units.Where(u => Field(before,u) != null),
            "所有基地里的所有" => units.Where(u => Field(before,u) == null),
            _ => live
        };
        var bonus = board.Where(c => c.ControllerId == p).Sum(c =>
        {
            var line = c.AttachedToObjectId != null && Lower.Value.TryGetValue(c.CardNo ?? "", out var box)
                ? box.LowerText : Printed(c);
            var m = Regex.Match(line, @"你的法术和技能造成的伤害\+(\d+)");
            return m.Success ? Quantity(m.Groups[1].Value) : 0;
        });
        foreach (var u in recipients)
        {
            var hits = events.Where(e => e.Kind == "DAMAGE_APPLIED" && Text(e,"targetObjectId") == u.ObjectId).ToArray();
            if (hits.Any(e => e.Payload.ContainsKey("preventedDamage")) || hits.Length > 1) continue;
            var at = Field(before,u);
            var gate = at != null && Printed(before.CardObjects[at]).Contains("法术和技能对此处的单位造成的伤害+1") ? 1 : 0;
            var expected = Quantity(hit.Groups[2].Value) + gate + bonus;
            PrintedCheck("damage", no, expected, hits.Sum(e => Number(e,"damage")));
            if (after.CardObjects.TryGetValue(u.ObjectId, out var now) && now.ObjectGeneration == u.ObjectGeneration
                && !Has("DAMAGE_REMOVED") && !Has("BATTLE_CLOSED") && !Has("UNIT_RECALLED_TO_BASE"))
                PrintedCheck("marked", no, expected, now.Damage - u.Damage);
        }
    }
}
