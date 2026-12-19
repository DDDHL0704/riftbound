using Riftbound.CardCatalog;

namespace Riftbound.Engine;

// Only lookups in the test game see this print. Runtime catalogs and the
// enumerable set of admitted behaviors stay unchanged.
internal sealed class PreviewCardScope : IDisposable
{
    private static readonly AsyncLocal<PreviewCardScope?> Active = new();
    private readonly PreviewCardScope? previous = Active.Value;
    private readonly EntryTimingScope? entry;
    internal OfficialCard Print { get; }
    internal CardBehaviorDefinition Behavior { get; }
    internal PrintedPowerCostRules.Cost Cost { get; }

    internal PreviewCardScope(OfficialCard print, CardBehaviorDefinition behavior, EntryAdjustment? asIEnter = null)
    {
        if (!print.CardNo.StartsWith("LGC·", StringComparison.Ordinal) || print.CardNo != behavior.CardNo
            || behavior.ManaCost != print.Energy)
            throw new ArgumentException("Expected a matching preview card.", nameof(behavior));
        Print = print;
        Behavior = behavior;
        Cost = PrintedPowerCostRules.FromPrint(print);
        if (asIEnter is not null) entry = new(new EntryDefinition(print.CardNo, asIEnter));
        Active.Value = this;
    }

    internal static PreviewCardScope? ForCard(string? cardNo)
    {
        for (var scope = Active.Value; scope is not null; scope = scope.previous)
            if (scope.Print.CardNo == cardNo) return scope;
        return null;
    }

    internal static CardBehaviorDefinition? ForEffect(string effectKind)
    {
        for (var scope = Active.Value; scope is not null; scope = scope.previous)
            if (scope.Behavior.EffectKind == effectKind) return scope.Behavior;
        return null;
    }

    public void Dispose()
    {
        Active.Value = previous;
        entry?.Dispose();
    }
}
