namespace Riftbound.Engine;

internal static class ResourceQuantityRules
{
    internal const string ByTrait = "BY_TRAIT";
    internal const string ByTraitLabel = "自选转为法力的符能颜色和数量";
    internal static bool CanChooseTraits(RunePool pool, int maximum) =>
        maximum > 0 && pool.PowerByTrait.Values.Count(n => n > 0) + (pool.Power > 0 ? 1 : 0) > 1;

    internal const int DirectChoiceLimit = 64;
    internal const string ChooseAmountSuffix = "CHOOSE_AMOUNT";
    internal static string? ConversionPrefix(string ability) => ability switch {
        P4ActivatedAbilityCatalog.AncientSteleResourceAbilityId => P4ActivatedAbilityCatalog.AncientSteleConversionOptionalCostPrefix,
        P4ActivatedAbilityCatalog.HextechAnomalyResourceAbilityId => P4ActivatedAbilityCatalog.HextechAnomalyConversionOptionalCostPrefix,
        _ => null };

    internal static bool TryConversionMaximum(RunePool pool, string ability, out int maximum, MatchState? state = null)
    {
        maximum = 0;
        return (ability is P4ActivatedAbilityCatalog.AncientSteleResourceAbilityId or P4ActivatedAbilityCatalog.HextechAnomalyResourceAbilityId)
            && TryConversionMaximum(pool, ability == P4ActivatedAbilityCatalog.AncientSteleResourceAbilityId,
                out maximum, state);
    }

    internal static bool TryConversionMaximum(RunePool pool, bool manaToPower,
        out int maximum, MatchState? state = null)
    {
        maximum = 0;
        if (!pool.HasSupportedAmounts) return false;
        // CN 204.3.a、裁判问答 14.26：转换在结算时支付，借用技能也不按激活者类型放宽用途。
        long amount;
        if (manaToPower)
            amount = Math.Min((long)PaymentCostRules.AvailableMana(pool, ManaPaymentPurpose.Other, state),
                (long)int.MaxValue - pool.TotalStoredPower);
        else
            amount = Math.Min((long)pool.TotalPower,
                (long)int.MaxValue - pool.TotalStoredMana);
        maximum = (int)amount;
        return true;
    }
}
