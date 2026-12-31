using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.ConformanceTests;

public sealed partial class PromptCommandAuditTests
{
    // Read the wire contract, independent of the engine's target and payment predicates.
    private static JsonElement Value(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) ? value : default;
    private static IEnumerable<JsonElement> Items(JsonElement array) =>
        array.ValueKind == JsonValueKind.Array ? array.EnumerateArray() : [];
    private static string[] Ids(JsonElement array) => Items(array)
        .Select(c => c.ValueKind == JsonValueKind.String ? c.ToString() : Value(c, "id").ToString()).ToArray();
    private static int Number(JsonElement row, string key) =>
        Value(row, key) is { ValueKind: JsonValueKind.Number } n ? n.GetInt32() : 0;

    private static IEnumerable<string[]> Tuples(Func<int,string[]> options, int min, int max,
        bool repeat = false, string[]? prefix = null)
    {
        // For large ordered products, sample a path at each cardinality before the per-action reservoir.
        if (prefix == null && max > 3 && options(0).Length > 5)
        {
            var random = new Random(Seed);
            for (var length = min; length <= max; length++)
            for (var path = 0; path < 32; path++)
            {
                var selected = new List<string>();
                for (var i = 0; i < length; i++)
                {
                    var choices = options(i).Where(id => repeat || !selected.Contains(id)).ToArray();
                    if (choices.Length == 0) break;
                    selected.Add(choices[random.Next(choices.Length)]);
                }
                if (selected.Count == length) yield return selected.ToArray();
            }
            yield break;
        }
        prefix ??= [];
        if (prefix.Length >= min) yield return prefix;
        if (prefix.Length >= max) yield break;
        foreach (var id in options(prefix.Length))
            if (repeat || !prefix.Contains(id))
                foreach (var values in Tuples(options, min, max, repeat, [..prefix, id]))
                    yield return values;
    }

    private static IEnumerable<string[]> Targets(JsonElement row, MatchState? state = null)
    {
        if (Number(row, "requiredModeCount") > 0 || Value(row, "deferredDeckChoice").ValueKind == JsonValueKind.True)
            return [Array.Empty<string>()];
        var sets = Items(Value(row, "legalTargetSelections")).ToArray();
        if (sets.Length != 0) return sets.Select(Ids);
        var byIndex = Value(row, "targetChoicesByIndex");
        // 355.8–9. Some abilities require a dependent second target only for particular first targets.
        var dependent = Value(row, "targetChoicesByFirstTarget");
        if (dependent.ValueKind == JsonValueKind.Object)
            return Ids(Value(byIndex, "0")).SelectMany(first =>
            {
                var second = Ids(Value(dependent, first));
                return second.Length == 0 ? new[] { new[] { first } } : second.Select(id => new[] { first, id });
            });
        return Tuples(i => Ids(Value(byIndex, i.ToString())), Number(row,"minTargetCount"), Number(row,"maxTargetCount"),
            Value(row, "allowsRepeatedTargets").ValueKind == JsonValueKind.True)
            .Where(ids => state == null || FitsGroup(row, ids, state));
    }

    private static bool FitsGroup(JsonElement row, string[] ids, MatchState state)
    {
        if (ids.Length == 0) return true;
        var limits = Value(row, "maxTargetCountByFirstTargetObjectId");
        if (Value(limits, ids[0]) is { ValueKind: JsonValueKind.Number } n && ids.Length > n.GetInt32()) return false;
        var group = Value(row, "targetGroupConstraint");
        if (group.ValueKind != JsonValueKind.Object) return true;
        bool Requires(string flag) => Value(group, flag).ValueKind == JsonValueKind.True;
        var places = ids.Select(id => state.ObjectLocations[id]).ToArray();
        if (Requires("shareController") && places.Any(p => p.PlayerId != places[0].PlayerId)) return false;
        if (ids.Length > 1 && (Requires("shareLocation") || Requires("shareBattlefield")))
        {
            var first = places[0];
            if (first.Zone == "BASE" && Requires("shareLocation"))
            {
                if (places.Any(p => p.Zone != "BASE" || p.PlayerId != first.PlayerId)) return false;
            }
            else if (places.Any(p => p.Zone != "BATTLEFIELD" || p.BattlefieldObjectId != first.BattlefieldObjectId)) return false;
        }
        var max = Number(group, "maxTotalPower");
        return max <= 0 || ids.Sum(id => CoreRuleEngine.ResolveCurrentFieldUnitPower(state, state.CardObjects[id])) <= max;
    }

    private static IEnumerable<string[]> Costs(JsonElement row, string[] targets)
    {
        var byObject = Value(Value(row, "targetPayment"), "requiredOptionalCostsByTargetObjectId");
        var required = Ids(Value(row, "requiredOptionalCosts"))
            .Union(targets.SelectMany(id => Ids(Value(byObject, id)))).ToArray();
        var extra = Ids(Value(row, "additionalCostChoices"));
        var count = Number(row, "requiredAdditionalCostChoiceCount");
        var optional = Ids(Value(row, "optionalCostChoices")).Except(required).Except(extra).ToArray();
        var host = targets.FirstOrDefault() ?? "";
        var byTarget = Value(Value(row, "additionalCostChoiceIdsByTargetObjectId"), host);
        if (byTarget.ValueKind == JsonValueKind.Array) extra = Ids(byTarget);
        // #1461 covers interacting discounts, payment producers and multiple optional costs.
        var mandatory = Number(row, "requiredOptionalCostChoiceCount") > 0 && count == 0;
        // A discounted minimum is not a quote for playing without the sacrifice.
        var needsDiscount = Number(row, "manaCost") > Number(row, "availableMana")
            && optional.Any(id => id.StartsWith("DESTROY_FRIENDLY_UNIT:", StringComparison.Ordinal));
        var spend = optional.Where(id => id.StartsWith("SPEND_MANA:", StringComparison.Ordinal)
            || id.StartsWith("SPEND_POWER:", StringComparison.Ordinal)).ToArray();
        var show = targets.Length > Number(row, "minTargetCount")
            && Value(row, "targetScopeLabel").ToString().Contains("需要亮出", StringComparison.Ordinal);
        foreach (var fee in Tuples(_ => extra, count, count))
        {
            if (fee.Any(f => Value(Value(row, "targetObjectIdsByAdditionalCost"), f) is { ValueKind: JsonValueKind.Array } ids
                && !Ids(ids).Contains(host))) continue;
            if (!mandatory && !show && !needsDiscount) yield return [..required, ..fee];
            if (spend.Length > 1 && !show) yield return [..required, ..fee, ..spend];
            foreach (var cost in optional)
            {
                if (show && !cost.StartsWith("SHOWCASE:", StringComparison.Ordinal)) continue;
                if (spend.Length > 1 && spend.Contains(cost)) continue;
                yield return [..required, ..fee, cost];
            }
        }
    }

    private static IEnumerable<SpellModeChoice[]?> Modes(JsonElement row)
    {
        var modes = Items(Value(row, "modeChoices")).ToArray();
        var count = Number(row, "requiredModeCount");
        if (count == 0) { yield return null; yield break; }
        IEnumerable<SpellModeChoice[]> Pick(SpellModeChoice[] picked)
        {
            if (picked.Length == count) { yield return picked; yield break; }
            foreach (var rowMode in modes)
            {
                var mode = rowMode.GetProperty("mode").ToString();
                if (picked.Any(m => m.Mode == mode)) continue;
                foreach (var ids in Targets(rowMode))
                    foreach (var combination in Pick([..picked, new(mode, ids)]))
                        yield return combination;
            }
        }
        foreach (var combination in Pick([])) yield return combination;
    }

    private static IEnumerable<SpellRepeatChoice> Executions(JsonElement row, string[] targets)
    {
        var mode = Value(row, "mode").ToString();
        var places = Value(row, "destinationChoicesByTargetObjectId");
        var sequential = Value(row, "movementDestinationChoicesByTargetObjectId");
        if (sequential.ValueKind == JsonValueKind.Object)
        {
            foreach (var path in Tuples(i => Ids(Value(sequential, targets[i])), targets.Length, targets.Length, true))
                yield return new(mode, targets, path);
            yield break;
        }
        var moving = Value(row, "movementTargetIndex") is { ValueKind: JsonValueKind.Number } index
            ? targets.Skip(index.GetInt32()).Take(1) : targets;
        foreach (var d in Ids(Value(row, "destinationChoices")).DefaultIfEmpty(""))
        {
            // A spell can map targets to their common location without asking for a destination.
            if (d.Length > 0 && moving.Any(id => Value(places,id) is { ValueKind: JsonValueKind.Array } valid && !Ids(valid).Contains(d))) continue;
            foreach (var modes in Modes(row))
                yield return new(mode, targets, Destination: d, ModeChoices: modes);
        }
    }

    private static IEnumerable<GameCommand> Plays(JsonElement row, JsonElement[] rows, MatchState state)
    {
        var source = row.GetProperty("sourceObjectId").ToString();
        var card = row.GetProperty("cardNo").ToString();
        var repeat = Ids(Value(row, "repeatCostChoiceIds"));
        foreach (var targets in Targets(row, state))
        foreach (var first in Executions(row, targets))
        foreach (var costs in Costs(row, targets))
        {
            var play = new PlayCardCommand(source, card, targets, first.Mode, costs,
                first.Destination ?? "", MovementDestinations: first.MovementDestinations, ModeChoices: first.ModeChoices);
            if (!costs.Any(repeat.Contains)) { yield return play; continue; }
            foreach (var other in rows.Where(r => r.GetProperty("sourceObjectId").ToString() == source))
            foreach (var ids in Targets(other, state))
            foreach (var second in Executions(other, ids))
                if (Value(row, "requiresDistinctRepeatModes").ValueKind != JsonValueKind.True || first.Mode != second.Mode)
                    yield return play with { RepeatChoices = [second] };
        }
    }

    private static IEnumerable<GameCommand> Listed(ActionPromptDto prompt, MatchState state)
    {
        foreach (var a in (prompt.Candidates ?? []).Where(a => a.Enabled))
        {
            if (a.Sources?.Any(c => c.Id == Field) == true)
            {
                if (a.Action == CommandTypes.TapRune) yield return new TapRuneCommand(Field);
                if (a.Action == CommandTypes.RecycleRune) yield return new RecycleRuneCommand(Field);
            }
            if (a.Metadata?.GetValueOrDefault("sourceRequirements") is not IEnumerable<IReadOnlyDictionary<string,object?>> rows) continue;
            var sources = rows.Where(r => r.GetValueOrDefault("composable") is true && r["sourceObjectId"] is Hand or Field or "BF")
                .Select(r => JsonSerializer.SerializeToElement(r, JsonSerializerOptions.Web)).ToArray();
            if (a.Action is CommandTypes.RevealCard or CommandTypes.HideCard) continue;
            foreach (var row in sources)
            foreach (var command in RowCommands(a.Action, row, sources, state))
                yield return command;
        }
    }

    internal static IEnumerable<GameCommand> RowCommands(string action, JsonElement row, JsonElement[] sources, MatchState state)
    {
        if (action == CommandTypes.PlayCard)
        {
            foreach (var play in Plays(row, sources, state)) yield return play;
            yield break;
        }
        var source = row.GetProperty("sourceObjectId").ToString();
        var ability = Value(row, "abilityId").ToString();
        var destinations = Ids(Value(row,"destinationChoices"));
        if (action == CommandTypes.MoveUnit)
        {
            foreach (var d in destinations)
                yield return new MoveUnitCommand(source, row.GetProperty("origin").ToString(), d, Ids(Value(row,"requiredOptionalCosts")));
            yield break;
        }
        var targets = action == CommandTypes.AssembleEquipment
            ? Ids(Value(row,"targetChoices")).Select(t => new[] { t }) : Targets(row);
        foreach (var selected in targets)
        foreach (var costs in Costs(row, selected))
        {
            switch (action)
            {
                case CommandTypes.RevealCard:
                    foreach (var d in destinations)
                        yield return new RevealCardCommand(source, row.GetProperty("cardNo").ToString(), selected,
                            Value(row, "mode").ToString(), costs, d);
                    break;
                case CommandTypes.HideCard:
                    foreach (var d in destinations)
                        yield return new HideCardCommand(source, row.GetProperty("cardNo").ToString(), d, costs);
                    break;
                case CommandTypes.AssembleEquipment:
                    yield return new AssembleEquipmentCommand(source, selected[0], costs);
                    break;
                case CommandTypes.LegendAct:
                    yield return new LegendActCommand(source, ability, selected, costs);
                    break;
                case CommandTypes.ActivateAbility:
                    yield return new ActivateAbilityCommand(source, ability, selected, costs)
                        { AbilityInstanceId = Value(row,"abilityInstanceId") is { ValueKind: JsonValueKind.String } instance ? instance.GetString() : null };
                    break;
            }
        }
    }

    internal static IEnumerable<GameCommand> Answers(ActionPromptDto prompt, MatchState state)
    {
        foreach (var a in (prompt.Candidates ?? []).Where(a => a.Enabled && a.Action is
            CommandTypes.ChooseCards or CommandTypes.ChooseHandCards or CommandTypes.PayCost or CommandTypes.OrderTriggers))
        {
            var m = JsonSerializer.SerializeToElement(a.Metadata, JsonSerializerOptions.Web);
            if (a.Action == CommandTypes.PayCost)
            {
                foreach (var choice in Ids(Value(m,"paymentChoices")))
                {
                    // A named payment can also need runes. Respect the same price and ordering as PAY.
                    var payment = new List<string> { choice };
                    if (choice == "PAY" || choice.StartsWith("SPEND_MANA:", StringComparison.Ordinal)
                        || choice.StartsWith("RETURN_UNIT:", StringComparison.Ordinal))
                    {
                        if (Value(m, "payable").ValueKind == JsonValueKind.False) continue;
                        var resources = Ids(Value(m, "paymentResourceChoices"));
                        payment.AddRange(resources.Where(id => id.StartsWith("TAP_RUNE:", StringComparison.Ordinal)).Take(Number(m, "missingMana")));
                        payment.AddRange(resources.Where(id => id.StartsWith("RECYCLE_RUNE:", StringComparison.Ordinal)).Take(Number(m, "missingPower")));
                    }
                    yield return new PayCostCommand(m.GetProperty("paymentId").ToString(), m.GetProperty("paymentWindow").ToString(), payment);
                }
            }
            else if (a.Action == CommandTypes.OrderTriggers)
            {
                var ids = Ids(Value(m,"orderedTriggerIds"));
                var own = Ids(Value(m,"reorderableTriggerIds"));
                IEnumerable<string[]> orders = [ids];
                foreach (var group in CoreRuleEngine.TriggerOrderGroups(state).Where(g => g.Length > 1 && g.All(own.Contains)))
                    orders = orders.SelectMany(o => Tuples(_ => group, group.Length, group.Length).Select(permutation =>
                    {
                        var index = 0;
                        return o.Select(id => group.Contains(id) ? permutation[index++] : id).ToArray();
                    }));
                foreach (var order in orders) yield return new OrderTriggersCommand(OrderedTriggerIds: order);
            }
            else
            {
                var id = m.GetProperty("choiceId").ToString();
                var window = m.GetProperty("choiceWindow").ToString();
                var choices = Ids(Value(m,"legalObjectIds"));
                var exclusive = Items(Value(m, "exclusiveChoiceGroups")).Select(Ids).ToArray();
                var steps = (a.SelectionSteps ?? []).Where(s => s.Role == "target").ToArray();
                string[] Options(int i) => steps.Length == 0 ? choices
                    : i < steps.Length ? steps[i].Choices.Select(c => c.Id).ToArray() : [];
                foreach (var picked in Tuples(Options, Number(m,"requiredCount"), Number(m,"maxCount")))
                {
                    if (exclusive.Any(group => picked.Count(group.Contains) > 1)) continue;
                    if (picked.Length > 1 && steps.Length > 1 && steps[1].ChoiceIdsByPreviousChoiceId is { } byFirst
                        && !byFirst[picked[0]].Contains(picked[1])) continue;
                    yield return a.Action == CommandTypes.ChooseCards
                        ? new ChooseCardsCommand(id, window, picked) : new ChooseHandCardsCommand(id, window, picked);
                }
            }
        }
    }
}
