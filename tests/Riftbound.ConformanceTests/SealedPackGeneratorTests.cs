using System.Text.Json;
using Riftbound.Api;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class SealedPackGeneratorTests
{
    [Fact]
    public void SetsEndpointExposesOnlyEnabledConfiguredSets()
    {
        Assert.Equal(["OGN", "SFD", "UNL", "VEN", "RAD"], SealedEndpoints.ListSets().Select(set => set.SetCode));
        Assert.True(SealedSetCatalog.TryGet(" ogn ", out var origins));
        Assert.Equal("OGN(进阶补充包)", origins.BoosterProductCode);
    }

    [Theory]
    [InlineData("OGN")]
    [InlineData("SFD")]
    [InlineData("UNL")]
    [InlineData("VEN")]
    [InlineData("RAD")]
    public async Task VersionOnePreservesPhysicalPrintsSlotsAndDeterministicPrivatePool(string setCode)
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var original = Assert.IsType<SealedSetConfiguration>(SealedSetCatalog.ForVersion(1));
        var first = SealedPackGenerator.Generate(catalog, setCode, "private-seed-1", configuration: original);
        var second = SealedPackGenerator.Generate(catalog, setCode, "private-seed-1", configuration: original);
        Assert.Equal(JsonSerializer.Serialize(first), JsonSerializer.Serialize(second));
        var restored = JsonSerializer.Deserialize<SealedPoolGeneration>(JsonSerializer.Serialize(first));
        Assert.Equal(JsonSerializer.Serialize(first), JsonSerializer.Serialize(restored));
        Assert.Equal(1, first.ConfigurationVersion);
        Assert.Equal("cc8e9b4e5981846a06734f6d31f3a87a64586266e3470b8fe4e62d821344f42f", first.ConfigurationSha256);
        Assert.Equal(SealedPackGenerator.Version, first.GeneratorVersion);
        Assert.Equal(6, first.Packs.Count);
        // One row per pack from 7edfbd0d3. Keep the original separator, including UNL- and UNL·.
        var baseline = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "sealed-private-seed-1.json"));
        var packs = JsonSerializer.Deserialize<Dictionary<string, string[][]>>(baseline)![setCode];
        Assert.Equal(packs.Length, first.Packs.Count);
        (string Slot, bool Foil)[] slots = [
            .. Enumerable.Repeat(("common", false), 7),
            .. Enumerable.Repeat(("uncommon", false), 3),
            ("rare_or_better", true), ("rare_or_better", true), ("foil", true), ("rune_or_token", true)
        ];
        Assert.Equal(first.Pool.Keys.Order(StringComparer.Ordinal), first.Pool.Keys);
        var byNo = catalog.Cards.ToDictionary(card => card.CardNo, StringComparer.Ordinal);
        for (var i = 0; i < first.Packs.Count; i++)
        {
            var pack = first.Packs[i];
            var expected = packs[i].Select(suffix => setCode + suffix).ToArray();
            Assert.Equal(i + 1, pack.PackNumber);
            Assert.Equal(setCode, pack.SetCode);
            Assert.Equal(slots, pack.Cards.Select(card => (card.Slot, card.Foil)));
            Assert.Equal(expected, pack.Cards.Select(card => card.CardNo));
            Assert.Equal(expected[..^1], pack.PoolCardNos);
            Assert.All(pack.Cards, item =>
            {
                var card = byNo[item.CardNo];
                if (setCode == "UNL")
                {
                    Assert.True(item.CardNo.StartsWith("UNL-", StringComparison.Ordinal)
                        || item.CardNo.StartsWith("UNL·", StringComparison.Ordinal));
                    Assert.Contains("UNL(进阶补充包)", card.ProductCodeList);
                }
                else
                {
                    Assert.StartsWith(setCode + "·", item.CardNo);
                    if (setCode == "RAD")
                        Assert.DoesNotContain(item.CardNo, new[] { "RAD·SP1/005", "RAD·SP2/005", "RAD·SP3/005", "RAD·SP4/005", "RAD·SP5/005" });
                    else
                        Assert.Contains(setCode + "(进阶补充包)", card.ProductCodeList);
                }
            });
            var physical = pack.Cards.Select(card => byNo[card.CardNo]).ToArray();
            Assert.All(FunctionalUnitBuilder.Build(physical), unit => Assert.Single(unit.Cards));
        }
        Assert.Equal(78, first.Pool.Values.Sum());
        Assert.Equal(first.Pool.OrderBy(entry => entry.Key), first.Packs.SelectMany(pack => pack.PoolCardNos)
            .GroupBy(no => no).ToDictionary(group => group.Key, group => group.Count()).OrderBy(entry => entry.Key));
        Assert.NotEqual(JsonSerializer.Serialize(first.Packs), JsonSerializer.Serialize(
            SealedPackGenerator.Generate(catalog, setCode, "private-seed-2", configuration: original).Packs));
    }

    [Fact]
    public async Task EveryEnabledPhysicalPrintingLoadsAndHasAnImplementedBehavior()
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var completeCards = VendettaCardSources.GetOfficialCards().Concat(catalog.Cards)
            .GroupBy(card => card.CardNo, StringComparer.Ordinal)
            .Select(group => group.Last()).ToArray();
        var completeCatalog = catalog with { Total = completeCards.Length, Cards = completeCards };
        var play = CardBehaviorRegistry.GetAll().Select(definition => new ImplementedCardBehavior(
            definition.CardNo, definition.EffectKind, definition.DisplayName,
            CardBehaviorRegistry.TriggerEffectKinds(definition))).ToArray();
        var implemented = OfficialRuleDomainBehaviorCatalog.MergeWithNonPlayCardDomains(completeCards, play);
        var specs = BehaviorSpecCatalogBuilder.Build(completeCards, FunctionalUnitBuilder.Build(completeCards), implemented)
            .ToDictionary(spec => spec.CardNo, StringComparer.Ordinal);
        foreach (var set in SealedSetCatalog.Available)
        {
            var officialCandidates = SealedPackGenerator.EligibleCards(completeCatalog, set);
            var runtimeCandidates = SealedPackGenerator.EligibleCards(catalog, set);
            Assert.Equal(officialCandidates.Select(card => card.CardNo), runtimeCandidates.Select(card => card.CardNo));
            Assert.NotEmpty(runtimeCandidates);
            foreach (var card in runtimeCandidates)
            {
                Assert.True(PrintedCardFactory.TryCreate("sealed-card", "P1", card.CardNo, out var physical), card.CardNo);
                Assert.Equal(card.CardNo, physical.CardNo);
                if (card.CardCategoryName is "单位" or "英雄单位" or "专属单位" or "法术" or "专属法术" or "装备" or "专属装备")
                    Assert.True(CardBehaviorRegistry.TryGetByCardNo(card.CardNo, out _), card.CardNo);
                Assert.True(specs[card.CardNo].Status == BehaviorImplementationStatuses.Implemented,
                    $"{card.CardNo} {card.CardName}: {specs[card.CardNo].Status}");
            }
        }
    }

    [Fact]
    public async Task VendettaCandidateEntriesNotInItsSupplementalListComeFromExistingReviewedSources()
    {
        var runtime = await OfficialCardCatalog.LoadRuntimeAsync();
        var official = VendettaCardSources.GetOfficialCards();
        var original = await OfficialCardCatalog.LoadDefaultAsync();
        Assert.True(SealedSetCatalog.TryGet("VEN", out var set));
        var candidates = SealedPackGenerator.EligibleCards(new OfficialCardCatalog(
            official.First().CardNo, string.Empty, string.Empty, official.Count, official), set);
        var explicitlyAdmitted = VendettaCardSources.GetAdmittedCards().Select(card => card.CardNo)
            .ToHashSet(StringComparer.Ordinal);
        var missingFromSourceList = candidates.Where(card => !explicitlyAdmitted.Contains(card.CardNo)).ToArray();
        Assert.Equal(78, missingFromSourceList.Length);
        var originalNos = original.Cards.Select(card => card.CardNo).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(73, missingFromSourceList.Count(card => originalNos.Contains(card.CardNo)));
        var separatelyReviewed = ReviewedRuneCardSources.GetAll().Concat(ReviewedResourceLegendSources.GetPhysicalPrints())
            .Select(card => card.CardNo).ToHashSet(StringComparer.Ordinal);
        var missingFromOriginal = missingFromSourceList.Where(card => !originalNos.Contains(card.CardNo)).ToArray();
        Assert.Equal(["VEN·005", "VEN·006", "VEN·141", "VEN·190", "VEN·190*"],
            missingFromOriginal.Select(card => card.CardNo).Order(StringComparer.Ordinal));
        Assert.All(missingFromOriginal, card => Assert.Contains(card.CardNo, separatelyReviewed));
        Assert.All(missingFromSourceList, card => Assert.Contains(runtime.Cards, item => item.CardNo == card.CardNo));
    }

    [Fact]
    public async Task SpecialPrintingTargetsAreBackedByActualBoosterPrints()
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        Assert.True(SealedSetCatalog.TryGet("VEN", out var ven));
        Assert.Equal(["VEN·SP1", "VEN·SP2", "VEN·SP3", "VEN·SP4", "VEN·SP5", "VEN·SP6"], ven.SpecialAltArtCardNos);
        var venCandidates = SealedPackGenerator.EligibleCards(catalog, ven).ToDictionary(card => card.CardNo, StringComparer.Ordinal);
        foreach (var cardNo in ven.SpecialAltArtCardNos)
        {
            var card = venCandidates[cardNo];
            Assert.Equal("legacy_etching", card.ExtendRarity);
            Assert.Contains(ven.BoosterProductCode, card.ProductCodeList);
        }
        var zero = ven.Rates.AltArtPerPack with { Value = 0 };
        var forced = SealedPackGenerator.Generate(catalog, ven with { Rates = ven.Rates with {
            AltArtPerPack = zero,
            OvernumberedPerPack = zero,
            SpecialAltArtPerPack = ven.Rates.SpecialAltArtPerPack with { Value = 1 }
        }}, "forced-ven-special-alt-art");
        Assert.Equal(6, forced.Packs.Count);
        Assert.All(forced.Packs, pack => Assert.Contains(pack.Cards,
            card => ven.SpecialAltArtCardNos.Contains(card.CardNo, StringComparer.Ordinal)));

        Assert.True(SealedSetCatalog.TryGet("RAD", out var radiant));
        var forcedAltRune = SealedPackGenerator.Generate(catalog, radiant with { Rates = radiant.Rates with {
            AltRunePerPack = radiant.Rates.AltRunePerPack with { Value = 1 }
        }}, "forced-rad-alt-rune");
        Assert.Equal(78, forcedAltRune.Pool.Values.Sum());
        Assert.All(forcedAltRune.Packs, pack => Assert.Contains(
            Assert.Single(pack.Cards, card => card.Slot == "rune_or_token").CardNo,
            new[] { "RAD·R01a", "RAD·R02a", "RAD·R03a", "RAD·R04a", "RAD·R05a", "RAD·R06a" }));

        Assert.True(SealedSetCatalog.TryGet("UNL", out var unl));
        Assert.Equal(["UNL-238/219"], unl.UltimateCardNos);
        Assert.Equal(0.00025m, unl.Rates.UltimatePerPack.Value);
        Assert.Equal("project_assumption", unl.Rates.UltimatePerPack.SourceLevel);
        Assert.Equal(["RAD·184/167"], radiant.UltimateCardNos);
        Assert.Equal(0.00025m, radiant.Rates.UltimatePerPack.Value);
        Assert.Equal("official", radiant.Rates.UltimatePerPack.SourceLevel);
        Assert.Equal(["RAD·SP1/005", "RAD·SP2/005", "RAD·SP3/005", "RAD·SP5/005"], radiant.SpecialAltArtCardNos);
        Assert.Equal(0.072m, radiant.Rates.SpecialAltArtPerPack.Value);
        Assert.Equal(["RAD·SP4/005"], radiant.ExcludedCardNos);
        var official = catalog with { Cards = VendettaCardSources.GetOfficialCards().ToArray() };
        Assert.Contains(official.Cards, c => c.CardNo == "RAD·SP4/005");
        Assert.DoesNotContain(SealedPackGenerator.EligibleCards(official, radiant), c => c.CardNo == "RAD·SP4/005");
    }

    [Theory]
    [InlineData("UNL", "pack-7073", "UNL-238/219")]
    [InlineData("RAD", "pack-85495", "RAD·184/167")]
    [InlineData("RAD", "pack-28", "RAD·SP1/005")]
    [InlineData("RAD", "pack-196", "RAD·SP2/005")]
    [InlineData("RAD", "pack-34", "RAD·SP3/005")]
    [InlineData("RAD", "pack-1105", "RAD·SP5/005")]
    public async Task VersionTwoReservesOneRareSlotForTheRolledPrinting(string code, string seed, string expected)
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var generated = SealedPackGenerator.Generate(catalog, code, seed, 1);
        Assert.Equal(2, generated.ConfigurationVersion);
        Assert.Equal(SealedSetCatalog.Sha256, generated.ConfigurationSha256);
        Assert.True(SealedSetCatalog.TryGet(code, out var set));
        var cards = Assert.Single(generated.Packs).Cards;
        var replacement = Assert.Single(cards, c =>
            set.UltimateCardNos.Contains(c.CardNo) || set.SpecialAltArtCardNos.Contains(c.CardNo));
        Assert.Equal(expected, replacement.CardNo);
        Assert.Equal("rare_or_better", replacement.Slot);
        if (code == "RAD") Assert.Equal(replacement, cards[11]);
        Assert.DoesNotContain(cards, c => c.CardNo == "RAD·SP4/005");
        if (expected == "RAD·184/167") Assert.DoesNotContain(cards, c => c.CardNo == "RAD·164/167");
    }

    [Theory]
    [InlineData("UNL", "over-627", "UNL-238/219")]
    [InlineData("RAD", "over-7066", "RAD·184/167")]
    public async Task OrdinaryOvernumberedRollExcludesTheUltimate(string code, string seed, string ultimate)
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        Assert.True(SealedSetCatalog.TryGet(code, out var set));
        var zero = set.Rates.AltArtPerPack with { Value = 0 };
        var over = set with { Rates = set.Rates with {
            AltArtPerPack = zero, SpecialAltArtPerPack = zero, UltimatePerPack = zero, SignedFraction = zero,
            OvernumberedPerPack = set.Rates.OvernumberedPerPack with { Value = 1 }
        }};
        // With the old empty list this exact draw selected the ultimate as an ordinary overnumbered card.
        Assert.Contains(ultimate, SealedPackGenerator.Generate(catalog, over with { UltimateCardNos = [] }, seed, 1).Pool.Keys);
        var pack = Assert.Single(SealedPackGenerator.Generate(catalog, over, seed, 1).Packs);
        var byNo = catalog.Cards.ToDictionary(c => c.CardNo);
        var print = Assert.Single(pack.Cards, c => byNo[c.CardNo].ExtendRarity == "exalted_script");
        Assert.NotEqual(ultimate, print.CardNo);
    }

    [Theory]
    [InlineData("RAD", "collision-2106", "RAD·038/167", "RAD·SP1/005")]
    [InlineData("UNL", "collision-374950", "UNL-238/219", "UNL-147/219")]
    public async Task VersionTwoDoesNotRepeatAPrintingWithDifferentReminderText(
        string code, string seed, string kept, string excluded)
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var byNo = catalog.Cards.ToDictionary(c => c.CardNo);
        var collision = Assert.Single(SealedPackGenerator.Generate(catalog, code, seed, 1).Packs);
        Assert.Contains(kept, collision.PoolCardNos);
        Assert.DoesNotContain(excluded, collision.PoolCardNos);

        for (var i = 0; i < 64; i++)
        {
            var generated = SealedPackGenerator.Generate(catalog, code, $"distinct-{i}", 16);
            foreach (var pack in generated.Packs)
            {
                var cards = pack.Cards.Select(c => byNo[c.CardNo]);
                Assert.All(cards.GroupBy(c => (c.CardCategory, c.CardName, c.SubTitle)), group => Assert.Single(group));
            }
        }
    }

    [Fact]
    public async Task VersionTwoRollsOnceForASignatureAndKeepsTheSlotWhenNeitherClassIsAvailable()
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        Assert.True(SealedSetCatalog.TryGet("RAD", out var rad));
        var zero = rad.Rates.AltArtPerPack with { Value = 0 };
        // Two rare draws, one replacement roll, one signature roll, then one printing draw.
        var set = rad with
        {
            Booster = rad.Booster with { CommonSlots = 0, UncommonSlots = 0, FoilSlots = 0, RuneOrTokenSlots = 0 },
            Rates = rad.Rates with
            {
                EpicPerRareSlot = zero, LegendPerRareSlot = null, AltArtPerPack = zero,
                SpecialAltArtPerPack = zero, UltimatePerPack = zero, OvernumberedPerPack = zero with { Value = 1 }
            }
        };
        var byNo = catalog.Cards.ToDictionary(c => c.CardNo);
        string Printing(SealedPack pack) => byNo[pack.Cards[1].CardNo].ExtendRarity;
        var packs = SealedPackGenerator.Generate(catalog, set, "signature-0", 100).Packs;
        // With the configured 10% cutoff these are the exact hits, independent of candidate counts.
        Assert.Equal([5, 23, 27, 46, 54, 67, 76, 85, 89, 93],
            packs.Where(p => Printing(p) == "runemaster_mark").Select(p => p.PackNumber));

        SealedPack Without(decimal signed, params string[] unavailable)
        {
            var subset = set with
            {
                Rates = set.Rates with { SignedFraction = set.Rates.SignedFraction with { Value = signed } },
                ExcludedCardNos = [.. set.ExcludedCardNos!, .. byNo.Values
                    .Where(c => unavailable.Contains(c.ExtendRarity)).Select(c => c.CardNo)]
            };
            return Assert.Single(SealedPackGenerator.Generate(catalog, subset, "empty-printing", 1).Packs);
        }
        Assert.Equal("exalted_script", Printing(Without(1, "runemaster_mark")));
        Assert.Equal("runemaster_mark", Printing(Without(0, "exalted_script")));
        var original = set with { Rates = set.Rates with { OvernumberedPerPack = zero } };
        var unchanged = Assert.Single(SealedPackGenerator.Generate(catalog, original, "empty-printing", 1).Packs);
        Assert.Equal(unchanged.Cards, Without(1, "runemaster_mark", "exalted_script").Cards);
    }

    [Theory]
    [InlineData("legacy_etching")]
    [InlineData("exalted_script")]
    [InlineData("runemaster_mark")]
    public async Task RareSlotReplacementsKeepActualPrintingInsteadOfBaseCardNumber(string printing)
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        Assert.True(SealedSetCatalog.TryGet("OGN", out var set));
        var zero = set.Rates.AltArtPerPack with { Value = 0 };
        set = set with { Rates = set.Rates with {
            AltArtPerPack = zero with { Value = printing == "legacy_etching" ? 1 : 0 },
            OvernumberedPerPack = zero with { Value = printing == "legacy_etching" ? 0 : 1 },
            SignedFraction = zero with { Value = printing == "runemaster_mark" ? 1 : 0 }
        }};
        var generated = SealedPackGenerator.Generate(catalog, set, "forced-physical-print");
        var byNo = catalog.Cards.ToDictionary(card => card.CardNo, StringComparer.Ordinal);
        foreach (var pack in generated.Packs)
        {
            var replacement = Assert.Single(pack.Cards, item => byNo[item.CardNo].ExtendRarity == printing);
            Assert.Equal("rare_or_better", replacement.Slot);
            Assert.True(replacement.Foil);
            Assert.True(generated.Pool.ContainsKey(replacement.CardNo));
        }
    }

    [Fact]
    public async Task RareSlotEpicRateDoesNotAccidentallyIncludeUniformEpicsAndBothSlotsCanUpgrade()
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        Assert.True(SealedSetCatalog.TryGet("OGN", out var set));
        var zero = set.Rates.EpicPerRareSlot with { Value = 0 };
        var rates = set.Rates with { EpicPerRareSlot = zero, AltArtPerPack = zero, OvernumberedPerPack = zero };
        var byNo = catalog.Cards.ToDictionary(card => card.CardNo, StringComparer.Ordinal);
        foreach (var probability in new[] { 0m, 1m })
        {
            var generated = SealedPackGenerator.Generate(catalog, set with { Rates = rates with {
                EpicPerRareSlot = zero with { Value = probability }
            }}, "epic-boundaries");
            Assert.All(generated.Packs.SelectMany(pack => pack.Cards).Where(card => card.Slot == "rare_or_better"),
                card => Assert.Equal(probability == 0 ? "rune_shard" : "rune_core", byNo[card.CardNo].Rarity));
        }
    }

    [Fact]
    public async Task UnknownSetsAndEmptySeedsCannotGenerateAPubliclySelectedPool()
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        Assert.Throws<ArgumentException>(() => SealedPackGenerator.Generate(catalog, "unknown", "private-seed"));
        Assert.Throws<ArgumentException>(() => SealedPackGenerator.Generate(catalog, "OGN", " "));
    }

    [Fact]
    public void FrontendContractsUseStableWebNamesAndDoNotExposeGenerationSeed()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var pool = new SealedPoolDto("OGN", [new("OGN", [new("OGN·001/298", "common", false)])], [new("OGN·001/298", 1)]);
        var json = JsonSerializer.Serialize(pool, options);
        Assert.Contains("\"setCode\":\"OGN\"", json);
        Assert.Contains("\"cards\":[{\"cardNo\":", json);
        Assert.Contains("\"slot\":\"common\",\"foil\":false", json);
        Assert.DoesNotContain("seed", json, StringComparison.OrdinalIgnoreCase);
        var room = new PublicMatchDto("room", "P1", 1, 2, "waiting", DateTimeOffset.UnixEpoch);
        Assert.Equal(MatchFormats.Constructed, room.Format);
        Assert.Null(room.SetCode);
        Assert.Equal(1, room.BestOf);

        var choices = new[] { new SealedPackChoiceDto("OGN", 3), new SealedPackChoiceDto("SFD", 3) };
        var createJson = JsonSerializer.Serialize(new CreatePublicMatchOptionsDto(MatchFormats.Sealed, null, 1, choices), options);
        Assert.Contains("\"packs\":[{\"setCode\":\"OGN\",\"count\":3}", createJson);
        var projected = new PublicMatchDto("room", "P1", 1, 2, "waiting", DateTimeOffset.UnixEpoch,
            MatchFormats.Sealed, null, 1, choices);
        Assert.Contains("\"sealedPacks\":[{\"setCode\":\"OGN\",\"count\":3}",
            JsonSerializer.Serialize(projected, options));
    }
}
