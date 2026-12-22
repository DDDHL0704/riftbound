using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class AlbusFerrosBoonRuneTests
{
    private const string Albus = "OGN·230/298";

    [Theory]
    [InlineData(1, 3, "BASE")]
    [InlineData(2, 3, "BATTLEFIELD:BF")]
    [InlineData(2, 1, "BASE")]
    [InlineData(2, 0, "BASE")]
    public async Task BoonsAreChosenAndConsumedWhileTheConfirmedSkillResolves(int count, int runes, string destination)
    {
        var game = await Open(Position(runes), destination);
        await Confirm(game);
        // Both players respond while every boon is still on its unit.
        var item = Assert.Single(game.State.StackItems);
        Assert.Empty(item.TargetObjectIds);
        Assert.Equal(new ObjectBinding("UNIT", game.State.CardObjects["UNIT"].ObjectGeneration), item.TriggerCost!.Source);
        Assert.NotNull(game.State.PriorityPlayerId);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind is "BOON_CONSUMED" or "RUNES_CALLED");

        await game.Top();
        Assert.Equal(new[] { "ALLY", "SECOND", "DONE" }, Options(game));
        await game.ColdCheckpoint();
        var selected = count == 1 ? new[] { "ALLY" } : new[] { "SECOND", "ALLY" };
        foreach (var id in selected) await Pick(game, id);
        if (count == 1)
        {
            Assert.Equal(new[] { "SECOND", "DONE" }, Options(game));
            await Pick(game, "DONE");
        }
        Assert.Empty(game.State.StackItems); Assert.Null(game.State.PendingRuleChoice);
        Assert.All(selected, id => {
            Assert.DoesNotContain(CardObjectTags.Boon, game.State.CardObjects[id].Tags);
            Assert.Equal(4, game.State.CardObjects[id].Power);
        });
        Assert.Equal(count == 1, game.State.CardObjects["SECOND"].Tags.Contains(CardObjectTags.Boon));
        var called = Math.Min(count, runes);
        Assert.Equal(runes - called, game.State.PlayerZones["P1"].RuneDeck.Count);
        for (var i = 1; i <= called; i++)
        {
            Assert.Contains("RUNE-" + i, game.State.PlayerZones["P1"].Base);
            Assert.True(game.State.CardObjects["RUNE-" + i].IsExhausted);
        }
        Assert.Equal(count, game.Events().Count(e => e.Event.Kind == "BOON_CONSUMED"));
        var ev = Assert.Single(game.Events(), e => e.Event.Kind == "RUNES_CALLED");
        Assert.Equal(called, Convert.ToInt32(ev.Event.Payload["count"]));
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmingWithoutConsumingAnyBoonCallsNoRune(bool boons)
    {
        var game = await Open(Position(boons: boons));
        await Confirm(game); await game.Top();
        if (boons) await Pick(game, "DONE");
        AssertNothingConsumed(game); await game.Replay();
    }

    [Fact]
    public async Task DecliningTheSkillLeavesTheBoonsAlone()
    {
        var game = await Open(Position());
        await Confirm(game, use: false);
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["ALLY"].Tags);
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["SECOND"].Tags);
        AssertNothingConsumed(game); await game.Replay();
    }

    [Fact]
    public async Task OnlyTheControllerPicksAndOnlyFromTheirOwnUnitsWithABoon()
    {
        var game = await Open(Boon(Boon(Position(), "ENEMY"), "GEAR"));
        await Confirm(game); await game.Top();
        Assert.Equal(new[] { "ALLY", "SECOND", "DONE" }, Options(game));
        var request = game.State.PendingRuleChoice!.Request;
        foreach (var id in new[] { "ENEMY", "GEAR", "UNIT" })
            await Reject(game.State, "P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", [id]));
        await Reject(game.State, "P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", ["ALLY", "SECOND"]));
        await Reject(game.State, "P2", new PayCostCommand(request.Id, "RULE_REPLACEMENT", ["ALLY"]));
        await Pick(game, "ALLY"); await Pick(game, "SECOND");
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "BOON_CONSUMED"));
        await game.Replay();
    }

    [Theory]
    [InlineData("UNIT", 2)]
    [InlineData("ALLY", 1)]
    public async Task ReturningAUnitInResponseOnlyTakesAwayItsOwnBoon(string returned, int left)
    {
        var initial = AttackDamageDistributionTests.Spell(Position(runes: 4), "RETURN", "OGN·104/298", "P1");
        var game = await Open(initial);
        await Confirm(game);
        if (game.State.PriorityPlayerId != "P1") await game.Act("P2", new PassPriorityCommand());
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", [returned]));
        await game.Top();
        Assert.Contains(returned, game.State.PlayerZones["P1"].Hand);
        Assert.Equal(3, game.State.PlayerZones["P1"].RuneDeck.Count);
        await game.Top();
        Assert.Equal(left == 2 ? ["ALLY", "SECOND", "DONE"] : new[] { "SECOND", "DONE" }, Options(game));
        foreach (var id in new[] { "SECOND", "ALLY" }.Take(left)) await Pick(game, id);
        Assert.Equal(3 - left, game.State.PlayerZones["P1"].RuneDeck.Count);
        Assert.Equal(left, game.Events().Count(e => e.Event.Kind == "BOON_CONSUMED"));
        await game.Replay();
    }

    [Fact]
    public async Task AUnitThatDiesWithoutItsBoonStillCallsARune()
    {
        var initial = Position();
        initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["ALLY"] = initial.CardObjects["ALLY"] with { Damage = 4 } } };
        var game = await Open(initial);
        await Confirm(game); await game.Top();
        await Pick(game, "ALLY"); await Pick(game, "SECOND");
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Graveyard);
        Assert.Single(game.State.PlayerZones["P1"].RuneDeck);
        await game.Replay();
    }

    [Fact]
    public async Task ALastBreathCausedByAConsumedBoonWaitsUntilTheRunesAreCalled()
    {
        var initial = Position();
        initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["SECOND"] = OfficialGarenConquestBattlefieldCountTests.Printed("SECOND", "OGN·096/298", "P1") with { Damage = 1 } } };
        initial = Boon(initial, "SECOND");
        var game = await Open(initial);
        var deck = game.State.PlayerZones["P1"].MainDeck.Count;
        await Confirm(game); await game.Top();
        await Pick(game, "SECOND"); await Pick(game, "ALLY");
        Assert.Contains("SECOND", game.State.PlayerZones["P1"].Graveyard);
        Assert.Single(game.State.PlayerZones["P1"].RuneDeck);
        Assert.Equal("SECOND", Assert.Single(game.State.StackItems).SourceObjectId);
        Assert.Equal(deck, game.State.PlayerZones["P1"].MainDeck.Count);
        await game.Top();
        Assert.Equal(deck - 1, game.State.PlayerZones["P1"].MainDeck.Count);
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "BOON_CONSUMED"));
        await game.Replay();
    }

    private static MatchState Position(int runes = 3, bool boons = true)
    {
        var state = RadUnitEffectTestFixture.Place(VenUnitEntryBasicTests.Position(Albus), "ALLY", "P1", "BATTLEFIELD", "BF");
        state = HandDiscardObserverTests.Put(state, "SECOND", "OGN·219/298", "P1", "BASE");
        if (boons) state = Boon(Boon(state, "ALLY"), "SECOND");
        var cards = state.CardObjects.ToDictionary(); var locations = state.ObjectLocations.ToDictionary();
        var deck = Enumerable.Range(1, runes).Select(i => "RUNE-" + i).ToArray();
        foreach (var id in deck)
        {
            cards[id] = new(id, cardNo: "UNL-R01", ownerId: "P1", controllerId: "P1",
                tags: [CardObjectTags.RuneCard, "COLOR:red"]);
            locations[id] = new("P1", "RUNE_DECK");
        }
        return state with { CardObjects = cards, ObjectLocations = locations,
            PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
                ["P1"] = state.PlayerZones["P1"] with { RuneDeck = deck } } };
    }
    private static MatchState Boon(MatchState state, string id) => state with {
        CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            [id] = state.CardObjects[id] with { Power = state.CardObjects[id].Power + 1,
                Tags = [..state.CardObjects[id].Tags, CardObjectTags.Boon] } } };
    private static async Task<Driver> Open(MatchState initial, string destination = "BASE")
    {
        var game = new Driver(initial);
        await game.Act("P1", new PlayCardCommand("UNIT", Albus, [], Destination: destination));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("TRIGGER_OPTIONAL_CONFIRMATION", choice.ChoiceWindow);
        Assert.Equal(0, choice.RequiredCount); Assert.Equal(1, choice.MaxCount);
        Assert.Equal(new[] { "UNIT" }, choice.LegalObjectIds);
        Assert.Null(game.State.PriorityPlayerId);
        return game;
    }
    private static async Task Confirm(Driver game, bool use = true)
    {
        var choice = game.State.PendingCardChoice!;
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, use ? ["UNIT"] : []));
    }
    private static string[] Options(Driver game)
    {
        var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        Assert.Equal("CONSUME_ANY_NUMBER_OF_BOONS", request.Kind); Assert.Equal("P1", request.PlayerId);
        return request.Options.Select(option => option.Id).ToArray();
    }
    private static async Task Pick(Driver game, string option)
    {
        Assert.Contains(option, Options(game));
        await game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", [option]));
    }
    private static void AssertNothingConsumed(Driver game)
    {
        Assert.Empty(game.State.StackItems); Assert.Null(game.State.PendingRuleChoice);
        Assert.Equal(3, game.State.PlayerZones["P1"].RuneDeck.Count);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind is "BOON_CONSUMED" or "RUNES_CALLED");
    }
    private static async Task Reject(MatchState state, string player, GameCommand command)
    {
        var hash = MatchStateHasher.Hash(state);
        var result = await new CoreRuleEngine().ResolveAsync(state, new("albus-invalid", player, command.CmdType), command, default);
        Assert.False(result.Accepted); Assert.Empty(result.Events); Assert.Equal(hash, MatchStateHasher.Hash(result.State));
    }
}
