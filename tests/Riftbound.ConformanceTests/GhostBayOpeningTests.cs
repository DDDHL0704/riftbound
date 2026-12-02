using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class GhostBayOpeningTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task GhostBayOffersPaymentOnlyForAUnitReturningFromHere(bool fromGhostBay, bool pay)
    {
        const string bay = "UNL-214/219", otherField = "OGN·294/298", reconsider = "OGN·104/298", sentinel = "OGN·096/298";
        var game = await BattlefieldOpening.Start($"ghost-bay-opening-{fromGhostBay}-{pay}", otherField, bay,
            p1MainCards: [reconsider, reconsider, reconsider, sentinel, sentinel, sentinel]);
        var ghostBay = game.Battlefield("P2", bay);
        var other = game.Battlefield("P1", otherField);
        for (var round = 0; round < 34 && (InHand(reconsider).Length == 0 || InHand(sentinel).Length < 2); round++)
            await game.Round();
        var source = Assert.IsType<string>(InHand(reconsider).FirstOrDefault());
        var units = InHand(sentinel).Take(2).ToArray();
        Assert.Equal(2, units.Length);
        foreach (var unit in units)
        {
            var taps = Runes().Where(id => !game.State.CardObjects[id].IsExhausted)
                .Take(2).Select(id => "TAP_RUNE:" + id).ToArray();
            var playUnit = new PlayCardCommand(unit, sentinel, [], OptionalCosts: taps, Destination: "BASE");
            Assert.True((await game.Quote("P1", playUnit)).CanPay);
            await game.Act("P1", playUnit);
            await game.PassResponses();
            await game.Round();
        }
        var first = units[0];
        var second = units[1];
        await game.MoveToUncontrolledBattlefield(first, ghostBay);
        await game.PassResponses();
        await game.MoveToUncontrolledBattlefield(second, other);
        await game.PassResponses();
        Assert.Equal("P1", game.State.BattlefieldStates[ghostBay].ControllerId);

        // Keep enough runes and mana for both the spell and an optional payment.
        string[] Runes() => game.State.PlayerZones["P1"].Base.Where(id =>
            game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();
        while (game.State.PlayerZones["P1"].RuneDeck.Count < 2)
            await game.Act("P1", new RecycleRuneCommand(Runes()[0]));
        foreach (var rune in Runes().Where(id => !game.State.CardObjects[id].IsExhausted).Take(2))
            await game.Act("P1", new TapRuneCommand(rune));
        var target = fromGhostBay ? first : second;
        var deck = game.State.PlayerZones["P1"].RuneDeck.ToArray();
        var play = new PlayCardCommand(source, reconsider, [target]);
        var quote = await game.Quote("P1", play);
        Assert.True(quote.CanPay, quote.Message);
        Assert.Equal(1, quote.Cost!.Mana);
        await game.Act("P1", play);
        var eventCount = game.Events.Count();
        while (game.State.PriorityPlayerId is { } priority && game.State.PendingPayment is null)
            await game.Act(priority, new PassPriorityCommand());

        Assert.Contains(target, game.State.PlayerZones["P1"].Hand);
        Assert.Equal(deck.Skip(1), game.State.PlayerZones["P1"].RuneDeck);
        Assert.DoesNotContain(game.Events.Skip(eventCount), e => e.Kind == "COST_PAID");
        var payOffered = game.PromptFor("P1").EnabledActions().Contains(CommandTypes.PayCost);
        Assert.Equal(fromGhostBay, payOffered);
        if (fromGhostBay)
        {
            var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
            Assert.Equal(1, payment.ManaCost);
            Assert.Equal("P1", payment.PlayerId);
            var item = Assert.Single(game.State.StackItems);
            Assert.Equal(ghostBay, item.SourceObjectId);
            Assert.Empty(item.TargetObjectIds);
            Assert.DoesNotContain(CommandTypes.PayCost, game.PromptFor("P2").EnabledActions());
            await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow,
                [pay ? "PAY" : "DECLINE"]), verifyColdRetry: pay);
            Assert.Equal(deck.Skip(1), game.State.PlayerZones["P1"].RuneDeck);
            Assert.Equal(pay ? 0 : 1, game.State.RunePools["P1"].Mana);
            if (pay)
                Assert.NotNull(game.State.PriorityPlayerId);
            await game.PassResponses();
        }
        Assert.Equal(deck.Skip(pay ? 2 : 1), game.State.PlayerZones["P1"].RuneDeck);
        if (pay)
        {
            Assert.Contains(deck[1], game.State.PlayerZones["P1"].Base);
            Assert.True(game.State.CardObjects[deck[1]].IsExhausted);
        }
        await game.Replay();

        string[] InHand(string cardNo) => game.State.PlayerZones["P1"].Hand.Where(id =>
            game.State.CardObjects[id].CardNo == cardNo).ToArray();
    }
}
