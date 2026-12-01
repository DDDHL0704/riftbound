using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldConquestChoicesOpeningTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShiranaCanSpendABoonAtBaseWhileConqueringElsewhere(bool accept)
    {
        const string arenaCard = "OGN·283/298", monasteryCard = "OGN·282/298";
        var game = await BattlefieldOpening.Start($"shirana-opening-{accept}", arenaCard, monasteryCard);
        var arena = game.Battlefield("P1", arenaCard);
        var monastery = game.Battlefield("P2", monasteryCard);
        var boonUnit = await game.PlayUnitToBase();
        await game.Round();
        var conqueror = await game.PlayUnitToBase();
        await game.MoveToUncontrolledBattlefield(boonUnit, arena);
        await game.Round();
        await Select(game, [boonUnit]);
        await game.PassResponses();
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects[boonUnit].Tags);
        await game.Act("P1", new MoveUnitCommand(boonUnit, "BATTLEFIELD", "BASE"));
        Assert.Contains(boonUnit, game.State.PlayerZones["P1"].Base);

        var hand = game.State.PlayerZones["P1"].Hand;
        await game.MoveToUncontrolledBattlefield(conqueror, monastery);
        await OrderConquestTriggers(game);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(boonUnit, Assert.Single(choice.LegalObjectIds));
        await Select(game, accept ? [boonUnit] : []);

        Assert.Equal(!accept, game.State.CardObjects[boonUnit].Tags.Contains(CardObjectTags.Boon));
        Assert.Equal(hand, game.State.PlayerZones["P1"].Hand);
        if (accept)
        {
            var skill = Assert.Single(game.State.StackItems, item => item.SourceObjectId == monastery);
            Assert.Equal(TriggerKinds.BattlefieldConquerConsumeBoonDraw, skill.EffectKind);
            Assert.Empty(skill.TargetObjectIds);
        }
        else
        {
            Assert.DoesNotContain(game.State.StackItems, item => item.SourceObjectId == monastery);
        }
        await game.PassResponses();
        Assert.Equal(hand.Count + (accept ? 1 : 0), game.State.PlayerZones["P1"].Hand.Count);
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoonveilCanReadyExhaustedEquipmentInTheControllersBase(bool accept)
    {
        const string treasureCard = "SFD·220/221", moonveilCard = "SFD·221/221";
        var game = await BattlefieldOpening.Start($"moonveil-opening-{accept}", treasureCard, moonveilCard);
        var treasure = game.Battlefield("P1", treasureCard);
        var moonveil = game.Battlefield("P2", moonveilCard);
        var first = await game.PlayUnitToBase();
        await game.Round();
        var second = await game.PlayUnitToBase();
        await game.Round();
        await game.Act("P1", new TapRuneCommand(Runes(game)[0]));
        await game.MoveToUncontrolledBattlefield(first, treasure);
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        var candidate = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.PayCost && c.Enabled);
        Assert.Contains(Assert.Single(candidate.SelectionSteps!).Choices, c => c.Id == "SPEND_MANA:1");
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["SPEND_MANA:1"]));
        await game.PassResponses();
        var gold = Assert.Single(game.State.PlayerZones["P1"].Base,
            id => game.State.CardObjects[id].TokenFactoryCardNo == "SFD·T03");
        Assert.True(game.State.CardObjects[gold].IsExhausted);

        await game.MoveToUncontrolledBattlefield(second, moonveil);
        await OrderConquestTriggers(game);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Contains(gold, choice.LegalObjectIds);
        await Select(game, accept ? [gold] : []);
        Assert.True(game.State.CardObjects[gold].IsExhausted);

        if (accept)
        {
            var skill = Assert.Single(game.State.StackItems, item => item.SourceObjectId == moonveil);
            Assert.Equal(gold, Assert.Single(skill.TargetObjectIds));
        }
        else
        {
            Assert.DoesNotContain(game.State.StackItems, item => item.SourceObjectId == moonveil);
        }
        await game.PassResponses();
        Assert.Equal(!accept, game.State.CardObjects[gold].IsExhausted);
        Assert.Contains(gold, game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    [Fact]
    public async Task WildfireGrantsHasteAfterResponsesAndOnlyToTheNextUnitThisTurn()
    {
        const string wildfireCard = "RAD·162/167", championCard = "UNL-022/219";
        var game = await BattlefieldOpening.Start("wildfire-opening", "OGN·294/298", wildfireCard);
        var wildfire = game.Battlefield("P2", wildfireCard);
        var unit = await game.PlayUnitToBase();
        for (var round = 0; round < 4; round++)
            await game.Round();

        var runes = Runes(game);
        foreach (var rune in runes.Take(5))
            await game.Act("P1", new TapRuneCommand(rune));
        var redRunes = runes.Where(id => game.State.CardObjects[id].Tags.Contains("COLOR:red", StringComparer.OrdinalIgnoreCase)).Take(2).ToArray();
        Assert.Equal(2, redRunes.Length);
        foreach (var rune in redRunes)
            await game.Act("P1", new RecycleRuneCommand(rune));
        var champion = Assert.Single(game.State.PlayerZones["P1"].ChampionZone);
        var regular = new PlayCardCommand(champion, championCard, [], Destination: "BASE");
        var haste = regular with { OptionalCosts = [HasteOptionalCostNames.HasteReady] };
        var normalQuote = await game.Quote("P1", regular);
        Assert.True(normalQuote.CanPay, normalQuote.Message);
        Assert.False((await game.Quote("P1", haste)).IsValid);

        await game.MoveToUncontrolledBattlefield(unit, wildfire);
        Assert.Equal(wildfire, Assert.Single(game.State.StackItems).SourceObjectId);
        Assert.DoesNotContain(game.Events, e => e.Kind == "NEXT_UNIT_PLAY_GRANT_CREATED");
        await game.PassResponses();

        var hastenedQuote = await game.Quote("P1", haste);
        Assert.True(hastenedQuote.CanPay, hastenedQuote.Message);
        Assert.Equal(normalQuote.Cost!.Mana + 1, hastenedQuote.Cost!.Mana);
        Assert.Equal(normalQuote.Cost.PowerByTrait[RuneTrait.Red] + 1, hastenedQuote.Cost.PowerByTrait[RuneTrait.Red]);
        await game.Act("P1", haste);
        await game.PassResponses();

        Assert.Contains(champion, game.State.PlayerZones["P1"].Base);
        Assert.False(game.State.CardObjects[champion].IsExhausted);
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, marker => marker.StartsWith("NEXT_UNIT_PLAY_GRANT:", StringComparison.Ordinal));
        await game.Replay();
    }

    private static Task Select(BattlefieldOpening game, string[] chosen)
    {
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        return game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, chosen));
    }

    private static async Task OrderConquestTriggers(BattlefieldOpening game)
    {
        var candidate = Assert.Single(game.PromptFor("P1").Candidates!,
            option => option.Enabled && option.Action == CommandTypes.OrderTriggers);
        var metadata = JsonSerializer.SerializeToElement(candidate.Metadata);
        var triggerIds = metadata.GetProperty("orderedTriggerIds").EnumerateArray().Select(id => id.GetString()!).ToArray();
        Assert.Equal(2, triggerIds.Length);
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: triggerIds));
    }

    private static string[] Runes(BattlefieldOpening game) => game.State.PlayerZones["P1"].Base
        .Where(id => game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();
}
