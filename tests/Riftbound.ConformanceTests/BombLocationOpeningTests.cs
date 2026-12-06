using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BombLocationOpeningTests
{
    private const string Legend = "RAD·141/167";
    private const string Champion = "RAD·112/167";
    private const string PrecisionBomb = "RAD·096/167";
    private const string Unit = "OGN·018/298";
    private const string Stairs = "OGN·276/298";
    private const string Hills = "OGN·297/298";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrecisionBombUsesSeparateChoicesForMovementAndEquipment(bool returnToBase)
    {
        var game = await BattlefieldOpening.Start($"precision-bomb-opening-{returnToBase}", Stairs, Hills,
            p1Roles: (Legend, Champion), p1MainCards: [Unit, Unit, Unit, PrecisionBomb, PrecisionBomb, PrecisionBomb],
            catalog: await OfficialCardCatalog.LoadRuntimeAsync());
        for (var round = 0; round < 30 && (InHand(game, Unit) is null || InHand(game, PrecisionBomb) is null
            || ReadyRunes(game).Length < 5 || !ReadyRunes(game).Any(rune => rune.Tags.Contains("COLOR:purple"))); round++)
            await game.Round();

        var unit = Assert.IsType<string>(InHand(game, Unit));
        await Play(game, new PlayCardCommand(unit, Unit, [], Destination: "BASE"), 3);
        await game.PassResponses();
        await game.Round();

        var home = game.Battlefield("P1", Stairs);
        var away = game.Battlefield("P2", Hills);
        if (returnToBase)
        {
            await game.MoveToUncontrolledBattlefield(unit, home);
            await game.PassResponses();
        }

        var source = Assert.IsType<string>(InHand(game, PrecisionBomb));
        var movementDestination = returnToBase ? "BASE:P1" : $"BATTLEFIELD:{home}";
        var requirement = Requirement(game, CommandTypes.PlayCard, "sourceObjectId", source);
        Assert.Contains(Ids(requirement.GetProperty("destinationChoicesByTargetObjectId").GetProperty(unit)), id => id == movementDestination);
        Assert.Contains(Ids(requirement.GetProperty("targetChoicesByIndex").GetProperty("1")), id => id == away);
        await Play(game, new PlayCardCommand(source, PrecisionBomb, [unit, away], Destination: movementDestination), 3, "purple");
        Assert.Empty(Bombs(game));
        await game.RestoreFromJournal();
        await game.PassResponses();

        Assert.Equal(returnToBase ? "BASE" : "BATTLEFIELD", game.State.ObjectLocations[unit].Zone);
        Assert.Equal(returnToBase ? null : home, game.State.ObjectLocations[unit].BattlefieldObjectId);
        AssertBombAt(game, away);
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ZiggsPaysBeforeTheBombEntersTheSelectedBattlefield(bool away)
    {
        var game = await BattlefieldOpening.Start($"ziggs-bomb-opening-{away}", Stairs, Hills,
            p1Roles: (Legend, Champion), catalog: await OfficialCardCatalog.LoadRuntimeAsync());
        while (ReadyRunes(game).Length < 2)
            await game.Round();

        var runes = ReadyRunes(game);
        await game.Act("P1", new TapRuneCommand(runes[0].ObjectId));
        await game.Act("P1", new RecycleRuneCommand(runes[1].ObjectId));
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        var homeField = game.Battlefield("P1", Stairs);
        var awayField = game.Battlefield("P2", Hills);
        const string ability = LegendActionAbilityCatalog.ZiggsLegendAbilityId;
        var requirement = Requirement(game, CommandTypes.LegendAct, "abilityId", ability);
        Assert.Equal(new[] { homeField, awayField }.Order(StringComparer.Ordinal),
            Ids(requirement.GetProperty("targetChoicesByIndex").GetProperty("0")).Order(StringComparer.Ordinal));

        var destination = away ? awayField : homeField;
        await game.Act("P1", new LegendActCommand(legend, ability, [destination], ["SPEND_MANA:1"]));
        Assert.True(game.State.CardObjects[legend].IsExhausted);
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        Assert.Empty(Bombs(game));
        await game.PassResponses();
        AssertBombAt(game, destination);
        await game.Replay();
    }

    private static JsonElement Requirement(BattlefieldOpening game, string action, string key, string value)
    {
        var candidate = Assert.Single(game.PromptFor("P1").Candidates!, row => row.Enabled && row.Action == action);
        var metadata = JsonSerializer.SerializeToElement(candidate.Metadata, JsonSerializerOptions.Web);
        return Assert.Single(metadata.GetProperty("sourceRequirements").EnumerateArray(),
            row => row.GetProperty(key).GetString() == value);
    }

    private static IEnumerable<string> Ids(JsonElement choices) =>
        choices.EnumerateArray().Select(row => row.GetProperty("id").GetString()!);

    private static IEnumerable<CardObjectState> Bombs(BattlefieldOpening game) =>
        game.State.CardObjects.Values.Where(card => card.TokenFactoryCardNo == P6TokenFactoryCatalog.BombTokenCardNo);

    private static void AssertBombAt(BattlefieldOpening game, string field)
    {
        var bomb = Assert.Single(Bombs(game));
        Assert.Equal(new ObjectLocationState("P1", "BATTLEFIELD", field), game.State.ObjectLocations[bomb.ObjectId]);
        Assert.Contains(CardEquipmentKeywordNames.Deploy, bomb.Tags);
    }

    private static string? InHand(BattlefieldOpening game, string cardNo) =>
        game.State.PlayerZones["P1"].Hand.FirstOrDefault(id => game.State.CardObjects[id].CardNo == cardNo);

    private static CardObjectState[] ReadyRunes(BattlefieldOpening game) =>
        game.State.PlayerZones["P1"].Base.Select(id => game.State.CardObjects[id])
            .Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

    private static async Task Play(BattlefieldOpening game, PlayCardCommand play, int mana, string? color = null)
    {
        var runes = ReadyRunes(game);
        var recycle = color is null ? null : runes.First(rune => rune.Tags.Contains($"COLOR:{color}")).ObjectId;
        var taps = runes.Where(rune => rune.ObjectId != recycle).Take(mana).Select(rune => $"TAP_RUNE:{rune.ObjectId}");
        string[] costs = recycle is null ? [.. taps] : [.. taps, $"RECYCLE_RUNE:{recycle}"];
        play = play with { OptionalCosts = costs };
        var quote = await game.Quote("P1", play);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act("P1", play);
    }
}
