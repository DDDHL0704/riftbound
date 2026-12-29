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
    [InlineData(false)]
    [InlineData(true)]
    public async Task ArcaneShiftChecksTheOpenBattlefieldAfterEkkoReturnsTheGrantingUnit(bool secondGrant)
    {
        const string field = "BATTLEFIELD:OPEN";
        var state = Put(Position(), "OPEN", "OGN·297/298", "P1", "BATTLEFIELD", "OPEN");
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["OPEN"] = state.CardObjects["OPEN"] with { ControllerId = null } } };
        state = Put(state, "CAST", "SFD·200/221", "P1", "HAND");
        state = Put(state, "EKKO", "RAD·061/167", "P1", "BASE");
        state = Put(state, "FORTUNE", "OGN·193/298", "P1", "BASE");
        if (secondGrant) state = Put(state, "SPARE", "OGN·193/298", "P1", "BASE");
        var game = new Driver(state);
        await game.PlayQuoted("P1", new("CAST", "SFD·200/221", ["EKKO", "THEIRS"]));
        await game.Top();
        await game.ColdCheckpoint();
        Assert.Contains(field, Destinations(game, "P1", "EKKO"));
        var play = new PlayCardCommand("EKKO", "RAD·061/167", [],
            OptionalCosts: ["RETURN_FRIENDLY_UNIT:FORTUNE"], Destination: field);
        if (!secondGrant)
        {
            var hash = MatchStateHasher.Hash(game.State);
            var result = await game.TryAct("P1", play);
            Assert.False(result.Accepted);
            Assert.Equal(ErrorCodes.InvalidTarget, result.ErrorCode);
            Assert.DoesNotContain("伏击", result.ErrorMessage);
            Assert.Equal(hash, MatchStateHasher.Hash(result.State));
            Assert.Empty(result.Events);
            Assert.NotNull(game.State.PendingEffectPlay);
            Assert.Contains("FORTUNE", game.State.PlayerZones["P1"].Base);
            await game.Act("P1", play with { Destination = "BASE" });
            Assert.Contains("EKKO", game.State.PlayerZones["P1"].Base);
        }
        else
        {
            await game.Act("P1", play);
            Assert.Equal("OPEN", game.State.ObjectLocations["EKKO"].BattlefieldObjectId);
        }
        Assert.Contains("FORTUNE", game.State.PlayerZones["P1"].Hand);
        Assert.Contains("CAST", game.State.PlayerZones["P1"].Banished);
        await game.Replay();
    }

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
    public async Task ArcaneShiftFinishesDamageBeforeTheOwnerChooses()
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
        Assert.Equal("STACK", game.State.ObjectLocations["REPLAY"].Zone);
        Assert.Equal(3, game.State.CardObjects["THEIRS"].Damage);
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

    [Fact]
    public async Task SnapshotsShowTheResolvingSpellOnlyWhileItsPlayIsPending()
    {
        const string help = "SFD·111/221";
        var game = new Driver(Put(Put(Position(), "CAST", help, "P1", "HAND"), "REPLAY", Rearguard, "P1", "HAND"));
        await game.PlayQuoted("P1", new("CAST", help, []));
        var id = Assert.Single(game.State.StackItems).StackItemId;
        Assert.Null(game.SnapshotFor("P1").Timing.GetValueOrDefault("resolvingSpell"));
        await game.Top();
        await game.ColdCheckpoint();
        Assert.Null(game.State.PriorityPlayerId);
        foreach (var snapshot in new[] { game.SnapshotFor("P1"), game.SnapshotFor("P2"), ResolutionResult.BuildSpectatorSnapshot(game.State) })
        {
            Assert.Empty(snapshot.Stack);
            var row = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(snapshot.Timing.GetValueOrDefault("resolvingSpell"));
            Assert.Equal(id, row["stackItemId"]);
            Assert.Equal("P1", row["controllerId"]);
            Assert.Equal("CAST", row["sourceObjectId"]);
            Assert.Equal(help, row["cardNo"]);
        }
        var viewing = ResolutionResult.BuildViewingFrame(game.State, [], 1, game.State.Tick).Snapshot!;
        var publicRow = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(viewing.Timing["resolvingSpell"]);
        Assert.Equal("slot-resolving", publicRow["stackItemId"]);
        Assert.Equal(help, publicRow["cardNo"]);
        Assert.Equal(4, publicRow.Count);
        await game.PlayQuoted("P1", new("REPLAY", Rearguard, [], Destination: "BATTLEFIELD:BF"));
        Assert.Null(game.SnapshotFor("P1").Timing.GetValueOrDefault("resolvingSpell"));
        Assert.Contains("CAST", game.State.PlayerZones["P1"].Graveyard);
        await game.Replay();
    }

    [Fact]
    public async Task RescueHasFinishedWhenItsUnitIsWaitingForConfirmation()
    {
        const string rescue = "OGN·102/298";
        var game = new Driver(Put(Put(Position(), "CAST", rescue, "P1", "HAND"), "REPLAY", Rearguard, "P1", "BASE"));
        await game.PlayQuoted("P1", new("CAST", rescue, ["REPLAY"]));
        var id = Assert.Single(game.State.StackItems).StackItemId;
        Assert.Null(game.SnapshotFor("P1").Timing.GetValueOrDefault("resolvingSpell"));
        await game.Top();
        await game.ColdCheckpoint();
        Assert.Null(game.State.PriorityPlayerId);
        foreach (var snapshot in new[] { game.SnapshotFor("P1"), game.SnapshotFor("P2"), ResolutionResult.BuildSpectatorSnapshot(game.State) })
        {
            Assert.Null(snapshot.Timing.GetValueOrDefault("resolvingSpell"));
            var row = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(Assert.Single(snapshot.Stack));
            Assert.NotEqual(id, row["stackItemId"]);
            Assert.Equal("REPLAY", row["sourceObjectId"]);
        }
        var viewing = ResolutionResult.BuildViewingFrame(game.State, [], 1, game.State.Tick).Snapshot!;
        Assert.Null(viewing.Timing.GetValueOrDefault("resolvingSpell"));
        Assert.Single(viewing.Stack);
        await game.PlayQuoted("P1", new("REPLAY", Rearguard, [], Destination: "BASE"));
        Assert.Null(game.SnapshotFor("P1").Timing.GetValueOrDefault("resolvingSpell"));
        Assert.Contains("CAST", game.State.PlayerZones["P1"].Graveyard);
        await game.Replay();
    }

    [Fact]
    public async Task ACompletedSpellDoesNotReappearWhenTheSpellItPlayedAwaitsResponses()
    {
        const string child = "UNL-091/219";
        var game = new Driver(DeckPlaySequenceTests.TopCard(
            DeckPlaySequenceTests.Position(DeckPlaySequenceTests.BlindFury), "P2_TOP", child));
        await game.Act("P1", new PlayCardCommand("PARENT", DeckPlaySequenceTests.BlindFury, []));
        await game.Top();
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act(choice.PlayerId, new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["P2_TOP"]));
        Assert.True(game.State.PendingEffectPlay!.Parent.EffectPlayCompleted);
        Assert.Null(game.SnapshotFor("P1").Timing.GetValueOrDefault("resolvingSpell"));
        await game.Act("P1", new PlayCardCommand("P2_TOP", child, []));
        await game.ColdCheckpoint();
        Assert.NotNull(game.State.PriorityPlayerId);
        Assert.Equal("P2_TOP", Assert.Single(game.State.StackItems).SourceObjectId);
        Assert.Contains("PARENT", game.State.PlayerZones["P1"].Graveyard);
        Assert.Null(game.SnapshotFor("P2").Timing.GetValueOrDefault("resolvingSpell"));
        await game.Top();
        await game.Replay();
    }
}
