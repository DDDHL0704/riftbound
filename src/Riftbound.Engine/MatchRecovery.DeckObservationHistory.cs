namespace Riftbound.Engine;

public static partial class MatchRecoveryValidator
{
    private static void ValidateObservedDeckPlayHistory(MatchState state, IReadOnlyList<RecoveredCommand> commands,
        IReadOnlyList<RecoveredEvent> events, List<string> errors)
    {
        var pending = (state.ObservedDeckPlays ?? []).Where(c => c?.Instruction?.Parent is not null && c.Card is not null).ToArray();
        var suspended = state.PendingEffectPlay?.Parent.ObservedPlayPermission?.Suspended?.Parent;
        var completed = pending.Where(c => c.Instruction.BeforeReveal is null
                && (suspended?.StackItemId == c.Instruction.Parent.StackItemId
                    || state.StackItems.Any(s => s.DeckPlayConfirmationParent?.StackItemId == c.Instruction.Parent.StackItemId)))
            .GroupBy(c => (c.Instruction.Parent.StackItemId, c.Instruction.PlayerId, c.Instruction.ExecutionIndex, c.CapturedTick))
            .SelectMany(g => CoreRuleEngine.CompletedObservationsBefore(state, g.First()));
        foreach (var context in pending.Concat(completed))
        {
            var expected = CoreRuleEngine.ObservedDeckCaptureHash(context);
            var matches = events.Where(e => e.Event.Kind == "CARD_BANISHED"
                && TryReadObjectString(e.Event.Payload, "observationHash", out var hash) && hash == expected
                && TryReadObjectString(e.Event.Payload, "targetObjectId", out var id) && id == context.Card.ObjectId).ToArray();
            if (matches.Length != 1 || !commands.Any(c => c.Accepted && c.CompletedTick == matches[0].Tick
                && c.StartedEventSequence < matches[0].Sequence && matches[0].Sequence <= c.CompletedEventSequence))
                errors.Add("observed deck play differs from its original accepted observation");
        }
    }
}
