using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class SkillDamageRegressionTests
{
    [Theory]
    [InlineData("OGN·278/298", true, false, 5)]
    [InlineData("OGN·296/298", false, false, 5)]
    [InlineData("OGN·296/298", true, true, 0)]
    public async Task KogMawAppliesSkillBonusesBeforePrevention(string field, bool annie, bool prevent, int expected)
    {
        var state = Put(Create(field), "KOG", "OGN·190/298", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "VICTIM", "OGN·082/298", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "KILL", "OGN·229/298", "P1", "HAND");
        if (annie) state = CurrentControllerDamageBonusTests.Annie(state, "P1");
        if (prevent) state = Put(state, "PREVENT", "OGN·145/298", "P1", "HAND");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("KILL", "OGN·229/298", ["KOG"]));
        await game.Top();
        Assert.Equal("KOG", Assert.Single(game.State.StackItems).SourceObjectId);
        if (prevent)
        {
            await game.Act("P1", new PlayCardCommand("PREVENT", "OGN·145/298", []));
            await game.Top();
        }
        await game.Top();
        Assert.Equal(expected, game.State.CardObjects["VICTIM"].Damage);
        var damage = Assert.Single(game.Events(), e => e.Event.Kind == "DAMAGE_APPLIED").Event.Payload;
        Assert.Equal(expected, damage["damage"]);
        if (prevent) Assert.Equal(6, damage["preventedDamage"]);
        await game.Replay();
    }

    [Fact]
    public async Task FrostHoldUsesItsControllersAnnieBonus()
    {
        var opened = await FrostHoldTests.Start(CurrentControllerDamageBonusTests.Annie(FrostHoldTests.Position(), "P1"));
        Assert.Equal("P1", Assert.Single(opened.State.StackItems).ControllerId);
        var first = await OfficialGraveyardRecastTests.Act(opened.State, "P1", new PassPriorityCommand());
        var done = await OfficialGraveyardRecastTests.Act(first.State, "P2", new PassPriorityCommand());
        Assert.Equal(2, done.State.CardObjects["TARGET"].Damage);
    }

    private static MatchState ZeroMightWithAnnie(MatchState state)
        => CurrentControllerDamageBonusTests.Annie(state with {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["HOST"] = state.CardObjects["HOST"] with { Power = 0 } } }, "P1");

    [Fact]
    public async Task CaitlynAtZeroMightDealsNoDamageEvenWithAnnie()
    {
        var state = ZeroMightWithAnnie(PrintedExhaustAbilityTests.Position("OGN·068/298"));
        var game = new Driver(state);
        await game.Act("P1", new ActivateAbilityCommand("HOST", PrintedExhaustAbilityTests.Ability(state), ["ENEMY"]));
        await game.Top();
        Assert.True(game.State.CardObjects["HOST"].IsExhausted);
        Assert.Equal(0, game.State.CardObjects["ENEMY"].Damage);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "DAMAGE_APPLIED");
        await game.Replay();
    }

    [Theory]
    [InlineData("OGN·076/298")]
    [InlineData("SFD·082/221")]
    public async Task ZeroMightAttacksDoNotGainDamageFromAnnie(string no)
    {
        var pending = await AhriCombatMightTests.Pending(ZeroMightWithAnnie(AhriCombatMightTests.Board(no)), "ENEMY1");
        Assert.Equal("HOST", Assert.Single(pending.StackItems).SourceObjectId);
        var done = await AttackDamageDistributionTests.Top(pending);
        Assert.Equal(0, done.State.CardObjects["ENEMY1"].Damage);
        Assert.DoesNotContain(done.Events, e => e.Kind == "DAMAGE_APPLIED");
    }
}
