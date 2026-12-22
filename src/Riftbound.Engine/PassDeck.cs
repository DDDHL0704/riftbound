using System.Numerics;
using Riftbound.CardCatalog;

namespace Riftbound.Engine;

internal readonly record struct PassDeckSize(int TraitLimit, int MaxMainDeckCount);

// Count owned copies, not distinct names. A champion is already a main-deck
// card, and basic runes and the blank battlefield need no pool slots.
internal sealed class PassDeck
{
    private sealed record Entry(int Mask, bool Legend, string? RequiredHero, string Hero);

    private static readonly Lazy<PassDeck> Runtime = new(() =>
        new(OfficialCardCatalog.LoadRuntimeAsync().GetAwaiter().GetResult()));
    internal static PassDeck Current => Runtime.Value;

    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    internal IReadOnlySet<string> StandaloneMain { get; }

    internal PassDeck(OfficialCardCatalog catalog)
    {
        var standalone = new HashSet<string>(StringComparer.Ordinal);
        foreach (var card in catalog.Cards)
        {
            var legend = card.CardCategoryNameList is ["传奇"];
            if (!legend && !OfficialDeckValidator.IsSealedMainCard(card)) continue;
            var mask = DraftMainDeck.ColorMask(card);
            if (mask < 0) continue;
            var required = OfficialDeckValidator.RequiresSealedLegend(card) ? card.Hero : null;
            if (!legend && required is null) standalone.Add(card.CardNo);
            entries.Add(card.CardNo, new(mask, legend, required, card.Hero));
        }
        StandaloneMain = standalone;
    }

    internal PassDeckSize Count(IEnumerable<string> selected, bool final)
    {
        var cards = selected.Select(no => entries.GetValueOrDefault(no)).OfType<Entry>().ToArray();
        var best = new int[7];
        // For each allowed color set, only one legend's matching exclusives
        // can augment the ordinary pool. Its own colors must fit as well.
        for (var mask = 0; mask < 64; mask++)
        {
            var limit = Math.Max(3, BitOperations.PopCount((uint)mask));
            if (!final && limit > 3) continue;
            var count = 0;
            var bonus = 0;
            foreach (var card in cards)
            {
                if ((card.Mask & mask) != card.Mask) continue;
                if (card.Legend)
                {
                    var matches = 0;
                    foreach (var other in cards)
                        if (other.RequiredHero == card.Hero && (other.Mask & mask) == other.Mask) matches++;
                    bonus = Math.Max(bonus, matches);
                }
                else if (card.RequiredHero is null) count++;
            }
            best[limit] = Math.Max(best[limit], count + bonus);
        }
        var traits = 3;
        while (final && traits < 6 && best[traits] < SealedDeckRules.MinimumMainDeckCount) traits++;
        return new(traits, best[traits]);
    }
}
