using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.ConformanceTests;

public sealed partial class PromptCommandAuditTests
{
    private static IEnumerable<T[]> Groups<T>(T[] ids, int min, int max)
    {
        if (min == 0) yield return [];
        for (var n = Math.Max(1, min); n <= Math.Min(max, ids.Length); n++)
        {
            // A token army can have far more than twelve members. Take circular
            // slices at each size before constructing the exponential group set.
            if (ids.Length > 12 && n > 1 && n < ids.Length - 1)
            {
                for (int i = 0; i < ids.Length; i++)
                    yield return ids.Concat(ids).Skip(i).Take(n).ToArray();
                continue;
            }
            var indices = Enumerable.Range(0, n).ToArray();
            while (true)
            {
                yield return indices.Select(i => ids[i]).ToArray();
                int k = n - 1;
                while (k >= 0 && indices[k] == ids.Length - n + k) k--;
                if (k < 0) break;
                indices[k]++;
                for (int j = k + 1; j < n; j++) indices[j] = indices[j - 1] + 1;
            }
        }
    }

    // CN 144.3 allows different origins. Group movement infers each origin
    // and the roam cost when they are absent from the shared command.
    private static IEnumerable<GameCommand> MovementGroups(IEnumerable<MoveUnitCommand> commands)
    {
        foreach (var rows in commands.GroupBy(m => m.Destination))
        {
            var ids = rows.Select(r => r.SourceObjectId).Distinct().ToArray();
            foreach (var group in Groups(ids, 2, ids.Length))
                yield return new MoveUnitCommand(group[0], "", rows.Key, [], group);
        }
    }

    // CN 467.2.c. Damage is a side pool. Enumerate equal-priority target orders
    // and each choice of first/last for a unit with both priorities.
    private static IEnumerable<AssignCombatDamageCommand> CombatOptions(ActionPromptDto prompt)
    {
        var m = JsonSerializer.SerializeToElement(prompt.View!.Metadata);
        var pool = m.GetProperty("assignableDamagePool").EnumerateObject().ToArray();
        var targets = Ids(Value(Value(m, "legalTargets"), pool.First().Name));
        var immune = Ids(Value(m, "damageImmuneTargetIds"));
        var required = targets.Except(immune).ToArray();
        var lethal = Value(m, "lethalDamageThreshold");
        var priorities = Value(m, "targetPriorityOptions");
        var chosen = new Dictionary<string, int>();
        IEnumerable<string[]> Orders(int i)
        {
            if (i == required.Length)
            {
                foreach (var order in Tuples(_ => required, required.Length, required.Length))
                    yield return order.OrderBy(id => chosen[id]).ToArray();
                yield break;
            }
            foreach (var priority in Items(Value(priorities, required[i])))
            {
                chosen[required[i]] = priority.GetInt32();
                foreach (var order in Orders(i + 1)) yield return order;
            }
        }
        IEnumerable<string[]> orders = required.Length == 0
            ? targets.Select(t => new[] { t }) : Orders(0);
        foreach (var order in orders.Take(256))
        {
            var assigned = new Dictionary<string, int>();
            var rows = new List<CombatDamageAssignmentDto>();
            foreach (var source in pool)
            {
                var left = source.Value.GetInt32();
                foreach (var id in order)
                {
                    var amount = id == order[^1] ? left : Math.Min(left, Number(lethal, id) - assigned.GetValueOrDefault(id));
                    if (amount <= 0) continue;
                    rows.Add(new(source.Name, id, amount));
                    assigned[id] = assigned.GetValueOrDefault(id) + amount;
                    left -= amount;
                }
            }
            yield return new(m.GetProperty("battleId").ToString(), m.GetProperty("battlefieldId").ToString(), rows);
        }
    }

    internal static IEnumerable<GameCommand> Offered(MatchState state, ActionPromptDto prompt)
    {
        var listed = Listed(prompt, state, allSources: true).ToArray();
        foreach (var c in listed) yield return c;
        foreach (var c in MovementGroups(listed.OfType<MoveUnitCommand>())) yield return c;
        foreach (var c in Answers(prompt, state)) yield return c;
        foreach (var a in (prompt.Candidates ?? []).Where(x => x.Enabled))
        {
            var ids = (a.Sources ?? []).Select(s => s.Id).ToArray();
            switch (a.Action)
            {
                case CommandTypes.TapRune:
                case CommandTypes.RecycleRune:
                    var max = a.Metadata?.GetValueOrDefault("maxBatchSize") as int? ?? ids.Length;
                    foreach (var batch in Groups(ids, 1, max))
                        yield return a.Action == CommandTypes.TapRune
                            ? new TapRuneCommand(batch[0], batch.Length == 1 ? null : batch)
                            : new RecycleRuneCommand(batch[0], batch.Length == 1 ? null : batch);
                    break;
                case CommandTypes.PassFocus: yield return new PassFocusCommand(); break;
                case CommandTypes.PassPriority: yield return new PassPriorityCommand(); break;
                case CommandTypes.EndTurn: yield return new EndTurnCommand(); break;
                case CommandTypes.Surrender: yield return new SurrenderCommand(); break;
                case CommandTypes.Mulligan:
                    foreach (var hand in Groups(state.PlayerZones[prompt.PlayerId].Hand.ToArray(), 0, 2))
                        yield return new MulliganCommand(hand);
                    break;
                case CommandTypes.DeclareBattle:
                    var battle = state.BattleState;
                    yield return new DeclareBattleCommand(battle.BattlefieldObjectId!, battle.AttackerObjectIds,
                        battle.DefenderObjectIds, ["COMBAT_ASSIGNMENT"]);
                    break;
                case CommandTypes.AssignCombatDamage:
                    foreach (var assignment in CombatOptions(prompt)) yield return assignment;
                    break;
                case CommandTypes.AssignEffectDamage:
                    var m = JsonSerializer.SerializeToElement(a.Metadata, JsonSerializerOptions.Web);
                    var req = m.GetProperty("requiredAssignments")[0];
                    var count = Number(m, "minimumAssignedTargets");
                    var damage = Number(req, "damage");
                    var source = req.GetProperty("sourceObjectId").GetString()!;
                    // 355.14.e–h: divide the total into positive amounts. With five
                    // damage on three targets, 2+2+1 is just as legal as 3+1+1.
                    var gaps = Enumerable.Range(1, damage - 1).ToArray();
                    foreach (var targets in Groups(Ids(Value(req, "legalTargetObjectIds")), count, count))
                    foreach (var cuts in Groups(gaps, count - 1, count - 1))
                    {
                        int[] ends = [0, ..cuts.Order(), damage];
                        yield return new AssignEffectDamageCommand(m.GetProperty("stackItemId").GetString()!,
                            targets.Select((id, i) => new CombatDamageAssignmentDto(source, id, ends[i+1] - ends[i])).ToArray());
                    }
                    break;
            }
        }
    }

    private static IEnumerable<ActivateAbilityCommand> TextAbilities(MatchState s, string player, CardObjectState card,
        string[] visible, string[] friends, string[] destinations)
    {
        var id = card.ObjectId;
        var own = s.PlayerZones[player];
        foreach (var instance in AttachedRuleTextRules.Instances(s, card).Where(i => i.Origin != null))
        foreach (var a in ProbeField(s, player, id, instance.CardNo, visible, friends, destinations, false).OfType<ActivateAbilityCommand>())
            yield return a with { AbilityInstanceId = instance.Id };
        foreach (var a in SourceBoonMightRules.Abilities(s, card))
            yield return new(id, a.Id, [], []) { AbilityInstanceId = a.InstanceId };
        foreach (var a in NamedUnitSwapRules.Abilities(s, card))
        foreach (var target in friends)
            yield return new(id, a.Id, [target], []) { AbilityInstanceId = a.InstanceId };
        foreach (var a in EmpowerRules.Abilities(s, card))
        {
            IEnumerable<string[]> costs = EmpowerRules.RequiresHandDiscard(a.Cost)
                ? own.Hand.Select(x => new[] { "DISCARD_HAND_CARD:" + x })
                : EmpowerRules.RequiresFriendlyUnitDestruction(a.Cost)
                    ? friends.Select(x => new[] { "DESTROY_FRIENDLY_UNIT:" + x }) : [Array.Empty<string>()];
            foreach (var cost in costs) yield return new(id, a.Id, [], cost) { AbilityInstanceId = a.InstanceId };
        }
        foreach (var a in CoreRuleEngine.TemporaryActivations(s, player, card))
            yield return new(id, CoreRuleEngine.TemporaryActivationId(a), [], []);
        foreach (var a in SelfMightRules.Abilities(s, card))
            yield return new(id, a.Id, [], []) { AbilityInstanceId = a.InstanceId };
        foreach (var a in RecycleMightRules.Abilities(s, card))
        foreach (var cost in own.Graveyard)
            yield return new(id, a.Id, [], ["RECYCLE_GRAVEYARD_CARD:" + cost]) { AbilityInstanceId = a.InstanceId };
        foreach (var a in BorrowedExhaustRules.Abilities(s, player, card))
        {
            IEnumerable<string[]> costs = a.Spec.DiscardsEquipmentAsCost || a.Spec.DiscardsHandCardAsCost
                ? own.Hand.Select(x => new[] { "DISCARD_HAND_CARD:" + x })
                : a.Spec.DestroyedFriendlyCardTypeAsCost.Length > 0
                    ? visible.Select(x => new[] { "DESTROY_FRIENDLY_PERMANENT:" + x }) : [Array.Empty<string>()];
            if (a.Spec.Conversion.Length > 0)
            {
                var pool = s.RunePools[player];
                var n = a.Spec.Conversion == "MANA_TO_POWER" ? pool.Mana : pool.TotalPower;
                costs = Enumerable.Range(0, n + 1).Select(i => new[] { BorrowedExhaustRules.ConversionChoicePrefix + i });
            }
            foreach (var targets in Tuples(_ => visible, a.Spec.Targets, a.Spec.Targets))
            foreach (var cost in costs) yield return new(id, a.Id, targets, cost);
        }
    }

    // No prompt or source requirements here. Only the player can inspect their own hidden cards.
    private static IEnumerable<GameCommand> Independent(MatchState s, string player)
    {
        var own = s.PlayerZones[player];
        if (s.Phase == MatchPhases.Mulligan)
        {
            foreach (var cards in Groups(own.Hand.ToArray(), 0, 2)) yield return new MulliganCommand(cards);
            yield break;
        }
        foreach (var answer in ReverseAnswers(s, player)) yield return answer;
        var board = s.PlayerZones.Values.SelectMany(z => z.Base.Concat(z.Battlefields).Concat(z.LegendZone))
            .Concat(s.BattlefieldStates.Keys)
            .Where(id => s.CardObjects.TryGetValue(id, out var c) && !c.IsFaceDown).Distinct().ToArray();
        var friends = board.Where(id => s.CardObjects[id].ControllerId == player
            && s.CardObjects[id].Tags.Contains(CardObjectTags.UnitCard)).ToArray();
        var destinations = s.BattlefieldStates.Keys.Select(id => "BATTLEFIELD:" + id).Prepend("BASE").ToArray();
        var publicPiles = s.PlayerZones.Values.SelectMany(z => z.Graveyard.Concat(z.Banished))
            .Where(id => ResolutionResult.VisibleObjectIdForViewer(s, id, player) == id).ToArray();
        var targets = board.Concat(s.Seats.Keys).Concat(s.StackItems.Select(i => i.StackItemId))
            .Concat(publicPiles).Concat(own.Hand).Distinct().ToArray();
        var moves = new List<MoveUnitCommand>();
        foreach (var id in board)
        {
            var card = s.CardObjects[id];
            if (own.Base.Contains(id) && card.Tags.Contains(CardObjectTags.RuneCard))
            {
                yield return new TapRuneCommand(id);
                yield return new RecycleRuneCommand(id);
            }
            if (card.CardNo is not { } no) continue;
            if (card.ControllerId == player && !card.Tags.Contains(CardObjectTags.RuneCard))
                foreach (var cmd in TextAbilities(s, player, card, targets, friends, destinations)) yield return cmd;
            foreach (var command in ProbeField(s, player, id, no, targets, friends, destinations, own.LegendZone.Contains(id)))
            {
                if (command is MoveUnitCommand move)
                {
                    moves.Add(move);
                    if (move.Origin != "BASE" && move.Destination != "BASE")
                    {
                        var roam = move with { OptionalCosts = ["ROAM"] };
                        moves.Add(roam);
                        yield return roam;
                    }
                }
                yield return command;
            }
        }
        foreach (var c in MovementGroups(moves)) yield return c;
        var hidden = own.Battlefields.Where(id => s.CardObjects[id].IsFaceDown);
        var grave = own.Graveyard.Where(id => CardBehaviorRegistry.ForCardNo(s.CardObjects[id].CardNo ?? "")
            .Any(b => b.SelfGraveyardPlay != null || b.FlowCost != null) || s.PendingEffectPlay != null);
        var granted = (s.TimedBanishPlayGrants ?? []).Where(g => g.ControllerId == player).Select(g => g.Card.ObjectId);
        IEnumerable<string> effects = s.PendingEffectPlay is { } play && play.PlayerId == player
            ? play.Sources.Keys.Where(id => publicPiles.Contains(id) || play.ViewedCardIds?.Contains(id) == true)
            : [];
        foreach (var id in own.Hand.Concat(own.ChampionZone).Concat(hidden).Concat(grave).Concat(granted).Concat(effects).Distinct())
        {
            if (!s.CardObjects.TryGetValue(id, out var handCard) || handCard.CardNo is not { } no) continue;
            if (StandbyRules.HasPrintedKeyword(no) && !s.CardObjects[id].IsFaceDown)
                foreach (var field in destinations.Skip(1))
                foreach (var cost in new[] { "STANDBY_A", "STANDBY_FREE", "STANDBY_TEEMO_MANA" })
                    yield return new HideCardCommand(id, no, field, [cost]);
            foreach (var cmd in ProbePlays(s, player, id, no, targets, friends, destinations))
            {
                if (handCard.IsFaceDown && cmd.OptionalCosts is not { Count: > 0 })
                {
                    // The shortcut uses a named reaction mode. The full play
                    // below also covers costs and other destinations (811.1.d).
                    var permanent = CardBehaviorRegistry.ForCardNo(no)
                        .Any(b => b.PlaysSourceToBaseAsUnit || b.PlaysSourceToBaseAsEquipment);
                    var d = permanent ? "BATTLEFIELD:" + s.ObjectLocations[id].BattlefieldObjectId : "STACK";
                    yield return new RevealCardCommand(id, no, cmd.TargetObjectIds,
                        cmd.Mode == "" ? "STANDBY_REACTION" : cmd.Mode, ["STANDBY_REVEAL_0"], d);
                }
                yield return cmd;
            }
        }
    }
}
