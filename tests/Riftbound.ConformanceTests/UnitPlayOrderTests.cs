using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class UnitPlayOrderTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EnteringAsMightySharesThePlayOrderWithTheUnitAndItsObserver(bool monkFirst)
    {
        var state = Put(Create(), "LEGEND", "SFD·205/221", "P1", "LEGEND");
        state = Put(state, "RUNE", "OGN·214/298", "P1", "RUNE_DECK");
        state = Put(state, "GAREN", "OGS·013/024", "P1", "BASE");
        state = Put(state, "CITHRIA", "OGN·139/298", "P1", "BASE");
        var game = new Driver(Put(state, "MONK", "OGN·141/298", "P1", "HAND"));

        await game.Act("P1", new PlayCardCommand("MONK", "OGN·141/298", []));
        var own = Assert.Single(game.State.TriggerQueue, t => t.PermanentPlayStackItemId is not null);
        var other = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "CITHRIA");
        var mighty = Assert.Single(game.State.TriggerQueue, t => t.MightySkill is not null);
        Assert.Equal("MONK", own.SourceObjectId);
        Assert.Equal("MONK", mighty.MightySkill!.Unit.ObjectId);
        Assert.Equal(4, mighty.MightySkill.BeforeMight);
        Assert.Equal(5, mighty.MightySkill.AfterMight);
        await game.ColdCheckpoint();
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: monkFirst
            ? [own.TriggerId, other.TriggerId, mighty.TriggerId]
            : [mighty.TriggerId, other.TriggerId, own.TriggerId]));

        for (var i = 0; i < 2; i++)
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            var target = choice.LegalObjectIds.Contains("LEGEND") ? "LEGEND" : "GAREN";
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [target]));
        }
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal(monkFirst ? 1 : 0, BoonRules.Count(game.State.CardObjects["GAREN"]));
        Assert.Equal(monkFirst ? 1 : 0, game.State.PlayerZones["P1"].RuneDeck.Count);
        await game.Top();
        Assert.Equal(1, BoonRules.Count(game.State.CardObjects["CITHRIA"]));
        await game.Top();
        Assert.Equal(1, BoonRules.Count(game.State.CardObjects["GAREN"]));
        Assert.Contains("RUNE", game.State.PlayerZones["P1"].Base);
        await game.ColdCheckpoint();
        await game.Replay();
    }

    [Fact]
    public async Task SubstitutionExhaustsMordekaiserDuringPaymentBeforeTheSwimmerEnters()
    {
        var state = Put(Create(), "MORDE", "RAD·020/167", "P1", "BASE");
        state = Put(state, "SPIDER", "VEN·097", "P1", "BASE");
        state = Put(state, "RIVEN", "RAD·114/167", "P1", "BASE");
        state = CommonTriggerTimingTests.Change(state, "RIVEN", c => c with { Damage = 3, DamageMarkedByPlayerIds = ["P2"] });
        var game = new Driver(Put(state, "SWIMMER", "RAD·014/167", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("SWIMMER", "RAD·014/167", [],
            OptionalCosts: ["DESTROY_FRIENDLY_PERMANENT:MORDE"]));
        var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", ["SACRIFICE_RECALL:MORDE:SPIDER"]));
        Assert.True(game.State.CardObjects["MORDE"].IsExhausted);
        Assert.Contains("SPIDER", game.State.PlayerZones["P1"].Graveyard);
        var target = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(target.ChoiceId, target.ChoiceWindow, ["RIVEN"]));
        await game.ColdCheckpoint();
        Assert.Equal(["RIVEN", "SWIMMER"], game.State.StackItems.Select(i => i.SourceObjectId));
        await game.Top();
        Assert.Contains("RIVEN", game.State.PlayerZones["P1"].Graveyard);
        await game.Top();
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData("UNL-062/219")]
    [InlineData("UNL-053/219")]
    public async Task SwimmerHitsBeforeThePaymentVictimsLastBreathChoice(string victim)
    {
        var state = Put(Create(), "COST", victim, "P1", "BASE");
        state = Put(state, "HAND", "OGN·219/298", "P2", "HAND");
        var game = new Driver(Put(state, "SWIMMER", "RAD·014/167", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("SWIMMER", "RAD·014/167", [],
            OptionalCosts: ["DESTROY_FRIENDLY_PERMANENT:COST"]));
        var target = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(target.ChoiceId, target.ChoiceWindow, ["ENEMY"]));
        await game.ColdCheckpoint();
        Assert.Equal(["COST", "SWIMMER"], game.State.StackItems.Select(i => i.SourceObjectId));
        await game.Top();
        Assert.Equal(2, game.State.CardObjects["ENEMY"].Damage);
        await game.Top();
        await game.ColdCheckpoint();
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, []));
        if (victim == "UNL-062/219")
        {
            var order = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Equal("INSIGHT_ORDER", order.ChoiceWindow);
            await game.Act("P1", new ChooseCardsCommand(order.ChoiceId, order.ChoiceWindow, order.LegalObjectIds.Reverse().ToArray()));
        }
        else Assert.Equal(1, game.State.PlayerExperience["P1"]);
        Assert.Empty(game.State.StackItems);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData("OGN·136/298", 2, false)]
    [InlineData("OGN·096/298", 1, true)]
    public async Task PreEntryCleanupKeepsSivirAndCithriaSeparate(string unit, int damage, bool draws)
    {
        var state = Put(Create(), "SIVIR", "SFD·203/221", "P1", "LEGEND");
        state = Put(state, "ORANGE", "OGN·126/298", "P1", "BASE");
        state = Put(state, "CITHRIA", "OGN·139/298", "P1", "BASE");
        state = Put(state, "PAYER", unit, "P1", "BASE");
        Assert.True(BoonRules.TryGrant(state.CardObjects["PAYER"], state.PlayerZones, state.CardObjects, out var granted));
        state = CommonTriggerTimingTests.Change(state, "PAYER", _ => granted with { Damage = damage, DamageMarkedByPlayerIds = ["P2"] });
        state = state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(3, 0) } };
        var game = new Driver(Put(state, "HUNTER", "OGN·150/298", "P1", "HAND"));
        Assert.True(CardBehaviorRegistry.TryGetByCardNo("OGN·150/298", out var hunter));
        var boon = Assert.Single(CoreRuleEngine.BoonPlayCostChoices(game.State, "P1", hunter));
        await game.Act("P1", new PlayCardCommand("HUNTER", "OGN·150/298", [], OptionalCosts: ["RECYCLE_RUNE:ORANGE", boon.Id]));
        await game.ColdCheckpoint();
        Assert.Contains("PAYER", game.State.PlayerZones["P1"].Graveyard);
        Assert.False(ResolutionResult.HasOpenOrderTriggersWindow(game.State));
        var cost = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(cost.ChoiceId, cost.ChoiceWindow, ["SIVIR"]));
        Assert.Equal(draws ? new[] { "SIVIR", "PAYER", "CITHRIA" } : ["SIVIR", "CITHRIA"], game.State.StackItems.Select(i => i.SourceObjectId));
        await game.Top();
        Assert.Equal(1, BoonRules.Count(game.State.CardObjects["CITHRIA"]));
        Assert.Empty(game.State.PlayerZones["P1"].Hand);
        if (draws)
        {
            await game.Top();
            Assert.Single(game.State.PlayerZones["P1"].Hand);
        }
        await game.Top();
        Assert.Contains(game.Events(), e => e.Event.Kind == "EQUIPMENT_TOKEN_CREATED");
        await game.ColdCheckpoint();
    }

    // 357.2 / 359.2 / 337.1.b: destruction pays the cost before entry, so its draw resolves last.
    [Theory]
    [InlineData("OGN·182/298")]
    [InlineData("RAD·062/167")]
    [InlineData("RAD·020/167")]
    public async Task SwimmerHitsBeforeDrawingForTheActualPaymentVictim(string cost)
    {
        var state = Put(Create(), "COST", cost, "P1", cost == "RAD·062/167" ? "HAND" : "BASE");
        if (cost == "RAD·020/167") state = Put(state, "SENTINEL", "OGN·096/298", "P1", "BASE");
        var game = new Driver(Put(state, "SWIMMER", "RAD·014/167", "P1", "HAND"));
        if (cost == "RAD·062/167")
            await game.Act("P1", new PlayCardCommand("COST", cost, [], Destination: "BATTLEFIELD:BF"));
        await game.Act("P1", new PlayCardCommand("SWIMMER", "RAD·014/167", [],
            OptionalCosts: ["DESTROY_FRIENDLY_PERMANENT:COST"]));
        if (cost == "RAD·020/167")
        {
            var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
            await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", ["SACRIFICE_RECALL:COST:SENTINEL"]));
            Assert.True(game.State.CardObjects["COST"].IsExhausted);
        }
        var target = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(target.ChoiceId, target.ChoiceWindow, ["ENEMY"]));
        await game.ColdCheckpoint();
        Assert.Equal([cost == "RAD·020/167" ? "SENTINEL" : "COST", "SWIMMER"], game.State.StackItems.Select(i => i.SourceObjectId));
        await game.Top();
        Assert.Equal(2, game.State.CardObjects["ENEMY"].Damage);
        Assert.Empty(game.State.PlayerZones["P1"].Hand);
        await game.Top();
        Assert.Single(game.State.PlayerZones["P1"].Hand);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task OrderOfTheIlluminatorsSeparatesTheSacrificeFromTheSpiderLostInCleanup()
    {
        var state = Put(Put(Create(), "COST", "VEN·097", "P1", "BASE"), "HURT", "VEN·097", "P1", "BASE");
        state = CommonTriggerTimingTests.Change(state, "HURT", c => c with { Damage = 1, DamageMarkedByPlayerIds = ["P2"] });
        state = Put(state, "ORDER", "RAD·131/167", "P1", "BASE");
        var game = new Driver(Put(state, "NOBLE", "OGN·208/298", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("NOBLE", "OGN·208/298", [], OptionalCosts: ["DESTROY_FRIENDLY_UNIT:COST"]));
        Assert.False(ResolutionResult.HasOpenOrderTriggersWindow(game.State));
        foreach (var id in new[] { "ALLY", "NOBLE" })
        {
            var target = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            await game.Act("P1", new ChooseCardsCommand(target.ChoiceId, target.ChoiceWindow, [id]));
        }
        Assert.Equal(["COST", "HURT"], game.State.StackItems.Select(i => i.DeathObserver!.Destroyed.ObjectId));
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["NOBLE"].Tags);
        Assert.DoesNotContain(CardObjectTags.Boon, game.State.CardObjects["ALLY"].Tags);
        await game.Top();
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["ALLY"].Tags);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OneSacrificeLetsItsLastBreathAndObserverResolveInEitherOrder(bool drawFirst)
    {
        var state = Put(Put(Create(), "SENTINEL", "OGN·096/298", "P1", "BASE"), "ORDER", "RAD·131/167", "P1", "BASE");
        var game = new Driver(Put(state, "NOBLE", "OGN·208/298", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("NOBLE", "OGN·208/298", [], OptionalCosts: ["DESTROY_FRIENDLY_UNIT:SENTINEL"]));
        var draw = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "SENTINEL");
        var boon = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "ORDER");
        Assert.NotNull(draw.PlayMoment);
        Assert.Equal(draw.PlayMoment, boon.PlayMoment);
        await game.ColdCheckpoint();
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: drawFirst
            ? [draw.TriggerId, boon.TriggerId] : [boon.TriggerId, draw.TriggerId]));
        var target = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(target.ChoiceId, target.ChoiceWindow, ["ALLY"]));
        await game.Top();
        if (drawFirst) Assert.Single(game.State.PlayerZones["P1"].Hand);
        else Assert.Empty(game.State.PlayerZones["P1"].Hand);
        Assert.Equal(!drawFirst, game.State.CardObjects["ALLY"].Tags.Contains(CardObjectTags.Boon));
        await game.Top();
        Assert.Single(game.State.PlayerZones["P1"].Hand);
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["ALLY"].Tags);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task BrightFutureKeepsTheNoblesSacrificeBelowTheFollowingInstructor()
    {
        var state = Put(Create(), "SENTINEL", "OGN·096/298", "P2", "BASE");
        var game = await PlayBothFromBrightFuture(state, "OGN·087/298", "OGN·208/298", ["DESTROY_FRIENDLY_UNIT:SENTINEL"]);
        Assert.Equal(["SENTINEL", "P1-D0"], game.State.StackItems.Select(s => s.SourceObjectId));
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Single(game.State.PlayerZones["P1"].Hand);
        Assert.Empty(game.State.PlayerZones["P2"].Hand);
        await game.Top();
        Assert.Single(game.State.PlayerZones["P2"].Hand);
        await game.ColdCheckpoint();
    }

    // 357.1.a / 383.3.d: recycling for power and playing the Captain are different moments.
    [Fact]
    public async Task SivirConfirmsBeforeTheCaptainWhenItsRunePaysForEntry()
    {
        var state = Put(Create(), "SIVIR", "SFD·203/221", "P1", "LEGEND");
        state = Put(state, "ORANGE", "OGN·126/298", "P1", "BASE");
        state = state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(3, 0) } };
        var game = new Driver(Put(state, "CAPTAIN", "SFD·091/221", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("CAPTAIN", "SFD·091/221", [], OptionalCosts: ["RECYCLE_RUNE:ORANGE"]));
        await game.ColdCheckpoint();
        Assert.False(ResolutionResult.HasOpenOrderTriggersWindow(game.State));
        var cost = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(["SIVIR"], cost.LegalObjectIds);
        await game.Act("P1", new ChooseCardsCommand(cost.ChoiceId, cost.ChoiceWindow, ["SIVIR"]));
        var mode = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(mode.ChoiceId, mode.ChoiceWindow, ["DRAW_1"]));
        Assert.Equal(["SIVIR", "CAPTAIN"], game.State.StackItems.Select(i => i.SourceObjectId));
        await game.Top();
        Assert.Single(game.State.PlayerZones["P1"].Hand);
        await game.Top();
        Assert.Contains(game.Events(), e => e.Event.Kind == "EQUIPMENT_TOKEN_CREATED");
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task PayingPowerPrecedesTheAdditionalSacrificeForTheSamePlay()
    {
        var state = Put(Create(), "SIVIR", "SFD·203/221", "P1", "LEGEND");
        state = Put(state, "YELLOW", "OGN·214/298", "P1", "BASE");
        state = Put(state, "SENTINEL", "OGN·096/298", "P1", "BASE");
        state = state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(5, 0) } };
        var game = new Driver(Put(state, "DEVOURER", "RAD·125/167", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("DEVOURER", "RAD·125/167", [],
            OptionalCosts: ["DESTROY_FRIENDLY_UNIT:SENTINEL", "RECYCLE_RUNE:YELLOW"]));
        Assert.False(ResolutionResult.HasOpenOrderTriggersWindow(game.State));
        var cost = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(cost.ChoiceId, cost.ChoiceWindow, ["SIVIR"]));
        Assert.Equal(["SIVIR", "SENTINEL"], game.State.StackItems.Select(i => i.SourceObjectId));
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Single(game.State.PlayerZones["P1"].Hand);
        await game.Top();
        Assert.Contains(game.Events(), e => e.Event.Kind == "EQUIPMENT_TOKEN_CREATED");
        await game.ColdCheckpoint();
    }

    private static async Task<Driver> DeclineTravelerRecall(MatchState initial, string destination, params string[] standby)
    {
        var state = RadUnitEffectTestFixture.Place(initial, "ALLY", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "TRAP", "RAD·108/167", "P1", "BATTLEFIELD", "BF");
        state = CommonTriggerTimingTests.Change(state, "TRAP", c => c with { Tags = [..c.Tags, CardEquipmentKeywordNames.Deploy] });
        state = Put(state, "TRAVELER", "RAD·072/167", "P1", "BATTLEFIELD", "BF");
        state = CommonTriggerTimingTests.Change(state, "TRAVELER", c => c with { Damage = 2, DamageMarkedByPlayerIds = ["P2"] });
        state = Put(state, "RIVEN", "RAD·114/167", "P1", "BASE");
        state = CommonTriggerTimingTests.Change(state, "RIVEN", c => c with { Damage = 3, DamageMarkedByPlayerIds = ["P2"] });
        state = Put(state, "LUX", P4ActivatedAbilityCatalog.LuxCardNo, "P1", "BASE");
        state = Put(state, "WEAPON", "OGN·023/298", "P1", "BASE");
        state = Put(state, "DISCARD", "OGN·048/298", "P1", "HAND");
        foreach (var id in standby) state = Put(state, id, "OGN·135/298", "P1", "HAND");
        var game = new Driver(Put(state, "SWIMMER", "RAD·014/167", "P1", "HAND"));
        foreach (var id in standby)
            await game.Act("P1", new HideCardCommand(id, "OGN·135/298", "BATTLEFIELD:BF", ["STANDBY_A"]));
        await game.Act("P1", new ActivateAbilityCommand("WEAPON", P4ActivatedAbilityCatalog.MysteriousWeaponRecallAbilityId,
            ["TRAVELER"], ["DISCARD_HAND_CARD:DISCARD"]));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("SWIMMER", "RAD·014/167", [], Destination: destination,
            OptionalCosts: ["DESTROY_FRIENDLY_PERMANENT:TRAP"]));
        var payment = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        var lux = Assert.Single(payment.Options, o => o.Id.StartsWith("RESOURCE:LUX:", StringComparison.Ordinal));
        await game.Act("P1", new PayCostCommand(payment.Id, "RULE_REPLACEMENT", [lux.Id]));
        await game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", ["DECLINE"]));
        await game.ColdCheckpoint();
        return game;
    }

    // 321.1: cleanup comes after entry, even when the resource was used in an earlier answer.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CleanupRivenResolvesBeforeBothValleyAndSwimmer(bool swimmerFirst)
    {
        var game = await DeclineTravelerRecall(Create("UNL-218/219"), "BATTLEFIELD:BF", "KEEP");
        string Trigger(string source) => Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == source).TriggerId;
        var swimmer = Trigger("SWIMMER");
        var valley = Trigger("BF");
        var order = PromptOrder(game, "P1", swimmer, valley);
        Assert.Equal(Trigger("RIVEN"), order[0]);
        await OrderPair(game, "P1", swimmerFirst ? swimmer : valley, swimmerFirst ? valley : swimmer);
        for (var i = 0; i < 2; i++)
        {
            if (game.State.PendingPayment is { } pay)
                await game.Act("P1", new PayCostCommand(pay.PaymentId, pay.PaymentWindow, ["PAY"]));
            else
            {
                var target = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
                await game.Act("P1", new ChooseCardsCommand(target.ChoiceId, target.ChoiceWindow, ["RIVEN"]));
            }
        }
        Assert.Equal(swimmerFirst ? new[] { "BF", "SWIMMER", "RIVEN" } : ["SWIMMER", "BF", "RIVEN"],
            game.State.StackItems.Select(i => i.SourceObjectId));
        await game.Top();
        Assert.Equal(6, game.State.CardObjects["RIVEN"].Power);
        await game.Top();
        Assert.Equal(swimmerFirst ? 5 : 3, game.State.CardObjects["RIVEN"].Damage);
        await game.Top();
        Assert.Contains("RIVEN", game.State.PlayerZones["P1"].Base);
        Assert.Equal(5, game.State.CardObjects["RIVEN"].Damage);
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["SWIMMER"].Tags);
        await game.ColdCheckpoint();
    }

    // 357.2, 359.2, 321: paying for the sacrifice precedes entry, paying during cleanup follows it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SwimmerAndRivenResolveAccordingToWhenLuxWasExhausted(bool duringCleanup)
    {
        var state = Put(Put(Create(), "COST", "VEN·097", "P1", "BASE"), "HURT", "VEN·097", "P1", "BASE");
        state = Put(state, "RIVEN", "RAD·114/167", "P1", "BASE");
        state = CommonTriggerTimingTests.Change(state, "HURT", c => c with { Damage = 1, DamageMarkedByPlayerIds = ["P2"] });
        state = CommonTriggerTimingTests.Change(state, "RIVEN", c => c with { Damage = 3, DamageMarkedByPlayerIds = ["P2"] });
        state = Put(state, "LUX", P4ActivatedAbilityCatalog.LuxCardNo, "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "TAKE", "OGN·203/298", "P1", "HAND");
        state = Put(state, "WEAPON", "OGN·023/298", "P1", "BASE");
        state = Put(state, "DISCARD", "OGN·048/298", "P1", "HAND");
        var game = new Driver(Put(state, "SWIMMER", "RAD·014/167", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("TAKE", "OGN·203/298", ["LUX"]));
        await game.Top();
        Assert.Contains("LUX", game.State.PlayerZones["P1"].Base);
        await game.Act("P1", new ActivateAbilityCommand("WEAPON", P4ActivatedAbilityCatalog.MysteriousWeaponRecallAbilityId,
            [duringCleanup ? "HURT" : "COST"], ["DISCARD_HAND_CARD:DISCARD"]));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("SWIMMER", "RAD·014/167", [], OptionalCosts: ["DESTROY_FRIENDLY_PERMANENT:COST"]));
        var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        var lux = Assert.Single(request.Options, o => o.Id.StartsWith("RESOURCE:LUX:", StringComparison.Ordinal));
        await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", [lux.Id]));
        await game.ColdCheckpoint();
        await game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", ["DECLINE"]));
        await game.ColdCheckpoint();
        var target = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(target.ChoiceId, target.ChoiceWindow, ["RIVEN"]));
        await game.ColdCheckpoint();
        Assert.True(game.State.CardObjects["LUX"].IsExhausted);
        Assert.Equal(duringCleanup ? new[] { "SWIMMER", "RIVEN" } : ["RIVEN", "SWIMMER"],
            game.State.StackItems.Select(i => i.SourceObjectId));
        await game.Top();
        if (duringCleanup) Assert.Equal(6, game.State.CardObjects["RIVEN"].Power);
        else Assert.Contains("RIVEN", game.State.PlayerZones["P1"].Graveyard);
        await game.Top();
        if (duringCleanup)
        {
            Assert.Contains("RIVEN", game.State.PlayerZones["P1"].Base);
            Assert.Equal(5, game.State.CardObjects["RIVEN"].Damage);
        }
        await game.ColdCheckpoint();
    }

    // 107.3.b.2, 337.1.b: removing excess standby cards does not confirm the Swimmer a second time.
    [Fact]
    public async Task StandbyCapacityCleanupKeepsBothRivenTriggersAboveTheAlreadyConfirmedSwimmer()
    {
        var state = Put(Create("OGN·275/298"), "SECOND", "RAD·114/167", "P1", "BASE");
        var game = await DeclineTravelerRecall(state, "BASE", "KEEP", "REMOVE");
        var capacity = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        Assert.Equal("STANDBY_CAPACITY_REDUCTION", capacity.Kind);
        var remove = Assert.Single(capacity.Options, o => o.ObjectIds!.Contains("REMOVE"));
        await game.Act("P1", new PayCostCommand(capacity.Id, "RULE_REPLACEMENT", [remove.Id]));
        Assert.Contains("REMOVE", game.State.PlayerZones["P1"].Graveyard);
        Assert.True(game.State.CardObjects["KEEP"].IsFaceDown);
        await game.ColdCheckpoint();

        string Trigger(string source) => Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == source).TriggerId;
        await OrderPair(game, "P1", Trigger("RIVEN"), Trigger("SECOND"));
        var target = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(target.ChoiceId, target.ChoiceWindow, ["RIVEN"]));
        Assert.Equal(["SWIMMER", "SECOND", "RIVEN"], game.State.StackItems.Select(i => i.SourceObjectId));
        await game.Top();
        Assert.Equal(6, game.State.CardObjects["RIVEN"].Power);
        await game.Top();
        Assert.Equal(6, game.State.CardObjects["SECOND"].Power);
        await game.Top();
        Assert.Contains("RIVEN", game.State.PlayerZones["P1"].Base);
        Assert.Equal(5, game.State.CardObjects["RIVEN"].Damage);
        await game.ColdCheckpoint();
    }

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

    // CN 337.1.b, 383.3.d: the second unit resolves above both skills of the first play.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BrightFutureKeepsTheFirstUnitSkillBelowTheSecondUnitsSkill(bool drawFirst)
    {
        var game = await PlayBothFromBrightFuture(Put(Create(), "CAPTAIN", "VEN·121", "P2", "BASE"), "OGN·116/298");
        var draw = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "P2-D0");
        var buff = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "CAPTAIN");
        await game.ColdCheckpoint();
        await game.Act("P2", new OrderTriggersCommand(OrderedTriggerIds: drawFirst
            ? [draw.TriggerId, buff.TriggerId] : [buff.TriggerId, draw.TriggerId]));
        Assert.Equal([drawFirst ? "CAPTAIN" : "P2-D0", drawFirst ? "P2-D0" : "CAPTAIN", "P1-D0"],
            game.State.StackItems.Select(i => i.SourceObjectId));
        await game.Top();
        // 千尾监视者先把 3 力降到下限 1，之后才得到草包队长的 +2。
        Assert.Equal(1, game.State.CardObjects["CAPTAIN"].Power);
        Assert.Empty(game.State.PlayerZones["P2"].Hand);
        await game.Top();
        Assert.Equal(drawFirst ? 1 : 0, game.State.PlayerZones["P2"].Hand.Count);
        await game.Top();
        Assert.Equal(3, game.State.CardObjects["CAPTAIN"].Power);
        Assert.Single(game.State.PlayerZones["P2"].Hand);
        await game.Replay();
    }

    private static async Task<Driver> PlayBothFromBrightFuture(MatchState state, string second,
        string first = "OGN·087/298", string[]? firstCosts = null)
    {
        state = DeckPlaySequenceTests.TopCard(state, "P1-D0", second);
        state = DeckPlaySequenceTests.TopCard(state, "P2-D0", first);
        var game = new Driver(Put(state, "FUTURE", DeckPlaySequenceTests.BrightFuture, "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("FUTURE", DeckPlaySequenceTests.BrightFuture, []));
        await game.Top();
        foreach (var id in new[] { "P1-D0", "P2-D0" })
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            await game.Act(choice.PlayerId, new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [id]));
        }
        await game.Act("P2", new PlayCardCommand("P2-D0", first, [], OptionalCosts: firstCosts));
        await game.ColdCheckpoint();
        await game.Act("P1", new PlayCardCommand("P1-D0", second, []));
        return game;
    }

    // CN 337.1.b: the spell was played before either unit, with or without a second observer.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BrightFutureStudentResolvesAfterWatcherEvenWithoutACompanion(bool companion)
    {
        var state = Put(Create(), "STUDENT", "OGN·103/298", "P1", "BASE");
        if (companion) state = Put(state, "CAPTAIN", "VEN·121", "P2", "BASE");
        var game = await PlayBothFromBrightFuture(state, "OGN·096/298", "OGN·116/298");
        await game.ColdCheckpoint();
        if (companion)
        {
            string Id(string source) => Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == source).TriggerId;
            await game.Act("P2", new OrderTriggersCommand(OrderedTriggerIds: [Id("P2-D0"), Id("CAPTAIN"), Id("STUDENT")]));
        }
        Assert.Equal("STUDENT", game.State.StackItems[0].SourceObjectId);
        Assert.Equal(2, game.State.CardObjects["STUDENT"].Power);
        await game.Top();
        Assert.Equal(1, game.State.CardObjects["STUDENT"].Power);
        if (companion) await game.Top();
        await game.Top();
        Assert.Equal(2, game.State.CardObjects["STUDENT"].Power);
        Assert.Empty(game.State.StackItems);
        await game.ColdCheckpoint();
        await game.Replay();
    }

    private static string[] PromptOrder(Driver game, string player, params string[] reorderable)
    {
        var prompt = Assert.Single(game.PromptFor(player).Candidates!,
            c => c.Action == CommandTypes.OrderTriggers && c.Enabled);
        var metadata = JsonSerializer.SerializeToElement(prompt.Metadata, JsonSerializerOptions.Web);
        Assert.Equal(reorderable.Order(), metadata.GetProperty("reorderableTriggerIds").Deserialize<string[]>()!.Order());
        return metadata.GetProperty("orderedTriggerIds").Deserialize<string[]>()!;
    }

    internal static async Task OrderPair(Driver game, string player, string first, string second)
    {
        var order = PromptOrder(game, player, first, second);
        var i = Array.IndexOf(order, first);
        var j = Array.IndexOf(order, second);
        if (i > j) (order[i], order[j]) = (order[j], order[i]);
        await game.Act(player, new OrderTriggersCommand(OrderedTriggerIds: order));
        await game.ColdCheckpoint();
    }

    // CN 383.3.d.1: turn order breaks ties within a moment, never between two different plays.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BrightFutureAsksTheFirstInstructorsControllerBeforeTheTurnPlayer(bool predictFirst)
    {
        var state = Put(Put(Create(), "SEER1", "OGN·100/298", "P1", "BASE"), "SEER2", "OGN·100/298", "P2", "BASE");
        var game = await PlayBothFromBrightFuture(state, "OGN·087/298");
        await game.ColdCheckpoint();
        foreach (var player in new[] { "P2", "P1" })
        {
            Assert.Equal(player, ResolutionResult.OrderTriggersOrderingPlayerId(game.State));
            var own = game.State.TriggerQueue.Where(t => t.ControllerId == player);
            var predict = Assert.Single(own, t => t.InsightContext is not null).TriggerId;
            var draw = Assert.Single(own, t => t.PermanentPlayStackItemId is not null).TriggerId;
            await OrderPair(game, player, predictFirst ? predict : draw, predictFirst ? draw : predict);
        }
        foreach (var player in new[] { "P1", "P2" })
        {
            var deck = game.State.PlayerZones[player].MainDeck;
            if (!predictFirst) await game.Top();
            await game.Top();
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Equal(player, choice.PlayerId);
            Assert.Equal(deck[predictFirst ? 0 : 1], Assert.Single(choice.LegalObjectIds));
            await game.Act(player, new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, []));
            if (predictFirst) await game.Top();
            Assert.Equal(deck[0], Assert.Single(game.State.PlayerZones[player].Hand));
        }
        Assert.Empty(game.State.StackItems);
        await game.Replay();
    }

    // 337.1.b、383.3.d：学生、对方单位、己方教官分属三个时刻。只在对方也要选择时中断提问。
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BrightFutureOnlyInterruptsTheStudentsControllerForAnOpponentsChoice(bool opponentChooses)
    {
        var state = Put(Put(Create(), "A", "OGN·103/298", "P1", "BASE"), "B", "OGN·103/298", "P1", "BASE");
        state = Put(state, "SEER1", "OGN·100/298", "P1", "BASE");
        state = Put(state, "SEER2", "OGN·100/298", "P2", "BASE");
        // The Sentinel earns only predict. The Instructor also earns a draw.
        var game = await PlayBothFromBrightFuture(state, "OGN·087/298", opponentChooses ? "OGN·087/298" : "OGN·096/298");
        await game.ColdCheckpoint();
        var queue = game.State.TriggerQueue;
        string Student(string id) => Assert.Single(queue, t => t.SourceObjectId == id).TriggerId;
        string Draw(string player) => Assert.Single(queue, t => t.ControllerId == player && t.PermanentPlayStackItemId != null).TriggerId;
        string Predict(string player) => Assert.Single(queue, t => t.ControllerId == player && t.InsightContext != null).TriggerId;
        if (opponentChooses)
        {
            var order = PromptOrder(game, "P1", Student("A"), Student("B"));
            // Both top skills belong to P1 too, but their turn to choose has not arrived.
            (order[0], order[1]) = (order[1], order[0]);
            var before = MatchStateHasher.Hash(game.State);
            var rejected = await game.TryAct("P1", new OrderTriggersCommand(OrderedTriggerIds: order));
            Assert.False(rejected.Accepted);
            Assert.Equal(before, MatchStateHasher.Hash(rejected.State));
            await OrderPair(game, "P1", Student("B"), Student("A"));
            await OrderPair(game, "P2", Draw("P2"), Predict("P2"));
            await OrderPair(game, "P1", Draw("P1"), Predict("P1"));
        }
        else
        {
            PromptOrder(game, "P1", Student("A"), Student("B"), Draw("P1"), Predict("P1"));
            await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds:
                [Draw("P1"), Predict("P1"), Predict("P2"), Student("B"), Student("A")]));
            await game.ColdCheckpoint();
        }
        Assert.Empty(game.State.TriggerQueue);
        Assert.Equal(["A", "B"], game.State.StackItems.Take(2).Select(i => i.SourceObjectId));
        foreach (var player in new[] { "P1", "P2" })
        {
            if (player == "P1" || opponentChooses)
            {
                await game.Top();
                Assert.Single(game.State.PlayerZones[player].Hand);
            }
            await game.Top();
            var look = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Equal(player, look.PlayerId);
            await game.Act(player, new ChooseCardsCommand(look.ChoiceId, look.ChoiceWindow, []));
        }
        await game.Top();
        Assert.Equal(3, game.State.CardObjects["B"].Power);
        Assert.Equal(2, game.State.CardObjects["A"].Power);
        await game.Top();
        Assert.Equal(3, game.State.CardObjects["A"].Power);
        await game.Replay();
    }

    [Fact]
    public async Task RecoveryRequiresTheWholeAnswerBeforePassingTheChoiceToTheOpponent()
    {
        var state = Put(Create(), "SEER", "OGN·100/298", "P2", "BASE");
        foreach (var n in new[] { "1", "2" })
        {
            state = Put(state, "STUDENT" + n, "OGN·103/298", "P1", "BASE");
            state = Put(state, "VEX" + n, "UNL-150/219", "P1", "BATTLEFIELD", "BF");
        }
        var game = await PlayBothFromBrightFuture(state, "OGN·096/298");
        var queue = game.State.TriggerQueue;
        string Id(string id) => Assert.Single(queue, t => t.SourceObjectId == id).TriggerId;
        var order = PromptOrder(game, "P1", Id("STUDENT1"), Id("STUDENT2"), Id("VEX1"), Id("VEX2"));
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: order));
        await game.ColdCheckpoint();
        Assert.All(game.State.TriggerQueue, t => Assert.Equal(t.ControllerId == "P1", t.ControllerOrderConfirmed));

        // Keeping only the students' answer would split one submission in two.
        var partial = game.State with { TriggerQueue = game.State.TriggerQueue.Select(t =>
            t.UnitEntryContext is null ? t : t with { ControllerOrderConfirmed = false }).ToArray() };
        Assert.Contains("invalid trigger controller order confirmations", OfficialInsightAndSpellLockTests.Errors(partial));
        var draw = Assert.Single(queue, t => t.PermanentPlayStackItemId is not null);
        var predict = Assert.Single(queue, t => t.InsightContext is not null);
        await OrderPair(game, "P2", draw.TriggerId, predict.TriggerId);
        Assert.Empty(game.State.TriggerQueue);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EarlierSpellTriggerStaysBelowBothInstructors(bool predictFirst)
    {
        var initial = Put(Put(Create(), "STUDENT", "OGN·103/298", "P1", "BASE"), "SEER", "OGN·100/298", "P2", "BASE");
        var game = await PlayBothFromBrightFuture(initial, "OGN·087/298");
        var deck = game.State.PlayerZones["P2"].MainDeck;
        var queue = game.State.TriggerQueue;
        var student = Assert.Single(queue, t => t.SourceObjectId == "STUDENT");
        var predict = Assert.Single(queue, t => t.InsightContext?.Kind == "GRANTED_PREDICT");
        var draw = Assert.Single(queue, t => t.PermanentPlayStackItemId is not null);
        await game.ColdCheckpoint();
        await game.Act("P2", new OrderTriggersCommand(OrderedTriggerIds: predictFirst
            ? [predict.TriggerId, draw.TriggerId, student.TriggerId] : [draw.TriggerId, predict.TriggerId, student.TriggerId]));
        Assert.Equal("STUDENT", game.State.StackItems[0].SourceObjectId);
        Assert.Equal("P1-D0", game.State.StackItems[^1].SourceObjectId);
        await game.Top();
        Assert.Single(game.State.PlayerZones["P1"].Hand);
        if (!predictFirst) await game.Top();
        await game.Top();
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(deck[predictFirst ? 0 : 1], Assert.Single(choice.LegalObjectIds));
        await game.Act("P2", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, []));
        if (predictFirst) await game.Top();
        Assert.Equal(deck[0], Assert.Single(game.State.PlayerZones["P2"].Hand));
        Assert.Equal(2, game.State.CardObjects["STUDENT"].Power);
        await game.Top();
        Assert.Equal(3, game.State.CardObjects["STUDENT"].Power);
        await game.ColdCheckpoint();
        await game.Replay();
    }

    [Fact]
    public async Task TurnPlayersVexConfirmsBeforeTheOtherPlayersInstructor()
    {
        var game = await PlayBothFromBrightFuture(Put(Create(), "VEX", "UNL-150/219", "P1", "BATTLEFIELD", "BF"), "OGN·096/298");
        Assert.Empty(game.State.TriggerQueue);
        Assert.Equal(["VEX", "P2-D0"], game.State.StackItems.Select(i => i.SourceObjectId));
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Single(game.State.PlayerZones["P2"].Hand);
        Assert.DoesNotContain("STUNNED", game.State.CardObjects["P2-D0"].UntilEndOfTurnEffects);
        await game.Top();
        Assert.Contains("STUNNED", game.State.CardObjects["P2-D0"].UntilEndOfTurnEffects);
        await game.Replay();
    }

    [Fact]
    public async Task TurnPlayersVexAlsoConfirmsFirstForOneStandbyUnit()
    {
        const string teemo = "OGN·197/298";
        var state = Put(StandbySourceRulesTests.Position(teemo), "OTHER", "OGN·296/298", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(await StandbySourceRulesTests.ReadyShadow(teemo,
            Put(state, "VEX", "UNL-150/219", "P2", "BATTLEFIELD", "OTHER")));
        await game.Act("P1", new PlayCardCommand("SHADOW", teemo, []));
        Assert.Equal(["VEX", "SHADOW"], game.State.StackItems.TakeLast(2).Select(i => i.SourceObjectId));
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal(4, game.State.CardObjects["SHADOW"].Power);
        Assert.DoesNotContain("STUNNED", game.State.CardObjects["SHADOW"].UntilEndOfTurnEffects);
        await game.Top();
        Assert.Contains("STUNNED", game.State.CardObjects["SHADOW"].UntilEndOfTurnEffects);
        await game.Replay();
    }

    [Fact]
    public async Task EarlierStudentsMustShareTheWatchersSlotAcrossRecovery()
    {
        var state = Put(Put(Create(), "A", "OGN·103/298", "P1", "BASE"), "B", "OGN·103/298", "P1", "BASE");
        var game = await PlayBothFromBrightFuture(state, "OGN·096/298", "OGN·116/298");
        await game.ColdCheckpoint();
        var watcher = Assert.Single(game.State.StackItems, i => i.SourceObjectId == "P2-D0");
        var queue = game.State.TriggerQueue;
        Assert.All(queue, t => Assert.Equal(watcher.StackItemId, t.BeforeDeckSlotId));
        var split = game.State with { TriggerQueue = queue.Select(t =>
            t.SourceObjectId == "A" ? t with { BeforeDeckSlotId = null } : t).ToArray() };
        Assert.Contains("invalid queued trigger chronology", OfficialInsightAndSpellLockTests.Errors(split));

        await OrderPair(game, "P1", Assert.Single(queue, t => t.SourceObjectId == "A").TriggerId,
            Assert.Single(queue, t => t.SourceObjectId == "B").TriggerId);
        Assert.Equal(["B", "A", "P2-D0"], game.State.StackItems.Select(i => i.SourceObjectId));
    }

    // 383.3.d: Jinx and Scrapheap observe one discard, even though their events are collected separately.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ZedsDiscardLetsJinxAndScrapheapResolveInEitherOrderAfterTheClone(bool drawFirst)
    {
        var state = Put(Put(Put(Create(), "JINX", "OGN·202/298", "P1", "BASE"),
            "ZED", "VEN·023", "P1", "HAND"), "SCRAP", "OGN·182/298", "P1", "HAND");
        state = CommonTriggerTimingTests.Change(state, "JINX", c => c with { IsExhausted = true });
        var game = new Driver(TriggerPowerRecyclePaymentTests.Pool(state,
            new(4, 0, new Dictionary<string, int> { [RuneTrait.Red] = 2 })));
        await game.Act("P1", new PlayCardCommand("ZED", "VEN·023", [], OptionalCosts: ["DISCARD_HAND_CARD:SCRAP"]));
        await game.ColdCheckpoint();

        var jinx = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "JINX");
        var scrap = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "SCRAP");
        var zed = Assert.Single(game.State.StackItems).StackItemId;
        var sameStep = game.State with { TriggerQueue = [jinx with { BeforeDeckSlotId = zed }, scrap with { BeforeDeckSlotId = zed }] };
        Assert.Contains("invalid queued trigger chronology", OfficialInsightAndSpellLockTests.Errors(sameStep));
        await OrderPair(game, "P1", drawFirst ? scrap.TriggerId : jinx.TriggerId, drawFirst ? jinx.TriggerId : scrap.TriggerId);
        // 357.2、359.2：弃牌的两项技能先入链，劫进场打出的影分身先结算。
        Assert.Equal("ZED", game.State.StackItems[^1].SourceObjectId);
        await game.Top();
        await game.PlaceTokensInBase();
        Assert.Single(game.State.CardObjects.Values, c => c.TokenFactoryCardNo == "VEN·T05");
        Assert.Empty(game.State.PlayerZones["P1"].Hand);
        Assert.True(game.State.CardObjects["JINX"].IsExhausted);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal(drawFirst, game.State.CardObjects["JINX"].IsExhausted);
        Assert.Equal(drawFirst ? 1 : 0, game.State.PlayerZones["P1"].Hand.Count);
        await game.Top();
        Assert.Equal(state.CardObjects["JINX"].Power + 1, game.State.CardObjects["JINX"].Power);
        Assert.Equal(state.PlayerZones["P1"].MainDeck[0], Assert.Single(game.State.PlayerZones["P1"].Hand));
        Assert.Empty(game.State.StackItems);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DiscardReplacementOrdersEachPlayersObserversWithTheRightUnit(bool cloneFirst, bool vex)
    {
        var state = Put(Put(Put(Create(), "CAPTAIN", "VEN·121", "P1", "BASE"),
            "ZED", "VEN·023", "P1", "HAND"), "CHOMPERS", "OGN·006/298", "P1", "HAND");
        if (vex) state = Put(state, "VEX", "UNL-150/219", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(TriggerPowerRecyclePaymentTests.Pool(state,
            new(4, 0, new Dictionary<string, int> { [RuneTrait.Red] = 2 })));
        await game.Act("P1", new PlayCardCommand("ZED", "VEN·023", [], OptionalCosts: ["DISCARD_HAND_CARD:CHOMPERS"]));
        var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", ["PAY_RED"]));
        await game.PlaceTokensInBase();
        await game.ColdCheckpoint();
        var queue = game.State.TriggerQueue;
        var clone = Assert.Single(queue, t => t.SourceObjectId == "ZED");
        string Stun(string id) => Assert.Single(queue, t => t.UnitEntryContext?.Entered.ObjectId == id).TriggerId;
        string Buff(string id) => Assert.Single(queue, t => t.UnitEvent?.Other?.Binding.ObjectId == id).TriggerId;
        // 383.3.d.1: Vex resolves first within each play. Only Zed and the second Captain buff may swap.
        var pair = new[] { clone.TriggerId, Buff("ZED") };
        if (!cloneFirst) Array.Reverse(pair);
        if (!vex)
        {
            var denied = await game.TryAct("P1", new OrderTriggersCommand(OrderedTriggerIds:
                [Buff("CHOMPERS"), ..pair]));
            Assert.False(denied.Accepted);
            Assert.Equal(MatchStateHasher.Hash(game.State), MatchStateHasher.Hash(denied.State));
        }
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: vex
            ? [Stun("ZED"), ..pair, Stun("CHOMPERS"), Buff("CHOMPERS")]
            : [..pair, Buff("CHOMPERS")]));
        Assert.Equal(["CAPTAIN", cloneFirst ? "CAPTAIN" : "ZED", cloneFirst ? "ZED" : "CAPTAIN"],
            game.State.StackItems.Where(i => i.ControllerId == "P1").Select(i => i.SourceObjectId));
        if (vex)
        {
            await game.Top();
            Assert.Contains("STUNNED", game.State.CardObjects["ZED"].UntilEndOfTurnEffects);
            Assert.DoesNotContain("STUNNED", game.State.CardObjects["CHOMPERS"].UntilEndOfTurnEffects);
        }
        if (!cloneFirst) await game.Top();
        Assert.DoesNotContain(game.State.CardObjects.Values, card => card.TokenFactoryCardNo == "VEN·T05");
        await game.Top();
        await game.PlaceTokensInBase();
        Assert.Contains(game.State.CardObjects.Values, card => card.TokenFactoryCardNo == "VEN·T05");
        for (var i = 0; i < 6 && game.State.StackItems.Count > 0; i++) await game.Top();
        Assert.Empty(game.State.StackItems);
        Assert.Equal(vex, game.State.CardObjects["CHOMPERS"].UntilEndOfTurnEffects.Contains("STUNNED"));
        await game.Replay();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task OneAnswerOrdersBothInstructorsWithoutSwappingTheirGroups(bool echo, bool drawFirst)
    {
        const string instructor = "OGN·087/298";
        var spell = echo ? "OGN·102/298" : "RAD·135/167";
        var state = Put(Put(Create(), "CAPTAIN", "VEN·121", "P1", "BASE"), "SPELL", spell, "P1", "HAND");
        foreach (var id in new[] { "FIRST", "SECOND" })
            state = Put(state, id, instructor, "P1", echo ? "BASE" : "GRAVEYARD");
        if (echo) state = Put(state, "GATE", "SFD·078/221", "P1", "BASE");
        var game = new Driver(state);
        if (echo)
        {
            await game.Act("P1", new ActivateAbilityCommand("GATE", P4ActivatedAbilityCatalog.NextSpellEchoAbilityId, []));
            await game.Top();
            await game.PlayQuoted("P1", new("SPELL", spell, ["FIRST"], OptionalCosts: ["ECHO"], RepeatChoices: [new("", ["SECOND"])]));
        }
        else await game.PlayQuoted("P1", new("SPELL", spell, ["FIRST", "SECOND"]));
        await game.Top();
        await game.PlayQuoted("P1", new("FIRST", instructor, [], Destination: "BASE"));
        await game.ColdCheckpoint();
        await game.PlayQuoted("P1", new("SECOND", instructor, [], Destination: "BASE"));
        var queue = game.State.TriggerQueue;
        string Draw(string id) => Assert.Single(queue, t => t.SourceObjectId == id).TriggerId;
        string Buff(string id) => Assert.Single(queue, t => t.UnitEvent?.Other?.Binding.ObjectId == id).TriggerId;
        await game.ColdCheckpoint();
        var denied = await game.TryAct("P1", new OrderTriggersCommand(OrderedTriggerIds:
            [Draw("FIRST"), Buff("SECOND"), Draw("SECOND"), Buff("FIRST")]));
        Assert.False(denied.Accepted);
        Assert.Equal(MatchStateHasher.Hash(game.State), MatchStateHasher.Hash(denied.State));
        PromptOrder(game, "P1", Draw("FIRST"), Buff("FIRST"), Draw("SECOND"), Buff("SECOND"));
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: drawFirst
            ? [Draw("SECOND"), Buff("SECOND"), Buff("FIRST"), Draw("FIRST")]
            : [Buff("SECOND"), Draw("SECOND"), Draw("FIRST"), Buff("FIRST")]));
        Assert.Empty(game.State.TriggerQueue);
        await game.ColdCheckpoint();
        Assert.Equal([drawFirst ? "FIRST" : "CAPTAIN", drawFirst ? "CAPTAIN" : "FIRST",
            drawFirst ? "CAPTAIN" : "SECOND", drawFirst ? "SECOND" : "CAPTAIN"], game.State.StackItems.Select(i => i.SourceObjectId));
        await game.Top();
        Assert.Equal(drawFirst ? 1 : 0, game.State.PlayerZones["P1"].Hand.Count);
        for (var i = 0; i < 3; i++) await game.Top();
        Assert.Equal(2, game.State.PlayerZones["P1"].Hand.Count);
        Assert.Equal(7, game.State.CardObjects["CAPTAIN"].Power);
        await game.Replay();
    }

    [Fact]
    public async Task SecondCardIsTheDiscardReplacementAndResolvesBelowZedsOnlyPlayAbility()
    {
        var state = Put(Put(Put(Create(), "DARIUS", "OGN·027/298", "P1", "HAND"),
            "ZED", "VEN·023", "P1", "HAND"), "CHOMPERS", "OGN·006/298", "P1", "HAND");
        var game = new Driver(TriggerPowerRecyclePaymentTests.Pool(state,
            new(20, 0, new Dictionary<string, int> { [RuneTrait.Red] = 5 })));
        await game.PlayQuoted("P1", new("DARIUS", "OGN·027/298", []));
        await game.PlayQuoted("P1", new("ZED", "VEN·023", [], OptionalCosts: ["DISCARD_HAND_CARD:CHOMPERS"]));
        var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", ["PAY_RED"]));
        await game.PlaceTokensInBase();
        Assert.Empty(game.State.TriggerQueue);
        Assert.Equal(["DARIUS", "ZED"], game.State.StackItems.Select(s => s.SourceObjectId));
        await game.ColdCheckpoint();
        await game.Top();
        await game.PlaceTokensInBase();
        Assert.True(game.State.CardObjects["DARIUS"].IsExhausted);
        await game.Top();
        Assert.False(game.State.CardObjects["DARIUS"].IsExhausted);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData("HAND", false)]
    [InlineData("HAND", true)]
    [InlineData("GRAVEYARD", false)]
    [InlineData("GRAVEYARD", true)]
    [InlineData("DECK", false)]
    [InlineData("DECK", true)]
    public async Task EnemyEntryDoesNotTakeAwayTheInstructorsChoice(string origin, bool predictFirst)
    {
        const string instructor = "OGN·087/298", soul = "OGN·196/298";
        var state = Put(Put(Create(), "SEER", "OGN·100/298", "P1", "BASE"), "VEX", "UNL-150/219", "P2", "BATTLEFIELD", "OTHER");
        var id = origin == "DECK" ? "P1-D0" : "UNIT";
        state = origin == "DECK"
            ? Put(DeckPlaySequenceTests.TopCard(state, id, instructor), "FUTURE", DeckPlaySequenceTests.BrightFuture, "P1", "HAND")
            : Put(state, id, instructor, "P1", origin);
        if (origin == "GRAVEYARD") state = Put(state, "SOUL", soul, "P1", "HAND");
        var game = new Driver(state);
        async Task Choose(params string[] ids)
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            await game.Act(choice.PlayerId, new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ids));
        }
        async Task Order(bool predictBefore)
        {
            var queue = game.State.TriggerQueue;
            var stun = Assert.Single(queue, t => t.UnitEntryContext is not null);
            var predict = Assert.Single(queue, t => t.InsightContext?.Kind == "GRANTED_PREDICT");
            var own = Assert.Single(queue, t => t.PermanentPlayStackItemId is not null);
            await game.ColdCheckpoint();
            await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: predictBefore
                ? [stun.TriggerId, predict.TriggerId, own.TriggerId] : [stun.TriggerId, own.TriggerId, predict.TriggerId]));
            Assert.Equal("VEX", game.State.StackItems[^1].SourceObjectId);
        }

        if (origin == "DECK")
        {
            await game.PlayQuoted("P1", new("FUTURE", DeckPlaySequenceTests.BrightFuture, []));
            await game.Top();
            await Choose(id);
            await Choose("P2-D0");
            await game.PlayQuoted("P2", new("P2-D0", "OGN·219/298", []));
        }
        if (origin == "GRAVEYARD")
        {
            await game.PlayQuoted("P1", new("SOUL", soul, []));
            await Order(true);
            await Choose(id);
            await game.Top();
            await game.Top();
            await Choose();
            await game.Top();
        }
        var deck = game.State.PlayerZones["P1"].MainDeck;
        await game.PlayQuoted("P1", new(id, instructor, []));
        await Order(predictFirst);
        await game.Top();
        Assert.Contains("STUNNED", game.State.CardObjects[id].UntilEndOfTurnEffects);
        if (!predictFirst) await game.Top();
        await game.Top();
        var seen = deck[predictFirst ? 0 : 1];
        Assert.Equal(seen, Assert.Single(game.State.PendingCardChoice!.LegalObjectIds));
        await Choose(seen);
        if (predictFirst) await game.Top();
        Assert.Equal(deck[predictFirst ? 1 : 0], Assert.Single(game.State.PlayerZones["P1"].Hand));
        Assert.Empty(game.State.StackItems);
        await game.ColdCheckpoint();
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
