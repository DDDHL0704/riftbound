using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class RadCaptainOptionalChoiceAuditTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CaptainDrawsBeforeRecyclingAndOnlyTheSimultaneousBoonsCanSwap(bool twoBoons)
    {
        var state = RadGearTestPosition.Put(RadGearTestPosition.Create(), "DRAW", "UNL-061/219", "P1", "HAND");
        state = RadGearTestPosition.Put(state, "CAPTAIN", "RAD·129/167", "P1", "HAND");
        state = RadGearTestPosition.Put(state, "GEM", "UNL-074/219", "P1", "BASE");
        state = RecycledCardBoonTests.AddKarma(state, "OGN·235/298");
        if (twoBoons) state = RecycledCardBoonTests.AddKarma(state, "OGN·235/298", id: "OTHER-KARMA");
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["P1-D1"] = OfficialGarenConquestBattlefieldCountTests.Printed("P1-D1", "SFD·022/221", "P1") } };
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("DRAW", "UNL-061/219", []));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("CAPTAIN", "RAD·129/167", []));
        await game.Top();
        var look = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(4, look.ContextObjectIds.Count);
        await game.Act("P1", new ChooseCardsCommand(look.ChoiceId, look.ChoiceWindow, ["P1-D1"]));
        Assert.Contains("P1-D1", game.State.PlayerZones["P1"].Hand);
        if (twoBoons)
        {
            await game.ColdCheckpoint();
            string Id(string source) => game.State.TriggerQueue.Single(t => t.SourceObjectId == source).TriggerId;
            var before = MatchStateHasher.Hash(game.State);
            var rejected = await game.TryAct("P1", new OrderTriggersCommand(OrderedTriggerIds:
                [Id("GEM"), Id("KARMA"), Id("OTHER-KARMA")]));
            Assert.False(rejected.Accepted);
            Assert.Equal(before, MatchStateHasher.Hash(game.State));
            await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds:
                [Id("KARMA"), Id("OTHER-KARMA"), Id("GEM")]));
        }
        Assert.Empty(game.State.TriggerQueue);
        string[] sources = twoBoons ? ["GEM", "OTHER-KARMA", "KARMA"] : ["GEM", "KARMA"];
        Assert.Equal(sources, game.State.StackItems.Select(item => item.SourceObjectId));
        foreach (var source in sources)
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Equal(source, choice.SourceObjectId);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow,
                [source == "OTHER-KARMA" ? "CAPTAIN" : "ALLY"]));
        }
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal(1, game.State.CardObjects["ALLY"].BoonCount);
        Assert.Equal("GEM", game.State.StackItems[0].SourceObjectId);
        if (twoBoons) await game.Top();
        await game.Top();
        Assert.Empty(game.State.StackItems);
        await game.Replay();
    }

    [Fact]
    public async Task CaptainMayDeclineAnEligibleEquipmentAndRecycleEveryLookedCard()
    {
        var initial = VenUnitEntryBasicTests.Position("RAD·129/167");
        var first = initial.PlayerZones["P1"].MainDeck[0];
        initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            [first] = OfficialGarenConquestBattlefieldCountTests.Printed(first, "SFD·022/221", "P1") } };
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("UNIT", "RAD·129/167", []));
        await game.Top();
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(0, choice.RequiredCount);
        Assert.Contains(first, choice.LegalObjectIds);
        var looked = choice.ContextObjectIds.Order(StringComparer.Ordinal).ToArray();
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, []));
        Assert.Null(game.State.PendingCardChoice);
        Assert.Empty(game.State.PlayerZones["P1"].Hand);
        Assert.Equal(looked, game.State.PlayerZones["P1"].MainDeck.Order(StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "CARD_DRAWN");
        await game.Replay();
    }
}
