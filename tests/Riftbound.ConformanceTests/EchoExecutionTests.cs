using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.LocalDestructionRecallTests;
using static Riftbound.ConformanceTests.RadGearTestPosition;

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
        var draw = Assert.Single(game.Events(), e => e.Event.Kind == "CARD_DRAWN");
        Assert.Equal(1, draw.Event.Payload["executionIndex"]);
    }

    // CN 753.3: the new choices keep the limits of the old ones. Perfect Finale never uses one effect twice.
    [Fact]
    public async Task RebuttalCannotGivePerfectFinaleTheSameEffectTwice()
    {
        var state = At(VenUnitEntryBasicTests.Position(Finale), "ALLY", "P1", "BATTLEFIELD", "BF");
        var game = new Driver(AttackDamageDistributionTests.Spell(state, "MIRROR", RebuttalRulesTests.Card, "P2"));
        await game.Act("P1", new PlayCardCommand("UNIT", Finale, ["ALLY"], Mode: FieldDamage,
            OptionalCosts: ["ECHO"], RepeatChoices: [new("DRAW_1", [])]));
        await TakeOver(game);
        await Remake(game, "第 1 次", "模式 DRAW_1");
        await Remake(game, "第 1 次", "移除目标 1");
        Assert.DoesNotContain(game.State.PendingRuleChoice!.Request.Options, option => option.Id == "CONFIRM");
        await Remake(game, "第 2 次", "模式 BASE_UNIT_DAMAGE_3");
        await Remake(game, "第 2 次", "添加目标 1 为", "（ENEMY）");
        await Answer(game, "CONFIRM");
        await game.Top();
        Assert.Equal(["P2-DRAW-1"], game.State.PlayerZones["P2"].Hand);
        Assert.Equal(3, game.State.CardObjects["ENEMY"].Damage);
        Assert.Equal(0, game.State.CardObjects["ALLY"].Damage);
    }

    // CN 359.3.d / 820.3.a: an echoed Rebuttal stays on the chain until it acted twice, and every remake is a choice of
    // targets of its own, so the blade dancer sees two.
    [Fact]
    public async Task AnEchoedRebuttalLeavesTheChainOnlyAfterItsSecondExecution()
    {
        const string stance = "OGN·046/298";
        var state = Put(Put(Create(), "GATE", "SFD·078/221", "P1", "BASE"), "MIRROR", RebuttalRulesTests.Card, "P1", "HAND");
        state = Put(Put(state, "THEIRS", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER"), "STANCE", stance, "P2", "HAND");
        var game = new Driver(OfficialHoldSequenceTests.AddLegend(state, "SFD·195/221"));
        await game.Act("P1", new ActivateAbilityCommand("GATE", P4ActivatedAbilityCatalog.NextSpellEchoAbilityId, []));
        await game.Top();
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PlayCardCommand("STANCE", stance, ["THEIRS"]));
        await game.Act("P2", new PassPriorityCommand());
        await game.PlayQuoted("P1", new("MIRROR", RebuttalRulesTests.Card, [Assert.Single(game.State.StackItems).StackItemId], OptionalCosts: ["ECHO"]));
        var onTheChain = game.State.CardObjects["MIRROR"].ObjectGeneration;
        await game.Top();

        await Answer(game, "PAY:ANY");
        await Remake(game, "重选目标 1 为", "（ALLY）");
        await Answer(game, "CONFIRM");
        Assert.Equal("OPTIONAL_SPELL_CONTROL_PAYMENT", game.State.PendingRuleChoice!.Request.Kind);
        Assert.DoesNotContain("MIRROR", game.SnapshotFor("P2").Table!.Players.Single(player => player.PlayerId == "P1").Zones.Graveyard);
        // Both players still see it on the chain, above the spell it already took over.
        foreach (var viewer in new[] { "P1", "P2" })
            Assert.Equal([("STANCE", "P1"), ("MIRROR", "P1")], game.SnapshotFor(viewer).Stack
                .Select(entry => Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(entry))
                .Select(entry => (entry["sourceObjectId"]?.ToString(), entry["controllerId"]?.ToString())));
        await Answer(game, "PAY:ANY");
        await Answer(game, "CONFIRM");
        Assert.DoesNotContain(game.State.StackItems, item => item.SourceObjectId == "MIRROR");
        Assert.Single(game.State.PlayerZones["P1"].Graveyard, id => id == "MIRROR");
        Assert.Equal(onTheChain + 1, game.State.CardObjects["MIRROR"].ObjectGeneration);
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "SPELL_CHOICES_REMADE"));
        Assert.Equal(2, game.State.TriggerQueue.Select(trigger => trigger.TriggerId).Distinct().Count());
        Assert.Equal("P1", game.State.StackItems.Single(item => item.SourceObjectId == "STANCE").ControllerId);
    }

    // "Up to two" lets one execution choose nobody. The other one's unit has been chosen all the same.
    [Theory]
    [InlineData("", "GUARD")]
    [InlineData("GUARD", "")]
    public async Task AUnitOnlyOneExecutionChoosesIsStillNoticed(string first, string second)
    {
        const string flash = "OGS·011/024";
        string[] Targets(string id) => id == "" ? [] : [id];
        var state = Put(Put(Create(), "GATE", "SFD·078/221", "P1", "BASE"), "FLASH", flash, "P1", "HAND");
        var game = new Driver(OfficialHoldSequenceTests.AddLegend(
            Put(state, "GUARD", "OGN·219/298", "P1", "BATTLEFIELD", "BF"), "SFD·195/221"));
        await game.Act("P1", new ActivateAbilityCommand("GATE", P4ActivatedAbilityCatalog.NextSpellEchoAbilityId, []));
        await game.Top();
        await game.PlayQuoted("P1", new("FLASH", flash, Targets(first), OptionalCosts: ["ECHO"], RepeatChoices: [new("", Targets(second))]));
        Assert.Single(game.Events(), e => e.Event.Kind == "TRIGGER_QUEUED" && Equals(e.Event.Payload["sourceObjectId"], "LEGEND"));
        await game.Replay();
    }

    // What an earlier execution did is on the table when a later one stops to ask.
    [Fact]
    public async Task AReplacementAskedDuringTheSecondExecutionShowsWhatTheFirstOneDid()
    {
        const string vengeance = "OGN·229/298";
        var state = Put(Put(Create(), "GATE", "SFD·078/221", "P1", "BASE"), "SPELL", vengeance, "P1", "HAND");
        state = OfficialHoldSequenceTests.AddLegend(Put(state, "SAVED", "OGN·219/298", "P1", "BASE"), "OGN·269/298");
        var game = new Driver(state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["SAVED"] = state.CardObjects["SAVED"] with { Power = 5, Tags = [..state.CardObjects["SAVED"].Tags.Append(CardObjectTags.Boon).Order(StringComparer.Ordinal)] } } });
        await game.Act("P1", new ActivateAbilityCommand("GATE", P4ActivatedAbilityCatalog.NextSpellEchoAbilityId, []));
        await game.Top();
        await game.PlayQuoted("P1", new("SPELL", vengeance, ["ALLY"], OptionalCosts: ["ECHO"], RepeatChoices: [new("", ["SAVED"])]));
        await game.Top();
        foreach (var viewer in new[] { "P1", "P2" })
        {
            var shown = game.SnapshotFor(viewer).Table!.Players.Single(player => player.PlayerId == "P1").Zones;
            Assert.Contains("ALLY", shown.Graveyard);
            Assert.DoesNotContain("ALLY", shown.Base);
            Assert.Contains("SAVED", shown.Base);
        }
        await Answer(game, "SETT:SAVED:LEGEND:ANY");
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Graveyard);
        Assert.Contains("SAVED", game.State.PlayerZones["P1"].Base);
        Assert.Contains("SPELL", game.State.PlayerZones["P1"].Graveyard);
        await game.Replay();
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
        await TakeOver(game);
        if (mode is not null) await Remake(game, "第 1 次", "模式 " + mode);
        await Remake(game, "第 1 次", "重选目标 1 为", "（ENEMY）");
        await Answer(game, "CONFIRM");
        await game.Top();
    }

    private static async Task TakeOver(Driver game)
    {
        var id = Assert.Single(game.State.StackItems).StackItemId;
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("MIRROR", RebuttalRulesTests.Card, [id]));
        await game.Top();
        await Answer(game, "PAY:ANY");
    }

    private static Task Remake(Driver game, params string[] label) => Answer(game, RebuttalRulesTests.Option(game.State, label));

    private static Task Answer(Driver game, string option)
    {
        var request = game.State.PendingRuleChoice!.Request;
        return game.Act(request.PlayerId, new PayCostCommand(request.Id, "RULE_REPLACEMENT", [option]));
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
