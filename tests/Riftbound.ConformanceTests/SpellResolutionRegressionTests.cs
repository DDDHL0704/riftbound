using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class SpellResolutionRegressionTests
{
    private static MatchState WithGold(MatchState state)
    {
        Assert.True(P6TokenFactoryCatalog.TryGetByCardNo("UNL·T05", out var factory));
        return SandSoldierEmbeddedReadyTests.AddBase(state,
            factory.CreateObject("GOLD", "P1", "P1"));
    }

    [Fact]
    public async Task RiseCountsTheSwordButNotTheGold()
    {
        var state = Put(WithGold(Create()), "SWORD", "SFD·022/221", "P1", "BASE");
        var game = new Driver(Put(state, "SPELL", "SFD·198/221", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("SPELL", "SFD·198/221", []));
        await game.Top();
        await game.PlaceTokensInBase();
        var soldier = Assert.Single(game.State.CardObjects.Values, c => c.TokenFactoryCardNo == "SFD·T02");
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [soldier.ObjectId]));
        await game.Top();
        Assert.False(game.State.CardObjects[soldier.ObjectId].IsExhausted);
        await game.Replay();
    }

    [Theory]
    [InlineData("ENEMY")]
    [InlineData("ALLY")]
    [InlineData("PREVENT")]
    public async Task LastBreathReadiesIndependentlyAndTheFriendlyUnitDealsTheDamage(string response)
    {
        var state = RadUnitEffectTestFixture.Place(Create(), "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "SPELL", "OGN·260/298", "P1", "HAND");
        var player = response == "ENEMY" ? "P2" : "P1";
        var no = response == "PREVENT" ? "OGN·145/298" : "OGN·104/298";
        state = Put(state, "RESPONSE", no, player, "HAND");
        var game = new Driver(state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["ALLY"] = state.CardObjects["ALLY"] with { IsExhausted = true } } });
        await game.Act("P1", new PlayCardCommand("SPELL", "OGN·260/298", ["ALLY", "ENEMY"]));
        if (player == "P2") await game.Act("P1", new PassPriorityCommand());
        await game.Act(player, new PlayCardCommand("RESPONSE", no, response == "PREVENT" ? [] : [response]));
        await game.Top();
        await game.Top();
        if (response != "ALLY") Assert.False(game.State.CardObjects["ALLY"].IsExhausted);
        if (response == "PREVENT")
        {
            Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Graveyard);
            var damage = Assert.Single(game.Events(), e => e.Event.Kind == "DAMAGE_APPLIED").Event.Payload;
            Assert.Equal("ALLY", damage["damageSourceObjectId"]);
            Assert.Equal(4, damage["damage"]);
        }
        else
        {
            Assert.Contains(response, game.State.PlayerZones[player].Hand);
            Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "DAMAGE_APPLIED");
        }
        await game.Replay();
    }

    [Fact]
    public async Task HostileTakeoverChangesSidesBeforeTheWardenChecksReadiness()
    {
        var state = Put(Create("OGN·275/298"), "WARDEN", "OGN·070/298", "P1", "BATTLEFIELD", "BF");
        state = RadUnitEffectTestFixture.Place(state, "ENEMY", "P2", "BATTLEFIELD", "BF");
        state = Put(state, "SPELL", "SFD·202/221", "P1", "HAND");
        var game = new Driver(state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["ENEMY"] = state.CardObjects["ENEMY"] with { IsExhausted = true } } });
        await game.Act("P1", new PlayCardCommand("SPELL", "SFD·202/221", ["ENEMY"]));
        await game.Top();
        Assert.Equal("P1", game.State.CardObjects["ENEMY"].ControllerId);
        Assert.False(game.State.CardObjects["ENEMY"].IsExhausted);
        Assert.Equal(["UNIT_CONTROL_GAINED", "UNIT_READIED"], game.Events().Select(e => e.Event.Kind)
            .Where(kind => kind is "UNIT_CONTROL_GAINED" or "UNIT_READIED"));
        await game.Replay();
    }

    [Theory]
    [InlineData("P1", 2)]
    [InlineData("P2", 1)]
    public async Task BloodMoneyReadsTheSurvivingRecalledUnit(string controller, int count)
    {
        var state = Put(Create(), "TARGET", "OGN·010/298", controller, "BATTLEFIELD", controller == "P1" ? "BF" : "OTHER");
        state = Put(state, "GLASS", "OGN·077/298", controller, "BASE");
        var game = new Driver(Put(state, "SPELL", "SFD·162/221", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("SPELL", "SFD·162/221", ["TARGET"]));
        await game.Top();
        Assert.Contains("GLASS", game.State.PlayerZones[controller].Graveyard);
        Assert.Contains("TARGET", game.State.PlayerZones[controller].Base);
        var gold = game.State.CardObjects.Values.Where(c => c.TokenFactoryCardNo is { } no
            && P6TokenFactoryCatalog.TryGetByCardNo(no, out var token) && token.TokenFamilyName == "金币").ToArray();
        Assert.Equal(count, gold.Length);
        Assert.All(gold, c => { Assert.Contains(c.ObjectId, game.State.PlayerZones["P1"].Base); Assert.True(c.IsExhausted); });
        await game.Replay();
    }

    [Fact]
    public async Task BloodMoneyHasNoRecipientInformationAfterSmiteBanishesTheUnit()
    {
        var state = Put(Create(), "TARGET", "OGN·010/298", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "PREVENT", "OGN·145/298", "P1", "HAND");
        state = Put(state, "SMITE", "UNL-007/219", "P1", "HAND");
        var game = new Driver(Put(state, "SPELL", "SFD·162/221", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("SMITE", "UNL-007/219", ["TARGET"]));
        await game.Act("P1", new PlayCardCommand("PREVENT", "OGN·145/298", []));
        await game.Top();
        await game.Top();
        Assert.Equal(0, game.State.CardObjects["TARGET"].Damage);
        await game.Act("P1", new PlayCardCommand("SPELL", "SFD·162/221", ["TARGET"]));
        await game.Top();
        Assert.Contains("TARGET", game.State.PlayerZones["P2"].Banished);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "EQUIPMENT_TOKEN_CREATED");
        await game.Replay();
    }

    [Fact]
    public async Task CruelRevivalCannotReadADestroyedUnitsCostAfterHourglass()
    {
        var state = OfficialUnitRevivalTests.Position("UNL-142/219", "OGN·010/298") with { Tick = 0 };
        var game = new Driver(Put(state, "GLASS", "OGN·077/298", "P1", "BASE"));
        await game.Act("P1", new PlayCardCommand("C", "UNL-142/219", ["G"], OptionalCosts: ["DESTROY_FRIENDLY_UNIT:ALLY"]));
        Assert.Contains("GLASS", game.State.PlayerZones["P1"].Graveyard);
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Base);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Null(game.State.PendingEffectPlay);
        Assert.Contains("G", game.State.PlayerZones["P1"].Graveyard);
        Assert.Contains("C", game.State.PlayerZones["P1"].Graveyard);
        await game.Replay();
    }

    internal static async Task ChooseDiscard(Driver game, string id)
        => await game.Act(game.State.PendingRuleChoice!.Request.PlayerId, DiscardChoice(game.State, id));

    internal static PayCostCommand DiscardChoice(MatchState state, string id)
    {
        var request = Assert.IsType<RuleChoiceContinuation>(state.PendingRuleChoice).Request;
        Assert.Equal("PRIVATE_HAND_DISCARD", request.Kind);
        var option = Assert.Single(request.Options, o => o.ObjectIds?.Contains(id) == true);
        return new(request.Id, "RULE_REPLACEMENT", [option.Id]);
    }

    private static MatchState PleasurePosition()
    {
        var state = Put(Create(), "OTHER", "OGN·278/298", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "ENEMY", "OGN·082/298", "P2", "BATTLEFIELD", "OTHER");
        return Put(state, "SPELL", "OGN·008/298", "P1", "HAND");
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task SinfulPleasureUsesTheCardActuallyDiscardedAfterResponses(bool respond)
    {
        var state = Put(PleasurePosition(), "SPARE", "OGN·010/298", "P1", "HAND");
        state = Put(state, "RETURN", "OGN·104/298", "P1", "HAND");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("SPELL", "OGN·008/298", ["ENEMY"]));
        Assert.Equal(["ENEMY"], Assert.Single(game.State.StackItems).TargetObjectIds);
        if (respond)
        {
            await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["ALLY"]));
            await game.Top();
        }
        await game.Top();
        await game.ColdCheckpoint();
        var choice = game.State.PendingRuleChoice!.Request;
        Assert.Equal("P1", choice.PlayerId);
        Assert.Equal(respond ? new[] { "ALLY", "SPARE" } : ["RETURN", "SPARE"],
            choice.Options.SelectMany(o => o.ObjectIds!).Order());
        await ChooseDiscard(game, "SPARE");
        Assert.Contains("SPARE", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(2, game.State.CardObjects["ENEMY"].Damage);
        await game.Replay();
    }

    [Fact]
    public async Task EchoSinfulPleasureChoosesFromTheRemainingHandForEachExecution()
    {
        var state = Put(PleasurePosition(), "FIRST", "OGN·010/298", "P1", "HAND");
        state = Put(state, "SECOND", "OGN·219/298", "P1", "HAND");
        var game = new Driver(state with { UntilEndOfTurnEffects = [EchoCostRules.GrantPrefix + "P1"] });
        await game.Act("P1", new PlayCardCommand("SPELL", "OGN·008/298", ["ENEMY"],
            OptionalCosts: ["ECHO"], RepeatChoices: [new("", ["ENEMY"])]));
        await game.Top();
        await ChooseDiscard(game, "FIRST");
        await game.ColdCheckpoint();
        Assert.Single(game.State.PendingRuleChoice!.Request.Options);
        await ChooseDiscard(game, "SECOND");
        Assert.Equal([2, 4], game.Events().Where(e => e.Event.Kind == "DAMAGE_APPLIED")
            .Select(e => Convert.ToInt32(e.Event.Payload["damage"])));
        Assert.Equal(6, game.State.CardObjects["ENEMY"].Damage);
        Assert.Empty(game.State.PlayerZones["P1"].Hand);
        await game.Replay();
    }

    // CN 715 / 359.3.e.14.b: a discarded zero-cost card gives Annie 0 damage to add to; an empty hand gives nothing.
    [Theory, InlineData(true, 1), InlineData(false, 0)]
    public async Task SinfulPleasureReceivesDamageBonusesOnlyWhenACardWasDiscarded(bool hasSeal, int damage)
    {
        var state = CurrentControllerDamageBonusTests.Annie(PleasurePosition(), "P1");
        if (hasSeal) state = Put(state, "SEAL", "OGN·040/298", "P1", "HAND");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("SPELL", "OGN·008/298", ["ENEMY"]));
        await game.Top();
        if (hasSeal) await ChooseDiscard(game, "SEAL");
        Assert.Equal(hasSeal ? ["SEAL", "SPELL"] : ["SPELL"], game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(damage, game.State.CardObjects["ENEMY"].Damage);
        await game.Replay();
    }

    [Fact]
    public async Task SinfulPleasureDoesNotDamageTheChompersPlayedInsteadOfDiscarding()
    {
        var state = Put(PleasurePosition(), "GRENADE", "OGN·006/298", "P1", "HAND");
        state = CurrentControllerDamageBonusTests.Annie(state, "P1");
        var game = new Driver(state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) {
            ["P1"] = new(10, 0, new Dictionary<string, int> { [RuneTrait.Red] = 2 }) } });
        await game.Act("P1", new PlayCardCommand("SPELL", "OGN·008/298", ["ENEMY"]));
        await game.Top();
        await ChooseDiscard(game, "GRENADE");
        var choice = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        await game.Act("P1", new PayCostCommand(choice.Request.Id, "RULE_REPLACEMENT", ["PAY_RED"]));
        await game.PlaceTokensInBase();
        Assert.Equal(0, game.State.CardObjects["ENEMY"].Damage);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind is "CARD_DISCARDED" or "DAMAGE_APPLIED");
        Assert.Contains("GRENADE", game.State.PlayerZones["P1"].Base);
        Assert.Equal(0, game.State.CardObjects["GRENADE"].Damage);
        await game.Replay();
    }

    // CN 359.3.e.14.b / 370.1.a.1: a card banished instead was never discarded, so it has no mana cost to deal.
    [Fact]
    public async Task SinfulPleasureDealsNothingWhenEndlessHoardBanishesTheDiscard()
    {
        var state = CurrentControllerDamageBonusTests.Annie(PleasurePosition(), "P1");
        state = Put(Put(state, "HOARD", "VEN·022", "P1", "BASE"), "SPARE", "OGN·010/298", "P1", "HAND");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("SPELL", "OGN·008/298", ["ENEMY"]));
        await game.Top();
        await ChooseDiscard(game, "SPARE");
        Assert.Equal(["SPARE", "SPELL"], game.State.PlayerZones["P1"].Banished);
        Assert.Equal(0, game.State.CardObjects["ENEMY"].Damage);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind is "CARD_DISCARDED" or "DAMAGE_APPLIED");
        await game.Replay();
    }

    [Fact]
    public async Task MoonsilverGiftDiscardsFromTheHandLeftAfterResponses()
    {
        var state = Put(Put(Create(), "SPELL", "UNL-125/219", "P1", "HAND"), "SPARE", "OGN·010/298", "P1", "HAND");
        var game = new Driver(Put(state, "RETURN", "OGN·104/298", "P1", "HAND"));
        await Reject(game.State, "P1", new PlayCardCommand("SPELL", "UNL-125/219", ["SPARE"]));
        await game.PlayQuoted("P1", new("SPELL", "UNL-125/219", []));
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["ALLY"]));
        await game.Top();
        await game.Top();
        await ChooseDiscard(game, "ALLY");
        Assert.Equal(["RETURN", "ALLY", "SPELL"], game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(["SPARE", "P1-D0", "P1-D1"], game.State.PlayerZones["P1"].Hand);
        await game.Replay();
    }

    [Fact]
    public async Task EchoMoonsilverGiftMayDiscardACardDrawnByItsFirstExecution()
    {
        var state = Put(Put(Create(), "SPELL", "UNL-125/219", "P1", "HAND"), "SPARE", "OGN·010/298", "P1", "HAND");
        var game = new Driver(state with { UntilEndOfTurnEffects = [EchoCostRules.GrantPrefix + "P1"] });
        await game.Act("P1", new PlayCardCommand("SPELL", "UNL-125/219", [], OptionalCosts: ["ECHO"]));
        await game.Top();
        await ChooseDiscard(game, "SPARE");
        await game.ColdCheckpoint();
        Assert.Equal(["P1-D0", "P1-D1"], game.State.PendingRuleChoice!.Request.Options.SelectMany(o => o.ObjectIds!).Order());
        await ChooseDiscard(game, "P1-D1");
        Assert.Equal(["SPARE", "P1-D1", "SPELL"], game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(["P1-D0", "P1-D2", "P1-D3"], game.State.PlayerZones["P1"].Hand);
        await game.Replay();
    }

    [Fact]
    public async Task OfferDoesNotCreateGoldForTheCasterWhenTheEquipmentWasSpentInResponse()
    {
        var game = new Driver(Put(WithGold(Create()), "SPELL", "RAD·101/167", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("SPELL", "RAD·101/167", ["GOLD"]));
        await game.Act("P1", new ActivateAbilityCommand("GOLD", P4ActivatedAbilityCatalog.GoldTokenUnlResourceAbilityId, []));
        Assert.DoesNotContain("GOLD", game.State.PlayerZones["P1"].Base);
        await game.Top();
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "EQUIPMENT_TOKEN_CREATED");
        Assert.DoesNotContain(game.State.CardObjects.Values, c => c.TokenFactoryCardNo != null);
        await game.Replay();
    }

    [Fact]
    public async Task SwapExchangesNegativeMightBeforeTheDisplayFloor()
    {
        var state = Put(Create(), "A", "OGN·068/298", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "B", "OGN·068/298", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "MOON", "UNL-063/219", "P1", "HAND");
        var game = new Driver(Put(state, "SWAP", "SFD·145/221", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("MOON", "UNL-063/219", ["A"]));
        await game.Top();
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, []));
        Assert.Equal(-4, game.State.CardObjects["A"].UntilEndOfTurnPowerModifier);
        await game.Act("P1", new PlayCardCommand("SWAP", "SFD·145/221", ["A", "B"]));
        await game.Top();
        Assert.Equal(3, CoreRuleEngine.ResolveCurrentFieldUnitPower(game.State, game.State.CardObjects["A"]));
        Assert.Equal(-4, game.State.CardObjects["B"].UntilEndOfTurnPowerModifier);
        Assert.Equal(0, CoreRuleEngine.ResolveCurrentFieldUnitPower(game.State, game.State.CardObjects["B"]));
        Assert.Equal(0, game.State.CardObjects["A"].UntilEndOfTurnPowerModifier);
        Assert.Equal(2, game.State.CardObjects["A"].UntilEndOfTurnPowerModifiers.Count);
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal("P2", game.State.TurnPlayerId);
        Assert.Empty(game.State.CardObjects["A"].UntilEndOfTurnPowerModifiers);
        Assert.Empty(game.State.CardObjects["B"].UntilEndOfTurnPowerModifiers);
        await game.Replay();
    }

    [Fact]
    public async Task EchoShatteredFireQueuesOneDrawForEachLethalExecution()
    {
        var state = Put(Create("OGN·278/298"), "A", "OGN·010/298", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "B", "OGN·010/298", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "SPELL", "OGN·005/298", "P1", "HAND");
        var game = new Driver(state with { UntilEndOfTurnEffects = [EchoCostRules.GrantPrefix + "P1"] });
        await game.Act("P1", new PlayCardCommand("SPELL", "OGN·005/298", ["A"],
            OptionalCosts: ["ECHO"], RepeatChoices: [new("", ["B"])]));
        await game.Top();
        Assert.Contains("A", game.State.PlayerZones["P1"].Graveyard);
        Assert.Contains("B", game.State.PlayerZones["P1"].Graveyard);
        Assert.Empty(game.State.PlayerZones["P1"].Hand);
        Assert.Equal([0, 1], game.State.TriggerQueue.Select(t => t.UnitEvent!.SpellInstruction!.ExecutionIndex).Order());
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: CoreRuleEngine.TriggerResolutionOrderIds(game.State)));
        await game.Top();
        Assert.Single(game.State.PlayerZones["P1"].Hand);
        await game.Top();
        Assert.Equal(2, game.State.PlayerZones["P1"].Hand.Count);
        await game.Replay();
    }
}
