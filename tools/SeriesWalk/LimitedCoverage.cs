using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Engine;

// Public print numbers only. A legend or battlefield enters at setup and isn't a missed main-deck play.
internal static class LimitedCoverage
{
    public static void Catalog(OfficialCardCatalog catalog)
    {
        foreach (var set in SealedSetCatalog.Available)
        {
            var prints = SealedPackGenerator.EligibleCards(catalog, set)
                .Where(c => !OfficialRuleDomainBehaviorCatalog.IsTokenCard(c) && c.CardCategoryName != "符文")
                .Select(c => new { c.CardNo, c.CardCategory, c.CardCategoryName, c.CardName, c.SubTitle, c.Hero, c.ExtendRarity });
            Console.WriteLine("CATALOG " + JsonSerializer.Serialize(new { set.SetCode, prints }));
        }
    }

    // Tournament 602.4.a.3.b exempts signature spells, not equipment or units.
    internal static bool NeedsLegend(OfficialCard card) => card.CardCategoryNameList.Any(
        category => category.StartsWith("专属", StringComparison.Ordinal) && category != "专属法术");

    // Open real two-seat rooms, rank seeds by missing legends and cards, and discard
    // the rooms. The walk always opens its own room from scratch using the selected seed.
    public static async Task<int[]> Seeds(int start, int count, OfficialCardCatalog catalog, IReadOnlySet<string> wanted)
    {
        var byNumber = catalog.Cards.ToDictionary(c => c.CardNo);
        var marks = catalog.Cards.Where(c => wanted.Contains(c.CardNo)).ToDictionary(c => c.CardNo,
            c => (c.CardCategory, c.CardName, c.SubTitle, Legend: c.CardCategoryName == "传奇"));
        var sets = SealedSetCatalog.Available;
        var pools = new Dictionary<int, (string, string, string, bool Legend)[]>();
        // Rare signature pairs need a wider search even when only a few games are requested.
        var draws = Math.Min(int.MaxValue - start, Math.Max(count, 1000));
        for (var seed = start; seed < start + draws; seed++)
        {
            var options = MatchSessionOptions.ForSealed(sets[seed % sets.Count].SetCode, 3);
            var room = new MatchSession(MatchState.Create("sealed-submitted-opening") with { Seed = seed, SessionOptions = options },
                new CoreRuleEngine(), NoopMatchJournal.Instance);
            await room.EnsurePlayerAsync("alice", default);
            await room.EnsurePlayerAsync("bob", default);
            // A matching legend in the other player's pool cannot unlock a signature card.
            pools[seed] = new[] { "alice", "bob" }.SelectMany(player =>
            {
                var owned = room.SnapshotFor(player).SealedPool!.Pool.Select(c => byNumber[c.CardNo]).ToArray();
                return owned.Where(c => marks.ContainsKey(c.CardNo) && (!NeedsLegend(c)
                    || owned.Any(l => l.CardCategoryName == "传奇" && l.Hero == c.Hero)));
            }).Select(c => marks[c.CardNo]).Distinct().ToArray();
        }
        var weights = marks.Values.Distinct().ToDictionary(m => m, m => m.Legend ? 1000.0 : 1.0);
        var result = new int[count];
        for (var i = 0; i < count; i++)
        {
            var choice = pools.MaxBy(p => p.Value.Sum(m => weights[m]));
            result[i] = choice.Key;
            pools.Remove(choice.Key);
            foreach (var m in choice.Value) weights[m] *= m.Legend ? 0.01 : 0.5;
        }
        return result;
    }
}
