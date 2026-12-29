using System.Text.Json.Serialization;

namespace Riftbound.Engine;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DepartedTokenTarget(ObjectBinding Target, string TokenFactoryCardNo, long DepartedTick);

public sealed partial class CoreRuleEngine
{
    // CN 186.1 / 359.3.e: a targeted token can cease to exist while a response
    // resolves. Retain its confirmed identity so restoration can distinguish a
    // departed target from an invented reference. Resolution still masks it.
    private static ResolutionResult RecordDepartedTokenTargets(MatchState before, ResolutionResult result)
    {
        var next = RecordDepartedTokenTargets(before, result.State);
        return ReferenceEquals(next, result.State) ? result : result with {
            State = next, Snapshots = ResolutionResult.BuildSnapshots(next), Prompts = BuildCorePrompts(next) };
    }

    private static MatchState RecordDepartedTokenTargets(MatchState before, MatchState after)
    {
        var changed = false;
        StackItemState Record(StackItemState item)
        {
            var targets = TargetBindings(item).Distinct().ToArray();
            var departed = (item.DepartedTokenTargets ?? []).Where(t => targets.Contains(t.Target)).ToList();
            foreach (var target in targets)
                if (!after.CardObjects.ContainsKey(target.ObjectId)
                    && before.CardObjects.TryGetValue(target.ObjectId, out var token)
                    && TokenObjectRules.IsToken(token) && token.TokenFactoryCardNo is { } factory
                    && token.ObjectGeneration == target.Generation
                    && !departed.Any(t => t.Target == target))
                    // The preview can precede the turn ledger. Both use the step that actually removed the token.
                    departed.Add(new(target, factory, after.DepartedTokensThisTurn?.GetValueOrDefault(target.ObjectId)?.DepartedTick
                        ?? AtDeparture(token, after.Tick).Tick));
            if (departed.SequenceEqual(item.DepartedTokenTargets ?? [])) return item;
            changed = true;
            return item with { DepartedTokenTargets = departed.Count == 0 ? null : departed.ToArray() };
        }
        var stack = after.StackItems.Select(Record).ToArray();
        // 停下来等着打出一张牌的法术不在结算链上，它先前那次执行放逐的指示物也要记。
        var play = after.PendingEffectPlay is { } pending ? pending with { Parent = Record(pending.Parent) } : null;
        return changed ? after with { StackItems = stack, PendingEffectPlay = play } : after;
    }

    private static IEnumerable<ObjectBinding> TargetBindings(StackItemState item)
    {
        foreach (var id in item.TargetObjectIds ?? [])
            if (item.TargetGenerations?.TryGetValue(id, out var generation) == true)
                yield return new(id, generation);
        foreach (var execution in (item.RepeatExecutions ?? []).Concat(item.ModeExecutions?.Select(m => m.Execution) ?? []))
            foreach (var id in execution?.TargetObjectIds ?? [])
                if (execution?.TargetGenerations?.TryGetValue(id, out var generation) == true)
                    yield return new(id, generation);
    }

    internal static bool ValidDepartedTokenTargets(MatchState state, StackItemState item)
    {
        if (item.DepartedTokenTargets is not { } departed) return true;
        var bindings = TargetBindings(item).ToHashSet();
        return departed.Count > 0 && departed.All(t => t is { Target.Generation: >= 0, DepartedTick: > 0 }
            && t.DepartedTick <= state.Tick && !string.IsNullOrWhiteSpace(t.Target.ObjectId)
            && !string.IsNullOrWhiteSpace(t.TokenFactoryCardNo)
            && !state.CardObjects.ContainsKey(t.Target.ObjectId) && bindings.Contains(t.Target)
            && P6TokenFactoryCatalog.TryGetByCardNo(t.TokenFactoryCardNo, out _))
            && departed.Select(t => t.Target.ObjectId).Distinct(StringComparer.Ordinal).Count() == departed.Count;
    }
}
