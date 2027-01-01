using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;

internal sealed partial class RuleAudit
{
    private void Numbers()
    {
        foreach (var (player, z) in after.PlayerZones)
        {
            if (!before.PlayerZones.TryGetValue(player, out var old)) continue;
            var personal = events.Where(e => Text(e,"playerId") == player).ToArray();
            if (personal.Any(e => e.Kind == "CARD_DRAWN") && !Has("BURNOUT_APPLIED"))
            {
                var n = personal.Where(e => e.Kind == "CARD_DRAWN").Sum(e => Number(e,"count"));
                var received = z.Hand.Intersect(old.MainDeck).Count();
                // CN 414.1.a. A draw followed by returning a hand card can put the drawn
                // card straight back. The event intentionally omits its private identity.
                if (personal.Count(e => e.Kind == "HAND_CARD_PUT_IN_MAIN_DECK") == 1)
                {
                    var hand = old.Hand.Concat(old.MainDeck.Take(n)).ToHashSet();
                    var returned = hand.Except(z.Hand).ToArray();
                    var rest = old.MainDeck.Skip(n);
                    Check("draw", hand.Count == old.Hand.Count + n && returned.Length == 1
                        && z.Hand.Count == hand.Count - 1 && z.Hand.All(hand.Contains)
                        && (z.MainDeck.SequenceEqual(rest.Prepend(returned[0]))
                            || z.MainDeck.SequenceEqual(rest.Append(returned[0]))));
                }
                else Check("draw", n == received, $"{n}/{received}");
            }
            if (personal.Any(e => e.Kind == "RUNES_CALLED") && !Has("RUNE_RECYCLED"))
            {
                var n = personal.Where(e => e.Kind == "RUNES_CALLED").Sum(e => Number(e,"count"));
                // 417.5.a、431.1：先回收再召出时，同一枚符文可以在这一步重新回到基地。
                var recycled = personal.Where(e => e.Kind == "CARDS_RECYCLED"
                        && Text(e,"sourceZone") is "FIELD" or "BASE" && Text(e,"destinationZone") == "RUNE_DECK")
                    .SelectMany(e => (IEnumerable<string>)e.Payload["cardIds"]!);
                Check("runes", n == z.Base.Intersect(old.RuneDeck.Concat(recycled)).Count());
            }
            if (!Has("RUNE_POOL_CLEARED") && before.RunePools.TryGetValue(player, out var start)
                && after.RunePools.TryGetValue(player, out var finish))
            {
                var earned = personal.Where(e => e.Kind == "POWER_GAINED").Sum(e =>
                    Number(e, e.Payload.ContainsKey("generatedPower") ? "generatedPower" : e.Payload.ContainsKey("amount") ? "amount" : "power")
                    + (e.Payload.GetValueOrDefault("generatedPowerByTrait") is IReadOnlyDictionary<string,int> traits ? traits.Values.Sum() : 0));
                var spent = personal.Where(e => e.Kind == "COST_PAID").Sum(e =>
                    Number(e, e.Payload.ContainsKey("totalPowerCost") ? "totalPowerCost" : "power"));
                // SFD·083/221 converts power to the same amount of mana, with a resource
                // receipt instead of a separate COST_PAID event (CN 337.2).
                foreach (var skill in personal.Where(e => e.Kind == "RESOURCE_SKILL_RESOLVED"
                    && Text(e, "abilityId") == P4ActivatedAbilityCatalog.HextechAnomalyResourceAbilityId))
                {
                    var converted = Number(skill, "generatedMana");
                    Check("conversion", finish.Mana - start.Mana == converted);
                    spent += converted;
                }
                if (earned != 0 || spent != 0 || Power(start) != Power(finish))
                    Check("power", earned - spent == Power(finish) - Power(start),
                        $"{earned}-{spent}/{Power(finish)-Power(start)}");
            }
        }
        foreach (var group in events.Where(e => e.Kind is "DAMAGE_APPLIED" or "POWER_MODIFIED_UNTIL_END_OF_TURN")
            .GroupBy(e => (e.Kind, Id: Text(e,"targetObjectId"))))
        {
            var id = group.Key.Id;
            if (id == null || !before.CardObjects.TryGetValue(id,out var old)
                || !after.CardObjects.TryGetValue(id,out var next) || next.ObjectGeneration != old.ObjectGeneration) continue;
            if (group.Key.Kind == "DAMAGE_APPLIED")
            {
                if (!Has("DAMAGE_REMOVED") && !Has("BATTLE_CLOSED") && !Has("TURN_END_CLEANUP_STARTED"))
                {
                    // CN 369.1, 460.1. Ordinary recalls preserve damage. A replacement such as
                    // 鲜血祭坛 explicitly clears it before the unit goes back to base.
                    var damage = old.Damage;
                    foreach (var e in events.Where(e => Text(e, "targetObjectId") == id))
                    {
                        if (e.Kind == "DAMAGE_APPLIED") damage += Number(e, "damage");
                        // The Sett receipt names the source instead of repeating the new damage total.
                        if (e.Kind == "UNIT_RECALLED_TO_BASE" && e.Payload.ContainsKey("replacementEffectId")
                            && (e.Payload.GetValueOrDefault("damage") is 0
                                || Text(e, "sourceObjectId") is { } source && before.CardObjects.TryGetValue(source, out var origin)
                                && Printed(origin).Contains("移除该单位所受伤害"))) damage = 0;
                    }
                    Check("damage", damage == next.Damage);
                }
            }
            else if (!Has("POWER_MODIFIER_EXPIRED"))
            {
                var delta = group.Sum(e => Number(e,e.Payload.ContainsKey("appliedPowerDelta") ? "appliedPowerDelta" : "powerDelta"));
                Check("might", next.UntilEndOfTurnPowerModifier - old.UntilEndOfTurnPowerModifier == delta,
                    $"{delta}/{next.UntilEndOfTurnPowerModifier-old.UntilEndOfTurnPowerModifier}");
            }
        }
    }

    // Read visible Might from the previous public board, never the engine's
    // assignment pool, calculated lethal thresholds or suggested target order.
    private IReadOnlyDictionary<string, SnapshotDto>? views;
    private static Dictionary<string,int> Might(IReadOnlyDictionary<string, SnapshotDto> snapshots)
    {
        var values = new Dictionary<string,int>();
        foreach (var player in snapshots.Values.First().Players.Values)
        {
            var objects = JsonSerializer.SerializeToElement(player,JsonSerializerOptions.Web).GetProperty("objects");
            foreach (var item in objects.EnumerateObject())
                values[item.Name] = item.Value.GetProperty("effectivePower").GetInt32();
        }
        return values;
    }

    private readonly List<CombatDamageAssignmentDto> submitted = [];

    private void Combat(GameCommand command, ResolutionResult result)
    {
        var previous = views;
        views = result.Snapshots;
        if (previous != null && command is AssignCombatDamageCommand { Assignments: { } assigned } damage)
        {
            var power = Might(previous);
            var units = Participants(damage.BattlefieldId);
            var side = units.Where(c => c.ControllerId == actor).ToArray();
            var targets = units.Where(c => c.ControllerId != actor).ToArray();
            var sum = side.Sum(c => Contribution(c, units, power));
            Check("combat", assigned.Sum(a => a.Damage) == sum && assigned.All(a => a.Damage > 0
                && side.Any(c => c.ObjectId == a.SourceObjectId) && targets.Any(c => c.ObjectId == a.TargetObjectId)),
                $"{assigned.Sum(a => a.Damage)}/{sum}");
            if (units.All(c => calculated.ContainsKey(c.ObjectId)))
            {
                foreach (var c in side)
                {
                    var points = assigned.Where(a => a.SourceObjectId == c.ObjectId).Sum(a => a.Damage);
                    Check(Stunned(c) ? "stunPool" : "sourcePool", points == Contribution(c, units, calculated), c.CardNo ?? "");
                }
                power = calculated;
            }
            if (targets.Length > 1) Allocation(assigned, targets, power);
            submitted.AddRange(assigned);
        }
        if (previous != null && command is DeclareBattleCommand declare && Has("BATTLE_CLEANUP_COMPLETED"))
        {
            // One unit per side: no separate allocation commands. Check both sides,
            // including a missing damage event, unless a replacement changes the amount.
            var units = Participants(declare.BattlefieldId);
            var hits = events.Where(e => e.Kind == "DAMAGE_APPLIED" && Text(e, "combatRole") != null).ToArray();
            if (units.Length == 2 && units[0].ControllerId != units[1].ControllerId
                && !units.Any(ModifiedDamage) && !hits.Any(e => e.Payload.ContainsKey("preventedDamage")))
            {
                var independent = units.All(c => calculated.ContainsKey(c.ObjectId));
                var power = independent ? calculated : Might(previous);
                foreach (var unit in units)
                {
                    var expected = Contribution(unit, units, power);
                    var given = hits.Where(e => Text(e, "sourceObjectId") == unit.ObjectId).ToArray();
                    var other = units.Single(t => t != unit);
                    if (independent) Check("printedDuel", given.Sum(e => Number(e,"damage")) == expected, unit.CardNo!);
                    Check("duelDamage", given.Sum(e => Number(e, "damage")) == expected
                        && given.All(e => Text(e, "targetObjectId") == other.ObjectId),
                        $"{given.Sum(e => Number(e, "damage"))}/{expected} {unit.CardNo}/{other.CardNo}");
                }
            }
        }

        if (command is DeclareBattleCommand or AssignCombatDamageCommand)
            foreach (var end in events.Where(e => e.Kind == "BATTLE_CLEANUP_COMPLETED"))
                if (end.Payload.GetValueOrDefault("continuation") is BattleResultContinuation outcome)
                    Overkill(outcome);

        foreach (var e in events.Where(e => e.Kind == "COMBAT_DAMAGE_ASSIGNED"))
        {
            // 467.2.c.1.a. Both players submit independently before damage is applied.
            Check("assigned", e.Payload.GetValueOrDefault("assignments") is IEnumerable<CombatDamageAssignmentDto> both
                && both.OrderBy(a => a.SourceObjectId).ThenBy(a => a.TargetObjectId).ThenBy(a => a.Damage)
                    .SequenceEqual(submitted.OrderBy(a => a.SourceObjectId).ThenBy(a => a.TargetObjectId).ThenBy(a => a.Damage)));
            var hits = events.Where(t => t.Kind == "DAMAGE_APPLIED" && Text(t,"combatRole") != null).ToArray();
            if (!hits.Any(t => t.Payload.ContainsKey("preventedDamage")) && !Has("DAMAGE_PREVENTED")
                && submitted.All(a => !ModifiedDamage(before.CardObjects[a.TargetObjectId])))
                foreach (var pair in submitted.GroupBy(a => (a.SourceObjectId,a.TargetObjectId)))
                    Check("allocatedHits", hits.Where(t => Text(t,"sourceObjectId") == pair.Key.SourceObjectId
                        && Text(t,"targetObjectId") == pair.Key.TargetObjectId).Sum(t => Number(t,"damage")) == pair.Sum(a => a.Damage));
            submitted.Clear();
        }
        if (Has("BATTLE_CLOSED")) submitted.Clear();
        if (!AtRest(after)) return;
        var damaged = after.CardObjects.Values.Where(c => Unit(c) && c.Damage > 0
            && after.ObjectLocations.GetValueOrDefault(c.ObjectId)?.Zone is "BASE" or "BATTLEFIELD").ToArray();
        if (Has("BATTLE_CLEANUP_COMPLETED"))
            Check("wipe", damaged.Length == 0);
        if (damaged.Length == 0 || after.Status != MatchStatuses.InProgress) return;
        var live = Might(result.Snapshots);
        foreach (var c in damaged)
            Check("lethal", c.Damage < live[c.ObjectId], $"{c.Damage}/{live[c.ObjectId]}");
    }

    private CardObjectState[] Participants(string field) => before.CardObjects.Values.Where(c => Unit(c)
        && before.ObjectLocations.GetValueOrDefault(c.ObjectId)?.BattlefieldObjectId == field).ToArray();

    // Printed restrictions affect contribution, not the Might needed to destroy a unit.
    private int Contribution(CardObjectState unit, CardObjectState[] units, Dictionary<string, int> power)
    {
        if (unit.UntilEndOfTurnEffects.Contains("STUNNED") || unit.Tags.Contains("眩晕")) return 0;
        var might = power[unit.ObjectId];
        if (units.Any(t => t.ControllerId != unit.ControllerId && power[t.ObjectId] > might
            // The two official printings of Vilemaw phrase the same restriction differently.
            && (Printed(t).Contains("此处战力低于我的敌方单位无法造成战斗伤害")
                || Printed(t).Contains("此处战力低于我的敌方单位无法在战斗中造成伤害")))) return 0;
        var text = Printed(unit);
        if (text.Contains("除非我所在的战场上受你控制的其他单位有且仅有一个"))
            return units.Count(c => c.ControllerId == unit.ControllerId) == 2 ? might : 0;
        if (text.Contains("除非此处有一件友方装备，否则我无法造成战斗伤害"))
            return before.CardObjects.Values.Any(t => !t.IsFaceDown && t.ControllerId == unit.ControllerId
                && t.Tags.Contains("CARD_TYPE:EQUIPMENT") && before.ObjectLocations.GetValueOrDefault(t.ObjectId)
                    ?.BattlefieldObjectId == before.ObjectLocations[unit.ObjectId].BattlefieldObjectId) ? might : 0;
        return text.Contains("我无法造成战斗伤害") ? 0 : might;
    }

    private bool ModifiedDamage(CardObjectState unit) =>
        unit.UntilEndOfTurnEffects.Any(t => t.Contains("PREVENT") || t.Contains("IMMUNE") || t.Contains("DOUBLE"))
        || Printed(unit).Contains("抵挡") || Printed(unit).Contains("免疫伤害");

    // CN 467.2.c.3–5, SFD·120, UNL-018. Only excess assigned to defenders
    // counts at conquest. Marked damage lowers the lethal threshold.
    private int Lethal(CardObjectState unit, int might)
    {
        if (Board(before).Any(c => Unit(c) && c.ControllerId != unit.ControllerId
            && Printed(c).Contains("你造成的任意数量伤害，都足以将敌方单位摧毁"))) return 1;
        return Math.Max(1,might - unit.Damage);
    }

    private void Overkill(BattleResultContinuation outcome)
    {
        var units = Participants(outcome.BattlefieldId);
        var defenders = units.Where(c => c.ControllerId == outcome.DefendingPlayerId).ToArray();
        if (defenders.Length == 0 || units.Any(c => !calculated.ContainsKey(c.ObjectId) || ModifiedDamage(c))
            || Has("DAMAGE_PREVENTED") || events.Any(e => e.Payload.ContainsKey("preventedDamage"))) return;
        int excess;
        if (submitted.Count > 0)
            excess = defenders.Sum(d => Math.Max(0,submitted.Where(a => a.TargetObjectId == d.ObjectId).Sum(a => a.Damage)
                - Lethal(d,calculated[d.ObjectId])));
        else if (units.Length == 2 && defenders.Length == 1)
            excess = Math.Max(0,Contribution(units.Single(c => c != defenders[0]),units,calculated)
                - Lethal(defenders[0],calculated[defenders[0].ObjectId]));
        else return;
        Check("overkill", outcome.AssignedOverkillDamage == excess, $"{outcome.AssignedOverkillDamage}/{excess}");
        if (excess > 0) Sample("excess");
    }

    private void Allocation(IReadOnlyList<CombatDamageAssignmentDto> assigned, CardObjectState[] targets,
        Dictionary<string,int> power)
    {
        // CN 467.2.c.5 and .10 change the lethal threshold, not the attacker's pool.
        if (targets.Any(ModifiedDamage)) return;
        int Need(CardObjectState c) => Lethal(c, power[c.ObjectId]);
        int Given(CardObjectState c) => assigned.Where(a => a.TargetObjectId == c.ObjectId).Sum(a => a.Damage);
        Check("lethalOrder", targets.Count(c => Given(c) > 0 && Given(c) < Need(c)) <= 1
            && (!targets.Any(c => Given(c) > Need(c)) || targets.All(c => Given(c) >= Need(c))));
        if (targets.Any(c => Given(c) > Need(c))) Sample("overflow");
        var ignoreFront = Field(before, targets[0]) is { } field && Board(before).Any(c =>
            c.ControllerId == actor && Field(before,c) == field && Printed(c).Contains("你在此处的战斗伤害分配无视{{壁垒}}"));
        // 467.2.c.6–7：莉莉娅等在场来源授予的壁垒和印刷壁垒同序。
        bool Front(CardObjectState c) => !ignoreFront && (HasRank(c,"壁垒") || c.TokenFactoryCardNo is not null
            && Board(before).Any(source => source.ControllerId == c.ControllerId
                && Printed(source).Contains("你的指示物单位获得{{壁垒}}")));
        bool Rear(CardObjectState c) => HasRank(c,"后排");
        foreach (var c in targets)
        {
            var others = targets.Where(t => t != c).ToArray();
            var first = Given(c) >= Need(c) || others.Where(t => !Front(t)).All(t => Given(t) == 0);
            var last = Given(c) == 0 || others.Where(t => !Rear(t)).All(t => Given(t) >= Need(t));
            if (Front(c) && Rear(c)) Check("bothRanks", first || last);
            else if (Front(c)) Check("front", first);
            else if (Rear(c)) Check("rear", last);
        }
    }
}
