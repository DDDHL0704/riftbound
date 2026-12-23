using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using static Riftbound.ConformanceTests.Ven014And030EmpoweredCombatConsumerTests;

namespace Riftbound.ConformanceTests;

// Who fights for whom when a battle ends, and what goes home with a recalled attacker.
public sealed class BattleEndSidesTests
{
    private const string Takeover = "SFD·202/221";
    private const string Fissure = "VEN·066";
    private const string Shove = "UNL-042/219";
    private const string Plain = "OGN·219/298";
    private const string Witness = "VEN·028";
    private const string SendHome = "OGN·168/298";

    // CN 719.3.a: what is attached goes wherever its unit goes, also on the way home from a battle.
    [Fact]
    public async Task ARecalledAttackerTakesItsArmamentHomeAndAttacksAgainNextTurn()
    {
        var game = new Driver(Put(Position("RAD·075/167", stunned: true), "BLADE", "SFD·022/221", "P1", "BASE"));
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", "ATTACKER", ["ASSEMBLE_RED"]));
        await game.Top();
        await Attack(game);
        await FinishCombat(game);

        Assert.Equal("BATTLE_CLEANUP_ATTACKER_RECALL", Assert.Single(game.State.BattleResolutions).Reason);
        foreach (var id in new[] { "ATTACKER", "BLADE" })
            Assert.Equal(new ObjectLocationState("P1", "BASE"), game.State.ObjectLocations[id]);
        Assert.Equal("ATTACKER", game.State.CardObjects["BLADE"].AttachedToObjectId);

        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new EndTurnCommand());
        await Attack(game);
        Assert.Equal("OTHER", game.State.ObjectLocations["BLADE"].BattlefieldObjectId);
        await game.Replay();
    }

    // CN 107.1.c, 457: home is the base of whoever controls the unit at that moment.
    [Fact]
    public async Task AStolenAttackerIsRecalledToTheBaseOfThePlayerWhoStoleIt()
    {
        var state = Put(Position("RAD·075/167", stunned: true), "WEAK", Plain, "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(Put(state, "TAKE", Takeover, "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("TAKE", Takeover, ["WEAK"]));
        await game.Top();
        Assert.Equal(["WEAK"], game.State.BattleState.AttackerObjectIds);
        await FinishCombat(game);

        Assert.Equal("BATTLE_CLEANUP_ATTACKER_RECALL", Assert.Single(game.State.BattleResolutions).Reason);
        Assert.Equal(new ObjectLocationState("P1", "BASE"), game.State.ObjectLocations["WEAK"]);
        Assert.Equal("P1", game.State.CardObjects["WEAK"].ControllerId);

        await game.Act("P1", new EndTurnCommand());
        await HostileTakeoverDelayedControlTests.FinishEnd(game, "P1");
        Assert.Equal(new ObjectLocationState("P2", "BASE"), game.State.ObjectLocations["WEAK"]);
        Assert.Equal("P2", game.State.CardObjects["WEAK"].ControllerId);
        await game.Replay();
    }

    // CN 323.2.b, 467.1, 468.3.a: the unit defends for the player who took it. Nobody attacks any more,
    // so no damage is dealt, nobody is recalled and the defender has won.
    [Fact]
    public async Task TheOnlyAttackerTakenOverStaysAndTheDefenderWins()
    {
        var game = await WithStandby(Position("VEN·024"), Takeover);
        await Attack(game);
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PlayCardCommand("STANDBY", Takeover, ["ATTACKER"]));
        await game.Top();
        Assert.Empty(game.State.BattleState.AttackerObjectIds);
        await FinishCombat(game);

        var result = Assert.Single(game.State.BattleResolutions);
        Assert.Equal(("CLOSED", "P2"), (result.Kind, result.WinnerPlayerId));
        Assert.Empty(result.AttackerObjectIds);
        Assert.Equal(["ATTACKER", "DEFENDER"], result.SurvivingDefenderObjectIds.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("OTHER", game.State.ObjectLocations["ATTACKER"].BattlefieldObjectId);
        Assert.Equal("P2", game.State.CardObjects["OTHER"].ControllerId);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind is "UNIT_RECALLED_TO_BASE" or "DAMAGE_APPLIED" or "BATTLE_NO_RESULT");

        // Its own battle-end skill now belongs to the player it fought for.
        Assert.Equal(("P2", "BATTLE_END"), (Assert.Single(game.State.StackItems).ControllerId, game.State.StackItems[0].UnitEvent!.Timing));
        await game.Top();
        await game.Act("P1", new EndTurnCommand());
        await HostileTakeoverDelayedControlTests.FinishEnd(game, "P1");
        Assert.Equal(new ObjectLocationState("P1", "BASE"), game.State.ObjectLocations["ATTACKER"]);
        await game.Replay();
    }

    // CN 124: the unit that comes back is a new object, and it is the one that takes part from then on.
    [Theory]
    [InlineData(3, false)]
    [InlineData(1, true)]
    public async Task AUnitThatLeftAndCameBackStillEndsTheBattleAsAParticipant(int defenderMight, bool wins)
    {
        var state = Change(Position("VEN·028"), "DEFENDER", card => card with { Power = defenderMight });
        state = Put(state, "SHOVE", Shove, "P1", "HAND");
        for (var i = 1; i <= 3; i++) state = Put(state, "R" + i, "UNL-R05", "P1", "BASE");
        var game = await WithStandby(state, Fissure);
        await game.TapRunes("P1", ["R1", "R2", "R3"]);
        await Attack(game);
        await game.Act("P1", new PlayCardCommand("SHOVE", Shove, ["DEFENDER"]));
        await game.Top();
        if (game.State.FocusPlayerId == "P1") await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PlayCardCommand("STANDBY", Fissure, ["ATTACKER"]));
        await game.Top();
        await game.PlayQuoted("P1", new PlayCardCommand("ATTACKER", "VEN·028", [], Destination: "BATTLEFIELD:OTHER"));
        await FinishCombat(game);

        var result = Assert.Single(game.State.BattleResolutions);
        Assert.Equal(wins ? "P1" : null, result.WinnerPlayerId);
        Assert.Equal(wins ? "BATTLEFIELD" : "BASE", game.State.ObjectLocations["ATTACKER"].Zone);
        Assert.Equal(game.State.CardObjects["ATTACKER"].ObjectGeneration,
            Assert.Single(result.PublicObjectBindings!, binding => binding.ObjectId == "ATTACKER").Generation);
        Assert.Equal("BATTLE_END", Assert.Single(game.State.StackItems).UnitEvent!.Timing);
        await game.Top();
        Assert.True(game.State.CardObjects["ATTACKER"].IsEmpowered);
        await game.Replay();
    }

    // CN 468.7.b; the English card reads "a combat that I was in", which stays true for a unit that went home early.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADefenderSentHomeDuringTheDuelStillSeesItsBattleEnd(bool anotherOneFightsOn)
    {
        var state = Put(Position("RAD·075/167", defender: Witness), "SEND-HOME", SendHome, "P1", "HAND");
        if (anotherOneFightsOn) state = Put(state, "SECOND", Plain, "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(state);
        await Attack(game);
        await game.Act("P1", new PlayCardCommand("SEND-HOME", SendHome, ["DEFENDER"]));
        await game.Top();
        Assert.Equal(new ObjectLocationState("P2", "BASE"), game.State.ObjectLocations["DEFENDER"]);
        await FinishCombat(game);

        Assert.Equal(anotherOneFightsOn, game.Events().Any(e => e.Event.Kind == "DAMAGE_APPLIED"));
        Assert.Equal(("P2", "BATTLE_END"), (Assert.Single(game.State.StackItems).ControllerId, game.State.StackItems[0].UnitEvent!.Timing));
        await game.Top();
        Assert.True(game.State.CardObjects["DEFENDER"].IsEmpowered);
        await game.Replay();
    }

    // CN 124, 468.2: a last breath is done before the result is judged, and what it plays there is a new unit.
    // CN 468.3.d: both players have a unit left then, so nobody has won.
    [Fact]
    public async Task ADefenderPlayedBackBeforeTheResultIsNotCountedAsDestroyed()
    {
        const string bartender = "SFD·165/221", docker = "OGN·175/298";
        var state = Change(Position("RAD·075/167", defender: bartender), "ATTACKER", card => card with { Power = 20 });
        var game = new Driver(Put(state, "DOCKER", docker, "P2", "BATTLEFIELD", "OTHER"));
        await Attack(game);
        await FightUntil(game, () => game.State.PendingCardChoice is not null);
        var choice = game.State.PendingCardChoice!;
        await game.Act("P2", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["DOCKER"]));
        await game.Top();
        await game.Act("P2", new PlayCardCommand("DOCKER", docker, [], Destination: "BATTLEFIELD:OTHER"));
        await FinishCombat(game);

        var result = Assert.Single(game.State.BattleResolutions);
        Assert.Null(result.WinnerPlayerId);
        Assert.Equal(["ATTACKER"], result.SurvivingAttackerObjectIds);
        Assert.Equal(["DOCKER"], result.SurvivingDefenderObjectIds);
        Assert.Equal(["DEFENDER"], result.DestroyedObjectIds);
        await game.Replay();
    }

    // A match taken up again starts a record of its own, and an earlier battle has no events in there.
    [Fact]
    public async Task AMatchSavedAfterARecallGoesOnInAnotherRoom()
    {
        var game = new Driver(Position("RAD·075/167", stunned: true));
        await Attack(game);
        await FinishCombat(game);
        Assert.Equal("BATTLE_CLEANUP_ATTACKER_RECALL", Assert.Single(game.State.BattleResolutions).Reason);

        var resumed = new Driver(Assert.IsType<MatchState>(ResumedMatchState.In("NEW-ROOM", game.State)));
        await resumed.Act("P1", new EndTurnCommand());
        await resumed.Replay();
    }

    private static MatchState Position(string attacker, bool stunned = false, string defender = Plain)
    {
        var state = Put(Create(), "ATTACKER", attacker, "P1", "BASE");
        state = Put(state, "DEFENDER", defender, "P2", "BATTLEFIELD", "OTHER");
        return stunned ? Change(state, "DEFENDER", card => card with { Power = 9, UntilEndOfTurnEffects = ["STUNNED"] }) : state;
    }

    private static MatchState Change(MatchState state, string id, Func<CardObjectState, CardObjectState> change)
        => state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) { [id] = change(state.CardObjects[id]) } };

    // P2 puts the spell face down beside its unit on its own turn; the attack comes the turn after.
    private static async Task<Driver> WithStandby(MatchState state, string spell)
    {
        state = Put(Put(state, "STANDBY", spell, "P2", "HAND"), "STANDBY-RUNE", "UNL-R03", "P2", "BASE");
        var game = new Driver(state);
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new RecycleRuneCommand("STANDBY-RUNE"));
        await game.Act("P2", new HideCardCommand("STANDBY", spell, "BATTLEFIELD:OTHER", ["STANDBY_A"]));
        await game.Act("P2", new EndTurnCommand());
        return game;
    }

    private static async Task Attack(Driver game)
    {
        await game.Act("P1", new MoveUnitCommand("ATTACKER", "BASE", "BATTLEFIELD:OTHER", []));
        Assert.Equal(["ATTACKER"], game.State.BattleState.AttackerObjectIds);
    }
}
