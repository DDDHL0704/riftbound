using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.CommonTriggerTimingTests;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

// SFD·180 Fiora: 当你控制的一名单位变为强力时，你可以选择支付黄色，以此让其变为活跃状态。
// Whether a unit became powerful is decided from a record of the might before and after, so the record needs all that makes might.
public sealed class MightRecordTests
{
    private const string Fiora = "SFD·180/221", Draven = "OGN·028/298", Call = "OGN·207/298", Mercy = "OGN·053/298";

    private static MatchState Position(int score) => Put(Put(Create("OGN·278/298"), "FIORA", Fiora, "P1", "BASE"), "DRAVEN", Draven, "P1", "BASE")
        with { PlayerScores = new Dictionary<string, int> { ["P1"] = score, ["P2"] = 0 } };

    private static async Task Declines(Driver game, string unit, int before, int after)
    {
        var mighty = Assert.Single(game.State.StackItems, item => item.MightySkill is not null).MightySkill!;
        Assert.Equal((unit, before, after), (mighty.Unit.ObjectId, mighty.BeforeMight, mighty.AfterMight));
        await game.Act("P1", new PayCostCommand(game.State.PendingPayment!.PaymentId, "MIGHTY_SKILL_COST", ["DECLINE"]));
        Assert.Empty(game.State.StackItems); await game.Replay();
    }

    // OGN·028: 把你的分数加到我的战力上.
    [Fact]
    public async Task AUnitThatWasPowerfulByItsControllersScoreDoesNotBecomePowerfulAgain()
    {
        var game = new Driver(Put(Position(2), "CALL", Call, "P1", "HAND"));
        await game.PlayQuoted("P1", new("CALL", Call, ["DRAVEN"])); await game.Top();
        Assert.Equal(6, game.State.CardObjects["DRAVEN"].Power); // 8 with the score.
        Assert.Null(game.State.PendingPayment); Assert.Empty(game.State.StackItems); Assert.Empty(game.State.TriggerQueue);
        await game.Replay();
    }

    [Fact]
    public async Task AUnitBecomesPowerfulByThePointItsControllerScores()
    {
        var game = new Driver(Position(1));
        await game.Act("P1", new MoveUnitCommand("DRAVEN", "BASE", "BATTLEFIELD:OTHER", []));
        while (game.State.PlayerScores["P1"] < 2) await game.Act(game.State.FocusPlayerId!, new PassFocusCommand());
        await Declines(game, "DRAVEN", 4, 5);
    }

    // OGN·053: 给予一名友方单位增益。在本回合内，所有增益可额外给予友方单位+1.
    [Fact]
    public async Task AUnitBecomesPowerfulByABoonThatIsWorthMoreThisTurn()
    {
        var game = new Driver(Put(Position(0), "MERCY", Mercy, "P1", "HAND"));
        await game.PlayQuoted("P1", new("MERCY", Mercy, ["FIORA"])); await game.Top();
        await Declines(game, "FIORA", 3, 5);
    }
}
