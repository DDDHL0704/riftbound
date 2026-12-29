using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class PlayCardTargetPairTests
{
    private const string TakeUp = "SFD·011/221", Sword = "SFD·022/221", Ballista = "OGN·017/298";

    [Theory]
    [InlineData("no-equipment")]
    [InlineData("ordinary-equipment")]
    [InlineData("no-unit-for-controller")]
    [InlineData("face-down-weapon")]
    [InlineData("face-down-unit")]
    public async Task TakeUpWithoutACompletePairIsNotOfferedAndCannotBePlayed(string scenario)
    {
        var state = Put(Create(), "SPELL", TakeUp, "P1", "HAND");
        if (scenario != "no-equipment")
            state = Put(state, "GEAR", scenario == "ordinary-equipment" ? Ballista : Sword, "P2", "BASE");
        if (scenario == "no-unit-for-controller")
            state = RadUnitEffectTestFixture.Place(state, "ENEMY", "P2", "GRAVEYARD");
        if (scenario is "face-down-weapon" or "face-down-unit")
        {
            var hidden = scenario == "face-down-weapon" ? "GEAR" : "ENEMY";
            state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                [hidden] = state.CardObjects[hidden] with { IsFaceDown = true } } };
        }

        AssertNotOffered(state, "P1", "SPELL");
        string[] targets = scenario == "no-equipment" ? ["ALLY"]
            : [scenario == "no-unit-for-controller" ? "ALLY" : "ENEMY", "GEAR"];
        await Reject(state, "P1", new PlayCardCommand("SPELL", TakeUp, targets));
    }

    [Fact]
    public async Task TakeUpOffersOnlyCompletePairsAndDrawsOnceOnBothAttachmentAndDetachment()
    {
        var state = Put(Create(), "SPELL", TakeUp, "P1", "HAND");
        state = Put(state, "SECOND", TakeUp, "P1", "HAND");
        state = Put(state, "GEAR", Sword, "P2", "BASE");
        state = Put(state, "ORDINARY", Ballista, "P1", "BASE");
        var game = new Driver(state);
        foreach (var source in new[] { "SPELL", "SECOND" })
        {
            var row = Requirement(game.State, "P1", source);
            Assert.Equal(["ENEMY"], Choices(row, "0"));
            Assert.Equal(["GEAR"], Choices(row, "1"));
            var pair = Assert.Single(Selections(row));
            Assert.Equal(["ENEMY", "GEAR"], pair);
            var before = game.State.PlayerZones["P1"].MainDeck.Count;
            await game.PlayQuoted("P1", new PlayCardCommand(source, TakeUp, pair));
            await game.Top();
            Assert.Equal(source == "SPELL" ? "ENEMY" : null, game.State.CardObjects["GEAR"].AttachedToObjectId);
            Assert.Equal(before - 1, game.State.PlayerZones["P1"].MainDeck.Count);
            Assert.Equal(2, game.State.PlayerZones["P1"].Hand.Count);
        }
        await game.Replay();
    }

    [Fact]
    public async Task TakeUpKeepsEachControllersWeaponsWithTheirOwnUnits()
    {
        var state = Put(Create(), "SPELL", TakeUp, "P1", "HAND");
        state = Put(state, "A", Sword, "P1", "BASE");
        state = Put(state, "B", Sword, "P2", "BASE");
        var row = Requirement(state, "P1", "SPELL");
        Assert.Equal(["ALLY", "ENEMY"], Choices(row, "0"));
        Assert.Equal(["A", "B"], Choices(row, "1"));
        var pairs = Selections(row);
        Assert.Equal(2, pairs.Length);
        foreach (var pair in pairs)
        {
            Assert.Equal(pair[0] == "ALLY" ? "A" : "B", pair[1]);
            await new Driver(state).PlayQuoted("P1", new PlayCardCommand("SPELL", TakeUp, pair));
            await Reject(state, "P1", new PlayCardCommand("SPELL", TakeUp, [pair[0], pair[1] == "A" ? "B" : "A"]));
        }
    }

    [Theory]
    [InlineData("OGN·108/298")]
    [InlineData("UNL-110/219")]
    [InlineData("SFD·163/221")]
    [InlineData("SFD·196/221")]
    [InlineData("SFD·151/221")]
    [InlineData("OGN·206/298")]
    public async Task TwoDistinctUnitsCannotBeChosenFromOneUnit(string no)
    {
        var state = Put(Create(), "SPELL", no, "P1", "HAND");
        state = RadUnitEffectTestFixture.Place(state, "ENEMY", "P2", "GRAVEYARD");
        AssertNotOffered(state, "P1", "SPELL");
        await Reject(state, "P1", new PlayCardCommand("SPELL", no, ["ALLY", "ALLY"]));
        state = Put(state, "OTHER-UNIT", "OGN·219/298", "P1", "BASE");
        var row = Requirement(state, "P1", "SPELL");
        await new Driver(state).PlayQuoted("P1", new PlayCardCommand("SPELL", no,
            [Choices(row, "0").First(), Choices(row, "1").Last()]));
    }

    [Fact]
    public async Task RepeatedTargetsCanStillChooseTheOnlyUnitTwice()
    {
        var state = Put(Create(), "SPELL", "OGN·029/298", "P1", "HAND");
        state = RadUnitEffectTestFixture.Place(state, "ENEMY", "P2", "GRAVEYARD");
        var row = Requirement(state, "P1", "SPELL");
        await new Driver(state).PlayQuoted("P1", new PlayCardCommand("SPELL", "OGN·029/298",
            [Assert.Single(Choices(row, "0")), Assert.Single(Choices(row, "1"))]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RepelRequiresAStackItemThatTargetsTheChosenFriendlyBattlefieldUnit(bool targetsFriend)
    {
        var state = Put(Create(), "SPELL", TakeUp, "P1", "HAND");
        state = Put(state, "COUNTER", "UNL-106/219", "P2", "HAND");
        state = Put(state, "GEAR", Sword, targetsFriend ? "P2" : "P1", "BASE");
        state = RadUnitEffectTestFixture.Place(state, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "UNTOUCHED", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(state);
        await game.PlayQuoted("P1", new PlayCardCommand("SPELL", TakeUp, [targetsFriend ? "ENEMY" : "ALLY", "GEAR"]));
        await game.Act("P1", new PassPriorityCommand());
        var id = Assert.Single(game.State.StackItems).StackItemId;
        await Reject(game.State, "P2", new PlayCardCommand("COUNTER", "UNL-106/219", ["UNTOUCHED", id]));
        if (!targetsFriend)
        {
            AssertNotOffered(game.State, "P2", "COUNTER");
            return;
        }
        var row = Requirement(game.State, "P2", "COUNTER");
        Assert.Equal(["ENEMY"], Choices(row, "0"));
        var pair = Assert.Single(Selections(row));
        Assert.Equal(["ENEMY", id], pair);
        await game.PlayQuoted("P2", new PlayCardCommand("COUNTER", "UNL-106/219", pair));
    }

    [Fact]
    public async Task AttackOrderOnlyOffersAnotherBattlefieldAndItsMatchingDestination()
    {
        const string mode = "MOVE_DEPLOYED_EQUIPMENT";
        var state = Put(Create(), "SPELL", "RAD·033/167", "P1", "HAND");
        var game = new Driver(Put(state, "GEAR", "RAD·002/167", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("GEAR", "RAD·002/167", [], Destination: "BATTLEFIELD:BF"));
        Assert.Contains(CardEquipmentKeywordNames.Deploy, game.State.CardObjects["GEAR"].Tags);
        var row = Requirement(game.State, "P1", "SPELL", mode);
        Assert.Equal(["OTHER"], Choices(row, "1"));
        var pair = Assert.Single(Selections(row));
        Assert.Equal(["GEAR", "OTHER"], pair);
        var destination = Assert.Single(row.GetProperty("destinationChoicesByTargetObjectId")
            .GetProperty("OTHER").EnumerateArray()).GetProperty("id").GetString()!;
        Assert.Equal("BATTLEFIELD:OTHER", destination);
        await Reject(game.State, "P1", new PlayCardCommand("SPELL", "RAD·033/167", ["GEAR", "BF"], Mode: mode, Destination: "BATTLEFIELD:BF"));
        await game.PlayQuoted("P1", new PlayCardCommand("SPELL", "RAD·033/167", pair, Mode: mode, Destination: destination));
        await game.Top();
        Assert.Equal("OTHER", game.State.ObjectLocations["GEAR"].BattlefieldObjectId);
    }

    [Fact]
    public void AttackOrderWithoutDeployedEquipmentDoesNotOfferBattlefieldsAsTargets()
    {
        var state = Put(Create(), "SPELL", "RAD·033/167", "P1", "HAND");
        var play = Assert.Single(ResolutionResult.BuildPrompts(state)["P1"].Candidates!,
            c => c.Enabled && c.Action == CommandTypes.PlayCard);
        Assert.Contains(play.Sources!, source => source.Id == "SPELL");
        Assert.DoesNotContain(play.Targets ?? [], target => target.Id is "BF" or "OTHER");
    }

    [Fact]
    public async Task BackToBackOffersFullPricePairsAndQuotesTheMissingManaBeforePayment()
    {
        const string card = "OGN·206/298";
        var state = Put(Create(), "SPELL", card, "P1", "HAND");
        state = Put(state, "IRELIA", "SFD·141/221", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "SECOND", "OGN·219/298", "P1", "BASE");
        state = state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(2, 0) } };

        var pairs = Selections(Requirement(state, "P1", "SPELL"));
        Assert.Equal(4, pairs.Count(pair => pair.Contains("IRELIA")));
        string[] fullPrice = ["ALLY", "SECOND"];
        Assert.Contains(pairs, pair => pair.SequenceEqual(fullPrice));
        var command = new PlayCardCommand("SPELL", card, fullPrice);
        var before = MatchStateHasher.Hash(state);
        var quote = new CoreRuleEngine().PreviewPlayCard(state, "P1", PlayCostPreviewTests.Request(state, command));
        Assert.True(quote.IsValid, quote.Message);
        Assert.False(quote.CanPay);
        Assert.Equal(3, quote.Cost!.Mana);
        Assert.Equal(1, quote.Cost.MissingMana);
        Assert.Equal(0, quote.Cost.MissingPower);
        Assert.Equal(before, MatchStateHasher.Hash(state));
        await Reject(state, "P1", command);

        var game = new Driver(Put(state, "RUNE", "OGN·089/298", "P1", "BASE"));
        var row = Requirement(game.State, "P1", "SPELL");
        Assert.Contains(Selections(row), pair => pair.SequenceEqual(fullPrice));
        var tap = Assert.Single(row.GetProperty("paymentResourceChoices").EnumerateArray(),
            choice => choice.GetProperty("id").GetString() == "TAP_RUNE:RUNE");
        await game.PlayQuoted("P1", command with { OptionalCosts = [tap.GetProperty("id").GetString()!] });
        Assert.True(game.State.CardObjects["RUNE"].IsExhausted);
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADiscountOnAnUnpairedIreliaDoesNotHideTheFullPriceRuneTap(bool repel)
    {
        var player = repel ? "P2" : "P1";
        var card = repel ? "UNL-106/219" : TakeUp;
        var state = Put(Create(), "SPELL", card, player, "HAND");
        state = Put(state, "IRELIA", "SFD·141/221", player, "BATTLEFIELD", repel ? "OTHER" : "BF");
        state = Put(state, "GEAR", Sword, "P2", "BASE");
        state = Put(state, "RUNE", "OGN·089/298", player, "BASE");
        state = state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) {
            [player] = repel ? new(0, 1) : new(1, 0) } };
        if (repel)
        {
            state = RadUnitEffectTestFixture.Place(state, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
            state = Put(state, "OPEN", TakeUp, "P1", "HAND");
        }
        var game = new Driver(state);
        if (repel)
        {
            await game.PlayQuoted("P1", new PlayCardCommand("OPEN", TakeUp, ["ENEMY", "GEAR"]));
            await game.Act("P1", new PassPriorityCommand());
        }

        var row = Requirement(game.State, player, "SPELL");
        var pair = Assert.Single(Selections(row));
        Assert.Equal(["ENEMY", repel ? Assert.Single(game.State.StackItems).StackItemId : "GEAR"], pair);
        Assert.Equal(repel ? 0 : 1, row.GetProperty("minimumManaCost").GetInt32());
        Assert.Equal(repel ? 1 : 2, row.GetProperty("availableManaWithPaymentResources").GetInt32());
        var tap = Assert.Single(row.GetProperty("paymentResourceChoices").EnumerateArray(),
            choice => choice.GetProperty("id").GetString() == "TAP_RUNE:RUNE");
        var play = Assert.Single(game.PromptFor(player).Candidates!, c => c.Enabled && c.Action == CommandTypes.PlayCard);
        Assert.Contains(play.OptionalCosts!, choice => choice.Id == "TAP_RUNE:RUNE");
        await Reject(game.State, player, new PlayCardCommand("SPELL", card, pair));
        await game.PlayQuoted(player, new PlayCardCommand("SPELL", card, pair,
            OptionalCosts: [tap.GetProperty("id").GetString()!]));
        Assert.True(game.State.CardObjects["RUNE"].IsExhausted);
        Assert.Equal(0, game.State.RunePools[player].Mana);
        Assert.Equal(0, game.State.RunePools[player].TotalPower);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QuickCounterOnlyOffersEnemySpellsTargetingAFriendlyUnitOrEquipment(bool targeted)
    {
        const string counter = "SFD·045/221";
        var state = Put(Create(), "SPELL", counter, "P2", "HAND");
        state = Put(state, "GEAR", Sword, "P2", "BASE");
        var open = targeted ? TakeUp : "OGN·048/298";
        var game = new Driver(Put(state, "OPEN", open, "P1", "HAND"));
        await game.PlayQuoted("P1", new PlayCardCommand("OPEN", open, targeted ? ["ENEMY", "GEAR"] : []));
        await game.Act("P1", new PassPriorityCommand());
        var item = Assert.Single(game.State.StackItems).StackItemId;
        if (!targeted)
        {
            AssertNotOffered(game.State, "P2", "SPELL");
            await Reject(game.State, "P2", new PlayCardCommand("SPELL", counter, [item]));
            return;
        }
        var targets = Choices(Requirement(game.State, "P2", "SPELL"), "0");
        Assert.Equal([item], targets);
        await game.PlayQuoted("P2", new PlayCardCommand("SPELL", counter, targets));
    }

    [Fact]
    public async Task AttackOrderUsesTheRespondingKaisaPlayersEquipmentOnTheOpponentsTurn()
    {
        const string banner = "RAD·002/167", order = "RAD·033/167", mode = "MOVE_DEPLOYED_EQUIPMENT";
        var state = Put(Create(), "KAISA", "RAD·063/167", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "SPELL", order, "P2", "HAND");
        state = Put(state, "OPEN", "OGN·048/298", "P1", "HAND");
        state = Put(state, "THEIRS", banner, "P1", "HAND");
        state = Put(state, "OURS", banner, "P2", "BATTLEFIELD", "OTHER");
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["OURS"] = state.CardObjects["OURS"] with { Tags = [..state.CardObjects["OURS"].Tags, CardEquipmentKeywordNames.Deploy] } } };
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("THEIRS", banner, [], Destination: "BATTLEFIELD:BF"));
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
        Assert.True(game.State.SpellDuelState.IsActive);
        await game.Act("P1", new PlayCardCommand("OPEN", "OGN·048/298", []));
        await game.Act("P1", new PassPriorityCommand());
        Assert.Equal("P1", game.State.TurnPlayerId);
        var row = Requirement(game.State, "P2", "SPELL", mode);
        Assert.Equal(["OURS"], Choices(row, "0"));
        var pair = Assert.Single(Selections(row));
        Assert.Equal(["OURS", "BF"], pair);
        await Reject(game.State, "P2", new PlayCardCommand("SPELL", order, ["THEIRS", "OTHER"],
            Mode: mode, Destination: "BATTLEFIELD:OTHER"));
        await game.PlayQuoted("P2", new PlayCardCommand("SPELL", order, pair, Mode: mode, Destination: "BATTLEFIELD:BF"));
        await game.Top();
        Assert.Equal("BF", game.State.ObjectLocations["OURS"].BattlefieldObjectId);
    }

    private static void AssertNotOffered(MatchState state, string player, string source)
        => Assert.DoesNotContain(ResolutionResult.BuildPrompts(state)[player].Candidates!,
            c => c.Action == CommandTypes.PlayCard && c.Enabled && c.Sources!.Any(choice => choice.Id == source));

    private static JsonElement Requirement(MatchState state, string player, string source, string? mode = null)
    {
        var play = Assert.Single(ResolutionResult.BuildPrompts(state)[player].Candidates!,
            c => c.Action == CommandTypes.PlayCard && c.Enabled);
        Assert.Contains(play.Sources!, choice => choice.Id == source);
        var rows = JsonSerializer.SerializeToElement(play.Metadata!["sourceRequirements"], JsonSerializerOptions.Web);
        return Assert.Single(rows.EnumerateArray(), row => row.GetProperty("sourceObjectId").GetString() == source
            && (mode is null || row.GetProperty("mode").GetString() == mode));
    }

    private static string[] Choices(JsonElement row, string index)
        => row.GetProperty("targetChoicesByIndex").GetProperty(index).EnumerateArray()
            .Select(choice => choice.GetProperty("id").GetString()!).Order(StringComparer.Ordinal).ToArray();

    private static string[][] Selections(JsonElement row) => row.GetProperty("legalTargetSelections").Deserialize<string[][]>()!;
}
