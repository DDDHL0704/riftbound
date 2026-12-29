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

    // A distribution can retain a vanished bonus source or target as well as the skill source itself.
    private static void ValidateDistributionDepartures(MatchState state, IReadOnlySet<string> departed, List<string> errors)
    {
        bool Missing(string id) => !state.CardObjects.ContainsKey(id) && !departed.Contains(id);
        foreach (var context in state.StackItems.Select(i => i?.DamageDistribution)
            .Concat(state.TriggerQueue.Select(t => t?.DamageDistribution)).OfType<DamageDistributionContext>())
            if (context.InitialBonuses?.Any(b => b?.Source?.ObjectId is { } id
                && b.Kind != CoreRuleEngine.ArmamentSpellSkillDamageBonusKind && Missing(id)) == true)
                errors.Add("distributed damage bonus source lacks an accepted departure");
        foreach (var item in state.StackItems.Where(i => i?.DamageDistribution is not null))
            if (item.DepartedTokenTargets?.Any(t => t?.Target?.ObjectId is { } id && Missing(id)) == true)
                errors.Add("distributed damage target lacks an accepted departure");
    }

    // What a position kept without its journal (a match to be continued, a finished game of a series) still waits for.
    // Nothing there shows whether one of these tokens left the field first. A printed card never ceases to exist.
    // A damaged save can lack a source altogether: that is reported by the checks of the entry itself.
    private static IReadOnlySet<string> WaitingTokens(MatchState state)
    {
        var waiting = state.StackItems.Select(item => item.SourceObjectId).Concat(state.TriggerQueue.Select(trigger => trigger.SourceObjectId))
            .OfType<string>().Where(CoreRuleEngine.IsTokenObjectId).ToHashSet(StringComparer.Ordinal);
        // 186.1、359.3.e：无日志的选择仍保留原目标。只补认本次执行和本回合离场记录都能证明的引用。
        if (state.PendingCardChoice is { ResolvingStackItemId: { } id, ContextObjectIds: { } context }
            && state.StackItems.FirstOrDefault(i => i.StackItemId == id) is { DepartedTokenTargets: { } targets } resolving
            && CoreRuleEngine.ValidDepartedTokenTargets(state, resolving))
            foreach (var target in targets)
                if (context.Contains(target.Target.ObjectId)
                    && state.Departure(target.Target.ObjectId, target.Target.Generation, target.TokenFactoryCardNo)?.DepartedTick == target.DepartedTick)
                    waiting.Add(target.Target.ObjectId);
        return waiting;
    }
}
