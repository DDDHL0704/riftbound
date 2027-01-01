using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class UnitPlayOrderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InstructorDrawAndGrantedPredictResolveInEitherOrder(bool predictFirst)
    {
        const string seer = "OGN·100/298", instructor = "OGN·087/298";
        var game = new Driver(Put(Put(Create(), "SEER", seer, "P1", "HAND"), "INSTRUCTOR", instructor, "P1", "HAND"));
        await game.PlayQuoted("P1", new("SEER", seer, []));
        await game.Top();
        var first = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(first.ChoiceId, first.ChoiceWindow, []));

        var deck = game.State.PlayerZones["P1"].MainDeck;
        await game.PlayQuoted("P1", new("INSTRUCTOR", instructor, []));
        var predict = Assert.Single(game.State.TriggerQueue, t => t.InsightContext?.Kind == "GRANTED_PREDICT");
        var draw = Assert.Single(game.State.TriggerQueue, t => t.PermanentPlayStackItemId is not null);
        await game.ColdCheckpoint();
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: predictFirst
            ? [predict.TriggerId, draw.TriggerId] : [draw.TriggerId, predict.TriggerId]));
        if (!predictFirst) await game.Top();
        await game.Top();
        var look = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        var seen = deck[predictFirst ? 0 : 1];
        Assert.Equal(seen, Assert.Single(look.LegalObjectIds));
        await game.Act("P1", new ChooseCardsCommand(look.ChoiceId, look.ChoiceWindow, [seen]));
        if (predictFirst) await game.Top();
        Assert.Equal(deck[predictFirst ? 1 : 0], Assert.Single(game.State.PlayerZones["P1"].Hand));
        Assert.Empty(game.State.StackItems);
        await game.ColdCheckpoint();
        await game.Replay();
    }

    [Fact]
    public async Task BrightFutureKeepsTheFirstUnitSkillBelowTheSecondUnitsSkill()
    {
        var state = DeckPlaySequenceTests.TopCard(Create(), "P1-D0", "OGN·116/298");
        state = DeckPlaySequenceTests.TopCard(state, "P2-D0", "OGN·087/298");
        state = Put(Put(state, "CAPTAIN", "VEN·121", "P2", "BASE"),
            "FUTURE", DeckPlaySequenceTests.BrightFuture, "P1", "HAND");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("FUTURE", DeckPlaySequenceTests.BrightFuture, []));
        await game.Top();
        foreach (var id in new[] { "P1-D0", "P2-D0" })
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            await game.Act(choice.PlayerId, new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [id]));
        }
        await game.Act("P2", new PlayCardCommand("P2-D0", "OGN·087/298", []));
        await game.ColdCheckpoint();
        await game.Act("P1", new PlayCardCommand("P1-D0", "OGN·116/298", []));
        Assert.Empty(game.State.TriggerQueue);
        Assert.Equal(["P2-D0", "P1-D0", "CAPTAIN"], game.State.StackItems.Select(i => i.SourceObjectId));
        await game.Top();
        Assert.Equal(5, game.State.CardObjects["CAPTAIN"].Power);
        await game.Top();
        Assert.Equal(2, game.State.CardObjects["CAPTAIN"].Power);
        Assert.Empty(game.State.PlayerZones["P2"].Hand);
        await game.Top();
        Assert.Single(game.State.PlayerZones["P2"].Hand);
        await game.Replay();
    }

    [Fact]
    public async Task DiscardReplacementKeepsBothEnemyStunsAboveZedsClone()
    {
        var state = Put(Put(Put(Create(), "CAPTAIN", "VEN·121", "P1", "BASE"),
            "ZED", "VEN·023", "P1", "HAND"), "CHOMPERS", "OGN·006/298", "P1", "HAND");
        state = Put(state, "VEX", "UNL-150/219", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(TriggerPowerRecyclePaymentTests.Pool(state,
            new(4, 0, new Dictionary<string, int> { [RuneTrait.Red] = 2 })));
        await game.Act("P1", new PlayCardCommand("ZED", "VEN·023", [], OptionalCosts: ["DISCARD_HAND_CARD:CHOMPERS"]));
        var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", ["PAY_RED"]));
        await game.PlaceTokensInBase();
        await game.ColdCheckpoint();
        Assert.Equal("ZED", Assert.Single(game.State.StackItems).SourceObjectId);
        foreach (var player in new[] { "P1", "P2" })
        {
            var order = Assert.Single(game.PromptFor(player).Candidates!, c => c.Action == CommandTypes.OrderTriggers);
            var ids = System.Text.Json.JsonSerializer.SerializeToElement(order.Metadata).GetProperty("orderedTriggerIds");
            await game.Act(player, new OrderTriggersCommand(OrderedTriggerIds: ids.EnumerateArray().Select(id => id.GetString()!).ToArray()));
        }
        Assert.Equal(["ZED", "CAPTAIN", "CAPTAIN", "VEX", "VEX"], game.State.StackItems.Select(i => i.SourceObjectId));
        await game.Top();
        await game.Top();
        foreach (var id in new[] { "ZED", "CHOMPERS" })
            Assert.Contains("STUNNED", game.State.CardObjects[id].UntilEndOfTurnEffects);
        Assert.DoesNotContain(game.State.CardObjects.Values, card => card.TokenFactoryCardNo == "VEN·T05");
        await game.Top();
        await game.Top();
        await game.Top();
        await game.PlaceTokensInBase();
        Assert.Contains(game.State.CardObjects.Values, card => card.TokenFactoryCardNo == "VEN·T05");
        await game.Replay();
    }

    [Theory]
    [InlineData("RAD·057/167")]
    [InlineData("VEN·145")]
    [InlineData("RAD·069/167")]
    public async Task TheDragonCanDrawBeforeTheCardPlayObserverResolves(string observer)
    {
        const string dragon = "OGN·038/298";
        var state = Put(Create(), "DRAGON", dragon, "P1", "HAND");
        state = observer == "VEN·145"
            ? ZedLegendBanishTests.Legend(Put(state, "RUNE", "UNL-R02", "P1", "BASE"), observer)
            : Put(state, "OBSERVER", observer, "P1", "BASE");
        if (observer == "VEN·145")
            state = CommonTriggerTimingTests.Change(state, "RUNE", c => c with { IsExhausted = true });
        var game = new Driver(state);
        await game.PlayQuoted("P1", new("DRAGON", dragon, []));
        await game.ColdCheckpoint();
        var draw = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "DRAGON");
        var other = Assert.Single(game.State.TriggerQueue, t => t.SourceCardNo == observer);
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: [draw.TriggerId, other.TriggerId]));
        if (observer == "VEN·145")
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["RUNE"]));
        }
        if (observer != "RAD·069/167")
        {
            var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
            await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["PAY"]));
        }
        await game.Top();
        Assert.Single(game.State.PlayerZones["P1"].Hand);
        await game.Top();
        if (observer == "RAD·057/167")
            Assert.Equal(9, CurrentPowerTargetTests.Snapshot(game.State).GetProperty("players").GetProperty("P1")
                .GetProperty("objects").GetProperty("OBSERVER").GetProperty("effectivePower").GetInt32());
        else if (observer == "VEN·145") Assert.False(game.State.CardObjects["RUNE"].IsExhausted);
        else Assert.Equal(3, game.State.PlayerZones["P1"].Hand.Count);
        Assert.Empty(game.State.StackItems);
        await game.Replay();
    }

    [Theory]
    [InlineData("VEN·044")]
    [InlineData("OGN·027/298")]
    [InlineData("SFD·100/221")]
    public async Task CountAndPrintedPowerObserversJoinThePlayThatMetTheirCondition(string observer)
    {
        const string dragon = "OGN·038/298";
        var state = Put(Create(), "DRAGON", dragon, "P1", "HAND");
        state = Put(state, "OBSERVER", observer, "P1", "BATTLEFIELD", "BF");
        if (observer == "OGN·027/298") state = Put(state, "FIRST", "OGN·219/298", "P1", "HAND");
        var game = new Driver(state);
        if (observer == "OGN·027/298") await game.PlayQuoted("P1", new("FIRST", "OGN·219/298", []));
        await game.PlayQuoted("P1", new("DRAGON", dragon, []));
        var observed = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "OBSERVER");
        var own = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "DRAGON");
        await game.ColdCheckpoint();
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: [own.TriggerId, observed.TriggerId]));
        await game.Top();
        Assert.Equal("OBSERVER", Assert.Single(game.State.StackItems).SourceObjectId);
        await game.Top();
        await game.Replay();
    }

    [Fact]
    public async Task AStandbyPlayAndTheMonkObserveTheSameEntry()
    {
        const string teemo = "OGN·197/298";
        var state = Put(StandbySourceRulesTests.Position(teemo), "MONK", "OGN·167/298", "P1", "BASE");
        var game = new Driver(await StandbySourceRulesTests.ReadyShadow(teemo, state));
        var before = game.State.CardObjects["MONK"].Power;
        await game.Act("P1", new PlayCardCommand("SHADOW", teemo, []));
        var monk = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "MONK");
        var self = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "SHADOW");
        await game.ColdCheckpoint();
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: [self.TriggerId, monk.TriggerId]));
        await game.Top();
        Assert.Equal(4, game.State.CardObjects["SHADOW"].Power);
        Assert.Equal(before, game.State.CardObjects["MONK"].Power);
        await game.Top();
        Assert.Equal(before + 2, game.State.CardObjects["MONK"].Power);
        await game.Replay();
    }

    [Fact]
    public async Task FirstPermanentAtTheBattlefieldCanDrawBeforeInsight()
    {
        var state = Put(Create("RAD·165/167"), "ANCHOR", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        var game = new Driver(Put(state, "DRAKE", "VEN·048", "P1", "HAND"));
        await game.PlayQuoted("P1", new("DRAKE", "VEN·048", [], Destination: "BATTLEFIELD:BF"));
        var field = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "BF");
        var draw = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "DRAKE");
        await game.ColdCheckpoint();
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: [draw.TriggerId, field.TriggerId]));
        await game.Top();
        Assert.Equal(["P1-D0"], game.State.PlayerZones["P1"].Hand);
        await game.Top();
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(["P1-D1"], choice.LegalObjectIds);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, "INSIGHT", []));
        await game.Replay();
    }

    [Fact]
    public async Task AnExhaustedShrineDoesNotAskToOrderAnUnpayableTrigger()
    {
        var state = Put(Put(Create(), "SHRINE", "RAD·089/167", "P1", "BASE"), "DRAKE", "VEN·048", "P1", "HAND");
        var game = new Driver(CommonTriggerTimingTests.Change(state, "SHRINE", c => c with { IsExhausted = true }));
        await game.PlayQuoted("P1", new("DRAKE", "VEN·048", []));
        Assert.Empty(game.State.TriggerQueue);
        Assert.Equal("DRAKE", Assert.Single(game.State.StackItems).SourceObjectId);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Single(game.State.PlayerZones["P1"].Hand);
        await game.Replay();
    }
}
