using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    private static int ResolveCurrentCountedCombatKeyword(MatchState state, CardObjectState unit, string keyword)
    {
        var evaluated = RecomputeRuleDerivedKeywords(state);
        unit = evaluated.CardObjects.GetValueOrDefault(unit.ObjectId) ?? unit;
        var field = evaluated.ObjectLocations.GetValueOrDefault(unit.ObjectId)?.BattlefieldObjectId ?? "";
        return ResolveCountedCombatKeywordFromLayer(evaluated, evaluated.PlayerZones, unit, field, keyword);
    }

    private static int ResolveCountedCombatKeywordFromLayer(MatchState state, IReadOnlyDictionary<string, PlayerZones> zones,
        CardObjectState unit, string field, string keyword)
    {
        // CN 807.2 / 814.2. RuleDerivedTags are already visible in Tags, so take only the other tags first.
        var amount = CombatKeywordAmount(NonRuleDerivedTags(unit), keyword)
            + CombatKeywordAmount(unit.RuleDerivedTags ?? [], keyword)
            + ResolveSourceObjectKeywordStaticAuraBonus(state, unit, keyword)
            + ResolveBattlefieldKeywordStaticAuraBonus(state, zones, field, unit, keyword)
            + ResolveFriendlyFilteredUnitsKeywordBonus(state, zones, unit.ObjectId, unit, keyword)
            + ResolveSameBattlefieldOtherFriendlyUnitsKeywordBonus(state, zones, unit.ObjectId, unit, keyword)
            + ResolveSameBattlefieldFriendlyKeywordBonus(state, unit, keyword)
            + SnapshotKeywordGrantRules.Amount(unit, keyword)
            + TemporaryCombatKeywordRules.Amount(unit, keyword)
            + CopiedRuleTextKeywordAmount(state, unit, keyword);
        // The granted text defines a live value. Later Steadfast grants, copied
        // text and auras change each independent instance's Assault amount.
        if (keyword == CardCombatKeywordNames.Assault
            && TemporaryCombatKeywordRules.AssaultEqualToSteadfastGrants(unit) is var grants && grants > 0)
            amount += grants * ResolveCountedCombatKeywordFromLayer(state, zones, unit, field, CardCombatKeywordNames.Steadfast);
        return amount;
    }
}
