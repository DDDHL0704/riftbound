using Riftbound.Contracts;

namespace Riftbound.Engine;

internal static class TargetProtectionRules
{
    public static bool IsLegalPlayCardSpellOrSkillTarget(
        MatchState state,
        string sourceControllerId,
        CardBehaviorDefinition behavior,
        string targetObjectId)
        => (!IsSpellOrSkillPlayCardBehavior(behavior) && !CoreRuleEngine.HasIndependentPermanentTargets(behavior))
            || IsLegalActivatedSkillTarget(state, sourceControllerId, targetObjectId);

    public static bool IsLegalActivatedSkillTarget(
        MatchState state,
        string sourceControllerId,
        string targetObjectId)
    {
        return !HasTemporaryEnemyTargetProtection(state, sourceControllerId, targetObjectId)
            && !CoreRuleEngine.IsTargetProtectedByHigherMightFriendlyUnitHere(state, sourceControllerId, targetObjectId)
            && !IsProtectedFromEnemySpellOrSkillTarget(state, sourceControllerId, targetObjectId);
    }

    private static bool HasTemporaryEnemyTargetProtection(MatchState state, string player, string target)
        => CoreRuleEngine.IsEnemyFieldUnit(state.PlayerZones, state.CardObjects, player, target)
            && state.CardObjects[target].UntilEndOfTurnEffects.Contains(TemporaryUnitEffectRules.EnemyTargetProtection, StringComparer.Ordinal);

    private static bool IsSpellOrSkillPlayCardBehavior(CardBehaviorDefinition behavior)
    {
        return !behavior.PlaysSourceToBaseAsUnit
            && !behavior.PlaysSourceToBaseAsEquipment;
    }

    private static bool IsProtectedFromEnemySpellOrSkillTarget(
        MatchState state,
        string sourceControllerId,
        string targetObjectId)
    {
        if (string.IsNullOrWhiteSpace(sourceControllerId)
            || !CoreRuleEngine.IsEnemyFieldUnit(state.PlayerZones, state.CardObjects, sourceControllerId, targetObjectId))
        {
            return false;
        }

        var targetState = state.CardObjects[targetObjectId];
        var controller = CoreRuleEngine.EffectiveFieldControllerId(state.PlayerZones, targetObjectId, targetState);
        // CN 740.2.c: a unit is in combat only while it has a combat role at
        // the battlefield where the battle is taking place.
        var battle = state.BattleState;
        var inCombat = battle.IsActive && (targetState.IsAttacking || targetState.IsDefending)
            && state.ObjectLocations.TryGetValue(targetObjectId, out var location)
            && location.Zone == "BATTLEFIELD" && location.BattlefieldObjectId == battle.BattlefieldObjectId;
        return AttachedRuleTextRules.Instances(state, targetState).Any(instance =>
            CardStaticAbilitySpecRules.TryGetStaticAbility(instance.CardNo,
                ability => CardStaticAbilitySpecRules.IsSourceUnitEnemySpellSkillTargetProtectionAbility(ability)
                    && (ability.RequiresSourceOutsideBattle != true || !inCombat)
                    && (!ability.RequiredPlayerExperience.HasValue
                        || state.PlayerExperience.TryGetValue(controller, out var experience)
                            && experience >= ability.RequiredPlayerExperience.Value), out _));
    }
}
