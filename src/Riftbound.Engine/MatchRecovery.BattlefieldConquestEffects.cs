using Riftbound.Contracts;

namespace Riftbound.Engine;

public static partial class MatchRecoveryValidator
{
    private static void ValidateBattlefieldConquestEffects(MatchState state, List<string> errors)
    {
        foreach (var trigger in state.TriggerQueue)
        {
            if (trigger.BattlefieldConquest is not { } context)
            {
                if (CoreRuleEngine.IsBattlefieldConquestEffect(trigger.EffectKind))
                    errors.Add("missing captured battlefield conquest effect");
                continue;
            }
            if (!CoreRuleEngine.ValidBattlefieldConquestContext(state, context, trigger.EffectKind,
                    trigger.SourceObjectId, trigger.ControllerId, trigger.SourceCardNo)
                || trigger.EnqueuedAtTick != context.ConquestTick || trigger.TriggeredByEventKind != "BATTLEFIELD_CONQUERED"
                || trigger.TriggerId != CoreRuleEngine.BattlefieldConquestTriggerId(context)
                || MatchStateHasher.HashValue(trigger) != MatchStateHasher.HashValue(new TriggerQueueItemState(
                    trigger.TriggerId, trigger.ControllerId, trigger.SourceObjectId, trigger.EffectKind,
                    trigger.TriggeredByEventKind, trigger.TimingContext)
                {
                    EnqueuedAtTick = trigger.EnqueuedAtTick, ControllerOrderConfirmed = trigger.ControllerOrderConfirmed,
                    SourceCardNo = trigger.SourceCardNo, BattlefieldConquest = context
                }))
                errors.Add("invalid captured battlefield conquest queue");
        }
        foreach (var item in state.StackItems)
        {
            if (item.BattlefieldConquest is not { } context)
            {
                if (CoreRuleEngine.IsBattlefieldConquestEffect(item.EffectKind))
                    errors.Add("missing captured battlefield conquest stack effect");
                continue;
            }
            if (!CoreRuleEngine.ValidBattlefieldConquestContext(state, context, item.EffectKind,
                    item.SourceObjectId, item.ControllerId, item.CardNo)
                || item.StackItemId != "ordered-" + CoreRuleEngine.BattlefieldConquestTriggerId(context)
                || MatchStateHasher.HashValue(item) != MatchStateHasher.HashValue(new StackItemState(
                    item.StackItemId, item.ControllerId, item.SourceObjectId, item.EffectKind, item.CardNo,
                    timingContext: item.TimingContext)
                {
                    BattlefieldConquest = context,
                    TriggerCost = CoreRuleEngine.BattlefieldConquestReturnsUnitAsCost(item)
                        || item.EffectKind == TriggerKinds.BattlefieldConquerPayReadyLegend ? item.TriggerCost : null,
                    TokenEntryPlan = CoreRuleEngine.BattlefieldConquestCreatesUnitToken(item) ? item.TokenEntryPlan : null
                }))
                errors.Add("invalid captured battlefield conquest stack");
        }
    }

    private static void ValidateBattlefieldConquestEffectHistory(MatchState state,
        IReadOnlyList<RecoveredCommand> commands, IReadOnlyList<RecoveredEvent> events, List<string> errors)
    {
        foreach (var item in state.StackItems)
        {
            if (item.BattlefieldConquest is not { } context || item.TriggerCost?.ReturnedUnit is not { } returned) continue;
            if (!events.Any(e => e.Tick > context.ConquestTick && e.Event.Kind == "TRIGGER_CONFIRMED"
                && TryReadObjectString(e.Event.Payload, "stackItemId", out var stackId) && stackId == item.StackItemId
                && TryReadObjectString(e.Event.Payload, "returnedObjectId", out var unitId) && unitId == returned.ObjectId
                && TryReadObjectLong(e.Event.Payload, "returnedObjectGeneration", out var generation)
                && generation == returned.Generation))
                errors.Add("battlefield conquest return cost is not bound to accepted confirmation history");
        }
        var pending = state.TriggerQueue.Select(trigger => (trigger.BattlefieldConquest, trigger.EffectKind))
            .Concat(state.StackItems.Select(item => (item.BattlefieldConquest, item.EffectKind)));
        foreach (var (context, effect) in pending)
        {
            if (context?.Source is not { } source) continue;
            var triggerId = CoreRuleEngine.BattlefieldConquestTriggerId(context);
            var conquests = events.Where(e => e.Tick == context.ConquestTick && e.Event.Kind == "BATTLEFIELD_CONQUERED"
                && TryReadObjectString(e.Event.Payload, "playerId", out var player) && player == context.ControllerId
                && TryReadObjectString(e.Event.Payload, "battlefieldId", out var field) && field == source.ObjectId
                && TryReadObjectString(e.Event.Payload, "sourceObjectId", out var conqueror)
                && conqueror == context.ConquestSourceObjectId
                && TryReadObjectLong(e.Event.Payload, "conqueredBattlefieldGeneration", out var generation)
                && generation == source.Generation
                && (context.AssignedOverkillDamage == 0
                    || TryReadObjectLong(e.Event.Payload, "assignedOverkillDamageToEnemyUnits", out var overkill)
                        && overkill == context.AssignedOverkillDamage)).Take(2).ToArray();
            var queued = events.Where(e => e.Tick == context.ConquestTick && e.Event.Kind == "TRIGGER_QUEUED"
                && TryReadObjectString(e.Event.Payload, "triggerId", out var id) && id == triggerId
                && TryReadObjectString(e.Event.Payload, "controllerId", out var player) && player == context.ControllerId
                && TryReadObjectString(e.Event.Payload, "sourceObjectId", out var field) && field == source.ObjectId
                && TryReadObjectLong(e.Event.Payload, "sourceGeneration", out var generation) && generation == source.Generation
                && TryReadObjectString(e.Event.Payload, "effectKind", out var kind) && kind == effect
                && TryReadObjectString(e.Event.Payload, "triggeredByEventKind", out var reason)
                && reason == "BATTLEFIELD_CONQUERED").Take(2).ToArray();
            if (conquests.Length != 1 || queued.Length != 1 || queued[0].Sequence <= conquests[0].Sequence
                || !commands.Any(command => command.Accepted && command.CompletedTick == context.ConquestTick
                    && command.StartedEventSequence < conquests[0].Sequence && command.CompletedEventSequence >= queued[0].Sequence))
                errors.Add("captured battlefield conquest effect is not bound to accepted conquest history");
        }

        foreach (var item in state.StackItems.Where(item => item.EffectKind == TriggerKinds.BattlefieldConquerPayReadyLegend
            && item.TriggerCost is not null))
        {
            var paid = events.Where(e => e.Event.Kind == "COST_PAID"
                && TryReadObjectString(e.Event.Payload, "stackItemId", out var stackId) && stackId == item.StackItemId
                && TryReadObjectString(e.Event.Payload, "playerId", out var player) && player == item.ControllerId
                && TryReadObjectString(e.Event.Payload, "reason", out var reason) && reason == item.EffectKind
                && TryReadObjectLong(e.Event.Payload, "mana", out var mana) && mana == item.TriggerCost!.Mana)
                .Take(2).ToArray();
            if (paid.Length != 1 || !commands.Any(command => command.Accepted
                && command.CommandType == CommandTypes.PayCost && command.PlayerId == item.ControllerId
                && command.CompletedTick == paid[0].Tick && command.StartedEventSequence < paid[0].Sequence
                && command.CompletedEventSequence >= paid[0].Sequence))
                errors.Add("captured battlefield conquest cost is not bound to its original payment");
        }
    }
}
