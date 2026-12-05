using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class JarvanDeploymentOpeningTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private const string Legend = "RAD·155/167";
    private const string Hero = "RAD·091/167";
    private const string AlternateHero = "RAD·091a/167";
    private const string Standard = "RAD·156/167";
    private const string Poro = "OGN·210/298";
    private const string Stairs = "OGN·276/298";
    private const string Hills = "OGN·297/298";

    [Fact]
    public async Task JarvanGrantsSwiftFromBaseDuringAnotherUnitsSpellDuel()
    {
        var game = await Open("jarvan-base-deployment-opening", Hero);
        var hero = Assert.Single(game.State.PlayerZones["P1"].ChampionZone);
        var gear = Hand(game, Standard).First();
        var ally = Hand(game, Poro).First();
        await Play(game, ally, Poro, "BASE", 2);
        await game.PassResponses();
        await game.Round();
        await Play(game, hero, Hero, "BASE", 4, "orange");
        await game.PassResponses();
        await game.Round();

        var field = game.Battlefield("P1", Stairs);
        await game.Act("P1", new MoveUnitCommand(ally, "BASE", $"BATTLEFIELD:{field}"));
        Assert.Equal(TimingStates.SpellDuelOpen, game.State.TimingState);
        Assert.Equal("BASE", game.State.ObjectLocations[hero].Zone);
        await Play(game, gear, Standard, $"BATTLEFIELD:{field}", 2, "orange");
        Assert.Equal(field, game.State.ObjectLocations[gear].BattlefieldObjectId);
        var optional = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(0, optional.RequiredCount);
        await game.Act("P1", new ChooseCardsCommand(optional.ChoiceId, optional.ChoiceWindow, []));
        await game.PassResponses();
        Assert.Equal("BASE", game.State.ObjectLocations[hero].Zone);
        await game.Replay();
    }

    [Theory]
    [InlineData(Hero, true)]
    [InlineData(Hero, false)]
    [InlineData(AlternateHero, true)]
    public async Task JarvanGrantsSwiftButHisConquestCountsOnlyDeploymentEquipmentHere(string printing, bool sameBattlefield)
    {
        var game = await Open($"jarvan-deployment-opening-{printing}-{sameBattlefield}", printing);
        var hero = Assert.Single(game.State.PlayerZones["P1"].ChampionZone);
        var gear = Hand(game, Standard).First();
        await Play(game, hero, printing, "BASE", 4, "orange");
        await game.PassResponses();
        await game.Round();

        var field = game.Battlefield("P1", Stairs);
        var equipmentField = sameBattlefield ? field : game.Battlefield("P2", Hills);
        await game.Act("P1", new MoveUnitCommand(hero, "BASE", $"BATTLEFIELD:{field}"));
        Assert.Equal(TimingStates.SpellDuelOpen, game.State.TimingState);
        var play = Assert.Single(game.PromptFor("P1").Candidates!, candidate =>
            candidate.Action == CommandTypes.PlayCard && candidate.Enabled);
        var requirement = Assert.Single(JsonSerializer.SerializeToElement(play.Metadata, WebJson)
            .GetProperty("sourceRequirements").EnumerateArray(), row => row.GetProperty("sourceObjectId").GetString() == gear);
        var destinations = requirement.GetProperty("destinationChoices").EnumerateArray()
            .Select(choice => choice.GetProperty("id").GetString()).ToArray();
        Assert.Contains($"BATTLEFIELD:{field}", destinations);
        Assert.Contains($"BATTLEFIELD:{game.Battlefield("P2", Hills)}", destinations);
        Assert.DoesNotContain("BASE", destinations);
        await Play(game, gear, Standard, $"BATTLEFIELD:{equipmentField}", 2, "orange");
        Assert.Equal(equipmentField, game.State.ObjectLocations[gear].BattlefieldObjectId);
        if (game.State.PendingCardChoice is { } optional)
        {
            Assert.Equal(0, optional.RequiredCount);
            await game.Act("P1", new ChooseCardsCommand(optional.ChoiceId, optional.ChoiceWindow, []));
        }
        await game.PassResponses();

        var nextRune = game.State.PlayerZones["P1"].RuneDeck.First();
        while (game.State.FocusPlayerId is { } focus)
            await game.Act(focus, new PassFocusCommand());
        Assert.Equal("P1", game.State.BattlefieldStates[field].ControllerId);
        Assert.Contains(nextRune, game.State.PlayerZones["P1"].RuneDeck);
        var earned = game.State.StackItems.Where(item => item.SourceObjectId == hero && item.ConquestSource is not null).ToArray();
        if (sameBattlefield)
            Assert.True(Assert.Single(earned).ConquestSource!.HadRequiredFriendlyEquipmentHere);
        else
            Assert.Empty(earned);

        await game.PassResponses();
        Assert.Equal(sameBattlefield, game.State.PlayerZones["P1"].Base.Contains(nextRune));
        if (sameBattlefield)
            Assert.True(game.State.CardObjects[nextRune].IsExhausted);
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThePrinceMovesTheChosenUnitToTheCapturedDeploymentBattlefield(bool deployAtHome)
    {
        var game = await Open($"jarvan-legend-deployment-opening-{deployAtHome}", Hero);
        var gear = Hand(game, Standard).First();
        var ally = Hand(game, Poro).First();
        await Play(game, ally, Poro, "BASE", 2);
        await game.PassResponses();
        await game.Round();

        var field = deployAtHome ? game.Battlefield("P1", Stairs) : game.Battlefield("P2", Hills);
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        await game.Act("P1", new RecycleRuneCommand(Runes(game).First(rune => rune.Tags.Contains("COLOR:orange")).ObjectId));
        await Play(game, gear, Standard, $"BATTLEFIELD:{field}", 2, "orange");
        Assert.Equal(field, game.State.ObjectLocations[gear].BattlefieldObjectId);
        Assert.Equal("BASE", game.State.ObjectLocations[ally].Zone);
        Assert.False(game.State.CardObjects[legend].IsExhausted);
        Assert.Equal(1, game.State.RunePools["P1"].TotalPower);

        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(0, choice.RequiredCount);
        var prompt = Assert.Single(game.PromptFor("P1").Candidates!, candidate =>
            candidate.Action == CommandTypes.ChooseCards && candidate.Enabled);
        Assert.Equal(ally, Assert.Single(Assert.Single(prompt.SelectionSteps!).Choices).Id);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [ally]));
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        Assert.Equal(1, payment.PowerCost);
        Assert.False(game.State.CardObjects[legend].IsExhausted);
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["PAY"]));
        Assert.True(game.State.CardObjects[legend].IsExhausted);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        Assert.Equal("BASE", game.State.ObjectLocations[ally].Zone);
        Assert.Equal(field, Assert.Single(game.State.StackItems).UnitEvent!.DeploymentBattlefield!.ObjectId);

        await game.RestoreFromJournal();
        await game.PassResponses();
        Assert.Equal(field, game.State.ObjectLocations[ally].BattlefieldObjectId);
        Assert.False(game.State.CardObjects[ally].IsExhausted);
        await game.Replay();
    }

    private static async Task<BattlefieldOpening> Open(string room, string hero)
    {
        var game = await BattlefieldOpening.Start(room, Stairs, Hills, p1Roles: (Legend, hero),
            p1MainCards: [Standard, Standard, Standard, Poro, Poro, Poro],
            catalog: await OfficialCardCatalog.LoadRuntimeAsync());
        for (var round = 0; round < 30 && (Hand(game, Standard).Length == 0 || Hand(game, Poro).Length == 0
            || Runes(game).Length < 6 || Runes(game).Count(rune => rune.Tags.Contains("COLOR:orange")) < 2); round++)
            await game.Round();
        return game;
    }

    private static string[] Hand(BattlefieldOpening game, string cardNo) => game.State.PlayerZones["P1"].Hand
        .Where(id => game.State.CardObjects[id].CardNo == cardNo).ToArray();

    private static CardObjectState[] Runes(BattlefieldOpening game) => game.State.PlayerZones["P1"].Base
        .Select(id => game.State.CardObjects[id]).Where(rune => !rune.IsExhausted && rune.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

    private static async Task Play(BattlefieldOpening game, string id, string cardNo, string destination, int mana, string? trait = null)
    {
        var runes = Runes(game);
        var recycled = trait is null ? null : runes.First(rune => rune.Tags.Contains($"COLOR:{trait}")).ObjectId;
        var taps = runes.Where(rune => rune.ObjectId != recycled).Take(mana).Select(rune => $"TAP_RUNE:{rune.ObjectId}");
        var costs = recycled is null ? taps.ToArray() : [.. taps, $"RECYCLE_RUNE:{recycled}"];
        var command = new PlayCardCommand(id, cardNo, [], Destination: destination, OptionalCosts: costs);
        var quote = await game.Quote("P1", command);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act("P1", command);
    }
}
