using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    // Public chosen targets of a permanent's play trigger belong to that
    // independent ability (CN 355.5.b), after the permanent enters the field.
    // Private hand/deck decisions and target-dependent effect costs use their
    // separate continuation protocols and are not covered by this primitive.
    internal static bool HasIndependentPermanentTargets(CardBehaviorDefinition behavior)
        => (behavior.PlaysSourceToBaseAsUnit || behavior.PlaysSourceToBaseAsEquipment)
            && (OfficialPrintedTimingRules.HasPlayTrigger(behavior.CardNo) || IsAgileDirectPlayAttachRepresentative(behavior)
                || HasStandbyCountedPlayAbility(behavior) || HasStandbyAttachmentPlayAbility(behavior))
            && (behavior.RequiredTargetCount > 0 || IsAgileDirectPlayAttachRepresentative(behavior)) && !IsDeferredDeckChoice(behavior)
            && behavior.TargetScope is not (CardTargetScopes.OpponentHandCard or CardTargetScopes.FriendlyMainDeckCard);

    // A default unit play is only a fallback when none of its targeted modes can be chosen.
    internal static bool RequiresUnitPlayMode(MatchState state, string player, CardBehaviorDefinition behavior)
        => behavior is { PlaysSourceToBaseAsUnit: true, Mode: "", RequiredTargetCount: 0 }
            && CardBehaviorRegistry.ForCardNo(behavior.CardNo).Any(mode =>
                mode is { PlaysSourceToBaseAsUnit: true, Mode.Length: > 0, RequiredTargetCount: 1 }
                && state.CardObjects.Keys.Any(id => IsLegalChosenCardTarget(state, player, id, 0,
                    [id], PlayCardTargetScopeForBehavior(mode), mode)));

    internal static bool IsAgilePermanentPlaySkill(StackItemState item)
        => item.SourceConfirmed && CardBehaviorRegistry.TryGetByEffectKind(item.EffectKind, out var behavior)
            && behavior.CardNo == item.CardNo && IsAgileDirectPlayAttachRepresentative(behavior);

    // A play ability that pairs two kinds of targets takes them in order: each step names its kind and offers only that.
    internal static IReadOnlyList<(string Label, string[] Choices)>? PermanentPlayTargetSteps(MatchState state, PendingCardChoiceState choice)
    {
        if (state.StackItems.FirstOrDefault(i => i.StackItemId == choice.ResolvingStackItemId)
            is not { PermanentPlayTargetsPending: true } item) return null;
        string[]? labels = PermanentPlayTargetBehavior(item).TargetScope switch
        {
            CardTargetScopes.BattlefieldThenEnemyUnit => ["选择一处战场", "选择该处的敌方单位"],
            CardTargetScopes.FriendlyThenEnemyUnits => ["选择一名友方单位", "选择一名敌方单位"],
            _ => null
        };
        return labels?.Take(choice.MaxCount)
            .Select((label, position) => (label, PermanentPlayTargetChoices(state, item, position))).ToArray();
    }

    private static string[] PermanentPlayTargetChoices(MatchState state, StackItemState item, int? position = null)
    {
        if (!CardBehaviorRegistry.TryGetByEffectKind(item.EffectKind, out _)) return [];
        var behavior = PermanentPlayTargetBehavior(item);
        var maximum = MaxResolvedTargetCount(behavior, item, TargetCountConditionApplies(behavior, item));
        var scope = PlayCardTargetScopeForBehavior(behavior);
        return state.CardObjects.Keys.Where(id => (behavior.PlayTargetsIncludeSource
                || !OfficialPrintedTimingRules.PlayTargetsExcludeSource(item.CardNo) || id != item.SourceObjectId)
            && PermanentPlayHereTargetAllowed(state, item, behavior, id)
            && (!behavior.TargetRequiredTag.Split('|').Contains(CardObjectTags.UnitCard) || !state.CardObjects[id].IsFaceDown)
            && (!behavior.SwapsSourceWithFirstTargetLocation || CanSwapTargetLocations(state, item.SourceObjectId, id))
            && Enumerable.Range(0, maximum).Where(index => position is null || index == position)
                .Any(index => behavior.SelectedBattlefieldEffect is { BattlefieldTargetIndex: 0, PrimaryEnemyTargetIndex: { } enemyIndex }
                    && index == enemyIndex
                    ? BattlefieldLocalRules.AtUnit(state, id) is { } field
                        && IsLegalChosenCardTarget(state, item.ControllerId, id, index, [field.ObjectId, id], scope, behavior)
                    : IsLegalChosenCardTarget(state, item.ControllerId, id, index, [id], scope, behavior)))
            .Order(StringComparer.Ordinal).ToArray();
    }

    private static CardBehaviorDefinition PermanentPlayTargetBehavior(StackItemState item)
    {
        CardBehaviorRegistry.TryGetByEffectKind(item.EffectKind, out var behavior);
        var current = StandbyDefinition(PermanentPlayDefinition(behavior!, IsStackItemBattlefieldDestination(item)), item);
        return HasTargetEffectAdditionalCost(current) && TargetEffectAdditionalCostPaid(current, item.OptionalCosts)
            && !current.PaidPlayTargetsOptional
            ? current with { MinTargetCount = current.RequiredTargetCount } : current;
    }

    private static bool ValidPermanentPlayTargetSelection(MatchState state, StackItemState item, IReadOnlyList<string> selected)
    {
        var behavior = PermanentPlayTargetBehavior(item);
        var candidate = item with { TargetObjectIds = selected };
        return HasValidResolvedTargetCount(behavior, candidate)
            && (behavior.PlayTargetsIncludeSource || !OfficialPrintedTimingRules.PlayTargetsExcludeSource(item.CardNo)
                || !selected.Contains(item.SourceObjectId))
            && PlayCardTargetsExposeKnownCardNumbers(state, selected)
            && HasValidTargetGroup(state, behavior, selected) && HasRequiredAnyTargetTag(state, behavior, selected)
            && selected.All(id => PermanentPlayHereTargetAllowed(state, item, behavior, id))
            && selected.All(id => !behavior.TargetRequiredTag.Split('|').Contains(CardObjectTags.UnitCard)
                || state.CardObjects.TryGetValue(id, out var target) && !target.IsFaceDown)
            && (!behavior.SwapsSourceWithFirstTargetLocation || selected.All(id => CanSwapTargetLocations(state, item.SourceObjectId, id)))
            && selected.Select((id, index) => IsLegalChosenCardTarget(state, item.ControllerId, id, index,
                selected, PlayCardTargetScopeForBehavior(behavior), behavior)).All(legal => legal);
    }

    private static PendingCardChoiceState PermanentPlayTargetChoice(MatchState state, StackItemState item)
    {
        var behavior = PermanentPlayTargetBehavior(item);
        var condition = TargetCountConditionApplies(behavior, item);
        var legal = PermanentPlayTargetChoices(state, item);
        return new("PERMANENT-TARGET:" + item.StackItemId, "TRIGGER_CONFIRMATION", item.ControllerId,
            MinTargetCount(behavior, condition), MaxResolvedTargetCount(behavior, item, condition), legal, legal,
            behavior.KeepPlayAbilityWithNoTargets
                ? "可以选目标或不选。没有目标时仍结算技能的其他指示。"
                : "常驻牌已入场：选择打出技能的目标并确认法盾费用，随后双方可以响应。",
            item.SourceObjectId, item.EffectKind) { ResolvingStackItemId = item.StackItemId };
    }

    private static ResolutionResult PreparePermanentPlayTargets(ResolutionResult result, StackItemState item)
    {
        if (CardBehaviorRegistry.TryGetByCardNo(item.CardNo, out var behavior) && behavior.PlayTriggerBanishesGraveyardCardAsCost
            && item.TriggerCost is null && TriggerCostChoices(result.State, item).Length == 0)
            return PrepareTriggerConfirmation(DiscardUnconfirmedTrigger(result, item));
        var choice = PermanentPlayTargetChoice(result.State, item);
        // A new selection cannot inherit the departed tokens of the old one (CN 186.1).
        var unbound = item with { TargetObjectIds = [], TargetGenerations = null, DepartedTokenTargets = null };
        bool HasSelection(List<string> selected)
            => selected.Count == choice.RequiredCount
                ? ValidPermanentPlayTargetSelection(result.State, item, selected)
                : choice.LegalObjectIds.Where(id => !selected.Contains(id)).Any(id => HasSelection([.. selected, id]));
        if (choice.RequiredCount == 0 && choice.LegalObjectIds.Count == 0
            && PermanentPlayCanConfirmWithoutTargets(item))
        {
            // CN 055 and 355.13: an empty target set leaves the other instructions in play.
            var confirmation = CompleteTriggerTargetConfirmation(result.State, unbound, []);
            return PrepareTriggerConfirmation(confirmation with { Events = result.Events.Concat(confirmation.Events).ToArray() });
        }
        if (choice.MaxCount == 0 || choice.LegalObjectIds.Count == 0 || choice.LegalObjectIds.Count < choice.RequiredCount
            || !HasSelection([]))
            return PrepareTriggerConfirmation(DiscardUnconfirmedTrigger(result, item));
        var state = result.State with { PendingCardChoice = choice, PriorityPlayerId = null, ActivePlayerId = item.ControllerId };
        // Only the entire original selection may be auto-confirmed. A new choice starts with no bindings.
        if (item.TargetObjectIds.Count > 0)
            state = state with { StackItems = state.StackItems.Select(i => i.StackItemId == item.StackItemId
                ? unbound : i).ToArray() };
        if (item.TargetObjectIds.Count == 0 || item.TargetGenerations is null
            || item.TargetObjectIds.Any(id => !item.TargetGenerations.TryGetValue(id, out var generation)
                || state.CardObjects.GetValueOrDefault(id)?.ObjectGeneration != generation)
            || !ValidPermanentPlayTargetSelection(state, item, item.TargetObjectIds))
            return result with { State = state, Snapshots = ResolutionResult.BuildSnapshots(state), Prompts = BuildCorePrompts(state) };
        var confirmed = ResolveTriggerTargetConfirmation(state, choice, item.TargetObjectIds, advanceTick: false);
        return confirmed with { Events = result.Events.Concat(confirmed.Events).ToArray() };
    }

    private static bool PermanentPlayCanConfirmWithoutTargets(StackItemState item)
        => item.PermanentPlayTargetsPending && PermanentPlayTargetBehavior(item).KeepPlayAbilityWithNoTargets;

    private static bool ValidPermanentPlayTargetChoice(MatchState state, PendingCardChoiceState choice)
    {
        var item = state.StackItems.FirstOrDefault(i => i.StackItemId == choice.ResolvingStackItemId);
        if (item is not { PermanentPlayTargetsPending: true, TargetGenerations: null }
            || !ValidPermanentPlayTargetStack(state, item)) return false;
        var expected = PermanentPlayTargetChoice(state, item);
        return choice.ChoiceWindow == expected.ChoiceWindow && choice.ChoiceId == expected.ChoiceId
            && choice.PlayerId == expected.PlayerId && choice.SourceObjectId == expected.SourceObjectId
            && choice.EffectKind == expected.EffectKind && choice.RequiredCount == expected.RequiredCount
            && choice.MaxCount == expected.MaxCount && choice.LegalObjectIds.SequenceEqual(expected.LegalObjectIds)
            && choice.ContextObjectIds.SequenceEqual(expected.ContextObjectIds);
    }

    internal static bool ValidPermanentPlayTargetStack(MatchState state, StackItemState item)
        => !item.PermanentPlayTargetsPending || item.SourceConfirmed
            && CardBehaviorRegistry.TryGetByEffectKind(item.EffectKind, out var behavior) && behavior.CardNo == item.CardNo
            && HasIndependentPermanentTargets(StandbyDefinition(behavior, item.PlayedFromStandby))
            && (!HasTargetEffectAdditionalCost(behavior) || TargetEffectAdditionalCostPaid(behavior, item.OptionalCosts)
                && TryBuildConfirmedPermanentTargetAdditionalCost(item, behavior, out _, out _))
            && state.PriorityPlayerId is null
            // CN158.3: an effect may still be resolving and waiting for its
            // next instructed card play. Earned play skills stay pending until
            // that whole effect completes; they cannot confirm between plays.
            && (state.PendingCardChoice is not null || state.PendingPayment is not null
                || state.PendingEffectPlay is not null || state.TriggerQueue.Count > 0)
            && (item.TargetGenerations is null || item.TargetObjectIds.Count > 0
                && state.PendingCardChoice?.ResolvingStackItemId != item.StackItemId
                && (state.PendingPayment?.ResolvingStackItemId != item.StackItemId
                    || state.PendingPayment.PaymentWindow == TriggerTargetCostWindow)
                && item.TargetGenerations.Count == item.TargetObjectIds.Count
                && item.TargetObjectIds.All(id => item.TargetGenerations.TryGetValue(id, out var generation) && generation >= 0
                    && (state.CardObjects.TryGetValue(id, out var card) ? generation <= card.ObjectGeneration
                        : item.DepartedTokenTargets?.Any(t => t?.Target == new ObjectBinding(id, generation)) == true)));
}
