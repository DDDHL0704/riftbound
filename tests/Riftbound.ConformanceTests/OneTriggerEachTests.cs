using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class OneTriggerEachTests
{
    [Theory]
    [InlineData("P1", "P2")]
    [InlineData("P2", "P1")]
    public async Task OneLastBreathEachNeedsNoOrderingCommand(string first, string second)
    {
        var state = Put(Create(), "HURRICANE", "OGN·133/298", first, "HAND");
        state = Put(state, "A", "OGN·096/298", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "B", "OGN·096/298", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(state with { TurnPlayerId = first, ActivePlayerId = first });
        await game.Act(first, new PlayCardCommand("HURRICANE", "OGN·133/298", []));
        await game.Top();
        Assert.False(ResolutionResult.HasOpenOrderTriggersWindow(game.State));
        Assert.Equal(new[] { first, second }, game.State.StackItems.Select(item => item.ControllerId));
        await game.Top();
        Assert.Single(game.State.PlayerZones[second].Hand);
        Assert.Empty(game.State.PlayerZones[first].Hand);
        await game.Top();
        Assert.Single(game.State.PlayerZones[first].Hand);
    }
}
