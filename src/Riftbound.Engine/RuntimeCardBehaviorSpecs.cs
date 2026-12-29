using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public static class RuntimeCardBehaviorSpecs
{
    private static IReadOnlyList<BehaviorSpec>? specs;
    private static object? gate;

    public static IReadOnlyList<BehaviorSpec> Entries => LazyInitializer.EnsureInitialized(ref specs, ref gate, Build);

    // Some older rule tables apply only to the base catalog. Keep that scope without parsing those cards again.
    private static HashSet<string>? defaultCardNos;
    private static HashSet<string> DefaultCardNos => LazyInitializer.EnsureInitialized(ref defaultCardNos, ref gate, static () =>
        OfficialCardCatalog.LoadDefaultAsync().GetAwaiter().GetResult().Cards.Select(card => card.CardNo).ToHashSet(StringComparer.Ordinal));
    internal static IEnumerable<BehaviorSpec> DefaultEntries => Entries.Where(spec => DefaultCardNos.Contains(spec.CardNo));

    private static IReadOnlyDictionary<string, IReadOnlyList<TriggerSpec>>? triggerMap;
    internal static IReadOnlyDictionary<string, IReadOnlyList<TriggerSpec>> TriggersByCardNo =>
        LazyInitializer.EnsureInitialized(ref triggerMap, ref gate, static () => Entries
            .Where(spec => spec.Triggers.Count > 0)
            .ToDictionary(spec => spec.CardNo, spec => spec.Triggers, StringComparer.Ordinal));

    internal static bool TryGetTrigger(string? cardNo, Func<TriggerSpec, bool> predicate, out TriggerSpec trigger)
    {
        trigger = default!;
        if (string.IsNullOrWhiteSpace(cardNo) || !TriggersByCardNo.TryGetValue(cardNo.Trim(), out var triggers))
            return false;
        var match = triggers.FirstOrDefault(predicate);
        if (match is null) return false;
        trigger = match;
        return true;
    }

    internal static bool TryGetDefaultTrigger(string? cardNo, Func<TriggerSpec, bool> predicate, out TriggerSpec trigger)
    {
        trigger = default!;
        return cardNo is not null && DefaultCardNos.Contains(cardNo.Trim()) && TryGetTrigger(cardNo, predicate, out trigger);
    }

    private static IReadOnlyList<BehaviorSpec> Build()
    {
        var catalog = OfficialCardCatalog.LoadRuntimeAsync().GetAwaiter().GetResult();
        var units = FunctionalUnitBuilder.Build(catalog.Cards);
        var playCardBehaviors = CardBehaviorRegistry.GetAll()
            .Select(behavior => new ImplementedCardBehavior(
                behavior.CardNo,
                behavior.EffectKind,
                behavior.DisplayName,
                CardBehaviorRegistry.TriggerEffectKinds(behavior)))
            .ToArray();
        var implementedBehaviors = OfficialRuleDomainBehaviorCatalog.MergeWithNonPlayCardDomains(
            catalog.Cards,
            playCardBehaviors);

        return BehaviorSpecCatalogBuilder.Build(catalog.Cards, units, implementedBehaviors);
    }
}
