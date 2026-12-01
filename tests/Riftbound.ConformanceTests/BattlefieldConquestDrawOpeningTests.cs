using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldConquestDrawOpeningTests
{
    [Theory]
    [InlineData(4, true)]
    [InlineData(4, false)]
    [InlineData(6, false)]
    public async Task ConquestWithAtMostFourRunesOffersTheDrawAtConfirmation(int runeCount, bool accept)
    {
        const string cardNo = "VEN·162";
        var game = await BattlefieldOpening.Start($"low-rune-conquest-{runeCount}-{accept}", "OGN·294/298", cardNo);
        var field = game.Battlefield("P2", cardNo);
        var unit = await game.PlayUnitToBase();
        await game.Round();
        if (runeCount == 6)
            await game.Round();

        var runes = game.State.PlayerZones["P1"].Base
            .Where(id => game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();
        Assert.Equal(runeCount, runes.Length);
        await game.Act("P1", new TapRuneCommand(runes[0]));
        var hand = game.State.PlayerZones["P1"].Hand;

        await game.MoveToUncontrolledBattlefield(unit, field);

        Assert.Equal("P1", game.State.BattlefieldStates[field].ControllerId);
        Assert.Equal(hand, game.State.PlayerZones["P1"].Hand);
        if (runeCount > 4)
        {
            Assert.Null(game.State.PendingPayment);
            Assert.Empty(game.State.StackItems);
            Assert.Equal(1, game.State.RunePools["P1"].Mana);
        }
        else
        {
            await Confirm(game, accept ? "PAY" : "DECLINE");
            Assert.Equal(hand, game.State.PlayerZones["P1"].Hand);
            Assert.Equal(accept ? 0 : 1, game.State.RunePools["P1"].Mana);
            if (accept)
            {
                var skill = Assert.Single(game.State.StackItems);
                Assert.Equal(TriggerKinds.BattlefieldConquerLowRunesPayDraw, skill.EffectKind);
                Assert.Equal(field, skill.SourceObjectId);
                await game.RestoreFromJournal();
                await game.PassResponses();
                Assert.Equal(hand.Count + 1, game.State.PlayerZones["P1"].Hand.Count);
            }
            else
            {
                Assert.Empty(game.State.StackItems);
            }
        }
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SunkenTempleChecksForAPowerfulSurvivorAtTheConqueredBattlefield(bool powerful)
    {
        const string temple = "SFD·218/221";
        const string vex = "UNL-055/219";
        var game = await BattlefieldOpening.Start($"sunken-temple-opening-{powerful}", "OGN·294/298", temple,
            p1Roles: ("UNL-232/219", vex));
        var field = game.Battlefield("P2", temple);
        var weakerUnit = await game.PlayUnitToBase();
        await game.Round();
        await game.Round();
        var runes = Runes(game);
        foreach (var rune in runes.Take(5))
            await game.Act("P1", new TapRuneCommand(rune));
        await game.Act("P1", new RecycleRuneCommand(runes.First(id => game.State.CardObjects[id].CardNo is "OGN·042/298" or "OGN·042a/298" or "OGN·042b/298"
            or "SFD·R02" or "SFD·R02a" or "SFD·R02b" or "UNL-R02" or "UNL-R02a")));
        var champion = Assert.Single(game.State.PlayerZones["P1"].ChampionZone);
        var play = new PlayCardCommand(champion, vex, [], Destination: "BASE");
        var quote = await game.Quote("P1", play);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act("P1", play);
        await game.PassResponses();
        await game.Round();
        await game.Act("P1", new TapRuneCommand(Runes(game)[0]));
        var hand = game.State.PlayerZones["P1"].Hand;

        var conqueror = powerful ? champion : weakerUnit;
        await game.MoveToUncontrolledBattlefield(conqueror, field);

        if (powerful)
        {
            var item = Assert.Single(game.State.StackItems);
            Assert.Equal(TriggerKinds.BattlefieldConquerPowerfulPayDraw, item.EffectKind);
            Assert.Equal(champion, Assert.Single(item.BattlefieldConquestMight!.PowerfulUnits).Source.ObjectId);
            await Confirm(game, "PAY");
            Assert.Equal(hand, game.State.PlayerZones["P1"].Hand);
            await game.PassResponses();
            Assert.Equal(hand.Count + 1, game.State.PlayerZones["P1"].Hand.Count);
        }
        else
        {
            Assert.Contains(champion, game.State.PlayerZones["P1"].Base);
            Assert.Null(game.State.PendingPayment);
            Assert.Empty(game.State.StackItems);
            Assert.Equal(hand, game.State.PlayerZones["P1"].Hand);
        }
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TreasurePileCreatesExhaustedGoldOnlyAfterThePaidTriggerResolves(bool pay)
    {
        const string cardNo = "SFD·220/221";
        var game = await BattlefieldOpening.Start($"treasure-pile-opening-{pay}", "OGN·294/298", cardNo);
        var field = game.Battlefield("P2", cardNo);
        var unit = await game.PlayUnitToBase();
        await game.Round();
        await game.Act("P1", new TapRuneCommand(Runes(game)[0]));
        await game.MoveToUncontrolledBattlefield(unit, field);

        await Confirm(game, pay ? "SPEND_MANA:1" : "DECLINE");

        Assert.Equal(pay ? 0 : 1, game.State.RunePools["P1"].Mana);
        Assert.Empty(Gold(game));
        Assert.DoesNotContain(game.LatestEvents, e => e.Kind == "EQUIPMENT_TOKEN_CREATED");
        if (pay)
        {
            var skill = Assert.Single(game.State.StackItems);
            Assert.Equal(TriggerKinds.BattlefieldConquerPayCreateGold, skill.EffectKind);
            Assert.Equal(field, skill.SourceObjectId);
            await game.RestoreFromJournal();
            await game.PassResponses();
            var gold = Assert.Single(Gold(game));
            Assert.Equal("BASE", game.State.ObjectLocations[gold].Zone);
            Assert.True(game.State.CardObjects[gold].IsExhausted);
        }
        await game.Replay();
    }

    private static async Task Confirm(BattlefieldOpening game, string choice)
    {
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        var candidate = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.PayCost && c.Enabled);
        var choices = Assert.Single(candidate.SelectionSteps!).Choices;
        var selected = Assert.Single(choices, c => c.Id == choice);
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, [selected.Id]));
    }

    private static string[] Runes(BattlefieldOpening game) => game.State.PlayerZones["P1"].Base
        .Where(id => game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();

    private static IEnumerable<string> Gold(BattlefieldOpening game) => game.State.PlayerZones["P1"].Base
        .Where(id => game.State.CardObjects[id].TokenFactoryCardNo == "SFD·T03");
}
