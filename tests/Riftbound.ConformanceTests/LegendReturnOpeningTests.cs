using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class LegendReturnOpeningTests
{
    private const string Poro = "OGN·052/298";
    private const string Spider = "UNL-117/219";
    private const string Stairs = "OGN·276/298";
    private const string Hills = "OGN·297/298";

    [Theory]
    [InlineData("VEN·139", false)]
    [InlineData("VEN·189", true)]
    [InlineData("VEN·189*", true)]
    public async Task AkaliReturnsTheDuelParticipantAndReadiesItWhenEmpowered(string legendNo, bool empower)
    {
        var game = await BattlefieldOpening.Start($"akali-return-opening-{legendNo}", Stairs, Hills,
            p1Roles: (legendNo, "VEN·038"), p1MainCards: [Poro, Poro, Poro],
            catalog: await OfficialCardCatalog.LoadRuntimeAsync(),
            seed: BattlefieldOpening.EarlyDrawSeed);
        for (var round = 0; round < 30 && (Hand(game, Poro).Length < 2 || Runes(game).Length < 4); round++)
            await game.Round();

        var units = Hand(game, Poro).Take(2).ToArray();
        foreach (var unit in units)
            await PlayToBase(game, unit, Poro, 2);
        await game.Round();
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        if (empower)
        {
            var runes = Runes(game);
            var payment = runes.Take(3).Select(rune => $"TAP_RUNE:{rune.ObjectId}")
                .Append($"RECYCLE_RUNE:{runes[3].ObjectId}").ToArray();
            await game.Act("P1", new ActivateAbilityCommand(legend, "EMPOWER:0:0", [], payment));
            await game.PassResponses();
        }
        Assert.Equal(empower, game.State.CardObjects[legend].IsEmpowered);

        var field = game.Battlefield("P2", Hills);
        var other = game.Battlefield("P1", Stairs);
        await game.MoveToUncontrolledBattlefield(units[1], other);
        await game.PassResponses();
        const string ability = LegendActionAbilityCatalog.AkaliLegendAbilityId;
        Assert.Empty(LegendTargets(game, ability));

        await game.Act("P1", new MoveUnitCommand(units[0], "BASE", $"BATTLEFIELD:{field}"));
        Assert.Equal("P1", game.State.FocusPlayerId);
        Assert.Equal(units[0], Assert.Single(LegendTargets(game, ability)));
        await game.Act("P1", new LegendActCommand(legend, ability, [units[0]]));
        Assert.Equal(field, game.State.ObjectLocations[units[0]].BattlefieldObjectId);
        Assert.True(game.State.CardObjects[units[0]].IsExhausted);
        Assert.True(game.State.CardObjects[legend].IsExhausted);
        await game.RestoreFromJournal();
        await game.PassResponses();

        Assert.Equal("BASE", game.State.ObjectLocations[units[0]].Zone);
        Assert.Equal(other, game.State.ObjectLocations[units[1]].BattlefieldObjectId);
        Assert.Equal(!empower, game.State.CardObjects[units[0]].IsExhausted);
        await game.Replay();
    }

    [Fact]
    public async Task KhazixSpendsExperienceEarnedInPlayToMoveADormantFriendlyUnit()
    {
        var game = await BattlefieldOpening.Start("khazix-return-opening", Stairs, Hills,
            p1Roles: ("UNL-201/219", "UNL-119/219"),
            p1MainCards: [Spider, Spider, Spider]);
        for (var round = 0; round < 30 && (Hand(game, Spider).Length == 0
            || Runes(game).Length < 7 || !Runes(game).Any(rune => rune.Tags.Contains("COLOR:orange"))); round++)
            await game.Round();

        var spider = Hand(game, Spider).First();
        await PlayToBase(game, spider, Spider, 6, "orange");
        await game.Round();
        var baseUnit = await game.PlayUnitToBase();

        const string ability = LegendActionAbilityCatalog.KhazixLegendMoveAbilityId;
        Assert.Empty(LegendTargets(game, ability));
        var field = game.Battlefield("P2", Hills);
        await game.MoveToUncontrolledBattlefield(spider, field);
        await game.PassResponses();
        Assert.Equal(2, game.State.PlayerExperience["P1"]);
        Assert.True(game.State.CardObjects[spider].IsExhausted);
        Assert.Equal(spider, Assert.Single(LegendTargets(game, ability)));

        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        await game.Act("P1", new LegendActCommand(legend, ability, [spider], ["SPEND_EXPERIENCE:2"]));
        Assert.Equal(0, game.State.PlayerExperience["P1"]);
        Assert.True(game.State.CardObjects[legend].IsExhausted);
        Assert.Equal(field, game.State.ObjectLocations[spider].BattlefieldObjectId);
        await game.RestoreFromJournal();
        await game.PassResponses();

        Assert.Equal("BASE", game.State.ObjectLocations[spider].Zone);
        Assert.True(game.State.CardObjects[spider].IsExhausted);
        Assert.Equal("BASE", game.State.ObjectLocations[baseUnit].Zone);
        Assert.Contains(game.Events, evt => evt.Kind == "UNIT_MOVED_TO_BASE"
            && Equals(evt.Payload.GetValueOrDefault("targetObjectId"), spider));
        await game.Replay();
    }

    private static string[] Hand(BattlefieldOpening game, string cardNo) => game.State.PlayerZones["P1"].Hand
        .Where(id => game.State.CardObjects[id].CardNo == cardNo).ToArray();

    private static CardObjectState[] Runes(BattlefieldOpening game) => game.State.PlayerZones["P1"].Base
        .Select(id => game.State.CardObjects[id]).Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard))
        .ToArray();

    private static async Task PlayToBase(BattlefieldOpening game, string id, string cardNo, int mana, string? color = null)
    {
        var runes = Runes(game);
        var recycled = color is null ? null : runes.First(rune => rune.Tags.Contains($"COLOR:{color}")).ObjectId;
        var taps = runes.Where(rune => rune.ObjectId != recycled).Take(mana).Select(rune => $"TAP_RUNE:{rune.ObjectId}");
        var costs = recycled is null ? taps.ToArray() : [.. taps, $"RECYCLE_RUNE:{recycled}"];
        var play = new PlayCardCommand(id, cardNo, [], Destination: "BASE", OptionalCosts: costs);
        var quote = await game.Quote("P1", play);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act("P1", play);
        await game.PassResponses();
    }

    private static string[] LegendTargets(BattlefieldOpening game, string ability)
    {
        var candidate = game.PromptFor("P1").Candidates?.SingleOrDefault(option => option.Action == CommandTypes.LegendAct && option.Enabled);
        if (candidate is null)
            return [];
        var requirements = JsonSerializer.SerializeToElement(candidate.Metadata, JsonSerializerOptions.Web)
            .GetProperty("sourceRequirements").EnumerateArray();
        return requirements.Where(entry => entry.GetProperty("abilityId").GetString() == ability)
            .SelectMany(entry => entry.GetProperty("targetChoicesByIndex").GetProperty("0").EnumerateArray())
            .Select(choice => Assert.IsType<string>(choice.GetProperty("id").GetString())).ToArray();
    }
}
