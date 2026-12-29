namespace Riftbound.Engine;

/// <summary>An unfinished match taken up again, in another room and often by a later version of the rules.</summary>
public static class ResumedMatchState
{
    /// <summary>The saved position as the running version has it in this room, or null if it cannot go on from there.</summary>
    public static MatchState? In(string roomId, MatchState saved)
    {
        if (MatchRecoveryValidator.ValidateStackForProjection(saved).Any()) return null;
        if (saved.PendingRuleChoice is not { } pending) return Renew(saved);
        if (!CoreRuleEngine.HasRuleChoiceCheckpoint(saved, pending)) return null;
        var origin = Renew(pending.Origin);
        if (MatchRecoveryValidator.ValidateComponentStateAndViews(origin).Count != 0) return null;
        if (CoreRuleEngine.AskRuleChoiceAgain(pending, origin, Renew) is { } choice
            && CoreRuleEngine.ResumeBeside(Renew(saved), choice) is { } continued) return continued;

        // Only a change of rules can invalidate a legitimate answer. Restart the whole instruction, including its payments.
        return pending.Origin.RuleInputs is { } previous && !RuleInputIdentity.IsCurrent(previous) ? origin : null;

        MatchState Renew(MatchState old) => old with
        {
            RoomId = roomId,
            RuleInputs = RuleInputIdentity.Current,
            PendingCardChoice = CoreRuleEngine.RenewDeploymentMoveChoice(old),
            // CN 124: a preselection without generations cannot bind a target, even before a token leaves.
            StackItems = old.StackItems.Select(item => item is
                { PermanentPlayTargetsPending: true, TargetGenerations: null, TargetObjectIds.Count: > 0 }
                ? item with { TargetObjectIds = [], DepartedTokenTargets = null } : item).ToArray(),
            // A finished battle is checked against the events it came from, and this room starts a record of its own.
            BattleResolutions = [],
            LastCompletedSeriesGame = old.LastCompletedSeriesGame is { State: { } finished } completed
                ? completed with { State = finished with { RoomId = roomId, RuleInputs = RuleInputIdentity.Current } }
                : old.LastCompletedSeriesGame
        };
    }
}
