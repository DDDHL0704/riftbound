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
        await game.ColdCheckpoint();
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: game.State.TriggerQueue.Select(t => t.TriggerId).ToArray()));
        await game.Top();
        await game.Top();
        await game.Replay();
    }
}
