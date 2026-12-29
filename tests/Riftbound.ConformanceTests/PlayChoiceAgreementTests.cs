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

    private static int Might(MatchState state, string id) => CurrentPowerTargetTests.Snapshot(state)
        .GetProperty("players").GetProperty("P1").GetProperty("objects").GetProperty(id).GetProperty("effectivePower").GetInt32();

    private static bool Offers(Driver game, string player, string source) => game.PromptFor(player).Candidates!
        .Any(c => c.Enabled && c.Action == CommandTypes.PlayCard && c.Sources!.Any(s => s.Id == source));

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
        bool kraken = card == "OGN·150/298", ready = card == "OGN·146/298";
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
        if (ready)
        {
            await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:BF", []));
            Assert.True(game.State.CardObjects["ALLY"].IsExhausted);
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
        if (ready) Assert.False(game.State.CardObjects["ALLY"].IsExhausted);
        else Assert.Equal(power + 3, game.State.CardObjects["ALLY"].Power);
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
    [InlineData("VEN·148", "有己方单位的战场，然后位于其他位置的敌方单位", "再选位于其他位置的敌方单位")]
    [InlineData("UNL-198/219", "有己方单位的战场，然后可选位于其他位置的敌方单位", "然后可选位于其他位置的敌方单位")]
    public async Task MovedEnemyTextSaysWhereItIsAndWhetherItIsRequired(string spell, string label, string refusal)
    {
        var state = RadUnitEffectTestFixture.Place(Position(spell), "ALLY", "P1", "BATTLEFIELD", "BF");
        Assert.Equal(label, Assert.Single(Requirements(state)).GetProperty("targetScopeLabel").GetString());
        var command = new PlayCardCommand("SPELL", spell, ["BF", "ALLY"]);
        var result = await new CoreRuleEngine().ResolveAsync(state, new("own-unit", "P1", command.CmdType), command, default);
        Assert.False(result.Accepted);
        Assert.Contains(refusal, result.ErrorMessage);
    }

    // CN 355.8–9, 355.13: target counts apply to game objects. Starfall makes two separate choices.
    [Theory]
    [InlineData("OGN·206/298", 2, false)]
    [InlineData("OGN·105/298", 0, false)]
    [InlineData("OGN·029/298", 2, true)]
    public async Task SameNameUnitsRemainDistinctEvenWhenRepeatedTargetsAreForbidden(string card, int minimum, bool repeats)
    {
        const string boost = "OGN·206/298", converge = "OGN·105/298";
        var state = Put(Position(card), "SECOND", Unit, "P1", "BASE");
        state = Put(state, "THIRD", "OGN·010/298", "P1", "BASE");
        var row = Assert.Single(Requirements(state));
        Assert.Equal(minimum, row.GetProperty("minTargetCount").GetInt32());
        Assert.Equal(2, row.GetProperty("maxTargetCount").GetInt32());
        Assert.Equal(repeats, row.GetProperty("allowsRepeatedTargets").GetBoolean());
        string[] offered = card == boost ? ["ALLY", "SECOND", "THIRD"] : ["ALLY", "ENEMY", "SECOND", "THIRD"];
        Assert.Equal(offered, Targets(row));
        Assert.Equal(offered, Targets(row, "1"));

        PlayCardCommand Play(params string[] ids) => new("SPELL", card, ids);
        await Reject(state, "P1", Play("ALLY", "SECOND", "THIRD"));
        if (minimum == 2) await Reject(state, "P1", Play("ALLY"));
        if (card == boost) await Reject(state, "P1", Play("ALLY", "ENEMY"));
        if (!repeats) await Reject(state, "P1", Play("ALLY", "ALLY"));
        else
        {
            var twice = new Driver(state);
            await twice.PlayQuoted("P1", Play("ALLY", "ALLY"));
            await twice.Top();
            Assert.Contains("ALLY", twice.State.PlayerZones["P1"].Graveyard);
            Assert.Equal(0, twice.State.CardObjects["SECOND"].Damage);
        }

        var game = new Driver(state);
        await game.PlayQuoted("P1", Play("ALLY", "SECOND"));
        Assert.Equal(["ALLY", "SECOND"], Assert.Single(game.State.StackItems).TargetObjectIds);
        await game.Top();
        foreach (var id in new[] { "ALLY", "SECOND" })
        {
            if (card == boost) Assert.Equal(6, Might(game.State, id));
            else if (card == converge) Assert.Contains(id, game.State.PlayerZones["P1"].Graveyard);
            else Assert.Equal(3, game.State.CardObjects[id].Damage);
        }
        Assert.Equal(4, CurrentPowerTargetTests.DisplayPower(game.State, "ENEMY"));
        Assert.Equal(0, game.State.CardObjects["ENEMY"].Damage);
    }

    [Theory]
    [InlineData("OGN·206/298", 6, 7, 0)]
    [InlineData("OGN·108/298", 5, 5, 0)]
    [InlineData("SFD·163/221", null, 9, 0)]
    [InlineData("SFD·151/221", 5, 6, 0)]
    [InlineData("SFD·196/221", 6, 3, 0)]
    [InlineData("UNL-110/219", null, 5, 4)]
    public async Task TwoDistinctTargetsAreRequiredThroughResolution(string card, int? allyMight, int secondMight, int secondDamage)
    {
        var state = RadUnitEffectTestFixture.Place(Position(card), "ENEMY", "P2", "GRAVEYARD");
        Assert.DoesNotContain(ResolutionResult.BuildPrompts(state)["P1"].Candidates!,
            c => c.Enabled && c.Action == CommandTypes.PlayCard && c.Sources!.Any(s => s.Id == "SPELL"));
        await Reject(state, "P1", new PlayCardCommand("SPELL", card, ["ALLY", "ALLY"]));
        state = Put(state, "SECOND", "OGN·049/298", "P1", "BASE");
        var row = Assert.Single(Requirements(state));
        Assert.Contains("ALLY", Targets(row));
        Assert.Contains("SECOND", Targets(row, "1"));
        Assert.Equal((4, 5), (Might(state, "ALLY"), Might(state, "SECOND")));
        var game = new Driver(state);
        await game.PlayQuoted("P1", new("SPELL", card, ["ALLY", "SECOND"]));
        await game.Top();
        if (allyMight is { } might) Assert.Equal(might, Might(game.State, "ALLY"));
        else Assert.Contains("ALLY", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(secondMight, Might(game.State, "SECOND"));
        Assert.Equal(secondDamage, game.State.CardObjects["SECOND"].Damage);
        string[] drawn = card == "SFD·163/221" ? ["P1-D0"] : [];
        Assert.Equal(drawn, game.State.PlayerZones["P1"].Hand);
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
        Assert.Equal(["P1-D0"], game.State.PlayerZones["P1"].Hand);
    }

    [Theory]
    [InlineData("SFD·045/221", "ALLY", "ENEMY", true)]
    [InlineData("UNL-106/219", "ALLY", "ENEMY", true)]
    [InlineData("UNL-106/219", "ENEMY", "ENEMY", true)]
    [InlineData("UNL-106/219", "ENEMY", "SECOND", false)]
    public async Task FriendlyTargetCountersReadEveryEchoExecution(string counter, string first, string second, bool legal)
    {
        // CN 820.2.a / 820.3.a: each execution chooses its own target, but it is still one spell.
        const string light = "SFD·023/221";
        var state = RadUnitEffectTestFixture.Place(Position(light), "ALLY", "P1", "BATTLEFIELD", "BF");
        state = RadUnitEffectTestFixture.Place(state, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        state = Put(Put(state, "SECOND", Unit, "P2", "BATTLEFIELD", "OTHER"), "COUNTER", counter, "P2", "HAND");
        var game = new Driver(state);
        await game.PlayQuoted("P1", new("SPELL", light, [first], OptionalCosts: ["ECHO"], RepeatChoices: [new("", [second])]));
        await game.Act("P1", new PassPriorityCommand());
        var spell = Assert.Single(game.State.StackItems).StackItemId;
        PlayCardCommand Counter(string unit) => new("COUNTER", counter, counter == "UNL-106/219" ? [unit, spell] : [spell]);
        Assert.Equal(legal, Offers(game, "P2", "COUNTER"));
        if (!legal)
        {
            await Reject(game.State, "P2", Counter("ENEMY"));
            await Reject(game.State, "P2", Counter("SECOND"));
            return;
        }
        await game.PlayQuoted("P2", Counter("ENEMY"));
        await game.Top();
        Assert.Empty(game.State.StackItems);
        Assert.Contains("SPELL", game.State.PlayerZones["P1"].Graveyard);
        Assert.All(new[] { "ALLY", "ENEMY" }, id => Assert.Equal(0, game.State.CardObjects[id].Damage));
    }

    [Fact]
    public async Task FriendlyTargetCountersReadTheModesOfARepeatedExecution()
    {
        const string encore = "RAD·152/167", counter = "SFD·045/221";
        var state = Put(Position(encore), "COUNTER", counter, "P2", "HAND");
        var game = new Driver(state with {
            UntilEndOfTurnEffects = EchoCostRules.AddBaseCostGrant(state.UntilEndOfTurnEffects, "P1") });
        await game.Act("P1", new PlayCardCommand("SPELL", encore, [], OptionalCosts: ["ECHO"],
            ModeChoices: [new("MINIONS", []), new("LOOK", [])],
            RepeatChoices: [new("", [], ModeChoices: [new("DAMAGE", ["ENEMY"]), new("MINIONS", [])])]));
        await game.Act("P1", new PassPriorityCommand());
        await game.PlayQuoted("P2", new("COUNTER", counter, [Assert.Single(game.State.StackItems).StackItemId]));
        await game.Top();
        Assert.Empty(game.State.StackItems);
        Assert.Equal(0, game.State.CardObjects["ENEMY"].Damage);
        Assert.Equal(["ALLY"], game.State.PlayerZones["P1"].Base);
    }

    [Theory]
    [InlineData("OGN·208/298", "DESTROY_FRIENDLY_UNIT:")]
    [InlineData("UNL-142/219", "DESTROY_FRIENDLY_UNIT:")]
    [InlineData("RAD·125/167", "DESTROY_FRIENDLY_UNIT:")]
    [InlineData("UNL-166/219", "DESTROY_FRIENDLY_TRAIT_UNIT:")]
    public async Task AHiddenStandbyUnitCannotPayAFriendlyUnitSacrifice(string card, string cost)
    {
        // CN 107.3.e / 811.1.c: a face-down card in the Standby area is not a unit on the field.
        const string cub = "OGN·135/298";
        var state = Put(Position(card), "GUARD", Unit, "P1", "BATTLEFIELD", "BF");
        state = Put(Put(state, "CUB", cub, "P1", "HAND"), "DEAD", cub, "P1", "GRAVEYARD");
        var game = new Driver(state);
        await game.Act("P1", new HideCardCommand("CUB", cub, "BATTLEFIELD:BF", ["STANDBY_A"]));
        Assert.True(game.State.CardObjects["CUB"].IsFaceDown);
        PlayCardCommand Play(string sacrifice) => new("SPELL", card, card == "UNL-142/219" ? ["DEAD"] : [],
            OptionalCosts: [cost + sacrifice], Destination: card == "UNL-142/219" ? "" : "BASE");
        Assert.DoesNotContain(cost + "CUB", JsonSerializer.Serialize(game.PromptFor("P1")));
        await Reject(game.State, "P1", Play("CUB"));
        if (card == "UNL-166/219")
        {
            Assert.False(Offers(game, "P1", "SPELL"));
            return;
        }
        await game.PlayQuoted("P1", Play("ALLY"));
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Graveyard);
        Assert.True(game.State.CardObjects["CUB"].IsFaceDown);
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
