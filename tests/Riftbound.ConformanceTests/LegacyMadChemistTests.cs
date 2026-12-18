using Riftbound.CardCatalog;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

internal static class MadChemistPreview
{
    internal const string Original = "LGC·205/239", Alternate = "LGC·252/239";

    // fest-13.jpg shows both prints. Keep the physical number on the source
    // while sharing the same end-step condition, target and counter instruction.
    internal static readonly UnitEventAbilitySpec Skill = new(TurnDeathScope.FriendlyTokenEnd,
        MightCounterRules.PutOnFriendly, 1, SourceInLegendZone: true);

    internal static TurnDeathScope Open() => new((Original, Skill), (Alternate, Skill));

    internal static async Task<OfficialCard> Print(string no)
    {
        var preview = await OfficialCardCatalogLoader.LoadFromFileAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "lgc.en-US.json"));
        return Assert.Single(preview.Cards, c => c.CardNo == no);
    }
}

public sealed class LegacyMadChemistTests
{
    [Fact]
    public async Task BothPrintsShareOneReviewedSkillOnlyInThePreviewScope()
    {
        var original = await MadChemistPreview.Print(MadChemistPreview.Original);
        var alternate = await MadChemistPreview.Print(MadChemistPreview.Alternate);
        var unit = Assert.Single(FunctionalUnitBuilder.Build([original, alternate]));
        Assert.Equal("Mad Chemist", unit.Name);
        Assert.Equal("传奇", unit.Category);
        Assert.NotEqual(original.FrontImage, alternate.FrontImage);
        Assert.Null(TurnDeathScope.Current);
        using (var preview = MadChemistPreview.Open())
        {
            Assert.All(unit.Cards, card =>
            {
                Assert.Equal("Singed", card.Hero);
                Assert.Equal("At the end of each turn, if a friendly token died this turn → Put a +1 [Might] counter on a friendly unit.", card.CardEffect);
                Assert.Same(MadChemistPreview.Skill, preview.Find(card.CardNo));
            });
        }
        Assert.Null(TurnDeathScope.Current);
    }

    [Theory]
    [InlineData(MadChemistPreview.Original)]
    [InlineData(MadChemistPreview.Alternate)]
    public async Task PreviewScopeCannotAdmitEitherLegendToRuntimeConstructedOrSealed(string print)
    {
        using var preview = MadChemistPreview.Open();
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        Assert.DoesNotContain(catalog.Cards, card => card.CardNo == print);
        Assert.False(PrintedCardFactory.TryCreate("LEGEND", "P1", print, out _));
        Assert.False(CardBehaviorRegistry.TryGetByCardNo(print, out _));

        const OfficialDeckFormat format = OfficialDeckFormat.ChinaStandard20260724;
        var constructed = PreconstructedDeckCatalog.Build(catalog, format).First().Decklist;
        Assert.True(OfficialDeckValidator.Validate(constructed, catalog, format).IsValid);
        var pool = SealedPackGenerator.Generate(catalog, "OGN", "private-seed-1");
        var sealedDeck = await SealedSubmittedOpeningTests.Deck(pool, withLegend: false, withChampion: false);
        foreach (var result in new[]
        {
            OfficialDeckValidator.Validate(constructed with { LegendCardNo = print }, catalog, format),
            OfficialDeckValidator.Validate(sealedDeck with { LegendCardNo = print }, catalog,
                OfficialDeckFormat.Sealed, new(pool.Pool, 1))
        })
        {
            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.Contains("传奇牌编号中有未知牌号", StringComparison.Ordinal));
        }
    }
}
