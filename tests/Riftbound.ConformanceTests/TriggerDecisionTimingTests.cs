using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

// CN 383.2.a.1: a trigger tests its condition once, when the event happens.
// CN 359.3.e.12 / 359.3.f.2: "here" and current might are read when the instruction is carried out.
// A skill whose price was declined never triggered, so it named nobody.
public sealed class TriggerDecisionTimingTests
{
    private const string Vanilla = "OGN·219/298";
    private const string Return = "OGN·104/298", Blink = "OGS·011/024";
    private const string Rune = "UNL-R01", Reply = "OGN·048/298", Revive = "UNL-142/219";

    private static MatchState Change(MatchState state, string id, Func<CardObjectState, CardObjectState> change)
        => state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            [id] = change(state.CardObjects[id]) } };

    private static async Task Respond(Driver game, string player, GameCommand command)
    {
        while (game.State.PriorityPlayerId != player)
            await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        await game.Act(player, command);
    }

    private static Task Name(Driver game, string target)
    {
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("P1", choice.PlayerId);
        return game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [target]));
    }

    [Fact]
    public async Task TryndameresExtraPointWaitsForResponsesOnTheChain()
    {
        var state = Put(Create("OGN·280/298"), "TRYNDAMERE", "OGN·034/298", "P1", "BASE");
        state = Put(state, "OTHER", "OGN·280/298", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "DEFENDER", "OGN·175/298", "P2", "BATTLEFIELD", "BF");
        state = Put(state, "RETURN", Return, "P1", "HAND");
        var game = new Driver(Change(state, "BF", c => c with { ControllerId = "P2" }));
        await game.Act("P1", new MoveUnitCommand("TRYNDAMERE", "BASE", "BATTLEFIELD:BF", []));
        for (var step = 0; step < 40 && game.Events().All(e => e.Event.Kind != "BATTLEFIELD_CONQUERED"); step++)
        {
            var prompts = ResolutionResult.BuildPrompts(game.State);
            ActionPromptDto? Enabled(string action) => prompts.Values.FirstOrDefault(p => p.EnabledActions().Contains(action));
            if (Enabled(CommandTypes.AssignCombatDamage) is { } assignment)
                await game.Act(assignment.PlayerId, new AssignCombatDamageCommand(game.State.BattleState.BattleId!,
                    "BF", CombatTestDriver.Assignments(assignment)));
            else if (game.State.PriorityPlayerId is { } priority) await game.Act(priority, new PassPriorityCommand());
            else if (game.State.FocusPlayerId is { } focus) await game.Act(focus, new PassFocusCommand());
            else await game.Act("P1", new DeclareBattleCommand("BF", ["TRYNDAMERE"], ["DEFENDER"], ["COMBAT_ASSIGNMENT"]));
        }
        Assert.Equal(1, game.State.PlayerScores["P1"]);
        Assert.Equal("TRYNDAMERE", Assert.Single(game.State.StackItems).SourceObjectId);
        await Respond(game, "P1", new PlayCardCommand("RETURN", Return, ["TRYNDAMERE"])); await game.Top();
        Assert.Contains("TRYNDAMERE", game.State.PlayerZones["P1"].Hand);
        Assert.Equal(1, game.State.PlayerScores["P1"]);
        await game.Top();
        Assert.Equal(2, game.State.PlayerScores["P1"]); Assert.Empty(game.State.StackItems); await game.Replay();
    }

    [Fact]
    public async Task GrandPlazaStillWinsAfterAUnitLeavesInResponse()
    {
        var state = OfficialHoldSequenceTests.State("OGN·293/298");
        for (var i = 0; i < 7; i++) state = OfficialHoldSequenceTests.AddUnit(state, "U" + i, "SFD·125/221", "F", "P1");
        var game = new Driver(Put(state, "RETURN", Return, "P1", "HAND"));
        await game.Act("P1", new PassPriorityCommand());
        await Respond(game, "P1", new PlayCardCommand("RETURN", Return, ["U0"])); await game.Top();
        Assert.Contains("U0", game.State.PlayerZones["P1"].Hand); Assert.Null(game.State.WinnerPlayerId);
        await game.Top();
        Assert.Equal("P1", game.State.WinnerPlayerId); await game.Replay();
    }

    [Fact]
    public async Task CosmicVistaStillScoresAfterARuneGoesBackToTheDeckInResponse()
    {
        var state = OfficialHoldSequenceTests.State("RAD·160/167");
        string[] deck = ["R1", "R2", "R3"];
        state = state with {
            PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
                ["P1"] = state.PlayerZones["P1"] with { RuneDeck = [] } },
            CardObjects = state.CardObjects.Where(p => !deck.Contains(p.Key)).ToDictionary(),
            ObjectLocations = state.ObjectLocations.Where(p => !deck.Contains(p.Key)).ToDictionary() };
        var game = new Driver(Put(state, "RUNE", Rune, "P1", "BASE"));
        await game.Act("P1", new PassPriorityCommand());
        Assert.Equal(1, game.State.PlayerScores["P1"]); Assert.Single(game.State.StackItems);
        await game.Act("P1", new RecycleRuneCommand("RUNE"));
        Assert.Equal(new[] { "RUNE" }, game.State.PlayerZones["P1"].RuneDeck);
        await game.Top();
        Assert.Equal(2, game.State.PlayerScores["P1"]); await game.Replay();
    }

    // CN 323.1: the cleanup after the skill decides and announces a win by points.
    [Fact]
    public async Task TheWinningPointOfAHoldSkillIsAnnounced()
    {
        var state = OfficialHoldSequenceTests.AddUnit(OfficialHoldSequenceTests.State("OGN·297/298"), "AHRI", "OGN·066/298", "F", "P1");
        var game = new Driver(state with { PlayerScores = new Dictionary<string, int> { ["P1"] = 6, ["P2"] = 7 } });
        await game.Act("P1", new PassPriorityCommand());
        Assert.Equal(7, game.State.PlayerScores["P1"]); await game.Top();
        Assert.Equal(8, game.State.PlayerScores["P1"]); Assert.Equal("P1", game.State.WinnerPlayerId);
        Assert.Single(game.Events(), e => e.Event.Kind == "MATCH_WON"); await game.Replay();
    }

    // CN 474: winning by points takes a lead. Tianna keeps both the hold and the skill from breaking the tie.
    [Fact]
    public async Task AScoringSkillThatResolvesAtEightAllDecidesNothing()
    {
        var state = OfficialHoldSequenceTests.AddUnit(OfficialHoldSequenceTests.State("OGN·297/298"), "AHRI", "OGN·066/298", "F", "P1");
        state = OfficialHoldSequenceTests.AddUnit(state, "TIANNA", "SFD·060/221", "OTHER", "P2");
        var game = new Driver(state with { PlayerScores = new Dictionary<string, int> { ["P1"] = 8, ["P2"] = 8 } });
        await game.Act("P1", new PassPriorityCommand());
        Assert.Equal("AHRI", Assert.Single(game.State.StackItems).SourceObjectId); await game.Top();
        Assert.All(game.State.PlayerScores.Values, score => Assert.Equal(8, score)); Assert.Null(game.State.WinnerPlayerId);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "MATCH_WON"); await game.Replay();
    }

    [Fact]
    public async Task EclipseDragonCountsItsControllersRunesOnlyWhenItMoves()
    {
        var state = Put(Create(), "DRAGON", "VEN·016", "P1", "BASE");
        for (var i = 0; i < 4; i++) state = Put(state, "RUNE" + i, Rune, "P1", "BASE");
        state = Put(Put(state, "FIFTH", Rune, "P1", "RUNE_DECK"), "RETURN", Return, "P1", "HAND");
        var game = new Driver(state);
        await game.Act("P1", new MoveUnitCommand("DRAGON", "BASE", "BATTLEFIELD:BF", []));
        await Respond(game, "P1", new PlayCardCommand("RETURN", Return, ["ALLY"])); await game.Top();
        Assert.Contains("FIFTH", game.State.PlayerZones["P1"].Base);
        await game.Top();
        Assert.Contains("P1-D0", game.State.PlayerZones["P1"].Hand); await game.Replay();
    }

    [Theory]
    [InlineData("UNL-065/219", true)] [InlineData("UNL-065/219", false)]
    [InlineData("UNL-137/219", true)] [InlineData("UNL-137/219", false)]
    public async Task ThePriceAndTheWardOfTheNamedUnitAreOnePayment(string card, bool pay)
    {
        var state = Put(AttackDamageDistributionTests.Position(card), "HOST", card, "P1", "BASE");
        // The ward keyword becomes a tag when the unit is played.
        Assert.True(CardBehaviorRegistry.TryGetByCardNo("OGN·013/298", out var ward));
        state = Change(Put(state, "ENEMY1", ward.CardNo, "P2", "BATTLEFIELD", "F"), "ENEMY1", c => c with {
            Tags = c.Tags.Union(ward.SourceUnitTags.Split('|')).Order(StringComparer.Ordinal).ToArray() });
        var game = new Driver(OfficialHoldSequenceTests.AddLegend(state, "SFD·199/221"));
        await game.Act("P1", new MoveUnitCommand("HOST", "BASE", "BATTLEFIELD:F", []));
        await Name(game, "ENEMY1");
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        Assert.Equal((1, 1), (payment.ManaCost, payment.PowerCost));
        Assert.Equal("支付 1 法力 + 1 符能", ResolutionResult.BuildPrompts(game.State)["P1"].Candidates!
            .Single(c => c.Action == CommandTypes.PayCost).SelectionSteps!.Single().Choices.Single(c => c.Id == "PAY").Label);
        await IreliaTargetSelectionTriggerTests.Pay(game, pay);
        Assert.Null(game.State.PendingPayment);
        Assert.Equal(pay ? (19, 19) : (20, 20), (game.State.RunePools["P1"].Mana, game.State.RunePools["P1"].Power));
        // The explorer only counts an enemy that was really chosen.
        Assert.Equal(pay, game.State.UntilEndOfTurnEffects.Contains("EZREAL_ENEMY_TARGETS_THIS_TURN:P1:1"));
        Assert.Equal(pay ? 1 : 0, game.State.StackItems.Count);
        if (pay) await game.Top();
        var hit = card == "UNL-065/219" ? game.State.CardObjects["ENEMY1"].Power == 1
            : game.State.PlayerZones["P2"].Base.Contains("ENEMY1");
        Assert.Equal(pay, hit); await game.Replay();
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task OnlyAPaidArcherMakesItsFriendlyUnitATarget(bool pay)
    {
        var state = Put(AttackDamageDistributionTests.Position("UNL-065/219"), "HOST", "UNL-065/219", "P1", "BASE");
        var game = new Driver(Put(state, "WHEEL", "SFD·144/221", "P1", "BASE"));
        await game.Act("P1", new MoveUnitCommand("HOST", "BASE", "BATTLEFIELD:F", []));
        await Name(game, "HOST"); await IreliaTargetSelectionTriggerTests.Pay(game, pay);
        if (!pay) Assert.Empty(game.State.StackItems);
        else
        {
            var wheel = Assert.Single(game.State.StackItems, i => i.StackItemId == game.State.PendingPayment!.ResolvingStackItemId);
            Assert.Equal("WHEEL", wheel.SourceObjectId);
            await IreliaTargetSelectionTriggerTests.Pay(game); await game.Top(); await game.Top();
        }
        Assert.Null(game.State.PendingPayment);
        Assert.Equal(pay, game.State.PlayerZones["P1"].Hand.Contains("D0"));
        Assert.Equal(pay ? 1 : 2, game.State.CardObjects["HOST"].Power); await game.Replay();
    }

    [Fact]
    public async Task AnEquipmentSpentWhileItsPriceIsOpenLeavesNothingToPayFor()
    {
        Assert.True(P6TokenFactoryCatalog.TryGetByCardNo("UNL·T05", out var gold));
        var state = Put(OriannaLegendEquipmentUnitTests.Position(), "GOLD", "SFD·033/221", "P1", "BASE");
        var game = new Driver(Change(state, "GOLD", _ => gold.CreateObject("GOLD", "P1", "P1")));
        await OriannaLegendEquipmentUnitTests.BeginMain(game);
        await OriannaLegendEquipmentUnitTests.Select(game, "GOLD");
        await game.Act("P1", new ActivateAbilityCommand("GOLD", P4ActivatedAbilityCatalog.GoldTokenUnlResourceAbilityId, []));
        Assert.DoesNotContain("GOLD", game.State.PlayerZones["P1"].Base);
        await OriannaLegendEquipmentUnitTests.Pay(game);
        Assert.Equal(1, game.State.RunePools["P1"].Mana);
        Assert.Null(game.State.PendingPayment); Assert.Empty(game.State.StackItems); await game.Replay();
    }

    [Theory, InlineData("SFD·163/221"), InlineData(Blink)]
    public async Task AnnouncerBoonsTheUnitsWhereItIsWhenItsSkillResolves(string response)
    {
        var state = Put(OfficialHoldSequenceTests.State("OGN·297/298"), "ANNOUNCER", "UNL-043/219", "P1", "BATTLEFIELD", "F");
        state = Put(Put(state, "HELD", Vanilla, "P1", "BATTLEFIELD", "F"), "HOME", Vanilla, "P1", "BASE");
        var game = new Driver(Put(state, "RESPONSE", response, "P1", "HAND"));
        await game.Act("P1", new PassPriorityCommand());
        await Respond(game, "P1", new PlayCardCommand("RESPONSE", response, response == Blink ? ["ANNOUNCER"] : ["ANNOUNCER", "HOME"]));
        await game.Top(); await game.Top();
        Assert.Equal(response == Blink ? new[] { "ANNOUNCER", "HOME" } : [], game.State.CardObjects.Values
            .Where(c => c.Tags.Contains(CardObjectTags.Boon)).Select(c => c.ObjectId).Order(StringComparer.Ordinal));
        await game.Replay();
    }

    [Fact]
    public async Task DameRisesFromHerRealMightWhenItIsBelowZero()
    {
        var state = Put(Put(Create(), "DAME", "VEN·079", "P1", "BASE"), "MOON", "UNL-066/219", "P1", "HAND");
        state = Change(Put(state, "DEFENDER", Vanilla, "P2", "BATTLEFIELD", "BF"), "BF", c => c with { ControllerId = "P2" });
        var game = new Driver(Change(state, "DAME", c => c with { IsEmpowered = true }));
        await game.Act("P1", new PlayCardCommand("MOON", "UNL-066/219", ["DAME"])); await game.Top();
        Assert.Equal(-5, game.State.CardObjects["DAME"].Power);
        await game.Act("P1", new MoveUnitCommand("DAME", "BASE", "BATTLEFIELD:BF", []));
        await Name(game, "DEFENDER"); await game.Top();
        Assert.Equal(5, game.State.CardObjects["DAME"].Power); await game.Replay();
    }

    // CN 143.2.c.1: might below zero is lowered from its real value.
    [Fact]
    public async Task AnArcherLowersAUnitThatAlreadyHasNoMightLeft()
    {
        var state = Put(AttackDamageDistributionTests.Position("UNL-065/219"), "HOST", "UNL-065/219", "P1", "BASE");
        var game = new Driver(Put(state, "MOON", "UNL-066/219", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("MOON", "UNL-066/219", ["ENEMY1"])); await game.Top();
        Assert.Equal(-7, game.State.CardObjects["ENEMY1"].Power);
        await game.Act("P1", new MoveUnitCommand("HOST", "BASE", "BATTLEFIELD:F", []));
        await Name(game, "ENEMY1"); await IreliaTargetSelectionTriggerTests.Pay(game); await game.Top();
        Assert.Equal(-8, game.State.CardObjects["ENEMY1"].Power); await game.Replay();
    }

    // CN 753.3: the unit destroyed for the original play still limits the choices of whoever takes the spell over,
    // even when it was a token that has ceased to exist.
    [Theory, InlineData("OGN·080/298", "ALLY"), InlineData("VEN·152", "ALLY"), InlineData("OGN·080/298", "COPY-TOKEN-001")]
    public async Task ATakenOverRevivalStaysWithinTheDestroyedUnitsCost(string takeover, string destroyed)
    {
        var state = Put(Put(Create(), "REVIVE", Revive, "P1", "HAND"), "GRAVE", Vanilla, "P1", "GRAVEYARD");
        state = Put(Put(state, "CHEAP", "OGN·096/298", "P2", "GRAVEYARD"), "DEAR", "OGN·001/298", "P2", "GRAVEYARD");
        state = Put(Put(state, "COLOURED", "UNL-137/219", "P2", "GRAVEYARD"), "COPY", "UNL-200/219", "P1", "HAND");
        var game = new Driver(Put(state, "TAKEOVER", takeover, "P2", "HAND"));
        await game.Act("P1", new PlayCardCommand("COPY", "UNL-200/219", ["ALLY"]));
        while (game.State.StackItems.Count > 0) await game.Top();
        await game.Act("P1", new PlayCardCommand("REVIVE", Revive, ["GRAVE"], OptionalCosts: ["DESTROY_FRIENDLY_UNIT:" + destroyed]));
        await Respond(game, "P2", new PlayCardCommand("TAKEOVER", takeover, [Assert.Single(game.State.StackItems).StackItemId]));
        await game.Top();
        if (takeover == "VEN·152") await Answer("PAY:ANY");
        var remake = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        Assert.Equal(("P2", "SPELL_CHOICE_REMAKE"), (remake.PlayerId, remake.Kind));
        Assert.DoesNotContain(remake.Options, o => o.ObjectIds?.Any(id => id is "DEAR" or "COLOURED") == true);
        await Answer(Assert.Single(remake.Options, o => o.ObjectIds?.Contains("CHEAP") == true).Id);
        await Answer("CONFIRM"); await game.Top();
        await game.Act("P2", new PlayCardCommand("CHEAP", "OGN·096/298", []));
        Assert.Contains("CHEAP", game.State.PlayerZones["P2"].Base); await game.Replay();

        Task Answer(string id) => game.Act("P2", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", [id]));
    }

    // With nothing cheap enough in the new controller's graveyard there is no other choice to make.
    [Theory, InlineData("OGN·080/298"), InlineData("VEN·152")]
    public async Task ATakenOverRevivalWithNothingCheapEnoughOffersNoNewChoice(string takeover)
    {
        var state = Put(Put(Create(), "REVIVE", Revive, "P1", "HAND"), "GRAVE", Vanilla, "P1", "GRAVEYARD");
        state = Put(Put(state, "DEAR", "OGN·001/298", "P2", "GRAVEYARD"), "COLOURED", "UNL-137/219", "P2", "GRAVEYARD");
        var game = new Driver(Put(state, "TAKEOVER", takeover, "P2", "HAND"));
        await game.Act("P1", new PlayCardCommand("REVIVE", Revive, ["GRAVE"], OptionalCosts: ["DESTROY_FRIENDLY_UNIT:ALLY"]));
        await Respond(game, "P2", new PlayCardCommand("TAKEOVER", takeover, [Assert.Single(game.State.StackItems).StackItemId]));
        await game.Top();
        if (takeover == "VEN·152")
            await game.Act("P2", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", ["PAY:ANY"]));
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Equal("P2", Assert.Single(game.State.StackItems).ControllerId);
        await game.Top();
        Assert.Empty(game.State.StackItems); Assert.Null(game.State.PendingEffectPlay);
        Assert.Contains("GRAVE", game.State.PlayerZones["P1"].Graveyard);
        Assert.Superset(new HashSet<string> { "DEAR", "COLOURED" }, game.State.PlayerZones["P2"].Graveyard.ToHashSet());
        await game.Replay();
    }

    [Fact]
    public async Task ElderPoroIsOnlyShutOutDuringItsControllersOwnFirstTurns()
    {
        var state = Put(Put(Create(), "PORO", "VEN·029", "P1", "GRAVEYARD"), "REVIVE", Revive, "P1", "HAND");
        var game = new Driver(Put(state, "REPLY", Reply, "P2", "HAND") with {
            TurnNumber = 2, TurnPlayerId = "P2", ActivePlayerId = "P2", CardPlays = new(2, [], []) });
        await game.Act("P2", new PlayCardCommand("REPLY", Reply, []));
        await Respond(game, "P1", new PlayCardCommand("REVIVE", Revive, ["PORO"], OptionalCosts: ["DESTROY_FRIENDLY_UNIT:ALLY"]));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("PORO", "VEN·029", []));
        Assert.Contains("PORO", game.State.PlayerZones["P1"].Base); await game.Replay();
    }
}
