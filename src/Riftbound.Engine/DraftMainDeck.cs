using System.Numerics;
using Riftbound.CardCatalog;

namespace Riftbound.Engine;

// A fallback deck uses no legend or designated champion. Basic runes in the chosen
// domains and the blank battlefield are available outside both players' pools.
internal static class DraftMainDeck
{
    private static readonly string[] Traits =
        [RuneTrait.Red, RuneTrait.Green, RuneTrait.Blue, RuneTrait.Yellow, RuneTrait.Orange, RuneTrait.Purple];

    // A deck using fewer than three traits also fits at least one of these 20 triples.
    private static readonly int[] Triples = Enumerable.Range(0, 1 << Traits.Length)
        .Where(mask => BitOperations.PopCount((uint)mask) == 3).ToArray();

    public static int TraitMask(OfficialCard card)
        => OfficialDeckValidator.CanUseInSealedMainDeckWithoutLegend(card) ? ColorMask(card) : -1;

    internal static int ColorMask(OfficialCard card)
    {
        var mask = 0;
        foreach (var trait in card.CardColorList.Select(RuneTrait.Normalize))
        {
            if (trait.Length == 0 || RuneTrait.IsNeutral(trait)) continue;
            var index = Array.IndexOf(Traits, trait);
            if (index < 0) return -1;
            mask |= 1 << index;
        }
        return mask;
    }

    private static bool Fits(int card, int domains) => (card & domains) == card;

    // Count physical copies, including intersections of triples. Neutral (0) fits
    // every mask. Non-main cards (-1) fit none but still occupy a pick.
    private static int[] Counts(IEnumerable<int> cards)
    {
        var counts = new int[1 << Traits.Length];
        foreach (var card in cards)
            for (var mask = 0; mask < counts.Length; mask++)
                if (Fits(card, mask)) counts[mask]++;
        return counts;
    }

    public static HashSet<int> LegalMasks(IReadOnlyCollection<int> mine, IReadOnlyCollection<int> theirs,
        IReadOnlyCollection<int> available)
    {
        var myTurns = TwoPlayerDraft.PicksPerPlayer - mine.Count - 1;
        var theirTurns = TwoPlayerDraft.PicksPerPlayer - theirs.Count;
        if (available.Count < myTurns + theirTurns + 1) return [];

        var owned = Counts(mine);
        var other = Counts(theirs);
        var free = Counts(available);
        return available.Distinct().Where(CanTake).ToHashSet();

        bool CanTake(int candidate)
        {
            foreach (var a in Triples)
            {
                var usedA = Fits(candidate, a) ? 1 : 0;
                var needA = Math.Max(0, SealedDeckRules.MinimumMainDeckCount - owned[a] - usedA);
                if (needA > myTurns || needA > free[a] - usedA) continue;
                foreach (var b in Triples)
                {
                    var usedB = Fits(candidate, b) ? 1 : 0;
                    var needB = Math.Max(0, SealedDeckRules.MinimumMainDeckCount - other[b]);
                    if (needB > theirTurns || needB > free[b] - usedB) continue;

                    // A shared copy can fill only one deficit. Remove the proposed pick
                    // once from the union, even when both decks could use it.
                    var union = free[a] + free[b] - free[a & b] - Math.Max(usedA, usedB);
                    if (union >= needA + needB) return true;
                }
            }
            return false;
        }
    }
}
