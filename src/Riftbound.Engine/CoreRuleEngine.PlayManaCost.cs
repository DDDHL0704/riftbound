namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    internal sealed record PlayManaCost(
        int Total, int CardReduction, int OptionalReduction, int EchoReduction, int EquipmentReduction,
        int UnitReduction, int NextSpellReduction, int BattlefieldSpellReduction, int Increase,
        int EmpoweredSpellReduction = 0, int OpponentSpellIncrease = 0, int TimeAssassinReduction = 0,
        int CombatSpellReduction = 0, int TargetedManaReduction = 0);

    // CN 356: component reductions apply to that component, then total reductions apply
    // to base + additional costs + increases. A floor belongs only to its own reducer.
    // Apply higher floors first for the lowest legal payment, with deterministic ties.
    internal static PlayManaCost CalculatePlayManaCost(
        MatchState state, string playerId, CardBehaviorDefinition behavior,
        int additionalMana = 0, int optionalReduction = 0,
        IReadOnlyList<string>? optionalCosts = null, IReadOnlyList<string>? targets = null,
        string? sourceObjectId = null, int? componentEchoReduction = null, string destination = "BASE")
    {
        if (EffectPlayIgnoresAllCosts(state, playerId)) return new(0, 0, 0, 0, 0, 0, 0, 0, 0);
        var echoReduction = componentEchoReduction
            ?? ResolveBattlefieldEchoCostReductionMana(state, playerId, behavior, optionalCosts ?? []);
        var increase = ResolveBattlefieldHeldUnitCostIncreaseMana(state, playerId, behavior);
        var spellIncrease = OpponentSpellCostIncreases(state, playerId, behavior).Mana;
        var effect = state.PendingEffectPlay is { } pending && pending.PlayerId == playerId ? pending : null;
        var total = (behavior.AppliedSpellManaAlternativeCost is not null || effect?.IgnoreBaseMana == true || behavior.IgnoreBasePlayCostFromBoons || behavior.AppliedEquipmentPlayGrant is not null || behavior.StandbyPlayFrom is not null ? 0 : Math.Max(0, behavior.AppliedSelfGraveyardPlay?.Mana ?? behavior.AppliedFlowCost?.Mana ?? behavior.ManaCost))
            + Math.Max(0, additionalMana - (componentEchoReduction.HasValue ? 0 : echoReduction)) + increase + spellIncrease;
        var reductions = new List<(string Kind, int Amount, int Floor)> { ("card", effect?.ManaReduction ?? 0, 0) };
        if (behavior.PlaysSourceToBaseAsUnit)
            reductions.AddRange(StaticUnitCostReductionSourceBehaviors(state, playerId)
                .Where(source => StaticUnitCostReductionAppliesToBehavior(source, behavior))
                .Select(source => ("unit", source.StaticUnitCostReductionMana, source.StaticUnitCostReductionMinimumManaCost)));
        if (IsSpellPlayBehavior(behavior))
        {
            reductions.AddRange(StaticSpellCostReductionSourceBehaviors(state, playerId)
                .Select(source => ("spell", source.StaticSpellCostReductionMana, source.StaticSpellCostReductionMinimumManaCost)));
            reductions.AddRange(EmpoweredSpellCostReducers(state, playerId, behavior)
                .Select(source => ("empoweredSpell", source.Mana, source.MinimumMana)));
            reductions.AddRange(FriendlyCombatSpellCostReducers(state, playerId, behavior)
                .Select(source => ("combatSpell", source.FriendlyManaReduction, source.MinimumFriendlyMana)));
            reductions.AddRange(FlowSpellCostReducers(state, playerId, behavior, sourceObjectId)
                .Select(source => ("spell", source.StaticFlowSpellCostReductionMana, source.StaticFlowSpellCostReductionMinimumManaCost)));
        }
        reductions.Add(("timeAssassin", behavior.PlaysSourceToBaseAsUnit
            ? TimeAssassinNextUnitReductions(state, playerId).Count * 2 : 0, 0));
        reductions.Add(("next", SourceNextSpellCostReductionEffects(state, playerId)
            .Where(effect => effect.AppliesToAllCards || IsSpellPlayBehavior(behavior)).Sum(effect => effect.Mana), 0));
        reductions.Add(("card", ResolveCostReductionMana(state, playerId, behavior, sourceObjectId), 0));
        reductions.AddRange(ConfirmedCardCountCostReductions(state, playerId, behavior));
        reductions.Add(("card", BattlefieldFirstPermanentManaReduction(state, playerId, behavior, destination), 0));
        if ((targets ?? []).Any(id => MatchesManaReductionTrait(state, behavior, id)))
            reductions.Add(("card", behavior.TargetTraitsManaReduction, 0));
        reductions.Add(("optional", optionalReduction, 0));
        if (behavior.MayReturnFriendlyEquipmentAdditionalCost && (optionalCosts ?? []).Any(c =>
                TryParseReturnFriendlyEquipmentAdditionalCost(c, out var id) && CanReturnFriendlyEquipmentAsAdditionalCost(state, playerId, id)))
            reductions.Add(("optional", behavior.ManaReductionIfEquipmentReturned, 0));
        reductions.Add(("optional", SelectedSacrificeCostReduction(state, playerId, behavior, optionalCosts ?? []).Mana, 0));
        reductions.Add(("equipment", ResolveBattlefieldEquipmentCostReductionMana(state, playerId, behavior), 0));
        var applied = new Dictionary<string, int>();
        foreach (var reduction in reductions.OrderByDescending(item => item.Floor))
        {
            var amount = Math.Min(Math.Max(0, reduction.Amount), Math.Max(0, total - Math.Max(0, reduction.Floor)));
            total -= amount;
            applied[reduction.Kind] = applied.GetValueOrDefault(reduction.Kind) + amount;
        }
        return new(total, applied.GetValueOrDefault("card"), applied.GetValueOrDefault("optional"), echoReduction,
            applied.GetValueOrDefault("equipment"), applied.GetValueOrDefault("unit"), applied.GetValueOrDefault("next"),
            applied.GetValueOrDefault("spell"), increase, applied.GetValueOrDefault("empoweredSpell"), spellIncrease,
            applied.GetValueOrDefault("timeAssassin"), applied.GetValueOrDefault("combatSpell"));
    }

    // A prompt's lower bound at a legal destination may assume available optional reductions. The quote uses
    // the actual selections and targets instead, through the same cost calculation.
    internal static PlayManaCost MinimumPlayManaCost(
        MatchState state, string playerId, CardBehaviorDefinition behavior, string? sourceObjectId,
        int additionalMana = 0, string destination = "BASE")
    {
        if (behavior.AppliedEquipmentPlayGrant is null && TurnEquipmentPlayRules.Available(state, playerId, behavior, sourceObjectId).FirstOrDefault() is { } grant)
            return MinimumPlayManaCost(state, playerId, behavior with { AppliedEquipmentPlayGrant = grant.Id },
                sourceObjectId, additionalMana, destination);
        if (HasOptionalUnitPaymentSelection(behavior))
            return OptionalSacrificePlayCosts(state, playerId, behavior, sourceObjectId, additionalMana, destination: destination)
                .MinBy(cost => cost.Mana.Total)!.Mana;
        var optionalReduction = behavior.MayReturnFriendlyEquipmentAdditionalCost
            && state.CardObjects.Keys.Any(id => CanReturnFriendlyEquipmentAsAdditionalCost(state, playerId, id))
                ? behavior.ManaReductionIfEquipmentReturned : 0;
        if (behavior.OptionalExperienceCost > 0 && state.PlayerExperience.GetValueOrDefault(playerId) >= behavior.OptionalExperienceCost)
            optionalReduction += behavior.ManaReductionIfExperiencePaid;
        if (behavior.ManaReductionIfDiscardHandCardOptionalCost > 0 && sourceObjectId is not null
            && state.PlayerZones.TryGetValue(playerId, out var zones)
            && zones.Hand.Any(id => CanDiscardHandCardAsOptionalCost(state, playerId, sourceObjectId, id)))
            optionalReduction += behavior.ManaReductionIfDiscardHandCardOptionalCost;
        if (behavior.TargetTraitsManaReduction > 0 && state.PlayerZones.TryGetValue(playerId, out var own)
            && own.Graveyard.Any(id => state.CardObjects.TryGetValue(id, out var card) && card.Tags.Contains(CardObjectTags.UnitCard)
                && IsTargetManaCostAllowed(state, playerId, id, behavior)
                && MatchesManaReductionTrait(state, behavior, id)))
            optionalReduction += behavior.TargetTraitsManaReduction;
        var cost = CalculatePlayManaCost(state, playerId, behavior, additionalMana, optionalReduction,
            sourceObjectId: sourceObjectId, destination: destination);
        return MinimumManaAfterPlayReductions(state, playerId, behavior, cost);
    }

    private static PlayManaCost MinimumManaAfterPlayReductions(MatchState state, string playerId,
        CardBehaviorDefinition behavior, PlayManaCost cost)
    {
        var reduction = Math.Min(cost.Total, AvailableOptionalPlayManaReduction(state, playerId, behavior));
        // An unselected-target prompt is only a lower bound. The final quote
        // chooses one joint mana/power price for the actual target set.
        var targeted = Math.Min(cost.Total - reduction, AvailableTargetedSpellReduction(state, playerId, behavior));
        return cost with { Total = cost.Total - reduction - targeted, OptionalReduction = cost.OptionalReduction + reduction,
            TargetedManaReduction = targeted };
    }

    private static bool MatchesManaReductionTrait(MatchState state, CardBehaviorDefinition behavior, string id)
        => !string.IsNullOrEmpty(behavior.TargetTraitsManaReductionTags)
            && state.CardObjects.TryGetValue(id, out var card)
            && behavior.TargetTraitsManaReductionTags.Split('|').Any(tag => card.Tags.Contains(tag));
}
