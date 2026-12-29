using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using Orianna = Riftbound.ConformanceTests.OriannaLegendEquipmentUnitTests;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

// Official CN post-event rulings archived under upstream/2026-12-17/post-event-rulings.
public sealed class PostEventRulingTests
{
    private static async Task Choose(Driver game, string id)
    {
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [id]));
    }

    private static int Might(Driver game, string id) => CurrentPowerTargetTests.Snapshot(game.State)
        .GetProperty("players").GetProperty("P1").GetProperty("objects").GetProperty(id)
        .GetProperty("effectivePower").GetInt32();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Ningbo1MonasteryAndKaisaCanResolveInEitherOrder(bool monasteryFirst)
    {
        var state = ConquestLifecycleRegressionTests.State("RAD·166/167", 0);
        state = Put(state, "UNIT", "OGN·039/298", "P1", "BASE");
        state = Put(state, "P1-MONASTERY-RUNE", "UNL-R01", "P1", "RUNE_DECK");
        var game = new Driver(state);
        await game.Act("P1", new MoveUnitCommand("UNIT", "BASE", "BATTLEFIELD:BF"));
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PassFocusCommand());
        var field = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "BF");
        var unit = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "UNIT");
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: monasteryFirst
            ? [field.TriggerId, unit.TriggerId] : [unit.TriggerId, field.TriggerId]));
        await RadBattlefieldEffectTests.ConfirmMonastery(game);
        Assert.Equal(monasteryFirst ? "BF" : "UNIT", game.State.StackItems[^1].SourceObjectId);
        await game.Top();
        if (monasteryFirst) {
            Assert.Empty(game.State.PlayerZones["P1"].Hand);
            Assert.Contains("P1-MONASTERY-RUNE", game.State.PlayerZones["P1"].Base);
            Assert.True(game.State.CardObjects["P1-MONASTERY-RUNE"].IsExhausted);
            await game.Top();
            Assert.Equal(["DRAW1"], game.State.PlayerZones["P1"].Hand);
        } else {
            Assert.Equal(["DRAW1"], game.State.PlayerZones["P1"].Hand);
            Assert.Contains("P1-MONASTERY-RUNE", game.State.PlayerZones["P1"].RuneDeck);
            await game.Top();
            var hand = Assert.IsType<PendingHandChoiceState>(game.State.PendingHandChoice);
            await game.Act("P1", new ChooseHandCardsCommand(hand.ChoiceId, hand.ChoiceWindow, ["DRAW1"]));
            Assert.Contains("DRAW1", game.State.PlayerZones["P1"].Graveyard);
        }
        Assert.Contains("P1-MONASTERY-RUNE", game.State.PlayerZones["P1"].Base);
        Assert.True(game.State.CardObjects["P1-MONASTERY-RUNE"].IsExhausted);
        await game.Replay();
    }

    [Theory]
    [InlineData("VEN·021")]
    [InlineData("VEN·021a")]
    public async Task Ningbo2BouncedAkaliKeepsMovementEndpointsButLosesEmpowerment(string no)
    {
        var state = Put(Create("OGN·278/298"), "AKALI", no, "P1", "BASE");
        state = Put(state, "TARGET", "OGN·219/298", "P2", "BATTLEFIELD", "BF");
        state = Put(state, "EXTORT", "OGN·095/298", "P2", "HAND");
        state = Put(state, "GUST", "OGN·169/298", "P2", "HAND");
        var game = new Driver(state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["AKALI"] = state.CardObjects["AKALI"] with { IsEmpowered = true },
            ["BF"] = state.CardObjects["BF"] with { ControllerId = "P2" } } });
        await game.Act("P1", new MoveUnitCommand("AKALI", "BASE", "BATTLEFIELD:BF"));
        await Choose(game, "TARGET");
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("EXTORT", "OGN·095/298", ["AKALI"]));
        await game.Top();
        Assert.True(game.State.CardObjects["AKALI"].IsEmpowered);
        Assert.Equal(3, Might(game, "AKALI"));
        if (game.State.PriorityPlayerId == "P1") await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("GUST", "OGN·169/298", ["AKALI"]));
        await game.Top();
        Assert.Contains("AKALI", game.State.PlayerZones["P1"].Hand);
        await game.Top();
        Assert.Equal(1, game.State.CardObjects["TARGET"].Damage);
        await game.Replay();
    }

    [Fact]
    public async Task Ningbo3BothArmorsReturnAtConfirmationAndTheSecondDetachesAtResolution()
    {
        var state = RadUnitEffectTestFixture.Place(Orianna.Position(), "ALLY", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "A", "SFD·064/221", "P1", "BASE");
        state = Put(state, "B", "SFD·064/221", "P1", "BASE");
        var game = new Driver(state);
        await Orianna.BeginMain(game);
        await Orianna.Select(game, "A");
        await Orianna.Pay(game);
        await game.Top();
        await game.Act("P1", new AssembleEquipmentCommand("B", "A", ["ASSEMBLE_BLUE", "RECYCLE_RUNE:RUNE-1"]));
        await game.Top();
        await game.Act("P1", new MoveUnitCommand("A", "BASE", "BATTLEFIELD:BF"));
        Assert.Equal("A", game.State.CardObjects["B"].AttachedToObjectId);
        Assert.All(new[] { "A", "B" }, id => Assert.Equal("BF", game.State.ObjectLocations[id].BattlefieldObjectId));
        await Orianna.NextOwnMain(game);
        await Orianna.Select(game, "B");
        await Orianna.Pay(game);
        Assert.Single(game.State.StackItems);
        Assert.Null(game.State.CardObjects["A"].LegendEquipmentUnit);
        Assert.Null(game.State.CardObjects["B"].LegendEquipmentUnit);
        Assert.Equal("A", game.State.CardObjects["B"].AttachedToObjectId);
        Assert.All(new[] { "A", "B" }, id => Assert.Contains(id, game.State.PlayerZones["P1"].Base));
        await game.Top();
        Assert.DoesNotContain(CardObjectTags.UnitCard, game.State.CardObjects["A"].Tags);
        Assert.Contains(CardObjectTags.UnitCard, game.State.CardObjects["B"].Tags);
        Assert.Null(game.State.CardObjects["B"].AttachedToObjectId);
        Assert.All(new[] { "A", "B" }, id => Assert.Contains(id, game.State.PlayerZones["P1"].Base));
        await game.Replay();
    }

    [Theory]
    [InlineData("OGN·027/298")]
    [InlineData("OGN·027a/298")]
    public async Task Ningbo4ImageCopiesDariusAfterTheSecondCardPlay(string no)
    {
        var state = Put(Create(), "DARIUS", no, "P2", "BASE");
        state = Put(state, "FIRST", "OGN·048/298", "P1", "HAND");
        state = Put(state, "COPY", "UNL-200/219", "P1", "HAND");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("FIRST", "OGN·048/298", []));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("COPY", "UNL-200/219", ["DARIUS"]));
        await game.Top();
        Assert.NotNull(Assert.Single(game.State.StackItems).ReflexiveCopy);
        var image = Assert.Single(game.State.CardObjects.Values, c => c.TokenFactoryCardNo == P6TokenFactoryCatalog.ImageTokenCardNo);
        Assert.NotEqual(no, image.CardNo);
        await game.Top();
        Assert.Empty(game.State.StackItems);
        Assert.Equal(no, game.State.CardObjects[image.ObjectId].CardNo);
        Assert.Equal(5, Might(game, image.ObjectId));
        await game.Replay();
    }

    [Fact]
    public async Task Ningbo5InventorConfirmsOnlyTheModeAndPaysWhenResolving()
    {
        var game = new Driver(Put(Create(), "INVENTOR", "RAD·105/167", "P1", "BASE"));
        await game.Act("P1", new MoveUnitCommand("INVENTOR", "BASE", "BATTLEFIELD:BF"));
        var before = game.State.RunePools["P1"].TotalPower;
        await Choose(game, "PAY_DRAW");
        Assert.Null(game.State.PendingPayment);
        Assert.NotNull(game.State.PriorityPlayerId);
        Assert.Equal(before, game.State.RunePools["P1"].TotalPower);
        await game.Top();
        var payment = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        Assert.Equal("MODE_INSTRUCTION_PAYMENT", payment.Kind);
        Assert.Equal(1, payment.PowerCost);
        var pay = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Enabled && c.Action == CommandTypes.PayCost);
        Assert.Equal("支付结算指令费用", pay.Label);
        Assert.Contains("紫色", Assert.Single(pay.SelectionSteps!).Label);
        Assert.Empty(game.State.PlayerZones["P1"].Hand);
        await game.Act("P1", new PayCostCommand(payment.Id, "RULE_REPLACEMENT", ["PAY"]));
        Assert.Equal(before - 1, game.State.RunePools["P1"].TotalPower);
        Assert.Equal(["P1-D0"], game.State.PlayerZones["P1"].Hand);
        Assert.Empty(game.State.StackItems);
        await game.Replay();
    }

    [Fact]
    public async Task Ningbo5APlayerCanObtainThePurplePowerDuringResolution()
    {
        var state = Put(Create(), "INVENTOR", "RAD·105/167", "P1", "BASE");
        state = Put(state, "PURPLE", "UNL-R05", "P1", "BASE");
        var game = new Driver(state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) {
            ["P1"] = RunePool.Empty } });
        await game.Act("P1", new MoveUnitCommand("INVENTOR", "BASE", "BATTLEFIELD:BF"));
        await Choose(game, "PAY_DRAW");
        await game.Top();
        var payment = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        Assert.DoesNotContain(payment.Options, o => o.Id == "PAY");
        await game.Act("P1", new PayCostCommand(payment.Id, "RULE_REPLACEMENT", ["RECYCLE_RUNE:PURPLE"]));
        Assert.Empty(game.State.PlayerZones["P1"].Hand);
        var funded = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        await game.Act("P1", new PayCostCommand(funded.Id, "RULE_REPLACEMENT", ["PAY"]));
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        Assert.Contains("PURPLE", game.State.PlayerZones["P1"].RuneDeck);
        Assert.Equal(["P1-D0"], game.State.PlayerZones["P1"].Hand);
        await game.Replay();
    }

    [Theory]
    [InlineData("OGN·278/298", false)]
    [InlineData("SFD·216/221", true)]
    public async Task Qingdao1OnlyAnActualFissureReplaySpendsTheHeronDiscount(string field, bool blocked)
    {
        var state = Put(Create(), "OTHER", field, "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "HERON", "VEN·044", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "ROAMER", "SFD·096/221", "P1", "HAND");
        state = Put(state, "ENEMY", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "FISSURE", "VEN·066", "P2", "HAND");
        state = Put(state, "FIRST", "OGN·048/298", "P1", "HAND");
        state = Put(state, "NEXT", "OGN·172/298", "P1", "HAND");
        for (var i = 1; i <= 4; i++) state = Put(state, "R" + i, "UNL-R05", "P1", "BASE");
        state = Put(state, "STANDBY-RUNE", "UNL-R03", "P2", "BASE");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("ROAMER", "SFD·096/221", [], Destination: "BATTLEFIELD:BF"));
        await game.Top();
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new RecycleRuneCommand("STANDBY-RUNE"));
        await game.Act("P2", new HideCardCommand("FISSURE", "VEN·066", "BATTLEFIELD:OTHER", ["STANDBY_A"]));
        await game.Act("P2", new EndTurnCommand());
        await game.TapRunes("P1", ["R1", "R2"]);
        await game.Act("P1", new PlayCardCommand("FIRST", "OGN·048/298", []));
        await game.Top();
        Assert.Equal("HERON", Assert.Single(game.State.StackItems).SourceObjectId);
        await game.Top();
        static bool Discount(string effect) => effect.StartsWith("HERON_NEXT_CARD_COST_REDUCTION:", StringComparison.Ordinal);
        Assert.Single(game.State.UntilEndOfTurnEffects, Discount);
        await game.Act("P1", new MoveUnitCommand("ROAMER", "BATTLEFIELD:BF", "BATTLEFIELD:OTHER", ["ROAM"]));
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PlayCardCommand("FISSURE", "VEN·066", ["ROAMER"]));
        Assert.NotNull(Assert.Single(game.State.StackItems).PlayedFromStandby);
        await game.Top();
        if (blocked) {
            Assert.DoesNotContain(game.PromptFor("P1").Candidates ?? [], c => c.Action == CommandTypes.PlayCard
                && c.Enabled && c.Sources?.Any(s => s.Id == "ROAMER") == true);
            Assert.Null(game.State.PendingEffectPlay);
            Assert.Contains(game.Events(), e => e.Event.Kind == "EFFECT_PLAY_RETURNED");
            Assert.Contains("ROAMER", game.State.PlayerZones["P1"].Banished);
        } else {
            // CN 354.3: being on the chain has not spent the Heron discount.
            Assert.Equal("STACK", game.State.ObjectLocations["ROAMER"].Zone);
            Assert.Equal("BANISHED", Assert.Single(game.State.PendingEffectPlay!.Parent.DeckPlaySequence!.Queue,
                q => q.Card.ObjectId == "ROAMER").OriginZone);
            Assert.Single(game.State.UntilEndOfTurnEffects, Discount);
            Assert.Equal("P1", game.State.PendingEffectPlay!.PlayerId);
            await game.PlayQuoted("P1", new PlayCardCommand("ROAMER", "SFD·096/221", [], Destination: "BATTLEFIELD:OTHER"));
            Assert.Equal("OTHER", game.State.ObjectLocations["ROAMER"].BattlefieldObjectId);
        }
        Assert.Equal(blocked, game.State.UntilEndOfTurnEffects.Any(Discount));
        if (game.State.FocusPlayerId == "P2") await game.Act("P2", new PassFocusCommand());
        await game.TapRunes("P1", ["R3", "R4"]);
        await game.Act("P1", new RecycleRuneCommand("R1", ["R1", "R2"]));
        var before = game.State.RunePools["P1"];
        await game.PlayQuoted("P1", new PlayCardCommand("NEXT", "OGN·172/298", ["ENEMY"]));
        Assert.Equal(blocked ? 0 : 2, before.Mana - game.State.RunePools["P1"].Mana);
        Assert.Equal(blocked ? 0 : 2, before.TotalPower - game.State.RunePools["P1"].TotalPower);
        Assert.DoesNotContain(game.State.UntilEndOfTurnEffects, Discount);
        await game.Top();
        await game.Replay();
    }

    [Fact]
    public async Task Qingdao2VoidGateDoesNotBoostTheUnitsAlphaStrikeDamage()
    {
        var state = Put(Create(), "SOURCE", "OGN·049/298", "P1", "BASE");
        state = Put(state, "TARGET", "OGN·088/298", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "SPELL", "UNL-192/219", "P1", "HAND");
        var game = new Driver(state);
        Assert.Equal("OGN·296/298", game.State.CardObjects["OTHER"].CardNo);
        Assert.Equal(5, Might(game, "SOURCE"));
        await game.Act("P1", new PlayCardCommand("SPELL", "UNL-192/219", ["SOURCE", "TARGET"]));
        await game.Top();
        Assert.Equal(5, game.State.CardObjects["TARGET"].Damage);
        await game.Replay();
    }
}
