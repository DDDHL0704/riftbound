using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class UnitPlayOrderTests
{
    [Fact]
    public async Task DiscardReplacementEntersBeforeZedAndOnlyZedsTriggersCanTradePlaces()
    {
        var state = Put(Put(Put(Create(), "CAPTAIN", "VEN·121", "P1", "BASE"),
            "ZED", "VEN·023", "P1", "HAND"), "CHOMPERS", "OGN·006/298", "P1", "HAND");
        var game = new Driver(TriggerPowerRecyclePaymentTests.Pool(state,
            new(4, 0, new Dictionary<string, int> { [RuneTrait.Red] = 2 })));
        await PlayZedDiscardingChompers(game);
        var queue = game.State.TriggerQueue;
        var first = Assert.Single(queue, t => t.UnitEvent?.Other?.Binding.ObjectId == "CHOMPERS");
        var second = Assert.Single(queue, t => t.UnitEvent?.Other?.Binding.ObjectId == "ZED");
        var clone = Assert.Single(queue, t => t.SourceObjectId == "ZED");
        var groups = CoreRuleEngine.TriggerOrderGroups(game.State);
        Assert.Equal(2, groups.Length);
        Assert.Equal(first.TriggerId, Assert.Single(groups[1]));
        await Reject(game.State, "P1", new OrderTriggersCommand(OrderedTriggerIds:
            [first.TriggerId, clone.TriggerId, second.TriggerId]));
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds:
            [second.TriggerId, clone.TriggerId, first.TriggerId]));
        Assert.Equal("CHOMPERS", game.State.StackItems[0].UnitEvent!.Other!.Binding.ObjectId);
        await game.Top();
        Assert.Equal(5, game.State.CardObjects["CAPTAIN"].Power);
        await game.Top();
        await game.PlaceTokensInBase();
        Assert.Contains(game.State.CardObjects.Values, card => card.TokenFactoryCardNo == "VEN·T05");
        await game.Top();
        await game.Top();
        Assert.Equal(9, game.State.CardObjects["CAPTAIN"].Power);
        await game.Replay();
    }

    private static async Task PlayZedDiscardingChompers(Driver game)
    {
        await game.Act("P1", new PlayCardCommand("ZED", "VEN·023", [], OptionalCosts: ["DISCARD_HAND_CARD:CHOMPERS"]));
        var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", ["PAY_RED"]));
        await game.PlaceTokensInBase();
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task ZedEntersAboveTheSecondCardTriggerEvenWithoutAnObserverOfHisOwn()
    {
        var state = Put(Put(Put(Create(), "DARIUS", "OGN·027/298", "P1", "HAND"),
            "ZED", "VEN·023", "P1", "HAND"), "CHOMPERS", "OGN·006/298", "P1", "HAND");
        var game = new Driver(TriggerPowerRecyclePaymentTests.Pool(state,
            new(15, 0, new Dictionary<string, int> { [RuneTrait.Red] = 4 })));
        await game.PlayQuoted("P1", new("DARIUS", "OGN·027/298", []));
        await PlayZedDiscardingChompers(game);
        Assert.Empty(game.State.TriggerQueue);
        Assert.Equal(["DARIUS", "ZED"], game.State.StackItems.Select(i => i.SourceObjectId));
        await game.Top();
        await game.PlaceTokensInBase();
        Assert.Contains(game.State.CardObjects.Values, card => card.TokenFactoryCardNo == "VEN·T05");
        Assert.True(game.State.CardObjects["DARIUS"].IsExhausted);
        await game.Top();
        Assert.False(game.State.CardObjects["DARIUS"].IsExhausted);
        await game.Replay();
    }

    [Fact]
    public async Task ASecondDrawMixedWithTwoDiscardPlaysLeavesTheWholeBatchToThePlayer()
    {
        var state = Put(Put(Create(), "GEM", "UNL-074/219", "P1", "BASE"), "GUIDE", "RAD·057/167", "P1", "BASE");
        state = Put(Put(state, "FIRST", "SFD·222/221", "P1", "HAND"), "BULLY", "OGN·020/298", "P1", "HAND");
        foreach (var id in new[] { "A", "B" }) state = Put(state, id, "OGN·006/298", "P1", "HAND");
        var game = new Driver(TriggerPowerRecyclePaymentTests.Pool(state,
            new(20, 0, new Dictionary<string, int> { [RuneTrait.Red] = 6 })));

        async Task DeclineGuide()
        {
            var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
            await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["DECLINE"]));
        }

        await game.PlayQuoted("P1", new("FIRST", "SFD·222/221", []));
        await DeclineGuide();
        await game.PlayQuoted("P1", new("BULLY", "OGN·020/298", []));
        var bully = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "BULLY");
        var guide = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "GUIDE");
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: [bully.TriggerId, guide.TriggerId]));
        await DeclineGuide();
        await game.Top();
        await PlayDiscardEffectTests.ChooseDiscards(game);
        foreach (var answer in new[] { "A", "PAY_RED", "PAY_RED" })
        {
            var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
            await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", [answer]));
            await game.PlaceTokensInBase();
        }

        await game.ColdCheckpoint();
        var gem = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "GEM");
        var guides = game.State.TriggerQueue.Where(t => t.SourceObjectId == "GUIDE").ToArray();
        Assert.Equal(2, guides.Length);
        Assert.Equal(3, Assert.Single(CoreRuleEngine.TriggerOrderGroups(game.State)).Length);
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: [guides[1].TriggerId, guides[0].TriggerId, gem.TriggerId]));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ALLY"]));
        await DeclineGuide();
        await DeclineGuide();
        var power = game.State.CardObjects["ALLY"].Power;
        await game.Top();
        Assert.Equal(power + 2, game.State.CardObjects["ALLY"].Power);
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
        Assert.Equal("DRAGON", observed.ObservedPermanent!.ObjectId);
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
