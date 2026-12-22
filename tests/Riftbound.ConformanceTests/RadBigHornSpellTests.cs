using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.StandbyDefendObserverTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class RadBigHornSpellTests
{
    private const string Spell = "RAD·047/167";
    private const string UnitCard = "OGN·001/298";
    private const string Burst = "UNL-069/219";

    [Fact]
    public async Task TwoFaeriesSpendTwoUsesBeforeOrderingAndRespondingThenTheLegendSpendsTheLast()
    {
        var initial = AttackDamageDistributionTests.Spell(BurstPosition(), "RESPONSE", "VEN·052", "P2");
        Assert.True(PrintedCardFactory.TryCreate("LEGEND", "P1", "UNL-189/219", out var legend));
        initial = initial with {
            CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) { ["LEGEND"] = legend },
            PlayerZones = new Dictionary<string, PlayerZones>(initial.PlayerZones) {
                ["P1"] = initial.PlayerZones["P1"] with { LegendZone = ["LEGEND"] } },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(initial.ObjectLocations) { ["LEGEND"] = new("P1", "LEGEND") }
        };
        var game = new Driver(initial);
        await Cast(game, "GRANT", Spell);
        await Cast(game, "BURST", Burst);
        Assert.Equal(1, DrawGrants(game.State));
        Assert.Equal(0, Draws(game));
        var tokens = Faeries(game);
        Assert.Equal(tokens, game.State.TriggerQueue.Select(t => t.TurnUnitPlayDraw!.Unit.ObjectId));
        Assert.Equal([0, 1], game.State.TriggerQueue.Select(t => t.TurnUnitPlayDraw!.Grant.ExecutionIndex));
        await OrderDraws(game);
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("RESPONSE", "VEN·052", [tokens[1]], Mode: "REDUCE_ENEMY"));
        await game.Top();
        Assert.Equal(1, DrawGrants(game.State));
        Assert.Equal(2, game.State.StackItems.Count);
        await game.Top();
        await game.Top();
        Assert.Equal(2, Draws(game));
        Assert.Equal(1, DrawGrants(game.State));

        await game.Act("P1", new LegendActCommand("LEGEND", LegendActionAbilityCatalog.LilliaLegendAbilityId,
            [], ["SPEND_MANA:2"]));
        await game.Top();
        await game.PlaceTokensInBase();
        Assert.Equal(2, Assert.Single(game.State.StackItems).TurnUnitPlayDraw!.Grant.ExecutionIndex);
        await game.Top();
        Assert.Equal(0, DrawGrants(game.State));
        Assert.Equal(3, Draws(game));
        await game.Act("P1", new PlayCardCommand("UNIT", UnitCard, [], Destination: "BASE"));
        Assert.Empty(game.State.StackItems);
        Assert.Empty(game.State.TriggerQueue);
        Assert.Equal(3, Draws(game));
        await RideTheWindCurrentMovementTests.Replay(initial, game);
    }

    [Fact]
    public async Task ASecondBurstOnlyUsesTheLastOpportunityOnItsFirstFaerie()
    {
        var initial = AttackDamageDistributionTests.Spell(BurstPosition(), "SECOND", Burst, "P1");
        var game = new Driver(initial);
        await Cast(game, "GRANT", Spell);
        await Cast(game, "BURST", Burst);
        await OrderDraws(game);
        await game.Top();
        await game.Top();
        Assert.Equal(1, DrawGrants(game.State));
        await Cast(game, "SECOND", Burst);
        Assert.Equal(4, Faeries(game).Length);
        Assert.Equal(Faeries(game)[2], Assert.Single(game.State.StackItems).TurnUnitPlayDraw!.Unit.ObjectId);
        Assert.Equal(0, DrawGrants(game.State));
        await game.Top();
        Assert.Equal(3, Draws(game));
        await RideTheWindCurrentMovementTests.Replay(initial, game);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoWindowsEachTriggerOncePerFaerieWhetherFromTwoSpellsOrEcho(bool echo)
    {
        var initial = echo ? BurstPosition() with { UntilEndOfTurnEffects = [EchoCostRules.GrantPrefix + "P1"] }
            : AttackDamageDistributionTests.Spell(BurstPosition(), "SECOND", Spell, "P1");
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("GRANT", Spell, [], OptionalCosts: echo ? ["ECHO"] : []));
        await game.Top();
        if (!echo) await Cast(game, "SECOND", Spell);
        Assert.Equal(6, DrawGrants(game.State));
        await Cast(game, "BURST", Burst);
        Assert.Equal(2, DrawGrants(game.State));
        var grants = game.State.TriggerQueue.Select(t => t.TurnUnitPlayDraw!).ToArray();
        Assert.Equal(4, grants.Select(c => c.Grant.Marker).Distinct().Count());
        foreach (var token in Faeries(game))
        {
            var windows = grants.Where(c => c.Unit.ObjectId == token)
                .Select(c => (c.Grant.StackItemId, c.Grant.ExecutionIndex / 3)).Distinct();
            Assert.Equal(2, windows.Count());
        }
        await OrderDraws(game);
        for (var i = 0; i < 4; ++i) await game.Top();
        Assert.Equal(4, Draws(game));
        await RideTheWindCurrentMovementTests.Replay(initial, game);
    }

    private static MatchState BurstPosition() =>
        AttackDamageDistributionTests.Spell(TurnUnitPlayGrantsTests.Position(Spell), "BURST", Burst, "P1");

    private static async Task Cast(Driver game, string id, string card)
    {
        await game.Act("P1", new PlayCardCommand(id, card, []));
        await game.Top();
        await game.PlaceTokensInBase();
    }

    private static string[] Faeries(Driver game) => game.Events().Where(e => e.Event.Kind == "UNIT_TOKEN_CREATED")
        .Select(e => (string)e.Event.Payload["tokenObjectId"]!).ToArray();

    private static async Task OrderDraws(Driver game)
    {
        // Driver restores the journal after every command. Order from the restored prompt.
        var prompt = game.PromptFor("P1");
        Assert.Equal(PromptTypes.OrderTriggers, prompt.View?.Type);
        var candidate = Assert.Single(prompt.Candidates!, c => c.Action == CommandTypes.OrderTriggers && c.Enabled);
        var metadata = JsonSerializer.SerializeToElement(candidate.Metadata, JsonSerializerOptions.Web);
        var ids = metadata.GetProperty("orderedTriggerIds").Deserialize<string[]>()!;
        Assert.Equal(game.State.TriggerQueue.Select(t => t.TriggerId).Order(), ids.Order());
        Assert.Equal(ids.Order(), metadata.GetProperty("reorderableTriggerIds").Deserialize<string[]>()!.Order());
        Array.Reverse(ids);
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: ids));
        Assert.Equal(ids.Select(id => "ordered-" + id), game.State.StackItems.Reverse().Select(t => t.StackItemId));
    }

    [Fact]
    public async Task BigHornDrawsForExactlyTheNextThreeFriendlyUnitPlays()
    {
        var initial = AddUnits(TurnUnitPlayGrantsTests.Position(Spell), "UNIT2", "UNIT3", "UNIT4");
        var driver = new StandbyDefendObserverTests.Driver(initial);

        await driver.Act("P1", new PlayCardCommand("GRANT", Spell, []));
        var beforeResolution = driver.State.PlayerZones["P1"];
        await driver.Top();
        Assert.DoesNotContain(driver.Events(), e => e.Event.Kind == "CARD_DRAWN");
        Assert.Equal(beforeResolution.Hand, driver.State.PlayerZones["P1"].Hand);
        Assert.Equal(beforeResolution.MainDeck, driver.State.PlayerZones["P1"].MainDeck);
        Assert.Equal(3, DrawGrants(driver.State));

        foreach (var (id, expectedRemaining) in new[] { ("UNIT", 2), ("UNIT2", 1), ("UNIT3", 0) })
        {
            var played = await driver.Act("P1", new PlayCardCommand(id, UnitCard, [], Destination: "BASE"));
            Assert.DoesNotContain(played.Events, e => e.Kind == "CARD_DRAWN");
            Assert.Single(driver.State.StackItems, item => item.TurnUnitPlayDraw?.Grant.Kind == "PLAY_DRAW");
            Assert.Equal(expectedRemaining, DrawGrants(driver.State));
            var resolved = await driver.Top();
            var draw = Assert.Single(resolved.Events, e => e.Kind == "CARD_DRAWN");
            Assert.Equal("P1", draw.Payload["playerId"]);
            Assert.Equal(1, Convert.ToInt32(draw.Payload["count"]));
        }

        await driver.Act("P1", new PlayCardCommand("UNIT4", UnitCard, [], Destination: "BASE"));
        Assert.Equal(0, DrawGrants(driver.State));
        Assert.DoesNotContain(driver.State.StackItems, item => item.TurnUnitPlayDraw?.Grant.Kind == "PLAY_DRAW");
        Assert.Equal(3, Draws(driver));
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
    }

    [Fact]
    public async Task BigHornLosesUnusedDrawGrantsAtTurnEnd()
    {
        var initial = TurnUnitPlayGrantsTests.Position(Spell);
        var driver = new StandbyDefendObserverTests.Driver(initial);

        await driver.Act("P1", new PlayCardCommand("GRANT", Spell, []));
        await driver.Top();
        await driver.Act("P1", new PlayCardCommand("UNIT", UnitCard, [], Destination: "BASE"));
        await driver.Top();
        Assert.Equal(2, DrawGrants(driver.State));

        var next = await driver.Act("P1", new EndTurnCommand());
        await TurnSequenceTestDriver.Complete(next, (player, command) => new(driver.Act(player, command)));

        Assert.Equal(initial.TurnNumber + 1, driver.State.TurnNumber);
        Assert.Equal(0, DrawGrants(driver.State));
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
    }

    [Fact]
    public async Task BigHornDrawTriggerSurvivesThePlayedUnitReturningToHand()
    {
        var initial = TurnUnitPlayGrantsTests.Position(Spell);
        initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["UNIT"] = initial.CardObjects["UNIT"] with { Power = 3 } } };
        initial = AttackDamageDistributionTests.Spell(initial, "RETURN", "VEN·052", "P1");
        var driver = new StandbyDefendObserverTests.Driver(initial);

        await driver.Act("P1", new PlayCardCommand("GRANT", Spell, []));
        await driver.Top();
        var drawsBefore = Draws(driver);
        await driver.Act("P1", new PlayCardCommand("UNIT", UnitCard, [], Destination: "BASE"));
        var returned = await driver.Act("P1", new PlayCardCommand("RETURN", "VEN·052", ["UNIT"], Mode: "RETURN_FRIENDLY"));
        Assert.True(returned.Accepted, returned.ErrorMessage);
        for (var step = 0; step < 8 && driver.State.ObjectLocations["UNIT"].Zone != "HAND"; step++)
        {
            var priority = driver.State.PriorityPlayerId;
            if (priority is null) break;
            await driver.Act(priority, new PassPriorityCommand());
        }
        Assert.True(driver.State.ObjectLocations["UNIT"].Zone == "HAND",
            $"zone={driver.State.ObjectLocations["UNIT"].Zone}, stack={string.Join(',', driver.State.StackItems.Select(i => i.EffectKind))}, priority={driver.State.PriorityPlayerId}, events={string.Join(',', driver.Events().Select(e => e.Event.Kind))}");
        var resolved = await driver.Top();

        Assert.Contains(resolved.Events, e => e.Kind == "CARD_DRAWN" && Equals(e.Payload["playerId"], "P1"));
        Assert.Equal(2, DrawGrants(driver.State));
        Assert.Equal(drawsBefore + 1, Draws(driver));
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
    }

    [Fact]
    public async Task BigHornSpectatorRecoveryRedactsItsSourceAfterReturningToHand()
    {
        var initial = AttackDamageDistributionTests.Spell(
            TurnUnitPlayGrantsTests.Position(Spell), "ANNIE", "OGS·010/024", "P1");
        var driver = new StandbyDefendObserverTests.Driver(initial);

        await driver.Act("P1", new PlayCardCommand("GRANT", Spell, []));
        await driver.Top();
        await driver.Act("P1", new PlayCardCommand("ANNIE", "OGS·010/024", [], Destination: "BASE"));
        for (var step = 0; step < 12 && driver.State.ObjectLocations["GRANT"].Zone != "HAND"; step++)
        {
            if (driver.State.TriggerQueue.Count > 0)
                await driver.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: driver.State.TriggerQueue.Select(t => t.TriggerId).ToArray()));
            else if (driver.State.PendingCardChoice is { } choice)
                await driver.Act(choice.PlayerId, new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["GRANT"]));
            else if (driver.State.PriorityPlayerId is { } priority)
                await driver.Act(priority, new PassPriorityCommand());
            else
                Assert.Fail("Big Horn must expose its return choice or response window.");
        }

        Assert.Equal("HAND", driver.State.ObjectLocations["GRANT"].Zone);
        var spectator = MatchReplayRedactor.BuildSpectatorFrame(driver.State.RoomId, driver.State.Tick, 0, [], driver.State);
        Assert.Empty(MatchRecoveryValidator.ValidateComponentStateAndViews(driver.State, spectatorReplayFrame: spectator));
    }

    [Fact]
    public async Task BigHornDoesNotCreateAHiddenGrantWithoutResolvingTheSpell()
    {
        var initial = AddUnits(TurnUnitPlayGrantsTests.Position(Spell), "UNIT2");
        var driver = new StandbyDefendObserverTests.Driver(initial);

        await driver.Act("P1", new PlayCardCommand("UNIT", UnitCard, [], Destination: "BASE"));

        Assert.Equal(0, DrawGrants(driver.State));
        Assert.DoesNotContain(driver.State.TriggerQueue, trigger => trigger.TurnUnitPlayBoon?.Grant.Kind == "PLAY_DRAW");
        Assert.Equal(0, Draws(driver));
        await RideTheWindCurrentMovementTests.Replay(initial, driver);
    }

    [Fact]
    public async Task BigHornPlayDrawMarkerRejectsForgedKindDuringRecovery()
    {
        var driver = new StandbyDefendObserverTests.Driver(TurnUnitPlayGrantsTests.Position(Spell));
        await driver.Act("P1", new PlayCardCommand("GRANT", Spell, []));
        await driver.Top();
        var marker = driver.State.UntilEndOfTurnEffects.First(e => e.StartsWith("TURN_UNIT_PLAY_GRANT|"));
        var fields = marker.Split('|');
        fields[8] = "READY_ENTRY";
        var corrupted = driver.State with {
            UntilEndOfTurnEffects = driver.State.UntilEndOfTurnEffects
                .Select(e => e == marker ? string.Join('|', fields) : e).ToArray() };

        Assert.Contains(OfficialInsightAndSpellLockTests.Errors(corrupted), e => e.Contains("temporary unit play grant"));
    }

    private static int DrawGrants(MatchState state)
        => state.UntilEndOfTurnEffects.Count(e => e.StartsWith("TURN_UNIT_PLAY_GRANT|"));

    private static int Draws(StandbyDefendObserverTests.Driver driver)
        => driver.Events().Where(e => e.Event.Kind == "CARD_DRAWN")
            .Sum(e => Convert.ToInt32(e.Event.Payload["count"]));

    private static MatchState AddUnits(MatchState state, params string[] ids)
    {
        var cards = state.CardObjects.ToDictionary(p => p.Key, p => p.Value);
        var locations = state.ObjectLocations.ToDictionary(p => p.Key, p => p.Value);
        var zones = state.PlayerZones.ToDictionary(p => p.Key, p => p.Value);
        foreach (var id in ids)
        {
            cards[id] = new(id, cardNo: UnitCard, manaCost: 1, power: 1, ownerId: "P1", controllerId: "P1",
                tags: [CardObjectTags.UnitCard]);
            locations[id] = new("P1", "HAND");
            zones["P1"] = zones["P1"] with { Hand = zones["P1"].Hand.Append(id).ToArray() };
        }
        return state with { CardObjects = cards, ObjectLocations = locations, PlayerZones = zones };
    }
}
