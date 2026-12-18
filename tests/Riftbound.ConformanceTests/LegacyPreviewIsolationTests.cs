using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class LegacyPreviewIsolationTests
{
    [Fact]
    public async Task PreviewPrintsAreAbsentFromRuntimeAndSealedSets()
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        Assert.DoesNotContain(catalog.Cards, card => card.CardNo.StartsWith("LGC", StringComparison.OrdinalIgnoreCase));
        Assert.False(SealedSetCatalog.TryGet("LGC", out _));
    }

    [Fact]
    public async Task SubmittingOnePreviewCardIsRejectedWithoutChangingTheRoom()
    {
        const OfficialDeckFormat format = OfficialDeckFormat.ChinaStandard20260724;
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var deck = PreconstructedDeckCatalog.Build(catalog, format).First().Decklist;
        var valid = new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck, deck.RuneDeck, deck.Battlefields);
        var main = deck.MainDeck.ToArray();
        main[Array.FindIndex(main, no => no != deck.ChampionCardNo)] = "LGC·041/239";
        var initial = MatchReplayInitialStateBuilder.FromSeats("legacy-preview",
            new Dictionary<string, string> { ["P1"] = "P1", ["P2"] = "P2" }) with { SessionOptions = new(false, format) };
        var session = new MatchSession(initial, new CoreRuleEngine(), NoopMatchJournal.Instance);
        ValueTask<ResolutionResult> Submit(string id, SubmitDeckCommand command) =>
            session.SubmitDeckAsync("P1", id, command, JsonSerializer.SerializeToElement(command, JsonSerializerOptions.Web), default);

        var before = MatchStateHasher.Hash(initial);
        var rejected = await Submit("preview", valid with { MainDeck = main });
        Assert.False(rejected.Accepted);
        Assert.Equal(ErrorCodes.InvalidDeck, rejected.ErrorCode);
        Assert.Contains("未知牌号", rejected.ErrorMessage);
        Assert.Equal(before, MatchStateHasher.Hash(rejected.State));
        var accepted = await Submit("original", valid);
        Assert.True(accepted.Accepted, accepted.ErrorMessage);
    }
}
