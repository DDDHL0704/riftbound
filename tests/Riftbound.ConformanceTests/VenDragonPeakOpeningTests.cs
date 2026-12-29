using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class VenDragonPeakOpeningTests
{
    [Fact]
    public async Task ThePeakOffersASeparateFeeToPlayADragonBeforeItIsControlled()
    {
        const string peak = "VEN·157", dragon = "OGN·131/298";
        var game = await BattlefieldOpening.Start("dragon-peak-opening", "OGN·294/298", peak,
            p1Roles: ("UNL-201/219", "UNL-119/219"), p1MainCards: [dragon, dragon, dragon]);
        var field = game.Battlefield("P2", peak);
        for (var round = 0; round < 33 && (Dragon() is null || Runes().Length < 8); round++)
            await game.Round();

        var unit = Assert.IsType<string>(Dragon());
        Assert.Null(game.State.BattlefieldStates[field].ControllerId);
        var destination = $"BATTLEFIELD:{field}";
        var fee = $"BATTLEFIELD_UNIT_PLAY:{field}";
        var ready = Runes();
        var payment = ready.Take(5).Select(id => $"TAP_RUNE:{id}").ToArray();
        var recycle = ready.Skip(5).Take(2).Select(id => $"RECYCLE_RUNE:{id}").ToArray();

        var ordinary = new PlayCardCommand(unit, dragon, [], OptionalCosts: payment, Destination: "BASE");
        var ordinaryQuote = await game.Quote("P1", ordinary);
        Assert.True(ordinaryQuote.CanPay, ordinaryQuote.Message);
        Assert.Equal(0, ordinaryQuote.Cost!.GenericPower);
        Assert.False((await game.Quote("P1", ordinary with { Destination = destination })).CanPay);

        var action = Assert.Single(game.PromptFor("P1").Candidates!,
            candidate => candidate.Enabled && candidate.Action == CommandTypes.PlayCard);
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var sources = JsonSerializer.SerializeToElement(action.Metadata, json).GetProperty("sourceRequirements");
        var source = Assert.Single(sources.EnumerateArray(), row => row.GetProperty("sourceObjectId").GetString() == unit);
        Assert.Contains(source.GetProperty("destinationChoices").EnumerateArray(), row => row.GetProperty("id").GetString() == destination);
        Assert.Contains(source.GetProperty("optionalCostChoices").EnumerateArray(), row => row.GetProperty("id").GetString() == fee);

        var play = ordinary with { Destination = destination, OptionalCosts = [fee, ..payment, ..recycle] };
        var quote = await game.Quote("P1", play);
        Assert.True(quote.CanPay, quote.Message);
        Assert.Equal(2, quote.Cost!.GenericPower);
        Assert.Equal(ordinaryQuote.Cost.Mana, quote.Cost.Mana);
        await game.Act("P1", play);
        Assert.Equal(field, game.State.ObjectLocations[unit].BattlefieldObjectId);
        Assert.True(game.State.CardObjects[unit].IsExhausted);
        var paid = Assert.Single(game.LatestEvents, evt => evt.Kind == "COST_PAID");
        Assert.Equal(2, Assert.IsType<int>(paid.Payload["power"]));
        Assert.All(ready.Skip(5).Take(2), id => Assert.DoesNotContain(id, game.State.PlayerZones["P1"].Base));
        while (game.State.FocusPlayerId is { } focus)
            await game.Act(focus, new PassFocusCommand());
        await game.PassResponses();
        Assert.Equal("P1", game.State.BattlefieldStates[field].ControllerId);
        await game.ReplayWithColdRestarts();

        string? Dragon() => game.State.PlayerZones["P1"].Hand.FirstOrDefault(id => game.State.CardObjects[id].CardNo == dragon);
        string[] Runes() => game.State.PlayerZones["P1"].Base.Where(id => !game.State.CardObjects[id].IsExhausted
            && game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();
    }
}
