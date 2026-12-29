using Riftbound.Contracts;

namespace Riftbound.Engine;

public static partial class MatchRecoveryValidator
{
    private static void ValidateUnitEventTargetHistory(MatchState state,
        IReadOnlyList<RecoveredCommand> commands, IReadOnlyList<RecoveredEvent> events, List<string> errors)
    {
        var boundary = CurrentGameAcceptedEventBoundary(state, commands, events);
        foreach (var frame in new[] { state, state.PendingRuleChoice?.Origin }.OfType<MatchState>())
        {
            var items = (frame.StackItems ?? []).OfType<StackItemState>().Concat(
                frame.PendingEffectPlay?.Parent is { } parent ? [parent] : []);
            foreach (var item in items.Where(item => (item.UnitEvent is not null || CoreRuleEngine.IsAgilePermanentPlaySkill(item))
                && item.TargetObjectIds is not null))
            {
                var error = item.UnitEvent is null ? "equipment play skill targets differ from original accepted confirmation"
                    : "unit event targets differ from original accepted confirmation";
                if (item.UnitEvent is null && events.Any(record => record.Sequence > boundary && record.Tick <= frame.Tick
                    && record.Event.Kind is "STACK_ITEM_RESOLVED" or "STACK_ITEM_COUNTERED" or "TRIGGER_NOT_CONFIRMED"
                    && TryReadObjectString(record.Event.Payload, "stackItemId", out var retired) && retired == item.StackItemId
                    && commands.Any(command => command.Accepted && command.CompletedTick == record.Tick
                        && command.StartedEventSequence < record.Sequence && command.CompletedEventSequence >= record.Sequence)))
                    errors.Add("equipment play skill was already retired in original accepted history");
                var paying = frame.PendingPayment is { } payment
                    && payment.ResolvingStackItemId == item.StackItemId
                    && payment.PaymentWindow is CoreRuleEngine.TriggerTargetCostWindow or CoreRuleEngine.TriggerCostWindow;
                // CN 158.3: a preselection waits for trigger order. Ward locks it before final confirmation.
                if (item.TargetGenerations is null || item.PermanentPlayTargetsPending && !paying)
                {
                    // An original confirmation locks this skill's targets.
                    // A later snapshot cannot reopen that already accepted choice.
                    if (events.Any(record => record.Sequence > boundary && record.Tick <= frame.Tick
                        && record.Event.Kind is "PAYMENT_WINDOW_OPENED" or "TRIGGER_CONFIRMED"
                        && TryReadObjectString(record.Event.Payload, "stackItemId", out var id) && id == item.StackItemId
                        && TryReadObjectValue(record.Event.Payload, "targetGenerations", out var generations) && generations is not null
                        && commands.Any(command => command.Accepted && command.PlayerId == item.ControllerId
                            && command.CompletedTick == record.Tick && command.StartedEventSequence < record.Sequence
                            && command.CompletedEventSequence >= record.Sequence)))
                        errors.Add(error);
                    continue;
                }
                var kind = paying ? "PAYMENT_WINDOW_OPENED" : "TRIGGER_CONFIRMED";
                var confirmations = events.Where(record => record.Sequence > boundary && record.Tick <= frame.Tick && record.Event.Kind == kind
                    && TryReadObjectString(record.Event.Payload, "stackItemId", out var id) && id == item.StackItemId
                    && TryReadObjectStringList(record.Event.Payload, "targetObjectIds", out var targets)
                        && targets.SequenceEqual(item.TargetObjectIds)
                    && TryReadObjectValue(record.Event.Payload, "targetGenerations", out var generations)
                        && MatchStateHasher.HashValue(generations) == MatchStateHasher.HashValue(item.TargetGenerations))
                    .Take(2).ToArray();
                if (confirmations.Length != 1 || !commands.Any(command => command.Accepted
                    && command.CompletedTick == confirmations[0].Tick
                    && command.StartedEventSequence < confirmations[0].Sequence
                    && command.CompletedEventSequence >= confirmations[0].Sequence
                    && (command.PlayerId == item.ControllerId && (item.UnitEvent is not null || command.CommandType != CommandTypes.OrderTriggers)
                        || !paying && ValidAutomaticPlayConfirmation(
                            item, confirmations[0], command, commands, events, boundary))))
                    errors.Add(error);
            }
        }
    }

    // CN 158.3 / 337.1.b: the player completing the previous instruction need not own the next skill.
    private static bool ValidAutomaticPlayConfirmation(StackItemState item, RecoveredEvent confirmation,
        RecoveredCommand command, IReadOnlyList<RecoveredCommand> commands, IReadOnlyList<RecoveredEvent> events, long boundary)
    {
        // With no runes, the observed play needs no choice. Its original capture is checked by ValidateObservedUnitEventHistory.
        var emptyRuneChoice = item.UnitEvent?.PlayedUnitRunes is not null && item.TargetObjectIds.Count == 0;
        if (!emptyRuneChoice && (item.UnitEvent is not null || item.TargetObjectIds.Count == 0)) return false;
        var queued = events.Where(e => e.Sequence > boundary && e.Sequence <= command.StartedEventSequence
            && e.Event.Kind == "TRIGGER_QUEUED"
            && (emptyRuneChoice ? TryReadObjectString(e.Event.Payload, "triggerId", out var id) && "ordered-" + id == item.StackItemId
                : TryReadObjectString(e.Event.Payload, "stackItemId", out var stack) && stack == item.StackItemId)
            && UnitEventQueuedSourceMatches(e.Event.Payload, item.SourceObjectId)
            && TryReadObjectString(e.Event.Payload, "controllerId", out var player) && player == item.ControllerId).Take(2).ToArray();
        if (queued.Length != 1) return false;
        if (!emptyRuneChoice && !commands.Any(play => play.Accepted && play.CommandType == CommandTypes.PlayCard
            && play.PlayerId == item.ControllerId && play.CompletedTick == queued[0].Tick
            && play.StartedEventSequence < queued[0].Sequence && play.CompletedEventSequence >= queued[0].Sequence
            && (play.RawCommand ?? play.TypedCommand?.Value) is { } input
            && TryReadObjectString(input, "sourceObjectId", out var source) && source?.Trim() == item.SourceObjectId
            && TryReadObjectString(input, "cardNo", out var card) && card?.Trim() == item.CardNo
            && TryReadObjectStringList(input, "targetObjectIds", out var targets)
            && targets.Select(id => id.Trim()).SequenceEqual(item.TargetObjectIds))) return false;

        var earlier = events.Where(e => e.Sequence > boundary && e.Sequence < confirmation.Sequence).ToArray();
        if (CompletedOtherOwnersReplay(item, queued[0], earlier, commands, command)) return true;
        if (command.CommandType is not (CommandTypes.OrderTriggers or CommandTypes.ChooseCards)) return false;
        var admission = earlier.LastOrDefault(e => e.Sequence > queued[0].Sequence && e.Event.Kind == "TRIGGERS_MOVED_TO_STACK");
        if (admission is null || !TryReadObjectStringList(admission.Event.Payload, "orderedTriggerIds", out var order)
            || !TryReadObjectStringList(admission.Event.Payload, "stackItemIds", out var stackIds)
            || stackIds.Count != order.Count || !ValidPlayTriggerOrder(earlier, commands, admission, order)) return false;
        if (command.CommandType == CommandTypes.OrderTriggers)
            return admission.Tick == command.CompletedTick && admission.Sequence > command.StartedEventSequence;

        // A cost choice for an earlier skill can unblock the same automatic confirmation.
        return earlier.Any(e => e.Sequence > command.StartedEventSequence && e.Tick == command.CompletedTick
            && e.Event.Kind is "TRIGGER_CONFIRMED" or "TRIGGER_PAYMENT_DECLINED"
            && TryReadObjectString(e.Event.Payload, "stackItemId", out var prior)
            && stackIds.TakeWhile(id => id != item.StackItemId).Contains(prior) && stackIds.Contains(item.StackItemId)
            && TryReadObjectString(e.Event.Payload, "playerId", out var player) && player == command.PlayerId
            && TryReadObjectString(e.Event.Payload, "sourceObjectId", out var source) && source is not null
            && HasAcceptedBattlefieldChoice(commands, e, command.PlayerId, "TRIGGER-COST:" + prior,
                CoreRuleEngine.TriggerCostWindow, e.Event.Kind == "TRIGGER_PAYMENT_DECLINED" ? Array.Empty<string>() : [source]));
    }

    // CN 354.3: both slots belong to the same completed effect, even when their owners differ.
    private static bool CompletedOtherOwnersReplay(StackItemState item, RecoveredEvent queued, IReadOnlyList<RecoveredEvent> earlier,
        IReadOnlyList<RecoveredCommand> commands, RecoveredCommand completion)
    {
        var command = completion;
        while (command.CommandType == CommandTypes.PayCost)
        {
            // Replacement answers resume the original play. Rewind votes can leave gaps in the event sequence.
            if ((command.RawCommand ?? command.TypedCommand?.Value) is not { } answer
                || !TryReadObjectString(answer, "paymentWindow", out var payment) || payment != CoreRuleEngine.RuleChoiceWindow
                || !TryReadObjectString(answer, "paymentId", out var id)
                || commands.LastOrDefault(c => c.Accepted && c.CompletedEventSequence <= command.StartedEventSequence
                    && c.CompletedEventSequence < command.CompletedEventSequence) is not { } previous
                || !earlier.Any(e => e.Sequence == previous.CompletedEventSequence && e.Event.Kind == "RULE_CHOICE_REQUESTED"
                    && TryReadObjectString(e.Event.Payload, "choiceId", out var choice) && choice == id
                    && TryReadObjectString(e.Event.Payload, "playerId", out var player) && player == command.PlayerId)) return false;
            command = previous;
        }
        if (command.CommandType is not (CommandTypes.PlayCard or CommandTypes.ChooseCards or CommandTypes.RefusePlayPayment)
            || (command.RawCommand ?? command.TypedCommand?.Value) is not { } input) return false;
        var firstSource = item.UnitEvent?.PlayedUnitRunes?.Unit.ObjectId ?? item.SourceObjectId;
        var first = earlier.LastOrDefault(e => e.Sequence < queued.Sequence && e.Event.Kind == "STACK_ITEM_PENDING"
            && TryReadObjectString(e.Event.Payload, "sourceObjectId", out var source) && source == firstSource
            && TryReadObjectString(e.Event.Payload, "controllerId", out var actor) && actor == item.ControllerId);
        if (first is null || !TryReadObjectString(first.Event.Payload, "parentStackItemId", out var parent)
            || !TryReadObjectInt(first.Event.Payload, "orderIndex", out var index)) return false;
        var kind = command.CommandType == CommandTypes.PlayCard ? "CARD_PLAYED" : "EFFECT_PLAY_RETURNED";
        var completed = earlier.FirstOrDefault(e => e.Sequence > completion.StartedEventSequence && e.Event.Kind == kind
            && TryReadObjectString(e.Event.Payload, "playerId", out var actor) && actor == command.PlayerId);
        if (completed is null || !TryReadObjectString(completed.Event.Payload, "sourceObjectId", out var target)) return false;
        return earlier.Any(e => e.Sequence > first.Sequence && e.Sequence < queued.Sequence && e.Event.Kind == "STACK_ITEM_PENDING"
            && TryReadObjectString(e.Event.Payload, "parentStackItemId", out var stack) && stack == parent
            && TryReadObjectInt(e.Event.Payload, "orderIndex", out var later) && later > index
            && TryReadObjectString(e.Event.Payload, "controllerId", out var owner) && owner == command.PlayerId
            && TryReadObjectString(e.Event.Payload, "sourceObjectId", out var card) && card == target
            && (command.CommandType == CommandTypes.ChooseCards
                ? TryReadObjectString(input, "choiceWindow", out var window) && window == "EFFECT_PLAY"
                    && TryReadObjectString(input, "choiceId", out var choice) && choice == $"DECK-PLAY-EFFECT-{parent}-{later}"
                    && TryReadObjectStringList(input, "chosenObjectIds", out var chosen) && chosen.Count == 0
                : TryReadObjectString(input, "sourceObjectId", out var source) && source == target));
    }

    private static bool ValidPlayTriggerOrder(IReadOnlyList<RecoveredEvent> earlier,
        IReadOnlyList<RecoveredCommand> commands, RecoveredEvent admission, IReadOnlyList<string> order)
    {
        var sorted = earlier.LastOrDefault(e => e.Tick == admission.Tick && e.Sequence < admission.Sequence
            && e.Event.Kind == "TRIGGERS_ORDERED");
        if (sorted is null || !TryReadObjectString(sorted.Event.Payload, "orderingPlayerId", out var player)
            || !TryReadObjectStringList(sorted.Event.Payload, "orderedTriggerIds", out var ids) || !ids.SequenceEqual(order)
            || !TryReadObjectStringList(sorted.Event.Payload, "previousTriggerIds", out var pending)
            || pending.Count != order.Count || order.Distinct().Count() != order.Count || !pending.ToHashSet().SetEquals(order)
            || !TryReadObjectList(sorted.Event.Payload, "legalResolutionControllerBlockOrder", out var blocks)
            || !commands.Any(c => c.Accepted && c.CommandType == CommandTypes.OrderTriggers && c.PlayerId == player
                && c.CompletedTick == sorted.Tick && c.StartedEventSequence < sorted.Sequence && c.CompletedEventSequence >= admission.Sequence
                && (c.RawCommand ?? c.TypedCommand?.Value) is { } input
                && (TryReadObjectStringList(input, "orderedTriggerIds", out var submitted)
                    || TryReadObjectStringList(input, "triggerIds", out submitted))
                && submitted.Select(id => id.Trim()).SequenceEqual(order))) return false;
        var offset = 0;
        var chose = false;
        foreach (var block in blocks)
        {
            if (!TryReadObjectString(block, "controllerId", out var controller)
                || !TryReadObjectStringList(block, "triggerIds", out var group)) return false;
            var slice = order.Skip(offset).Take(group.Count);
            if (controller == player)
            {
                if (!group.ToHashSet(StringComparer.Ordinal).SetEquals(slice)) return false;
                chose |= group.Count > 1;
            }
            else if (!group.SequenceEqual(slice)) return false;
            offset += group.Count;
        }
        return chose && offset == order.Count;
    }

    private static void ValidateUnitEventPlayTargetHistory(MatchState state,
        IReadOnlyList<RecoveredCommand> commands, IReadOnlyList<RecoveredEvent> events, List<string> errors)
    {
        var boundary = CurrentGameAcceptedEventBoundary(state, commands, events);
        var confirmations = events.Where(record => record.Sequence > boundary
            && record.Event.Kind == "TRIGGER_CONFIRMED"
            && TryReadObjectString(record.Event.Payload, "unitEventTargetsHash", out _)).ToArray();
        foreach (var frame in new MatchState?[] { state, state.PendingRuleChoice?.Origin })
        {
            if (frame is null) continue;
            var items = frame.PendingEffectPlay?.Parent is { } parent ? frame.StackItems.Append(parent) : frame.StackItems;
            foreach (var item in items.Where(CoreRuleEngine.RequiresUnitEventTargetHistory))
            {
                var originals = confirmations.Where(record => TryReadObjectString(record.Event.Payload,
                    "stackItemId", out var stack) && stack == item.StackItemId).ToArray();
                if (item.TargetGenerations is null)
                {
                    if (originals.Length != 0) errors.Add("unit event public target confirmation was rewound");
                    continue;
                }
                if (originals.Length != 1
                    || !TryReadObjectString(originals[0].Event.Payload, "unitEventTargetsHash", out var hash)
                    || hash != CoreRuleEngine.UnitEventPlayTargetsHash(item)
                    || !HasAcceptedBattlefieldChoice(commands, originals[0], item.ControllerId,
                        "UNIT-EVENT:" + item.StackItemId, "TRIGGER_CONFIRMATION", item.TargetObjectIds))
                    errors.Add("unit event public targets differ from their original accepted confirmation");
            }
        }
    }
}
