using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.HandDiscardObserverTests;

namespace Riftbound.ConformanceTests;

public sealed class ResolvingSpellTargetTests
{
    [Fact]
    public async Task StolenFeatherstormCanChangeOnlyItsEchoToCounterTheResolvingMirror()
    {
        const string birds = "UNL-044/219", mirror = "VEN·152";
        var state = Put(VenUnitEntryBasicTests.Position(birds), "MIRROR", mirror, "P2", "HAND") with {
            UntilEndOfTurnEffects = [EchoCostRules.GrantPrefix + "P1"] };
        var game = new Driver(state);
        await game.PlayQuoted("P1", new("UNIT", birds, [], "CREATE_WARHAWKS",
            OptionalCosts: ["ECHO"], RepeatChoices: [new("CREATE_WARHAWKS", [])]));
        var original = Assert.Single(game.State.StackItems).StackItemId;
        await game.Act("P1", new PassPriorityCommand());
        await game.PlayQuoted("P2", new("MIRROR", mirror, [original]));
        var takingControl = game.State.StackItems[^1].StackItemId;
        await game.Top();
        await Answer("PAY:ANY");
        await Answer(RebuttalRulesTests.Option(game.State, "第 2 次", "模式 COUNTER_SPELL"));
        await Answer(Assert.Single(game.State.PendingRuleChoice!.Request.Options,
            option => option.ObjectIds?.Contains(takingControl) == true).Id);
        await Answer("CONFIRM");

        var spell = Assert.Single(game.State.StackItems);
        Assert.Equal("P2", spell.ControllerId);
        Assert.Equal("MIRROR", spell.TargetStackSources![takingControl]);
        Assert.Collection(spell.RepeatExecutions!,
            first => Assert.Empty(first.TargetObjectIds),
            second => Assert.Equal(takingControl, Assert.Single(second.TargetObjectIds)));
        await game.Top();
        for (var i = 0; i < 4; i++) await Answer("BASE");
        Assert.Empty(game.State.StackItems);
        Assert.Equal(state.PlayerZones["P2"].Base.Count + 4, game.State.PlayerZones["P2"].Base.Count);
        Assert.Contains("MIRROR", game.State.PlayerZones["P2"].Graveyard);
        Assert.Contains("UNIT", game.State.PlayerZones["P1"].Graveyard);
        await game.Replay();

        Task Answer(string id) => game.Act("P2", new PayCostCommand(
            game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", [id]));
    }

    [Fact]
    public async Task EchoedReversalCanRedirectAWallAndThenStealItsOriginalTarget()
    {
        const string steal = "OGN·080/298", boost = "SFD·034/221", wall = "OGN·064/298";
        var state = VenUnitEntryBasicTests.Position(steal) with { TurnPlayerId = "P2", ActivePlayerId = "P2",
            UntilEndOfTurnEffects = [EchoCostRules.GrantPrefix + "P1"] };
        state = Put(Put(state, "BOOST", boost, "P2", "HAND"), "WALL", wall, "P2", "HAND");
        var game = new Driver(state);
        await game.PlayQuoted("P2", new("BOOST", boost, ["ENEMY"]));
        var original = Assert.Single(game.State.StackItems).StackItemId;
        await game.PlayQuoted("P2", new("WALL", wall, [original]));
        var windWall = game.State.StackItems[^1].StackItemId;
        await game.Act("P2", new PassPriorityCommand());
        await game.PlayQuoted("P1", new("UNIT", steal, [windWall],
            OptionalCosts: ["ECHO"], RepeatChoices: [new("", [original])]));
        var takingControl = game.State.StackItems[^1].StackItemId;
        await game.Top();
        foreach (var target in new[] { takingControl, "ALLY" })
        {
            await Answer(Assert.Single(game.State.PendingRuleChoice!.Request.Options,
                o => o.ObjectIds?.Contains(target) == true && o.Label.Contains("重选目标 1")).Id);
            await Answer("CONFIRM");
        }
        Assert.All(game.State.StackItems, item => Assert.Equal("P1", item.ControllerId));
        Assert.Equal(takingControl, Assert.Single(game.State.StackItems[^1].TargetObjectIds));
        await game.Top();
        Assert.Equal(original, Assert.Single(game.State.StackItems).StackItemId);
        await game.Top();
        Assert.Empty(game.State.StackItems);
        Assert.Equal(state.CardObjects["ALLY"].Power + 2, game.State.CardObjects["ALLY"].Power);
        Assert.Equal(state.CardObjects["ENEMY"].Power, game.State.CardObjects["ENEMY"].Power);
        await game.Replay();

        Task Answer(string id) => game.Act("P1", new PayCostCommand(
            game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", [id]));
    }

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
