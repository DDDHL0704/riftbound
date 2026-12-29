using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

// CN 445.2.c, 430.3: whoever pays for a triggered skill may recycle runes for its power in the same payment.
public sealed class TriggerPowerRecyclePaymentTests
{
    private const string Ava = "OGN·107/298", Draw = "OGN·083/298";

    internal static MatchState Runes(MatchState state, params (string Id, string Trait, bool Ready)[] runes)
    {
        foreach (var (id, trait, ready) in runes)
            state = CommonTriggerTimingTests.Change(VoluntaryPaymentResourceChoicesTests.WithRune(state, trait, id),
                id, rune => rune with { IsExhausted = !ready });
        return state;
    }

    internal static MatchState Pool(MatchState state, RunePool pool)
        => state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = pool } };

    private static PendingPaymentState Payment(Driver game, string window)
    {
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        Assert.Equal(window, payment.PaymentWindow); Assert.Equal("P1", payment.PlayerId);
        return payment;
    }

    internal static PayCostCommand Pay(MatchState state, params string[] choices)
        => new(state.PendingPayment!.PaymentId, state.PendingPayment.PaymentWindow, choices);

    // The payer's prompt and every snapshot offer the same resource actions, and the prompt has one step for each missing power.
    private static void AssertOffered(ActionPromptDto prompt, IEnumerable<SnapshotDto> snapshots, int missing, params string[] actions)
    {
        var pay = Assert.Single(prompt.Candidates!, candidate => candidate.Action == CommandTypes.PayCost);
        Assert.Equal(actions, Assert.IsAssignableFrom<IEnumerable<ActionPromptChoiceDto>>(pay.Metadata!["paymentResourceChoices"])
            .Select(choice => choice.Id));
        foreach (var snapshot in snapshots)
            Assert.Equal(actions, JsonSerializer.SerializeToElement(snapshot.Timing).GetProperty("pendingPayment")
                .GetProperty("paymentResourceActions").EnumerateArray().Select(action => action.GetString()!));
        var steps = pay.SelectionSteps!.Skip(1).ToArray();
        Assert.Equal(missing, steps.Length);
        Assert.All(steps, step => { Assert.False(step.Required);
            Assert.Equal(actions.Where(action => action.StartsWith("RECYCLE_RUNE:", StringComparison.Ordinal)), step.Choices.Select(choice => choice.Id)); });
    }

    private static void AssertOffered(Driver game, int missing, params string[] actions)
        => AssertOffered(game.PromptFor("P1"), [game.SnapshotFor("P1"), game.SnapshotFor("P2")], missing, actions);

    private static async Task<Driver> HideAtWardPayment(bool equipmentPower, int green = 2, bool rune = false,
        bool borrow = false, bool twoRunes = false)
    {
        const string hide = "RAD·044/167";
        var target = borrow || twoRunes ? "SFD·085/221" : "OGN·161/298";
        var state = Put(Put(Create(), "CARD", hide, "P1", "HAND"), "WARD", target, "P2", "BASE");
        if (borrow) state = Put(state, "HOST", "OGN·111/298", "P1", "BASE");
        state = CommonTriggerTimingTests.Change(state, "CARD", card => card with { Tags = [..card.Tags, CardEquipmentKeywordNames.Deploy] });
        Assert.True(CardBehaviorRegistry.TryGetByCardNo(target, out var ward));
        state = CommonTriggerTimingTests.Change(state, "WARD", unit => unit with { Tags = [..unit.Tags, ..ward.SourceUnitTags.Split('|')] });
        state = OfficialHoldSequenceTests.AddLegend(state, equipmentPower ? "SFD·189/221" : "OGN·247/298");
        if (rune) state = Runes(state, ("SPENT", RuneTrait.Blue, false));
        if (twoRunes) state = Runes(state, ("SECOND", RuneTrait.Green, false));
        var game = new Driver(Pool(state, new(4, 0, new Dictionary<string, int> { [RuneTrait.Green] = green })));
        await game.Act("P1", new LegendActCommand("LEGEND",
            equipmentPower ? LegendActionAbilityCatalog.OrnnLegendAbilityId : LegendActionAbilityCatalog.KaisaLegendAbilityId, [], []));
        if (borrow)
        {
            var id = VenBorrowedDependentAbilityFaqTests.TemplateId(game.State, "费用资源");
            await game.Act("P1", new ActivateAbilityCommand("HOST", id, []));
        }
        await game.PlayQuoted("P1", new("CARD", hide, [], Destination: "BATTLEFIELD:BF"));
        Assert.Equal(borrow ? 2 : green - 1, game.State.RunePools["P1"].TotalStoredPower);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Contains("WARD", choice.LegalObjectIds);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["WARD"]));
        Assert.Equal(borrow || twoRunes ? 2 : 1, Payment(game, "TRIGGER_TARGET_COST").PowerCost);
        await game.ColdCheckpoint();
        return game;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EquipmentTriggerPaysItsOwnTargetsSpellshieldOnlyWithEligiblePower(bool equipmentPower)
    {
        var game = await HideAtWardPayment(equipmentPower);
        if (equipmentPower)
        {
            await game.Act("P1", PendingPaymentShortfallTests.Shortfall(game.State, 0, 0, true, (0, 1)));
            Assert.Equal(0, game.State.RunePools["P1"].EquipmentOnlyPower);
            await game.Top();
            Assert.Equal("BF", game.State.ObjectLocations["WARD"].BattlefieldObjectId);
        }
        else
        {
            var attempt = PendingPaymentShortfallTests.Shortfall(game.State, 0, 1, false);
            await Reject(game.State, "P1", attempt);
            await game.Act("P1", Pay(game.State, "DECLINE"));
            Assert.Equal(1, game.State.RunePools["P1"].SpellOnlyPower);
            Assert.Contains("WARD", game.State.PlayerZones["P2"].Base);
        }
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrdinaryWardPaymentsKeepTheirOriginalDebitAndReceipt(bool recycle)
    {
        var game = await HideAtWardPayment(true, green: recycle ? 2 : 3, rune: recycle);
        var payment = Payment(game, "TRIGGER_TARGET_COST");
        await game.Act("P1", recycle ? Pay(game.State, "PAY", "RECYCLE_RUNE:SPENT") : Pay(game.State, "PAY"));
        var paid = Assert.Single(game.Events(), e => e.Event.Kind == "COST_PAID"
            && Equals(e.Event.Payload["paymentId"], payment.PaymentId)).Event;
        Assert.False(paid.Payload.ContainsKey("powerPurpose"));
        Assert.Equal(1, game.State.RunePools["P1"].EquipmentOnlyPower);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        await game.Top();
        await game.Replay();
    }

    [Fact]
    public async Task WardPanelOffersTheRuneInsteadOfSpendingEquipmentPower()
    {
        var game = await HideAtWardPayment(true, rune: true);
        AssertOffered(game, 0, "RECYCLE_RUNE:SPENT");
        var panel = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.PayCost);
        var buttons = panel.SelectionSteps![0].Choices;
        Assert.Contains(buttons, b => b.Id == "PAY");
        var keep = Assert.Single(buttons, b => b.ObjectIds?.Contains("SPENT") == true);
        await game.Act("P1", Pay(game.State, keep.Id));
        Assert.Equal(1, game.State.RunePools["P1"].EquipmentOnlyPower);
        Assert.Contains("SPENT", game.State.PlayerZones["P1"].RuneDeck);
        await game.Top();
        await game.Replay();
    }

    [Fact]
    public async Task OneRuneCannotReplaceBothEquipmentPowerForWardTwo()
    {
        var game = await HideAtWardPayment(true, rune: true, borrow: true);
        AssertOffered(game, 0);
        var panel = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.PayCost);
        Assert.Equal(["PAY", "DECLINE"], panel.SelectionSteps![0].Choices.Select(c => c.Id));
        await Reject(game.State, "P1", Pay(game.State, "PAY", "RECYCLE_RUNE:SPENT"));
        await game.Act("P1", PendingPaymentShortfallTests.Shortfall(game.State, 0, 0, true, (0, 2)));
        Assert.Equal(0, game.State.RunePools["P1"].EquipmentOnlyPower);
        Assert.Contains("SPENT", game.State.PlayerZones["P1"].Base);
        await game.Top();
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FullOrdinaryWardPaymentCountsAnyRequiredRecyclesOnce(bool borrow)
    {
        var game = await HideAtWardPayment(true, rune: true, borrow: borrow, twoRunes: true);
        var panel = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.PayCost);
        var keep = Assert.Single(panel.SelectionSteps![0].Choices, c => c.ObjectIds?.Count == 2);
        var required = panel.SelectionSteps!.Skip(1).Select(step => step.Choices.First().Id).ToArray();
        Assert.Equal(borrow ? 0 : 1, required.Length);
        await game.Act("P1", Pay(game.State, [keep.Id, ..required]));
        Assert.Equal(borrow ? 2 : 1, game.State.RunePools["P1"].EquipmentOnlyPower);
        Assert.Contains("SPENT", game.State.PlayerZones["P1"].RuneDeck);
        Assert.Contains("SECOND", game.State.PlayerZones["P1"].RuneDeck);
        await game.Top();
        await game.Replay();
    }

    private static MatchState AvaPosition(RunePool pool) => Put(Runes(Pool(AvaStandbyAttackPlayTests.Position(), pool),
        ("A-READY", RuneTrait.Blue, true), ("B-SPENT", RuneTrait.Blue, false), ("C-RED", RuneTrait.Red, false)),
        "THEIRS", "OGN·089/298", "P2", "BASE");

    [Fact]
    public async Task ColoredPowerOffersOnlyRunesOfThatColorAndTakesOneInTheSamePayment()
    {
        var game = new Driver(AvaPosition(RunePool.Empty));
        await AvaStandbyAttackPlayTests.Attack(game);
        var payment = Payment(game, "TRIGGER_COST_CONFIRMATION");
        AssertOffered(game, 1, "TAP_RUNE:A-READY", "RECYCLE_RUNE:B-SPENT", "RECYCLE_RUNE:A-READY");
        foreach (var refused in new string[][] {
            ["PAY"], ["PAY", "RECYCLE_RUNE:C-RED"], ["PAY", "RECYCLE_RUNE:THEIRS"], ["RECYCLE_RUNE:B-SPENT"],
            ["PAY", "RECYCLE_RUNE:B-SPENT", "RECYCLE_RUNE:B-SPENT"], ["PAY", "RECYCLE_RUNE:B-SPENT", "RECYCLE_RUNE: B-SPENT"],
            ["PAY", "RECYCLE_RUNE:B-SPENT", "RECYCLE_RUNE:A-READY"], ["PAY", "RECYCLE_RUNE:B-SPENT", "RECYCLE_RUNE:C-RED"],
            ["PAY", "RECYCLE_RUNE:"], ["DECLINE", "RECYCLE_RUNE:B-SPENT"] })
            await Reject(game.State, "P1", Pay(game.State, refused));

        await game.Act("P1", Pay(game.State, "PAY", "RECYCLE_RUNE:B-SPENT"));
        Assert.Null(game.State.PendingPayment);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        Assert.Equal("B-SPENT", game.State.PlayerZones["P1"].RuneDeck[^1]);
        Assert.Equal("RUNE_DECK", game.State.ObjectLocations["B-SPENT"].Zone);
        Assert.False(game.State.CardObjects["A-READY"].IsExhausted);
        var paid = Assert.Single(game.Events(), e => e.Event.Kind == "COST_PAID" && Equals(e.Event.Payload["paymentId"], payment.PaymentId)).Event;
        Assert.Equal(new[] { "PAY", "RECYCLE_RUNE:B-SPENT" }, Assert.IsAssignableFrom<IEnumerable<string>>(paid.Payload["paymentChoiceIds"]));
        Assert.Equal(new[] { "B-SPENT" }, Assert.IsAssignableFrom<IEnumerable<string>>(paid.Payload["recycledRuneObjectIds"]));

        await game.Top();
        await game.Act("P1", new PlayCardCommand("STANDBY", "OGN·135/298", [], Destination: "BATTLEFIELD:F"));
        Assert.Equal("F", game.State.ObjectLocations["STANDBY"].BattlefieldObjectId);
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NothingIsRecycledOnceThePoolCoversThePower(bool recycledFirst)
    {
        var game = new Driver(AvaPosition(recycledFirst ? RunePool.Empty : new(0, 0, new Dictionary<string, int> { [RuneTrait.Blue] = 1 })));
        await AvaStandbyAttackPlayTests.Attack(game);
        if (recycledFirst) await game.Act("P1", new RecycleRuneCommand("B-SPENT"));
        AssertOffered(game, 0, "TAP_RUNE:A-READY");
        await Reject(game.State, "P1", Pay(game.State, "PAY", "RECYCLE_RUNE:A-READY"));
        await game.Act("P1", Pay(game.State, "PAY"));
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        Assert.Contains("A-READY", game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    // 能量枢纽: four power of any kind for a point.
    [Fact]
    public async Task PowerOfAnyKindTakesRunesOfEveryColorForWhatThePoolLacks()
    {
        var game = new Driver(Runes(Pool(OfficialHoldSequenceTests.State("SFD·214/221") with { Tick = 0 }, new(0, 1)),
            ("A", RuneTrait.Red, true), ("B", RuneTrait.Blue, true), ("C", RuneTrait.Yellow, true), ("D", RuneTrait.Green, true)));
        await game.Act("P1", new PassPriorityCommand());
        Assert.Equal(4, Payment(game, "TRIGGER_COST_CONFIRMATION").PowerCost);
        var score = game.State.PlayerScores["P1"];
        AssertOffered(game, 3, "TAP_RUNE:A", "TAP_RUNE:B", "TAP_RUNE:C", "TAP_RUNE:D", "RECYCLE_RUNE:A", "RECYCLE_RUNE:B", "RECYCLE_RUNE:C", "RECYCLE_RUNE:D");
        await Reject(game.State, "P1", Pay(game.State, "PAY", "RECYCLE_RUNE:A", "RECYCLE_RUNE:B"));
        await Reject(game.State, "P1", Pay(game.State, "PAY", "RECYCLE_RUNE:A", "RECYCLE_RUNE:B", "RECYCLE_RUNE:C", "RECYCLE_RUNE:D"));
        await game.Act("P1", Pay(game.State, "RECYCLE_RUNE:D", "PAY", "RECYCLE_RUNE:A", "RECYCLE_RUNE:B"));
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        Assert.Contains("C", game.State.PlayerZones["P1"].Base);
        await game.Top();
        Assert.Equal(score + 1, game.State.PlayerScores["P1"]);
        await game.Replay();
    }

    // 不朽凤凰: one mana and one red power. A rune makes its mana before it is recycled.
    [Fact]
    public async Task OneRuneIsTappedAndThenRecycledForManaAndPower()
    {
        var game = new Driver(Runes(Pool(DestructionGraveyardFamilyTests.Position(smallTarget: true),
            new(1, 0, new Dictionary<string, int> { [RuneTrait.Red] = 1 })), ("RUNE", RuneTrait.Red, true), ("OTHER-RUNE", RuneTrait.Blue, true)));
        await game.Act("P1", new PlayCardCommand("RAY", DestructionGraveyardFamilyTests.Ray, ["TARGET"]));
        await game.Top();
        Assert.Equal(1, Payment(game, "TRIGGER_COST_CONFIRMATION").ManaCost);
        AssertOffered(game, 1, "TAP_RUNE:OTHER-RUNE", "TAP_RUNE:RUNE", "RECYCLE_RUNE:RUNE");
        await Reject(game.State, "P1", Pay(game.State, "RECYCLE_RUNE:RUNE", "TAP_RUNE:RUNE", "PAY"));
        await Reject(game.State, "P1", Pay(game.State, "PAY", "RECYCLE_RUNE:RUNE"));
        await game.Act("P1", Pay(game.State, "TAP_RUNE:RUNE", "PAY", "RECYCLE_RUNE:RUNE"));
        Assert.Equal((0, 0), (game.State.RunePools["P1"].Mana, game.State.RunePools["P1"].TotalPower));
        Assert.Equal("RUNE", game.State.PlayerZones["P1"].RuneDeck[^1]);
        Assert.False(game.State.CardObjects["OTHER-RUNE"].IsExhausted);
        await game.Top();
        await game.Act("P1", new PlayCardCommand("PHOENIX", DestructionGraveyardFamilyTests.Phoenix, []));
        Assert.Contains("PHOENIX", game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    // 便携传送门: one orange power, and one of any kind for the Spellshield of the enemy it readies.
    // Power kept for equipment pays for a skill of equipment.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunesThatPayTheColorAndTheRestTogetherComeFirst(bool equipmentPower)
    {
        const string portal = "RAD·087/167";
        var state = Put(Create(), "CARD", portal, "P1", "HAND");
        state = CommonTriggerTimingTests.Change(state, "CARD", card => card with { Tags = [..card.Tags, CardEquipmentKeywordNames.Deploy] });
        state = CommonTriggerTimingTests.Change(RadUnitEffectTestFixture.Place(state, "ENEMY", "P2", "BATTLEFIELD", "BF"), "ENEMY",
            enemy => enemy with { IsExhausted = true, Tags = [..enemy.Tags, CardObjectTags.Spellshield] });
        var game = new Driver(Runes(Pool(state, new(2, 0, equipmentOnlyPower: equipmentPower ? 1 : 0)),
            ("A-RED", RuneTrait.Red, false), ("B-RED", RuneTrait.Red, false), ("C-ORANGE", RuneTrait.Orange, false)));
        await game.Act("P1", new PlayCardCommand("CARD", portal, [], Destination: "BATTLEFIELD:BF"));
        var choice = game.State.PendingCardChoice!;
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ENEMY"]));
        Assert.Equal(2, Payment(game, "TRIGGER_COST_CONFIRMATION").PowerCost);
        if (equipmentPower)
        {
            PendingPaymentShortfallTests.Shortfall(game.State, 0, 1, true, (0, 1));
            AssertOffered(game, 1, "RECYCLE_RUNE:A-RED", "RECYCLE_RUNE:B-RED", "RECYCLE_RUNE:C-ORANGE");
            await game.Act("P1", Pay(game.State, "PAY", "RECYCLE_RUNE:A-RED"));
        }
        else
        {
            PendingPaymentShortfallTests.Shortfall(game.State, 0, 2, true);
            AssertOffered(game, 2, "RECYCLE_RUNE:A-RED", "RECYCLE_RUNE:C-ORANGE", "RECYCLE_RUNE:B-RED");
            await Reject(game.State, "P1", Pay(game.State, "PAY", "RECYCLE_RUNE:A-RED", "RECYCLE_RUNE:B-RED"));
            await game.Act("P1", Pay(game.State, "PAY", "RECYCLE_RUNE:A-RED", "RECYCLE_RUNE:C-ORANGE"));
        }
        Assert.Equal(0, game.State.RunePools["P1"].TotalStoredPower);
        await game.Top();
        Assert.False(game.State.CardObjects["ENEMY"].IsExhausted);
        await game.Replay();
    }

    // The Spellshield of a target that the skill of the legend 傲之追猎者 chooses.
    [Fact]
    public async Task SpellshieldOfATriggeredSkillsTargetTakesARecycledRune()
    {
        var state = LocalDestructionRecallTests.At(RengarUnitPlayConfirmationTests.WithLegend(
            PermanentPlayTargetTests.Position("UNL-111/219")), "HOST", "P2", "BASE");
        state = CommonTriggerTimingTests.Change(state, "HOST", host => host with { OwnerId = "P2", ControllerId = "P2",
            Tags = [CardObjectTags.UnitCard, CardObjectTags.Spellshield] });
        var game = new Driver(Runes(Pool(state, new(1, 0)), ("BLUE", RuneTrait.Blue, false), ("RED", RuneTrait.Red, true)));
        await game.Act("P1", new PlayCardCommand("UNIT", "UNL-111/219", []));
        var choice = game.State.PendingCardChoice!;
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["HOST"]));
        Assert.Equal(1, Payment(game, "TRIGGER_TARGET_COST").PowerCost);
        var power = game.State.CardObjects["HOST"].Power;
        AssertOffered(game, 1, "TAP_RUNE:RED", "RECYCLE_RUNE:BLUE", "RECYCLE_RUNE:RED");
        await Reject(game.State, "P1", Pay(game.State, "PAY", "RECYCLE_RUNE:BLUE", "RECYCLE_RUNE:RED"));
        await Reject(game.State, "P1", Pay(game.State, "PAY", "RECYCLE_RUNE:HOST"));
        await Reject(game.State, "P1", Pay(game.State, "DECLINE", "RECYCLE_RUNE:BLUE"));
        await game.Act("P1", Pay(game.State, "PAY", "RECYCLE_RUNE:BLUE"));
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        Assert.Contains("BLUE", game.State.PlayerZones["P1"].RuneDeck);
        await game.Top();
        Assert.Equal(power + 1, game.State.CardObjects["HOST"].Power);
        await game.Replay();
    }

    // 禁忌秘术: one mana and two red power at play time, after the skill resolves.
    [Fact]
    public async Task AGraveyardPlayTakesTappedAndRecycledRunesTogether()
    {
        const string arcana = "RAD·010/167", mech = "OGN·088/298";
        var state = Put(Put(Create(), "ARCANA", arcana, "P1", "GRAVEYARD"), "MECH", mech, "P1", "HAND");
        state = CommonTriggerTimingTests.Change(state, "ALLY", ally => ally with { IsExhausted = true });
        var game = new Driver(Runes(Pool(state, new(7, 0)),
            ("A-READY", RuneTrait.Red, true), ("B-SPENT", RuneTrait.Red, false), ("C-BLUE", RuneTrait.Blue, false)));
        await game.Act("P1", new PlayCardCommand("MECH", mech, [], Destination: "BASE"));
        await game.Top();
        var payment = Payment(game, "TRIGGER_TARGET_COST");
        Assert.Empty(payment.PowerCostByTrait);
        await game.Act("P1", Pay(game.State, "PAY"));
        await game.Top();
        var play = new PlayCardCommand("ARCANA", arcana, ["ALLY"],
            OptionalCosts: ["TAP_RUNE:A-READY", "RECYCLE_RUNE:B-SPENT", "RECYCLE_RUNE:A-READY"]);
        await Reject(game.State, "P1", play with { OptionalCosts = ["TAP_RUNE:A-READY", "RECYCLE_RUNE:B-SPENT", "RECYCLE_RUNE:C-BLUE"] });
        await game.Act("P1", play);
        Assert.Equal((0, 0), (game.State.RunePools["P1"].Mana, game.State.RunePools["P1"].TotalPower));
        await game.Top();
        Assert.False(game.State.CardObjects["ALLY"].IsExhausted);
        Assert.Contains("ARCANA", game.State.PlayerZones["P1"].Banished);
        await game.Replay();
    }

    [Fact]
    public async Task TakingThePaymentBackOffersTheSameRunesAgain()
    {
        var game = new Driver(AvaPosition(RunePool.Empty));
        await AvaStandbyAttackPlayTests.Attack(game);
        var match = new MatchSession(game.State, new CoreRuleEngine(), NoopMatchJournal.Instance, NoopMatchPlayerStore.Instance,
            MatchSessionOptions.Default with { RewindAllowed = true });
        async Task<ResolutionResult> Send(string player, string id, GameCommand command)
        {
            var prompt = match.PromptFor(player);
            var raw = JsonSerializer.SerializeToNode(command, command.GetType(), new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsObject();
            raw["promptId"] = prompt.PromptId; raw["snapshotTick"] = prompt.SnapshotTick;
            var result = await match.SubmitAsync(player, id, command, JsonSerializer.SerializeToElement(raw), default);
            Assert.True(result.Accepted, result.ErrorMessage);
            return result;
        }
        var pay = Pay(game.State, "PAY", "RECYCLE_RUNE:B-SPENT");
        var paid = await Send("P1", "pay", pay);
        Assert.Null(paid.State.PendingPayment);
        await Send("P1", "back", new RequestRewindCommand(match.SnapshotFor("P1").LastRewindTargetStep!.Value));
        var back = await Send("P2", "agree", new AcceptRewindCommand(match.SnapshotFor("P2").RewindRequest!.RequestStep));
        Assert.Equal(game.State.PendingPayment, back.State.PendingPayment);
        AssertOffered(match.PromptFor("P1"), [match.SnapshotFor("P1"), match.SnapshotFor("P2")], 1,
            "TAP_RUNE:A-READY", "RECYCLE_RUNE:B-SPENT", "RECYCLE_RUNE:A-READY");
        var again = await Send("P1", "pay-again", pay);
        Assert.Equal(paid.State.PlayerZones["P1"].RuneDeck, again.State.PlayerZones["P1"].RuneDeck);
        Assert.Equal(0, again.State.RunePools["P1"].TotalPower);
    }

    [Fact]
    public async Task AvaPaysWithARecycledRuneInAGamePlayedFromTheOpening()
    {
        const string stairs = "OGN·276/298", hills = "OGN·297/298";
        var game = await BattlefieldOpening.Start("ava-recycle-opening", stairs, hills,
            p1Roles: ("OGN·255/298", "RAD·038/167"), p1MainCards: [Ava, Ava, Ava, Draw, Draw, Draw],
            catalog: await OfficialCardCatalog.LoadRuntimeAsync());
        string? Hand(string cardNo) => game.State.PlayerZones["P1"].Hand.FirstOrDefault(id => game.State.CardObjects[id].CardNo == cardNo);
        CardObjectState[] Ready() => game.State.PlayerZones["P1"].Base.Select(id => game.State.CardObjects[id])
            .Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();
        for (var round = 0; round < 25 && (Hand(Ava) is null || Hand(Draw) is null || Ready().Length < 6
            || !Ready().Any(rune => rune.Tags.Contains("COLOR:blue"))); round++)
            await game.Round();

        var ava = Assert.IsType<string>(Hand(Ava));
        await game.Act("P1", new PlayCardCommand(ava, Ava, [], Destination: "BASE",
            OptionalCosts: Ready().Take(5).Select(rune => "TAP_RUNE:" + rune.ObjectId).ToArray()));
        await game.PassResponses();
        await game.Act("P1", new EndTurnCommand());
        var enemy = await game.PlayUnitToBase("P2");
        await game.Act("P2", new EndTurnCommand());
        await game.Act("P1", new EndTurnCommand());
        var field = game.Battlefield("P1", stairs);
        await game.MoveToUncontrolledBattlefield(enemy, field, "P2");
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());

        await game.Act("P1", new MoveUnitCommand(ava, "BASE", $"BATTLEFIELD:{field}"));
        for (var step = 0; step < 6 && game.State.PendingPayment is null; step++)
            if (game.State.FocusPlayerId is { } focus) await game.Act(focus, new PassFocusCommand());
            else await game.Act("P1", new DeclareBattleCommand(field, [ava], [enemy], ["COMBAT_ASSIGNMENT"]));
        var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
        Assert.Equal((ava, 0), (game.State.StackItems.Single(item => item.StackItemId == payment.ResolvingStackItemId).SourceObjectId,
            game.State.RunePools["P1"].TotalPower));
        var blue = game.State.PlayerZones["P1"].Base.Where(id => game.State.CardObjects[id].Tags.Contains("COLOR:blue"))
            .Order(StringComparer.Ordinal).Select(id => "RECYCLE_RUNE:" + id).ToArray();
        Assert.NotEmpty(blue);
        AssertOffered(game.PromptFor("P1"), [game.SnapshotFor("P1"), game.SnapshotFor("P2")], 1,
            [..Ready().Select(rune => "TAP_RUNE:" + rune.ObjectId).Order(StringComparer.Ordinal), ..blue]);
        await game.RestoreFromJournal();
        await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["PAY", blue[0]]), verifyColdRetry: true);
        Assert.Equal(blue[0], "RECYCLE_RUNE:" + game.State.PlayerZones["P1"].RuneDeck[^1]);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);

        await game.PassResponses();
        var draw = Assert.IsType<string>(Hand(Draw));
        var hand = game.State.PlayerZones["P1"].Hand.Count;
        await game.Act("P1", new PlayCardCommand(draw, Draw, []), verifyColdRetry: true);
        await game.PassResponses();
        Assert.Contains(draw, game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(hand + 1, game.State.PlayerZones["P1"].Hand.Count);
        await game.Replay();
    }
}
