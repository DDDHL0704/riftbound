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

    internal sealed record TriggerOrderQuestion(string ControllerId, IReadOnlyList<string> TriggerIds);

    // 383.3.d：同一玩家连续要排的组一次问完。单条技能无需选择，不打断提问，也不能换位。
    internal static IEnumerable<TriggerOrderQuestion> TriggerOrderQuestions(MatchState state)
    {
        string? controller = null;
        List<string> ids = [];
        foreach (var group in BuildApnapTriggerControllerBlocks(state))
        {
            if (group.TriggerIds.Count < 2) continue;
            if (controller is not null && controller != group.ControllerId)
            {
                yield return new(controller, ids);
                ids = [];
            }
            controller = group.ControllerId;
            ids.AddRange(group.TriggerIds);
        }
        if (controller is not null) yield return new(controller, ids);
    }

    internal static IEnumerable<TriggerOrderQuestion> PendingTriggerChoices(MatchState state)
        => TriggerOrderQuestions(state).SkipWhile(question => state.TriggerQueue.Any(t =>
            t.ControllerOrderConfirmed && t.TriggerId == question.TriggerIds[0]));

    internal static string? NextTriggerChoiceControllerId(MatchState state)
        => PendingTriggerChoices(state).FirstOrDefault()?.ControllerId;

    // A later command cannot make an earlier earned trigger simultaneous with it.
    // This records command chronology; finer ordering inside one command remains
    // the responsibility of the rule that produces its simultaneous group.
    private static ResolutionResult StampNewTriggerQueueTimes(MatchState before, ResolutionResult result)
    {
        if (!result.Accepted) return result;
        var prior = before.TriggerQueue.Select(t => t.TriggerId).ToHashSet(StringComparer.Ordinal);
        var added = result.State.TriggerQueue.Where(t => t.EnqueuedAtTick is null && !prior.Contains(t.TriggerId))
            .Select(t => t.TriggerId).ToHashSet(StringComparer.Ordinal);
        var tick = RuleChoices.Value?.CompletionTick ?? result.State.Tick;
        // CN203 / localized Radiance FAQ: paying standard movement's exhaustion
        // costs happens before movement. Preserve that instruction boundary even
        // when both observations are published by the same accepted command.
        var commandType = RuleChoices.Value?.CommandType;
        var standardMove = commandType == CommandTypes.MoveUnit;
        var declaresTargets = commandType is CommandTypes.PlayCard or CommandTypes.ActivateAbility;
        var frame = RuleChoices.Value!;
        // CN 355/357、403/405、383.4.b：原指令第一步就已选目标。续付时从存档里的起点重建，
        // 不改已确认资源的时点，也不提前后来确认触发技能时才选的目标。
        var selectionTick = declaresTargets ? frame.Origin.Tick + 1 : tick;
        long EnqueueTick(TriggerQueueItemState t)
        {
            if (t.EnqueuedAtTick is { } recorded) return recorded;
            if (selectionTick == tick || !IsTargetSelectionTrigger(t)) return tick;
            var cause = t.UnitEvent?.TargetSelection?.CauseId ?? t.FieldContext?.SelfAction?.CauseId;
            return t.SpellContext is not null || result.Events.Any(e => e.Kind == "STACK_ITEM_ADDED"
                && Equals(e.Payload.GetValueOrDefault("stackItemId"), cause)) ? selectionTick : tick;
        }

        var spellFinished = OnlyFinishedASpell(before.CardPlays, result.State.CardPlays);
        bool NewHere(TriggerQueueItemState t) => !prior.Contains(t.TriggerId) && EnqueueTick(t) == tick;
        var batch = result.State.TriggerQueue.Where(t => NewHere(t) && IsImmediateTrigger(t)).ToArray();
        var separateTargets = declaresTargets && CanSeparateTargetSelection(batch, result.Events);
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
            if (separateTargets && IsImmediateTrigger(t) && IsTargetSelectionTrigger(t)) return t with { InstructionOrder = TargetSelectionMoment };
            if (spellFinished && SpellMoment(t) is { } moment) return t with { InstructionOrder = moment };
            if (abilityCleanup && frame.CleanupTriggers.Contains(t.TriggerId))
                return t with { InstructionOrder = SpellCleanupMoment };
            return allowMixedOrder && frame.DeckInstructionOrders.TryGetValue(t.TriggerId, out var order) && order < 0
                ? t with { InstructionOrder = order } : t;
        }
        var queue = result.State.TriggerQueue.Select(Order)
            .Select(t => added.Contains(t.TriggerId)
                ? t with { EnqueuedAtTick = EnqueueTick(t),
                    TriggeredByEventKind = standardMove && t.TriggeredByEventKind == "UNIT_EXHAUSTED"
                        ? StandardMovementExhaustionCostEvent : t.TriggeredByEventKind } : t)
            .OrderBy(t => t.EnqueuedAtTick).ToArray();
        if (added.Count == 0 && result.State.TriggerQueue.SequenceEqual(queue)) return result;
        var state = result.State with {
            TriggerQueue = queue
        };
        var byId = queue.ToDictionary(t => t.TriggerId, StringComparer.Ordinal);
        var events = result.Events.Select(e => e.Kind == "TRIGGER_QUEUED"
            && e.Payload.GetValueOrDefault("triggerId") is string id && added.Contains(id)
                ? e with { Payload = new Dictionary<string, object?>(e.Payload) {
                    ["enqueuedAtTick"] = byId[id].EnqueuedAtTick, ["triggeredByEventKind"] = byId[id].TriggeredByEventKind } } : e).ToArray();
        return result with { State = state, Events = events,
            Snapshots = ResolutionResult.BuildSnapshots(state), Prompts = BuildCorePrompts(state) };
    }

    // 357、359.2、321.1：只区分能归到同一次打出的付款、进场和清理。补记技能时事件的写出位置不代表时刻。
    private static ResolutionResult OrderPermanentPlayMoments(MatchState before, ResolutionResult result)
    {
        var state = result.State;
        if (RuleChoices.Value is not { CommandType: CommandTypes.PlayCard, PermanentCostsPaidThrough: { } paidThrough } frame
            || state.CardPlays.Resolved.Where(p => p.Tick == state.Tick).ToArray() is not [var play]
            || (play.Types & 3) == 0 || before.CardPlays.Resolved.Any(p => p.PlayId == play.PlayId)) return result;

        var queue = state.TriggerQueue.ToArray();
        var changed = false;
        for (var i = 0; i < queue.Length; i++)
        {
            var t = queue[i];
            if (!IsImmediateTrigger(t) || before.TriggerQueue.Any(old => old.TriggerId == t.TriggerId)) continue;
            if (t.BeforeDeckSlotId is not null || t.InstructionOrder is not null) return result;
            var cleanup = t.EnqueuedAtTick > paidThrough && t.EnqueuedAtTick < play.Tick
                && frame.CleanupTriggers.Contains(t.TriggerId);
            if (!cleanup && (t.EnqueuedAtTick < play.Tick || !PaidForPlay(t)))
            {
                if (!ObservesPlay(state, t, play, true)) return result;
                continue;
            }
            queue[i] = t with { PlayMoment = new(play.PlayId, play.Tick, cleanup) };
            changed = true;
        }
        return changed ? result with { State = state with { TriggerQueue = queue } } : result;

        bool PaidForPlay(TriggerQueueItemState trigger)
        {
            if (trigger.TriggeredByEventKind is not ("UNIT_DESTROYED" or "EQUIPMENT_DESTROYED" or "RUNE_RECYCLED"))
                return false;
            var causes = result.Events.Where(e => e.Kind == trigger.TriggeredByEventKind &&
                (e.Kind == "RUNE_RECYCLED" ? Equals(e.Payload.GetValueOrDefault("playerId"), trigger.ControllerId)
                    : Equals(e.Payload.GetValueOrDefault("targetObjectId"), RemovedObjectId(trigger)))).ToArray();
            return causes.Length > 0 && causes.All(e => e.Kind == "RUNE_RECYCLED"
                ? Equals(e.Payload.GetValueOrDefault("paymentId"),
                    PaymentCostRules.BuildPaymentId(play.Tick, "PLAY_CARD", play.PlayerId, play.Source.ObjectId))
                : Equals(e.Payload.GetValueOrDefault("sourceObjectId"), play.Source.ObjectId)
                    && e.Payload.GetValueOrDefault("reason") is "ADDITIONAL_COST");
        }
    }

    // Combat deaths occur before the later result-determination instruction
    // (CN 467.3, 468.1, 468.3). Sharing a command tick does not make them
    // simultaneous. Within either instruction the ordinary APNAP rule applies.
    internal static int TriggerInstructionOrder(TriggerQueueItemState trigger)
        // 357.1 的符能支付先于 357.2 的摧毁费用，即使两者都在进场前完成。
        => trigger.InstructionOrder ?? (trigger.PlayMoment is { InCleanup: false } && trigger.TriggeredByEventKind == "RUNE_RECYCLED" ? -1
            : trigger.TriggeredByEventKind == StandardMovementExhaustionCostEvent ? -1
            : trigger.TriggeredByEventKind == "BATTLE_RESULT_DETERMINED" ? 1 : 0);

    internal const int TargetSelectionMoment = -1;

    internal static bool IsTargetSelectionTrigger(TriggerQueueItemState trigger)
        => trigger.TriggeredByEventKind switch {
            "TARGET_CONFIRMED" => trigger.UnitEvent?.TargetSelection is not null || trigger.FieldContext?.SelfAction?.Action == "TARGETED",
            "SPELL_TARGET_CHOSEN" => trigger.SpellContext?.Kind == TriggerKinds.BattlefieldFriendlySpellDraw,
            _ => false
        };

    // CN 355/357, 403/405, 383.3.d: the collector can publish the payment first.
    // If even one cause is missing or ambiguous, leave the entire batch to the players.
    private static bool CanSeparateTargetSelection(TriggerQueueItemState[] batch, IReadOnlyList<GameEvent> events)
    {
        if (batch.Length < 2 || !batch.Any(IsTargetSelectionTrigger)) return false;
        var others = batch.Where(t => !IsTargetSelectionTrigger(t)).Select(t => t.TriggeredByEventKind).Distinct().ToArray();
        if (others.Length == 0) return false;
        foreach (var kind in others)
        {
            var causes = events.Where(e => e.Kind == kind).ToArray();
            if (causes.Length == 0 || !causes.All(IsPayment)) return false;
        }
        return true;

        bool IsPayment(GameEvent cause)
        {
            var payload = cause.Payload;
            if (payload.GetValueOrDefault("reason") is "ADDITIONAL_COST" or "OPTIONAL_COST" or "REQUIRED_COST"
                or "ABILITY_COST" or "PLAY_ADDITIONAL_COST" or "PLAY_COST_REDUCTION") return true;
            if (cause.Kind is "RUNE_RECYCLED" or "BOON_CONSUMED"
                && payload.GetValueOrDefault("paymentWindow") is "PLAY_CARD" or "ACTIVATE_ABILITY") return true;
            if (cause.Kind is not ("UNIT_EXHAUSTED" or "BOON_CONSUMED")) return false;
            return events.Any(e => e.Kind == "COST_PAID"
                && payload.GetValueOrDefault("sourceObjectId") is string source && Equals(e.Payload.GetValueOrDefault("sourceObjectId"), source)
                && (payload.GetValueOrDefault("abilityId") is string ability && Equals(e.Payload.GetValueOrDefault("abilityId"), ability)
                    || cause.Kind == "UNIT_EXHAUSTED" && payload.GetValueOrDefault("targetObjectId") is string target
                        && PayloadStringValues(e, "optionalCosts").Contains(ExhaustFriendlyUnitOptionalCostPrefix + target)));
        }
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

    private static bool AreDistinctCommandTriggers(IReadOnlyList<TriggerQueueItemState> triggers)
        => triggers.All(t => t.EnqueuedAtTick is not null && t.PlayMoment is null)
            && triggers.Select(t => (t.EnqueuedAtTick, Instruction: TriggerInstructionOrder(t))).Distinct().Count() == triggers.Count;
}
