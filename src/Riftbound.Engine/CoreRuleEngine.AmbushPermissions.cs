using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    // Ambush changes the legal location and timing of the ordinary play process.
    // It does not create a separate payment or permanent-confirmation process.
    private static bool AmbushLocationAllowed(MatchState state, string player,
        CardBehaviorDefinition behavior, string destination, IReadOnlyList<string>? destroyedCosts = null)
    {
        if (!behavior.PlaysSourceToBaseAsUnit || !AmbushInteractionSpecRules.HasAmbush(behavior.CardNo)
            || !destination.StartsWith("BATTLEFIELD:", StringComparison.Ordinal)) return false;
        var field = destination["BATTLEFIELD:".Length..];
        if (!state.CardObjects.TryGetValue(field, out var battlefield) || !IsBattlefieldCardObject(battlefield)
            || battlefield.IsFaceDown || !IsObjectOnField(state.PlayerZones, field)) return false;
        // The sacrifice grants Ambush at its original battlefield, even if it was the last ally there.
        if (destroyedCosts is not null && AdditionalCostPlayLocationAllowed(state, behavior, destination, destroyedCosts))
            return true;
        // The currently implemented destruction replacements recall to Base or
        // otherwise remove the chosen unit from the battlefield. Its departure
        // is part of paying the cost, before the final timing check (358.4).
        return state.CardObjects.Values.Any(unit => !(destroyedCosts?.Contains(unit.ObjectId) ?? false)
            && IsVisibleFieldUnitObject(state.CardObjects, unit.ObjectId)
            && IsObjectOnField(state.PlayerZones, unit.ObjectId)
            && state.ObjectLocations.TryGetValue(unit.ObjectId, out var location)
            && location.Zone == "BATTLEFIELD" && location.BattlefieldObjectId == field
            && (EffectiveFieldControllerId(state.PlayerZones, unit.ObjectId, unit) == player
                || behavior.AllowsAmbushToEnemyOccupiedBattlefield));
    }

    internal static CardBehaviorDefinition AmbushTimingBehavior(MatchState state, string player,
        CardBehaviorDefinition behavior, string destination, IReadOnlyList<string>? destroyedCosts = null)
        => AmbushLocationAllowed(state, player, behavior, destination, destroyedCosts)
            ? behavior with { CanPlayDuringPriority = true, CanPlayDuringSpellDuel = true } : behavior;

    internal static CardBehaviorDefinition PromptAmbushTimingBehavior(MatchState state, string player,
        CardBehaviorDefinition behavior)
    {
        if (!behavior.PlaysSourceToBaseAsUnit || !AmbushInteractionSpecRules.HasAmbush(behavior.CardNo)) return behavior;
        // An effect already grants timing. Price Ambush separately at each allowed destination (CN 822.1.b).
        if (state.PendingEffectPlay is not null) return behavior;
        return state.CardObjects.Values.Any(field => IsBattlefieldCardObject(field)
            && AmbushLocationAllowed(state, player, behavior, "BATTLEFIELD:" + field.ObjectId))
            ? behavior with { CanPlayDuringPriority = true, CanPlayDuringSpellDuel = true } : behavior;
    }

    private static bool AdditionalCostPlayLocationAllowed(MatchState state, CardBehaviorDefinition behavior,
        string destination, IReadOnlyList<string> destroyedCosts)
        => behavior.AllowsPlayAtDestroyedAdditionalCostLocation && destination.StartsWith("BATTLEFIELD:", StringComparison.Ordinal)
            && destroyedCosts.Any(id => state.ObjectLocations.TryGetValue(id, out var location)
                && location.Zone == "BATTLEFIELD" && "BATTLEFIELD:" + location.BattlefieldObjectId == destination);

    // CN 170.11.c: an open battlefield is both unoccupied and uncontrolled.
    private static bool OpenBattlefieldPlayAllowed(MatchState state, string player, CardBehaviorDefinition behavior, string destination)
        => behavior.PlaysSourceToBaseAsUnit && destination.StartsWith("BATTLEFIELD:", StringComparison.Ordinal)
            && IsOpenBattlefield(state, destination[12..])
            && (behavior.AllowsPlayToOpenBattlefield
                || CardStaticAbilitySpecRules.TryGetStaticAbility(behavior.CardNo,
                    CardStaticAbilitySpecRules.IsSourceUnitPlayToOpenBattlefield, out _)
                || FriendlyUnitPlayToOpenBattlefieldGranted(state, player));

    private static bool FriendlyUnitPlayToOpenBattlefieldGranted(MatchState state, string player)
        => state.CardObjects.Values.Any(source => !source.IsFaceDown
            && IsObjectOnField(state.PlayerZones, source.ObjectId)
            && EffectiveFieldControllerId(state.PlayerZones, source.ObjectId, source) == player
            && AttachedRuleTextRules.Instances(state, source).Any(instance =>
                CardStaticAbilitySpecRules.TryGetStaticAbility(instance.CardNo,
                    CardStaticAbilitySpecRules.IsFriendlyUnitPlayToOpenBattlefield, out _)));

    // 355.2.b adds a location permission, without granting Ambush's timing.
    private static bool EnemyControlledBattlefieldPlayAllowed(MatchState state, string player,
        CardBehaviorDefinition behavior, string destination)
        => behavior.PlaysSourceToBaseAsUnit && destination.StartsWith("BATTLEFIELD:", StringComparison.Ordinal)
            && CardStaticAbilitySpecRules.TryGetStaticAbility(behavior.CardNo,
                CardStaticAbilitySpecRules.IsSourceUnitPlayToEnemyControlledBattlefield, out _)
            && state.PlayerZones.Keys.Where(opponent => opponent != player)
                .SelectMany(opponent => BattlefieldLocalRules.ControlledBy(state, opponent))
                .Any(field => field.ObjectId == destination[12..]);

    private static bool NonAmbushUnitLocationAllowed(MatchState state, string player, CardBehaviorDefinition behavior, string destination)
        => IsPlayCardUnitBattlefieldDestinationAllowed(state, player, destination)
            || GrantedUnitPlayBattlefieldAllowed(state, player, behavior, destination)
            || OpenBattlefieldPlayAllowed(state, player, behavior, destination)
            || EnemyControlledBattlefieldPlayAllowed(state, player, behavior, destination)
            || AloneEnemyBattlefieldPlayAllowed(state, player, behavior, destination)
            || RengarAttackingBattlefieldPlayAllowed(state, player, behavior, destination);

    private static bool OtherBattlefieldPermission(MatchState state, string player, CardBehaviorDefinition behavior,
        string destination, IReadOnlyList<string> costs)
        => NonAmbushUnitLocationAllowed(state, player, behavior, destination)
            || DeployedEquipmentDestinationAllowed(state, behavior, destination)
            || PaidBattlefieldUnitPlayDestination(costs, destination)
            || IsForcedEffectPlayDestination(state, player, destination)
            || IsAttackDeckPlayDestination(state, player, destination) || behavior.StandbyPlayFrom is not null;

    private static bool OrdinaryUnitBattlefieldPlayAllowed(MatchState state, string player,
        CardBehaviorDefinition behavior, string destination)
        => NonAmbushUnitLocationAllowed(state, player, behavior, destination)
            || AmbushLocationAllowed(state, player, behavior, destination)
            || behavior.AllowsPlayAtDestroyedAdditionalCostLocation && state.CardObjects.Values.Any(unit =>
                CanDestroyFriendlyTraitUnitAsAdditionalCost(state, player, unit.ObjectId)
                && state.ObjectLocations.TryGetValue(unit.ObjectId, out var at) && at.Zone == "BATTLEFIELD"
                && at.BattlefieldObjectId == destination["BATTLEFIELD:".Length..]);

    internal static IReadOnlyList<ActionPromptChoiceDto> UnitPlayDestinationChoices(MatchState state, string player,
        CardBehaviorDefinition behavior, string? promptSource = null)
    {
        // Recheck Ambush at each unit destination. Equipment timing grants apply at every legal destination.
        if (behavior.PlaysSourceToBaseAsUnit
            && CardBehaviorRegistry.TryGetByCardNoAndMode(behavior.CardNo, behavior.Mode, out var printed))
            behavior = EffectPlayBehavior(state, player, printed);
        var choices = new List<ActionPromptChoiceDto>();
        if (CardPermissionKeywordRules.EvaluatePlayTiming(state, player, behavior).IsAllowed
            && UnitPlayLocationRestrictionAllows(state, player, behavior, "BASE"))
            choices.Add(new("BASE", "基地"));
        foreach (var field in state.CardObjects.Values.Where(c => IsBattlefieldCardObject(c) && IsObjectOnField(state.PlayerZones, c.ObjectId))) {
            var destination = "BATTLEFIELD:" + field.ObjectId;
            if ((DeployedEquipmentDestinationAllowed(state, behavior, destination)
                    || OrdinaryUnitBattlefieldPlayAllowed(state, player, behavior, destination)
                    || BattlefieldUnitPlayGrants(state, player, behavior).Any(g => g.Field.ObjectId == field.ObjectId
                        && (promptSource is null || ActionPromptBuilder.CanCoverMinimumPlayCost(state, player, behavior,
                            promptSource, power: g.Ability.Amount, destination: destination))))
                && CardPermissionKeywordRules.EvaluatePlayTiming(state, player,
                    AmbushTimingBehavior(state, player, behavior, destination)).IsAllowed
                && UnitPlayLocationRestrictionAllows(state, player, behavior, destination)
                && (!behavior.PlaysSourceToBaseAsUnit || !HasBattlefieldStaticPreventUnitPlayToBattlefield(state, player, destination)))
                choices.Add(new(destination, field.ObjectId));
        }
        return choices;
    }
}
