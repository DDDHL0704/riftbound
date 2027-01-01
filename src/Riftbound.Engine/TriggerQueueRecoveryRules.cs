namespace Riftbound.Engine;

internal static class TriggerQueueRecoveryRules
{
    // Every timing a unit's skill can be earned at when units become exhausted, and so by paying a standard move (CN 144.2).
    internal static readonly string[] ExhaustionTimings = ["BECAME_EXHAUSTED", "PLAY_OR_EXHAUST",
        "ANOTHER_FRIENDLY_UNIT_EXHAUSTED", "FRIENDLY_UNITS_EXHAUSTED_TOGETHER"];

    // Validate recorded facts independently of the producer and ordering builder.
    // No absent timestamp is reconstructed when loading an old development game.
    internal static bool Valid(MatchState state)
    {
        var ticks = state.TriggerQueue.Where(t => t.EnqueuedAtTick is not null)
            .Select(t => t.EnqueuedAtTick!.Value).ToArray();
        return ticks.All(t => t > 0 && t <= state.Tick)
            && ticks.SequenceEqual(ticks.Order())
            && state.TriggerQueue.All(t => t.PlayMoment is not { } moment
                || t.BeforeDeckSlotId is null && t.PermanentPlayStackItemId is null
                    && t.InstructionOrder is null && state.CardPlays.Resolved.Any(p =>
                        p.PlayId == moment.PlayId && p.Tick == moment.Tick && (p.Types & 3) != 0)
                    && (moment.Phase switch {
                        PermanentPlayPhase.RunePayment or PermanentPlayPhase.AdditionalCost => t.EnqueuedAtTick == moment.Tick,
                        PermanentPlayPhase.BeforeEntryCleanup or PermanentPlayPhase.Cleanup => t.EnqueuedAtTick <= moment.Tick,
                        _ => false }))
            && state.TriggerQueue.All(t => t.BeforeDeckSlotId is null || state.StackItems.Any(s =>
                s.StackItemId == t.BeforeDeckSlotId && (CoreRuleEngine.IsDeckInstructionSlot(s)
                    || t.EnqueuedAtTick < CoreRuleEngine.ConfirmedPlayAtSlot(state, s)?.Tick
                        && state.TriggerQueue.Where(other => other.EnqueuedAtTick == t.EnqueuedAtTick && CoreRuleEngine.IsImmediateTrigger(other))
                            .All(other => other.BeforeDeckSlotId == t.BeforeDeckSlotId))))
            && state.TriggerQueue.All(t => t.InstructionOrder is null || t.EnqueuedAtTick is not null
                && (t.InstructionOrder is CoreRuleEngine.SpellPlayedMoment or CoreRuleEngine.SpellCleanupMoment
                    || t.InstructionOrder == CoreRuleEngine.TargetSelectionMoment && CoreRuleEngine.IsTargetSelectionTrigger(t)
                        && state.TriggerQueue.Any(other => other.EnqueuedAtTick == t.EnqueuedAtTick
                            && !CoreRuleEngine.IsTargetSelectionTrigger(other) && other.InstructionOrder is null)
                    || t.InstructionOrder is < 0 && t.InstructionOrder > -state.TriggerQueue.Count
                        && CoreRuleEngine.IsDeckInstructionTrigger(t)))
            && state.TriggerQueue.Where(t => t.TriggeredByEventKind == CoreRuleEngine.StandardMovementExhaustionCostEvent)
                .All(t => t.EnqueuedAtTick is not null
                    && (ExhaustionTimings.Contains(t.UnitEvent?.Timing) || t.InsightContext is { Kind: "EXHAUSTED" }));
    }

    internal static bool ValidControllerOrderConfirmations(MatchState state)
    {
        var confirmed = state.TriggerQueue.Where(t => t.ControllerOrderConfirmed)
            .Select(t => t.TriggerId).ToHashSet(StringComparer.Ordinal);
        if (confirmed.Count == 0) return true;
        if (state.TriggerQueue.Any(t => !state.Seats.ContainsKey(t.ControllerId) || t.EnqueuedAtTick >= state.Tick))
            return false;

        // 只允许停在两次提问之间。一次回答涉及的各组必须全部确认，最后一次答完就已入链。
        foreach (var question in CoreRuleEngine.TriggerOrderQuestions(state))
        {
            if (confirmed.Count == 0) return true;
            if (!question.TriggerIds.All(confirmed.Remove)) return false;
        }
        return false;
    }
}
