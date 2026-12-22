using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.LocalDestructionRecallTests;

namespace Riftbound.ConformanceTests;

public sealed class EchoExecutionTests
{
    private const string Finale = "UNL-182/219";
    private const string FieldDamage = "BATTLEFIELD_UNIT_DAMAGE_2";

    // Driver restores the journal checkpoint and replays the real commands after every action,
    // including the declaration before priority passes and the state after resolution.
    private static Driver WithEcho(MatchState state) => new(state with {
        UntilEndOfTurnEffects = EchoCostRules.AddBaseCostGrant(state.UntilEndOfTurnEffects, "P1") });

    private static int[] Damage(Driver game) => game.Events()
        .Where(e => e.Event.Kind == "DAMAGE_APPLIED")
        .Select(e => Assert.IsType<int>(e.Event.Payload["damage"])).ToArray();

    [Theory]
    [InlineData("BASE_UNIT_DAMAGE_3")]
    [InlineData("BATTLEFIELD_UNIT_POWER_MINUS_4")]
    public async Task PerfectFinaleUsesTheDamageOfEachPrintedMode(string mode)
    {
        var state = At(VenUnitEntryBasicTests.Position(Finale), "ALLY", "P1", "BATTLEFIELD", "BF");
        if (mode == "BATTLEFIELD_UNIT_POWER_MINUS_4")
            state = At(state, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("UNIT", Finale, ["ALLY"], Mode: FieldDamage,
            OptionalCosts: ["ECHO"], RepeatChoices: [new(mode, ["ENEMY"])]));
        await game.Top();
        Assert.Equal(2, game.State.CardObjects["ALLY"].Damage);
        if (mode == "BASE_UNIT_DAMAGE_3")
            Assert.Equal(3, game.State.CardObjects["ENEMY"].Damage);
        else
        {
            Assert.Equal(new[] { 2 }, Damage(game));
            Assert.Equal(-4, game.State.CardObjects["ENEMY"].UntilEndOfTurnPowerModifier);
        }
    }

    [Theory]
    [InlineData("SFD·077/221", "BASE_UNIT_DAMAGE_4")]
    [InlineData("RAD·013/167", "BATTLEFIELD_UNIT_DAMAGE_4")]
    public async Task DestroyEquipmentDoesNotInheritFourDamage(string card, string mode)
    {
        var state = VenUnitEntryBasicTests.Position(card);
        if (mode == "BATTLEFIELD_UNIT_DAMAGE_4")
            state = At(state, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        var game = card == "SFD·077/221" ? new Driver(state) : WithEcho(state);
        await game.Act("P1", new PlayCardCommand("UNIT", card, ["ENEMY"], Mode: mode,
            OptionalCosts: ["ECHO"], RepeatChoices: [new("DESTROY_EQUIPMENT", ["GEAR"])]));
        await game.Top();
        Assert.Contains("GEAR", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(new[] { 4 }, Damage(game));
    }

    [Fact]
    public async Task RebuttalReplacesTheFirstModesDamageAndKeepsThePaidEcho()
    {
        var state = At(VenUnitEntryBasicTests.Position(Finale), "ALLY", "P1", "BATTLEFIELD", "BF");
        var game = new Driver(AttackDamageDistributionTests.Spell(state, "MIRROR", RebuttalRulesTests.Card, "P2"));
        await game.Act("P1", new PlayCardCommand("UNIT", Finale, ["ALLY"], Mode: FieldDamage,
            OptionalCosts: ["ECHO"], RepeatChoices: [new("DRAW_1", [])]));
        await RemakeFirstTarget(game, "BASE_UNIT_DAMAGE_3");
        Assert.Equal(3, game.State.CardObjects["ENEMY"].Damage);
        Assert.Equal(0, game.State.CardObjects["ALLY"].Damage);
        Assert.Contains("P2-DRAW-1", game.State.PlayerZones["P2"].Hand);
    }

    [Fact]
    public async Task RebuttalChangingOnlyTheTargetPreservesDamagePurchasedByDiscarding()
    {
        var state = At(VenUnitEntryBasicTests.Position("VEN·008"), "ALLY", "P1", "BATTLEFIELD", "BF");
        state = At(state, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        state = HandDiscardObserverTests.Put(state, "FODDER", "VEN·049", "P1", "HAND");
        var game = new Driver(AttackDamageDistributionTests.Spell(state, "MIRROR", RebuttalRulesTests.Card, "P2"));
        await game.Act("P1", new PlayCardCommand("UNIT", "VEN·008", ["ALLY"], OptionalCosts: ["DISCARD_HAND_CARD:FODDER"]));
        await RemakeFirstTarget(game);
        Assert.Equal(new[] { 5 }, Damage(game));
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Graveyard);
    }

    private static async Task RemakeFirstTarget(Driver game, string? mode = null)
    {
        var id = Assert.Single(game.State.StackItems).StackItemId;
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("MIRROR", RebuttalRulesTests.Card, [id]));
        await game.Top();
        await Choose("PAY:ANY");
        if (mode is not null)
            await Choose(RebuttalRulesTests.Option(game.State, "第 1 次", "模式 " + mode));
        await Choose(RebuttalRulesTests.Option(game.State, "第 1 次", "重选目标 1 为", "（ENEMY）"));
        await Choose("CONFIRM");
        await game.Top();

        Task Choose(string option) => game.Act("P2", new PayCostCommand(
            game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", [option]));
    }

    [Fact]
    public async Task SpiritRefugeGrantsTwoIndependentSevenPointShields()
    {
        var state = AttackDamageDistributionTests.Spell(VenUnitEntryBasicTests.Position("VEN·126"), "HIT", "OGS·022/024", "P1");
        var game = WithEcho(state);
        await game.Act("P1", new PlayCardCommand("UNIT", "VEN·126", ["ALLY"], OptionalCosts: ["ECHO"]));
        await game.Top();
        var shields = game.State.CardObjects["ALLY"].UntilEndOfTurnEffects
            .Where(e => e.StartsWith("DAMAGE_PREVENTION_THIS_TURN:", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, shields.Distinct().Count());
        Assert.All(shields, effect => Assert.EndsWith(":7", effect));
        await game.Act("P1", new PlayCardCommand("HIT", "OGS·022/024", ["ALLY"]));
        await game.Top();
        var choice = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        await game.Act("P1", new PayCostCommand(choice.Request.Id, "RULE_REPLACEMENT", [choice.Request.Options[0].Id]));
        Assert.Equal(0, game.State.CardObjects["ALLY"].Damage);
        Assert.Contains(game.State.CardObjects["ALLY"].UntilEndOfTurnEffects, e => e.EndsWith(":6"));
    }

    [Fact]
    public async Task MinefieldRebuildsBothEqualBatchesAtEndOfTurn()
    {
        var game = WithEcho(RadHextechMinefieldTests.Board());
        await game.Act("P1", new PlayCardCommand("UNIT", "RAD·142/167", ["B1"],
            OptionalCosts: ["ECHO"], RepeatChoices: [new("", ["B2"])]));
        await game.Top();
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "BOMB_REBUILD_SCHEDULED"));
        await OrderTriggers();
        await game.Act("P1", new EndTurnCommand());
        await OrderTriggers();
        foreach (var field in new[] { "BF", "OTHER" })
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Equal("BOMB_REBUILD_BATTLEFIELD", choice.ChoiceWindow);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [field]));
        }
        await game.Top();
        await game.Top();
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "BOMB_REBUILD_RESOLVED"));
        var bombs = game.State.CardObjects.Values.Where(c => c.ControllerId == "P1"
            && c.TokenFactoryCardNo == P6TokenFactoryCatalog.BombTokenCardNo);
        Assert.Equal(new[] { "BF", "OTHER" }, bombs.Select(c => game.State.ObjectLocations[c.ObjectId].BattlefieldObjectId).Order());

        async Task OrderTriggers()
        {
            if (game.State.TriggerQueue.Count > 0)
                await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: game.State.TriggerQueue.Select(t => t.TriggerId).ToArray()));
        }
    }

    [Fact]
    public async Task DominusRestoresTwoDifferentAbilitiesOnTheSameUnit()
    {
        var game = WithEcho(VenUnitEntryBasicTests.Position("VEN·142"));
        var power = game.State.CardObjects["ALLY"].Power;
        await game.Act("P1", new PlayCardCommand("UNIT", "VEN·142", ["ALLY"], OptionalCosts: ["ECHO"]));
        await game.Top();
        var unit = game.State.CardObjects["ALLY"];
        Assert.Equal(power * 4, unit.Power);
        var abilities = unit.UntilEndOfTurnEffects.Where(e => e.StartsWith("GRANTED_ACTIVATION|", StringComparison.Ordinal));
        Assert.Equal(2, abilities.Distinct().Count());
    }

    [Fact]
    public async Task AttackOrderRestoresBothDeclaredBattlefieldsBeforeTheSpellResolves()
    {
        const string card = "RAD·033/167";
        const string mode = "MOVE_DEPLOYED_EQUIPMENT";
        var state = RadGearTestPosition.Put(VenUnitEntryBasicTests.Position(card), "FIRST", "RAD·002/167", "P1", "BATTLEFIELD", "OTHER");
        state = RadGearTestPosition.Put(state, "SECOND", "RAD·087/167", "P1", "BATTLEFIELD", "BF");
        var cards = state.CardObjects.ToDictionary();
        foreach (var id in new[] { "FIRST", "SECOND" })
            cards[id] = cards[id] with { Tags = [..cards[id].Tags, CardEquipmentKeywordNames.Deploy] };
        var game = WithEcho(state with { CardObjects = cards });
        await game.Act("P1", new PlayCardCommand("UNIT", card, ["FIRST", "BF"], Mode: mode, Destination: "BATTLEFIELD:BF",
            OptionalCosts: ["ECHO"], RepeatChoices: [new(mode, ["SECOND", "OTHER"], Destination: "BATTLEFIELD:OTHER")]));
        var item = Assert.Single(game.State.StackItems);
        Assert.Equal("OTHER", game.State.ObjectLocations["FIRST"].BattlefieldObjectId);
        Assert.Equal("BF", game.State.ObjectLocations["SECOND"].BattlefieldObjectId);
        foreach (var invalid in new[] { "", "BASE:P1", "BATTLEFIELD:missing", "BATTLEFIELD:ALLY", "BATTLEFIELD:BF" })
        {
            var steps = item.RepeatExecutions!.ToArray();
            steps[1] = steps[1] with { Destination = invalid };
            var bad = game.State with { StackItems = [item with { RepeatExecutions = steps }] };
            Assert.Contains("invalid spell repeat execution plan", MatchRecoveryValidator.ValidateComponentStateAndViews(bad));
        }
        await game.Top();
        Assert.Equal("BF", game.State.ObjectLocations["FIRST"].BattlefieldObjectId);
        Assert.Equal("OTHER", game.State.ObjectLocations["SECOND"].BattlefieldObjectId);
    }
}
