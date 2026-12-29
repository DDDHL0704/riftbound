using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class PlayQuoteBoundaryTests
{
    private static Driver Open(MatchState state, string spell, int mana, int power)
        => new(Put(state, "SPELL", spell, "P1", "HAND") with {
            RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(mana, power) } });

    private static JsonElement Row(Driver game)
    {
        var play = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Enabled && c.Action == CommandTypes.PlayCard);
        var rows = JsonSerializer.SerializeToElement(play.Metadata!["sourceRequirements"], JsonSerializerOptions.Web);
        return Assert.Single(rows.EnumerateArray(), row => row.GetProperty("sourceObjectId").GetString() == "SPELL");
    }

    private static void HasTap(JsonElement row, int total)
    {
        Assert.Contains(row.GetProperty("paymentResourceChoices").EnumerateArray(),
            choice => choice.GetProperty("id").GetString() == "TAP_RUNE:R");
        Assert.Equal(total, row.GetProperty("availableManaWithPaymentResources").GetInt32());
    }

    private static async Task PayWithLastTap(Driver game, PlayCardCommand play, int mana)
    {
        var row = Row(game);
        await Reject(game.State, "P1", play);
        HasTap(row, mana);
        var paid = play with { OptionalCosts = [..play.OptionalCosts!, "TAP_RUNE:R"] };
        var quote = new CoreRuleEngine().PreviewPlayCard(game.State, "P1", PlayCostPreviewTests.Request(game.State, paid));
        Assert.True(quote.CanPay, quote.Message);
        Assert.Equal(mana, quote.Cost!.Mana);
        await game.PlayQuoted("P1", paid);
        Assert.True(game.State.CardObjects["R"].IsExhausted);
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        await game.Top();
        await game.Replay();
    }

    [Fact]
    public async Task SpireReducesOnlyTheEchoWhenNeitherExecutionChoseIrelia()
    {
        const string card = "SFD·034/221";
        var state = Put(Create("SFD·211/221"), "I", "SFD·141/221", "P1", "BASE");
        var game = Open(Put(state, "R", "OGN·089/298", "P1", "BASE"), card, 2, 0);
        var play = new PlayCardCommand("SPELL", card, ["ALLY"], OptionalCosts: ["ECHO"],
            RepeatChoices: [new("", ["ENEMY"])]);
        var discounted = play with { RepeatChoices = [new("", ["I"])] };
        var quote = new CoreRuleEngine().PreviewPlayCard(game.State, "P1", PlayCostPreviewTests.Request(game.State, discounted));
        Assert.True(quote.CanPay, quote.Message);
        Assert.Equal(2, quote.Cost!.Mana);
        await PayWithLastTap(game, play, 3);
        foreach (var id in new[] { "ALLY", "ENEMY" })
            Assert.Equal(state.CardObjects[id].Power + 2, game.State.CardObjects[id].Power);
    }

    [Fact]
    public async Task ShipMonkeyCanPayBothConquestHasteAndBoon()
    {
        const string card = "SFD·098/221";
        var state = ConquestLifecycleRegressionTests.State("RAD·162/167", 0);
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["UNIT"] = OfficialGarenConquestBattlefieldCountTests.Printed("UNIT", "OGN·219/298", "P1") } };
        var game = Open(Put(state, "R", "OGN·089/298", "P1", "BASE"), card, 3, 2);
        await game.Act("P1", new MoveUnitCommand("UNIT", "BASE", "BATTLEFIELD:BF", []));
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PassFocusCommand());
        await game.Top();
        await PayWithLastTap(game, new("SPELL", card, [],
            OptionalCosts: [HasteOptionalCostNames.HasteReady, "SPEND_MANA:1"]), 4);
        Assert.False(game.State.CardObjects["SPELL"].IsExhausted);
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["SPELL"].Tags);
    }

    [Fact]
    public async Task PairNeedsOneTargetThatActuallyReducesItsPrice()
    {
        const string card = "SFD·196/221";
        var state = Put(Create(), "I", "SFD·141/221", "P1", "BASE");
        var game = Open(state, card, 0, 1);
        var pairs = Row(game).GetProperty("legalTargetSelections").Deserialize<string[][]>()!;
        Assert.NotEmpty(pairs);
        Assert.All(pairs, pair => Assert.Contains("I", pair));
        await Reject(game.State, "P1", new PlayCardCommand("SPELL", card, ["ALLY", "ENEMY"]));
        await game.PlayQuoted("P1", new("SPELL", card, ["I", "ENEMY"]));
        await game.Top();
        await game.Replay();
    }

    [Fact]
    public async Task LoyaltyWithAPoroInTheGraveyardAlsoOffersTheLastTapForTheOtherUnit()
    {
        const string card = "UNL-168/219";
        var state = Put(Create(), "PORO", "SFD·069/221", "P1", "GRAVEYARD");
        state = Put(state, "REAR", "OGN·010/298", "P1", "GRAVEYARD");
        var game = Open(Put(state, "R", "OGN·089/298", "P1", "BASE"), card, 1, 1);
        HasTap(Row(game), 2);
        await game.PlayQuoted("P1", new("SPELL", card, ["REAR"], OptionalCosts: ["TAP_RUNE:R"]));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("REAR", "OGN·010/298", []));
        await game.Replay();
    }

    [Fact]
    public async Task LoyaltyOffersATapWhenOnlyTheDiscountedTargetCanBePaidFor()
    {
        const string card = "UNL-168/219";
        var state = Put(Create(), "PORO", "SFD·069/221", "P1", "GRAVEYARD");
        state = Put(state, "REAR", "OGN·010/298", "P1", "GRAVEYARD");
        state = Put(state, "HELM", "VEN·045", "P2", "BASE");
        var game = Open(Put(state, "R", "OGN·089/298", "P1", "BASE"), card, 0, 1);
        var row = Row(game);
        await Reject(game.State, "P1", new PlayCardCommand("SPELL", card, ["REAR"], OptionalCosts: ["TAP_RUNE:R"]));
        await game.PlayQuoted("P1", new("SPELL", card, ["PORO"], OptionalCosts: ["TAP_RUNE:R"]));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("PORO", "SFD·069/221", []));
        await game.Replay();
        HasTap(row, 1);
        Assert.Equal(["PORO"], Assert.Single(row.GetProperty("legalTargetSelections").Deserialize<string[][]>()!));
    }

    [Fact]
    public async Task TombCountsAChosenFriendlyUnitEvenWhenTheNumberIsUnbounded()
    {
        const string card = "OGN·153/298";
        var state = RadUnitEffectTestFixture.Place(Create("VEN·164"), "ALLY", "P1", "BATTLEFIELD", "BF");
        var ally = state.CardObjects["ALLY"];
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["ALLY"] = ally with { Tags = [..ally.Tags, CardObjectTags.Boon], IsExhausted = true } } };
        var game = Open(state, card, 5, 1);
        Assert.Equal(0, Row(game).GetProperty("minimumPrintedPowerShortfall").GetInt32());
        await game.PlayQuoted("P1", new("SPELL", card, ["ALLY"]));
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        await game.Top();
        Assert.False(game.State.CardObjects["ALLY"].IsExhausted);
        await game.Replay();
    }

    [Fact]
    public async Task BothEchoCostsTogetherNeedOneMoreTap()
    {
        const string card = "SFD·080/221";
        var state = Put(Create(), "GATE", "SFD·078/221", "P1", "BASE");
        var game = Open(Put(state, "R", "OGN·089/298", "P1", "BASE"), card, 2, 4);
        await game.Act("P1", new ActivateAbilityCommand("GATE", P4ActivatedAbilityCatalog.NextSpellEchoAbilityId, []));
        await game.Top();
        HasTap(Row(game), 3);
        await game.PlayQuoted("P1", new("SPELL", card, ["ALLY"], OptionalCosts: ["ECHO", "ECHO:GRANTED:1", "TAP_RUNE:R"],
            RepeatChoices: [new("", ["ENEMY"]), new("", ["ALLY"])]));
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        await game.Top();
        Assert.Equal(2, game.State.CardObjects["ALLY"].Damage);
        await game.Replay();
    }

    [Fact]
    public async Task ReducingPowerInsteadOfManaStillOffersATap()
    {
        const string card = "VEN·012";
        var state = Put(Create(), "I", "SFD·141/221", "P1", "BASE");
        var game = Open(Put(state, "R", "OGN·089/298", "P1", "BASE"), card, 2, 0);
        var row = Row(game);
        HasTap(row, 3);
        var choice = row.GetProperty("optionalCostChoices").EnumerateArray().Select(c => c.GetProperty("id").GetString()!)
            .Single(id => id.StartsWith("TARGETED_SPELL_REDUCTION:", StringComparison.Ordinal) && id.EndsWith(":POWER", StringComparison.Ordinal));
        await game.PlayQuoted("P1", new("SPELL", card, ["I"], OptionalCosts: [choice, "TAP_RUNE:R"]));
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        await game.Top();
        await game.Replay();
    }
}
