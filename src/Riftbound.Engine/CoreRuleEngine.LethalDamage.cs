using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    private static bool HasControllerLethalDamage(MatchState state, string player)
        => state.CardObjects.Values.Any(card => FieldObjectTypeRules.IsVisibleUnit(card)
            && IsObjectOnField(state.PlayerZones, card.ObjectId)
            && EffectiveFieldControllerId(state.PlayerZones, card.ObjectId, card) == player
            && AttachedRuleTextRules.Instances(state, card).Any(text =>
                CardBehaviorRegistry.TryGetByCardNo(text.CardNo, out var behavior) && behavior.MakesControllerDamageLethal));

    private static bool IsMarkedDamageLethal(MatchState state, CardObjectState card)
        => FieldObjectTypeRules.IsVisibleUnit(card) && card.Damage > 0 && card.DamageMarkedByPlayerIds is { Count: > 0 } players
            && players.Any(player => player != EffectiveFieldControllerId(state.PlayerZones, card.ObjectId, card)
                && HasControllerLethalDamage(state, player));

    private static int RequiredLethalDamage(MatchState state, CardObjectState target, int power, string? assigningPlayer)
        => OriginalCombatDamageNeeded(state, target, MarkedLethalDamage(state, target, power, assigningPlayer));

    private static int MarkedLethalDamage(MatchState state, CardObjectState target, int power, string? assigningPlayer)
    {
        if (DamageImmunityRules.CannotTakeDamage(state, target)) return 0;
        var ordinary = System.Math.Max(0, System.Math.Max(1, power) - target.Damage);
        return assigningPlayer is not null && assigningPlayer != EffectiveFieldControllerId(state.PlayerZones, target.ObjectId, target)
            && HasControllerLethalDamage(state, assigningPlayer)
                ? target.DamageMarkedByPlayerIds?.Contains(assigningPlayer) == true ? 0 : System.Math.Min(1, ordinary)
                : ordinary;
    }

    // CN 467.2.c.5: replacements apply while combat damage is assigned, so the
    // excess is measured on the replaced amounts.
    private static int AssignedOverkillDamage(IReadOnlyList<CombatDamageAssignmentDto> assignments,
        IReadOnlyList<DamageApplicationResult> applied, IReadOnlyList<string> defenders,
        IReadOnlyDictionary<string, int> markedLethalDamage)
        => assignments.Zip(applied).Where(hit => defenders.Contains(hit.First.TargetObjectId))
            .GroupBy(hit => hit.First.TargetObjectId)
            .Sum(hits => System.Math.Max(0, hits.Sum(hit => hit.Second.DamageAmount) - markedLethalDamage[hits.Key]));
}
