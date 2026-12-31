using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class RadFirstPermanentBattlefieldTests
{
    [Theory]
    [InlineData("RAD·163/167", false)]
    [InlineData("RAD·165/167", true)]
    public async Task OpponentTurnReactionConsumesTheFirstPlayAndOnlyRakelstakeTriggers(string battlefield, bool insight)
    {
        var state = Put(Position(battlefield), "REACTION", "OGN·241/298", "HAND");
        state = state with { TurnPlayerId = "P2", ActivePlayerId = "P2",
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["REPLY"] = OfficialGarenConquestBattlefieldCountTests.Printed("REPLY", "OGN·048/298", "P2") } };
        state = RadUnitEffectTestFixture.Place(state, "REPLY", "P2", "HAND");
        const string gear = "RAD·108/167";
        if (!insight)
        {
            state = Put(state, "DEPLOY", gear, "HAND", player: "P2");
            state = Put(state, "DRAW", "OGN·219/298", "MAIN_DECK", player: "P2");
        }
        var game = new Driver(state);
        await game.Act("P2", new PlayCardCommand("REPLY", "OGN·048/298", []));
        await game.Act("P2", new PassPriorityCommand());
        Assert.True(CardBehaviorRegistry.TryGetByCardNo("OGN·241/298", out var reaction));
        var requirement = PlayRequirement(game, "REACTION");
        Assert.Contains("BATTLEFIELD:BF", Destinations(requirement));
        Assert.Equal(reaction.ManaCost, requirement.GetProperty("minimumManaCost").GetInt32());
        Assert.False(requirement.TryGetProperty("manaCostByDestination", out _));
        await game.Act("P1", new PlayCardCommand("REACTION", reaction.CardNo, [], Destination: "BATTLEFIELD:BF"));
        Assert.Equal(30 - reaction.ManaCost, game.State.RunePools["P1"].Mana);
        Assert.Equal(insight ? 1 : 0, game.State.StackItems.Count(s => s.InsightContext?.Kind == "FIRST_PERMANENT"));
        Assert.Contains(game.State.UntilEndOfTurnEffects, e => e.StartsWith("BATTLEFIELD_PERMANENT_PLAY_THIS_TURN:", StringComparison.Ordinal));
        if (!insight)
        {
            await game.Top();
            var deploy = PlayRequirement(game, "DEPLOY", "P2");
            Assert.Equal(new[] { "BATTLEFIELD:BF" }, Destinations(deploy));
            Assert.Equal(0, deploy.GetProperty("minimumManaCost").GetInt32());
            Assert.False(deploy.TryGetProperty("manaCostByDestination", out _));
            var mana = game.State.RunePools["P2"].Mana;
            await game.PlayQuoted("P2", new PlayCardCommand("DEPLOY", gear, [], Destination: "BATTLEFIELD:BF"));
            Assert.Equal(mana, game.State.RunePools["P2"].Mana);
        }
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RakelstakeInsightsOnceForThePlayerWhoPlayedHere(bool recycle)
    {
        var state = Position("RAD·165/167");
        state = Put(state, "DECK-FIRST", "OGN·219/298", "MAIN_DECK");
        state = Put(state, "DECK-SECOND", "OGN·219/298", "MAIN_DECK");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("FIRST", "OGN·219/298", [], Destination: "BATTLEFIELD:BF"));
        var trigger = Assert.Single(game.State.StackItems);
        Assert.Equal("P1", trigger.ControllerId);
        Assert.Equal("FIRST_PERMANENT", trigger.InsightContext!.Kind);
        await game.Top();
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(["DECK-FIRST"], choice.LegalObjectIds);
        var illegal = new ChooseCardsCommand(choice.ChoiceId, "INSIGHT", ["DECK-SECOND"]);
        var hash = MatchStateHasher.Hash(game.State);
        var rejected = await new CoreRuleEngine().ResolveAsync(game.State,
            new("wrong-insight-card", "P1", illegal.CmdType), illegal, default);
        Assert.False(rejected.Accepted);
        Assert.Equal(hash, MatchStateHasher.Hash(rejected.State));
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, "INSIGHT", recycle ? ["DECK-FIRST"] : []));
        Assert.Equal(recycle ? new[] { "DECK-SECOND", "DECK-FIRST" } : ["DECK-FIRST", "DECK-SECOND"],
            game.State.PlayerZones["P1"].MainDeck);
        await game.Act("P1", new PlayCardCommand("SECOND", "OGN·219/298", [], Destination: "BATTLEFIELD:BF"));
        Assert.Empty(game.State.TriggerQueue);
        Assert.Empty(game.State.StackItems);
        await game.Replay();
    }

    [Fact]
    public async Task RakelstakeIgnoresBasePlaysAndEmptyDeckInsightDoesNotBurnOut()
    {
        var game = new Driver(Position("RAD·165/167"));
        await game.Act("P1", new PlayCardCommand("FIRST", "OGN·219/298", [], Destination: "BASE"));
        Assert.Empty(game.State.TriggerQueue);
        await game.Act("P1", new PlayCardCommand("SECOND", "OGN·219/298", [], Destination: "BATTLEFIELD:BF"));
        Assert.Equal("FIRST_PERMANENT", Assert.Single(game.State.StackItems).InsightContext!.Kind);
        await game.Top();
        Assert.Null(game.State.PendingCardChoice);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind.Contains("BURN", StringComparison.Ordinal));
        await game.Replay();
    }

    [Theory]
    [InlineData("BATTLEFIELD:BF", 1)]
    [InlineData("BASE", 0)]
    public async Task WindsweptPlazaQuotesAndPaysOnlyTheFirstPermanentHere(string destination, int reduction)
    {
        var game = new Driver(Position());
        Assert.True(CardBehaviorRegistry.TryGetByCardNo("OGN·219/298", out var unit));
        AssertDestinationPrices(PlayRequirement(game, "FIRST"), unit.ManaCost, unit.ManaCost - 1);
        var first = new PlayCardCommand("FIRST", unit.CardNo, [], Destination: destination);
        var quote = new CoreRuleEngine().PreviewPlayCard(game.State, "P1", PlayCostPreviewTests.Request(game.State, first));
        Assert.True(quote.CanPay, quote.Message);
        Assert.Equal(unit.ManaCost - reduction, quote.Cost!.Mana);
        await game.Act("P1", first);
        Assert.Equal(30 - unit.ManaCost + reduction, game.State.RunePools["P1"].Mana);
        AssertDestinationPrices(PlayRequirement(game, "SECOND"), unit.ManaCost, unit.ManaCost - 1 + reduction);
        await game.Act("P1", new PlayCardCommand("SECOND", unit.CardNo, [], Destination: destination));
        Assert.Equal(30 - 2 * unit.ManaCost + reduction, game.State.RunePools["P1"].Mana);
        await game.Replay();
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 3)]
    public async Task WindsweptPlazaOffersEnoughRuneTapsForBase(bool controlled, int availableMana)
    {
        const string unit = "OGN·219/298";
        const int printedMana = 4;
        var state = Position();
        if (!controlled)
        {
            state = RadUnitEffectTestFixture.Place(state, "ANCHOR", "P1", "BASE");
            state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["BF"] = state.CardObjects["BF"] with { ControllerId = null } } };
        }
        state = state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(availableMana, 0) } };
        for (var i = 0; i < printedMana - availableMana; i++)
        {
            var runeId = $"RUNE-{i}";
            state = VoluntaryPaymentResourceChoicesTests.WithRune(state, RuneTrait.Yellow, runeId);
            state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                [runeId] = state.CardObjects[runeId] with { IsExhausted = false } } };
        }

        var game = new Driver(state);
        var requirement = PlayRequirement(game, "FIRST");
        if (controlled)
            AssertDestinationPrices(requirement, printedMana, printedMana - 1);
        else
        {
            Assert.Equal(new[] { "BASE" }, Destinations(requirement));
            Assert.Equal(printedMana, requirement.GetProperty("minimumManaCost").GetInt32());
            Assert.False(requirement.TryGetProperty("manaCostByDestination", out _));
        }

        var taps = requirement.GetProperty("paymentResourceChoices").EnumerateArray()
            .Select(choice => choice.GetProperty("id").GetString()!)
            .Where(id => id.StartsWith("TAP_RUNE:", StringComparison.Ordinal)).ToArray();
        Assert.Equal(printedMana - availableMana, taps.Length);
        await game.PlayQuoted("P1", new PlayCardCommand("FIRST", unit, [], OptionalCosts: taps, Destination: "BASE"));
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        Assert.Equal("BASE", game.State.ObjectLocations["FIRST"].Zone);
        await game.Replay();
    }

    [Fact]
    public async Task WindsweptPlazaDiscountsDeployAndSharesTheFirstPlayWithUnits()
    {
        const string gear = "RAD·108/167";
        var state = Put(Position(), "OTHER", "OGN·294/298", "BATTLEFIELD", "OTHER");
        // The equipment can deploy on either field. Only BF is controlled for the next unit.
        state = CommonTriggerTimingTests.Change(state, "OTHER", field => field with { ControllerId = null });
        state = Put(state, "GEAR", gear, "HAND");
        var game = new Driver(Put(state, "BASE-GEAR", "RAD·012/167", "HAND"));
        var baseGear = PlayRequirement(game, "BASE-GEAR");
        Assert.Equal(1, baseGear.GetProperty("minimumManaCost").GetInt32());
        Assert.Equal(JsonValueKind.Null, baseGear.GetProperty("destinationChoices").ValueKind);
        Assert.False(baseGear.TryGetProperty("manaCostByDestination", out _));

        var requirement = PlayRequirement(game, "GEAR");
        Assert.Equal(new[] { "BATTLEFIELD:BF", "BATTLEFIELD:OTHER" }, Destinations(requirement));
        Assert.Equal(0, requirement.GetProperty("minimumManaCost").GetInt32());
        var prices = requirement.GetProperty("manaCostByDestination");
        Assert.Equal(0, prices.GetProperty("BATTLEFIELD:BF").GetInt32());
        Assert.Equal(1, prices.GetProperty("BATTLEFIELD:OTHER").GetInt32());

        await game.PlayQuoted("P1", new PlayCardCommand("GEAR", gear, [], Destination: "BATTLEFIELD:BF"));
        Assert.Equal(30, game.State.RunePools["P1"].Mana);
        Assert.Equal("BF", game.State.ObjectLocations["GEAR"].BattlefieldObjectId);
        AssertDestinationPrices(PlayRequirement(game, "FIRST"), 4, 4);
        await game.Replay();
    }

    [Fact]
    public async Task BasePlayAndRejectedPlayDoNotConsumeTheLocalReduction()
    {
        var game = new Driver(Position());
        await game.Act("P1", new PlayCardCommand("FIRST", "OGN·219/298", [], Destination: "BASE"));
        var hash = MatchStateHasher.Hash(game.State);
        var rejected = await new CoreRuleEngine().ResolveAsync(game.State,
            new("invalid-plaza", "P1", CommandTypes.PlayCard),
            new PlayCardCommand("MISSING", "OGN·219/298", [], Destination: "BATTLEFIELD:BF"), default);
        Assert.False(rejected.Accepted);
        Assert.Equal(hash, MatchStateHasher.Hash(rejected.State));
        Assert.True(CardBehaviorRegistry.TryGetByCardNo("OGN·219/298", out var unit));
        var mana = game.State.RunePools["P1"].Mana;
        await game.Act("P1", new PlayCardCommand("SECOND", unit.CardNo, [], Destination: "BATTLEFIELD:BF"));
        Assert.Equal(mana - unit.ManaCost + 1, game.State.RunePools["P1"].Mana);
        await game.Replay();
    }

    [Fact]
    public async Task FirstPermanentUsesAreIndependentForEachBattlefield()
    {
        var state = Put(Position(), "OTHER", "RAD·163/167", "BATTLEFIELD", "OTHER");
        state = Put(state, "OTHER-ANCHOR", "OGN·219/298", "BATTLEFIELD", "OTHER");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("FIRST", "OGN·219/298", [], Destination: "BATTLEFIELD:BF"));
        await game.Act("P1", new PlayCardCommand("SECOND", "OGN·219/298", [], Destination: "BATTLEFIELD:OTHER"));
        Assert.True(CardBehaviorRegistry.TryGetByCardNo("OGN·219/298", out var unit));
        Assert.Equal(30 - 2 * unit.ManaCost + 2, game.State.RunePools["P1"].Mana);
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoveryRejectsMissingAndForgedBattlefieldPlayUses(bool forge)
    {
        var game = new Driver(Position());
        await game.Act("P1", new PlayCardCommand("FIRST", "OGN·219/298", [], Destination: "BATTLEFIELD:BF"));
        var uses = game.State.UntilEndOfTurnEffects.Where(e => e.StartsWith("BATTLEFIELD_PERMANENT_PLAY_THIS_TURN:")).ToArray();
        var actual = Assert.Single(uses);
        var changed = game.State with { UntilEndOfTurnEffects = forge
            ? game.State.UntilEndOfTurnEffects.Append(actual.Replace("P1", "P2", StringComparison.Ordinal)).ToArray()
            : game.State.UntilEndOfTurnEffects.Where(e => e != actual).ToArray() };
        var commands = game.Commands();
        var errors = MatchRecoveryValidator.Validate(changed.RoomId, commands[^1].CompletedEventSequence,
            commands, game.Events(), new Dictionary<string, RecoveredPlayerView>(), changed, changed.Tick);
        Assert.Contains("battlefield permanent play uses differ from accepted play history", errors);
    }

    [Theory]
    [InlineData(MatchStatuses.Seating, "SERIES_GAME_COMPLETED")]
    [InlineData(MatchStatuses.InProgress, "MATCH_STARTED")]
    public async Task RecoveryIgnoresPreviousGamesBattlefieldPlayUses(string status, string boundaryKind)
    {
        var game = new Driver(Position() with { TurnNumber = 1 });
        await game.Act("P1", new PlayCardCommand("FIRST", "OGN·219/298", [], Destination: "BATTLEFIELD:BF"));
        Assert.Contains(game.State.UntilEndOfTurnEffects,
            use => use.StartsWith("BATTLEFIELD_PERMANENT_PLAY_THIS_TURN:", StringComparison.Ordinal));

        var play = Assert.Single(game.Commands());
        var boundary = new RecoveredCommand("P1", "series-boundary", CommandTypes.Ready, null,
            play.CompletedTick, play.CompletedTick + 1, play.CompletedEventSequence,
            play.CompletedEventSequence + 1, true, null);
        var events = game.Events().Append(new RecoveredEvent(boundary.CompletedEventSequence, boundary.CompletedTick,
            0, new GameEvent(boundaryKind, "", new Dictionary<string, object?>()))).ToArray();
        var state = game.State with
        {
            Status = status,
            SeriesState = status == MatchStatuses.Seating
                ? RadActivatedBattlefieldRecoveryTests.AfterFirstSeriesGame(game.State) : game.State.SeriesState,
            Tick = boundary.CompletedTick,
            UntilEndOfTurnEffects = []
        };
        var errors = MatchRecoveryValidator.Validate(state.RoomId, boundary.CompletedEventSequence,
            [play, boundary], events, new Dictionary<string, RecoveredPlayerView>(), state, state.Tick);

        Assert.DoesNotContain("battlefield permanent play uses differ from accepted play history", errors);
    }

    private static JsonElement PlayRequirement(Driver game, string source, string player = "P1")
    {
        var candidate = Assert.Single(game.PromptFor(player).Candidates!, choice => choice.Action == CommandTypes.PlayCard);
        Assert.True(candidate.Enabled);
        return Assert.Single(JsonSerializer.SerializeToElement(candidate.Metadata!["sourceRequirements"], new JsonSerializerOptions(JsonSerializerDefaults.Web))
            .EnumerateArray(), row => row.GetProperty("sourceObjectId").GetString() == source);
    }

    private static string[] Destinations(JsonElement requirement) => requirement.GetProperty("destinationChoices").EnumerateArray()
        .Select(choice => choice.GetProperty("id").GetString()!).Order(StringComparer.Ordinal).ToArray();

    private static void AssertDestinationPrices(JsonElement requirement, int basePrice, int fieldPrice)
    {
        Assert.Equal(new[] { "BASE", "BATTLEFIELD:BF" }, Destinations(requirement));
        Assert.Equal(fieldPrice, requirement.GetProperty("minimumManaCost").GetInt32());
        if (basePrice == fieldPrice)
        {
            Assert.False(requirement.TryGetProperty("manaCostByDestination", out _));
            return;
        }

        var prices = requirement.GetProperty("manaCostByDestination");
        Assert.Equal(Destinations(requirement), prices.EnumerateObject().Select(entry => entry.Name).Order(StringComparer.Ordinal));
        Assert.Equal(basePrice, prices.GetProperty("BASE").GetInt32());
        Assert.Equal(fieldPrice, prices.GetProperty("BATTLEFIELD:BF").GetInt32());
    }

    private static MatchState Position(string battlefieldCardNo = "RAD·163/167")
    {
        var state = new MatchState("RAD-FIRST-PERMANENT", 0, 5, "P1",
            new Dictionary<string, string> { ["P1"] = "P1", ["P2"] = "P2" },
            status: MatchStatuses.InProgress, readyPlayerIds: ["P1", "P2"], turnPlayerId: "P1",
            phase: MatchPhases.Main, timingState: TimingStates.NeutralOpen,
            playerZones: new Dictionary<string, PlayerZones> { ["P1"] = PlayerZones.Empty, ["P2"] = PlayerZones.Empty },
            runePools: new Dictionary<string, RunePool> { ["P1"] = new(30, 30), ["P2"] = new(30, 30) }, seed: 564);
        state = Put(state, "BF", battlefieldCardNo, "BATTLEFIELD", "BF");
        state = Put(state, "ANCHOR", "OGN·219/298", "BATTLEFIELD", "BF");
        state = Put(state, "FIRST", "OGN·219/298", "HAND");
        return Put(state, "SECOND", "OGN·219/298", "HAND");
    }

    private static MatchState Put(MatchState state, string id, string no, string zone, string? field = null, string player = "P1")
    {
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            [id] = OfficialGarenConquestBattlefieldCountTests.Printed(id, no, player) } };
        return RadUnitEffectTestFixture.Place(state, id, player, zone, field);
    }
}
