using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldTurnStartOpeningTests
{
    private const string OtherField = "OGN·294/298";

    [Fact]
    public async Task FrostholdDamagesItsOccupantsBeforeTheTurnPlayerChannelsAndDraws()
    {
        const string cardNo = "UNL-212/219";
        var game = await BattlefieldOpening.Start("frosthold-start-opening", OtherField, cardNo);
        var field = game.Battlefield("P2", cardNo);
        await game.PassResponses();
        var occupant = await game.PlayUnitToBase();
        await game.Act("P1", new EndTurnCommand());
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());
        await game.PassResponses();
        await game.MoveToUncontrolledBattlefield(occupant, field);
        var baseUnit = await game.PlayUnitToBase();
        var opponentBefore = game.State.PlayerZones["P2"];

        await game.Act("P1", new EndTurnCommand());

        var trigger = Assert.Single(game.State.StackItems);
        Assert.Equal(field, trigger.SourceObjectId);
        Assert.Equal("P1", trigger.ControllerId);
        Assert.Equal(MatchPhases.TurnStart, game.State.Phase);
        Assert.Equal(0, game.State.CardObjects[occupant].Damage);
        Assert.Equal(opponentBefore.Hand, game.State.PlayerZones["P2"].Hand);
        Assert.Equal(opponentBefore.RuneDeck, game.State.PlayerZones["P2"].RuneDeck);

        await game.PassResponses();

        Assert.Equal(MatchPhases.Main, game.State.Phase);
        var damage = Assert.Single(game.LatestEvents, e => e.Kind == "DAMAGE_APPLIED"
            && Equals(e.Payload.GetValueOrDefault("sourceObjectId"), field));
        Assert.Equal(occupant, damage.Payload["targetObjectId"]);
        Assert.Equal(1, damage.Payload["damage"]);
        Assert.Equal(0, game.State.CardObjects[baseUnit].Damage);
        Assert.Equal(opponentBefore.Hand.Count + 1, game.State.PlayerZones["P2"].Hand.Count);
        Assert.Equal(opponentBefore.RuneDeck.Skip(2), game.State.PlayerZones["P2"].RuneDeck);
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DuskpetalLabCostsAnOccupantAndDrawsOnlyAfterResponses(bool accept)
    {
        const string cardNo = "UNL-209/219";
        var game = await BattlefieldOpening.Start($"duskpetal-lab-start-{accept}", OtherField, cardNo);
        var field = game.Battlefield("P2", cardNo);
        var occupant = await game.PlayUnitToBase();
        await game.Round();
        await game.MoveToUncontrolledBattlefield(occupant, field);
        var baseUnit = await game.PlayUnitToBase();
        var before = game.State.PlayerZones["P1"];
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal(MatchPhases.Main, game.State.Phase);
        Assert.Null(game.State.PendingCardChoice);
        await game.Act("P2", new EndTurnCommand());

        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(field, choice.SourceObjectId);
        Assert.Equal(occupant, Assert.Single(choice.LegalObjectIds));
        Assert.Equal(before.Hand, game.State.PlayerZones["P1"].Hand);
        Assert.Equal(1, game.State.PlayerScores["P1"]);

        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, accept ? [occupant] : []));
        if (accept)
        {
            Assert.Contains(occupant, game.State.PlayerZones["P1"].Graveyard);
            Assert.Equal(before.Hand, game.State.PlayerZones["P1"].Hand);
            Assert.Equal(field, Assert.Single(game.State.StackItems).SourceObjectId);
            await game.PassResponses();
        }
        else
        {
            Assert.Equal(field, game.State.ObjectLocations[occupant].BattlefieldObjectId);
        }
        Assert.Contains(baseUnit, game.State.PlayerZones["P1"].Base);
        Assert.Equal(before.Hand.Count + (accept ? 2 : 1), game.State.PlayerZones["P1"].Hand.Count);
        Assert.Equal(MatchPhases.Main, game.State.Phase);
        await game.Replay();
    }

    [Fact]
    public async Task CosmicVistaChecksItsControllersRuneDeckBeforeChanneling()
    {
        const string cardNo = "RAD·160/167";
        var game = await BattlefieldOpening.Start("cosmic-vista-hold-opening", OtherField, cardNo);
        var field = game.Battlefield("P2", cardNo);
        var unit = await game.PlayUnitToBase();
        for (var round = 0; round < 4; round++)
            await game.Round();
        Assert.Equal(2, game.State.PlayerZones["P1"].RuneDeck.Count);
        await game.MoveToUncontrolledBattlefield(unit, field);

        await game.Round();

        Assert.Empty(game.State.PlayerZones["P1"].RuneDeck);
        Assert.Equal(2, game.State.PlayerScores["P1"]);
        Assert.Equal(MatchPhases.Main, game.State.Phase);

        await game.Round();

        Assert.Equal(field, Assert.Single(game.State.StackItems).SourceObjectId);
        Assert.Equal(3, game.State.PlayerScores["P1"]);
        await game.PassResponses();
        Assert.Equal(4, game.State.PlayerScores["P1"]);
        Assert.Equal(MatchPhases.Main, game.State.Phase);
        await game.Replay();
    }

    [Theory]
    [InlineData("OGN·276/298", "P1")]
    [InlineData("OGN·276/298", "P2")]
    [InlineData("OGN·276a/298", "P1")]
    public async Task AscendantSpireRaisesTheWinningScoreWhileUncontrolled(string cardNo, string first)
    {
        var game = await BattlefieldOpening.Start("ascendant-spire-win-from-opening", OtherField, cardNo, first);
        var spire = game.Battlefield("P2", cardNo);
        var other = game.Battlefield("P1", OtherField);
        var unit = await game.PlayUnitToBase(first);
        async Task Round()
        {
            await game.Act(first, new EndTurnCommand());
            await game.Act(first == "P1" ? "P2" : "P1", new EndTurnCommand());
        }
        await Round();
        await game.MoveToUncontrolledBattlefield(unit, other, first);
        for (var score = 2; score <= 8; score++)
        {
            await Round();
            Assert.Equal(score, game.State.PlayerScores[first]);
            Assert.Equal(MatchStatuses.InProgress, game.State.Status);
            Assert.Null(game.State.BattlefieldStates[spire].ControllerId);
        }

        await Round();

        Assert.Equal(9, game.State.PlayerScores[first]);
        Assert.Equal(first, game.State.WinnerPlayerId);
        Assert.Equal(MatchStatuses.Finished, game.State.Status);
        await game.ReplayWithColdRestarts();
    }
}
