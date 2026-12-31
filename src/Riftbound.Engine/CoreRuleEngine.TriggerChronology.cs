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
        bool NewHere(TriggerQueueItemState t) => !prior.Contains(t.TriggerId) && (t.EnqueuedAtTick ?? tick) == tick;
        var batch = result.State.TriggerQueue.Where(t => NewHere(t) && IsImmediateTrigger(t)).ToArray();
        var frame = RuleChoices.Value!;
        // 只复核因打出完成而暂存的次序。原先已排好的指令不受后来入队的触发影响。
        var allowMixedOrder = spellFinished && batch.All(t => frame.DeckInstructionOrders.ContainsKey(t.TriggerId) || IsPlayCompletion(t));
        // CN 321：只区分已知的指令和清理。未标出的死亡、伤害等不能一概当成指令。
        var abilityCleanup = !spellFinished && batch.Length > 1 && frame.CleanupTriggers.Count > 0
            && batch.All(t => frame.CleanupTriggers.Contains(t.TriggerId) || frame.DeckInstructionOrders.ContainsKey(t.TriggerId))
            && result.Events.Any(e => e.Kind == "STACK_ITEM_RESOLVED"
                && e.Payload.GetValueOrDefault("stackItemId") is string id
                && before.StackItems.Any(item => item.StackItemId == id && StackObjectRules.IsAbility(item)));

        TriggerQueueItemState Order(TriggerQueueItemState t)
        {
            if (!NewHere(t)) return t;
            if (spellFinished && SpellMoment(t) is { } moment) return t with { InstructionOrder = moment };
            if (abilityCleanup && frame.CleanupTriggers.Contains(t.TriggerId))
                return t with { InstructionOrder = SpellCleanupMoment };
            return allowMixedOrder && frame.DeckInstructionOrders.TryGetValue(t.TriggerId, out var order) && order < 0
                ? t with { InstructionOrder = order } : t;
        }
        var queue = result.State.TriggerQueue.Select(Order)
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
    internal static int TriggerInstructionOrder(MatchState state, TriggerQueueItemState trigger)
    {
        static int? Instruction(TriggerQueueItemState item)
            => item.InstructionOrder ?? (item.TriggeredByEventKind switch
            {
                StandardMovementExhaustionCostEvent => -1,
                "BATTLE_RESULT_DETERMINED" => 1,
                _ => (int?)null
            });

        if (trigger.EnqueuedAtTick is not { } tick || state.CardPlays.Resolved.Count < 2) return Instruction(trigger) ?? 0;
        var plays = state.CardPlays.Resolved.Where(p => p.Tick == tick && (p.Types & 3) != 0).ToArray();
        if (plays.Length < 2) return Instruction(trigger) ?? 0;

        // CN 337.1.b、383.3.d：只有整批都能对应到具体一次打出时才分组。其他指令的编号不能和打出次序混用。
        var position = 0;
        foreach (var candidate in state.TriggerQueue)
        {
            if (candidate.EnqueuedAtTick != tick || candidate.ControllerId != trigger.ControllerId) continue;
            if (Instruction(candidate) is not null) return 0;
            var observed = CompanionPlayedUnit(candidate);
            var index = Array.FindIndex(plays, p => p.PlayId == candidate.PermanentPlayStackItemId || p.Source == observed);
            if (index < 0) return 0;
            if (candidate.TriggerId == trigger.TriggerId) position = index;
        }
        return position;
    }

    internal const int SpellPlayedMoment = 1, SpellCleanupMoment = 2;

    internal static bool IsDeckInstructionTrigger(TriggerQueueItemState trigger)
        => trigger.FieldContext?.RecycledBoon is not null || trigger.FieldContext?.Kind == "SECOND_DRAW"
            || trigger.DrawHandThreshold is not null || trigger.EffectKind == OwnedBanishEmpowerEffect;

    // CN 383.3.d：放逐和回收的触发紧跟原事件，抽牌触发在最后补发，须用实际抽牌位置。
    private static void OrderDeckInstructions(MatchState before, IReadOnlyList<GameEvent> events,
        List<TriggerQueueItemState> queue, Dictionary<string, int>? positions)
    {
        if (queue.Count < 2) return;
        var batch = queue.Where(t => IsImmediateTrigger(t) && !before.TriggerQueue.Any(b => b.TriggerId == t.TriggerId)).ToArray();
        var pending = batch.Where(t => !IsPlayCompletion(t)).ToArray();
        if (pending.Length < 2 || !pending.Any(IsDeckInstructionTrigger)) return;
        positions ??= new(StringComparer.Ordinal);

        for (var index = 0; index < events.Count; index++)
        {
            var ev = events[index];
            if (ev.Kind != "CARDS_RECYCLED" && !(ev.Kind == "CARD_BANISHED" && ev.Payload.ContainsKey("observationHash"))) continue;
            for (var i = index + 1; i < events.Count && events[i].Kind == "TRIGGER_QUEUED"; i++)
                if (Equals(events[i].Payload.GetValueOrDefault("triggeredByEventKind"), ev.Kind)
                    && events[i].Payload.GetValueOrDefault("triggerId") is string id) positions[id] = index;
        }
        // 不按事件条数分组。只有能确认开始了另一条指令时才拆开，否则仍让玩家排序。
        var orders = RuleChoices.Value!.DeckInstructionOrders;
        var located = pending.Where(t => IsDeckInstructionTrigger(t) && positions.ContainsKey(t.TriggerId)).ToArray();
        foreach (var t in located) orders[t.TriggerId] = 0;
        if (located.Length != pending.Length) return;
        var groups = pending.GroupBy(t => positions[t.TriggerId]).OrderBy(g => g.Key).ToArray();
        var order = 0;
        // 最后一条指令沿用默认的 0，之后仍是已打出和清理（1、2）。
        for (var i = groups.Length - 2; i >= 0; i--)
        {
            var start = groups[i].Key;
            var end = groups[i + 1].Key;
            var drawThenRecycle = events[start].Kind == "CARD_DRAWN" && events[end].Kind == "CARDS_RECYCLED"
                && events[start].Payload.GetValueOrDefault("sourceObjectId") is string source
                && Equals(events[end].Payload.GetValueOrDefault("sourceObjectId"), source);
            if (drawThenRecycle || events.Skip(start + 1).Take(end - start - 1).Any(e =>
                e.Kind is BeforeDeckRevealLookEvent or "INSIGHT_COMPLETED" or "MAIN_DECK_CARDS_REVEALED" or "CARDS_REVEALED")) order--;
            if (order == 0) continue;
            foreach (var trigger in groups[i])
            {
                if (pending.Length == batch.Length) queue[queue.IndexOf(trigger)] = trigger with { InstructionOrder = order };
                else orders[trigger.TriggerId] = order;
            }
        }
    }

    // Resolving a spell has three moments: its instructions, then its play is complete (CN 420.4.a), and only then the
    // cleanup, which never runs during a resolution (CN 321). Only skills of the same moment are simultaneous (CN 383.3.d).
    private static bool IsPlayCompletion(TriggerQueueItemState trigger)
        => trigger.TriggeredByEventKind is "SPELL_PLAY_COMPLETED" or "CARD_PLAY_COMPLETED" or "FIRST_CARD_PLAYED"
            or "CARD_PLAYED" or "CARD_PLAYED_FROM_FACE_DOWN";

    private static int? SpellMoment(TriggerQueueItemState trigger)
        => IsPlayCompletion(trigger) ? SpellPlayedMoment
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

    private static bool AreDistinctCommandTriggers(MatchState state, IReadOnlyList<TriggerQueueItemState> triggers)
        => triggers.All(t => t.EnqueuedAtTick is not null)
            && triggers.Select(t => (t.EnqueuedAtTick, Instruction: TriggerInstructionOrder(state, t))).Distinct().Count() == triggers.Count;
}
