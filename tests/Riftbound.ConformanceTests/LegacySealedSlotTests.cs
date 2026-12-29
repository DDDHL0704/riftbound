using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class LegacySealedSlotTests
{
    private const string Slot = "legend_or_battlefield";
    private const string Announcement = "https://playriftbound.com/en-us/news/announcements/products-and-sets-into-2027/";

    // Exercise the new layout on real Origins prints. No Legacy print, foil pool
    // or production rate is inferred from the preview.
    private static SealedSetDefinition TestSet(decimal legendShare = 0.5m)
    {
        var origins = SealedSetCatalog.GetEnabled("OGN");
        var zero = new SealedSourceValue(0, "test", Announcement);
        return origins with
        {
            Enabled = false,
            Booster = origins.Booster with
            {
                CommonSlots = 6,
                LegendOrBattlefieldSlot = new(new(legendShare, "test", Announcement))
            },
            Rates = origins.Rates with { AltArtPerPack = zero, OvernumberedPerPack = zero }
        };
    }

    [Fact]
    public async Task DedicatedSlotUsesBasePrintsAndAddsOneUsableCardPerPack()
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var byNo = catalog.Cards.ToDictionary(card => card.CardNo);
        var set = TestSet();
        var generation = SealedPackGenerator.Generate(catalog, set, "private-seed-1");
        Assert.Equal(JsonSerializer.Serialize(generation), JsonSerializer.Serialize(
            SealedPackGenerator.Generate(catalog, set, generation.Seed)));
        Assert.Equal(78, generation.Pool.Values.Sum());
        foreach (var pack in generation.Packs)
        {
            Assert.Equal(14, pack.Cards.Count);
            Assert.Equal(6, pack.Cards.Count(c => c.Slot == "common"));
            var dedicated = Assert.Single(pack.Cards, c => c.Slot == Slot);
            Assert.False(dedicated.Foil);
            var physical = byNo[dedicated.CardNo];
            Assert.Equal("base_inscript", physical.ExtendRarity);
            Assert.True(physical.CardCategoryName is "传奇" or "战场");
            Assert.DoesNotContain(pack.Cards.Where(c => c.Slot is "common" or "uncommon" or "rare_or_better"),
                c => byNo[c.CardNo].CardCategoryName is "传奇" or "战场");
            Assert.Equal(pack.Cards.Where(c => c.Slot != "rune_or_token").Select(c => c.CardNo), pack.PoolCardNos);
            Assert.Contains(dedicated.CardNo, generation.Pool.Keys);
            Assert.All(FunctionalUnitBuilder.Build(pack.Cards.Select(c => byNo[c.CardNo]).ToArray()),
                unit => Assert.Single(unit.Cards));
        }
    }

    [Fact]
    public async Task CategorySequenceIsIndependentOfTheNumberOfAvailablePrints()
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var set = TestSet();
        var byNo = SealedPackGenerator.EligibleCards(catalog, set).ToDictionary(c => c.CardNo);
        string[] Categories(string thinCategory)
        {
            // Retain just one base print on one side, then swap which side is small.
            var excluded = byNo.Values.Where(c => c.CardCategoryName == thinCategory && c.ExtendRarity == "base_inscript")
                .Skip(1).Select(c => c.CardNo).ToArray();
            Assert.NotEmpty(excluded);
            var generated = SealedPackGenerator.Generate(catalog, set with { ExcludedCardNos = excluded },
                "uneven-category-pools", 100);
            return generated.Packs.Select(p => byNo[Assert.Single(p.Cards, c => c.Slot == Slot).CardNo].CardCategoryName).ToArray();
        }
        var categories = Categories("传奇");
        Assert.Equal(categories, Categories("战场"));
        Assert.InRange(categories.Count(c => c == "传奇"), 35, 65);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task OvernumbersReplaceOnlyNamedRareSlots(bool secondRareOnly, bool signed)
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var byNo = catalog.Cards.ToDictionary(c => c.CardNo);
        var set = TestSet(signed ? 1 : 0);
        var forced = set with
        {
            VariantOnlyInSecondRareSlot = secondRareOnly,
            Rates = set.Rates with
            {
                OvernumberedPerPack = set.Rates.OvernumberedPerPack with { Value = 1 },
                SignedFraction = set.Rates.SignedFraction with { Value = signed ? 1 : 0 }
            }
        };
        var packs = SealedPackGenerator.Generate(catalog, forced, "forced-overnumber", 20).Packs;
        var rareIndices = new HashSet<int>();
        foreach (var pack in packs)
        {
            var dedicated = byNo[Assert.Single(pack.Cards, c => c.Slot == Slot).CardNo];
            Assert.Equal(signed ? "传奇" : "战场", dedicated.CardCategoryName);
            Assert.Equal("base_inscript", dedicated.ExtendRarity);
            Assert.Equal(3, pack.Cards.Count(c => c.Slot == "uncommon"));
            var rare = pack.Cards.Where(c => c.Slot == "rare_or_better").ToArray();
            Assert.Equal(2, rare.Length);
            var upgrade = Assert.Single(rare, c => byNo[c.CardNo].ExtendRarity == (signed ? "runemaster_mark" : "exalted_script"));
            Assert.True(upgrade.Foil);
            Assert.Contains(upgrade.CardNo, pack.PoolCardNos);
            rareIndices.Add(Array.IndexOf(rare, upgrade));
        }
        Assert.Equal(secondRareOnly ? new[] { 1 } : [0, 1], rareIndices.Order());
    }

    [Fact]
    public async Task RestoredLayoutRequiresTheDeclaredSlotEvenWhenThePoolIsUnchanged()
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var set = TestSet();
        var generated = SealedPackGenerator.Generate(catalog, set, "restore-dedicated", 1);
        var pack = JsonSerializer.Deserialize<SealedPack>(JsonSerializer.Serialize(Assert.Single(generated.Packs)))!;
        Assert.True(SealedRoomPools.HasExpectedLayout(pack, set));
        Assert.False(SealedRoomPools.HasExpectedLayout(pack, SealedSetCatalog.GetEnabled("OGN")));
        var relabeled = pack with
        {
            Cards = pack.Cards.Select(c => c.Slot == Slot ? c with { Slot = "common" } : c).ToArray()
        };
        Assert.False(SealedRoomPools.HasExpectedLayout(relabeled, set));
    }

    [Fact]
    public async Task MixedGenerationChangesOnlyPacksUsingTheExplicitDefinition()
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var seed = new string('1', 64);
        var sfd = SealedSetCatalog.GetEnabled("SFD");
        var ven = SealedSetCatalog.GetEnabled("VEN");
        SealedPoolGeneration Mix(SealedSetDefinition middle) =>
            SealedRoomPools.GenerateMixed(catalog, [new("SFD", 2), new("OGN", 2), new("VEN", 2)], seed,
                new SealedSetConfiguration(SealedSetCatalog.Version, [sfd, middle with { Enabled = true }, ven]));
        var original = Mix(SealedSetCatalog.GetEnabled("OGN"));
        var mixed = Mix(TestSet());
        Assert.Equal(Enumerable.Range(1, 6), mixed.Packs.Select(p => p.PackNumber));
        Assert.Equal(["SFD", "SFD", "OGN", "OGN", "VEN", "VEN"], mixed.Packs.Select(p => p.SetCode));
        foreach (var pack in mixed.Packs)
        {
            if (pack.SetCode == "OGN") Assert.Single(pack.Cards, c => c.Slot == Slot);
            else Assert.Equal(original.Packs[pack.PackNumber - 1].Cards, pack.Cards);
        }
        Assert.Equal(mixed.Packs.SelectMany(p => p.PoolCardNos).CountBy(no => no).OrderBy(p => p.Key, StringComparer.Ordinal),
            mixed.Pool);
    }

    [Fact]
    public async Task DedicatedSlotIsNotEnabledInAnyRoom()
    {
        Assert.All(SealedSetCatalog.Available, set => Assert.Null(set.Booster.LegendOrBattlefieldSlot));
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        Assert.Throws<ArgumentException>(() => SealedPackGenerator.Generate(catalog, "LGC", "private-seed-1"));
        Assert.Throws<ArgumentException>(() => MatchSessionOptions.ForSealed("LGC"));
        Assert.Throws<ArgumentException>(() => MatchSessionOptions.ForSealed(
            [new SealedPackChoiceDto("OGN", 5), new SealedPackChoiceDto("LGC", 1)]));
    }
}
