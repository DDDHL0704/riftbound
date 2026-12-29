using Riftbound.Contracts;

namespace Riftbound.Engine;

internal static class UnitTriggerPaymentSpecRules
{
    public static bool TryGetTrigger(string? cardNo, Func<TriggerSpec, bool> predicate, out TriggerSpec trigger)
        => RuntimeCardBehaviorSpecs.TryGetTrigger(cardNo, predicate, out trigger);

    public static bool IsUnitArmamentAttachedPayDrawTrigger(TriggerSpec trigger)
    {
        return string.Equals(trigger.Kind, TriggerKinds.UnitArmamentAttachedPayDraw, StringComparison.Ordinal)
            && string.Equals(trigger.Timing, TriggerTimings.UnitArmamentAttached, StringComparison.Ordinal)
            && string.Equals(trigger.TargetScope, TriggerTargetScopes.FriendlyEquipment, StringComparison.Ordinal)
            && trigger.Optional == true
            && trigger.ManaCost is > 0
            && trigger.DrawCount is > 0;
    }

    public static bool IsUnitControlledUnitPowerfulPayPowerReadyTrigger(TriggerSpec trigger)
    {
        return string.Equals(trigger.Kind, TriggerKinds.UnitControlledUnitPowerfulPayPowerReady, StringComparison.Ordinal)
            && string.Equals(trigger.Timing, TriggerTimings.ControlledUnitBecamePowerful, StringComparison.Ordinal)
            && string.Equals(trigger.TargetScope, TriggerTargetScopes.ControlledUnitOnField, StringComparison.Ordinal)
            && trigger.Optional == true
            && trigger.PowerCost is > 0
            && !string.IsNullOrWhiteSpace(trigger.PowerCostTrait)
            && trigger.RequiredPowerThreshold is > 0
            && trigger.UnitReadyCount is > 0;
    }
}
