using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class DuelContestSnapshotTests
{
    [Fact]
    public async Task TheDuelKeepsTheFieldContestedAfterTheLastAttackerLeaves()
    {
        var state = Put(DuelBecomesBattleTests.Position(), "GUARD", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(Put(state, "BLINK", "OGS·011/024", "P1", "HAND"));
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
        await game.Act("P1", new PlayCardCommand("BLINK", "OGS·011/024", ["ALLY"]));
        await DuelBecomesBattleTests.Settle(game);
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Base);
        Assert.Equal("OTHER", game.State.SpellDuelState.BattlefieldObjectId);
        AssertStatus(true);
        await DuelBecomesBattleTests.PassTheFocus(game);
        AssertStatus(false);

        void AssertStatus(bool contested)
        {
            foreach (var viewer in game.State.Seats.Keys)
            {
                var field = game.SnapshotFor(viewer).Table!.Battlefields.Single(f => f.BattlefieldObjectId == "OTHER");
                Assert.Equal(contested, field.Contested);
                Assert.Equal(contested ? "CONTESTED" : "CONTROLLED", field.Status);
            }
        }
    }
}
