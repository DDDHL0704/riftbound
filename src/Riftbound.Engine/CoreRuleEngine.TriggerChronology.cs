using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    internal const string StandardMovementExhaustionCostEvent = "STANDARD_MOVEMENT_EXHAUSTION_COST";

    internal static IReadOnlyList<string> TriggerResolutionOrderIds(MatchState state)
        => BuildLegalResolutionTriggerControllerBlocks(state).SelectMany(block => block.TriggerIds).ToArray();

    internal static IReadOnlyList<IReadOnlyDictionary<string, object?>> TriggerInsertionControllerBlocks(MatchState state)
        => TriggerControllerBlockViews(BuildApnapTriggerControllerBlocks(state));

    // Only skills of one group may trade places. The groups are listed from the top of the chain.
    internal static string[][] TriggerOrderGroups(MatchState state)
        => BuildLegalResolutionTriggerControllerBlocks(state).Select(block => block.TriggerIds.ToArray()).ToArray();

    internal static IReadOnlyList<string> TriggerChoiceControllerIds(MatchState state)
    {
        var controllers = BuildApnapTriggerControllerBlocks(state).Where(block => block.TriggerIds.Count > 1)
            .Select(block => block.ControllerId).Distinct(StringComparer.Ordinal).ToArray();
        return OrderTriggerApnapControllerIds(state, controllers);
    }

    internal static string? NextTriggerChoiceControllerId(MatchState state)
        => TriggerChoiceControllerIds(state).FirstOrDefault(controller => state.TriggerQueue
            .Any(t => t.ControllerId == controller && !t.ControllerOrderConfirmed));

    // A later command cannot make an earlier earned trigger simultaneous with it.
    // This records command chronology; finer ordering inside one command remains
    // the responsibility of the rule that produces its simultaneous group.
    private static ResolutionResult StampNewTriggerQueueTimes(MatchState before, ResolutionResult result)
    {
        if (!result.Accepted) return result;
        var prior = before.TriggerQueue.Select(t => t.TriggerId).ToHashSet(StringComparer.Ordinal);
        var added = result.State.TriggerQueue.Where(t => t.EnqueuedAtTick is null && !prior.Contains(t.TriggerId))
            .Select(t => t.TriggerId).ToHashSet(StringComparer.Ordinal);
        // Replaying a suspended parent still evaluates its original state;
        // newly earned skills belong to this accepted completion, while
        // confirmed resource children keep their earlier recorded ticks.
        var tick = RuleChoices.Value?.CompletionTick ?? result.State.Tick;
        // CN203 / localized Radiance FAQ: paying standard movement's exhaustion
        // costs happens before movement. Preserve that instruction boundary even
        // when both observations are published by the same accepted command.
        var standardMove = RuleChoices.Value?.CommandType == CommandTypes.MoveUnit;
        var spellFinished = OnlyFinishedASpell(before.CardPlays, result.State.CardPlays);
        // A skill that already carries its time, as Draven's death does, was earned at one of these moments all the same.
        var queue = result.State.TriggerQueue.Select(t => spellFinished && !prior.Contains(t.TriggerId)
                && (t.EnqueuedAtTick ?? tick) == tick ? t with { InstructionOrder = SpellMoment(t) ?? t.InstructionOrder } : t)
            .Select(t => added.Contains(t.TriggerId)
                ? t with { EnqueuedAtTick = tick,
                    TriggeredByEventKind = standardMove && t.TriggeredByEventKind == "UNIT_EXHAUSTED"
                        ? StandardMovementExhaustionCostEvent : t.TriggeredByEventKind } : t)
            .OrderBy(t => t.EnqueuedAtTick).ToArray();
        if (added.Count == 0 && result.State.TriggerQueue.SequenceEqual(queue)) return result;
        var state = result.State with {
            TriggerQueue = queue
        };
        var kinds = queue.ToDictionary(t => t.TriggerId, t => t.TriggeredByEventKind, StringComparer.Ordinal);
        var events = result.Events.Select(e => e.Kind == "TRIGGER_QUEUED"
            && e.Payload.GetValueOrDefault("triggerId") is string id && added.Contains(id)
                ? e with { Payload = new Dictionary<string, object?>(e.Payload) {
                    ["enqueuedAtTick"] = tick, ["triggeredByEventKind"] = kinds[id] } } : e).ToArray();
        return result with { State = state, Events = events,
            Snapshots = ResolutionResult.BuildSnapshots(state), Prompts = BuildCorePrompts(state) };
    }

    // Combat deaths occur before the later result-determination instruction
    // (CN 467.3, 468.1, 468.3). Sharing a command tick does not make them
    // simultaneous. Within either instruction the ordinary APNAP rule applies.
    internal static int TriggerInstructionOrder(TriggerQueueItemState trigger)
        => trigger.InstructionOrder ?? (trigger.TriggeredByEventKind == StandardMovementExhaustionCostEvent ? -1
            : trigger.TriggeredByEventKind == "BATTLE_RESULT_DETERMINED" ? 1 : 0);

    internal const int BeforeDrawMoment = -1, SpellPlayedMoment = 1, SpellCleanupMoment = 2;

    // Resolving a spell has three moments: its instructions, then its play is complete (CN 420.4.a), and only then the
    // cleanup, which never runs during a resolution (CN 321). Only skills of the same moment are simultaneous (CN 383.3.d).
    private static int? SpellMoment(TriggerQueueItemState trigger)
        => trigger.TriggeredByEventKind is "SPELL_PLAY_COMPLETED" or "CARD_PLAY_COMPLETED" or "FIRST_CARD_PLAYED"
                or "CARD_PLAYED" or "CARD_PLAYED_FROM_FACE_DOWN" ? SpellPlayedMoment
            : RuleChoices.Value is { } frame && (frame.CleanupTriggers.Contains(trigger.TriggerId)
                || trigger.TriggeredByEventKind is "UNIT_DESTROYED" or "EQUIPMENT_DESTROYED" or "CARD_BANISHED"
                    && frame.CleanedUpObjects.Contains(RemovedObjectId(trigger))) ? SpellCleanupMoment
            : null;

    // The object whose removal earned the skill. A last breath is earned by its own source.
    private static string RemovedObjectId(TriggerQueueItemState trigger)
        => trigger.DeathObserver?.Destroyed.ObjectId ?? trigger.GraveyardPlay?.Destroyed.ObjectId
            ?? trigger.DelayedDestruction?.Unit.ObjectId ?? trigger.EmpowerOtherObserver?.Observed.ObjectId
            ?? trigger.FieldContext?.EquipmentDestruction?.Equipment.ObjectId
            ?? trigger.FieldContext?.BombDestruction?.Bomb.ObjectId ?? trigger.SourceObjectId;

    // A card played inside the resolution waits until all three moments are over (CN 354.3-354.4). Its own skills would need
    // a fourth, so such a command keeps one moment, as every other command does.
    private static bool OnlyFinishedASpell(TurnCardPlayHistory before, TurnCardPlayHistory after)
    {
        CardPlayHistoryEntry[] Added(IReadOnlyList<CardPlayHistoryEntry> old, IReadOnlyList<CardPlayHistoryEntry> current)
            => current.Where(play => old.All(known => known.PlayId != play.PlayId)).ToArray();
        return Added(before.Resolved, after.Resolved) is [var spell] && (spell.Types & 4) != 0
            && Added(before.Finalized, after.Finalized).Length == 0;
    }

    private static bool AreDistinctCommandTriggers(IReadOnlyList<TriggerQueueItemState> triggers)
        => triggers.All(t => t.EnqueuedAtTick is not null)
            && triggers.Select(t => (t.EnqueuedAtTick, Instruction: TriggerInstructionOrder(t))).Distinct().Count() == triggers.Count;
}
