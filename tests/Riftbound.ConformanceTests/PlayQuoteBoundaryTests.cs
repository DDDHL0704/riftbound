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
    public async Task BeatdownWithoutABoonUsesIreliasTargetDiscount()
    {
        const string card = "OGN·146/298";
        var state = Put(Create(), "I", "SFD·141/221", "P1", "BASE");
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["I"] = state.CardObjects["I"] with { IsExhausted = true } } };
        var game = Open(state, card, 1, 0);
        var row = Row(game);
        Assert.Equal(1, row.GetProperty("minimumManaCost").GetInt32());
        await game.PlayQuoted("P1", new("SPELL", card, ["I"]));
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        await game.Top();
        Assert.False(game.State.CardObjects["I"].IsExhausted);
        await game.Replay();
    }

    [Fact]
    public async Task FreeChronobreakCanRecycleARuneForItsVariableCost()
    {
        const string card = "RAD·140/167";
        var state = Put(Create(), "DRAKE", "OGN·031/298", "P1", "HAND");
        var game = Open(Put(state, "R", "OGN·089/298", "P1", "BASE"), card, 6, 1);
        await game.Act("P1", new PlayCardCommand("DRAKE", "OGN·031/298", []));
        while (game.State.StackItems.Count > 0) await game.Top();
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        Assert.Contains(Row(game).GetProperty("paymentResourceChoices").EnumerateArray(),
            choice => choice.GetProperty("id").GetString() == "RECYCLE_RUNE:R");
        await game.PlayQuoted("P1", new("SPELL", card, [], OptionalCosts: ["RECYCLE_RUNE:R", "ADDITIONAL_POWER:1"]));
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        Assert.Contains("R", game.State.PlayerZones["P1"].RuneDeck);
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
    public async Task PairCanBeSelectedBeforeItsDiscountIsConfirmed()
    {
        const string card = "SFD·196/221";
        var state = Put(Create(), "I", "SFD·141/221", "P1", "BASE");
        var game = Open(state, card, 0, 1);
        var pairs = Row(game).GetProperty("legalTargetSelections").Deserialize<string[][]>()!;
        Assert.NotEmpty(pairs);
        Assert.Contains(pairs, pair => pair.SequenceEqual(["ALLY", "ENEMY"]));
        Assert.Contains(pairs, pair => pair.SequenceEqual(["I", "ENEMY"]));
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
        var choices = row.GetProperty("legalTargetSelections").Deserialize<string[][]>()!;
        Assert.Equal(2, row.GetProperty("targetPayment").GetProperty("discountByTargetObjectId")
            .GetProperty("PORO").GetProperty("mana").GetInt32());
        Assert.Contains(choices, pair => pair.SequenceEqual(["PORO"]));
        Assert.Contains(choices, pair => pair.SequenceEqual(["REAR"]));
    }

    [Fact]
    public async Task TombCountsAChosenFriendlyUnitEvenWhenTheNumberIsUnbounded()
    {
        const string card = "OGN·153/298";
        var state = RadUnitEffectTestFixture.Place(Create("VEN·164"), "ALLY", "P1", "BATTLEFIELD", "BF");
        for (var i = 1; i < 12; i++)
            state = Put(state, $"A{i}", "OGN·219/298", "P1", "BASE");
        var cards = new Dictionary<string, CardObjectState>(state.CardObjects);
        foreach (var id in state.PlayerZones["P1"].Base.Append("ALLY"))
            cards[id] = cards[id] with { Tags = [..cards[id].Tags, CardObjectTags.Boon], IsExhausted = true };
        state = state with { CardObjects = cards };
        var game = Open(state, card, 5, 1);
        Assert.True(CardBehaviorRegistry.TryGetByCardNo(card, out var spell));
        var calls = 0;
        ActionPromptBuilder.PlayCardLegalTargetSelections(game.State, "P1", spell, "SPELL", (_, tax) =>
        {
            calls++;
            return ActionPromptBuilder.CanCoverMinimumPlayCost(game.State, "P1", spell, "SPELL", ward: tax);
        });
        Assert.Equal(1, calls);
        var row = Row(game);
        Assert.Equal(12, row.GetProperty("targetChoicesByIndex").GetProperty("0").GetArrayLength());
        Assert.Equal(0, row.GetProperty("minimumPrintedPowerShortfall").GetInt32());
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

    [Fact]
    public async Task StageCanPayEchoWithoutExhaustingSeraphineAndThreeUnits()
    {
        const string spell = "UNL-061/219";
        var state = Put(Create("SFD·211/221"), "SINGER", "RAD·151/167", "P1", "LEGEND");
        foreach (var id in new[] { "A", "B" }) state = Put(state, id, "OGN·219/298", "P1", "BASE");
        foreach (var id in new[] { "R", "R2" }) state = Put(state, id, "OGN·089/298", "P1", "BASE");
        var game = Open(state, spell, 1, 0);
        var row = Row(game);
        HasTap(row, 3);
        Assert.Contains(row.GetProperty("paymentResourceChoices").EnumerateArray(), c => c.GetProperty("id").GetString() == "TAP_RUNE:R2");
        Assert.Contains(row.GetProperty("optionalCostChoices").EnumerateArray(), c => c.GetProperty("id").GetString() == "ECHO");
        var command = new PlayCardCommand("SPELL", spell, [], OptionalCosts: ["ECHO", "TAP_RUNE:R", "TAP_RUNE:R2"]);
        var quote = new CoreRuleEngine().PreviewPlayCard(game.State, "P1", PlayCostPreviewTests.Request(game.State, command));
        Assert.Equal(3, quote.Cost!.Mana);
        await game.PlayQuoted("P1", command);
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        Assert.All(new[] { "R", "R2" }, id => Assert.True(game.State.CardObjects[id].IsExhausted));
        Assert.All(new[] { "SINGER", "A", "B", "ALLY" }, id => Assert.False(game.State.CardObjects[id].IsExhausted));
        await game.Top();
        Assert.Equal(2, game.State.PlayerZones["P1"].Hand.Count);
        await game.Replay();
    }

    [Fact]
    public async Task OneBlueRuneCanFundBellowsAndEchoWithIreliaAndEzreal()
    {
        const string card = "SFD·080/221";
        var state = Put(Create(), "I", "SFD·141/221", "P1", "BASE");
        state = Put(state, "EZREAL", "SFD·149/221", "P1", "BASE");
        var game = Open(Put(state, "R", "UNL-R03", "P1", "BASE"), card, 0, 0);
        var row = Row(game);
        var options = row.GetProperty("optionalCostChoices").EnumerateArray().Select(c => c.GetProperty("id").GetString()!).ToArray();
        var pay = row.GetProperty("paymentResourceChoices").EnumerateArray().Select(c => c.GetProperty("id").GetString()!).ToArray();
        Assert.Contains("ECHO", options);
        var ezreal = Assert.Single(options, id => id.EndsWith(":ECHO:POWER-blue", StringComparison.Ordinal));
        var irelia = Assert.Single(options, id => id.StartsWith("TARGETED_SPELL_REDUCTION:", StringComparison.Ordinal)
            && id.EndsWith(":MANA", StringComparison.Ordinal));
        Assert.Contains("TAP_RUNE:R", pay);
        Assert.Contains("RECYCLE_RUNE:R", pay);
        var command = new PlayCardCommand("SPELL", card, ["I"], OptionalCosts: ["ECHO", ezreal, irelia, "TAP_RUNE:R", "RECYCLE_RUNE:R"],
            RepeatChoices: [new("", ["ENEMY"])]);
        var quote = new CoreRuleEngine().PreviewPlayCard(game.State, "P1", PlayCostPreviewTests.Request(game.State, command));
        Assert.True(quote.CanPay, quote.Message);
        Assert.Equal(1, quote.Cost!.Mana);
        Assert.Equal(1, quote.Cost.PowerByTrait[RuneTrait.Blue]);
        await game.PlayQuoted("P1", command);
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        Assert.Contains("R", game.State.PlayerZones["P1"].RuneDeck);
        await game.Top();
        await game.Replay();
    }

    [Fact]
    public async Task ScorchedEarthElsewhereDoesNotUseIreliasDiscount()
    {
        const string card = "RAD·006/167";
        var state = Put(Create("OGN·275/298"), "I", "SFD·141/221", "P1", "BATTLEFIELD", "BF");
        state = RadUnitEffectTestFixture.Place(state, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "R", "OGN·089/298", "P1", "BASE");
        var game = new Driver(Put(state, "SPELL", card, "P1", "HAND") with {
            RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(3, 0, new Dictionary<string, int> { [RuneTrait.Red] = 1 }) } });
        await PayWithLastTap(game, new("SPELL", card, ["ENEMY"], OptionalCosts: []), 4);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
    }
}
