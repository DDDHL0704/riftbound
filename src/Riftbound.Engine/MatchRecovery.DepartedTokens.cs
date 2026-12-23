namespace Riftbound.Engine;

public static partial class MatchRecoveryValidator
{
    // A skill is independent of its source (CN 355.9.c, 383.2.a.1), so a skill of any kind can wait while the token it
    // came from is gone. An accepted command must have recorded that departure; a missing object alone proves nothing.
    private static IReadOnlySet<string> DepartedTokens(MatchState? state, IReadOnlyList<RecoveredCommand> commands,
        IReadOnlyList<RecoveredEvent> events, bool hasJournal)
    {
        var departed = events.Where(e => e.Event.Kind == "TOKEN_CEASED_TO_EXIST" && commands.Any(c => c.Accepted
                && c.CompletedTick == e.Tick && c.StartedEventSequence < e.Sequence && c.CompletedEventSequence >= e.Sequence))
            .Select(e => TryReadObjectString(e.Event.Payload, "targetObjectId", out var id) ? id : null)
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
        // A choice within a resolution shows the board so far, whose departures are recorded only when the command
        // completes. Until then the state that the command started from still holds those tokens.
        if (state?.PendingRuleChoice is not null) departed.UnionWith(state.CardObjects.Keys);
        if (state is not null && !hasJournal) departed.UnionWith(WaitingTokens(state));
        return departed;
    }

    // What a position kept without its journal (a match to be continued, a finished game of a series) still waits for.
    // Nothing there shows whether one of these tokens left the field first. A printed card never ceases to exist.
    // A damaged save can lack a source altogether: that is reported by the checks of the entry itself.
    private static IReadOnlySet<string> WaitingTokens(MatchState state)
        => state.StackItems.Select(item => item.SourceObjectId).Concat(state.TriggerQueue.Select(trigger => trigger.SourceObjectId))
            .OfType<string>().Where(CoreRuleEngine.IsTokenObjectId).ToHashSet(StringComparer.Ordinal);
}
