using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Riftbound.Contracts;

namespace Riftbound.Engine;

// These are confirmed resource-child operations and completed instruction
// payments, not authorization to install an outer-action preview. Consumers
// apply only their differences, including the debit before a later resource gain.
internal sealed record RuleChoiceResourceStep(string PlayerId, string ChoiceId,
    JsonElement Before, JsonElement After, IReadOnlyList<GameEvent> Events, bool HasChildren);

// The checkpoint format belongs to the original room. Missing in older journals,
// where the generation advanced only on completion of the outer command.
public enum RuneRecycleIdentityVersion
{
    AfterOuterCommand,
    AtResourceConfirmation
}

public sealed partial record MatchState
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public RuneRecycleIdentityVersion RuneRecycleIdentity { get; init; }
}

public sealed partial class CoreRuleEngine
{
    // Resource deltas can only change stored state. The getters rebuild battle tasks and auras from that state.
    private static readonly JsonSerializerOptions ResourceStepJson = new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver().WithAddedModifier(info =>
        {
            if (info.Type != typeof(MatchState)) return;
            foreach (var property in info.Properties.Where(p => p.Set is null).ToArray())
                info.Properties.Remove(property);
        })
    };
    private static readonly ConditionalWeakTable<RuleChoiceFrame, List<RuleChoiceResourceStep>> ResourceSteps = new();
    private sealed record ResourceStepCapture(RuleChoiceFrame Frame, string PlayerId, string ChoiceId,
        long Tick, JsonElement Before, int ExhaustEventStart, int FirstChild, int FirstNestedTrigger);

    private static ResourceStepCapture? BeginRuleChoiceResourceStep(MatchState before, string player, string choice)
    {
        if (RuleChoices.Value is not { } frame) return null;
        // Later answers move the outer completion, never the prefix of resources already committed.
        var tick = frame.AnswerTick;
        return new(frame, player, choice, tick, JsonSerializer.SerializeToElement(before with { Tick = tick - 1 }, ResourceStepJson),
            frame.InstructionUnitEvents.Count, ResourceSteps.GetOrCreateValue(frame).Count, frame.NestedTriggers.Count);
    }

    private static void CompleteRuleChoiceResourceStep(ResourceStepCapture? capture, MatchState after,
        IReadOnlyList<GameEvent> events)
    {
        if (capture is null) return;
        var steps = ResourceSteps.GetOrCreateValue(capture.Frame);
        var before = capture.Before;
        var hasChildren = steps.Count > capture.FirstChild;
        if (hasChildren)
        {
            // 子步骤已经独立记账。从扣除子步骤影响后的差额中只提交父步骤自己的变化。
            var children = steps.GetRange(capture.FirstChild, steps.Count - capture.FirstChild);
            var baseline = JsonObject.Create(before)!;
            ApplyResourceSteps(baseline, children);
            // 父步骤只拿到了子步骤的场面和池。入队的绝念仍在嵌套队列中，不能记成父步骤删除。
            after = after with { TriggerQueue = after.TriggerQueue.Concat(capture.Frame.NestedTriggers.Skip(capture.FirstNestedTrigger))
                .DistinctBy(trigger => trigger.TriggerId).ToArray() };
            before = JsonSerializer.SerializeToElement(baseline, ResourceStepJson);
            events = UncommittedRuleChoiceEvents(events, children);
        }
        steps.Add(new(capture.PlayerId, capture.ChoiceId, before,
            JsonSerializer.SerializeToElement(after with { Tick = capture.Tick }, ResourceStepJson),
            events.Where(item => item.Kind != CapturedMightInstruction).ToArray(), hasChildren));
    }

    private static IReadOnlyList<RuleChoiceResourceStep> GetCompletedRuleChoiceResources(RuleChoiceFrame frame)
    {
        if (!ResourceSteps.TryGetValue(frame, out var steps)) return [];
        // 先在原池上按正式提交的算法试扣。花到外层尚可撤回的资源时，从该步起等外层付款一起提交。
        var pools = JsonSerializer.SerializeToNode(frame.Origin.RunePools, ResourceStepJson);
        for (var i = 0; i < steps.Count; i++)
        {
            var before = steps[i].Before.GetProperty("runePools");
            var after = steps[i].After.GetProperty("runePools");
            if (JsonElement.DeepEquals(before, after)) continue;
            try
            {
                pools = ApplyRuleChoiceResourceDifference(pools, JsonObject.Create(before), JsonObject.Create(after), "runePools");
                if (pools!.Deserialize<Dictionary<string, RunePool>>(ResourceStepJson)!.Values.Any(p => !p.HasSupportedAmounts))
                    return steps.Take(i).ToArray();
            }
            catch (Exception ex) when (ex is OverflowException or ResourceNumericLimitException)
            {
                return steps.Take(i).ToArray();
            }
        }
        return steps.ToArray();
    }

    // Re-derive the ledger from the original command/answers, never from a saved
    // ledger or displayed preview. ResolveAsync/ValidRuleChoice own its use.
    internal static bool TryReplayRuleChoiceResources(RuleChoiceContinuation pending,
        out IReadOnlyList<RuleChoiceResourceStep> steps)
    {
        steps = [];
        if (pending.Origin is null || pending.Intent is null || pending.Answers is null || pending.Request is null
            || pending.Command.ValueKind != JsonValueKind.Object) return false;
        if (ReplayRuleChoice(pending) is not { Request: { } request } replay
            || MatchStateHasher.HashValue(request) != MatchStateHasher.HashValue(pending.Request)
            || !(replay.Frame.DiscardQueue ?? []).SequenceEqual(pending.DiscardQueue ?? [])) return false;
        steps = GetCompletedRuleChoiceResources(replay.Frame);
        return true;
    }

    // CN 164.2, 430.3: both skills of a rune may be used while something is paid for, and a rune that is tapped first can
    // still be recycled.
    private static IEnumerable<RuleChoiceOption> TapRuneChoices(MatchState context, string player)
    {
        if (!CanGainSpellOnlyMana(context.RunePools.GetValueOrDefault(player, RunePool.Empty), 1)) return [];
        return context.PlayerZones[player].Base.Where(id => CanTapRuneForPayment(context, player, id))
            .Order(StringComparer.Ordinal)
            .Select(rune => new RuleChoiceOption(TapRunePaymentOptionalCostPrefix + rune, "横置符文获得 1 法力，之后继续选择", [rune]));
    }

    private static void ApplyRuleChoiceTapRuneResource(MatchState context, Dictionary<string, PlayerZones> zones,
        Dictionary<string, CardObjectState> cards, Dictionary<string, RunePool> pools, string player,
        string rune, List<GameEvent> events)
    {
        var capture = BeginRuleChoiceResourceStep(context, player, "TAP_RUNE:" + rune);
        var result = ResolveTapRune(context, new("rule-choice-resource", player, CommandTypes.TapRune), new(rune));
        if (!result.Accepted) throw new InvalidOperationException("Invalid generated rune resource: " + result.ErrorMessage);
        ReplaceResourceValues(zones, result.State.PlayerZones);
        ReplaceResourceValues(cards, result.State.CardObjects);
        ReplaceResourceValues(pools, result.State.RunePools);
        events.AddRange(result.Events);
        CompleteRuleChoiceResourceStep(capture, result.State, result.Events);
    }

    private static void ApplyRuleChoiceRecycleRuneResource(MatchState context, Dictionary<string, PlayerZones> zones,
        Dictionary<string, CardObjectState> cards, Dictionary<string, RunePool> pools, string player,
        string rune, List<GameEvent> events, string paymentWindow)
    {
        var capture = BeginRuleChoiceResourceStep(context, player, "RECYCLE_RUNE:" + rune);
        var eventStart = events.Count;
        var locations = context.ObjectLocations.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var paid = ApplyRecycleRunePaymentResourceActions(pools, zones, cards, locations, player, [rune], events, paymentWindow);
        // CN 124, 164.2.b, 430.2. The rune is already in the deck while the
        // next question is open. The outer continuity pass takes the maximum
        // against the original generation, so it won't increment a second time.
        if (events.Count > eventStart && context.RuneRecycleIdentity == RuneRecycleIdentityVersion.AtResourceConfirmation)
            AdvanceNonFieldObjectIdentity(cards, rune);
        ReplaceResourceValues(pools, paid);
        var after = context with { PlayerZones = zones, CardObjects = cards, RunePools = pools, ObjectLocations = locations };
        CompleteRuleChoiceResourceStep(capture, after, events.Skip(eventStart).ToArray());
    }

    private static void ReplaceResourceValues<T>(Dictionary<string, T> target, IReadOnlyDictionary<string, T> source)
    {
        if (ReferenceEquals(target, source)) return;
        target.Clear(); foreach (var pair in source) target[pair.Key] = pair.Value;
    }
}
