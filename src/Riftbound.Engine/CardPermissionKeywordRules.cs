namespace Riftbound.Engine;

public static class CardPermissionKeywordNames
{
    public const string None = "NONE";
    public const string OrdinaryTurn = "ORDINARY_TURN";
    public const string Swift = "迅捷";
    public const string Reaction = "反应";
    public const string Haste = "急速";
}

public static class HasteOptionalReadyBranchStatuses
{
    public const string NotApplicable = "not-applicable";
    public const string RecognizedDeferred = "recognized-deferred";
    public const string ImplementedRepresentative = "implemented-representative";
}

public static class HasteOptionalCostNames
{
    public const string HasteReady = "HASTE_READY";
}

public sealed record CardPermissionKeywordProfile(
    bool HasSwift,
    bool HasReaction,
    bool HasHaste,
    string HasteOptionalReadyBranchStatus,
    string HasteOptionalReadyBranchReason,
    int HasteReadyManaCost,
    int HasteReadyPowerCost,
    string HasteReadyPowerTrait);

public sealed record CardPlayTimingDecision(
    bool IsAllowed,
    string PermissionKeyword,
    string Reason);

public static class CardPermissionKeywordRules
{
    public const string CardPlayProhibitionPrefix = "CANNOT_PLAY_CARDS_THIS_TURN:";
    public const string CardPlayProhibitionReason = "本回合内不能打出卡牌；已在结算链上的法术和技能仍可结算。";
    public static bool IsPlayProhibited(MatchState state, string player, CardBehaviorDefinition behavior)
        => state.UntilEndOfTurnEffects.Contains(CardPlayProhibitionPrefix + player, StringComparer.Ordinal)
            || IsSpellPlayProhibited(state, player, behavior);
    public static string PlayProhibitionMessage(MatchState state, string player, CardBehaviorDefinition behavior)
        => state.UntilEndOfTurnEffects.Contains(CardPlayProhibitionPrefix + player, StringComparer.Ordinal)
            ? CardPlayProhibitionReason : SpellPlayProhibitionMessage(state, player, behavior);
    public const string SpellPlayProhibitionReason = "本回合内不能打出法术；已在结算链上的法术仍可结算。";
    public static string SpellPlayProhibitionMessage(MatchState state, string player, CardBehaviorDefinition behavior)
        => CoreRuleEngine.IsDeclaredSpellNameProhibited(state, player, behavior)
            ? "战场上的敌方单位禁止打出此名称的法术；已在结算链上的法术仍可结算。" : SpellPlayProhibitionReason;
    public static bool IsSpellPlayProhibited(MatchState state, string player, CardBehaviorDefinition behavior)
        => !behavior.PlaysSourceToBaseAsUnit && !behavior.PlaysSourceToBaseAsEquipment
            && (state.UntilEndOfTurnEffects.Contains(SpellPlayProhibitionPrefix + player, StringComparer.Ordinal)
                || CoreRuleEngine.IsDeclaredSpellNameProhibited(state, player, behavior));
    public const string SpellPlayProhibitionPrefix = "CANNOT_PLAY_SPELLS_THIS_TURN:";
    public static CardPermissionKeywordProfile BuildProfile(CardBehaviorDefinition behavior)
    {
        ArgumentNullException.ThrowIfNull(behavior);

        var hasHaste = HasSourceKeyword(behavior, CardPermissionKeywordNames.Haste);
        var hasImplementedHasteReadyBranch = hasHaste
            && (behavior.HasteReadyManaCost > 0 || behavior.HasteReadyPowerCost > 0);
        var hasteReadyPowerTrait = hasImplementedHasteReadyBranch
            ? RuneTrait.Normalize(behavior.HasteReadyPowerTrait)
            : string.Empty;

        return new CardPermissionKeywordProfile(
            behavior.CanPlayDuringSpellDuel,
            behavior.CanPlayDuringPriority || HasSourceKeyword(behavior, CardPermissionKeywordNames.Reaction),
            hasHaste,
            hasHaste
                ? hasImplementedHasteReadyBranch
                    ? HasteOptionalReadyBranchStatuses.ImplementedRepresentative
                    : HasteOptionalReadyBranchStatuses.RecognizedDeferred
                : HasteOptionalReadyBranchStatuses.NotApplicable,
            hasHaste
                ? hasImplementedHasteReadyBranch
                    ? "P4.13/P4.18/P4.20/P4.25/P4.26/P4.27/P4.30/P4.31/P4.32/P4.33/P4.34/P4.35/P4.36/P4.37/P4.38/P4.39/P4.40/P4.41/P4.42/P4.43/P4.44/P4.45/P4.46/P4.47/P4.48/P4.49/P4.50/P4.51/P4.52/P4.53/P4.54/P4.55/P4.56/P4.57 implement representative HASTE_READY optional costs through the current mana + power resource model and keep remaining Haste cards deferred."
                    : "P4.2 recognizes Haste in source unit tags and keeps the verified no-optional entry path; the extra-pay ready-entry branch is deferred until colored resource and ready-entry cost modeling."
                : "Card does not expose the Haste keyword through the P2 source unit tag path.",
            hasImplementedHasteReadyBranch ? behavior.HasteReadyManaCost : 0,
            hasImplementedHasteReadyBranch ? behavior.HasteReadyPowerCost : 0,
            hasteReadyPowerTrait);
    }

    public static CardPlayTimingDecision EvaluatePlayTiming(
        MatchState state,
        string playerId,
        CardBehaviorDefinition behavior)
        => EvaluatePlayTiming(state, playerId, behavior, checkProhibition: true);

    internal static CardPlayTimingDecision EvaluatePlayTiming(
        MatchState state, string playerId, CardBehaviorDefinition behavior, bool checkProhibition)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(behavior);

        if (!CoreRuleEngine.PrintedPlayTurnAllowed(state, playerId, behavior))
            return Rejected($"此单位在你的前 {behavior.SourceStaticLimits!.UnplayableThroughControllerTurn} 个回合中无法打出。");

        // CN 054.1: prohibitions also override permissions granted by effects.
        if (checkProhibition && IsPlayProhibited(state, playerId, behavior))
            return Rejected(PlayProhibitionMessage(state, playerId, behavior));

        if (state.PendingEffectPlay is { } pending)
            return new(CoreRuleEngine.EffectPlayAllowsBehavior(state, playerId, behavior), "EFFECT_PLAY", "由正在结算的效果许可再次打出。");

        // CN 312.2.c, 317 and 383: confirmed abilities open response windows during beginning and ending steps.
        if (state.Phase is MatchPhases.Main or MatchPhases.TurnStart or MatchPhases.TurnEnd
            && CanPlayReactionInPriorityWindow(state, playerId, behavior))
            return new(true, CardPermissionKeywordNames.Reaction, "Reaction during an authoritative priority window.");

        if (state.Phase != MatchPhases.Main
            && !(CoreRuleEngine.IsBattlefieldTaskPhase(state) && state.TimingState == TimingStates.SpellDuelOpen))
        {
            return Rejected("PLAY_CARD is not allowed outside MAIN phase.");
        }

        if (IsTurnPlayerOrdinaryOpenMainPhase(state, playerId))
        {
            return new CardPlayTimingDecision(
                true,
                CardPermissionKeywordNames.OrdinaryTurn,
                "Turn player may play cards in the ordinary open main phase.");
        }

        if (CanPlayReactionInPriorityWindow(state, playerId, behavior))
        {
            return new CardPlayTimingDecision(
                true,
                CardPermissionKeywordNames.Reaction,
                "Reaction card may be played by the priority player in a response window.");
        }

        if (CanPlaySwiftInSpellDuelFocusWindow(state, playerId, behavior))
        {
            return new CardPlayTimingDecision(
                true,
                HasReactionPermission(state, playerId, behavior) ? CardPermissionKeywordNames.Reaction : CardPermissionKeywordNames.Swift,
                "Swift or Reaction card may be played by the focus player during an open spell duel.");
        }

        return Rejected("PLAY_CARD is not allowed in the current timing window.");
    }

    public static bool HasSourceKeyword(CardBehaviorDefinition behavior, string keyword)
    {
        ArgumentNullException.ThrowIfNull(behavior);
        if (string.IsNullOrWhiteSpace(keyword))
        {
            return false;
        }

        var trimmedKeyword = keyword.AsSpan().Trim();
        return ContainsSourceTag(behavior.SourceUnitTags, trimmedKeyword)
            || ContainsSourceTag(behavior.SourceEquipmentTags, trimmedKeyword);
    }

    public static bool TryBuildHasteReadyOptionalCost(
        IReadOnlyList<string> normalizedOptionalCosts,
        CardBehaviorDefinition behavior,
        out int extraManaCost,
        out int extraPowerCost)
    {
        return TryBuildHasteReadyOptionalCost(
            normalizedOptionalCosts,
            behavior,
            out extraManaCost,
            out extraPowerCost,
            out _);
    }

    public static bool TryBuildHasteReadyOptionalCost(
        IReadOnlyList<string> normalizedOptionalCosts,
        CardBehaviorDefinition behavior,
        out int extraManaCost,
        out int extraPowerCost,
        out string extraPowerTrait)
    {
        ArgumentNullException.ThrowIfNull(normalizedOptionalCosts);
        ArgumentNullException.ThrowIfNull(behavior);

        extraManaCost = 0;
        extraPowerCost = 0;
        extraPowerTrait = string.Empty;
        if (normalizedOptionalCosts.Count == 1
            && HasteReadyCostChoices(behavior).TryGetValue(normalizedOptionalCosts[0], out var selectedTrait))
        {
            extraManaCost = behavior.HasteReadyManaCost;
            extraPowerCost = behavior.HasteReadyPowerCost;
            extraPowerTrait = selectedTrait;
            return true;
        }

        return false;
    }

    internal static IReadOnlyDictionary<string, string> HasteReadyCostChoices(CardBehaviorDefinition behavior)
    {
        if (!HasSourceKeyword(behavior, CardPermissionKeywordNames.Haste)
            || behavior.HasteReadyManaCost <= 0 && behavior.HasteReadyPowerCost <= 0)
            return new Dictionary<string, string>();
        return behavior.GrantedHastePowerTraits is { Count: > 1 } traits
            ? traits.ToDictionary(trait => HasteOptionalCostNames.HasteReady + ":" + trait, trait => trait, StringComparer.Ordinal)
            : new Dictionary<string, string> { [HasteOptionalCostNames.HasteReady] = RuneTrait.Normalize(behavior.HasteReadyPowerTrait) };
    }

    internal static bool IsHasteReadyCostChoice(string choice)
        => choice == HasteOptionalCostNames.HasteReady
            || new[] { RuneTrait.Red, RuneTrait.Green, RuneTrait.Blue, RuneTrait.Yellow, RuneTrait.Orange, RuneTrait.Purple }
                .Any(trait => choice == HasteOptionalCostNames.HasteReady + ":" + trait);

    public static bool IsHasteReadyOptionalCostPaid(
        CardBehaviorDefinition behavior,
        IReadOnlyList<string> optionalCosts)
    {
        return TryBuildHasteReadyOptionalCost(
            optionalCosts.Where(IsHasteReadyCostChoice).ToArray(),
            behavior,
            out _,
            out _);
    }

    private static bool IsTurnPlayerOrdinaryOpenMainPhase(MatchState state, string playerId)
    {
        return string.Equals(state.TimingState, TimingStates.NeutralOpen, StringComparison.Ordinal)
            && state.StackItems.Count == 0
            && string.Equals(state.TurnPlayerId, playerId, StringComparison.Ordinal);
    }

    private static bool CanPlayReactionInPriorityWindow(
        MatchState state,
        string playerId,
        CardBehaviorDefinition behavior)
    {
        return HasReactionPermission(state, playerId, behavior)
            && (state.StackItems.Count > 0
                || (state.BattleState.IsActive
                    && string.Equals(state.TimingState, TimingStates.NeutralClosed, StringComparison.Ordinal)))
            && !string.IsNullOrWhiteSpace(state.PriorityPlayerId)
            && string.Equals(state.PriorityPlayerId, playerId, StringComparison.Ordinal);
    }

    private static bool CanPlaySwiftInSpellDuelFocusWindow(
        MatchState state,
        string playerId,
        CardBehaviorDefinition behavior)
    {
        return (behavior.CanPlayDuringSpellDuel || HasReactionPermission(state, playerId, behavior))
            && state.StackItems.Count == 0
            && string.Equals(state.TimingState, TimingStates.SpellDuelOpen, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(state.FocusPlayerId)
            && string.Equals(state.FocusPlayerId, playerId, StringComparison.Ordinal);
    }

    internal static bool HasReactionPermission(MatchState state, string playerId, CardBehaviorDefinition behavior)
        => behavior.CanPlayDuringPriority || HasSourceKeyword(behavior, CardPermissionKeywordNames.Reaction)
            || HasSpellDuelReactionGrant(state, playerId, behavior);

    private static bool HasSpellDuelReactionGrant(MatchState state, string playerId, CardBehaviorDefinition behavior)
    {
        // CN 344.1: the source must be at the active showdown's battlefield.
        if (behavior.PlaysSourceToBaseAsUnit || behavior.PlaysSourceToBaseAsEquipment
            || state.SpellDuelState is not { IsActive: true, BattlefieldObjectId: { } field }) return false;
        return state.CardObjects.Values.Any(unit => unit.ControllerId == playerId
            && BattlefieldLocalRules.AtUnit(state, unit.ObjectId)?.ObjectId == field
            && AttachedRuleTextRules.Instances(state, unit).Any(instance =>
                CardStaticAbilitySpecRules.TryGetStaticAbility(instance.CardNo,
                    ability => ability.Kind == Riftbound.Contracts.StaticAbilityKinds.UnitInSpellDuelFriendlySpellsReaction, out _)));
    }

    private static CardPlayTimingDecision Rejected(string reason)
    {
        return new CardPlayTimingDecision(false, CardPermissionKeywordNames.None, reason);
    }

    private static bool ContainsSourceTag(ReadOnlySpan<char> tags, ReadOnlySpan<char> keyword)
    {
        foreach (var part in tags.Split('|'))
        {
            if (tags[part].Trim().SequenceEqual(keyword))
            {
                return true;
            }
        }

        return false;
    }
}
