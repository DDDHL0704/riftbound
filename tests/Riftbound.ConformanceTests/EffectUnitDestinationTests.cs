using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class EffectUnitDestinationTests
{
    private const string Captain = "OGN·218/298";
    private const string Matron = "OGN·226/298";
    private const string Rearguard = "OGN·010/298";

    [Theory]
    [InlineData("BASE")]
    [InlineData("BATTLEFIELD:BF")]
    public async Task InspiredCaptainPlaysTwoMinionsAtItsLocation(string destination)
    {
        var state = Put(Position(), "CAPTAIN", Captain, "P1", "HAND");
        state = Put(state, "FIRST", Rearguard, "P1", "HAND");
        var game = new Driver(state);
        await game.PlayQuoted("P1", new("FIRST", Rearguard, [], Destination: "BASE"));
        Assert.Contains(destination, Destinations(game, "P1", "CAPTAIN"));
        await game.PlayQuoted("P1", new("CAPTAIN", Captain, [], Destination: destination));
        await game.Top();

        var entries = game.Events().Where(e => e.Event.Kind == "UNIT_TOKEN_CREATED").ToArray();
        Assert.Equal(2, entries.Length);
        var location = game.State.ObjectLocations["CAPTAIN"];
        Assert.All(entries, entry =>
        {
            Assert.Equal(location.Zone, entry.Event.Payload["destinationZone"]);
            Assert.Equal(location, game.State.ObjectLocations[(string)entry.Event.Payload["tokenObjectId"]!]);
        });
        await game.Replay();
    }

    [Theory]
    [InlineData("BASE")]
    [InlineData("BATTLEFIELD:BF")]
    [InlineData("BATTLEFIELD:SECOND-FIELD")]
    public async Task MatronReplaysToAnyNormallyLegalDestinationOnce(string destination)
    {
        var state = Put(Position(), "CAST", Matron, "P1", "HAND");
        state = Put(state, "REVIVE", Rearguard, "P1", "GRAVEYARD");
        var game = new Driver(state);
        await game.PlayQuoted("P1", new("CAST", Matron, [], Destination: "BATTLEFIELD:BF"));
        var selection = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Contains("REVIVE", selection.LegalObjectIds);
        Assert.Contains(CommandTypes.ChooseCards, game.PromptFor("P1").EnabledActions());
        await game.Act("P1", new ChooseCardsCommand(selection.ChoiceId, selection.ChoiceWindow, ["REVIVE"]));
        await game.Top();

        Assert.Equal(new[] { "BASE", "BATTLEFIELD:BF", "BATTLEFIELD:SECOND-FIELD" },
            Destinations(game, "P1", "REVIVE").Order(StringComparer.Ordinal));
        var play = new PlayCardCommand("REVIVE", Rearguard, [], Destination: destination);
        await RadGearTestPosition.Reject(game.State, "P1", play with { Destination = "BATTLEFIELD:OTHER" });
        var resources = game.State.RunePools["P1"];
        await game.PlayQuoted("P1", play);
        Assert.Equal(resources, game.State.RunePools["P1"]);
        AssertUnitEnteredOnce(game, "REVIVE", destination);
        await game.Replay();
    }

    [Theory]
    [InlineData("UNL-168/219")]
    [InlineData("UNL-142/219")]
    public async Task RevivalSpellsOfferControlledBattlefields(string cardNo)
    {
        var state = Put(Position(), "CAST", cardNo, "P1", "HAND");
        state = Put(state, "REVIVE", Rearguard, "P1", "GRAVEYARD");
        var game = new Driver(state);
        await game.PlayQuoted("P1", new("CAST", cardNo, ["REVIVE"],
            OptionalCosts: cardNo == "UNL-142/219" ? ["DESTROY_FRIENDLY_UNIT:ALLY"] : []));
        await game.Top();

        const string destination = "BATTLEFIELD:BF";
        Assert.Contains(destination, Destinations(game, "P1", "REVIVE"));
        await game.PlayQuoted("P1", new("REVIVE", Rearguard, [], Destination: destination));
        AssertUnitEnteredOnce(game, "REVIVE", destination);
        await game.Replay();
    }

    [Fact]
    public async Task ArcaneShiftLetsTheOwnerChooseThenContinuesTheSpell()
    {
        const string arcaneShift = "SFD·200/221";
        var state = Put(Position(), "CAST", arcaneShift, "P1", "HAND");
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects)
        {
            ["OTHER"] = state.CardObjects["OTHER"] with { CardNo = "OGN·275/298" }
        } };
        state = Put(state, "REPLAY", Rearguard, "P1", "BASE");
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects)
        {
            ["REPLAY"] = state.CardObjects["REPLAY"] with { Damage = 1, UntilEndOfTurnPowerModifier = 2, Power = 4 }
        } };
        var game = new Driver(state);
        await game.PlayQuoted("P1", new("CAST", arcaneShift, ["REPLAY", "THEIRS"]));
        await game.Top();

        const string destination = "BATTLEFIELD:SECOND-FIELD";
        Assert.Contains("REPLAY", game.State.PlayerZones["P1"].Banished);
        Assert.Equal(0, game.State.CardObjects["THEIRS"].Damage);
        Assert.Contains(destination, Destinations(game, "P1", "REPLAY"));
        await game.PlayQuoted("P1", new("REPLAY", Rearguard, [], Destination: destination));
        AssertUnitEnteredOnce(game, "REPLAY", destination);
        var damage = Assert.Single(game.Events(), e => e.Event.Kind == "DAMAGE_APPLIED"
            && Equals(e.Event.Payload.GetValueOrDefault("targetObjectId"), "THEIRS"));
        Assert.Equal(3, damage.Event.Payload["damage"]);
        Assert.Equal(0, game.State.CardObjects["REPLAY"].Damage);
        Assert.Equal(2, game.State.CardObjects["REPLAY"].Power);
        Assert.Contains("CAST", game.State.PlayerZones["P1"].Banished);
        await game.Replay();
    }

    [Fact]
    public async Task FluftPoroOffersASeparateDestinationForEachWarhawk()
    {
        var state = Put(Position(), "PORO", "UNL-160/219", "P1", "BATTLEFIELD", "BF");
        var game = new Driver(state);
        Assert.Contains(CommandTypes.ActivateAbility, game.PromptFor("P1").EnabledActions());
        await game.Act("P1", new ActivateAbilityCommand("PORO", P4ActivatedAbilityCatalog.FluftPoroWarhawkAbilityId, []));
        await game.Top();

        await ChooseTokenDestination(game, "BATTLEFIELD:SECOND-FIELD");
        await ChooseTokenDestination(game, "BASE");
        var tokens = game.Events().Where(e => e.Event.Kind == "UNIT_TOKEN_CREATED")
            .Select(e => (string)e.Event.Payload["tokenObjectId"]!).ToArray();
        Assert.Equal(2, tokens.Length);
        Assert.Equal("SECOND-FIELD", game.State.ObjectLocations[tokens[0]].BattlefieldObjectId);
        Assert.Equal("BASE", game.State.ObjectLocations[tokens[1]].Zone);
        await game.Replay();
    }

    [Theory]
    [InlineData("OGN·094/298", 1)]
    [InlineData("UNL-069/219", 2)]
    [InlineData("SFD·154/221", 1)]
    public async Task TokenSpellsWithNoPrintedDestinationOfferAControlledBattlefield(string cardNo, int count)
    {
        var game = new Driver(Put(Position(), "CAST", cardNo, "P1", "HAND"));
        await game.PlayQuoted("P1", new("CAST", cardNo, []));
        await game.Top();
        for (var index = 0; index < count; index++)
            await ChooseTokenDestination(game, "BATTLEFIELD:BF");

        var tokens = game.Events().Where(e => e.Event.Kind == "UNIT_TOKEN_CREATED")
            .Select(e => (string)e.Event.Payload["tokenObjectId"]!).ToArray();
        Assert.Equal(count, tokens.Length);
        Assert.All(tokens, id => Assert.Equal("BF", game.State.ObjectLocations[id].BattlefieldObjectId));
        await game.Replay();
    }

    private static async Task ChooseTokenDestination(Driver game, string destination)
    {
        var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        Assert.Equal("TOKEN_PLAY_LOCATION", request.Kind);
        var candidate = Assert.Single(game.PromptFor(request.PlayerId).Candidates!, candidate =>
            candidate.Action == CommandTypes.PayCost && candidate.Enabled);
        Assert.Contains(Assert.Single(candidate.SelectionSteps!).Choices, choice => choice.Id == destination);
        await game.Act(request.PlayerId, new PayCostCommand(request.Id, "RULE_REPLACEMENT", [destination]));
    }

    private static string[] Destinations(Driver game, string player, string sourceId)
    {
        var prompt = game.PromptFor(player);
        var candidate = Assert.Single(prompt.Candidates!, candidate =>
            candidate.Action == CommandTypes.PlayCard && candidate.Enabled);
        var metadata = JsonSerializer.SerializeToElement(candidate.Metadata, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var requirement = Assert.Single(metadata.GetProperty("sourceRequirements").EnumerateArray(), row =>
            row.GetProperty("sourceObjectId").GetString() == sourceId);
        return requirement.GetProperty("destinationChoices").EnumerateArray()
            .Select(choice => choice.GetProperty("id").GetString()!).ToArray();
    }

    private static void AssertUnitEnteredOnce(Driver game, string unitId, string destination)
    {
        Assert.Single(game.State.CardPlays.Resolved, play => play.Source.ObjectId == unitId);
        var entry = Assert.Single(game.Events(), e => (e.Event.Kind is "UNIT_PLAYED_TO_BASE" or "UNIT_PLAYED_TO_BATTLEFIELD")
            && Equals(e.Event.Payload.GetValueOrDefault("unitObjectId"), unitId));
        var location = game.State.ObjectLocations[unitId];
        Assert.Equal(destination, location.Zone == "BASE" ? "BASE" : "BATTLEFIELD:" + location.BattlefieldObjectId);
        Assert.Equal(location.Zone, entry.Event.Payload["destinationZone"]);
    }

    private static MatchState Position()
    {
        var state = Put(RadGearTestPosition.Create(), "SECOND-FIELD", "OGN·296/298", "P1", "BATTLEFIELD", "SECOND-FIELD");
        state = Put(state, "OURS", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "OURS-SECOND", "OGN·219/298", "P1", "BATTLEFIELD", "SECOND-FIELD");
        return Put(state, "THEIRS", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
    }

    private static MatchState Put(MatchState state, string id, string cardNo, string player, string zone, string? field = null)
        => RadGearTestPosition.Put(state, id, cardNo, player, zone, field);
}
