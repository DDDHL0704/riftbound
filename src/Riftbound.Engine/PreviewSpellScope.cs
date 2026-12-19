using Riftbound.CardCatalog;

namespace Riftbound.Engine;

// Opt in one reviewed spell for a test flow. Neither the runtime card catalog
// nor the enumerable set of admitted behaviors is extended.
internal sealed class PreviewSpellScope : IDisposable
{
    private static readonly AsyncLocal<PreviewSpellScope?> Active = new();
    private readonly PreviewSpellScope? previous = Active.Value;
    private readonly TokenCreationScope creation;
    internal static PreviewSpellScope? Current => Active.Value;
    internal OfficialCard Print { get; }
    internal CardBehaviorDefinition Spell { get; }
    internal PrintedPowerCostRules.Cost Cost { get; }
    internal string CreatedGearPrint { get; }

    internal PreviewSpellScope(OfficialCard print, CardBehaviorDefinition spell, string createdGearPrint)
    {
        if (!print.CardNo.StartsWith("LGC·", StringComparison.Ordinal) || print.CardNo != spell.CardNo
            || !print.CardCategoryNameList.Contains("法术") || spell.ManaCost != print.Energy)
            throw new ArgumentException("Expected a matching preview spell.", nameof(spell));
        Print = print;
        Spell = spell;
        Cost = PrintedPowerCostRules.FromPrint(print);
        CreatedGearPrint = createdGearPrint;
        creation = new TokenCreationScope(new CreateTokenInstruction(spell.CardNo, spell.EffectKind, createdGearPrint));
        Active.Value = this;
    }

    internal static PreviewSpellScope? ForCard(string cardNo)
        => Current is { } preview && preview.Print.CardNo == cardNo ? preview : null;

    public void Dispose()
    {
        Active.Value = previous;
        creation.Dispose();
    }
}
