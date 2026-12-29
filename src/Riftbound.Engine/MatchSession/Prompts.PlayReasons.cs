using Riftbound.Contracts;

namespace Riftbound.Engine;

internal static partial class ActionPromptBuilder
{
    internal const string UnplayableSourcesKey = "unplayableSources";

    private sealed record UnplayableHandSource(string ObjectId, string Code, string Message);

    private static ActionPromptCandidateDto[] WithUnplayableHandReasons(
        MatchState state, string playerId, IReadOnlyList<string> hand, ActionPromptCandidateDto[] candidates,
        string promptType, string promptReason)
    {
        var playIndex = Array.FindIndex(candidates, candidate => candidate.Action == CommandTypes.PlayCard);
        var play = playIndex < 0 ? null : candidates[playIndex];
        var playable = play?.Sources?.Select(source => source.Id).ToHashSet(StringComparer.Ordinal);
        var blocked = hand.Where(id => playable?.Contains(id) != true).ToArray();
        if (blocked.Length == 0)
            return candidates;

        var reasons = new UnplayableHandSource[blocked.Length];
        var isPlayWindow = play is not null || promptType is PromptTypes.StackPriority or PromptTypes.SpellDuelFocus;
        if (isPlayWindow)
        {
            var sources = CoreRuleEngine.EffectPlaySources(state, playerId).ToHashSet(StringComparer.Ordinal);
            for (var index = 0; index < blocked.Length; index++)
                reasons[index] = ExplainUnavailablePlay(state, playerId, blocked[index], sources, promptType);
        }
        else
        {
            var message = promptType == PromptTypes.Mulligan
                ? "请先完成起手调度。" : "请先完成当前对局步骤。";
            for (var index = 0; index < blocked.Length; index++)
                reasons[index] = new(blocked[index], "TIMING", message);
        }

        var metadata = play?.Metadata is { } existing
            ? new Dictionary<string, object?>(existing)
            : PlayCardMetadataFor([]);
        metadata[UnplayableSourcesKey] = reasons;
        if (play is null)
        {
            // The candidate carries private display text. The action list still defines the window
            // and its ID, including the IDs used by commands already in the journal.
            return [..candidates, new(CommandTypes.PlayCard, LabelFor(CommandTypes.PlayCard), false,
                DisabledReasonFor(CommandTypes.PlayCard, promptReason, false), Sources: [], Metadata: metadata)];
        }

        candidates[playIndex] = play with { Metadata = metadata };
        return candidates;
    }

    private static UnplayableHandSource ExplainUnavailablePlay(
        MatchState state, string playerId, string sourceId, IReadOnlySet<string> sources, string promptType)
    {
        if (!PromptPlaySourceAllowed(state, playerId, sourceId))
            return new(sourceId, "OTHER", "出牌需要服务端已确认的合法来源。");

        var variants = PlayCardPromptVariants(state, playerId, sourceId).ToArray();
        if (variants.Length == 0)
            return new(sourceId, "OTHER", "这张牌暂不支持打出。");

        var inWindow = variants.Where(behavior =>
            CardPermissionKeywordRules.EvaluatePlayTiming(state, playerId, behavior, checkProhibition: false).IsAllowed).ToArray();
        if (inWindow.Length == 0)
        {
            var message = state.PendingEffectPlay is not null ? "当前效果不允许打出这张牌。"
                : promptType == PromptTypes.SpellDuelFocus ? "法术对决中只能打出迅捷或反应牌。"
                : promptType == PromptTypes.StackPriority ? "当前优先行动窗口只能打出反应牌。"
                : "当前时机不能打出这张牌。";
            return new(sourceId, "TIMING", message);
        }

        var permitted = inWindow.Where(behavior => !CardPermissionKeywordRules.IsPlayProhibited(state, playerId, behavior)).ToArray();
        if (permitted.Length == 0)
            return new(sourceId, "PROHIBITED", CardPermissionKeywordRules.PlayProhibitionMessage(state, playerId, inWindow[0]));

        if (!sources.Contains(sourceId))
            return state.PendingEffectPlay is not null
                ? new(sourceId, "TIMING", "当前效果不允许打出这张牌。")
                : new(sourceId, "OTHER", "这张牌当前不在允许打出的来源中。");

        // The source already failed candidate generation. Check the same target predicates
        // without payment so a legal target with an unaffordable fee can be explained.
        var withTargets = permitted.Where(behavior =>
        {
            if (CoreRuleEngine.HasOptionalExperiencePayment(behavior) && behavior.RemovesTargetMightLimitIfExperiencePaid)
                behavior = CoreRuleEngine.OptionalExperienceTargetDefinition(behavior, [$"SPEND_EXPERIENCE:{behavior.OptionalExperienceCost}"]);
            return PromptHasRequiredTargetChoices(state, playerId, behavior, sourceId, checkPayment: false);
        }).ToArray();
        if (withTargets.Length == 0)
            return new(sourceId, "NO_TARGET", "这张牌需要选择目标，但当前没有合法目标。");

        var withDestinations = withTargets.Where(behavior => PromptHasRequiredDestinationChoices(state, playerId, behavior, sourceId)).ToArray();
        if (withDestinations.Length == 0)
            return new(sourceId, "OTHER", "当前没有合法的打出位置。");

        if (withDestinations.All(behavior => !PromptCanPayPlayCosts(state, playerId, behavior, sourceId)
            || !PromptHasRequiredTargetChoices(state, playerId, behavior, sourceId)))
            return new(sourceId, "COST", "当前无法支付打出这张牌所需的费用。");

        return new(sourceId, "OTHER", "当前无法打出这张牌。");
    }
}
