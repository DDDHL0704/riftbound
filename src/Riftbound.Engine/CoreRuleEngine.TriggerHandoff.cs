using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed record DuelChainFocusState(string FocusPlayerId, IReadOnlyList<string> PassedFocusPlayerIds);

public sealed partial class CoreRuleEngine
{
    private static ResolutionResult CaptureDuelChainFocus(MatchState before, ResolutionResult result)
    {
        if (!result.Accepted || result.State.DuelChainFocus is not null || before.StackItems.Count > 0
            || before.TimingState != TimingStates.SpellDuelOpen || before.FocusPlayerId is not { } focus
            || !result.Events.Any(e => e.Kind is "STACK_ITEM_ADDED" or "PERMANENT_CONFIRMED")) return result;
        // Direct permanent plays replace STACK_ITEM_ADDED with PERMANENT_CONFIRMED.
        // The play still passes focus after its whole chain, including choices (CN 340.2.a, 347.1.b).
        return result with { State = result.State with { DuelChainFocus = new(NextPlayerIdAfter(before, focus), []) } };
    }

    // Resource skills remain available for payment. Other pending triggers must reach
    // the response/ordering window before the next ordinary action or battlefield task.
    internal static bool IsImmediateTrigger(TriggerQueueItemState trigger) =>
        !IsImmediateResourceTrigger(trigger)
        && !string.Equals(trigger.EffectKind, P4ActivatedAbilityCatalog.BlueSentinelResourceAbilityEffectKind, StringComparison.Ordinal);

    private static ResolutionResult PrepareTriggerHandoff(MatchState before, ResolutionResult result)
    {
        if (!result.Accepted || result.State.TriggerQueue.Count == 0) return result;
        var prior = before.TriggerQueue.Select(t => t.TriggerId).ToHashSet(StringComparer.Ordinal);
        var timing = before.StackItems.LastOrDefault()?.TimingContext;
        if (timing is not (TimingStates.SpellDuelOpen or TimingStates.NeutralClosed))
            timing = before.SpellDuelState.IsActive ? TimingStates.SpellDuelOpen : null;
        var duelClosed = timing == TimingStates.SpellDuelOpen && result.Events.Any(e => e.Kind == "SPELL_DUEL_CLOSED");
        var triggers = result.State.TriggerQueue.Select(trigger => {
            var captured = CaptureDeathTriggerSource(trigger, before.CardObjects, result.State.CardObjects);
            if (prior.Contains(captured.TriggerId)) return captured;
            // CN 348.2：对决关闭后才结算控制权。新触发入链时按当时的窗口决定去处，不能恢复刚关闭的对决。
            if (duelClosed)
                return captured.TimingContext == TimingStates.SpellDuelOpen ? captured with { TimingContext = "" } : captured;
            // Post-resolution death collectors run after the old stack-local
            // inheritance pass. Preserve the same chain for their new skills.
            return captured.TriggeredByEventKind == TriggerTimings.UnitDestroyed
                && IsImmediateTrigger(captured) && string.IsNullOrWhiteSpace(captured.TimingContext) && timing is not null
                    ? captured with { TimingContext = timing } : captured;
        }).ToArray();
        return result with { State = result.State with { TriggerQueue = triggers } };
    }

    private static TriggerQueueItemState CaptureDeathTriggerSource(TriggerQueueItemState trigger,
        IReadOnlyDictionary<string, CardObjectState> before, IReadOnlyDictionary<string, CardObjectState> after)
        => trigger.TriggeredByEventKind == "UNIT_DESTROYED" && trigger.SourceCardNo is null
            ? trigger with { SourceCardNo = before.GetValueOrDefault(trigger.SourceObjectId)?.CardNo
                ?? after.GetValueOrDefault(trigger.SourceObjectId)?.CardNo }
            : trigger;

    private static bool OnlyUnconfirmableTemperedCompanion(MatchState state, IReadOnlyList<TriggerQueueItemState> pending)
    {
        if (pending.Count != 2) return false;
        var tempered = pending.FirstOrDefault(t => t.Tempered is not null);
        var deferred = pending.FirstOrDefault(t => t.PermanentPlayStackItemId is not null);
        return tempered is not null && deferred is { PermanentPlayStackItemId: { } id }
            && state.StackItems.FirstOrDefault(i => i.StackItemId == id) is { } item
            && tempered.TriggeredByEventKind == deferred.TriggeredByEventKind
            && ValidPermanentPlayCompanion(state, tempered, item, deferred.EnqueuedAtTick)
            && TemperedTargets(state, tempered.ControllerId).Length == 0;
    }

    internal static bool IsDeckInstructionSlot(StackItemState item)
        => item.DeckPlayPendingCard is not null || item.ObservedDeckPlay is not null || item.DeckPlayReflexive is not null;

    // 已确认的常驻牌也能作为链位，只有待确认的牌堆指令才会暂停后续打出。
    private static bool HasTriggerBeforeDeckSlot(MatchState state)
        => state.TriggerQueue.Any(t => t.BeforeDeckSlotId is { } id
            && state.StackItems.Any(s => s.StackItemId == id && IsDeckInstructionSlot(s)));

    // 有同次观察技能的打出会随队列重新入链，原占位不能再作为插入位置。
    internal static CardPlayHistoryEntry? ConfirmedPlayAtSlot(MatchState state, StackItemState item)
        => item.SourceConfirmed && !state.TriggerQueue.Any(t => t.PermanentPlayStackItemId == item.StackItemId)
            ? state.CardPlays.Resolved.FirstOrDefault(p => (p.Types & 3) != 0 && p.PlayId == item.StackItemId
                && p.Source.ObjectId == item.SourceObjectId)
            : null;

    private static string? DeckSlotAtInstruction(GameEvent ev, IReadOnlyList<StackItemState> slots)
    {
        if (ev.Kind == "STACK_ITEM_PENDING" && ev.Payload.GetValueOrDefault("stackItemId") is string id
            && slots.Any(s => s.StackItemId == id && IsDeckInstructionSlot(s))) return id;
        if (ev.Kind == "CARD_BANISHED" && ev.Payload.ContainsKey("observationHash"))
            return slots.FirstOrDefault(s => s.ObservedDeckPlay is not null
                && Equals(s.SourceObjectId, ev.Payload.GetValueOrDefault("targetObjectId")))?.StackItemId;
        return null;
    }

    // CN 337.1.b / 383.3.d：按产生技能的指令定位，补记触发的先后不能拆开同一次摧毁。
    private static ResolutionResult BindDeckConfirmationOrder(MatchState before, ResolutionResult result)
    {
        var state = result.State;
        if (!result.Accepted || state.TriggerQueue.Count == 0) return result;
        var slots = state.StackItems.Where(s => IsDeckInstructionSlot(s)
            && !before.StackItems.Any(b => b.StackItemId == s.StackItemId)).ToArray();
        if (slots.Length == 0) return result;

        var boundaries = new Dictionary<string, string>();
        var deaths = state.TriggerQueue.Where(t => t.TriggeredByEventKind == TriggerTimings.UnitDestroyed)
            .ToLookup(RemovedObjectId);
        string? next = null;
        foreach (var ev in result.Events.Reverse())
        {
            next = DeckSlotAtInstruction(ev, slots) ?? next;
            if (next is null) continue;
            if (ev.Kind == "UNIT_DESTROYED" && ev.Payload.GetValueOrDefault("targetObjectId") is string destroyed)
                foreach (var trigger in deaths[destroyed]) boundaries[trigger.TriggerId] = next;
            if (ev.Kind == "TRIGGER_QUEUED" && ev.Payload.GetValueOrDefault("triggerId") is string triggerId)
                boundaries.TryAdd(triggerId, next);
        }
        var queue = state.TriggerQueue.Select(t =>
        {
            if (!IsImmediateTrigger(t) || t.BeforeDeckSlotId is not null) return t;
            var slot = before.TriggerQueue.Any(b => b.TriggerId == t.TriggerId) ? slots[0].StackItemId
                : boundaries.GetValueOrDefault(t.TriggerId);
            return slot is null ? t : t with { BeforeDeckSlotId = slot };
        }).ToArray();
        // 无需选择也要占据原链位，否则后打出的法术反而在该技能之后结算。
        return result with { State = state with { TriggerQueue = queue } };
    }

    private static ResolutionResult BindEarlierTriggersBeforePlay(MatchState before, ResolutionResult result)
    {
        var state = result.State;
        // 383.3.d：同一步的观察技能可能在不同阶段补记，不能按事件写出的位置拆组。
        if (!result.Accepted || !state.TriggerQueue.Any(t => t.EnqueuedAtTick < state.Tick)) return result;
        // 同一步清理待命容量时会再次收集触发，已确认的牌不能再给后来的技能定位。
        var plays = state.StackItems.Where(s => ConfirmedPlayAtSlot(state, s)?.Tick == state.Tick
            && !before.StackItems.Any(b => b.StackItemId == s.StackItemId && b.SourceConfirmed))
            .Select(s => s.StackItemId).ToArray();
        if (plays.Length == 0) return result;

        // 337.1.b：原队列早于本次打出。付款回答的事件整段保留，可区分进场前付款和进场后清理。
        var slots = before.TriggerQueue.ToDictionary(t => t.TriggerId, _ => plays[0]);
        string? next = null;
        foreach (var ev in result.Events.Reverse())
        {
            if (ev.Kind == "PERMANENT_CONFIRMED" && ev.Payload.GetValueOrDefault("stackItemId") is string id
                && plays.Contains(id)) next = id;
            if (next is not null && ev.Kind == "TRIGGER_QUEUED" && ev.Payload.GetValueOrDefault("triggerId") is string triggerId)
                slots.TryAdd(triggerId, next);
        }

        var queue = state.TriggerQueue.ToArray();
        foreach (var batch in Enumerable.Range(0, queue.Length)
            .Where(i => queue[i].EnqueuedAtTick < state.Tick && IsImmediateTrigger(queue[i]))
            .GroupBy(i => queue[i].EnqueuedAtTick))
        {
            var slot = slots.GetValueOrDefault(queue[batch.First()].TriggerId);
            if (slot is null || batch.Any(i => queue[i].PlayMoment is not null || queue[i].BeforeDeckSlotId is not null
                || slots.GetValueOrDefault(queue[i].TriggerId) != slot)) continue;
            foreach (var i in batch) queue[i] = queue[i] with { BeforeDeckSlotId = slot };
        }
        return result with { State = state with { TriggerQueue = queue } };
    }

    private static StackItemState[] StackWithOrderedTriggers(MatchState state, IReadOnlyList<TriggerQueueItemState> triggers,
        StackItemState[] inConfirmationOrder)
    {
        var stack = state.StackItems.Where(i => !triggers.Any(t => t.PermanentPlayStackItemId == i.StackItemId)).ToList();
        // 337.1.b：后打出的牌若没有伴随技能，它自己的技能仍在链上。早一张的整组必须插在它下面。
        var before = new Dictionary<string, string>(StringComparer.Ordinal);
        if (stack.Any(item => item.SourceConfirmed))
        {
            var history = state.CardPlays.Resolved;
            foreach (var batch in triggers.GroupBy(t => (t.EnqueuedAtTick, t.BeforeDeckSlotId, t.PlayMoment, Instruction: TriggerInstructionOrder(t))))
            {
                if (batch.Key.EnqueuedAtTick is not { } tick || PermanentPlayPositions(state, batch.ToArray(), tick) is not { } positions)
                    continue;
                foreach (var (triggerId, index) in positions)
                {
                    var later = history.Skip(index + 1).FirstOrDefault(play => (play.Types & 3) != 0 && stack.Any(item =>
                        item.SourceConfirmed && item.StackItemId == play.PlayId));
                    if (later is not null) before[triggerId] = later.PlayId;
                }
            }
        }
        // 337.1.b：从最后确认的技能往前放。前面的技能不能越过已经排在它后面的技能。
        var position = stack.Count;
        for (var i = triggers.Count - 1; i >= 0; i--)
        {
            var slot = triggers[i].BeforeDeckSlotId ?? before.GetValueOrDefault(triggers[i].TriggerId);
            // 本次打出没有技能留在链上时，仍须先于下一张牌的技能确认。
            if (triggers[i].PlayMoment is { } moment)
                slot = state.CardPlays.Resolved.SkipWhile(p => p.PlayId != moment.PlayId)
                    .Skip(moment.Phase == PermanentPlayPhase.Cleanup ? 1 : 0)
                    .FirstOrDefault(p => stack.Any(s => s.SourceConfirmed && s.StackItemId == p.PlayId))?.PlayId;
            if (slot is not null) position = Math.Min(position, stack.FindIndex(s => s.StackItemId == slot));
            stack.Insert(position, inConfirmationOrder[i]);
        }
        return stack.ToArray();
    }

    private static ResolutionResult PublishPendingTriggers(ResolutionResult result)
    {
        // 自动步骤也可能回收。普通命令在衍生物消失前已取走来源，这里只消费尚未处理的事件。
        result = QueueRecycledCardBoons(result);
        var state = result.State;
        if (!result.Accepted || state.Status != MatchStatuses.InProgress
            || state.PendingPayment is not null || state.PendingHandChoice is not null
            || state.PendingCardChoice is not null) return result;

        // The chain slot owns the continuation until it is the first unconfirmed item, including between repeated plays.
        if (state.PendingEffectPlay is { Parent.DeckPlaySequence: { ParentCompleted: true } sequence } play)
        {
            var slot = state.StackItems.FirstOrDefault(s => s.DeckPlayPendingCard is { } card
                && card.ParentStackItemId == play.Parent.StackItemId && card.OrderIndex == sequence.PlayIndex);
            if (slot is not null && (HasTriggerBeforeDeckSlot(state)
                || state.StackItems.TakeWhile(s => s.StackItemId != slot.StackItemId).Any(NeedsTriggerConfirmation)))
            {
                state = state with { PendingEffectPlay = null, StackItems = state.StackItems.Select(s =>
                    s.StackItemId == slot.StackItemId ? s with { DeckPlayConfirmationParent = play.Parent } : s).ToArray() };
                result = result with { State = state };
            }
        }
        if (state.PendingEffectPlay is not null || HasObservedConfirmationBeforeTriggers(state)) return result;

        var pending = state.TriggerQueue.Where(IsImmediateTrigger).ToArray();
        if (pending.Length == 0) return result;

        // CN 340.2.a / 346.1: a trigger-opened chain keeps the existing focus,
        // including when resolution pauses for a choice or a response is added.
        if (state.DuelChainFocus is null && state.StackItems.Count == 0
            && state.SpellDuelState.IsActive && state.FocusPlayerId is { } focus)
            state = state with { DuelChainFocus = new(focus, state.PassedFocusPlayerIds.ToArray()) };

        var events = result.Events.ToList();
        var unconfirmableCompanion = OnlyUnconfirmableTemperedCompanion(state, pending);
        // CN 383.3.d.1: the order between controllers is fixed. Only a choice within a block needs a prompt.
        var chronological = pending.Length == 1 || AreDistinctCommandTriggers(pending) || unconfirmableCompanion;
        var blocks = chronological ? null : BuildApnapTriggerControllerBlocks(state with { TriggerQueue = pending });
        if (blocks is null || blocks.Count == pending.Length)
        {
            var admitted = pending.OrderBy(t => t.EnqueuedAtTick).ThenBy(TriggerInstructionOrder).ToArray();
            if (blocks is not null)
            {
                var byId = pending.ToDictionary(t => t.TriggerId);
                admitted = blocks.Select(b => byId[b.TriggerIds[0]]).ToArray();
            }
            var items = admitted.Select(t => BuildStackItemForOrderedTrigger(state, t)).ToArray();
            var stack = StackWithOrderedTriggers(state, admitted, items);
            var item = stack[^1];
            state = state with {
                TriggerQueue = state.TriggerQueue.Where(t => !IsImmediateTrigger(t)).ToArray(),
                StackItems = stack,
                PriorityPlayerId = item.ControllerId, ActivePlayerId = item.ControllerId,
                FocusPlayerId = null, PassedPriorityPlayerIds = [],
                TimingState = state.SpellDuelState.IsActive ? TimingStates.SpellDuelClosed : TimingStates.NeutralClosed
            };
            events.Add(new GameEvent("TRIGGERS_MOVED_TO_STACK", "触发能力按确定顺序自动加入结算链",
                new Dictionary<string, object?> {
                    ["orderedTriggerIds"] = admitted.Reverse().Select(t => t.TriggerId).ToArray(),
                    ["confirmationTriggerIds"] = admitted.Select(t => t.TriggerId).ToArray(),
                    ["stackItemIds"] = items.Select(i => i.StackItemId).ToArray(), ["topStackItemId"] = item.StackItemId,
                    ["nextPriorityPlayerId"] = item.ControllerId, ["orderingPolicy"] = pending.Length == 1
                        ? "SINGLE_TRIGGER_AUTO_STACK" : unconfirmableCompanion
                            ? "OPTIONAL_COMPANION_WITHOUT_TARGET_AUTO_STACK"
                            : chronological ? "DISTINCT_COMMAND_TRIGGERS_CHRONOLOGICAL_AUTO_STACK"
                            : "FIXED_CONTROLLER_ORDER_AUTO_STACK"
                }));
        }
        else
        {
            state = state with { PriorityPlayerId = null, FocusPlayerId = null,
                PassedPriorityPlayerIds = [],
                TimingState = state.SpellDuelState.IsActive ? TimingStates.SpellDuelClosed : TimingStates.NeutralClosed };
        }
        return result with { State = state, Events = events,
            Snapshots = ResolutionResult.BuildSnapshots(state), Prompts = BuildCorePrompts(state) };
    }

    internal static bool IsChainUnfinished(MatchState state)
        => state.StackItems.Count > 0 || state.TriggerQueue.Any(IsImmediateTrigger)
            || state.PendingHandChoice is not null || state.PendingCardChoice is not null
            || state.PendingPayment is not null || state.PendingEffectPlay is not null
            || state.PendingRuleChoice is not null || HasObservedConfirmationBeforeTriggers(state);

    private static ResolutionResult ResumeDuelChainFocus(ResolutionResult result)
    {
        var state = result.State;
        if (!result.Accepted || state.DuelChainFocus is not { } continuation) return result;
        if (state.Status != MatchStatuses.InProgress || result.Events.Any(e => e.Kind is "SPELL_DUEL_CLOSED" or "BATTLE_CLOSED"))
            state = state with { DuelChainFocus = null };
        else
        {
            var resolving = IsChainUnfinished(state);
            state = state with {
                TimingState = resolving ? TimingStates.SpellDuelClosed : TimingStates.SpellDuelOpen,
                ActivePlayerId = resolving ? state.ActivePlayerId : continuation.FocusPlayerId,
                FocusPlayerId = resolving ? null : continuation.FocusPlayerId,
                PassedFocusPlayerIds = continuation.PassedFocusPlayerIds,
                PriorityPlayerId = resolving ? state.PriorityPlayerId : null,
                PassedPriorityPlayerIds = resolving ? state.PassedPriorityPlayerIds : [],
                DuelChainFocus = resolving ? continuation : null
            };
        }
        return result with { State = state, Snapshots = ResolutionResult.BuildSnapshots(state), Prompts = BuildCorePrompts(state) };
    }
}
