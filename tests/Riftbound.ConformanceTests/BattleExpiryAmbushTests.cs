using Riftbound.Contracts;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.DuelBecomesBattleTests;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class BattleExpiryAmbushTests
{
    [Theory]
    [InlineData(2, false)]
    [InlineData(1, true)]
    public async Task DecideTheNextBattleOnlyAfterTheOldBattleExpires(int shots, bool fights)
    {
        var state = Put(Position("SFD·212/221"), "PORO", "OGN·210/298", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "FIORA", "SFD·110/221", "P1", "BASE");
        state = Put(state, "RENGAR", "UNL-120/219", "P2", "HAND");
        for (var i = 0; i < shots; i++) state = Put(state, "SHOT" + i, "OGN·127/298", "P2", "HAND");
        var game = new Driver(state);
        await game.Act("P1", new MoveUnitCommand("FIORA", "BASE", "BATTLEFIELD:OTHER", []));
        await Settle(game);
        Assert.Equal(6, game.State.CardObjects["FIORA"].Power);
        await PassTheFocus(game);
        await game.Act("P1", new DeclareBattleCommand("OTHER", ["FIORA"], ["PORO"], ["COMBAT_ASSIGNMENT"]));
        Assert.Equal("OTHER", Assert.Single(game.State.StackItems).SourceObjectId);
        for (var i = 0; i < shots; i++)
        {
            await Until(game, () => game.State.PriorityPlayerId == "P2");
            await game.Act("P2", new PlayCardCommand("SHOT" + i, "OGN·127/298", []));
            await game.Top();
        }
        Assert.Equal(shots * 2, game.State.CardObjects["FIORA"].Damage);
        await Until(game, () => game.State.PriorityPlayerId == "P2");
        await game.Act("P2", new PlayCardCommand("RENGAR", "UNL-120/219", [], Destination: "BATTLEFIELD:OTHER"));
        await Settle(game);

        Assert.Equal("OTHER", game.State.SpellDuelState.BattlefieldObjectId);
        Assert.Equal(fights, game.State.BattleState.IsActive);
        Assert.Equal(fights ? "BATTLEFIELD" : "GRAVEYARD", game.State.ObjectLocations["FIORA"].Zone);
        if (!fights)
        {
            var death = Assert.Single(game.Events(), e => e.Event.Kind == "UNIT_DESTROYED"
                && Equals(e.Event.Payload["targetObjectId"], "FIORA"));
            Assert.True(death.Sequence < game.Events().Last(e => e.Event.Kind == "SPELL_DUEL_STARTED").Sequence);
        }
    }
}
