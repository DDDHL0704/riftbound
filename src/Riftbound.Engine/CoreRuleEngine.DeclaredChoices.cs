using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed record UnitCosts(int Mana, int Power);

public sealed partial class CoreRuleEngine
{
    // Shared by initial declaration and effects that explicitly remake choices.
    // It does not grant play permission or move a finalized spell into a hand.
    private static bool HasLegalDeclaredTargets(MatchState state, string player, string source,
        CardBehaviorDefinition behavior, IReadOnlyList<string> targets, string scope, StackItemState? item = null,
        int? position = null, IReadOnlyList<string>? group = null)
    {
        if (HasIndependentPermanentTargets(behavior) && targets.Count == 0) return true;
        group ??= targets;
        return HasValidTargetCount(state, player, behavior, targets, source, position)
            && (position is { } i ? PlayCardTargetExposesKnownCardNumber(state, targets[i])
                : PlayCardTargetsExposeKnownCardNumbers(state, targets))
            && (!Check(0) || CreatedBaseUnitCopyTargetAllowed(state, behavior, targets))
            && HasValidTargetGroup(state, behavior, group)
            && HasValidDistributedSpellTargets(state, player, behavior, group, item)
            && (!Check(targets.Count - 1) || HasRequiredAnyTargetTag(state, behavior, targets))
            && (!Check(1) || HasValidSwapTargetLocations(state, behavior, targets)
                && AreAttachDetachTargetsAllowed(state, behavior, targets))
            && IsMainDeckLookWindowControlledByPlayer(state, player, behavior)
            && (position is { } at ? Legal(targets[at], at) : targets.Select(Legal).All(valid => valid));

        bool Check(int index) => position is null || position == index;
        bool Legal(string id, int index) => IsLegalChosenCardTarget(state, player, id, index, targets, scope, behavior);
    }

    private static CardBehaviorDefinition? RemadeDefinition(StackItemState spell, SpellExecutionState execution)
    {
        if (!CardBehaviorRegistry.TryGetByEffectKind(execution.EffectKind, out var behavior) || behavior.CardNo != spell.CardNo)
            return null;
        return OptionalExperienceTargetDefinition(ShowcaseDefinition(PermanentPlayDefinition(behavior,
            IsStackItemBattlefieldDestination(spell)), spell), spell.OptionalCosts) with { StandbyPlayFrom = spell.PlayedFromStandby };
    }

    private static bool HasLegalRemadeExecution(MatchState state, StackItemState spell, SpellExecutionState execution)
    {
        if (RemadeDefinition(spell, execution) is not { } behavior
            || !HasLegalRemadeTargets(state, spell, execution, behavior)) return false;
        if (IsStandbyReactionStackItem(behavior, spell)) return RemadeDestinationAllowed(state, spell, execution, behavior);
        if (spell.ModeExecutions is not null && IsDeferredDeckChoice(behavior)) return true;
        var command = new PlayCardCommand(spell.SourceObjectId, spell.CardNo, execution.TargetObjectIds, behavior.Mode,
            spell.OptionalCosts, execution.Destination, MovementDestinations: execution.MovementDestinations);
        return IsSequentialMovementPlanAllowed(state, spell.ControllerId, behavior, command)
            && RemadeDestinationAllowed(state, spell, execution, behavior);
    }

    private static bool HasLegalRemadeTargets(MatchState state, StackItemState spell, SpellExecutionState execution,
        CardBehaviorDefinition behavior, int? position = null, IReadOnlyList<string>? group = null)
    {
        var targets = execution.TargetObjectIds;
        IReadOnlyList<string> selected = position is { } slot ? [targets[slot]] : targets;
        if (selected.Any(id => !CurrentChosenIncarnation(state, execution, id))
            || !HasValidTargetEffectAdditionalCostTargets(behavior, targets, spell.OptionalCosts, position)
            || !WithinDestroyedUnitCosts(state, behavior, selected, spell)) return false;
        if (IsStandbyReactionStackItem(behavior, spell))
        {
            // A face-down play retains its original battlefield restriction after control changes.
            var field = spell.PlayedFromStandby!.Battlefield.ObjectId;
            return HasValidStandbyReactionTargets(state, spell.ControllerId, behavior, spell.SourceObjectId, field, targets, position)
                && selected.Select((id, index) => IsLegalChosenCardTarget(state, spell.ControllerId, id, position ?? index, targets,
                    behavior.StandbyReactionTargetScope, behavior)).All(valid => valid)
                && selected.All(id => RemadeStandbyLocationAllowed(state, behavior, field, id));
        }
        if (spell.ModeExecutions is not null && IsDeferredDeckChoice(behavior))
            return targets.Count == 0 && execution.TargetGenerations.Count == 0;
        // 分伤的战力来源属于本次执行。与结算一样，同时绑定这份草稿的目标编号和代次。
        if (behavior.DamageDistributionUsesFirstTargetMight)
            spell = spell with { TargetObjectIds = targets, TargetGenerations = execution.TargetGenerations };
        return HasLegalDeclaredTargets(state, spell.ControllerId, spell.SourceObjectId, behavior, targets,
                PlayCardTargetScopeForBehavior(behavior), spell, position, group)
            && selected.All(id => PermanentPlayHereTargetAllowed(state, spell, behavior, id));
    }

    private static bool RemadeDestinationAllowed(MatchState state, StackItemState spell, SpellExecutionState execution,
        CardBehaviorDefinition behavior)
    {
        var targets = execution.TargetObjectIds;
        return OpenBattlefieldModeAllowed(state, spell.ControllerId, behavior, execution.Destination)
            && (!behavior.MovesTargetsToChosenLocation || IsChosenMovementDestinationAllowed(state,
                spell.ControllerId, behavior, execution.Destination, ChosenMovementTargets(behavior, targets)))
            && (IsStandbyReactionStackItem(behavior, spell)
                || (behavior.CommandedMovement is not { } movement || IsCommandedMovementDestinationAllowed(state,
                    spell.ControllerId, execution.Destination, targets, movement))
                && (!behavior.MovesFriendlyEquipmentToChosenBattlefield
                    || IsEquipmentMovementDestinationAllowed(state, spell.ControllerId, execution.Destination, targets)));
    }

    // CN 753.3: what the original play destroyed keeps limiting the choices a new controller makes.
    private static bool WithinDestroyedUnitCosts(MatchState state, CardBehaviorDefinition behavior,
        IReadOnlyList<string> targets, StackItemState spell)
        => spell.DestroyedUnitCosts is not { } limit
            || targets.All(id => CostsAtMost(TargetCosts(state, id, behavior), limit));

    private static bool CurrentChosenIncarnation(MatchState state, SpellExecutionState execution, string id)
        => !execution.TargetGenerations.TryGetValue(id, out var generation)
            || state.CardObjects.TryGetValue(id, out var card) && card.ObjectGeneration == generation;

    private static bool RemadeStandbyLocationAllowed(MatchState state, CardBehaviorDefinition behavior, string field, string id)
        => string.IsNullOrEmpty(field) || behavior.StandbyReactionTargetScope is CardTargetScopes.Battlefield
            || state.ObjectLocations.TryGetValue(id, out var location) && location.Zone == "BATTLEFIELD" && location.BattlefieldObjectId == field;
}
