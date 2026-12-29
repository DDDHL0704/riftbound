using System.Text.Json;
using System.Text.Json.Nodes;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    private static ResolutionResult CompleteRuleChoiceResourceEffects(MatchState context, ResolutionResult result, int exhaustEventStart,
        LastKnownMightFrame? beforeMight = null)
    {
        var paidPower = beforeMight is not null && result.State.RunePools.Any(entry =>
            entry.Value.PaidPowerThisTurn != beforeMight.PaidPowerThisTurn.GetValueOrDefault(entry.Key));
        if (!result.Events.Any(e => e.Payload.ContainsKey("capturedUnitDeath") || e.Kind == CapturedHandDiscardEvent)
            && (RuleChoices.Value?.InstructionUnitEvents.Count ?? 0) <= exhaustEventStart && !paidPower) return result;
        var frame = RuleChoices.Value!;
        var completed = RecordHandDiscardObservers(RecordDeathObservers(context, result));
        completed = QueueInstructionUnitEvents(context, completed with {
            State = completed.State with { Tick = frame.CompletionTick } }, exhaustEventStart);
        // Every skill earned here gets its step now. One that got it at the end of the command would no longer be the
        // one this answer already published (UncommittedRuleChoiceEvents).
        completed = StampNewTriggerQueueTimes(context, completed);
        if (paidPower) {
            completed = RefreshRuleDerivedKeywordLayers(completed);
            completed = RecordMightyTransitions(context, completed, beforeMight);
            completed = StampNewTriggerQueueTimes(context, completed);
            var after = CapturePublicMightFrame(completed.State, completed.State.PlayerZones, completed.State.CardObjects);
            completed = completed with { Events = completed.Events.Append(new GameEvent(CapturedMightInstruction,
                "记录已独立提交的资源支付战力区间", new Dictionary<string, object?> {
                    ["frames"] = new MightInstructionFrames(beforeMight!, after, AlreadyCaptured: true) })).ToArray() };
        }
        frame.ResourceDeathLedger = completed.State.DeathLedger;
        return completed;
    }

    // Child contexts may already contain uncommitted outer effects. Apply only
    // their changes to the original checkpoint, never their whole After/Preview.
    private static MatchState CommitRuleChoiceResources(MatchState origin, IReadOnlyList<RuleChoiceResourceStep> steps)
    {
        if (steps.Count == 0) return origin;
        var committed = JsonSerializer.SerializeToNode(origin, ResourceStepJson)!.AsObject();
        ApplyResourceSteps(committed, steps);
        var next = committed.Deserialize<MatchState>(ResourceStepJson)!;
        if (next.RunePools.Values.Any(pool => !pool.HasSupportedAmounts))
            throw new InvalidOperationException("Completed resource steps produced an unsupported pool.");
        // Bind targets on the committed stack, not the preview of the instruction still waiting for an answer.
        return RecomputeRuleDerivedKeywords(RecordDepartedTokenTargets(origin, next));
    }

    private static void ApplyResourceSteps(JsonObject committed, IEnumerable<RuleChoiceResourceStep> steps)
    {
        foreach (var step in steps)
        {
            var before = JsonObject.Create(step.Before)!;
            var after = JsonObject.Create(step.After)!;
            foreach (var key in before.Select(p => p.Key).Union(after.Select(p => p.Key)))
            {
                // Tick belongs to the accepted outer command. The child payment
                // window exists only to authorize its immediate resource action.
                if (key is "tick" or "pendingPayment" or "pendingRuleChoice") continue;
                // These snapshots already own their JSON. Leave unchanged branches in the committed state untouched.
                if (step.Before.TryGetProperty(key, out var oldValue) && step.After.TryGetProperty(key, out var newValue)
                    && JsonElement.DeepEquals(oldValue, newValue)) continue;
                committed[key] = ApplyRuleChoiceResourceDifference(committed[key], before[key], after[key], key);
            }
        }
    }

    private static JsonNode? ApplyRuleChoiceResourceDifference(JsonNode? current, JsonNode? before, JsonNode? after, string path)
    {
        if (JsonNode.DeepEquals(before, after)) return current?.DeepClone();
        var additive = path.StartsWith("runePools.", StringComparison.Ordinal)
            || path.StartsWith("deathLedger.counts.", StringComparison.Ordinal);
        if (after is null && !additive) return null;
        // Resource gains/conversions are deltas even when an earlier uncommitted
        // instruction has spent part of the pool visible to the child.
        if (additive && (before is JsonValue || after is JsonValue))
        {
            if (path.EndsWith(".paidPowerThisTurn", StringComparison.Ordinal))
            {
                var count = current?.GetValue<long>() ?? 0;
                var delta = (after?.GetValue<long>() ?? 0) - (before?.GetValue<long>() ?? 0);
                if (count < 0 || delta < 0 || delta > long.MaxValue - count)
                    throw new ResourceNumericLimitException("本回合已支付符能数量");
                return JsonValue.Create(count + delta);
            }
            return JsonValue.Create(checked((int)((current?.GetValue<int>() ?? 0)
                + (long)(after?.GetValue<int>() ?? 0) - (before?.GetValue<int>() ?? 0))));
        }
        if (before is JsonObject || after is JsonObject)
        {
            var prior = before as JsonObject ?? new(); var next = after as JsonObject ?? new();
            var result = current?.DeepClone() as JsonObject ?? new();
            foreach (var key in prior.Select(p => p.Key).Union(next.Select(p => p.Key)))
            {
                if (JsonNode.DeepEquals(prior[key], next[key])) continue;
                result[key] = ApplyRuleChoiceResourceDifference(result[key], prior[key], next[key], path + "." + key);
                if (result[key] is null) result.Remove(key);
            }
            return result;
        }
        if (before is JsonArray priorList && after is JsonArray nextList)
        {
            var result = current?.DeepClone() as JsonArray ?? new();
            var removed = priorList.ToList();
            var added = new List<int>();
            for (var i = 0; i < nextList.Count; i++)
            {
                var match = removed.FindIndex(value => JsonNode.DeepEquals(value, nextList[i]));
                if (match >= 0) removed.RemoveAt(match); else added.Add(i);
            }
            foreach (var old in removed)
            {
                var index = result.ToList().FindIndex(value => JsonNode.DeepEquals(value, old));
                if (index >= 0) result.RemoveAt(index);
            }
            foreach (var index in added)
            {
                // A rune called by the unfinished parent is still in the saved deck. Recycling moves it to the bottom once.
                if (path.StartsWith("playerZones.", StringComparison.Ordinal) && path.EndsWith(".runeDeck", StringComparison.Ordinal))
                {
                    var existing = result.ToList().FindIndex(value => JsonNode.DeepEquals(value, nextList[index]));
                    if (existing >= 0) result.RemoveAt(existing);
                }
                // Keep the child's insertion order without replacing unrelated
                // members which belong to the still-uncommitted outer action.
                var insertion = result.Count;
                for (var following = index + 1; following < nextList.Count; following++)
                {
                    var anchor = result.ToList().FindIndex(value => JsonNode.DeepEquals(value, nextList[following]));
                    if (anchor >= 0) { insertion = anchor; break; }
                }
                result.Insert(insertion, nextList[index]?.DeepClone());
            }
            return result;
        }
        return after?.DeepClone();
    }

    private static IReadOnlyList<GameEvent> UncommittedRuleChoiceEvents(IReadOnlyList<GameEvent> events,
        IReadOnlyList<RuleChoiceResourceStep> committed)
    {
        // 回收观察只用于生成触发。暂停时尚未消费，完成外层命令时已被移除。
        static string EventHash(GameEvent item)
        {
            if (item.Payload.ContainsKey("sivirRuneObservation") || item.Payload.ContainsKey("recycledCardBoonSources"))
                item = item with { Payload = item.Payload.Where(p => p.Key is not ("sivirRuneObservation" or "recycledCardBoonSources"))
                    .ToDictionary(p => p.Key, p => p.Value) };
            return MatchStateHasher.HashValue(item);
        }

        var remaining = events.ToList(); var cursor = 0;
        foreach (var step in committed)
        {
            // A parent starts before its children but finishes after them. Its activation can precede their events.
            if (step.HasChildren) cursor = 0;
            foreach (var value in step.Events)
            {
                var expected = EventHash(value);
                var index = remaining.FindIndex(cursor, candidate => EventHash(candidate) == expected);
                if (index < 0) throw new InvalidOperationException("Completed resource event prefix no longer matches its command.");
                remaining.RemoveAt(index); cursor = index;
            }
        }
        return remaining;
    }
}
