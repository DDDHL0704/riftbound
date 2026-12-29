using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class BurnoutPreventionEventTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BurnAndMillReportTheSamePreventedPointAsDraw(bool burn)
    {
        var state = Put(Create(), "TIANNA", "SFD·060/221", "P1", "BATTLEFIELD", "BF");
        foreach (var id in state.PlayerZones["P1"].MainDeck.Skip(1).ToArray())
            state = RadUnitEffectTestFixture.Place(state, id, "P1", "GRAVEYARD");
        state = burn ? Put(Put(state, "SPELL", "RAD·124/167", "P1", "HAND"), "PORO", "OGN·210/298", "P1", "BASE")
            : Put(state, "OTHER", "SFD·212/221", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(state);
        if (burn) await game.Act("P1", new PlayCardCommand("SPELL", "RAD·124/167", ["PORO"]));
        else
        {
            await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
            if (game.State.FocusPlayerId is not null) await DuelBecomesBattleTests.PassTheFocus(game);
        }
        await game.Top();
        var burnout = Assert.Single(game.Events(), e => e.Event.Kind == "BURNOUT_APPLIED");
        Assert.Equal(0, game.State.PlayerScores["P2"]);
        var prevented = Assert.Single(game.Events(), e => e.Event.Kind == "SCORE_GAIN_PREVENTED");
        Assert.Equal(burnout.Sequence + 1, prevented.Sequence);
        Assert.Equal("BURNOUT", prevented.Event.Payload["reason"]);
        Assert.Equal("P2", prevented.Event.Payload["playerId"]);
        Assert.Equal(1, prevented.Event.Payload["amount"]);
        Assert.Equal(new[] { "TIANNA" }, Assert.IsType<string[]>(prevented.Event.Payload["preventingSourceObjectIds"]));
    }
}
