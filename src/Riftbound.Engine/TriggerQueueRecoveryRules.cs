using System.Text.Json;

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
            && state.TriggerQueue.All(t => t.BeforeDeckSlotId is null || state.StackItems.Any(s =>
                s.StackItemId == t.BeforeDeckSlotId && CoreRuleEngine.IsDeckInstructionSlot(s)))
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
        if (!state.TriggerQueue.Any(t => t.ControllerOrderConfirmed)) return true;
        var choices = state.TriggerQueue.GroupBy(t => (t.EnqueuedAtTick, t.BeforeDeckSlotId, t.ControllerId, Instruction: CoreRuleEngine.TriggerInstructionOrder(state, t)))
            .Where(group => group.Count() > 1).Select(group => group.Key.ControllerId).Distinct(StringComparer.Ordinal).ToHashSet();
        var confirmed = state.TriggerQueue.Where(t => t.ControllerOrderConfirmed)
            .Select(t => t.ControllerId).Distinct(StringComparer.Ordinal).ToHashSet();
        if (!confirmed.IsSubsetOf(choices) || confirmed.Count >= choices.Count
            || state.TriggerQueue.Any(t => !state.Seats.ContainsKey(t.ControllerId) || t.EnqueuedAtTick >= state.Tick
                || t.ControllerOrderConfirmed != confirmed.Contains(t.ControllerId))) return false;

        var first = state.TurnPlayerId;
        if (state.TriggerQueue.Any(t => t.TriggeredByEventKind == "BATTLE_ROLES_ESTABLISHED"))
        {
            const string prefix = "BATTLE_RESPONSE_DECLARATION_CONTEXT:";
            var markers = state.UntilEndOfTurnEffects.Where(s => s.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
            if (markers.Length != 1) return false;
            try
            {
                using var document = JsonDocument.Parse(Convert.FromBase64String(markers[0][prefix.Length..]));
                if (document.RootElement.TryGetProperty("InitialAttackingPlayerId", out var player)
                    && player.ValueKind == JsonValueKind.String) first = player.GetString()!;
            }
            catch (Exception error) when (error is FormatException or JsonException) { return false; }
        }
        var apnap = new[] { first }.Concat(state.Seats.OrderBy(p => p.Value, StringComparer.Ordinal).Select(p => p.Key))
            .Distinct(StringComparer.Ordinal).Where(choices.Contains).ToArray();
        return confirmed.SetEquals(apnap.Take(confirmed.Count));
    }
}
