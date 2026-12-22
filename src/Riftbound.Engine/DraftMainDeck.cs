using Riftbound.CardCatalog;

namespace Riftbound.Engine;

internal static class DraftMainDeck
{
    private static readonly string[] Traits =
        [RuneTrait.Red, RuneTrait.Green, RuneTrait.Blue, RuneTrait.Yellow, RuneTrait.Orange, RuneTrait.Purple];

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
}
