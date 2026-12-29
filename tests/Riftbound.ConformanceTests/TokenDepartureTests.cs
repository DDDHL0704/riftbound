using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class TokenDepartureTests
{
    private const string Mirror = "UNL-200/219";
    private const string Return = "OGN·104/298";

    [Theory]
    [InlineData("RAD·051/167")]
    [InlineData("OGN·146/298")]
    [InlineData("OGN·207/298")]
    public async Task ASpellKeepsTheRobotItTargetedBeforeItsOwnCostRemovedIt(string spell)
    {
        var state = RadUnitEffectTestFixture.Place(Create("OGN·284/298"), "ALLY", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "MAKE", "VEN·051", "P1", "HAND");
        state = Put(state, "RETURN", Return, "P1", "HAND");
        state = Put(state, "BOON", "OGN·053/298", "P1", "HAND");
        state = Put(state, "WOUND", "VEN·008", "P1", "HAND");
        var game = new Driver(Put(state, "SPELL", spell, "P1", "HAND")) { RecoverAfterEveryCommand = false };
        await game.Act("P1", new PlayCardCommand("MAKE", "VEN·051", []));
        await game.Top();
        var location = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        await game.Act("P1", new PayCostCommand(location.Request.Id, CoreRuleEngine.RuleChoiceWindow, ["BATTLEFIELD:BF"]));
        var robot = Assert.Single(game.State.CardObjects.Values, c => c.TokenFactoryCardNo is not null);
        var id = robot.ObjectId;
        string cost;
        if (spell == "RAD·051/167")
        {
            // CN 357.3: leave only the targeted unit available to pay the return cost.
            await game.Act("P1", new PlayCardCommand("RETURN", Return, ["ALLY"]));
            await game.Top();
            cost = "RETURN_FRIENDLY_UNIT:" + id;
        }
        else
        {
            await game.Act("P1", new PlayCardCommand("BOON", "OGN·053/298", [id]));
            await game.Top();
            await game.Act("P1", new PlayCardCommand("WOUND", "VEN·008", [id]));
            await game.Top();
            Assert.Equal(3, game.State.CardObjects[id].Damage);
            Assert.True(CardBehaviorRegistry.TryGetByCardNo(spell, out var behavior));
            cost = Assert.Single(CoreRuleEngine.BoonPlayCostChoices(game.State, "P1", behavior)).Id;
        }

        await game.Act("P1", new PlayCardCommand("SPELL", spell, [id], OptionalCosts: [cost]));
        Assert.False(game.State.CardObjects.ContainsKey(id));
        var item = Assert.Single(game.State.StackItems);
        Assert.Null(item.RepeatExecutions);
        Assert.Equal(robot.ObjectGeneration, item.TargetGenerations![id]);
        var receipt = Assert.Single(item.DepartedTokenTargets!);
        Assert.Equal(new ObjectBinding(id, robot.ObjectGeneration), receipt.Target);
        Assert.Equal(robot.TokenFactoryCardNo, receipt.TokenFactoryCardNo);
        Assert.Equal(game.State.Tick, receipt.DepartedTick);
        await game.ColdCheckpoint();

        var start = game.Events().Length;
        await game.Top();
        Assert.Empty(game.State.StackItems);
        Assert.Contains("SPELL", game.State.PlayerZones["P1"].Graveyard);
        Assert.DoesNotContain(game.Events().Skip(start), e =>
            e.Event.Kind is "DAMAGE_APPLIED" or "UNIT_READIED" or "POWER_MODIFIED_UNTIL_END_OF_TURN");
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task AnImageCanTargetItselfAndPayTheBorrowedShellsDestructionCost()
    {
        var state = Put(Create(), "HEIMER", "OGN·111/298", "P2", "BASE");
        state = Put(state, "SHELL", "UNL-161/219", "P1", "BASE");
        var game = new Driver(Put(state, "MIRROR", Mirror, "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("MIRROR", Mirror, ["HEIMER"]));
        await game.Top();
        await game.Top();
        var image = Assert.Single(game.State.CardObjects.Values, c => c.TokenFactoryCardNo == P6TokenFactoryCatalog.ImageTokenCardNo);
        var ability = VenBorrowedDependentAbilityFaqTests.TemplateId(game.State, "战力 +2", image.ObjectId);
        await game.Act("P1", new ActivateAbilityCommand(image.ObjectId, ability, [image.ObjectId]));

        Assert.False(game.State.CardObjects.ContainsKey(image.ObjectId));
        var item = Assert.Single(game.State.StackItems);
        var receipt = Assert.Single(item.DepartedTokenTargets!);
        Assert.Equal(new ObjectBinding(image.ObjectId, image.ObjectGeneration), receipt.Target);
        Assert.Equal(receipt.Target, item.BorrowedExhaust!.Borrower.CeasedSource!.Source);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Empty(game.State.StackItems);
        Assert.Contains("SHELL", game.State.PlayerZones["P1"].Base);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "POWER_MODIFIED_UNTIL_END_OF_TURN");
        await game.ColdCheckpoint();
    }

    private static async Task Conquer(Driver game, string unit, string target)
    {
        await game.Act("P1", new MoveUnitCommand(unit, "BASE", "BATTLEFIELD:OTHER", []));
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PassFocusCommand());
        await Choose(game, target);
    }

    private static async Task Choose(Driver game, string target)
    {
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act(choice.PlayerId, new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [target]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WyrmlingConquestSurvivesTheImageLeaving(bool before)
    {
        var state = Put(Create(), "DRAGON", "UNL-027/219", "P2", "BASE");
        state = Put(state, "MIRROR", Mirror, "P1", "HAND");
        var game = new Driver(Put(state, "RETURN", Return, "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("MIRROR", Mirror, ["DRAGON"]));
        await game.Top();
        await game.Top();
        var image = Assert.Single(game.State.CardObjects.Values,
            card => card.TokenFactoryCardNo == P6TokenFactoryCatalog.ImageTokenCardNo);
        await Conquer(game, image.ObjectId, "ALLY");
        if (!before) await game.Top();
        await game.Act("P1", new PlayCardCommand("RETURN", Return, [image.ObjectId]));
        await game.Top();
        if (before) await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(image.ObjectId));
        Assert.Equal(state.CardObjects["ALLY"].Power + 8, game.State.CardObjects["ALLY"].Power);
        await game.ColdCheckpoint();
    }

    internal static async Task CopyWithGlasses(Driver game, string host, string face)
    {
        await game.Act("P1", new AssembleEquipmentCommand("GLASSES", host, ["ASSEMBLE_YELLOW"]));
        await game.Top();
        var choice = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        await game.Act("P1", new PayCostCommand(choice.Request.Id, "RULE_REPLACEMENT", ["COPY:" + face]));
        Assert.Equal(game.State.CardObjects[face].CardNo, game.State.CardObjects[host].CardNo);
    }

    [Theory]
    [InlineData("OGN·104/298", "HAND")]
    [InlineData("OGN·229/298", "GRAVEYARD")]
    [InlineData("OGN·102/298", "BASE")] // Banish, then play the printed unit again.
    [InlineData("UNL-204/219", "MAIN_DECK")]
    public async Task PhysicalUnitCopyingARobotReturnsToItsPrintedFace(string removal, string zone)
    {
        var state = Put(Create(), "ROBOT", "VEN·051", "P1", "HAND");
        state = Put(state, "GLASSES", "VEN·137", "P1", "HAND");
        var deck = zone == "MAIN_DECK";
        if (deck)
        {
            state = RadUnitEffectTestFixture.Place(state, "ALLY", "P1", "BATTLEFIELD", "BF");
            state = Put(Put(state, "R1", "UNL-R04", "P2", "BASE"), "R2", "UNL-R06", "P2", "BASE");
        }
        var game = new Driver(Put(state, "LEAVE", removal, deck ? "P2" : "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("ROBOT", "VEN·051", []));
        await game.Top();
        await game.PlaceTokensInBase();
        var robot = Assert.Single(game.State.CardObjects.Values, c => c.TokenFactoryCardNo is not null);
        await game.Act("P1", new PlayCardCommand("GLASSES", "VEN·137", []));
        await CopyWithGlasses(game, "ALLY", robot.ObjectId);
        if (deck)
        {
            await game.Act("P1", new EndTurnCommand());
            await game.TapRunes("P2", ["R1", "R2"]);
            await game.Act("P2", new RecycleRuneCommand("R1", ["R1", "R2"]));
        }
        await game.Act(deck ? "P2" : "P1", new PlayCardCommand("LEAVE", removal, ["ALLY"]));
        await game.Top();
        if (deck)
        {
            var request = game.State.PendingRuleChoice!.Request;
            await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", ["TOP"]));
            Assert.Equal("ALLY", game.State.PlayerZones["P1"].MainDeck[0]);
        }
        if (removal == "OGN·102/298")
        {
            Assert.Equal("STACK", game.State.ObjectLocations["ALLY"].Zone);
            Assert.Equal("BANISHED", Assert.Single(game.State.PendingEffectPlay!.Parent.DeckPlaySequence!.Queue,
                q => q.Card.ObjectId == "ALLY").OriginZone);
            Assert.Equal(state.CardObjects["ALLY"].CardNo, game.State.CardObjects["ALLY"].CardNo);
            await game.ColdCheckpoint();
            await game.PlayQuoted("P1", new PlayCardCommand("ALLY", "OGN·219/298", [], Destination: "BASE"));
        }
        Assert.Equal(zone, game.State.ObjectLocations["ALLY"].Zone);
        Assert.Equal(state.CardObjects["ALLY"].CardNo, game.State.CardObjects["ALLY"].CardNo);
        Assert.Null(game.State.DepartedTokensThisTurn);
        await game.ColdCheckpoint();
    }

    private static void AssertNotRelated(Driver game, string hidden)
    {
        foreach (var player in new[] { "P1", "P2" })
        {
            var prompt = game.PromptFor(player);
            Assert.DoesNotContain(hidden, prompt.ServerFlow!.RelatedObjectIds);
            Assert.DoesNotContain(hidden, prompt.View!.Responsibility!.RelatedObjectIds);
        }
    }

    [Fact]
    public async Task EchoedRecycledMirrorNeverNamesTheHiddenSourceInTriggerOrderText()
    {
        const string id = "MIRROR-PRIVATE";
        var state = Put(Create(), "KAISA", "OGN·112/298", "P1", "BASE") with {
            PlayerScores = new Dictionary<string, int> { ["P1"] = 3, ["P2"] = 0 } };
        state = Put(state, "GATE", "SFD·078/221", "P1", "BASE");
        var game = new Driver(Put(state, id, Mirror, "P1", "GRAVEYARD"));
        await game.Act("P1", new ActivateAbilityCommand("GATE", P4ActivatedAbilityCatalog.NextSpellEchoAbilityId, []));
        await game.Top();
        await Conquer(game, "KAISA", id);
        await game.Top();
        await game.Act("P1", new PlayCardCommand(id, Mirror, ["ENEMY"], OptionalCosts: ["ECHO"],
            RepeatChoices: [new("", ["ALLY"])]));
        await game.Top();
        Assert.Contains(id, game.State.PlayerZones["P1"].MainDeck);
        Assert.Equal(2, game.State.TriggerQueue.Count);
        foreach (var viewer in new[] { "P1", "P2", ProjectionViewers.Spectator })
            Assert.All(ResolutionResult.OrderTriggerViews(game.State, viewer), row => {
                Assert.Equal("HIDDEN", row["sourceObjectId"]);
                Assert.DoesNotContain(id, Assert.IsType<string>(row["visibleText"]));
            });
        AssertNotRelated(game, id);
        await game.ColdCheckpoint();
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: game.State.TriggerQueue.Select(t => t.TriggerId).ToArray()));
        AssertNotRelated(game, id);
        await game.Top();
        await game.Top();
        await game.Replay();
    }
}
