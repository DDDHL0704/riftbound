using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldLocalUnitPlayOpeningTests
{
    [Fact]
    public async Task IdolValleyConfirmsPaymentAndThenBoonsOnlyTheUnitPlayedHere()
    {
        var (game, field, anchor, baseUnit) = await Conquer("UNL-218/219");
        var unit = await PlayHere(game, field);
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        Assert.Equal(1, payment.ManaCost);
        var trigger = Assert.Single(game.State.StackItems, item => item.StackItemId == payment.ResolvingStackItemId);
        Assert.Equal(field, trigger.SourceObjectId);
        Assert.Empty(trigger.TargetObjectIds);
        Assert.DoesNotContain(CardObjectTags.Boon, game.State.CardObjects[unit].Tags);
        var mana = game.State.RunePools["P1"].Mana;

        var option = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Enabled && c.Action == CommandTypes.PayCost);
        Assert.Contains(Assert.Single(option.SelectionSteps!).Choices, c => c.Id == "PAY");
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["PAY"]));
        Assert.Equal(mana - 1, game.State.RunePools["P1"].Mana);
        Assert.DoesNotContain(CardObjectTags.Boon, game.State.CardObjects[unit].Tags);
        await game.PassResponses();

        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects[unit].Tags);
        Assert.DoesNotContain(CardObjectTags.Boon, game.State.CardObjects[anchor].Tags);
        Assert.DoesNotContain(CardObjectTags.Boon, game.State.CardObjects[baseUnit].Tags);
        await game.Replay();
    }

    [Fact]
    public async Task MeteorSpringMovesAnotherUnitFromHereAndOnlyOnTheFirstPlay()
    {
        var (game, field, anchor, baseUnit) = await Conquer("UNL-215/219");
        var unit = await PlayHere(game, field);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("TRIGGER_CONFIRMATION", choice.ChoiceWindow);
        Assert.Equal(field, choice.SourceObjectId);
        Assert.Equal(anchor, Assert.Single(choice.LegalObjectIds));
        Assert.Null(game.State.PendingPayment);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [anchor]));
        Assert.Equal(field, game.State.ObjectLocations[anchor].BattlefieldObjectId);
        await game.PassResponses();

        Assert.Contains(anchor, game.State.PlayerZones["P1"].Base);
        Assert.Contains(baseUnit, game.State.PlayerZones["P1"].Base);
        Assert.Equal(field, game.State.ObjectLocations[unit].BattlefieldObjectId);
        var next = await PlayHere(game, field);
        Assert.Null(game.State.PendingCardChoice);
        Assert.Null(game.State.PendingPayment);
        Assert.Equal(field, game.State.ObjectLocations[next].BattlefieldObjectId);
        await game.Replay();
    }

    private static async Task<(BattlefieldOpening Game, string Field, string Anchor, string BaseUnit)> Conquer(string cardNo)
    {
        var game = await BattlefieldOpening.Start($"local-unit-play-{cardNo}", "OGN·294/298", cardNo);
        var field = game.Battlefield("P2", cardNo);
        var anchor = await game.PlayUnitToBase();
        await game.Round();
        await game.MoveToUncontrolledBattlefield(anchor, field);
        await game.PassResponses();
        var baseUnit = await game.PlayUnitToBase();
        Assert.Null(game.State.PendingCardChoice);
        Assert.Null(game.State.PendingPayment);
        await game.Round();
        foreach (var rune in game.State.PlayerZones["P1"].Base
                     .Where(id => game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray())
            await game.Act("P1", new TapRuneCommand(rune));
        return (game, field, anchor, baseUnit);
    }

    private static async Task<string> PlayHere(BattlefieldOpening game, string field)
    {
        foreach (var id in game.State.PlayerZones["P1"].Hand)
        {
            var card = game.State.CardObjects[id];
            if (!card.Tags.Contains(CardObjectTags.UnitCard))
                continue;
            var play = new PlayCardCommand(id, card.CardNo!, [], Destination: $"BATTLEFIELD:{field}");
            var quote = await game.Quote("P1", play);
            if (!quote.CanPay || quote.RequiresTargetSelection)
                continue;

            await game.Act("P1", play);
            while (game.State.PriorityPlayerId is { } priority)
                await game.Act(priority, new PassPriorityCommand());
            Assert.Equal(field, game.State.ObjectLocations[id].BattlefieldObjectId);
            return id;
        }
        throw new InvalidOperationException("No affordable unit can be played to the battlefield.");
    }
}
