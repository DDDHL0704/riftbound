using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldPersonalTurnOpeningTests
{
    [Theory]
    [InlineData("P1")]
    [InlineData("P2")]
    public async Task ObeliskAndGloryArenaApplyOnEachOpeningPlayersFirstTurn(string first)
    {
        var second = first == "P1" ? "P2" : "P1";
        var game = await BattlefieldOpening.Start($"first-turn-battlefields-{first}", "OGN·284/298", "OGN·290/298", first);
        AssertGloryArenaWaitingForResponses(game, first, first);
        await game.Act(first, new PassPriorityCommand());
        AssertGloryArenaWaitingForResponses(game, first, second);
        await game.RestoreFromJournal();
        await game.PassResponses();
        Assert.Equal(1, game.State.PlayerScores[first]);
        Assert.Equal(0, game.State.PlayerScores[second]);
        Assert.Equal(3, game.State.PlayerZones[first].Base.Count);

        await game.Act(first, new EndTurnCommand());
        AssertGloryArenaWaitingForResponses(game, second, second);
        await game.PassResponses();
        Assert.Equal(1, game.State.PlayerScores[second]);
        Assert.Equal(4, game.State.PlayerZones[second].Base.Count);

        await game.Act(second, new EndTurnCommand());
        await game.PassResponses();
        Assert.Equal(1, game.State.PlayerScores[first]);
        Assert.Equal(5, game.State.PlayerZones[first].Base.Count);
        await game.Act(first, new EndTurnCommand());
        await game.PassResponses();
        Assert.Equal(1, game.State.PlayerScores[second]);
        Assert.Equal(6, game.State.PlayerZones[second].Base.Count);
        await game.ReplayWithColdRestarts();
    }

    [Fact]
    public async Task RewindingAnOpeningRestoresBothSecondPlayerAndObeliskRuneBonuses()
    {
        const string obelisk = "OGN·284/298";
        var game = await BattlefieldOpening.Start("obelisk-replay-prefix", obelisk, "OGN·294/298");
        await game.Round();
        Assert.Equal(1, game.State.PlayerTurnsStarted!["P2"]);
        var start = FullGameEndToEndTests.BuildBattlefieldFirstTurnReplayInitialState(game.State, obelisk);
        var driver = new VenBasicFlowSpellTests.Driver(start);
        await driver.Act("P1", new EndTurnCommand());
        Assert.Equal(1, driver.State.PlayerTurnsStarted!["P2"]);
        Assert.Equal(4, start.PlayerZones["P2"].RuneDeck.Count - driver.State.PlayerZones["P2"].RuneDeck.Count);
        await driver.Replay();
    }

    private static void AssertGloryArenaWaitingForResponses(BattlefieldOpening game, string turnPlayer, string priority)
    {
        Assert.Equal(0, game.State.PlayerScores[turnPlayer]);
        Assert.Equal(MatchPhases.TurnStart, game.State.Phase);
        Assert.Equal(priority, game.State.PriorityPlayerId);
        var skill = Assert.Single(game.State.StackItems);
        Assert.Equal(game.Battlefield("P2", "OGN·290/298"), skill.SourceObjectId);
        Assert.Equal(turnPlayer, skill.ControllerId);
        Assert.DoesNotContain(game.LatestEvents, e => e.Kind is "SCORE_GAINED" or "RUNES_CALLED");
    }

    [Theory]
    [InlineData("P1")]
    [InlineData("P2")]
    public async Task ForgottenMonumentReleasesScoringOnTheFirstPlayersOwnThirdTurn(string first)
    {
        var second = first == "P1" ? "P2" : "P1";
        var game = await BattlefieldOpening.Start($"forgotten-monument-{first}", "OGN·294/298", "SFD·209/221", first);
        var field = game.Battlefield("P2", "SFD·209/221");
        var unit = await game.PlayUnitToBase(first);
        await game.Act(first, new EndTurnCommand());
        await game.Act(second, new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(unit, field, first);
        await game.PassResponses();

        Assert.Equal(first, game.State.BattlefieldStates[field].ControllerId);
        Assert.Equal(0, game.State.PlayerScores[first]);
        Assert.Contains(game.Events, e => e.Kind == "BATTLEFIELD_SCORE_PREVENTED"
            && Equals(e.Payload.GetValueOrDefault("turnOrdinal"), 2));
        Assert.DoesNotContain(game.Events, e => e.Kind == "BATTLEFIELD_CONQUERED");
        await game.Act(first, new EndTurnCommand());
        await game.Act(second, new EndTurnCommand());

        Assert.Equal(1, game.State.PlayerScores[first]);
        Assert.Contains(game.LatestEvents, e => e.Kind == "BATTLEFIELD_HELD"
            && Equals(e.Payload.GetValueOrDefault("battlefieldObjectId"), field));
        await game.ReplayWithColdRestarts();
    }
}
