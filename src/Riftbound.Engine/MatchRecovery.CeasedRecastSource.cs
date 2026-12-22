namespace Riftbound.Engine;

// A copied unit can cease to exist while the replay skill it triggered still waits on the chain, or while the spell
// that skill played still has to be recycled: another skill recycled the copy as its cost, or a response removed it.
public static partial class MatchRecoveryValidator
{
    private static string? CeasedRecastSource(MatchState state, string? stackItemId)
        => (state.PendingEffectPlay?.Parent is { } parent ? state.StackItems.Append(parent) : state.StackItems)
            .FirstOrDefault(item => item.StackItemId == stackItemId) is { RecastContext: { } context } skill
            && !state.CardObjects.ContainsKey(skill.SourceObjectId)
            && CoreRuleEngine.ValidRecastContext(context, skill.EffectKind, skill.CardNo) ? skill.SourceObjectId : null;

    // Only the recorded removal of a token explains a missing source.
    private static void ValidateCeasedRecastSources(MatchState state, IReadOnlyList<RecoveredEvent> events, List<string> errors)
    {
        var items = state.PendingEffectPlay?.Parent is { } parent ? state.StackItems.Append(parent) : state.StackItems;
        foreach (var source in items.SelectMany(item => new[] { item.RecastContext is null ? null : item.SourceObjectId,
                item.AfterPlayRecycle?.SourceObjectId }).OfType<string>().Distinct(StringComparer.Ordinal))
            if (!state.CardObjects.ContainsKey(source) && !events.Any(e => e.Event.Kind == "TOKEN_CEASED_TO_EXIST"
                && TryReadObjectString(e.Event.Payload, "targetObjectId", out var target) && target == source))
                errors.Add("replay skill source is missing without its recorded token cessation");
    }
}
