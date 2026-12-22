using Riftbound.CardCatalog;
using Riftbound.Engine;
using Xunit;
using Xunit.Abstractions;

namespace Riftbound.ConformanceTests;

public sealed class PassDraftTests(ITestOutputHelper output)
{
    [Fact]
    public async Task PreflightEnabledSets()
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var main = PassDeck.Current.StandaloneMain;
        var tables = Environment.GetEnvironmentVariable("RIFT_DRAFT_SAMPLE") == "1" ? 10000 : 3;
        foreach (var set in SealedSetCatalog.Available)
        {
            var sets = Enumerable.Repeat(set.SetCode, 4).ToArray();
            var rejected = 0;
            for (var seed = 1; seed <= tables; seed++)
                if (!PassDraft.Deal(catalog, seed, sets, 0).Playable(main)) rejected++;
            output.WriteLine($"{set.SetCode} rejected {rejected}/{tables}");
            if (tables == 3) Assert.Equal(0, rejected);
        }
    }

    [Fact]
    public async Task SimultaneousPicksPassOnlyAfterBothConfirmAndKeepEverySlot()
    {
        Assert.Equal(1, PassDraft.PassTo(0, 1, 3));
        Assert.Equal(2, PassDraft.PassTo(0, 2, 3));
        Assert.Equal(0, PassDraft.PassTo(2, 3, 3));
        Assert.Equal(1, PassDraft.PassTo(2, 4, 3));
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        string[] sets = ["OGN", "SFD", "OGN", "RAD"];
        var draft = PassDraft.Deal(catalog, 32, sets, 2);
        Assert.True(draft.Playable(PassDeck.Current.StandaloneMain));
        Assert.False(draft.Playable(new HashSet<string>()));
        for (var hand = 1; hand <= 52; hand++)
        {
            Assert.Equal(hand, draft.Number);
            var a = draft.Hand(0);
            var b = draft.Hand(1);
            Assert.Equal(14 - draft.InPack, a.Length);
            Assert.Equal(a.Length, b.Length);
            Assert.Empty(a.Intersect(b));
            Assert.All(a.Concat(b), id => Assert.StartsWith(sets[draft.Round - 1], draft.Cards[id].CardNo));
            var cards = a.Select(id => draft.Cards[id]).ToArray();
            Assert.Equal(cards.OrderBy(c => c.CardNo, StringComparer.Ordinal).ThenBy(c => c.Foil), cards);
            var first = draft.CopyId(0);
            var last = draft.CopyId(b.Length - 1);
            Assert.Null(draft.Confirm(0, draft.CopyId(a.Length), 2 * hand + 1));
            var waiting = draft.Confirm(0, first, 2 * hand + 1)!;
            Assert.Equal(2 * hand, waiting.HandStartTick);
            Assert.Equal(b, waiting.Hand(1));
            Assert.Null(waiting.Confirm(0, first, 2 * hand + 2));
            var next = waiting.Confirm(1, last, 2 * hand + 2)!;
            var reverse = draft.Confirm(1, last, 2 * hand + 1)!.Confirm(0, first, 2 * hand + 2)!;
            Assert.Equal(MatchStateHasher.HashValue(next), MatchStateHasher.HashValue(reverse));
            if (draft.InPack < 13)
            {
                Assert.Equal(b[..^1], next.Hand(0));
                Assert.Equal(a[1..], next.Hand(1));
            }
            draft = next;
        }
        Assert.True(draft.Complete);
        Assert.True(PassDraft.ValidPicks(draft.Picks));
        Assert.False(PassDraft.ValidPicks([draft.Picks[1], draft.Picks[0]]));
        Assert.False(PassDraft.ValidPicks([draft.Picks[0], draft.Picks[0]]));
        Assert.All(draft.Picks, picked => Assert.Equal(52, picked.Length));
        Assert.Equal(Enumerable.Range(0, 104), draft.Picks.SelectMany(p => p).Order());
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public async Task OnlyTheMinimumNumberOfTraitsForTwentyFiveIsAllowed(int traits)
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var stats = PassDeck.Current;
        var colors = catalog.Cards.Where(c => stats.StandaloneMain.Contains(c.CardNo))
            .GroupBy(DraftMainDeck.ColorMask).Where(g => int.IsPow2(g.Key)).Take(traits)
            .Select(g => g.First().CardNo).ToArray();
        var selected = Enumerable.Range(0, 25).Select(i => colors[i % traits]).ToArray();
        var preview = stats.Count(selected, false);
        Assert.Equal(3, preview.TraitLimit);
        Assert.Equal(traits == 3, preview.MaxMainDeckCount == 25);
        Assert.Equal(new PassDeckSize(traits, 25), stats.Count(selected, true));

        var counts = selected.CountBy(no => no).ToDictionary();
        var pool = new SealedPoolGeneration("OGN", "", SealedSetCatalog.Version, SealedSetCatalog.Sha256,
            PassDraft.Version, [], counts);
        var context = SealedRoomPools.DeckContext(MatchSessionOptions.ForSealed("OGN", null, 3, true), pool);
        var first = DraftMainDeck.ColorMask(catalog.Cards.First(c => c.CardNo == colors[0]));
        var rune = catalog.Cards.First(c => SealedDeckRules.IsBasicRune(c) && DraftMainDeck.ColorMask(c) == first);
        var deck = new OfficialDecklist("", "", selected, Enumerable.Repeat(rune.CardNo, 12).ToArray(),
            [SealedDeckRules.BlankBattlefieldCardNo]);
        Assert.True(OfficialDeckValidator.Validate(deck, catalog, OfficialDeckFormat.Sealed, context).IsValid);
        Assert.Equal(traits == 3, OfficialDeckValidator.Validate(deck, catalog, OfficialDeckFormat.Sealed, new(counts, 3)).IsValid);
    }

    [Fact]
    public async Task SignatureUnitsAndEquipmentRequireAMatchingOwnedLegend()
    {
        var cards = (await OfficialCardCatalog.LoadRuntimeAsync()).Cards;
        var signature = cards.First(c => c.CardCategoryName is "专属单位" or "专属装备"
            && cards.Any(l => l.CardCategoryName == "传奇" && l.Hero == c.Hero));
        var legend = cards.First(l => l.CardCategoryName == "传奇" && l.Hero == signature.Hero);
        var stats = PassDeck.Current;
        Assert.Equal(0, stats.Count([signature.CardNo], false).MaxMainDeckCount);
        Assert.Equal(2, stats.Count([legend.CardNo, signature.CardNo, signature.CardNo], false).MaxMainDeckCount);
        Assert.Equal(1, stats.Count([cards.First(c => c.CardCategoryName == "专属法术").CardNo], false).MaxMainDeckCount);
    }
}
