using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using static Riftbound.ConformanceTests.ThreeBattlefieldTimingProbe;

namespace Riftbound.ConformanceTests;

public sealed class BattleConditionalMightCleanupTests
{
    private static MatchState Position(string host, string friend, string enemy, string field = "OGN·278/298")
    {
        var state = Put(Create(field), "ALLY", host, "P1", "BATTLEFIELD", "BF");
        state = Put(state, "FRIEND", friend, "P1", "BATTLEFIELD", "BF");
        return Put(state, "ENEMY", enemy, "P2", "BASE");
    }

    [Fact]
    public async Task SurvivesLossOfTaricsSteadfast()
    {
        var state = Position("OGN·176/298", "OGN·074/298", "SFD·071/221");
        var game = new Driver(RadUnitEffectTestFixture.Place(state, "FRIEND", "P1", "HAND"))
            { RecoverAfterEveryCommand = false };
        await game.Act("P1", new PlayCardCommand("FRIEND", "OGN·074/298", [], Destination: "BATTLEFIELD:BF"));
        await Defend(game, 5, 2, 3, 2);
    }

    [Fact]
    public Task SurvivesLossOfDariusAura()
        => Defend(new Driver(Position("OGN·176/298", "OGN·243/298", "OGN·088/298")),
            6, 2, 3, 2);

    [Fact]
    public Task SpiderlingSurvivesLossOfItsOnlyNamesake()
        => Defend(new Driver(Position("VEN·097", "VEN·097", "OGN·175/298")),
            2, 1, 2, 1);

    [Fact]
    public Task RumbleStillGrantsSteadfastAfterAnotherDefenderDies()
    {
        var state = Position("SFD·065/221", "OGN·176/298", "VEN·104");
        return Defend(new Driver(OfficialHoldSequenceTests.AddLegend(state, "SFD·181/221")), 2, 2, 3, 2);
    }

    [Fact]
    public Task WastelandDoesNotRetroactivelyPenalizeTheLastDefender()
        => Defend(new Driver(Position("OGN·219/298", "OGN·176/298", "OGN·049/298", "UNL-210/219")),
            2, 3, 4, 4);

    [Fact]
    public Task BarracksStillBoostsBothSidesWhenACompanionDies()
        => Defend(new Driver(Position("OGN·176/298", "OGN·176/298", "VEN·104", "OGN·294/298")),
            3, 2, 3, 3);

    internal static async Task Defend(Driver game, int friendMight, int incoming, int defendingMight, int finalMight)
    {
        game.RecoverAfterEveryCommand = false;
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new MoveUnitCommand("ENEMY", "BASE", "BATTLEFIELD:BF", []));
        Assert.Equal(friendMight, EffectivePower(game.State, "P1", "FRIEND"));
        Assert.Equal(defendingMight, EffectivePower(game.State, "P1", "ALLY"));
        await Declare(game, "P2");
        var id = game.State.BattleState.BattleId!;
        await game.Act("P2", new AssignCombatDamageCommand(id, "BF",
            [new("ENEMY", "FRIEND", friendMight), new("ENEMY", "ALLY", incoming)]));
        await game.ColdCheckpoint();
        await game.Act("P1", new AssignCombatDamageCommand(id, "BF",
            [new("FRIEND", "ENEMY", friendMight), new("ALLY", "ENEMY", defendingMight)]));
        Assert.Contains("FRIEND", game.State.PlayerZones["P1"].Graveyard);
        await AssertSurvivor(game, incoming, finalMight);
    }

    private static MatchState AttackingPosition(string unit, string opponent)
    {
        var state = Put(Create("OGN·278/298"), "ALLY", unit, "P1", "BASE");
        state = Put(state, "ENEMY", opponent, "P2", "BATTLEFIELD", "BF");
        return state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects)
            { ["BF"] = state.CardObjects["BF"] with { ControllerId = "P2" } } };
    }

    [Theory]
    [InlineData("OGN·176/298", "OGN·015/298", "SFD·071/221", 5, 3, 2)]
    [InlineData("UNL-154/219", "OGN·176/298", "OGN·049/298", 2, 5, 3)]
    public async Task AttackerSurvivesLossOfItsPartner(string unit, string friend, string opponent,
        int friendMight, int attackingMight, int finalMight)
    {
        var game = new Driver(Put(AttackingPosition(unit, opponent), "FRIEND", friend, "P1", "BASE"))
            { RecoverAfterEveryCommand = false };
        await game.Act("P1", new MoveUnitCommand("FRIEND", "BASE", "BATTLEFIELD:BF", [], SourceObjectIds: ["FRIEND", "ALLY"]));
        Assert.Equal(attackingMight, EffectivePower(game.State, "P1", "ALLY"));
        await Declare(game, "P1");
        var id = game.State.BattleState.BattleId!;
        await game.Act("P1", new AssignCombatDamageCommand(id, "BF",
            [new("FRIEND", "ENEMY", friendMight), new("ALLY", "ENEMY", attackingMight)]));
        await game.ColdCheckpoint();
        await game.Act("P2", new AssignCombatDamageCommand(id, "BF",
            [new("ENEMY", "FRIEND", friendMight), new("ENEMY", "ALLY", finalMight)]));
        Assert.Contains("FRIEND", game.State.PlayerZones["P1"].Graveyard);
        await AssertSurvivor(game, finalMight, finalMight);
    }

    [Theory]
    [InlineData("OGN·055/298", "OGN·175/298", false, 4, 3, 2)]
    [InlineData("SFD·131/221", "OGN·219/298", true, 5, 4, 4)]
    public async Task SoloCombatClearsDamageBeforeLosingRoleOrEnemyCount(string unit, string opponent,
        bool attack, int combatMight, int incoming, int finalMight)
    {
        var state = attack ? AttackingPosition(unit, opponent)
            : Put(Put(Create("OGN·278/298"), "ALLY", unit, "P1", "BATTLEFIELD", "BF"), "ENEMY", opponent, "P2", "BASE");
        var game = new Driver(state) { RecoverAfterEveryCommand = false };
        if (!attack) await game.Act("P1", new EndTurnCommand());
        var player = attack ? "P1" : "P2";
        await game.Act(player, new MoveUnitCommand(attack ? "ALLY" : "ENEMY", "BASE", "BATTLEFIELD:BF", []));
        Assert.Equal(combatMight, EffectivePower(game.State, "P1", "ALLY"));
        await Declare(game, player);
        await AssertSurvivor(game, incoming, finalMight);
    }

    private static async Task Declare(Driver game, string player)
    {
        await BattleLimitedTestSupport.PassFocus(game);
        var battle = game.State.BattleState;
        await game.Act(player, new DeclareBattleCommand("BF", battle.AttackerObjectIds, battle.DefenderObjectIds, ["COMBAT_ASSIGNMENT"]));
    }

    private static async Task AssertSurvivor(Driver game, int incoming, int finalMight)
    {
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Graveyard);
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Battlefields);
        Assert.Equal("P1", game.State.CardObjects["BF"].ControllerId);
        Assert.Equal(finalMight, EffectivePower(game.State, "P1", "ALLY"));
        Assert.Equal(0, game.State.CardObjects["ALLY"].Damage);
        Assert.Null(game.State.CardObjects["ALLY"].DamageMarkedByPlayerIds);
        var events = game.Events();
        var cleared = Assert.Single(events, e => e.Event.Kind == "DAMAGE_REMOVED");
        Assert.Equal(incoming, Assert.IsAssignableFrom<IReadOnlyDictionary<string, int>>(
            cleared.Event.Payload["previousDamageByObject"])["ALLY"]);
        Assert.True(events.Last(e => e.Event.Kind == "UNIT_DESTROYED").Sequence < cleared.Sequence);
        Assert.True(cleared.Sequence < Assert.Single(events, e => e.Event.Kind == "BATTLE_CLOSED").Sequence);
        await game.ColdCheckpoint();
    }
}
