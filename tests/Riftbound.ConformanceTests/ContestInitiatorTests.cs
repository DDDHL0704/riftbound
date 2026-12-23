using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.DuelBecomesBattleTests;

namespace Riftbound.ConformanceTests;

// CN 190.3.a.1, 466.2.c.1: a unit contests a battlefield when it gets there, and whoever contested it attacks. Here it gets there
// while a chain or the duel of another battlefield is still open. The driver restores and replays the match after every command.
public sealed class ContestInitiatorTests
{
    private const string Wind = "OGN·173/298", Hunt = "UNL-184/219", Sergeant = "OGN·219/298", Return = "OGN·104/298";

    [Fact]
    public async Task WhoeverGotThereFirstDuringAnotherDuelAttacks()
    {
        var state = RadGearTestPosition.Put(Position(), "PIRATE", "OGN·130/298", "P2", "BASE");
        var game = new Driver(RadGearTestPosition.Put(state, "SERGEANT", Sergeant, "P1", "BASE"));
        await Contest(game, "ALLY");
        await Move(game, "P2", "PIRATE", "BF");
        await PassTheFocus(game);
        Assert.Equal(("BF", "P2"), (game.State.SpellDuelState.BattlefieldObjectId, game.State.FocusPlayerId));
        await Move(game, "P1", "SERGEANT", "BF");

        AssertBattle(game, "P2", ["PIRATE"], ["SERGEANT"]);
        Assert.Equal(["PIRATE"], Triggers(game, "TRIGGER_RESOLVED"));
        await PassTheFocus(game);
        await game.Act("P2", new DeclareBattleCommand("BF", ["PIRATE"], ["SERGEANT"], ["COMBAT_ASSIGNMENT"]));
        // The pirate has 3 might against 4, and the shot from their skill makes up for it.
        Assert.Equal(["PIRATE", "SERGEANT"], Dead(game.State));
    }

    [Fact]
    public async Task WhoeverGotThereFirstInTheSameChainAttacks()
    {
        var state = RadGearTestPosition.Put(Position(), "HUNT", Hunt, "P2", "HAND");
        var game = new Driver(state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["OTHER"] = state.CardObjects["OTHER"] with { ControllerId = null } } });
        await game.Act("P1", new PlayCardCommand("P1-WIND", Wind, ["ALLY"], Destination: "BATTLEFIELD:OTHER"));
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("HUNT", Hunt, ["ENEMY"]));
        await Until(game, () => game.State.PendingEffectPlay is not null);
        await game.Act("P2", new PlayCardCommand("ENEMY", Sergeant, [], Destination: "BATTLEFIELD:OTHER"));
        Assert.Equal("BASE", game.State.ObjectLocations["ALLY"].Zone);
        await Settle(game);

        AssertBattle(game, "P2", ["ENEMY"], ["ALLY"]);
    }

    // CN 323.12, 466.1: the duel by which P1 took the battlefield is over, and the new battle there has a duel of its own.
    [Fact]
    public async Task ABattlefieldTakenEarlierInTheTurnGetsAnotherDuel()
    {
        var game = new Driver(RadGearTestPosition.Put(Position(), "SECOND", Sergeant, "P1", "BASE"));
        await Contest(game, "ALLY");
        await PassTheFocus(game);
        Assert.Equal("P1", game.State.CardObjects["OTHER"].ControllerId);
        await game.Act("P1", new MoveUnitCommand("SECOND", "BASE", "BATTLEFIELD:BF", []));
        await Settle(game);
        await Move(game, "P2", "ENEMY", "OTHER");
        Assert.Equal("BF", game.State.SpellDuelState.BattlefieldObjectId);
        Assert.False(game.State.BattleState.IsActive);
        await PassTheFocus(game);

        Assert.Equal("P1", game.State.CardObjects["BF"].ControllerId);
        Assert.Equal("OTHER", game.State.SpellDuelState.BattlefieldObjectId);
        AssertBattle(game, "P2", ["ENEMY"], ["ALLY"]);
        Assert.Equal(3, game.Events().Count(e => e.Event.Kind == "SPELL_DUEL_STARTED"));
    }

    // CN 323.10: P2 was there first, but has nobody there any more when the duel starts.
    [Fact]
    public async Task WhoeverIsLeftContestsTheBattlefieldAnew()
    {
        var state = RadGearTestPosition.Put(Position(), "SERGEANT", Sergeant, "P1", "BASE");
        var game = new Driver(RadGearTestPosition.Put(state, "RETURN", Return, "P2", "HAND"));
        await Contest(game, "ALLY");
        await Move(game, "P2", "ENEMY", "BF");
        await Move(game, "P1", "SERGEANT", "BF");
        await game.Act("P2", new PlayCardCommand("RETURN", Return, ["ENEMY"]));
        await Settle(game);
        await PassTheFocus(game);

        Assert.Equal(("BF", "P1"), (game.State.SpellDuelState.BattlefieldObjectId, game.State.FocusPlayerId));
        Assert.False(game.State.BattleState.IsActive);
        await PassTheFocus(game);
        Assert.Equal("P1", game.State.CardObjects["BF"].ControllerId);
    }

    private static async Task Move(Driver game, string player, string unit, string field)
    {
        if (game.State.FocusPlayerId != player) await game.Act(game.State.FocusPlayerId!, new PassFocusCommand());
        await game.Act(player, new PlayCardCommand(player + "-WIND", Wind, [unit], Destination: "BATTLEFIELD:" + field));
        await Settle(game);
    }
}
