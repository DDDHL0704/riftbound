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
    private readonly PreviewCardScope card;
    internal CardBehaviorDefinition Spell => card.Behavior;
    internal string CreatedGearPrint { get; }

    internal PreviewSpellScope(OfficialCard print, CardBehaviorDefinition spell, string createdGearPrint)
    {
        if (!print.CardCategoryNameList.Any(name => name is "法术" or "专属法术"))
            throw new ArgumentException("Expected a matching preview spell.", nameof(spell));
        card = new(print, spell);
        CreatedGearPrint = createdGearPrint;
        creation = new TokenCreationScope(new CreateTokenInstruction(spell.CardNo, spell.EffectKind, createdGearPrint));
        Active.Value = this;
    }

    internal static PreviewSpellScope? ForCard(string cardNo)
        => Current is { } preview && preview.Spell.CardNo == cardNo ? preview : null;

    public void Dispose()
    {
        Active.Value = previous;
        creation.Dispose();
        card.Dispose();
    }
}
