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
    private const string Wind = "OGN·173/298", Hunt = "UNL-184/219", Sergeant = "OGN·219/298", Return = "OGN·104/298",
        Rengar = "UNL-120/219";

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
        // CN 190.3.a.1: SECOND must enter a field P1 does not already control.
        var state = CommonTriggerTimingTests.Change(Position(), "BF", field => field with { ControllerId = null });
        var game = new Driver(RadGearTestPosition.Put(state, "SECOND", Sergeant, "P1", "BASE"));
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

    // CN 468.5.a, 190.3.a.1: P1 has taken the battlefield by the first battle, so Rengar contests it anew.
    [Fact]
    public async Task WhoeverAmbushesAfterAConquestAttacks()
    {
        var game = await ConquerAndAmbush();
        await Settle(game);

        AssertBattle(game, "P2", ["RENGAR"], ["ALLY"]);
        await PassTheFocus(game);
        await game.Act("P2", new DeclareBattleCommand("OTHER", ["RENGAR"], ["ALLY"], ["COMBAT_ASSIGNMENT"]));
        await Until(game, () => game.State.TimingState == TimingStates.NeutralOpen && game.State.PendingBattleResult is null);
        Assert.Equal(["GRAVEYARD", "GRAVEYARD", "BATTLEFIELD"], new[] { "PORO", "ALLY", "RENGAR" }.Select(id => game.State.ObjectLocations[id].Zone));
        Assert.Equal(("P2", 1, 1), (game.State.CardObjects["OTHER"].ControllerId, game.State.PlayerScores["P1"], game.State.PlayerScores["P2"]));
    }

    // CN 323.7, 323.11: with only Rengar left there, the duel is one without a battle, until a unit of P1 comes back.
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task WhoeverAmbushesAfterAConquestGetsADuelWithoutAnOpponent(bool opponentComes)
    {
        var game = await ConquerAndAmbush();
        await Until(game, () => game.State.PriorityPlayerId == "P1" && game.State.ObjectLocations["RENGAR"].Zone == "BATTLEFIELD");
        await game.Act("P1", new PlayCardCommand("RETURN", Return, ["ALLY"]));
        await Settle(game);

        Assert.Equal(("OTHER", "P2"), (game.State.SpellDuelState.BattlefieldObjectId, game.State.FocusPlayerId));
        Assert.False(game.State.BattleState.IsActive);
        if (opponentComes)
        {
            await Move(game, "P1", "SERGEANT", "OTHER");
            AssertBattle(game, "P2", ["RENGAR"], ["SERGEANT"]);
            return;
        }
        await PassTheFocus(game);
        Assert.Equal(("P2", 1, 1), (game.State.CardObjects["OTHER"].ControllerId, game.State.PlayerScores["P1"], game.State.PlayerScores["P2"]));
    }

    // SFD·212: 当你征服此处时，将你主牌堆顶部的两张牌放入废牌堆。 Rengar comes while that skill is on the chain.
    private static async Task<Driver> ConquerAndAmbush()
    {
        var state = RadGearTestPosition.Put(Position("SFD·212/221"), "PORO", "OGN·210/298", "P2", "BATTLEFIELD", "OTHER");
        state = RadGearTestPosition.Put(state, "SERGEANT", Sergeant, "P1", "BASE");
        state = RadGearTestPosition.Put(state, "RETURN", Return, "P1", "HAND");
        var game = new Driver(RadGearTestPosition.Put(state, "RENGAR", Rengar, "P2", "HAND"));
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
        await Settle(game);
        AssertBattle(game, "P1", ["ALLY"], ["PORO"]);
        await PassTheFocus(game);
        await game.Act("P1", new DeclareBattleCommand("OTHER", ["ALLY"], ["PORO"], ["COMBAT_ASSIGNMENT"]));
        await Until(game, () => game.State.PriorityPlayerId == "P2");
        Assert.Equal("P1", game.State.CardObjects["OTHER"].ControllerId);
        Assert.NotNull(game.State.PendingBattleResult);
        await game.Act("P2", new PlayCardCommand("RENGAR", Rengar, [], Destination: "BATTLEFIELD:OTHER"));
        return game;
    }

    private static async Task Move(Driver game, string player, string unit, string field)
    {
        if (game.State.FocusPlayerId != player) await game.Act(game.State.FocusPlayerId!, new PassFocusCommand());
        await game.Act(player, new PlayCardCommand(player + "-WIND", Wind, [unit], Destination: "BATTLEFIELD:" + field));
        await Settle(game);
    }
}
