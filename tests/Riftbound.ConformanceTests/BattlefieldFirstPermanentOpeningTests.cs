using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldFirstPermanentOpeningTests
{
    [Theory]
    [InlineData("RAD·163/167", true)]
    [InlineData("RAD·165/167", false)]
    public async Task FirstPermanentInThisBattlefieldUsesItsLocalEffectOncePerTurn(string cardNo, bool reducesMana)
    {
        var game = await BattlefieldOpening.Start("first-local-permanent-opening", cardNo, "OGN·294/298");
        var field = game.Battlefield("P1", cardNo);
        var unit = await game.PlayUnitToBase();
        await game.Round();
        await game.MoveToUncontrolledBattlefield(unit, field);
        await game.Round();

        foreach (var rune in game.State.PlayerZones["P1"].Base
                     .Where(id => game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray())
            await game.Act("P1", new TapRuneCommand(rune));

        foreach (var (destination, firstHere) in new[]
                 {
                     ("BASE", false),
                     ($"BATTLEFIELD:{field}", true),
                     ($"BATTLEFIELD:{field}", false)
                 })
        {
            var (play, quote) = await QuotedUnit(game, destination);
            var cost = Assert.IsType<PlayCostBreakdownDto>(quote.Cost);
            Assert.Equal(cost.PrintedMana - (reducesMana && firstHere ? 1 : 0), cost.Mana);
            var mana = game.State.RunePools["P1"].Mana;
            await game.Act("P1", play);
            var expectsInsight = !reducesMana && firstHere;
            if (expectsInsight)
            {
                // Insight pauses resolution with its skill still on the chain.
                while (game.State.PriorityPlayerId is { } priority)
                    await game.Act(priority, new PassPriorityCommand());
            }
            else
            {
                await game.PassResponses();
            }
            Assert.Equal(mana - cost.Mana, game.State.RunePools["P1"].Mana);
            Assert.Equal(destination == "BASE" ? null : field,
                game.State.ObjectLocations[play.SourceObjectId!].BattlefieldObjectId);
            if (!expectsInsight)
            {
                Assert.Null(game.State.PendingCardChoice);
                continue;
            }

            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Equal(field, choice.SourceObjectId);
            Assert.Equal("INSIGHT", choice.ChoiceWindow);
            var top = Assert.Single(choice.LegalObjectIds);
            var deck = game.State.PlayerZones["P1"].MainDeck;
            Assert.Equal(deck[0], top);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [top]));
            Assert.Equal(deck.Skip(1).Append(top), game.State.PlayerZones["P1"].MainDeck);
            Assert.Empty(game.State.StackItems);
        }
        await game.ReplayWithColdRestarts();
    }

    private static async Task<(PlayCardCommand Command, PlayCostQuoteDto Quote)> QuotedUnit(BattlefieldOpening game, string destination)
    {
        foreach (var id in game.State.PlayerZones["P1"].Hand)
        {
            var card = game.State.CardObjects[id];
            if (!card.Tags.Contains(CardObjectTags.UnitCard))
                continue;
            var play = new PlayCardCommand(id, card.CardNo!, [], Destination: destination);
            var quote = await game.Quote("P1", play);
            if (quote.CanPay && !quote.RequiresTargetSelection)
                return (play, quote);
        }

        throw new InvalidOperationException($"No affordable unit can be played to {destination}.");
    }
}
