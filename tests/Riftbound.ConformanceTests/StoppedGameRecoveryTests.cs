using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

// The server can end a game at any moment: a ruling, a clock that ran out, a player who does not come back. What is saved
// then has to open again, and in a series it is kept beside every later game. The driver restores after each step.
public sealed class StoppedGameRecoveryTests
{
    private const string Rescue = "OGN·102/298";

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task AGameLostInTheMiddleOfASpellDuelCanBeRestored(bool ranked, bool resolving)
    {
        var state = RadGearTestPosition.Put(RadGearTestPosition.Create(), "SPELL", Rescue, "P1", "HAND");
        var game = new Driver((await RuleChoiceRuneCapacityTests.Match(ranked))(state));
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
        Assert.Equal(TimingStates.SpellDuelOpen, game.State.TimingState);
        if (game.State.FocusPlayerId != "P1") await game.Act("P2", new PassFocusCommand());
        await game.Act("P1", new PlayCardCommand("SPELL", Rescue, ["ALLY"]));
        if (resolving)
        {
            await game.Top();
            Assert.Equal("P1", game.State.PendingEffectPlay!.PlayerId); // the unit is to be played again
        }
        await game.LoseGame("P1");
        var ended = ranked ? game.State : game.State.LastCompletedSeriesGame!.State;
        Assert.Equal((MatchStatuses.Finished, "P2"), (ended.Status, ended.WinnerPlayerId));
        Assert.Equal(ranked, game.State.Status == MatchStatuses.Finished);
    }
}
