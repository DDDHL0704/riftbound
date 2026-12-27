using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

// CN 144.2, 383.3.d: units of one standard move pay their exhaustion together and before they move. A skill earned by that
// payment waits below the attack skills, and the player still puts the attack skills in the order they like.
public sealed class GroupMovementExhaustionOrderTests
{
    private const string Healer = "RAD·065/167";
    private const string Starfire = "RAD·138/167";
    private const string Leona = "OGN·238/298";

    // UNIT, GUARD and ALLY stand active in P1's base; ENEMY alone holds OTHER.
    private static MatchState Position(string unit, string ally = "OGN·219/298")
    {
        var state = LocalDestructionRecallTests.At(VenUnitEntryBasicTests.Position(unit), "UNIT", "P1", "BASE");
        state = state with { PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
            ["P1"] = state.PlayerZones["P1"] with { Hand = [] } } };
        state = LastBreathDrawBoundaryTests.Add(state, "GUARD", Leona, "P1", "BASE");
        if (ally != "OGN·219/298")
            state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["ALLY"] = OfficialGarenConquestBattlefieldCountTests.Printed("ALLY", ally, "P1") } };
        return LocalDestructionRecallTests.At(state, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
    }

    private static MoveUnitCommand Attack(params string[] units)
        => new(units[0], "BASE", "BATTLEFIELD:OTHER", SourceObjectIds: units);

    private static string Timing(TriggerQueueItemState trigger)
        => trigger.TriggeredByEventKind == CoreRuleEngine.StandardMovementExhaustionCostEvent ? "PAYMENT" : "ATTACK";

    // The attack skills in the order given or the other way round, above the skill the payment earned.
    private static async Task Order(Driver game, bool reversed)
    {
        var offered = CoreRuleEngine.TriggerResolutionOrderIds(game.State);
        var timing = game.State.TriggerQueue.ToDictionary(trigger => trigger.TriggerId, Timing);
        var skill = game.State.TriggerQueue.ToDictionary(trigger => trigger.TriggerId, trigger => (trigger.SourceObjectId, trigger.EffectKind));
        Assert.Equal(["ATTACK", "ATTACK", "PAYMENT"], offered.Select(id => timing[id]));
        string[] order = reversed ? [offered[1], offered[0], offered[2]] : offered.ToArray();
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: order));
        Assert.Empty(game.State.TriggerQueue);
        Assert.Equal(order.Reverse().Select(id => skill[id]), game.State.StackItems.Select(item => (item.SourceObjectId, item.EffectKind)));
    }

    // Accept what is optional, take the only target there is, and let both players pass until the chain is empty.
    private static async Task ResolveAll(Driver game)
    {
        for (var step = 0; step < 20 && (game.State.PendingCardChoice is not null || game.State.StackItems.Count > 0); step++)
        {
            if (game.State.PendingCardChoice is { } choice)
                await game.Act(choice.PlayerId, new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow,
                    choice.LegalObjectIds.Take(Math.Max(1, choice.RequiredCount)).ToArray()));
            else await game.Top();
        }
        Assert.Empty(game.State.StackItems);
    }

    [Theory]
    [InlineData(Healer, false)]
    [InlineData(Healer, true)]
    [InlineData("RAD·065a/167", true)]
    public async Task ThreeAttackersMayOrderTheirAttackSkillsAndStillDraw(string singer, bool reversed)
    {
        var game = new Driver(Position(singer));
        await game.Act("P1", Attack("UNIT", "GUARD", "ALLY"));
        await Order(game, reversed);
        await ResolveAll(game);
        Assert.Contains("P1-DRAW-1", game.State.PlayerZones["P1"].Hand);
        Assert.Equal(-2, game.State.CardObjects["ENEMY"].UntilEndOfTurnPowerModifier);
        Assert.Contains("STUNNED", game.State.CardObjects["ENEMY"].UntilEndOfTurnEffects);
        await game.Replay();
    }

    [Fact]
    public async Task ASingerWatchingFromTheBaseDrawsForTheThreeAttackers()
    {
        var state = LastBreathDrawBoundaryTests.Add(Position(Leona), "SINGER", Healer, "P1", "BASE");
        var game = new Driver(state);
        await game.Act("P1", Attack("UNIT", "GUARD", "ALLY"));
        await Order(game, reversed: true);
        await ResolveAll(game);
        Assert.Equal("BASE", game.State.ObjectLocations["SINGER"].Zone);
        Assert.False(game.State.CardObjects["SINGER"].IsExhausted);
        Assert.Contains("P1-DRAW-1", game.State.PlayerZones["P1"].Hand);
        await game.Replay();
    }

    // “当你打出我时，或当我变为休眠状态时” is one more way to earn a skill by paying the move.
    [Fact]
    public async Task ASingerExhaustedByTheMoveStillCreatesHerMinion()
    {
        var game = new Driver(Position(Starfire, Leona));
        await game.Act("P1", Attack("UNIT", "GUARD", "ALLY"));
        await Order(game, reversed: true);
        await ResolveAll(game);
        var minion = Assert.Single(game.State.CardObjects.Values, card => card.TokenFactoryCardNo == "OGN·271/298");
        Assert.Contains(minion.ObjectId, game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    [Fact]
    public async Task TwoAttackersEarnNoDrawAndOrderTheirAttackSkillsAsBefore()
    {
        var game = new Driver(Position(Healer));
        await game.Act("P1", Attack("UNIT", "GUARD"));
        var offered = CoreRuleEngine.TriggerResolutionOrderIds(game.State);
        Assert.Equal(2, offered.Count);
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: offered.Reverse().ToArray()));
        await ResolveAll(game);
        Assert.Empty(game.State.PlayerZones["P1"].Hand);
        await game.Replay();
    }

    [Theory]
    [InlineData("TOO_FEW")]
    [InlineData("SAME_UNIT")]
    [InlineData("OLDER_UNIT")]
    public async Task ASavedDrawMustStillNameThreeUnitsThatWereThere(string change)
    {
        var game = new Driver(Position(Healer));
        await game.Act("P1", Attack("UNIT", "GUARD", "ALLY"));
        Assert.Empty(MatchRecoveryValidator.ValidateComponentStateAndViews(game.State));
        var changed = game.State with { TriggerQueue = game.State.TriggerQueue.Select(trigger => trigger.UnitEvent?.ExhaustedUnits is not { } units
            ? trigger : trigger with { UnitEvent = trigger.UnitEvent with { ExhaustedUnits = change switch {
                "TOO_FEW" => [units[0], units[1]],
                "SAME_UNIT" => [units[0], units[1], units[1]],
                _ => [units[0], units[1], units[2] with { Binding = units[2].Binding with { Generation = units[2].Binding.Generation + 9 } }] } } })
            .ToArray() };
        Assert.NotEmpty(MatchRecoveryValidator.ValidateComponentStateAndViews(changed));
    }

    // A card that listens for exhaustion in a new way has to be added to the list, or its skill cannot be ordered or restored.
    [Fact]
    public async Task EveryPrintedExhaustionTimingIsKnownToTheQueue()
    {
        var printed = (await OfficialCardCatalog.LoadRuntimeAsync()).Cards.SelectMany(card => CoreRuleEngine.UnitEventSpecs(card.CardNo))
            .Select(spec => spec.Timing).Where(timing => timing.Contains("EXHAUST")).Distinct();
        Assert.Equal(TriggerQueueRecoveryRules.ExhaustionTimings.Order(), printed.Order());
    }
}
