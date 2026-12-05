using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class GarenConquestOpeningTests
{
    private const string Legend = "OGS·023/024";
    private const string Poro = "OGN·210/298";
    private const string Envoy = "UNL-092/219";
    private const string Home = "OGN·276/298";
    private const string Away = "OGN·294/298";

    [Theory]
    [InlineData("BASE", 0)]
    [InlineData("OTHER_BATTLEFIELD", 0)]
    [InlineData("SAME_BATTLEFIELD", 2)]
    public async Task GarenDrawsAfterResponsesOnlyWithFourUnitsAtTheConqueredBattlefield(string fourthUnit, int draws)
    {
        var game = await BattlefieldOpening.Start($"garen-conquest-opening-{fourthUnit}", Home, Away,
            p1Roles: (Legend, "OGS·007/024"), p1MainCards: [Poro, Poro, Poro, Envoy, Envoy, Envoy]);
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        Assert.Equal(Legend, game.State.CardObjects[legend].CardNo);

        // Prepare all four units before either player can earn points from Hold.
        for (var round = 0; round < 32 && (UnitsInHand().Length < 4 || ReadyRunes().Length < 8); round++)
            await game.Round();
        var units = UnitsInHand().Take(4).ToArray();
        Assert.Equal(4, units.Length);
        foreach (var unit in units)
        {
            var play = new PlayCardCommand(unit, game.State.CardObjects[unit].CardNo!, [], Destination: "BASE",
                OptionalCosts: ReadyRunes().Take(2).Select(id => $"TAP_RUNE:{id}").ToArray());
            var quote = await game.Quote("P1", play);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act("P1", play);
            await game.PassResponses();
        }
        await game.Round();

        var home = game.Battlefield("P1", Home);
        var away = game.Battlefield("P2", Away);
        if (fourthUnit == "OTHER_BATTLEFIELD")
        {
            await game.MoveToUncontrolledBattlefield(units[3], away);
            await game.PassResponses();
        }
        Assert.Equal(fourthUnit == "OTHER_BATTLEFIELD" ? away : null,
            game.State.ObjectLocations[units[3]].BattlefieldObjectId);

        var hand = game.State.PlayerZones["P1"].Hand.ToArray();
        var deck = game.State.PlayerZones["P1"].MainDeck.ToArray();
        Assert.True(deck.Length >= 2);
        var moving = draws > 0 ? units : units.Take(3).ToArray();
        var eventCount = game.Events.Count();
        await game.Act("P1", new MoveUnitCommand(moving[0], "BASE", $"BATTLEFIELD:{home}", SourceObjectIds: moving));
        while (game.State.FocusPlayerId is { } focus)
            await game.Act(focus, new PassFocusCommand());

        Assert.Equal(home, Assert.Single(game.Events.Skip(eventCount), e => e.Kind == "BATTLEFIELD_CONQUERED")
            .Payload["battlefieldObjectId"]);
        Assert.Equal("P1", game.State.BattlefieldStates[home].ControllerId);
        Assert.All(moving, id => Assert.Equal(home, game.State.ObjectLocations[id].BattlefieldObjectId));
        Assert.Equal(hand, game.State.PlayerZones["P1"].Hand);
        if (draws > 0)
        {
            var skill = Assert.Single(game.State.StackItems, item => item.SourceObjectId == legend);
            var context = Assert.IsType<LegendConquestDrawOrigin>(skill.LegendConquest?.Draw);
            Assert.Equal(home, context.Battlefield.ObjectId);
            Assert.Equal(moving.Order(), context.CountedUnits.Select(unit => unit.Unit.ObjectId).Order());
            await game.RestoreFromJournal();
            await game.Act(Assert.IsType<string>(game.State.PriorityPlayerId), new PassPriorityCommand());
            Assert.Equal(hand, game.State.PlayerZones["P1"].Hand);
        }
        else
        {
            Assert.DoesNotContain(game.State.StackItems, item => item.SourceObjectId == legend);
        }
        await game.PassResponses();

        Assert.Equal(hand.Concat(deck.Take(draws)), game.State.PlayerZones["P1"].Hand);
        Assert.Equal(deck.Skip(draws), game.State.PlayerZones["P1"].MainDeck);
        var drawEvents = game.Events.Skip(eventCount).Where(e => e.Kind == "CARD_DRAWN");
        Assert.Equal(draws, drawEvents.Sum(e => Assert.IsType<int>(e.Payload["count"])));
        await game.Replay();

        string[] UnitsInHand() => game.State.PlayerZones["P1"].Hand
            .Where(id => game.State.CardObjects[id].CardNo is Poro or Envoy).ToArray();

        string[] ReadyRunes() => game.State.PlayerZones["P1"].Base.Where(id =>
            !game.State.CardObjects[id].IsExhausted && game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();
    }
}
