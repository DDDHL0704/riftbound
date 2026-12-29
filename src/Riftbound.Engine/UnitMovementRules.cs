namespace Riftbound.Engine;

public sealed record MovementScoreSpec(int Ordinal, int ScoreAmount);
internal static class UnitMovementRules
{
    internal static bool CannotTakeDamage(MatchState state, CardObjectState card)
        => card.MovementCountThisTurn > 0 && !card.IsFaceDown && card.Tags.Contains(CardObjectTags.UnitCard)
            && AttachedRuleTextRules.Instances(state, card).Any(text =>
                CardBehaviorRegistry.TryGetByCardNo(text.CardNo, out var behavior) && behavior.DamageImmunityAfterMoves > 0
                && card.MovementCountThisTurn >= behavior.DamageImmunityAfterMoves);
}
