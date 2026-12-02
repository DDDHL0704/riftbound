using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BaronNestOpeningTests
{
    [Fact]
    public async Task AUnitCanMoveFromAnOrdinaryBattlefieldToAnEnemyNest()
    {
        const string baronCard = "UNL-147/219", p1Field = "OGN·294/298", p2Field = "OGN·276/298";
        var game = await BattlefieldOpening.Start("baron-nest-movement-opening", p1Field, p2Field,
            p1Roles: ("UNL-201/219", "UNL-119/219"), p1MainCards: [baronCard, baronCard, baronCard]);
        for (var round = 0; round < 33 && (BaronInHand() is null || Runes().Length < 10); round++)
            await game.Round();

        var baron = Assert.IsType<string>(BaronInHand());
        var play = new PlayCardCommand(baron, baronCard, [], Destination: "BASE");
        var initialQuote = await game.Quote("P1", play);
        var cost = Assert.IsType<PlayCostBreakdownDto>(initialQuote.Cost);
        foreach (var rune in Runes().Take(cost.MissingMana))
            await game.Act("P1", new TapRuneCommand(rune.ObjectId));
        var recycle = Runes().Where(rune => rune.Tags.Contains("COLOR:purple", StringComparer.OrdinalIgnoreCase))
            .Take(cost.MissingPower).Select(rune => "RECYCLE_RUNE:" + rune.ObjectId).ToArray();
        play = play with { OptionalCosts = recycle };
        var quote = await game.Quote("P1", play);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act("P1", play);
        var nest = Assert.Single(game.State.BattlefieldStates.Keys, id =>
            game.State.CardObjects[id].TokenFactoryCardNo == P6TokenFactoryCatalog.BaronNestTokenCardNo);
        Assert.Equal(nest, game.State.ObjectLocations[baron].BattlefieldObjectId);
        await PassFocus();
        await game.PassResponses();
        Assert.Equal("P1", game.State.BattlefieldStates[nest].ControllerId);

        await game.Act("P1", new EndTurnCommand());
        var invader = await game.PlayUnitToBase("P2");
        await NextP2Turn();
        var origin = game.Battlefield("P2", p2Field);
        await game.MoveToUncontrolledBattlefield(invader, origin, "P2");
        await game.PassResponses();
        await NextP2Turn();

        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var moves = game.PromptFor("P2").Candidates!
            .Where(candidate => candidate.Action == CommandTypes.MoveUnit && candidate.Enabled)
            .SelectMany(candidate => JsonSerializer.SerializeToElement(candidate.Metadata, json)
                .GetProperty("sourceRequirements").EnumerateArray())
            .Where(move => move.GetProperty("sourceObjectId").GetString() == invader)
            .ToArray();
        var nestDestination = $"BATTLEFIELD:{nest}";
        Assert.DoesNotContain(moves.SelectMany(move => Destinations(move)),
            destination => destination == $"BATTLEFIELD:{game.Battlefield("P1", p1Field)}");
        var requirement = Assert.Single(moves, move => Destinations(move).Contains(nestDestination));
        var advertisedOrigin = requirement.GetProperty("origin").GetString();
        Assert.Equal($"BATTLEFIELD:{origin}", advertisedOrigin);
        var optionalCosts = requirement.GetProperty("requiredOptionalCosts").Deserialize<string[]>();
        Assert.Empty(optionalCosts!);

        await game.Act("P2", new MoveUnitCommand(invader, advertisedOrigin!, nestDestination, optionalCosts));
        Assert.Equal(nest, game.State.ObjectLocations[invader].BattlefieldObjectId);
        Assert.True(game.State.CardObjects[invader].IsAttacking);
        Assert.True(game.State.CardObjects[baron].IsDefending);
        await game.Replay();

        static IEnumerable<string?> Destinations(JsonElement move) => move.GetProperty("destinationChoices").EnumerateArray()
            .Select(choice => choice.GetProperty("id").GetString());

        string? BaronInHand() => game.State.PlayerZones["P1"].Hand.FirstOrDefault(id => game.State.CardObjects[id].CardNo == baronCard);

        CardObjectState[] Runes() => game.State.PlayerZones["P1"].Base.Select(id => game.State.CardObjects[id])
            .Where(card => card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        async Task NextP2Turn()
        {
            await game.Act("P2", new EndTurnCommand());
            await game.PassResponses();
            await game.Act("P1", new EndTurnCommand());
            await game.PassResponses();
        }

        async Task PassFocus()
        {
            while (game.State.FocusPlayerId is { } focused)
                await game.Act(focused, new PassFocusCommand());
        }
    }
}
