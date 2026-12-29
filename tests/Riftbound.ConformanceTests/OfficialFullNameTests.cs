using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Game = Riftbound.ConformanceTests.VenEmpowerCanonicalOpeningTests.CanonicalGame;

namespace Riftbound.ConformanceTests;

public sealed class OfficialFullNameTests
{
    private const string Pirate = "OGN·193/298", Alternate = "OGN·193a/298", Captain = "OGN·162/298";

    private static OfficialDecklist Deck(params string[] champions)
        => new("OGN·267/298", Pirate, [.. champions, .. Enumerable.Repeat("VEN·097", 40 - champions.Length)],
            [.. Enumerable.Repeat("OGN·166/298", 12)], ["OGN·294/298", "OGN·295/298", "OGN·296/298"]);

    [Fact]
    public async Task ThreePiratesAndThreeCaptainsCanEnterTheSameMatch()
    {
        var deck = Deck(Pirate, Pirate, Pirate, Captain, Captain, Captain);
        var game = new Game(MatchReplayInitialStateBuilder.FromSeats("FULL-NAME",
            new Dictionary<string, string> { ["P1"] = "P1", ["P2"] = "P2" }));
        foreach (var player in new[] { "P1", "P2" })
            await game.Act(player, new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
                deck.MainDeck, deck.RuneDeck, deck.Battlefields));
        await game.Act("P1", new ReadyCommand());
        await game.Act("P2", new ReadyCommand());
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task AlternatePiratesCountTogetherIncludingTheSelectedChampionAndSideboard()
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var four = Deck(Pirate, Pirate, Alternate, Alternate);
        var error = Assert.Single(OfficialDeckValidator.Validate(four, catalog).Errors);
        Assert.Contains("厄运小姐 - 海盗", error);
        var three = Deck(Pirate, Pirate, Alternate);
        Assert.Empty(CityOpeningRules.RegisteredSideboardErrors(three, [Captain, Captain, Captain], catalog, OfficialDeckFormat.CoreRules));
        foreach (var printing in new[] { Alternate, "T1S·004/005" })
            Assert.Equal(error, Assert.Single(CityOpeningRules.RegisteredSideboardErrors(three, [printing], catalog, OfficialDeckFormat.CoreRules)));
    }
}
