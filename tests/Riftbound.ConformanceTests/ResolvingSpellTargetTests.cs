using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.HandDiscardObserverTests;

namespace Riftbound.ConformanceTests;

public sealed class ResolvingSpellTargetTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task StolenWallCanTargetTheSpellTakingControlButCannotTargetItself(bool redirect, bool originalLeaves)
    {
        const string steal = "OGN·080/298", boost = "SFD·034/221", wall = "OGN·064/298";
        var state = Put(VenUnitEntryBasicTests.Position(steal), "BOOST", boost, "P1", "HAND");
        if (originalLeaves) state = Put(state, "SECOND-WALL", wall, "P1", "HAND");
        var game = new Driver(Put(state, "WALL", wall, "P2", "HAND"));
        await game.PlayQuoted("P1", new("BOOST", boost, ["ALLY"]));
        var original = Assert.Single(game.State.StackItems).StackItemId;
        await game.Act("P1", new PassPriorityCommand());
        await game.PlayQuoted("P2", new("WALL", wall, [original]));
        var windWall = game.State.StackItems[^1].StackItemId;
        await game.Act("P2", new PassPriorityCommand());
        await game.PlayQuoted("P1", new("UNIT", steal, [windWall]));
        var takingControl = game.State.StackItems[^1].StackItemId;
        if (originalLeaves)
        {
            await game.PlayQuoted("P1", new("SECOND-WALL", wall, [original]));
            await game.Top();
            Assert.DoesNotContain(game.State.StackItems, item => item.StackItemId == original);
        }
        await game.Top();
        var options = game.State.PendingRuleChoice!.Request.Options;
        Assert.DoesNotContain(options, o => o.ObjectIds?.Contains(windWall) == true);
        if (redirect)
        {
            await Answer(Assert.Single(options, o => o.ObjectIds?.Contains(takingControl) == true).Id);
            await Answer("CONFIRM");
        }
        else await Answer("KEEP_ALL");

        var stolen = game.State.StackItems[^1];
        Assert.Equal("P1", stolen.ControllerId);
        Assert.Equal(redirect ? takingControl : original, Assert.Single(stolen.TargetObjectIds));
        Assert.DoesNotContain(game.State.StackItems, item => item.StackItemId == takingControl);
        await game.Top();
        if (redirect && !originalLeaves)
        {
            Assert.Equal(original, Assert.Single(game.State.StackItems).StackItemId);
            await game.Top();
        }
        Assert.Empty(game.State.StackItems);
        Assert.Equal(state.CardObjects["ALLY"].Power + (redirect && !originalLeaves ? 2 : 0), game.State.CardObjects["ALLY"].Power);
        await game.Replay();

        Task Answer(string id) => game.Act("P1", new PayCostCommand(
            game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", [id]));
    }
}
