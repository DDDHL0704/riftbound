using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class DianaDuelLocationOpeningTests
{
    [Theory]
    [InlineData("BASE", false)]
    [InlineData("OTHER_BATTLEFIELD", false)]
    [InlineData("SAME_BATTLEFIELD", false)]
    [InlineData("SAME_BATTLEFIELD", true)]
    public async Task DianaOffersInsightOnlyAtTheBattlefieldWhereTheDuelStarts(string location, bool pay)
    {
        const string dianaCard = "UNL-079/219", allyCard = "OGN·052/298";
        const string homeCard = "OGN·276/298", awayCard = "OGN·297/298";
        var catalog = await OfficialCardCatalog.LoadDefaultAsync();
        var game = await BattlefieldOpening.Start($"diana-duel-location-{location}-{pay}", homeCard, awayCard,
            p1Roles: ("UNL-189/219", "UNL-082/219"), p1MainCards: [dianaCard, dianaCard, dianaCard, allyCard, allyCard, allyCard],
            catalog: catalog);
        for (var round = 0; round < 20 && (InHand(dianaCard) is null || InHand(allyCard) is null
            || ReadyRunes().Length < 5); round++)
            await game.Round();

        var diana = await PlayUnit(dianaCard, 3);
        var ally = await PlayUnit(allyCard, 2);
        await game.Round();

        var home = game.Battlefield("P1", homeCard);
        var away = game.Battlefield("P2", awayCard);
        if (location == "OTHER_BATTLEFIELD")
        {
            // The first duel is at Diana's battlefield. Decline it before starting the duel across the board.
            await MoveToDuel(diana, away);
            var earlier = DianaPayment();
            await game.Act("P1", new PayCostCommand(earlier.PaymentId, earlier.PaymentWindow, ["DECLINE"]));
            while (game.State.FocusPlayerId is { } focus)
                await game.Act(focus, new PassFocusCommand());
            await game.PassResponses();
        }

        var atDuel = location == "SAME_BATTLEFIELD";
        var deckBefore = game.State.PlayerZones["P1"].MainDeck.ToArray();
        var manaBefore = game.State.RunePools["P1"].Mana;
        await MoveToDuel(atDuel ? diana : ally, home);
        Assert.Equal(atDuel ? home : location == "OTHER_BATTLEFIELD" ? away : null,
            game.State.ObjectLocations[diana].BattlefieldObjectId);
        if (!atDuel)
        {
            Assert.Null(game.State.PendingPayment);
            Assert.DoesNotContain(game.LatestEvents, evt => evt.Kind == "TRIGGER_QUEUED"
                && Equals(evt.Payload.GetValueOrDefault("sourceObjectId"), diana));
            Assert.Equal("P1", game.State.FocusPlayerId);
        }
        else
        {
            var payment = DianaPayment();
            Assert.Equal(diana, Assert.Single(game.State.StackItems).SourceObjectId);
            if (pay && manaBefore == 0)
                await game.Act("P1", new TapRuneCommand(ReadyRunes()[0]));
            await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, [pay ? "PAY" : "DECLINE"]));
            if (pay)
            {
                for (var pass = 0; pass < 2; pass++)
                    await game.Act(Assert.IsType<string>(game.State.PriorityPlayerId), new PassPriorityCommand());

                var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
                Assert.Equal("INSIGHT", choice.ChoiceWindow);
                Assert.Equal("P1", choice.PlayerId);
                Assert.Equal(deckBefore[0], Assert.Single(choice.LegalObjectIds));
                Assert.DoesNotContain(deckBefore[0], JsonSerializer.Serialize(game.PromptFor("P2")), StringComparison.Ordinal);
                await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [deckBefore[0]]));

                var revealed = Assert.Single(game.LatestEvents, evt => evt.Kind == "CARD_REVEALED");
                Assert.Equal(deckBefore[1], revealed.Payload["cardObjectId"]);
                var cardNo = game.State.CardObjects[deckBefore[1]].CardNo;
                var drawn = catalog.Cards.Single(card => card.CardNo == cardNo).CardCategoryNameList.Contains("法术");
                Assert.Equal(drawn, game.State.PlayerZones["P1"].Hand.Contains(deckBefore[1]));
                Assert.Equal(deckBefore.Skip(drawn ? 2 : 1).Append(deckBefore[0]), game.State.PlayerZones["P1"].MainDeck);
                Assert.Equal(Math.Max(0, manaBefore - 1), game.State.RunePools["P1"].Mana);
            }
            Assert.Equal("P1", game.State.FocusPlayerId);
        }

        if (!pay)
        {
            Assert.Equal(deckBefore, game.State.PlayerZones["P1"].MainDeck);
            Assert.Equal(manaBefore, game.State.RunePools["P1"].Mana);
        }
        Assert.Null(game.State.PendingCardChoice);
        await game.Replay();

        string? InHand(string card) => game.State.PlayerZones["P1"].Hand
            .FirstOrDefault(id => game.State.CardObjects[id].CardNo == card);

        string[] ReadyRunes() => game.State.PlayerZones["P1"].Base.Where(id =>
            !game.State.CardObjects[id].IsExhausted && game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        async Task<string> PlayUnit(string card, int mana)
        {
            var id = Assert.IsType<string>(InHand(card));
            var play = new PlayCardCommand(id, card, [], Destination: "BASE",
                OptionalCosts: ReadyRunes().Take(mana).Select(rune => $"TAP_RUNE:{rune}").ToArray());
            var quote = await game.Quote("P1", play);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act("P1", play);
            await game.PassResponses();
            return id;
        }

        async Task MoveToDuel(string unit, string field)
        {
            await game.Act("P1", new MoveUnitCommand(unit, "BASE", $"BATTLEFIELD:{field}"));
            var duel = Assert.Single(game.LatestEvents, evt => evt.Kind == "SPELL_DUEL_STARTED");
            Assert.Equal(field, duel.Payload["battlefieldObjectId"]);
        }

        PendingPaymentState DianaPayment()
        {
            var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
            Assert.Equal("P1", payment.PlayerId);
            Assert.Equal("INSIGHT_EFFECT", payment.PaymentWindow);
            Assert.Equal(1, payment.ManaCost);
            Assert.Contains(CommandTypes.PayCost, game.PromptFor("P1").EnabledActions());
            Assert.DoesNotContain(CommandTypes.PayCost, game.PromptFor("P2").EnabledActions());
            return payment;
        }
    }
}
