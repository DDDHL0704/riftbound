using Riftbound.Contracts;

namespace Riftbound.Engine;

internal static class SpellPlayedTriggerSpecRules
{
    public static bool TryGetTrigger(string? cardNo, Func<TriggerSpec, bool> predicate, out TriggerSpec trigger)
        => RuntimeCardBehaviorSpecs.TryGetDefaultTrigger(cardNo, predicate, out trigger);

    public static bool IsUnitSpellPlayedPowerModifierTrigger(TriggerSpec trigger)
    {
        return string.Equals(trigger.Kind, TriggerKinds.UnitSpellPlayedPowerModifier, StringComparison.Ordinal)
            && string.Equals(trigger.Timing, TriggerTimings.BattlefieldSpellPlayed, StringComparison.Ordinal)
            && string.Equals(trigger.TargetScope, TriggerTargetScopes.SourceUnit, StringComparison.Ordinal)
            && string.Equals(trigger.Duration, TriggerDurations.UntilEndOfTurn, StringComparison.Ordinal)
            && trigger.PowerDelta.GetValueOrDefault() != 0;
    }

    public static bool IsUnitHighCostSpellPowerModifierTrigger(TriggerSpec trigger)
    {
        return string.Equals(trigger.Kind, TriggerKinds.UnitHighCostSpellPowerModifier, StringComparison.Ordinal)
            && string.Equals(trigger.Timing, TriggerTimings.BattlefieldSpellPlayed, StringComparison.Ordinal)
            && string.Equals(trigger.TargetScope, TriggerTargetScopes.SourceUnit, StringComparison.Ordinal)
            && string.Equals(trigger.Duration, TriggerDurations.UntilEndOfTurn, StringComparison.Ordinal)
            && trigger.MinimumCardMana.GetValueOrDefault() > 0
            && trigger.PowerDelta.GetValueOrDefault() != 0
            && !string.IsNullOrWhiteSpace(trigger.EffectKind);
    }

    public static bool IsUnitPaidManaSpellReadySelfTrigger(TriggerSpec trigger)
        => trigger.Kind == TriggerKinds.UnitPaidManaSpellReadySelf
            && trigger.Timing == TriggerTimings.BattlefieldSpellPlayed
            && trigger.TargetScope == TriggerTargetScopes.SourceUnit
            && trigger.MinimumPaidMana is > 0 && trigger.UnitReadyCount == 1;

    public static bool IsLegendHighCostSpellDrawTrigger(TriggerSpec trigger)
    {
        return string.Equals(trigger.Kind, TriggerKinds.LegendHighCostSpellDrawOne, StringComparison.Ordinal)
            && string.Equals(trigger.Timing, TriggerTimings.BattlefieldSpellPlayed, StringComparison.Ordinal)
            && trigger.MinimumCardMana.GetValueOrDefault() > 0
            && trigger.DrawCount.GetValueOrDefault() > 0;
    }

    public static bool IsLegendHighCostSpellBanishCompletionTrigger(TriggerSpec trigger)
    {
        return string.Equals(trigger.Kind, TriggerKinds.LegendHighCostSpellBanishCompletion, StringComparison.Ordinal)
            && string.Equals(trigger.Timing, TriggerTimings.BattlefieldSpellPlayed, StringComparison.Ordinal)
            && string.Equals(trigger.TargetScope, TriggerTargetScopes.SourceLegend, StringComparison.Ordinal)
            && trigger.MinimumPaidMana.GetValueOrDefault() > 0
            && trigger.BanishCount.GetValueOrDefault() > 0
            && trigger.RuneCallCount.GetValueOrDefault() > 0
            && trigger.DrawCount.GetValueOrDefault() > 0;
    }
}
