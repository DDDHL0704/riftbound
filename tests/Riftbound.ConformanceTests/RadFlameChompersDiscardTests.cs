using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class RadFlameChompersDiscardTests
{
    private const string FlameChompers = "OGN·006/298";
    private const string RedRune = "OGN·007/298";
    private const string Chempunk = "OGN·003/298";
    private const string Rewind = "OGN·201/298";
    private const string Pirate = "OGN·002/298";
    private const string Chompers = "H1";

    [Theory]
    [InlineData("DECLINE", 0)]
    [InlineData("PAY_RED", 1)]
    public async Task PlayFinalizationWaitsForTheReplacementPayment(string answer, int expected)
    {
        using var scope = new PlayFinalizationScope(new PlayFinalizationAbility(
            "SFD·125/221", "bonus", new(PlayFinalizationScope.Card, "MIGHT_SELF", 1)));
        var initial = Position(new RunePool(0, 0, new Dictionary<string, int> { [RuneTrait.Red] = 1 }));
        var game = new Driver(initial);
        await OpenDiscard(game);
        var beforeChoice = game.Events().Length;
        var hand = game.State.PendingHandChoice!;
        await game.Act("P1", new ChooseHandCardsCommand(hand.ChoiceId, hand.ChoiceWindow, [Chompers]));
        Assert.NotNull(game.State.PendingRuleChoice);
        Assert.Empty(game.State.CardPlays.Finalized);
        Assert.Empty(Bonuses());
        await game.ColdCheckpoint();
        await game.Act("P1", Payment(game, "P1", answer));
        await game.PlaceTokensInBase();
        Assert.Equal(expected, game.State.CardPlays.Finalized.Count);
        Assert.Equal(expected, Bonuses().Count());
        await game.Replay();

        IEnumerable<RecoveredEvent> Bonuses() => game.Events().Skip(beforeChoice).Where(e => e.Event.Kind == "TRIGGER_QUEUED"
            && Equals(e.Event.Payload.GetValueOrDefault("sourceObjectId"), "UNIT"));
    }

    private static MatchState MonasteryWithoutRedInBase(RunePool pool)
    {
        var state = Position(pool);
        foreach (var id in new[] { "RUNE", "RUNE2" })
            state = CommonTriggerTimingTests.Change(state, id, rune => rune with { CardNo = "OGN·089/298" });
        return state;
    }

    [Fact]
    public async Task MonasteryCallsItsRuneBeforeDiscardedChompersCanPayForHaste()
    {
        var state = MonasteryWithoutRedInBase(new(1, 0, new Dictionary<string, int> { [RuneTrait.Red] = 1 }));
        state = Put(state, "NEXT-RUNE", "OGN·089/298", "P1", "RUNE_DECK");
        state = Put(state, "WILDFIRE", "RAD·162/167", "P1", "BATTLEFIELD", "WILDFIRE");
        state = CommonTriggerTimingTests.Change(state, "WILDFIRE", field => field with { ControllerId = null });
        state = Put(state, "SCOUT", "OGN·219/298", "P1", "BASE");
        state = CommonTriggerTimingTests.Change(state, "UNIT", _ =>
            OfficialGarenConquestBattlefieldCountTests.Printed("UNIT", "OGN·219/298", "P1"));
        var game = new Driver(state);
        await game.Act("P1", new MoveUnitCommand("SCOUT", "BASE", "BATTLEFIELD:WILDFIRE", []));
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PassFocusCommand());
        await game.Top();
        await OpenDiscard(game);
        var hand = game.State.PendingHandChoice!;
        await game.Act("P1", new ChooseHandCardsCommand(hand.ChoiceId, hand.ChoiceWindow, [Chompers]));
        await game.Act("P1", Payment(game, "P1", "PAY_RED"));
        await game.PlaceTokensInBase();
        var haste = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        Assert.Equal("UNIT_HASTE_PAYMENT", haste.Kind);
        const string rune = "P1-MONASTERY-RUNE";
        Assert.Contains(rune, haste.Preview!.PlayerZones["P1"].Base);
        Assert.True(haste.Preview.CardObjects[rune].IsExhausted);
        await game.Act("P1", Payment(game, "P1", "RECYCLE_RUNE:" + rune));
        Assert.Equal(["NEXT-RUNE", rune], game.State.PlayerZones["P1"].RuneDeck);
        await game.ColdCheckpoint();
        await game.Act("P1", Payment(game, "P1", "PAY:TRAIT:" + RuneTrait.Red));
        var events = game.Events().Select(e => e.Event).ToList();
        var receipt = events.FindIndex(e => e.Kind == "COST_PAID" && Equals(e.Payload.GetValueOrDefault("replacement"), true));
        Assert.InRange(receipt, 0, events.FindIndex(e => e.Kind == "RUNES_CALLED") - 1);
        AssertEntered(game, "BASE");
        Assert.False(game.State.CardObjects[Chompers].IsExhausted);
        Assert.Equal(["NEXT-RUNE", rune], game.State.PlayerZones["P1"].RuneDeck);
        Assert.Equal((0, 0), (game.State.RunePools["P1"].Mana, game.State.RunePools["P1"].TotalPower));
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoonsilverChoosesDiscardBeforeReplacementAndDrawsBeforePlacement(bool gold)
    {
        var state = Put(HoldingBf(Create()), "GIFT", "UNL-125/219", "P1", "HAND");
        state = Put(Put(state, Chompers, FlameChompers, "P1", "HAND"), "SPARE", Pirate, "P1", "HAND");
        if (gold)
        {
            Assert.True(P6TokenFactoryCatalog.TryGetByCardNo(P4ActivatedAbilityCatalog.GoldTokenUnlCardNo, out var token));
            state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects)
                { ["GOLD"] = token.CreateObject("GOLD", "P1", "P1", false) } };
            state = RadUnitEffectTestFixture.Place(state, "GOLD", "P1", "BASE");
        }
        else state = Put(state, "RED", RedRune, "P1", "BASE");
        var game = new Driver(TriggerPowerRecyclePaymentTests.Pool(state, new(3, 0)));
        await game.PlayQuoted("P1", new("GIFT", "UNL-125/219", []));
        await game.Top();
        await game.ColdCheckpoint();
        await SpellResolutionRegressionTests.ChooseDiscard(game, Chompers);
        if (gold)
        {
            var option = Assert.Single(game.State.PendingRuleChoice!.Request.Options, o => o.Id.StartsWith("RESOURCE:GOLD:", StringComparison.Ordinal));
            await game.Act("P1", Payment(game, "P1", option.Id));
        }
        await game.Act("P1", Payment(game, "P1", gold ? "PAY_RED" : "PAY_RED:RED"));
        AssertAskedWhere(game, "BASE", "BATTLEFIELD:BF");
        var preview = game.State.PendingRuleChoice!.Request.Preview!;
        Assert.Contains("P1-D1", preview.PlayerZones["P1"].Hand);
        await game.ColdCheckpoint();
        await game.Act("P1", Payment(game, "P1", "BASE"));
        AssertEntered(game, "BASE");
        await game.Replay();
    }

    [Fact]
    public async Task MordekaiserMayGeneratePowerDuringReplacementEvenWithoutAPoolOrRedRune()
    {
        var state = OfficialHoldSequenceTests.AddLegend(MonasteryWithoutRedInBase(RunePool.Empty), "RAD·143/167");
        var game = new Driver(Put(state, "FUEL", "OGN·219/298", "P1", "GRAVEYARD"));
        await OpenDiscard(game);
        var hand = game.State.PendingHandChoice!;
        await game.Act("P1", new ChooseHandCardsCommand(hand.ChoiceId, hand.ChoiceWindow, [Chompers]));
        var question = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        Assert.Equal("FLAME_CHOMPERS_DISCARD_REPLACEMENT", question.Kind);
        Assert.DoesNotContain(question.Options, o => o.Id == "PAY_RED");
        var resource = "LEGEND_RESOURCE:LEGEND:" + LegendActionAbilityCatalog.MordekaiserLegendAbilityId + ":BANISH_GRAVEYARD_CARD:FUEL";
        await game.Act("P1", Payment(game, "P1", resource));
        await game.Act("P1", Payment(game, "P1", "PAY_RED"));
        await game.PlaceTokensInBase();
        AssertEntered(game, "BASE");
        Assert.Contains("FUEL", game.State.PlayerZones["P1"].Banished);
        Assert.True(game.State.CardObjects["LEGEND"].IsExhausted);
        Assert.Equal(0, game.State.RunePools["P1"].UnitOrEquipmentPlayOnlyPower);
        await game.Replay();
    }

    [Fact]
    public async Task RedPowerMayReplaceTheMonasteryDiscardWithARealBasePlay()
    {
        var initial = Position(new RunePool(0, 0, new Dictionary<string, int> { [RuneTrait.Red] = 1 }));
        var game = new Driver(initial);
        await OpenDiscard(game);

        var pending = Assert.IsType<PendingHandChoiceState>(game.State.PendingHandChoice);
        await game.Act("P1", new ChooseHandCardsCommand(pending.ChoiceId, pending.ChoiceWindow, ["H1"]));
        var replacement = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        Assert.Equal("FLAME_CHOMPERS_DISCARD_REPLACEMENT", replacement.Request.Kind);
        Assert.Contains(replacement.Request.Options, option => option.Id == "PAY_RED");
        Assert.Contains(replacement.Request.Options, option => option.Id == "DECLINE");

        await game.ColdCheckpoint();
        await game.Act("P1", Payment(game, "P1", "PAY_RED"));
        await game.PlaceTokensInBase();

        Assert.Null(game.State.PendingHandChoice);
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Contains("H1", game.State.PlayerZones["P1"].Base);
        Assert.DoesNotContain("H1", game.State.PlayerZones["P1"].Hand);
        Assert.DoesNotContain("H1", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(0, game.State.RunePools["P1"].PowerByTrait.GetValueOrDefault(RuneTrait.Red));
        Assert.Equal(1, game.State.PlayerCardsPlayedThisTurn["P1"]);
        Assert.Contains(game.Events(), entry => entry.Event.Kind == "CARD_PLAYED"
            && Equals(entry.Event.Payload.GetValueOrDefault("sourceObjectId"), "H1")
            && Equals(entry.Event.Payload.GetValueOrDefault("mode"), "DISCARD_REPLACEMENT"));
        Assert.Contains(game.Events(), entry => entry.Event.Kind == "COST_PAID"
            && Equals(entry.Event.Payload.GetValueOrDefault("reason"), "OGN_FLAME_CHOMPERS_DISCARD_ALT_PLAY_UNIT")
            && Equals(entry.Event.Payload.GetValueOrDefault("powerByTrait") is IReadOnlyDictionary<string, int> byTrait
                ? byTrait.GetValueOrDefault(RuneTrait.Red) : null, 1));
        Assert.Contains(game.Events(), entry => entry.Event.Kind == "UNIT_PLAYED_TO_BASE"
            && Equals(entry.Event.Payload.GetValueOrDefault("sourceObjectId"), "H1"));
        Assert.DoesNotContain(game.Events(), entry => entry.Event.Kind == "CARD_DISCARDED"
            && Equals(entry.Event.Payload.GetValueOrDefault("targetObjectId"), "H1"));
        var resolved = Assert.Single(game.State.CardPlays.Resolved, play => play.Source.ObjectId == "H1");
        Assert.Equal(FlameChompers, resolved.CardNo);
        Assert.Equal(1, resolved.Source.Generation);
        await game.Replay();
    }

    [Fact]
    public async Task DecliningTheReplacementKeepsTheOrdinaryDiscardAndCallRuneFlow()
    {
        var initial = Position(new RunePool(0, 0, new Dictionary<string, int> { [RuneTrait.Red] = 1 }));
        var game = new Driver(initial);
        await OpenDiscard(game);

        var pending = game.State.PendingHandChoice!;
        await game.Act("P1", new ChooseHandCardsCommand(pending.ChoiceId, pending.ChoiceWindow, ["H1"]));
        await game.Act("P1", Payment(game, "P1", "DECLINE"));

        Assert.Null(game.State.PendingHandChoice);
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Contains("H1", game.State.PlayerZones["P1"].Graveyard);
        Assert.DoesNotContain("H1", game.State.PlayerZones["P1"].Base);
        Assert.Equal(1, game.State.RunePools["P1"].PowerByTrait.GetValueOrDefault(RuneTrait.Red));
        Assert.Contains(game.Events(), entry => entry.Event.Kind == "CARD_DISCARDED"
            && Equals(entry.Event.Payload.GetValueOrDefault("targetObjectId"), "H1"));
        Assert.DoesNotContain(game.Events(), entry => entry.Event.Kind == "UNIT_PLAYED_TO_BASE"
            && Equals(entry.Event.Payload.GetValueOrDefault("sourceObjectId"), "H1"));
        Assert.Contains(game.Events(), entry => entry.Event.Kind == "RUNES_CALLED"
            && Equals(entry.Event.Payload.GetValueOrDefault("sourceObjectId"), "BF"));
        await game.Replay();
    }

    [Fact]
    public async Task UnrelatedColoredPowerDoesNotOfferTheReplacement()
    {
        var pool = new RunePool(0, 0, new Dictionary<string, int> { [RuneTrait.Blue] = 1 });
        var initial = Position(pool);
        var game = new Driver(initial);
        await OpenDiscard(game);

        var pending = game.State.PendingHandChoice!;
        await game.Act("P1", new ChooseHandCardsCommand(pending.ChoiceId, pending.ChoiceWindow, ["H1"]));
        Assert.Null(game.State.PendingRuleChoice);
        Assert.Contains("H1", game.State.PlayerZones["P1"].Graveyard);
        Assert.DoesNotContain("H1", game.State.PlayerZones["P1"].Base);
        Assert.Contains(game.Events(), entry => entry.Event.Kind == "CARD_DISCARDED"
            && Equals(entry.Event.Payload.GetValueOrDefault("targetObjectId"), "H1"));
        await game.Replay();
    }

    [Fact]
    public async Task ReplacementChoiceRejectsWrongPlayerAndForgedAnswerWithoutMutation()
    {
        var initial = Position(new RunePool(0, 0, new Dictionary<string, int> { [RuneTrait.Red] = 1 }));
        var game = new Driver(initial);
        await OpenDiscard(game);
        var hand = game.State.PendingHandChoice!;
        await game.Act("P1", new ChooseHandCardsCommand(hand.ChoiceId, hand.ChoiceWindow, ["H1"]));
        var pay = Payment(game, "P1", "PAY_RED");
        await Reject(game, "P2", pay);
        await Reject(game, "P1", pay with { PaymentChoiceIds = ["FORGED"] });
        await game.Act("P1", pay);
        await game.PlaceTokensInBase();
        Assert.Contains("H1", game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task ChempunkOffersPaymentFromAnAvailableRedRuneWithAnEmptyPool(bool pay, bool exhausted)
    {
        var state = ChempunkPosition();
        state = Put(Put(state, "RED-1", RedRune, "P1", "BASE"), "RED-2", RedRune, "P1", "BASE");
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["RED-2"] = state.CardObjects["RED-2"] with { IsExhausted = exhausted } } };
        var game = new Driver(state);
        await PlayChempunk(game);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        Assert.Contains(Chompers, game.State.PlayerZones["P1"].Hand);
        Assert.Null(game.State.PendingHandChoice);
        Assert.Equal("FLAME_CHOMPERS_DISCARD_REPLACEMENT", game.State.PendingRuleChoice?.Request.Kind);
        Assert.False(game.PromptFor("P2").Actionable);
        Assert.DoesNotContain(Chompers, JsonSerializer.Serialize(game.PromptFor("P2")));
        Assert.DoesNotContain("嚼火者", CanonicalJson.Serialize(game.PromptFor("P2")));

        var candidate = PayCandidate(game, "P1");
        var choices = Assert.Single(candidate.SelectionSteps!).Choices;
        string[] expected = exhausted ? ["PAY_RED:RED-1", "PAY_RED:RED-2", "TAP_RUNE:RED-1", "DECLINE"]
            : ["PAY_RED:RED-1", "PAY_RED:RED-2", "TAP_RUNE:RED-1", "TAP_RUNE:RED-2", "DECLINE"];
        Assert.Equal(expected, choices.Select(choice => choice.Id));
        Assert.Equal("RED-2", Assert.Single(choices[1].ObjectIds));
        await game.ColdCheckpoint();
        await game.Act("P1", Payment(game, "P1", pay ? "PAY_RED:RED-2" : "DECLINE"));
        await game.PlaceTokensInBase();

        Assert.Null(game.State.PendingRuleChoice);
        Assert.DoesNotContain(Chompers, game.State.PlayerZones["P1"].Hand);
        Assert.Equal(pay, game.State.PlayerZones["P1"].Base.Contains(Chompers));
        Assert.Equal(!pay, game.State.PlayerZones["P1"].Graveyard.Contains(Chompers));
        Assert.Equal(pay, game.State.PlayerZones["P1"].RuneDeck.Contains("RED-2"));
        Assert.Contains("RED-1", game.State.PlayerZones["P1"].Base);
        Assert.Equal(pay ? 2 : 1, game.State.PlayerCardsPlayedThisTurn["P1"]);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        Assert.Equal(pay ? 1 : 0, game.State.RunePools["P1"].PaidPowerThisTurn);
        Assert.Equal(pay ? 1 : 0, game.Events().Count(e => e.Event.Kind == "RUNE_RECYCLED"
            && Equals(e.Event.Payload.GetValueOrDefault("sourceObjectId"), "RED-2")));
        Assert.Equal(!pay, game.Events().Any(IsChompersDiscard));
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TapBeforeDiscardReplacementKeepsManaAndTheHandPrivate(bool pay)
    {
        var game = new Driver(Put(ChempunkPosition(), "RED", RedRune, "P1", "BASE"));
        await PlayChempunk(game);
        await game.Act("P1", Payment(game, "P1", "TAP_RUNE:RED"));
        Assert.DoesNotContain(game.State.PendingRuleChoice!.Request.Options, o => o.Id == "TAP_RUNE:RED");
        Assert.DoesNotContain("嚼火者", CanonicalJson.Serialize(game.PromptFor("P2")));
        Assert.Contains(Chompers, game.State.PlayerZones["P1"].Hand);
        await game.ColdCheckpoint();
        await game.Act("P1", Payment(game, "P1", pay ? "PAY_RED:RED" : "DECLINE"));
        await game.PlaceTokensInBase();
        Assert.Equal(1, game.State.RunePools["P1"].Mana);
        Assert.Equal(pay, game.State.PlayerZones["P1"].RuneDeck.Contains("RED"));
        Assert.Equal(pay, game.State.PlayerZones["P1"].Base.Contains(Chompers));
        Assert.Equal(!pay, game.Events().Any(IsChompersDiscard));
        Assert.Single(game.Events(), e => e.Event.Kind == "RUNE_TAPPED"
            && Equals(e.Event.Payload.GetValueOrDefault("sourceObjectId"), "RED"));
        await game.Replay();
    }

    [Fact]
    public async Task ChempunkDiscardsImmediatelyWithoutRedPowerOrARedRune()
    {
        var game = new Driver(ChempunkPosition());
        await PlayChempunk(game);
        Assert.Null(game.State.PendingRuleChoice);
        Assert.DoesNotContain(CommandTypes.PayCost, game.PromptFor("P1").EnabledActions());
        Assert.Contains(Chompers, game.State.PlayerZones["P1"].Graveyard);
        Assert.Single(game.Events(), IsChompersDiscard);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AUnitPlayPowerSourceCanPayTheRedCost(bool restricted)
    {
        var pool = restricted ? RunePool.Empty with { UnitOrEquipmentPlayOnlyPower = 1 } : new RunePool(0, 1);
        var game = new Driver(ChempunkPosition(pool));
        await PlayChempunk(game);
        await game.Act("P1", Payment(game, "P1", "PAY_RED"));
        await game.PlaceTokensInBase();
        Assert.Contains(Chompers, game.State.PlayerZones["P1"].Base);
        Assert.Equal(0, game.State.RunePools["P1"].TotalStoredPower);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task AnOpponentsRevealAndDiscardLetsTheHandOwnerChooseAndPay()
    {
        const string dragon = "OGN·192/298";
        var state = VenUnitEntryBasicTests.Position(dragon);
        state = Put(Put(state, Chompers, FlameChompers, "P2", "HAND"), "P2-RED", RedRune, "P2", "BASE");
        state = state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P2"] = RunePool.Empty } };
        var game = new Driver(state);
        await game.PlayQuoted("P1", new PlayCardCommand("UNIT", dragon, []));
        await game.Top();
        await Choose(game, "P1", Chompers);

        Assert.False(game.PromptFor("P1").Actionable);
        Assert.DoesNotContain("missingPower", Assert.Single(game.PromptFor("P2").Candidates!,
            candidate => candidate.Action == CommandTypes.PayCost).Metadata!.Keys);
        var pay = Payment(game, "P2", "PAY_RED:P2-RED");
        await Reject(game, "P1", pay);
        await game.Act("P2", pay);
        await game.PlaceTokensInBase();
        Assert.Contains(Chompers, game.State.PlayerZones["P2"].Base);
        Assert.Contains("P2-RED", game.State.PlayerZones["P2"].RuneDeck);
        Assert.DoesNotContain(game.Events(), IsChompersDiscard);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task AReplacedDiscardStillPaysTheTriggerCostBeforeResponses()
    {
        const string mordekaiser = "RAD·137/167";
        var state = VenUnitEntryBasicTests.Position(mordekaiser);
        state = Put(Put(state, Chompers, FlameChompers, "P1", "HAND"), "RED", RedRune, "P1", "BASE");
        state = state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(20, 2) } };
        var game = new Driver(state);
        await game.PlayQuoted("P1", new PlayCardCommand("UNIT", mordekaiser, []));
        await Choose(game, "P1", "ENEMY");
        await Choose(game, "P1", Chompers);
        await game.Act("P1", Payment(game, "P1", "PAY_RED:RED"));
        await game.PlaceTokensInBase();

        Assert.True(Assert.Single(game.State.StackItems).FieldContext!.PaidUnitTrigger!.CostPaid);
        Assert.Contains(Chompers, game.State.PlayerZones["P1"].Base);
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Base);
        Assert.DoesNotContain(game.Events(), IsChompersDiscard);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Graveyard);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task TheOriginalPlayKeepsItsDiscardDiscountWhenTheCardIsPlayedInstead()
    {
        const string pirate = "OGN·002/298";
        var state = Put(Put(Create(), "PIRATE", pirate, "P1", "HAND"), Chompers, FlameChompers, "P1", "HAND");
        state = Put(state, "RED", RedRune, "P1", "BASE");
        state = state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(4, 0) } };
        var game = new Driver(state);
        await game.PlayQuoted("P1", new PlayCardCommand("PIRATE", pirate, [], OptionalCosts: ["DISCARD_HAND_CARD:H1"]));
        await game.Act("P1", Payment(game, "P1", "PAY_RED:RED"));
        await game.PlaceTokensInBase();
        Assert.Contains("PIRATE", game.State.PlayerZones["P1"].Base);
        Assert.Contains(Chompers, game.State.PlayerZones["P1"].Base);
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        Assert.Equal(1, game.State.RunePools["P1"].PaidPowerThisTurn);
        Assert.DoesNotContain(game.Events(), IsChompersDiscard);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task AGraveyardConquestCostRetainsItsAcceptedDiscardSelectionAcrossRecovery()
    {
        var state = Put(Put(Create(), "ROCKET", "OGN·252/298", "P1", "GRAVEYARD"), Chompers, FlameChompers, "P1", "HAND");
        state = Put(state, "P1-FURY-RUNE-COST", RedRune, "P1", "BASE");
        state = state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = RunePool.Empty } };
        var game = new Driver(state);
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PassFocusCommand());
        await Choose(game, "P1", Chompers);
        await game.Act("P1", Payment(game, "P1", "PAY_RED:P1-FURY-RUNE-COST"));
        await game.PlaceTokensInBase();
        await game.ColdCheckpoint();
        Assert.Contains(Chompers, game.State.PlayerZones["P1"].Base);
        Assert.DoesNotContain(game.Events(), IsChompersDiscard);
        await game.Top();
        Assert.Contains("ROCKET", game.State.PlayerZones["P1"].Hand);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADrawObserverCannotBeAssignedToEitherReplacementPlay(bool reverse)
    {
        var state = Put(Put(TwoCopiesPosition(), "CAPTAIN", "VEN·121", "P1", "BASE"),
            "GEM", "UNL-074/219", "P1", "BASE");
        var game = new Driver(TriggerPowerRecyclePaymentTests.Pool(state,
            new(3, 1, new Dictionary<string, int> { [RuneTrait.Red] = 2 })));
        await DiscardBothHands(game);
        await game.Act("P1", Payment(game, "P1", Chompers));
        await game.Act("P1", Payment(game, "P1", "PAY_RED"));
        await game.Act("P1", Payment(game, "P1", "PAY_RED"));
        await game.PlaceTokensInBase();
        Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "GEM");
        Assert.Equal(2, game.State.TriggerQueue.Count(t => t.SourceObjectId == "CAPTAIN"));
        var group = Assert.Single(CoreRuleEngine.TriggerOrderGroups(game.State));
        await game.ColdCheckpoint();
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: reverse ? group.Reverse().ToArray() : group));
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task SimultaneousDiscardsLetThePlayerChooseWhichCopyUsesTheOnlyRedRune()
    {
        var game = new Driver(TwoCopiesPosition());
        await DiscardBothHands(game);
        await game.Act("P1", Payment(game, "P1", "SECOND"));
        await game.Act("P1", Payment(game, "P1", "PAY_RED:RED"));
        await game.PlaceTokensInBase();

        Assert.Contains("SECOND", game.State.PlayerZones["P1"].Base);
        Assert.Contains(Chompers, game.State.PlayerZones["P1"].Graveyard);
        Assert.Contains("OPPONENT-HAND", game.State.PlayerZones["P2"].Graveyard);
        Assert.Equal(4, game.State.PlayerZones["P1"].Hand.Count);
        Assert.Equal(4, game.State.PlayerZones["P2"].Hand.Count);
        await game.ColdCheckpoint();
    }

    // The card is still in its owner's hand while these questions are open. Naming the question,
    // or saying that the discard can be replaced, would already tell the others which card it is.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyTheOwnerIsToldThatTheDiscardCanBeReplaced(bool twoCopies)
    {
        var game = new Driver(twoCopies ? TwoCopiesPosition() : Put(ChempunkPosition(), "RED", RedRune, "P1", "BASE"));
        if (twoCopies)
        {
            await DiscardBothHands(game);
            AssertOnlyTheOwnerKnows("HAND_DISCARD_REPLACEMENT_ORDER", "选择处理弃置替换效果的顺序。");
            await game.Act("P1", Payment(game, "P1", "SECOND"));
        }
        else await PlayChempunk(game);
        AssertOnlyTheOwnerKnows("FLAME_CHOMPERS_DISCARD_REPLACEMENT", "弃置嚼火者手雷时，你可以支付 1 点红色符能，改为打出到场上。");
        await game.ColdCheckpoint();

        void AssertOnlyTheOwnerKnows(string kind, string question)
        {
            Assert.Contains(Chompers, game.State.PlayerZones["P1"].Hand);
            Assert.Equal(kind, ChoiceKind(game.SnapshotFor("P1")));
            Assert.Equal(question, game.PromptFor("P1").Reason);
            Assert.Null(ChoiceKind(game.SnapshotFor("P2")));
            Assert.Null(ChoiceKind(ResolutionResult.BuildSpectatorSnapshot(game.State)));
            var latest = game.Events().Where(e => e.Tick == game.State.Tick).Select(e => e.Event).ToArray();
            var asked = Assert.Single(GameEventObjectRefProjector.ProjectEvents(latest, game.State, "P2"),
                e => e.Kind == "RULE_CHOICE_REQUESTED");
            Assert.DoesNotContain("替换", asked.Description);
        }

        static string? ChoiceKind(SnapshotDto snapshot)
            => JsonSerializer.SerializeToElement(snapshot.Timing["pendingPayment"]).GetProperty("choiceKind").GetString();
    }

    private static MatchState TwoCopiesPosition()
    {
        var state = Put(Put(Create(), "REWIND", Rewind, "P1", "HAND"), Chompers, FlameChompers, "P1", "HAND");
        state = Put(Put(state, "SECOND", FlameChompers, "P1", "HAND"), "RED", RedRune, "P1", "BASE");
        state = Put(state, "OPPONENT-HAND", "OGN·019/298", "P2", "HAND");
        return state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(3, 1) } };
    }

    private static async Task DiscardBothHands(Driver game)
    {
        await game.PlayQuoted("P1", new PlayCardCommand("REWIND", Rewind, []));
        await game.Top();
    }

    // CN 355.2.a: "to the field" is the base or a battlefield its player controls, whatever made them discard it.
    [Theory]
    [InlineData("BASE")]
    [InlineData("BATTLEFIELD:BF")]
    public async Task ItsPlayerChoosesWhereItIsPlayed(string destination)
    {
        var game = new Driver(HoldingBf(Put(ChempunkPosition(), "RED", RedRune, "P1", "BASE")));
        await PlayChempunk(game);
        await game.Act("P1", Payment(game, "P1", "PAY_RED:RED"));
        AssertAskedWhere(game, "BASE", "BATTLEFIELD:BF");
        await game.ColdCheckpoint();
        await game.Act("P1", Payment(game, "P1", destination));
        AssertEntered(game, destination);
        Assert.Contains("CHEMPUNK", game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    [Fact]
    public async Task AnAdditionalCostDiscardCanPlayItToABattlefield()
    {
        var game = new Driver(PirateDiscardingChompers(mana: 4));
        await game.PlayQuoted("P1", new PlayCardCommand("PIRATE", Pirate, [], OptionalCosts: ["DISCARD_HAND_CARD:H1"]));
        await game.Act("P1", Payment(game, "P1", "PAY_RED:RED"));
        await game.Act("P1", Payment(game, "P1", "BATTLEFIELD:BF"));
        AssertEntered(game, "BATTLEFIELD:BF");
        Assert.Contains("PIRATE", game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    [Fact]
    public async Task AConquestDiscardCanPlayItToTheConqueredBattlefield()
    {
        var game = new Driver(Position(new RunePool(0, 0, new Dictionary<string, int> { [RuneTrait.Red] = 1 })));
        await OpenDiscard(game);
        var pending = game.State.PendingHandChoice!;
        await game.Act("P1", new ChooseHandCardsCommand(pending.ChoiceId, pending.ChoiceWindow, [Chompers]));
        await game.Act("P1", Payment(game, "P1", "PAY_RED"));
        await game.Act("P1", Payment(game, "P1", "BATTLEFIELD:BF"));
        AssertEntered(game, "BATTLEFIELD:BF");
        Assert.Equal(TimingStates.NeutralOpen, game.State.TimingState);
        await game.Replay();
    }

    [Fact]
    public async Task AGraveyardConquestCostCanPlayItToTheConqueredBattlefield()
    {
        var state = Put(Put(Create(), "ROCKET", "OGN·252/298", "P1", "GRAVEYARD"), Chompers, FlameChompers, "P1", "HAND");
        // The log masks the id of a rune that went to the deck, and CONQUERED contains the letters RED.
        state = Put(state, "SCARLET", RedRune, "P1", "BASE");
        state = state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = RunePool.Empty } };
        // CN 323.5: actually vacate BF before the conquest instead of importing
        // a controlled field where nobody was stationed in the first place.
        state = CommonTriggerTimingTests.Change(state, "OTHER", field => field with { ControllerId = null });
        var game = new Driver(Put(state, "GUARD", "OGN·219/298", "P1", "BATTLEFIELD", "BF"));
        await game.Act("P1", new MoveUnitCommand("GUARD", "BATTLEFIELD", "BASE"));
        Assert.Null(game.State.BattlefieldStates["BF"].ControllerId);
        Assert.Single(game.Events(), e => e.Event.Kind == "BATTLEFIELD_CONTROL_LOST"
            && e.Event.Payload["battlefieldObjectId"] is "BF");
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PassFocusCommand());
        await Choose(game, "P1", Chompers);
        await game.Act("P1", Payment(game, "P1", "PAY_RED:SCARLET"));
        AssertAskedWhere(game, "BASE", "BATTLEFIELD:OTHER"); // P1 has nobody on BF and no longer controls it (CN 323.5).
        await game.Act("P1", Payment(game, "P1", "BATTLEFIELD:OTHER"));
        await game.ColdCheckpoint();
        await game.Top();
        AssertEntered(game, "BATTLEFIELD:OTHER");
        Assert.Contains("ROCKET", game.State.PlayerZones["P1"].Hand);
        await game.Replay();
    }

    // It is the next unit played, so RAD·154 sends it to any battlefield and gives it a boon. Entering one
    // the opponent controls contests it like any other unit.
    [Fact]
    public async Task ANextUnitPermissionLetsItEnterAnEnemyBattlefield()
    {
        var state = Put(Put(Create(), "REWIND", Rewind, "P1", "HAND"), Chompers, FlameChompers, "P1", "HAND");
        state = Put(Put(state, "RED", RedRune, "P1", "BASE"), "GRANT", "RAD·154/167", "P1", "HAND");
        state = state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(5, 1) } };
        var game = new Driver(state);
        await game.PlayQuoted("P1", new PlayCardCommand("GRANT", "RAD·154/167", []));
        await game.Top();
        await game.PlayQuoted("P1", new PlayCardCommand("REWIND", Rewind, []));
        await game.Top();
        await game.Act("P1", Payment(game, "P1", "PAY_RED:RED"));
        AssertAskedWhere(game, "BASE", "BATTLEFIELD:BF", "BATTLEFIELD:OTHER");
        await game.Act("P1", Payment(game, "P1", "BATTLEFIELD:OTHER"));
        AssertEntered(game, "BATTLEFIELD:OTHER");
        await game.Top();
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects[Chompers].Tags);
        Assert.True(game.State.SpellDuelState.IsActive);
        Assert.Equal("OTHER", game.State.SpellDuelState.BattlefieldObjectId);
        await game.Replay();
    }

    // CN 337.1.b: chain items are confirmed in the order they were added. The pirate is already being played
    // when its payment plays Flame Chompers, so the pirate is "the next unit".
    [Fact]
    public async Task ANextUnitPermissionStaysWithTheUnitBeingPaidFor()
    {
        var state = HoldingBf(PirateDiscardingChompers(mana: 6));
        var game = new Driver(Put(state, "GRANT", "RAD·154/167", "P1", "HAND"));
        await game.PlayQuoted("P1", new PlayCardCommand("GRANT", "RAD·154/167", []));
        await game.Top();
        await game.PlayQuoted("P1", new PlayCardCommand("PIRATE", Pirate, [], Destination: "BATTLEFIELD:OTHER", OptionalCosts: ["DISCARD_HAND_CARD:H1"]));
        await game.Act("P1", Payment(game, "P1", "PAY_RED:RED"));
        AssertAskedWhere(game, "BASE", "BATTLEFIELD:BF");
        await game.Act("P1", Payment(game, "P1", "BASE"));
        AssertEntered(game, "BASE");
        Assert.Equal(new ObjectLocationState("P1", "BATTLEFIELD", "OTHER"), game.State.ObjectLocations["PIRATE"]);
        await game.Top();
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects["PIRATE"].Tags);
        Assert.DoesNotContain(CardObjectTags.Boon, game.State.CardObjects[Chompers].Tags);
        await game.Replay();
    }

    [Fact]
    public async Task TheTimeAssassinDestroysTheUnitThatWasBeingPaidFor()
    {
        var state = AttachedEquipmentControlTests.Legend(PirateDiscardingChompers(mana: 2), "P1", "RAD·139/167");
        var game = new Driver(state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["P1-LEGEND"] = state.CardObjects["P1-LEGEND"] with { IsEmpowered = true } } });
        await game.Act("P1", new LegendActCommand("P1-LEGEND", LegendActionAbilityCatalog.TimeAssassinLegendAbilityId, [], []));
        await game.Top();
        await game.PlayQuoted("P1", new PlayCardCommand("PIRATE", Pirate, [], OptionalCosts: ["DISCARD_HAND_CARD:H1"]));
        await game.Act("P1", Payment(game, "P1", "PAY_RED:RED"));
        await game.PlaceTokensInBase();
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        await game.Act("P1", new EndTurnCommand());
        await game.Top();
        Assert.Contains("PIRATE", game.State.PlayerZones["P1"].Graveyard);
        Assert.Contains(Chompers, game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    // P1 loses control of a battlefield where it has no unit (CN 323.5).
    private static MatchState HoldingBf(MatchState state) => Put(state, "GUARD", "OGN·219/298", "P1", "BATTLEFIELD", "BF");

    private static MatchState PirateDiscardingChompers(int mana)
    {
        var state = Put(Put(Create(), "PIRATE", Pirate, "P1", "HAND"), Chompers, FlameChompers, "P1", "HAND");
        state = Put(state, "RED", RedRune, "P1", "BASE");
        return state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(mana, 0) } };
    }

    // CN 054.1: "can't" beats "may". Playing it instead of discarding it is still a play.
    [Fact]
    public async Task APlayerWhoCannotPlayCardsOnlyDiscardsIt()
    {
        const string brinhil = "OGN·026/298", dragon = "OGN·192/298";
        var state = Put(VenUnitEntryBasicTests.Position(brinhil), "DRAGON", dragon, "P1", "HAND");
        state = Put(Put(state, Chompers, FlameChompers, "P2", "HAND"), "P2-RED", RedRune, "P2", "BASE");
        state = state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P2"] = RunePool.Empty } };
        var game = new Driver(state);
        await game.PlayQuoted("P1", new PlayCardCommand("UNIT", brinhil, []));
        await game.Top();
        await game.PlayQuoted("P1", new PlayCardCommand("DRAGON", dragon, []));
        await game.Top();
        await Choose(game, "P1", Chompers);

        Assert.Null(game.State.PendingRuleChoice);
        Assert.Contains(Chompers, game.State.PlayerZones["P2"].Graveyard);
        Assert.Contains("P2-RED", game.State.PlayerZones["P2"].Base);
        Assert.Single(game.Events(), IsChompersDiscard);
        await game.Replay();
    }

    private static void AssertAskedWhere(Driver game, params string[] destinations)
    {
        var question = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        Assert.Equal("TOKEN_PLAY_LOCATION", question.Kind);
        Assert.Equal(destinations, question.Options.Select(option => option.Id));
    }

    private static void AssertEntered(Driver game, string destination)
    {
        var at = game.State.ObjectLocations[Chompers];
        Assert.Equal(("P1", destination), (at.PlayerId, at.Zone == "BASE" ? "BASE" : "BATTLEFIELD:" + at.BattlefieldObjectId));
        Assert.Single(game.State.CardPlays.Resolved, play => play.Source.ObjectId == Chompers);
        Assert.Single(game.Events(), e => e.Event.Kind is "UNIT_PLAYED_TO_BASE" or "UNIT_PLAYED_TO_BATTLEFIELD"
            && Equals(e.Event.Payload.GetValueOrDefault("unitObjectId"), Chompers));
        Assert.DoesNotContain(game.Events(), IsChompersDiscard);
    }

    private static MatchState ChempunkPosition(RunePool? pool = null)
    {
        var state = Put(Put(Create(), "CHEMPUNK", Chempunk, "P1", "HAND"), Chompers, FlameChompers, "P1", "HAND");
        state = Put(Put(state, "BLUE-1", "OGN·089/298", "P1", "BASE"), "BLUE-2", "OGN·089/298", "P1", "BASE");
        return state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = pool ?? RunePool.Empty } };
    }

    private static async Task PlayChempunk(Driver game)
    {
        await game.PlayQuoted("P1", new PlayCardCommand("CHEMPUNK", Chempunk, [],
            OptionalCosts: ["TAP_RUNE:BLUE-1", "TAP_RUNE:BLUE-2"]));
        await game.Top();
        await PlayDiscardEffectTests.ChooseDiscards(game);
    }

    private static bool IsChompersDiscard(RecoveredEvent e)
        => e.Event.Kind == "CARD_DISCARDED" && Equals(e.Event.Payload.GetValueOrDefault("targetObjectId"), Chompers);

    private static ActionPromptCandidateDto PayCandidate(Driver game, string player)
        => Assert.Single(game.PromptFor(player).Candidates!, candidate => candidate.Enabled && candidate.Action == CommandTypes.PayCost);

    private static PayCostCommand Payment(Driver game, string player, string id)
    {
        var candidate = PayCandidate(game, player);
        Assert.Contains(Assert.Single(candidate.SelectionSteps!).Choices, choice => choice.Id == id);
        var metadata = candidate.Metadata!;
        Assert.Equal("RULE_REPLACEMENT", metadata["paymentWindow"]);
        return new(Assert.IsType<string>(metadata["paymentId"]), "RULE_REPLACEMENT", [id]);
    }

    private static Task Choose(Driver game, string player, string id)
    {
        var candidate = Assert.Single(game.PromptFor(player).Candidates!,
            option => option.Enabled && option.Action == CommandTypes.ChooseCards);
        var metadata = candidate.Metadata!;
        return game.Act(player, new ChooseCardsCommand(Assert.IsType<string>(metadata["choiceId"]),
            Assert.IsType<string>(metadata["choiceWindow"]), [id]));
    }

    private static async Task OpenDiscard(Driver game)
    {
        await game.Act("P1", new MoveUnitCommand("UNIT", "BASE", "BATTLEFIELD:BF", []));
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PassFocusCommand());
        await RadBattlefieldEffectTests.ConfirmMonastery(game);
        await game.Top();
        Assert.NotNull(game.State.PendingHandChoice);
        Assert.Equal("BATTLEFIELD_CONQUER_DISCARD_CALL_RUNE", game.State.PendingHandChoice!.EffectKind);
    }

    private static MatchState Position(RunePool pool)
    {
        var state = ConquestLifecycleRegressionTests.State("RAD·166/167", 1);
        var cards = state.CardObjects.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        cards["H1"] = OfficialGarenConquestBattlefieldCountTests.Printed("H1", FlameChompers, "P1");
        state = state with {
            CardObjects = cards,
            RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = pool }
        };
        return Put(state, "P1-MONASTERY-RUNE", "OGN·007/298", "P1", "RUNE_DECK");
    }

    private static Task Reject(Driver game, string player, PayCostCommand command)
    {
        var prompt = game.PromptFor(player);
        var raw = JsonSerializer.SerializeToElement(new { command.CmdType, command.PaymentId, command.PaymentWindow,
            command.PaymentChoiceIds, prompt.PromptId, prompt.SnapshotTick }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return game.ActRetained(new(player, "invalid-discard-replacement-" + game.Commands().Length, raw), expectedAccepted: false);
    }
}
