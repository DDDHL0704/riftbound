using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class PlayCostObservationTests
{
    [Fact]
    public async Task BoonConsumedForKrakenHunterResolvesAfterCithriasEntryTrigger()
    {
        var state = Put(Create(), "DRAGON", "SFD·101/221", "P1", "BASE");
        state = Put(state, "CITHRIA", "OGN·139/298", "P1", "BASE");
        Assert.True(BoonRules.TryGrant(state.CardObjects["ALLY"], state.PlayerZones, state.CardObjects, out var granted));
        state = CommonTriggerTimingTests.Change(state, "ALLY", _ => granted);
        var game = new Driver(Put(state, "HUNTER", "OGN·150/298", "P1", "HAND"));
        Assert.True(CardBehaviorRegistry.TryGetByCardNo("OGN·150/298", out var hunter));
        var boon = Assert.Single(CoreRuleEngine.BoonPlayCostChoices(game.State, "P1", hunter));
        await game.Act("P1", new PlayCardCommand("HUNTER", "OGN·150/298", [], OptionalCosts: [boon.Id]));
        await game.ColdCheckpoint();
        Assert.Equal(0, BoonRules.Count(game.State.CardObjects["ALLY"]));
        Assert.False(ResolutionResult.HasOpenOrderTriggersWindow(game.State));
        Assert.Equal(["DRAGON", "CITHRIA"], game.State.StackItems.Select(i => i.SourceObjectId));
        await game.Top();
        Assert.Equal(1, BoonRules.Count(game.State.CardObjects["CITHRIA"]));
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "EQUIPMENT_TOKEN_CREATED");
        await game.Top();
        Assert.Single(game.Events(), e => e.Event.Kind == "EQUIPMENT_TOKEN_CREATED");
        await game.ColdCheckpoint();
    }

    private static async Task<Driver> DeclineRecallAfterUsingLux(MatchState state)
    {
        state = Put(state, "RIVEN", "RAD·114/167", "P1", "BASE");
        state = CommonTriggerTimingTests.Change(state, "RIVEN", c => c with { Damage = 3, DamageMarkedByPlayerIds = ["P2"] });
        state = Put(state, "LUX", P4ActivatedAbilityCatalog.LuxCardNo, "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "TAKE", "OGN·203/298", "P1", "HAND");
        state = Put(state, "WEAPON", "OGN·023/298", "P1", "BASE");
        state = Put(state, "DISCARD", "OGN·048/298", "P1", "HAND");
        var game = new Driver(Put(state, "SWIMMER", "RAD·014/167", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("TAKE", "OGN·203/298", ["LUX"]));
        await game.Top();
        await game.Act("P1", new ActivateAbilityCommand("WEAPON", P4ActivatedAbilityCatalog.MysteriousWeaponRecallAbilityId,
            ["COST"], ["DISCARD_HAND_CARD:DISCARD"]));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("SWIMMER", "RAD·014/167", [], OptionalCosts: ["DESTROY_FRIENDLY_PERMANENT:COST"]));
        var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        var lux = Assert.Single(request.Options, o => o.Id.StartsWith("RESOURCE:LUX:", StringComparison.Ordinal));
        await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", [lux.Id]));
        await game.ColdCheckpoint();
        await game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", ["DECLINE"]));
        return game;
    }

    [Fact]
    public async Task PayingWithLuxBeforeDecliningRecallKeepsTheVanguardsDeathBeforeEntry()
    {
        var game = await DeclineRecallAfterUsingLux(Put(Create(), "COST", "SFD·021/221", "P1", "BASE"));
        var target = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(target.ChoiceId, target.ChoiceWindow, ["RIVEN"]));
        await game.ColdCheckpoint();
        Assert.Equal(["RIVEN", "COST", "SWIMMER"], game.State.StackItems.Select(i => i.SourceObjectId));
        await game.Top();
        Assert.Contains("RIVEN", game.State.PlayerZones["P1"].Graveyard);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "UNIT_TOKEN_CREATED");
        await game.Top();
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "UNIT_TOKEN_CREATED"));
        await game.Top();
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EarlierLuxPaymentDoesNotPreventOrderingTheCaptainAndSwimmer(bool swimmerFirst)
    {
        var state = Put(Create(), "COST", "OGN·219/298", "P1", "BASE");
        var game = await DeclineRecallAfterUsingLux(Put(state, "CAPTAIN", "VEN·121", "P1", "BASE"));
        await game.ColdCheckpoint();
        string Trigger(string source) => Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == source).TriggerId;
        var swimmer = Trigger("SWIMMER");
        var captain = Trigger("CAPTAIN");
        await UnitPlayOrderTests.OrderPair(game, "P1", swimmerFirst ? swimmer : captain, swimmerFirst ? captain : swimmer);
        var target = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(target.ChoiceId, target.ChoiceWindow, ["RIVEN"]));
        Assert.Equal(swimmerFirst ? new[] { "RIVEN", "CAPTAIN", "SWIMMER" } : ["RIVEN", "SWIMMER", "CAPTAIN"],
            game.State.StackItems.Select(i => i.SourceObjectId));
        await game.Top();
        Assert.Equal(swimmerFirst, game.State.PlayerZones["P1"].Graveyard.Contains("RIVEN"));
        await game.Top();
        Assert.Contains("RIVEN", game.State.PlayerZones["P1"].Graveyard);
        await game.Top();
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task RecyclingForWeaponRecallDuringTheSwimmersCostMakesGoldAfterDamage()
    {
        var state = Put(Create(), "SIVIR", "SFD·203/221", "P1", "LEGEND");
        state = Put(state, "RED", "OGN·007/298", "P1", "BASE");
        state = Put(state, "WEAPON", "OGN·023/298", "P1", "BASE");
        state = Put(state, "DISCARD", "OGN·048/298", "P1", "HAND");
        var game = new Driver(Put(state, "SWIMMER", "RAD·014/167", "P1", "HAND"));
        await game.Act("P1", new ActivateAbilityCommand("WEAPON", P4ActivatedAbilityCatalog.MysteriousWeaponRecallAbilityId,
            ["ALLY"], ["DISCARD_HAND_CARD:DISCARD"]));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("SWIMMER", "RAD·014/167", [], OptionalCosts: ["DESTROY_FRIENDLY_PERMANENT:ALLY"]));
        var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        var recall = Assert.Single(request.Options, o => o.Id.EndsWith(":RUNE:RED", StringComparison.Ordinal));
        await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", [recall.Id]));
        await game.ColdCheckpoint();
        Assert.Contains("RED", game.State.PlayerZones["P1"].RuneDeck);
        var cost = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(cost.ChoiceId, cost.ChoiceWindow, ["SIVIR"]));
        var target = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(target.ChoiceId, target.ChoiceWindow, ["ENEMY"]));
        Assert.Equal(["SIVIR", "SWIMMER"], game.State.StackItems.Select(i => i.SourceObjectId));
        await game.Top();
        Assert.Equal(2, game.State.CardObjects["ENEMY"].Damage);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "EQUIPMENT_TOKEN_CREATED");
        await game.Top();
        Assert.Single(game.Events(), e => e.Event.Kind == "EQUIPMENT_TOKEN_CREATED");
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task ReturningGearForForgeSpiritLeavesTheTreasureDrawBelowItsEntry()
    {
        var state = Put(Create(), "GEAR", "OGN·186/298", "P1", "BASE");
        state = Put(state, "RUNE", "OGN·126/298", "P1", "RUNE_DECK");
        var game = new Driver(Put(state, "SPIRIT", "RAD·066/167", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("SPIRIT", "RAD·066/167", [],
            OptionalCosts: ["RETURN_FRIENDLY_EQUIPMENT:GEAR"]));
        await game.ColdCheckpoint();
        Assert.Equal(["GEAR", "SPIRIT"], game.State.StackItems.Select(i => i.SourceObjectId));
        await game.Top();
        Assert.False(game.State.CardObjects["SPIRIT"].IsExhausted);
        Assert.Equal("GEAR", Assert.Single(game.State.PlayerZones["P1"].Hand));
        await game.Top();
        Assert.Contains("RUNE", game.State.PlayerZones["P1"].Base);
        Assert.Contains(state.PlayerZones["P1"].MainDeck[0], game.State.PlayerZones["P1"].Hand);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task ReturningAUnitFromGhostBayForEkkoPrecedesCithriasEntryTrigger()
    {
        var state = Put(Create("UNL-214/219"), "UNIT", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "RUNE", "OGN·126/298", "P1", "RUNE_DECK");
        state = Put(state, "CITHRIA", "OGN·139/298", "P1", "BASE");
        var game = new Driver(Put(state, "EKKO", "RAD·061/167", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("EKKO", "RAD·061/167", [],
            OptionalCosts: ["RETURN_FRIENDLY_UNIT:UNIT"]));
        await game.ColdCheckpoint();
        Assert.False(ResolutionResult.HasOpenOrderTriggersWindow(game.State));
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["PAY"]));
        Assert.Equal(["BF", "CITHRIA"], game.State.StackItems.Select(i => i.SourceObjectId));
        await game.Top();
        Assert.Equal(1, BoonRules.Count(game.State.CardObjects["CITHRIA"]));
        Assert.DoesNotContain("RUNE", game.State.PlayerZones["P1"].Base);
        await game.Top();
        Assert.Contains("RUNE", game.State.PlayerZones["P1"].Base);
        await game.ColdCheckpoint();
    }
}
