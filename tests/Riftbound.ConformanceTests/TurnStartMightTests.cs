using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

// OGN·028, VEN·172 Draven: 把你的分数加到我的战力上。
// CN 315.2.b, 709: the points of a new turn are scored after its first steps, and a unit that reaches 5 by them becomes powerful then.
public sealed class TurnStartMightTests
{
    private const string Fiora = "SFD·180/221", FioraLegend = "SFD·205/221";

    // P2 is about to end the turn. The player with Draven has 1 point, so Draven has 4 might.
    private static MatchState Position(string draven, string player)
    {
        var state = Put(Create(), "DRAVEN", draven, player, "BASE");
        for (var i = 0; i < 4; i++) state = Put(state, "P1-RUNE" + i, "SFD·R05", "P1", "RUNE_DECK");
        return state with { TurnPlayerId = "P2", ActivePlayerId = "P2",
            PlayerScores = new Dictionary<string, int> { ["P1"] = player == "P1" ? 1 : 0, ["P2"] = player == "P2" ? 1 : 0 } };
    }

    private static void BecamePowerful(Driver game, string player, int before = 4)
    {
        Assert.Equal((MatchPhases.TurnStart, "P1"), (game.State.Phase, game.State.TurnPlayerId));
        Assert.Equal(2, game.State.PlayerScores[player]);
        var mighty = Assert.Single(game.State.StackItems).MightySkill!;
        Assert.Equal(("DRAVEN", before, 5), (mighty.Unit.ObjectId, mighty.BeforeMight, mighty.AfterMight));
    }

    // SFD·180: 当你控制的一名单位变为强力时，你可以选择支付黄色，以此让其变为活跃状态。
    [Theory]
    [InlineData("OGN·028/298")] [InlineData("VEN·172")]
    public async Task APointForHoldingMakesDravenPowerful(string draven)
    {
        var state = Put(Put(Position(draven, "P1"), "ALLY", "OGN·219/298", "P1", "BATTLEFIELD", "BF"), "FIORA", Fiora, "P1", "BASE");
        var game = new Driver(Put(state, "YELLOW", "SFD·R06", "P1", "BASE"));
        await game.Act("P2", new EndTurnCommand());

        BecamePowerful(game, "P1");
        Assert.Equal(4, game.State.PlayerZones["P1"].RuneDeck.Count);
        await game.Act("P1", new PayCostCommand(game.State.PendingPayment!.PaymentId, "MIGHTY_SKILL_COST", ["RECYCLE_RUNE:YELLOW", "SPEND_POWER:yellow:1"]));
        await game.Top();
        Assert.Contains(game.Events(), e => e.Event.Kind == "UNIT_READIED");
        // The rest of the turn start follows once.
        Assert.Equal((MatchPhases.Main, 2, 1), (game.State.Phase, game.State.PlayerScores["P1"], game.State.PlayerZones["P1"].Hand.Count));
        Assert.Equal(["P1-RUNE2", "P1-RUNE3", "YELLOW"], game.State.PlayerZones["P1"].RuneDeck);
        await game.Replay();
    }

    // SFD·205: 当你的一名单位变为强力时，你可以选择让我变为休眠状态，以此召出一枚休眠的符文。
    [Fact]
    public async Task TheRuneOfTheLegendComesBeforeThoseOfTheTurn()
    {
        var state = Put(Position("OGN·028/298", "P1"), "ALLY", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        var game = new Driver(Put(state, "LEGEND", FioraLegend, "P1", "LEGEND"));
        await game.Act("P2", new EndTurnCommand());

        BecamePowerful(game, "P1");
        var choice = game.State.PendingCardChoice!;
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, choice.LegalObjectIds.Take(1).ToArray()));
        await game.Top();
        Assert.True(game.State.CardObjects["LEGEND"].IsExhausted);
        Assert.Equal([true, false, false], new[] { "P1-RUNE0", "P1-RUNE1", "P1-RUNE2" }.Select(id => game.State.CardObjects[id].IsExhausted));
        Assert.Equal((MatchPhases.Main, 1), (game.State.Phase, game.State.PlayerZones["P1"].RuneDeck.Count));
        await game.Replay();
    }

    // P1 has to draw from an empty deck, and P2 gets the point.
    [Fact]
    public async Task APointForTheBurnoutOfTheOpponentMakesDravenPowerful()
    {
        var state = Put(Put(Position("OGN·028/298", "P2"), "FIORA", Fiora, "P2", "BASE"), "OLD", "OGN·219/298", "P1", "GRAVEYARD");
        state = state with { PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
            ["P1"] = state.PlayerZones["P1"] with { MainDeck = [], Graveyard = [.. state.PlayerZones["P1"].MainDeck, "OLD"] } },
            ObjectLocations = state.ObjectLocations.ToDictionary(e => e.Key, e => e.Key.StartsWith("P1-D") ? new ObjectLocationState("P1", "GRAVEYARD") : e.Value) };
        var game = new Driver(state);
        await game.Act("P2", new EndTurnCommand());

        BecamePowerful(game, "P2");
        await game.Act("P2", new PayCostCommand(game.State.PendingPayment!.PaymentId, "MIGHTY_SKILL_COST", ["DECLINE"]));
        Assert.Equal((MatchPhases.Main, 1), (game.State.Phase, game.State.PlayerZones["P1"].Hand.Count));
        await game.Replay();
    }

    // CN 317.2: OGN·093 (让一名单位在本回合内-4) wears off when the turn ends, after the skills of the end step.
    // RAD·016: 在你的回合结束时，回收你的所有符文，然后召出四枚休眠的符文。
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task DravenIsPowerfulAgainWhenTheTurnEnds(bool endStepSkill)
    {
        var state = Put(Position("OGN·028/298", "P1"), "FIORA", Fiora, "P1", "BASE") with {
            PlayerScores = new Dictionary<string, int> { ["P1"] = 2, ["P2"] = 0 } };
        if (endStepSkill) state = Put(state, "ENTITY", "RAD·016/167", "P2", "BASE");
        var game = new Driver(Put(state, "SMOKE", "OGN·093/298", "P2", "HAND"));
        await game.Act("P2", new PlayCardCommand("SMOKE", "OGN·093/298", ["DRAVEN"]));
        await game.Top();
        Assert.Empty(game.State.StackItems);
        await game.Act("P2", new EndTurnCommand());
        if (endStepSkill) await game.Top();

        Assert.Equal((MatchPhases.TurnEnd, "P2"), (game.State.Phase, game.State.TurnPlayerId));
        var mighty = Assert.Single(game.State.StackItems).MightySkill!;
        Assert.Equal(("DRAVEN", 1, 5), (mighty.Unit.ObjectId, mighty.BeforeMight, mighty.AfterMight));
        await game.Act("P1", new PayCostCommand(game.State.PendingPayment!.PaymentId, "MIGHTY_SKILL_COST", ["DECLINE"]));
        Assert.Equal(MatchPhases.Main, game.State.Phase);
        await game.Replay();
    }
}
