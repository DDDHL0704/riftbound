using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class SpiderlingLocationOpeningTests
{
    [Fact]
    public async Task SpiderlingsCountOnlyVisibleFriendsAtTheirCurrentLocation()
    {
        const string spiderling = "VEN·097", homeCard = "OGN·276/298", awayCard = "OGN·297/298";
        var game = await BattlefieldOpening.Start("spiderling-location-opening", homeCard, awayCard,
            p1Roles: ("UNL-197/219", "UNL-149/219"), p1MainCards: [spiderling, spiderling, spiderling],
            catalog: await OfficialCardCatalog.LoadRuntimeAsync());
        for (var round = 0; round < 30 && (Hand().Length < 3 || ReadyRunes().Count < 6); round++)
            await game.Round();

        var spiders = Hand();
        Assert.Equal(3, spiders.Length);
        var home = game.Battlefield("P1", homeCard);
        var fieldSpider = spiders[0];
        var baseSpider = spiders[1];
        var hiddenSpider = spiders[2];
        foreach (var spider in spiders.Take(2))
            await Play(new PlayCardCommand(spider, spiderling, [], Destination: "BASE"), 3);
        Assert.Equal(2, Might(fieldSpider));
        Assert.Equal(2, Might(baseSpider));

        await game.Round();
        await game.MoveToUncontrolledBattlefield(fieldSpider, home);
        await game.PassResponses();
        Assert.Equal(1, Might(fieldSpider));
        Assert.Equal(1, Might(baseSpider));

        var destination = $"BATTLEFIELD:{home}";
        var rune = ReadyRunes()[0].Id;
        await game.Act("P1", new HideCardCommand(hiddenSpider, spiderling, destination,
            ["STANDBY_A", $"RECYCLE_RUNE:{rune}"]));
        Assert.True(game.State.CardObjects[hiddenSpider].IsFaceDown);
        Assert.Equal(1, Might(fieldSpider));
        Assert.Equal(1, Might(baseSpider));

        await game.Round();
        var quote = await Play(new PlayCardCommand(hiddenSpider, spiderling, [], Destination: destination), 0);
        Assert.Equal(0, quote.Cost!.Mana);
        Assert.False(game.State.CardObjects[hiddenSpider].IsFaceDown);
        Assert.Equal(2, Might(fieldSpider));
        Assert.Equal(2, Might(hiddenSpider));
        Assert.Equal(1, Might(baseSpider));
        await game.Act("P1", new MoveUnitCommand(baseSpider, "BASE", destination));
        Assert.All(spiders, spider => Assert.Equal(3, Might(spider)));
        await game.Replay();

        string[] Hand() => game.State.PlayerZones["P1"].Hand
            .Where(id => game.State.CardObjects[id].CardNo == spiderling).ToArray();

        IReadOnlyList<ActionPromptChoiceDto> ReadyRunes() => game.PromptFor("P1").Candidates!
            .SingleOrDefault(candidate => candidate.Enabled && candidate.Action == CommandTypes.TapRune)?.Sources ?? [];

        int Might(string id) => JsonSerializer.SerializeToElement(game.SnapshotFor("P1"),
                new JsonSerializerOptions(JsonSerializerDefaults.Web))
            .GetProperty("players").GetProperty("P1").GetProperty("objects").GetProperty(id)
            .GetProperty("effectivePower").GetInt32();

        async Task<PlayCostQuoteDto> Play(PlayCardCommand command, int mana)
        {
            var taps = ReadyRunes().Take(mana).Select(rune => $"TAP_RUNE:{rune.Id}").ToArray();
            command = command with { OptionalCosts = taps };
            var quote = await game.Quote("P1", command);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act("P1", command);
            await game.PassResponses();
            return quote;
        }
    }
}
