using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

/// <summary>A hand shown for a choice is read back from a save, whose dictionaries are in another order, and the choice goes on.</summary>
public sealed class RevealedHandRecoveryTests
{
    [Theory]
    [InlineData("OGN·156/298", true)]
    [InlineData("UNL-135/219", false)] // Its choice costs two experience, so without any the reveal is only confirmed.
    public async Task TheRevealedHandIsReadBackAndAnswered(string card, bool choose)
    {
        var state = Put(Put(Create(), "LONGER", "OGN·083/298", "P2", "HAND"), "U", "OGN·219/298", "P2", "HAND");
        var game = new Driver(Put(state, "REVEAL", card, "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("REVEAL", card, [], Destination: choose ? "" : "BASE"));
        while (game.State.PendingCardChoice is null) await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());

        var choice = game.State.PendingCardChoice;
        Assert.Equal(["LONGER", "U"], choice.ContextObjectIds);
        Assert.Equal(choose ? 1 : 0, choice.RequiredCount);
        Assert.Equal(choose ? 1 : 0, choice.MaxCount);
        await game.ColdCheckpoint();
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, choose ? ["LONGER"] : []));
        Assert.Null(game.State.PendingCardChoice);
        Assert.Empty(game.State.StackItems);
        Assert.Equal(choose ? ["U"] : ["LONGER", "U"], game.State.PlayerZones["P2"].Hand.Order(StringComparer.Ordinal));
        if (choose) Assert.Equal("LONGER", game.State.PlayerZones["P2"].MainDeck[^1]);
    }
}
