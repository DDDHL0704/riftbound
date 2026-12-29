namespace Riftbound.Engine;

public static partial class MatchRecoveryValidator
{
    private static void ValidateInstructionCostHistory(MatchState state, IReadOnlyList<RecoveredCommand> commands,
        IReadOnlyList<RecoveredEvent> events, List<string> errors)
    {
        foreach (var item in state.StackItems)
        {
            if (item.EmpowerActivation is not { DestructionCost: { TokenFactoryCardNo: not null } cost } paid) continue;
            // A replacement choice can publish payment later than activation. Its ID still names the original payment.
            var paymentId = PaymentCostRules.BuildPaymentId(paid.AcquiredTick, "ACTIVATE_ABILITY", item.ControllerId, item.SourceObjectId);
            if (!events.Any(e => e.Event.Kind == "COST_PAID"
                && TryReadObjectString(e.Event.Payload, "paymentId", out var payment) && payment == paymentId
                && TryReadObjectString(e.Event.Payload, "sourceObjectId", out var source) && source == item.SourceObjectId
                && TryReadStringList(e.Event.Payload, "destroyedAdditionalCostTargetObjectIds", out var ids)
                && ids is [var id] && id == cost.Unit.ObjectId))
                errors.Add("empower destruction cost differs from original payment");
        }
        var captured = state.StackItems.Select(i => (Id: i.StackItemId, Source: i.SourceObjectId,
                Controller: i.ControllerId, Context: i.UnitEvent, IsStack: true))
            .Concat(state.TriggerQueue.Select(i => (Id: i.TriggerId, Source: i.SourceObjectId,
                Controller: i.ControllerId, Context: i.UnitEvent, IsStack: false)));
        if (state.PendingEffectPlay?.Parent is { } parent)
            captured = captured.Append((parent.StackItemId, parent.SourceObjectId, parent.ControllerId,
                parent.UnitEvent, true));
        foreach (var item in captured)
        {
            var queued = events.Where(e => e.Event.Kind == "TRIGGER_QUEUED"
                && TryReadObjectString(e.Event.Payload, "triggerId", out var id)
                && (item.IsStack ? "ordered-" + id : id) == item.Id).ToArray();
            if (!CoreRuleEngine.RequiresInstructionCostHistory(item.Context)
                && !queued.Any(e => TryReadObjectString(e.Event.Payload, "instructionCostCaptureHash", out _))) continue;
            if (item.Context is not { } context || queued.Length != 1
                || !TryReadObjectString(queued[0].Event.Payload, "instructionCostCaptureHash", out var captureHash)
                || captureHash != CoreRuleEngine.InstructionCostCaptureHash(context, item.Source, item.Controller)
                || queued[0].Tick != context.CapturedTick
                || !commands.Any(c => c.Accepted && c.CompletedTick == queued[0].Tick
                    && c.StartedEventSequence < queued[0].Sequence && queued[0].Sequence <= c.CompletedEventSequence))
                errors.Add("instruction cost skill differs from its original accepted capture");
        }
    }
}
