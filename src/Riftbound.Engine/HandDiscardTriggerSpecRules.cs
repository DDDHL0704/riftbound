using Riftbound.Contracts;

namespace Riftbound.Engine;

internal static class HandDiscardTriggerSpecRules
{
    public static bool TryGetTrigger(string? cardNo, Func<TriggerSpec, bool> predicate, out TriggerSpec trigger)
        => RuntimeCardBehaviorSpecs.TryGetDefaultTrigger(cardNo, predicate, out trigger);

    public static bool IsHandCardsDiscardedReadySourcePowerTrigger(TriggerSpec trigger)
    {
        return string.Equals(
                trigger.Kind,
                TriggerKinds.HandCardsDiscardedReadySourcePower,
                StringComparison.Ordinal)
            && string.Equals(trigger.Timing, TriggerTimings.HandCardsDiscarded, StringComparison.Ordinal)
            && string.Equals(trigger.TargetScope, TriggerTargetScopes.SourceUnit, StringComparison.Ordinal)
            && trigger.ReadiesSource == true
            && string.Equals(trigger.Duration, TriggerDurations.UntilEndOfTurn, StringComparison.Ordinal)
            && trigger.PowerDelta is not null;
    }
}
