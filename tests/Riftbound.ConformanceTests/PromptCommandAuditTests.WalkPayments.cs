using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.ConformanceTests;

public sealed partial class PromptCommandAuditTests
{
    // Some resource selectors reject a wrong-color recycle as INVALID_TARGET.
    // Only classify after submission and only when the listed colors prove a
    // deficit, even using the player's wildcard power (164.2.b.1).
    private static bool MissingAbilityColor(MatchState state, ActionPromptDto prompt, GameCommand command)
    {
        if (command is not ActivateAbilityCommand { OptionalCosts: { Count: > 0 } costs } skill
            || !costs.All(id => id.StartsWith("RECYCLE_RUNE:", StringComparison.Ordinal)
                || id.StartsWith("TAP_RUNE:", StringComparison.Ordinal))) return false;
        var metadata = prompt.Candidates?.FirstOrDefault(a => a.Action == skill.CmdType)?.Metadata;
        if (metadata?.GetValueOrDefault("sourceRequirements") is not IEnumerable<IReadOnlyDictionary<string, object?>> rows)
            return false;
        var row = rows.FirstOrDefault(r => Equals(r["sourceObjectId"], skill.SourceObjectId)
            && Equals(r["abilityId"], skill.AbilityId));
        if (row?["powerCostByTrait"] is not IReadOnlyDictionary<string, int> price ||
            row["paymentResourcePowerByChoice"] is not IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> gains)
            return false;
        var colors = costs.Where(id => id.StartsWith("RECYCLE_RUNE:", StringComparison.Ordinal))
            .Select(id => gains.GetValueOrDefault(id)?.GetValueOrDefault("trait") as string).ToArray();
        var pool = state.RunePools[prompt.PlayerId];
        return colors.Length > 0 && colors.All(c => c != null) && price.Sum(p => Math.Max(0, p.Value
            - pool.PowerByTrait.GetValueOrDefault(p.Key) - colors.Count(c => c == p.Key))) > pool.Power;
    }

    // A payment resource is an ingredient in a cost, not a complete alternative
    // to the spell, equipment or ability cost. Tap before recycling the same rune.
    private static IEnumerable<(string Method, GameCommand Command)> Inline(MatchState s, ActionPromptDto prompt, GameCommand command,
        string source, PlayCostBreakdownDto? quote)
    {
        if (command is PayCostCommand pay)
        {
            if (pay.PaymentWindow == CoreRuleEngine.RuleChoiceWindow ||
                pay.PaymentChoiceIds is not [var choice, ..] || !TakesPaymentResources(choice)) yield break;
        }
        else if (command is not (PlayCardCommand or ActivateAbilityCommand or AssembleEquipmentCommand or LegendActCommand))
            yield break;
        var m = prompt.Candidates?.FirstOrDefault(a => a.Action == command.CmdType)?.Metadata;
        if (m == null) yield break;
        var (ability, targets, costs) = command switch
        {
            PlayCardCommand p => ("", p.TargetObjectIds, p.OptionalCosts),
            ActivateAbilityCommand a => (a.AbilityId, a.TargetObjectIds, a.OptionalCosts),
            AssembleEquipmentCommand a => ("", new[] { a.TargetObjectId }, a.OptionalCosts),
            LegendActCommand l => (l.AbilityId, l.TargetObjectIds, l.OptionalCosts),
            _ => ("", Array.Empty<string>(), null)
        };
        if (command is not PayCostCommand)
        {
            if (m.GetValueOrDefault("sourceRequirements") is not IEnumerable<IReadOnlyDictionary<string, object?>> rows)
                yield break;
            m = rows.FirstOrDefault(r => Equals(r["sourceObjectId"], source)
                && (ability == "" || Equals(r.GetValueOrDefault("abilityId"), ability))
                && (command is not PlayCardCommand p || (r.GetValueOrDefault("mode") as string ?? "") == p.Mode));
            if (m == null) yield break;
        }
        if (m.GetValueOrDefault("paymentResourceChoices") is not IEnumerable<ActionPromptChoiceDto> resources) yield break;
        var available = resources.Select(r => r.Id).Except(costs ?? []).ToArray();
        if (available.Length == 0) yield break;
        var row = JsonSerializer.SerializeToElement(m, JsonSerializerOptions.Web);
        var pool = s.RunePools[prompt.PlayerId];
        var manaCost = Value(Value(row, "manaCostByTargetObjectId"), targets.FirstOrDefault() ?? "");
        var mana = (manaCost.ValueKind == JsonValueKind.Number ? manaCost.GetInt32() : Number(row, "manaCost"))
            - Number(row, "availableMana");
        var tax = targets.Sum(id => Number(Value(row, "spellshieldTaxPowerByTargetObjectId"), id));
        var power = Number(row, "powerCost") + tax - pool.TotalPower;
        // For skills, printed colors are additional to generic power. An
        // assembly instead includes the colored part in its total.
        var printed = Value(row, "powerCostByTrait");
        if (printed.ValueKind == JsonValueKind.Object)
        {
            if (command is ActivateAbilityCommand or LegendActCommand)
                power += printed.EnumerateObject().Sum(p => p.Value.GetInt32());
            var colors = printed.EnumerateObject().Sum(p => Math.Max(0, p.Value.GetInt32() - pool.PowerByTrait.GetValueOrDefault(p.Name)));
            power = Math.Max(power, colors - pool.Power);
        }
        if (quote != null) (mana, power) = (quote.MissingMana, quote.MissingPower);
        if (command is PayCostCommand) (mana, power) = (Number(row, "missingMana"), Number(row, "missingPower"));
        var taps = available.Where(x => x.StartsWith("TAP_RUNE:", StringComparison.Ordinal)).ToArray();
        var recycle = available.Where(x => x.StartsWith("RECYCLE_RUNE:", StringComparison.Ordinal)).ToArray();
        var byChoice = Value(row, "paymentResourcePowerByChoice");
        var extras = available.Except(taps).Except(recycle).Select(x => new[] { x }).Prepend([]);
        foreach (var extra in extras)
        {
            if (mana <= 0 && power <= 0 && extra.Length == 0) continue;
            var gain = extra.Length == 0 ? default : Value(byChoice, extra[0]);
            var typed = Value(gain, "requiredRecycleRunePowerByTrait");
            int before = typed.ValueKind == JsonValueKind.Object
                ? typed.EnumerateObject().Sum(p => p.Value.GetInt32()) : Number(gain, "requiredRecycleRuneCount");
            var n = Math.Max(0, mana - Number(gain, "mana"));
            var k = Math.Max(0, power - Number(gain, "power") + Number(gain, "powerCost") - before);
            // A resource ability can itself cost power. Meet its own declared
            // colors first, then recycle the remaining runes for the outer cost.
            foreach (var first in Groups(recycle, before, before))
            {
                if (typed.ValueKind == JsonValueKind.Object && typed.EnumerateObject().Any(p =>
                        first.Count(id => Value(Value(byChoice, id), "trait").ToString() == p.Name) != p.Value.GetInt32())) continue;
                foreach (var recycled in Groups(recycle.Except(first).ToArray(), k, k))
                {
                    // 164.2.b.1: distinguish the colors actually gained, even when the
                    // same number of runes is recycled. Taps all produce one mana.
                    string Colors(string[] runes) => string.Join(',', runes.Select(id => Value(Value(byChoice, id), "trait").ToString()).Order());
                    var method = $"{Colors(first)}|{extra.FirstOrDefault()}|{Colors(recycled)}";
                    foreach (var ready in Batches(taps, n))
                    {
                        string[] payment = [..ready, ..first, ..extra, ..recycled, ..costs ?? []];
                        GameCommand paid = command switch
                        {
                            PlayCardCommand p => p with { OptionalCosts = payment },
                            ActivateAbilityCommand a => a with { OptionalCosts = payment },
                            AssembleEquipmentCommand a => a with { OptionalCosts = payment },
                            LegendActCommand l => l with { OptionalCosts = payment },
                            PayCostCommand c => c with { PaymentChoiceIds = [c.PaymentChoiceIds![0], ..payment] },
                            _ => throw new InvalidOperationException()
                        };
                        yield return (method, paid);
                    }
                }
            }
        }

        static IEnumerable<string[]> Batches(string[] ids, int n)
        {
            if (ids.Length < 8 || n < 2 || n >= ids.Length - 1) return Groups(ids, n, n);
            return Enumerable.Range(0, ids.Length).Select(i => ids.Concat(ids).Skip(i).Take(n).ToArray());
        }
    }
}
