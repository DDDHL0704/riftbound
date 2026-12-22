using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

// CN 439.1.a: effects that refer to a replaced battlefield treat the Brush as the
// same object. A skill the printed battlefield already triggered therefore still
// resolves after Ivern replaces it, and the position can be saved and restored.
public sealed class ReplacedBattlefieldSkillTests
{
    private const string Ivern = "UNL-195/219", Brush = "UNL·T03";

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task TheFirelightHideoutStillGivesTheNextUnitHaste(bool replaceFirst)
    {
        var game = new Driver(Conquest("RAD·162/167"));
        await Conquer(game); await Order(game, replaceFirst);
        await game.Top(); await game.Top();
        Assert.Equal(Brush, game.State.CardObjects["BF"].CardNo);
        await game.Act("P1", new PlayCardCommand("FIRST", "OGN·096/298", [], OptionalCosts: [HasteOptionalCostNames.HasteReady]));
        Assert.False(game.State.CardObjects["FIRST"].IsExhausted);
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, e => e.StartsWith("NEXT_UNIT_PLAY_GRANT:"));
        await game.Replay();
    }

    [Fact]
    public async Task TheCandlelitSanctumStillLooksAtTheTopTwoCards()
    {
        var game = new Driver(Conquest("OGN·291/298"));
        await Conquer(game); await Order(game);
        await game.Top(); Assert.Equal(Brush, game.State.CardObjects["BF"].CardNo);
        await game.Top();
        Assert.Equal(["DRAW1", "DRAW2"], game.State.PendingCardChoice!.LegalObjectIds);
        await Choose(game, "DRAW1");
        Assert.Equal(["DRAW2", "DRAW3", "DRAW1"], game.State.PlayerZones["P1"].MainDeck);
        await game.Replay();
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task TheReckonersArenaStillActivatesTheConquestSkillsHere(bool pay)
    {
        var state = RadGearTestPosition.Put(Hold("OGN·286/298"), "VAYNE", "OGN·035/298", "P1", "BATTLEFIELD", "F");
        var game = new Driver(RadGearTestPosition.Put(state, "PAYRUNE", "VEN·R01", "P1", "BASE"));
        await game.Act("P1", new PassPriorityCommand()); await Order(game);
        await game.Top(); Assert.Equal(Brush, game.State.CardObjects["F"].CardNo);
        await game.Top();
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        if (pay) await game.TapRunes("P1", ["PAYRUNE"]);
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, [pay ? "SPEND_MANA:1" : "DECLINE"]));
        if (pay) await game.Top();
        Assert.Equal(pay, game.State.PlayerZones["P1"].Hand.Contains("VAYNE"));
        Assert.Equal(MatchPhases.Main, game.State.Phase);
        await game.Replay();
    }

    [Fact]
    public async Task TheShadowTempleStillBurnsThree()
    {
        var game = new Driver(Hold("VEN·165"));
        await game.Act("P1", new PassPriorityCommand()); await Order(game);
        await game.Top(); Assert.Equal(Brush, game.State.CardObjects["F"].CardNo);
        Assert.Empty(game.State.PlayerZones["P1"].Graveyard);
        await game.Top();
        Assert.Equal(["D0", "D1", "D2"], game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(MatchPhases.Main, game.State.Phase);
        await game.Replay();
    }

    [Fact]
    public async Task TheCosmicVistaStillGivesItsPoint()
    {
        var state = Hold("RAD·160/167"); var runes = state.PlayerZones["P1"].RuneDeck;
        var game = new Driver(state with {
            PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) { ["P1"] = state.PlayerZones["P1"] with { RuneDeck = [] } },
            CardObjects = state.CardObjects.Where(p => !runes.Contains(p.Key)).ToDictionary(),
            ObjectLocations = state.ObjectLocations.Where(p => !runes.Contains(p.Key)).ToDictionary() });
        await game.Act("P1", new PassPriorityCommand()); await Order(game);
        await game.Top(); Assert.Equal(Brush, game.State.CardObjects["F"].CardNo);
        Assert.Equal(1, game.State.PlayerScores["P1"]);
        await game.Top();
        Assert.Equal(2, game.State.PlayerScores["P1"]);
        Assert.Equal(MatchPhases.Main, game.State.Phase);
        await game.Replay();
    }

    // The swap itself makes the unit mighty: the brush strengthens a poro, the barracks everyone there. Fiora's skill
    // remembers the board before the swap and the one after it.
    [Theory]
    [InlineData("OGN·296/298", "VEN·029", false)]
    [InlineData("OGN·294/298", "OGN·219/298", true)]
    public async Task AUnitTheSwapMakesMightyIsReadied(string field, string unit, bool back)
    {
        var state = back ? Overgrown(OfficialBattlefieldReplacementTests.WithoutLegend(Conquest(field)), "BF") : Conquest(field);
        state = RadGearTestPosition.Put(RadGearTestPosition.Put(state, "UNIT", unit, "P1", "BASE"), "FIORA", "SFD·180/221", "P1", "BASE");
        var game = new Driver(state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) {
            ["P1"] = new(0, 1, powerByTrait: new Dictionary<string, int> { [RuneTrait.Yellow] = 1 }) } });
        await Conquer(game); await Choose(game, back ? "BF" : "LEGEND"); await game.Top();
        Assert.Equal(back ? field : Brush, game.State.CardObjects["BF"].CardNo);
        Assert.True(game.State.CardObjects["UNIT"].IsExhausted);
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["SPEND_POWER:yellow:1"]));
        await game.Top();
        Assert.False(game.State.CardObjects["UNIT"].IsExhausted);
        await game.Replay();
    }

    // The brush already stands on the battlefield and the card it replaced lies in exile.
    private static MatchState Overgrown(MatchState state, string field)
    {
        var card = state.CardObjects[field]; var id = field + "-REPLACED-TOKEN-001";
        Assert.True(P6TokenFactoryCatalog.TryGetByCardNo(Brush, out var brush));
        return state with {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                [field] = brush.CreateObject(field, "P1", "P1") with { ControllerId = card.ControllerId, ReplacedBattlefieldCard = new(id, 0) },
                [id] = card with { ObjectId = id, ControllerId = card.OwnerId, ReplacedAtBattlefieldId = field } },
            PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
                ["P2"] = state.PlayerZones["P2"] with { Banished = [id] } },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(state.ObjectLocations) { [id] = new("P2", "BANISHED") } };
    }

    private static MatchState Conquest(string no)
    {
        var state = OfficialHoldSequenceTests.AddLegend(ConquestLifecycleRegressionTests.State(no, 0), Ivern) with {
            RunePools = new Dictionary<string, RunePool> { ["P1"] = new(30, 30), ["P2"] = new(30, 30) } };
        state = RadGearTestPosition.Put(state, "UNIT", "OGN·219/298", "P1", "BASE");
        return RadGearTestPosition.Put(state, "FIRST", "OGN·096/298", "P1", "HAND");
    }

    private static MatchState Hold(string no)
        => OfficialHoldSequenceTests.AddLegend(OfficialHoldSequenceTests.State(no), Ivern);

    private static async Task Conquer(Driver game)
    {
        await game.Act("P1", new MoveUnitCommand("UNIT", "BASE", "BATTLEFIELD:BF", []));
        while (game.State.FocusPlayerId is { } focus) await game.Act(focus, new PassFocusCommand());
    }

    // The submitted order is the resolution order. Ivern's cost is confirmed before either skill resolves.
    private static async Task Order(Driver game, bool replaceFirst = true)
    {
        Assert.Equal(2, game.State.TriggerQueue.Count);
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: game.State.TriggerQueue
            .OrderBy(t => t.EffectKind == "HOLD_IVERN" == replaceFirst ? 0 : 1).Select(t => t.TriggerId).ToArray()));
        await Choose(game, "LEGEND");
    }

    private static async Task Choose(Driver game, params string[] ids)
    {
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ids));
    }
}
