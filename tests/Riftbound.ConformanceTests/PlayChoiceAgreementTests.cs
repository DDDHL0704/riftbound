using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using Orianna = Riftbound.ConformanceTests.OriannaLegendEquipmentUnitTests;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class PlayChoiceAgreementTests
{
    private const string Unit = "OGN·219/298", Gear = "OGN·017/298", Rune = "OGN·007/298";

    private static MatchState Position(string card) => Put(Create(), "SPELL", card, "P1", "HAND");

    private static JsonElement[] Requirements(MatchState state, string source = "SPELL")
    {
        var play = Assert.Single(ResolutionResult.BuildPrompts(state)["P1"].Candidates!,
            c => c.Action == CommandTypes.PlayCard && c.Enabled);
        return JsonSerializer.SerializeToElement(play.Metadata!["sourceRequirements"], JsonSerializerOptions.Web)
            .EnumerateArray().Where(row => row.GetProperty("sourceObjectId").GetString() == source).ToArray();
    }

    private static string[] Ids(JsonElement choices) => choices.EnumerateArray()
        .Select(choice => choice.GetProperty("id").GetString()!).Order(StringComparer.Ordinal).ToArray();

    private static string[] Targets(JsonElement row, string index = "0")
        => Ids(row.GetProperty("targetChoicesByIndex").GetProperty(index));

    private static MatchState Token(MatchState state, string id, string factoryNo)
    {
        Assert.True(P6TokenFactoryCatalog.TryGetByCardNo(factoryNo, out var factory));
        return RadUnitEffectTestFixture.Place(state with {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                [id] = factory.CreateObject(id, "P1", "P1") } }, id, "P1", "BASE");
    }

    [Theory]
    [InlineData("OGN·170/298", "OGN·219/298", "OGN·206/298")]
    [InlineData("OGN·264/298", "OGN·057/298", "OGN·219/298")]
    public async Task GraveyardChoicesUseTheRequiredTypeOrPrintedStandby(string spell, string allowed, string other)
    {
        var state = Put(Position(spell), "OK", allowed, "P1", "GRAVEYARD");
        state = Put(state, "OTHER-CARD", other, "P1", "GRAVEYARD");
        state = Put(state, "GEAR", Gear, "P1", "GRAVEYARD");
        var warfare = spell == "OGN·264/298";
        if (warfare)
        {
            state = Put(state, "SECOND", "OGN·135/298", "P1", "GRAVEYARD");
            Assert.DoesNotContain(CardObjectTags.Standby, state.CardObjects["OK"].Tags);
        }
        string[] targets = warfare ? ["OK", "SECOND"] : ["OK"];
        var row = Assert.Single(Requirements(state));
        Assert.Equal(targets, Targets(row));
        if (warfare) Assert.Equal(targets, Targets(row, "1"));
        foreach (var id in new[] { "OTHER-CARD", "GEAR" })
            await Reject(state, "P1", new PlayCardCommand("SPELL", spell, [id]));
        var game = new Driver(state);
        await game.PlayQuoted("P1", new("SPELL", spell, targets));
        await game.Top();
        Assert.All(targets, id => Assert.Contains(id, game.State.PlayerZones["P1"].Hand));
    }

    [Fact]
    public async Task PiercingLightOnlyRequiresTheFirstUnitAtABattlefield()
    {
        const string card = "SFD·023/221";
        var state = RadUnitEffectTestFixture.Place(Position(card), "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        var row = Assert.Single(Requirements(state));
        Assert.Equal(["ENEMY"], Targets(row));
        Assert.Contains("ALLY", Targets(row, "1"));
        await Reject(state, "P1", new PlayCardCommand("SPELL", card, ["ALLY", "ENEMY"]));
        await Reject(state, "P1", new PlayCardCommand("SPELL", card, ["ENEMY", "ENEMY"]));
        var game = new Driver(state);
        await game.PlayQuoted("P1", new("SPELL", card, ["ENEMY", "ALLY"]));
        await game.Top();
        // Void Gate (OGN·296) adds one damage at the battlefield only.
        Assert.Equal(3, game.State.CardObjects["ENEMY"].Damage);
        Assert.Equal(2, game.State.CardObjects["ALLY"].Damage);
    }

    [Theory]
    [InlineData("OGN·146/298")]
    [InlineData("OGN·207/298")]
    [InlineData("OGN·150/298")]
    public async Task PlayCostsMaySpendABoonRetainedAfterOriannaChangesEquipment(string card)
    {
        var state = Put(Orianna.Position(), "COMBO", "RAD·121/167", "P1", "HAND");
        var kraken = card == "OGN·150/298";
        if (kraken) state = Put(state, "ORANGE", "UNL-R04", "P1", "BASE");
        var game = new Driver(Put(state, "SPELL", card, "P1", "HAND"));
        await Orianna.BeginMain(game);
        await Orianna.Select(game, "GEAR");
        await Orianna.Pay(game);
        await game.Top();
        await game.TapRunes("P1", ["RUNE-1", "RUNE-2", "RUNE-3"]);
        await game.Act("P1", new PlayCardCommand("COMBO", "RAD·121/167", ["GEAR", "ENEMY"]));
        await game.Top();
        await Orianna.NextOwnMain(game);
        await Orianna.Select(game, "SECOND");
        await Orianna.Pay(game);
        await game.Top();
        Assert.DoesNotContain(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        Assert.Equal(1, BoonRules.Count(game.State.CardObjects["GEAR"]));
        if (kraken)
        {
            await game.TapRunes("P1", ["RUNE-1", "RUNE-2", "RUNE-3"]);
            await game.Act("P1", new RecycleRuneCommand("ORANGE"));
        }
        var choice = Assert.Single(Ids(Assert.Single(Requirements(game.State)).GetProperty("optionalCostChoices")),
            id => id.StartsWith("BOON_PLAY_COST:", StringComparison.Ordinal));
        var before = game.State.RunePools["P1"];
        var power = game.State.CardObjects["ALLY"].Power;
        await game.PlayQuoted("P1", new("SPELL", card, kraken ? [] : ["ALLY"], OptionalCosts: [choice]));
        Assert.Equal(0, BoonRules.Count(game.State.CardObjects["GEAR"]));
        Assert.Equal(before.Mana - (kraken ? 3 : 0), game.State.RunePools["P1"].Mana);
        Assert.Equal(before.TotalPower - (kraken ? 1 : 0), game.State.RunePools["P1"].TotalPower);
        if (kraken)
        {
            Assert.Contains("SPELL", game.State.PlayerZones["P1"].Base);
            return;
        }
        await game.Top();
        if (card == "OGN·207/298") Assert.Equal(power + 3, game.State.CardObjects["ALLY"].Power);
        else Assert.False(game.State.CardObjects["ALLY"].IsExhausted);
    }

    [Theory]
    [InlineData("VEN·148")]
    [InlineData("UNL-198/219")]
    [InlineData("OGN·270/298")]
    public async Task UnitMovementDoesNotAcceptEquipmentOrRunes(string spell)
    {
        var fromBase = spell == "OGN·270/298";
        var owner = fromBase ? "P1" : "P2";
        var state = Put(Put(Position(spell), "GEAR", Gear, owner, "BASE"), "RUNE", Rune, owner, "BASE");
        if (!fromBase) state = RadUnitEffectTestFixture.Place(state, "ALLY", "P1", "BATTLEFIELD", "BF");
        var choices = Targets(Assert.Single(Requirements(state)), fromBase ? "0" : "1");
        var unit = fromBase ? "ALLY" : "ENEMY";
        Assert.Equal([unit], choices);
        PlayCardCommand Move(string id) => fromBase
            ? new("SPELL", spell, [id], Destination: "BATTLEFIELD:BF")
            : new("SPELL", spell, ["BF", id]);
        await Reject(state, "P1", Move("GEAR"));
        await Reject(state, "P1", Move("RUNE"));
        var game = new Driver(state);
        await game.PlayQuoted("P1", Move(unit));
        await game.Top();
        Assert.Equal("BF", game.State.ObjectLocations[unit].BattlefieldObjectId);
    }

    [Theory]
    [InlineData("OGN·206/298")]
    [InlineData("OGN·108/298")]
    [InlineData("SFD·163/221")]
    [InlineData("SFD·151/221")]
    [InlineData("SFD·196/221")]
    [InlineData("UNL-110/219")]
    public async Task TwoDistinctTargetsAreRequiredThroughResolution(string card)
    {
        var state = RadUnitEffectTestFixture.Place(Position(card), "ENEMY", "P2", "GRAVEYARD");
        Assert.DoesNotContain(ResolutionResult.BuildPrompts(state)["P1"].Candidates!,
            c => c.Enabled && c.Action == CommandTypes.PlayCard && c.Sources!.Any(s => s.Id == "SPELL"));
        await Reject(state, "P1", new PlayCardCommand("SPELL", card, ["ALLY", "ALLY"]));
        state = Put(state, "SECOND", Unit, "P1", "BASE");
        var row = Assert.Single(Requirements(state));
        Assert.Contains("ALLY", Targets(row));
        Assert.Contains("SECOND", Targets(row, "1"));
        var game = new Driver(state);
        await game.PlayQuoted("P1", new("SPELL", card, ["ALLY", "SECOND"]));
        await game.Top();
        Assert.Contains("SPELL", game.State.PlayerZones["P1"].Graveyard);
    }

    [Fact]
    public async Task CruelRevivalRequiresAPayablePairAndFiltersTargetsBySacrifice()
    {
        const string card = "UNL-142/219", cheap = "UNL-111/219";
        var state = Put(Position(card), "ALLY", cheap, "P1", "BASE");
        state = Put(state, "EXPENSIVE", Unit, "P1", "GRAVEYARD");
        PlayCardCommand Cast(string unit) => new("SPELL", card, ["EXPENSIVE"],
            OptionalCosts: ["DESTROY_FRIENDLY_UNIT:" + unit]);
        await Reject(state, "P1", Cast("ALLY"));
        Assert.DoesNotContain(ResolutionResult.BuildPrompts(state)["P1"].Candidates!,
            c => c.Enabled && c.Action == CommandTypes.PlayCard && c.Sources!.Any(s => s.Id == "SPELL"));

        state = Put(state, "LARGE", Unit, "P1", "BASE");
        var onlyLarge = Assert.Single(Requirements(state));
        Assert.Equal(["DESTROY_FRIENDLY_UNIT:LARGE"], Ids(onlyLarge.GetProperty("additionalCostChoices")));
        state = Put(state, "SMALL", cheap, "P1", "GRAVEYARD");
        state = Put(state, "POWER", "OGN·097/298", "P1", "GRAVEYARD");
        await Reject(state, "P1", Cast("LARGE") with { TargetObjectIds = ["POWER"] });
        var row = Assert.Single(Requirements(state));
        Assert.Equal(["EXPENSIVE", "SMALL"], Targets(row));
        var choices = row.GetProperty("targetObjectIdsByAdditionalCost");
        Assert.Equal(["SMALL"], choices.GetProperty("DESTROY_FRIENDLY_UNIT:ALLY").Deserialize<string[]>()!);
        Assert.Equal(["EXPENSIVE", "SMALL"], choices.GetProperty("DESTROY_FRIENDLY_UNIT:LARGE").Deserialize<string[]>()!.Order().ToArray());
        await Reject(state, "P1", Cast("ALLY"));
        var game = new Driver(state);
        await game.PlayQuoted("P1", Cast("LARGE"));
        await game.Top();
        Assert.Contains("LARGE", game.State.PlayerZones["P1"].Graveyard);
        await game.PlayQuoted("P1", new("EXPENSIVE", Unit, [], Destination: "BASE"));
        Assert.Contains("EXPENSIVE", game.State.PlayerZones["P1"].Base);
    }

    [Theory]
    [InlineData("UNL-106/219")]
    [InlineData("SFD·045/221")]
    public async Task UntargetedMeditationCannotBeCounteredByAFriendlyTargetCounter(string counter)
    {
        var state = Put(Position("OGN·048/298"), "COUNTER", counter, "P2", "HAND");
        state = RadUnitEffectTestFixture.Place(state, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(state);
        await game.PlayQuoted("P1", new("SPELL", "OGN·048/298", []));
        await game.Act("P1", new PassPriorityCommand());
        var id = Assert.Single(game.State.StackItems).StackItemId;
        Assert.DoesNotContain(game.PromptFor("P2").Candidates!,
            c => c.Enabled && c.Action == CommandTypes.PlayCard && c.Sources!.Any(s => s.Id == "COUNTER"));
        await Reject(game.State, "P2", new PlayCardCommand("COUNTER", counter,
            counter == "UNL-106/219" ? ["ENEMY", id] : [id]));
        await game.Top();
        Assert.Contains("SPELL", game.State.PlayerZones["P1"].Graveyard);
    }

    [Fact]
    public async Task MinefieldOnlyListsBombsWhenGoldIsAlsoPresent()
    {
        var state = Token(RadHextechMinefieldTests.Board(), "GOLD", "SFD·T03");
        var row = Assert.Single(Requirements(state, "UNIT"));
        Assert.Equal(["B1", "B2"], Targets(row));
        await Reject(state, "P1", new PlayCardCommand("UNIT", "RAD·142/167", ["GOLD"]));
        var game = new Driver(state);
        await game.PlayQuoted("P1", new("UNIT", "RAD·142/167", ["B1"]));
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey("B1"));
        Assert.Contains("GOLD", game.State.PlayerZones["P1"].Base);
    }

    [Fact]
    public async Task RoamIsUnavailableWithAnOpenBattlefield()
    {
        const string spell = "RAD·102/167";
        var state = Position(spell);
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["OTHER"] = state.CardObjects["OTHER"] with { ControllerId = null } } };
        var row = Assert.Single(Requirements(state));
        Assert.Equal("MOVE_TO_OPEN_BATTLEFIELD", row.GetProperty("mode").GetString());
        await Reject(state, "P1", new PlayCardCommand("SPELL", spell, ["ALLY"], Mode: "GRANT_ROAM"));
        var game = new Driver(state);
        await game.PlayQuoted("P1", new("SPELL", spell, ["ALLY"], Mode: "MOVE_TO_OPEN_BATTLEFIELD",
            Destination: "BATTLEFIELD:OTHER"));
        await game.Top();
        Assert.Equal("OTHER", game.State.ObjectLocations["ALLY"].BattlefieldObjectId);
    }

    [Fact]
    public async Task AttackOrderAlsoExcludesTheOriginFromTopLevelDestinations()
    {
        const string spell = "RAD·033/167", mode = "MOVE_DEPLOYED_EQUIPMENT";
        var game = new Driver(Put(Position(spell), "FLAG", "RAD·002/167", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("FLAG", "RAD·002/167", [], Destination: "BATTLEFIELD:BF"));
        var play = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Enabled && c.Action == CommandTypes.PlayCard);
        Assert.Equal("BATTLEFIELD:OTHER", Assert.Single(play.Destinations!).Id);
        await Reject(game.State, "P1", new PlayCardCommand("SPELL", spell, ["FLAG", "BF"], Mode: mode, Destination: "BATTLEFIELD:BF"));
        await game.PlayQuoted("P1", new("SPELL", spell, ["FLAG", "OTHER"], Mode: mode, Destination: "BATTLEFIELD:OTHER"));
        await game.Top();
        Assert.Equal("OTHER", game.State.ObjectLocations["FLAG"].BattlefieldObjectId);
    }

    [Fact]
    public async Task VoidAssaultDestinationsExcludeEachSelectedUnitsOrigin()
    {
        const string spell = "UNL-202/219";
        var state = RadUnitEffectTestFixture.Place(Position(spell), "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        var row = Assert.Single(Requirements(state));
        var slots = row.GetProperty("movementDestinationChoicesByIndex");
        Assert.DoesNotContain("BASE:P1", Ids(slots.GetProperty("0")));
        Assert.DoesNotContain("BATTLEFIELD:OTHER", Ids(slots.GetProperty("1")));
        state = Put(state, "SECOND", Unit, "P1", "BATTLEFIELD", "BF");
        var byTarget = Assert.Single(Requirements(state)).GetProperty("movementDestinationChoicesByTargetObjectId");
        Assert.DoesNotContain("BASE:P1", Ids(byTarget.GetProperty("ALLY")));
        Assert.Contains("BASE:P1", Ids(byTarget.GetProperty("SECOND")));
        Assert.DoesNotContain("BATTLEFIELD:BF", Ids(byTarget.GetProperty("SECOND")));
        Assert.DoesNotContain("BATTLEFIELD:OTHER", Ids(byTarget.GetProperty("ENEMY")));
        PlayCardCommand Move(string first, string second) => new("SPELL", spell, ["ALLY", "ENEMY"],
            MovementDestinations: [first, second]);
        await Reject(state, "P1", Move("BASE:P1", "BASE:P2"));
        await Reject(state, "P1", Move("BATTLEFIELD:BF", "BATTLEFIELD:OTHER"));
        var game = new Driver(state);
        await game.PlayQuoted("P1", Move("BATTLEFIELD:BF", "BASE:P2"));
        await game.Top();
        Assert.Equal("BF", game.State.ObjectLocations["ALLY"].BattlefieldObjectId);
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Base);
    }

    [Fact]
    public async Task PaidConscriptionKeepsItsHigherMightTargetValidOnTheStack()
    {
        const string spell = "UNL-140/219";
        var state = RadUnitEffectTestFixture.Place(Position(spell), "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        state = state with { PlayerExperience = new Dictionary<string, int> { ["P1"] = 5, ["P2"] = 0 } };
        Assert.Contains("ENEMY", Targets(Assert.Single(Requirements(state))));
        await Reject(state, "P1", new PlayCardCommand("SPELL", spell, ["ENEMY"]));
        var game = new Driver(state);
        await game.PlayQuoted("P1", new("SPELL", spell, ["ENEMY"], OptionalCosts: ["SPEND_EXPERIENCE:5"]));
        foreach (var view in ResolutionResult.BuildSnapshots(game.State).Values)
        {
            var item = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(Assert.Single(view.Stack));
            Assert.True(Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<bool?>>(item["targetValidity"])));
        }
        await game.Top();
        Assert.Contains("ENEMY", game.State.PlayerZones["P1"].Base);
    }
}
