namespace Riftbound.Engine;

/// <summary>An unfinished match taken up again, in another room and often by a later version of the rules.</summary>
public static class ResumedMatchState
{
    /// <summary>The saved position as the running version has it in this room, or null if it cannot go on from there.</summary>
    public static MatchState? In(string roomId, MatchState saved)
    {
        if (MatchRecoveryValidator.ValidateStackForProjection(saved).Any()) return null;
        var state = Renew(saved);
        if (saved.PendingRuleChoice is not { } pending) return state;
        return CoreRuleEngine.AskRuleChoiceAgain(pending, saved.Tick, Renew) is { } choice ? CoreRuleEngine.ResumeBeside(state, choice) : null;

        MatchState Renew(MatchState old) => old with
        {
            RoomId = roomId,
            RuleInputs = RuleInputIdentity.Current,
            // A finished battle is checked against the events it came from, and this room starts a record of its own.
            BattleResolutions = [],
            LastCompletedSeriesGame = old.LastCompletedSeriesGame is { State: { } finished } completed
                ? completed with { State = finished with { RoomId = roomId, RuleInputs = RuleInputIdentity.Current } }
                : old.LastCompletedSeriesGame
        };
    }
}
