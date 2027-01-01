using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class AnimatedTokenTypeTests
{
    private static async Task<(Driver Game, string Gold)> Animate(string face, bool copy = false, string? observer = null,
        MatchState? initial = null, bool physical = false, int tapCount = 12)
    {
        var state = initial ?? await OriannaBoundLegendIntegrationTests.Initial("UNL-183/219");
        state = Put(state, "LEGEND", "RAD·145/167", "P1", "LEGEND");
        state = Put(state, "GYRO", "RAD·022/167", "P1", "BASE");
        state = Put(state, "MODEL", face, "P1", "BASE");
        state = Put(state, "GLASSES", "VEN·137", "P1", "BASE");
        state = Put(state, "YELLOW", "UNL-R06", "P1", "BASE");
        if (observer is not null) state = Put(state, "OBSERVER", observer, "P1", "HAND");
        state = Put(state, "SPELL", "VEN·142", "P1", "HAND");
        state = Put(state, "PLAY", "OGN·219/298", "P1", "HAND");
        state = Put(state, "SIGN", "UNL-045/219", "P1", "BASE");
        state = Put(state, "KILL", "SFD·163/221", "P1", "HAND");
        state = Put(state, "Y1", "UNL-R06", "P1", "BASE");
        state = Put(state, "Y2", "UNL-R06", "P1", "BASE");
        for (var i = 0; i < 6; i++) state = Put(state, "DECK-RUNE-" + i, "UNL-R03", "P1", "RUNE_DECK");
        state = state with { PlayerExperience = new Dictionary<string, int> { ["P1"] = 3, ["P2"] = 0 } };
        state = Put(state, "FOE", face == "VEN·110" ? "OGN·136/298" : "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "BOON", "OGN·136/298", "P1", "HAND");
        state = Put(state, "PORO", "VEN·058", "P1", "HAND");
        state = Put(state, "SHADOW", "OGN·135/298", "P1", "HAND");
        state = Put(state, "ATTACH", "SFD·011/221", "P1", "HAND");
        state = Put(state, "ROBOT", "VEN·051", "P1", "HAND");
        state = Put(state, "STEAL", "SFD·202/221", "P2", "HAND");
        state = Put(state, "P2RETURN", "OGN·104/298", "P2", "HAND");
        for (var i = 0; i < 8; i++) state = Put(state, "P2R" + i, "UNL-R03", "P2", "BASE");
        var game = new Driver(state) { RecoverAfterEveryCommand = false };
        var gold = "GEAR";
        if (!physical)
        {
            await game.Act("P1", new ActivateAbilityCommand("GYRO", "RAD_022_EXHAUST_CREATE_GOLD", []));
            await game.Top();
            gold = Assert.Single(game.State.CardObjects.Values, c => c.TokenFactoryCardNo is { } no
                && P6TokenFactoryCatalog.TryGetByCardNo(no, out var factory) && factory.TokenFamilyName == "金币").ObjectId;
        }
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new EndTurnCommand());
        await OriannaBoundLegendIntegrationTests.Confirm(game, gold, tapCount);
        await game.Top();
        Assert.NotNull(game.State.CardObjects[gold].LegendEquipmentUnit);
        await game.Act("P1", new RecycleRuneCommand("YELLOW"));
        if (copy) await TokenDepartureTests.CopyWithGlasses(game, gold, "MODEL");
        await game.ColdCheckpoint();
        return (game, gold);
    }

    [Fact]
    public async Task AResourceSacrificeAndThePlayCostRemainTwoIndependentDeaths()
    {
        var state = Put(await OriannaBoundLegendIntegrationTests.Initial("UNL-183/219"), "ORDER", "RAD·131/167", "P1", "BASE");
        state = Put(state, "SECOND-ORDER", "RAD·131/167", "P1", "BASE");
        state = Put(state, "WEAPON", "OGN·023/298", "P1", "BASE");
        state = Put(state, "NOBLE", "OGN·208/298", "P1", "HAND");
        var (game, gold) = await Animate("OGN·219/298", initial: state);
        await game.Act("P1", new ActivateAbilityCommand("WEAPON", P4ActivatedAbilityCatalog.MysteriousWeaponRecallAbilityId,
            ["MODEL"], ["DISCARD_HAND_CARD:RETURN"]));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("NOBLE", "OGN·208/298", [], OptionalCosts: ["DESTROY_FRIENDLY_UNIT:MODEL"]));
        var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        var spend = Assert.Single(request.Options, o => o.Id.StartsWith($"RESOURCE:{gold}:", StringComparison.Ordinal));
        await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", [spend.Id]));
        await game.ColdCheckpoint();
        await game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", ["DECLINE"]));
        await game.ColdCheckpoint();
        var order = game.State.TriggerQueue.OrderByDescending(t => t.EnqueuedAtTick).ToArray();
        Assert.Equal(["MODEL", "MODEL", gold, gold], order.Select(t => t.DeathObserver!.Destroyed.ObjectId));
        Assert.All(order.Skip(2), t => Assert.Null(t.PlayMoment));
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: order.Select(t => t.TriggerId).ToArray()));
        foreach (var id in new[] { "ORDER", "SECOND-ORDER", "ORDER", "NOBLE" })
        {
            var target = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            await game.Act("P1", new ChooseCardsCommand(target.ChoiceId, target.ChoiceWindow, [id]));
        }
        Assert.Equal([gold, gold, "MODEL", "MODEL"], game.State.StackItems.Select(i => i.DeathObserver!.Destroyed.ObjectId));
        for (var i = 0; i < 4; i++) await game.Top();
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData("RETURN", false)]
    [InlineData("RETURN", true)]
    [InlineData("KILL", false)]
    [InlineData("WIND", false)]
    [InlineData("SIGN", false)]
    [InlineData("STEAL", false)]
    public async Task SpendingTheTargetWhileAnsweringACounterKeepsItsActualDeparture(string source, bool pay)
    {
        var initial = Put(await OriannaBoundLegendIntegrationTests.Initial("UNL-183/219"), "COUNTER", "SFD·136/221", "P2", "HAND");
        initial = Put(initial, "WIND", "OGN·173/298", "P1", "HAND");
        initial = Put(initial, "PURPLE", "UNL-R05", "P1", "BASE");
        var (game, gold) = await Animate("OGN·219/298", initial: initial);
        var binding = new ObjectBinding(gold, game.State.CardObjects[gold].ObjectGeneration);
        if (source is "WIND" or "SIGN" or "STEAL")
        {
            await game.Act("P1", new RecycleRuneCommand("PURPLE"));
            await game.Act("P1", new PlayCardCommand("WIND", "OGN·173/298", [gold], Destination: "BATTLEFIELD:BF"));
        }
        // A skill or an enemy spell cannot itself be the counter's target. Leave it below the response.
        if (source is "SIGN" or "STEAL")
        {
            await HostileTakeoverDelayedControlTests.ToMain(game);
            if (source == "SIGN")
                await game.Act("P1", new ActivateAbilityCommand("SIGN", "FORGOTTEN_SIGNPOST_EXHAUST_MOVE_FRIENDLY_UNIT",
                    [gold], OptionalCosts: ["EXHAUST_FRIENDLY_UNIT:ALLY"]));
            else
            {
                await game.Act("P1", new EndTurnCommand());
                await game.TapRunes("P2", Enumerable.Range(0, 8).Select(i => "P2R" + i));
                await game.Act("P2", new RecycleRuneCommand("P2R0", ["P2R0", "P2R1"]));
                await game.Act("P2", new PlayCardCommand("STEAL", "SFD·202/221", [gold]));
                await game.Act("P2", new PassPriorityCommand());
                await game.TapRunes("P1", ["Y1", "Y2", "POWER-RUNE"]);
            }
        }
        if (source == "KILL") await game.Act("P1", new PlayCardCommand("KILL", "SFD·163/221", [gold, "ALLY"]));
        else if (source != "WIND") await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", [gold]));
        await game.Act("P1", new PassPriorityCommand());
        if (source != "STEAL") await game.TapRunes("P2", ["P2R0", "P2R1"]);
        await game.Act("P2", new PlayCardCommand("COUNTER", "SFD·136/221", [game.State.StackItems[^1].StackItemId]));
        await game.Top();
        var request = game.State.PendingRuleChoice!.Request;
        var resource = Assert.Single(request.Options, o => o.Id.StartsWith($"RESOURCE:{gold}:", StringComparison.Ordinal));
        await game.Act("P1", new PayCostCommand(request.Id, CoreRuleEngine.RuleChoiceWindow, [resource.Id]));
        var paidAt = game.State.Tick;
        var spent = game.State.RunePools["P1"].Power;
        AssertDeparture();
        await game.ColdCheckpoint();
        await game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, CoreRuleEngine.RuleChoiceWindow,
            [pay ? "SPEND_MANA:2" : "DECLINE"]));
        Assert.False(game.State.CardObjects.ContainsKey(gold));
        Assert.Equal(spent, game.State.RunePools["P1"].Power);
        Assert.Equal(paidAt, game.State.DepartedTokensThisTurn![gold].DepartedTick);
        await game.ColdCheckpoint();
        if (pay || source is "SIGN" or "STEAL")
        {
            AssertDeparture();
            await game.Top();
            await game.ColdCheckpoint();
        }
        Assert.Empty(game.State.StackItems);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "DELAYED_CONTROL_LOSS_SCHEDULED");

        void AssertDeparture()
        {
            var pending = game.State.StackItems.Single(i => i.SourceObjectId == source);
            var receipt = Assert.Single(pending.DepartedTokenTargets!);
            Assert.Equal(binding, receipt.Target);
            Assert.Equal(paidAt, receipt.DepartedTick);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RecalledMinionCanLeaveInResponseAfterPayingForEmpower(bool destroyPayer)
    {
        var state = Put(Create(), "GREYBACK", "VEN·124", "P1", "BASE");
        state = Put(state, "FORGE", "OGN·212/298", "P1", "HAND");
        state = Put(state, "SECOND-FORGE", "OGN·212/298", "P1", "HAND");
        state = Put(state, "SAVE", "UNL-175/219", "P1", "HAND");
        var game = new Driver(Put(state, "KILL", "SFD·163/221", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("FORGE", "OGN·212/298", [], Destination: "BASE"));
        await game.Top();
        var minion = Assert.Single(game.State.CardObjects.Values, c => c.Tags.Contains(CardObjectTags.MinionTokenFamily));
        await game.Act("P1", new PlayCardCommand("SECOND-FORGE", "OGN·212/298", [], Destination: "BASE"));
        await game.Top();
        var other = Assert.Single(game.State.CardObjects.Values, c => c.ObjectId != minion.ObjectId
            && c.Tags.Contains(CardObjectTags.MinionTokenFamily));
        await game.Act("P1", new PlayCardCommand("SAVE", "UNL-175/219", [minion.ObjectId]));
        await game.Top();
        await game.Act("P1", new ActivateAbilityCommand("GREYBACK", "EMPOWER:0:0", [],
            OptionalCosts: ["DESTROY_FRIENDLY_UNIT:" + minion.ObjectId]));
        var paid = Assert.Single(game.State.StackItems).EmpowerActivation!;
        Assert.Equal(new ObjectBinding(minion.ObjectId, minion.ObjectGeneration), paid.DestructionCost!.Unit);
        Assert.Null(paid.DestructionCost.TokenCeasedAtTick);
        Assert.Contains(minion.ObjectId, game.State.PlayerZones["P1"].Base);
        await game.ColdCheckpoint();

        var victim = destroyPayer ? minion : other;
        await game.Act("P1", new PlayCardCommand("KILL", "SFD·163/221", [victim.ObjectId, "ALLY"]));
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(victim.ObjectId));
        Assert.True(game.State.DepartedTokensThisTurn![victim.ObjectId].DepartedTick > paid.AcquiredTick);
        Assert.False(game.State.CardObjects["GREYBACK"].IsEmpowered);
        await game.ColdCheckpoint();
        if (!destroyPayer)
        {
            var wrongUnit = new ObjectBinding(other.ObjectId, other.ObjectGeneration);
            var forged = paid with { DestructionCost = paid.DestructionCost with { Unit = wrongUnit } };
            var invalid = game.State with { StackItems = [Assert.Single(game.State.StackItems) with { EmpowerActivation = forged }] };
            Assert.Contains("empower destruction cost differs from original payment", OriannaLegendEquipmentUnitTests.HistoryErrors(game, invalid));
        }
        await game.Top();
        Assert.True(game.State.CardObjects["GREYBACK"].IsEmpowered);
        await game.Replay();
    }

    [Fact]
    public async Task HourglassChoiceDefersTheMinionPaymentUntilAfterEmpowerStarts()
    {
        var state = Put(Create(), "GREYBACK", "VEN·124", "P1", "BASE");
        state = Put(state, "FIRST", "OGN·077/298", "P1", "BASE");
        state = Put(state, "SECOND", "OGN·077/298", "P1", "BASE");
        var game = new Driver(Put(state, "FORGE", "OGN·212/298", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("FORGE", "OGN·212/298", [], Destination: "BASE"));
        await game.Top();
        var minion = Assert.Single(game.State.CardObjects.Values, c => c.Tags.Contains(CardObjectTags.MinionTokenFamily));
        await game.Act("P1", new ActivateAbilityCommand("GREYBACK", "EMPOWER:0:0", [],
            OptionalCosts: ["DESTROY_FRIENDLY_UNIT:" + minion.ObjectId]));
        var question = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        var questionTick = game.State.Tick;
        await game.Act("P1", new PayCostCommand(question.Request.Id, "RULE_REPLACEMENT", ["GEAR:" + minion.ObjectId + ":FIRST"]));
        var paid = Assert.Single(game.State.StackItems).EmpowerActivation!;
        Assert.Equal(minion.ObjectId, paid.DestructionCost!.Unit.ObjectId);
        var payment = Assert.Single(game.Events(), e => e.Event.Kind == "COST_PAID"
            && e.Event.Payload.GetValueOrDefault("sourceObjectId")?.ToString() == "GREYBACK");
        Assert.Equal(questionTick + 1, payment.Tick);
        Assert.Contains("FIRST", game.State.PlayerZones["P1"].Graveyard);
        Assert.Contains("SECOND", game.State.PlayerZones["P1"].Base);
        Assert.True(game.State.CardObjects[minion.ObjectId].IsExhausted);
        await game.ColdCheckpoint();
        Assert.Empty(OriannaLegendEquipmentUnitTests.HistoryErrors(game, game.State));
        await game.Top();
        Assert.True(game.State.CardObjects["GREYBACK"].IsEmpowered);
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProgressChecksTheAnimatedGoldAtEmpowerActivation(bool borrowed)
    {
        var initial = await OriannaBoundLegendIntegrationTests.Initial("UNL-183/219");
        if (borrowed) initial = Put(initial, "BOOK", "VEN·054", "P1", "BASE");
        var (game, gold) = await Animate(borrowed ? "OGN·111/298" : "VEN·128", copy: true,
            observer: "SFD·075/221", initial: initial);
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new EndTurnCommand());
        if (borrowed)
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, []));
            await game.TapRunes("P1", ["RUNE-0", "RUNE-1", "RUNE-2", "RUNE-3", "RUNE-4", "RUNE-5"]);
        }
        else
        {
            // Switching Orianna's target leaves the Envoy copy a unit until its glasses come off.
            await OriannaBoundLegendIntegrationTests.Confirm(game, "GEAR");
            await game.Top();
        }
        await game.Act("P1", new RecycleRuneCommand("RUNE-6"));
        await game.Act("P1", new PlayCardCommand("OBSERVER", "SFD·075/221", [], Destination: "BASE"));
        if (!borrowed) await game.Act("P1", new RecycleRuneCommand("Y1"));
        var source = game.State.CardObjects[gold];
        Assert.Equal(borrowed, source.Tags.Contains(CardObjectTags.EquipmentCard));
        var skill = Assert.Single(EmpowerRules.Abilities(game.State, source));
        await game.Act("P1", new ActivateAbilityCommand(gold, skill.Id, []) { AbilityInstanceId = skill.InstanceId });
        var paid = Assert.Single(game.State.StackItems).EmpowerActivation!;
        if (borrowed) Assert.Equal("BOOK", paid.Borrowed!.Donor.Object.ObjectId);
        await game.ColdCheckpoint();
        if (borrowed)
        {
            await game.Act("P1", new PlayCardCommand("KILL", "SFD·163/221", [gold, "ALLY"]));
            await game.Top();
        }
        else
        {
            await game.Act("P1", new PlayCardCommand("ATTACH", "SFD·011/221", [gold, "GLASSES"]));
            await game.Top();
            var ability = game.State.CardObjects[gold].CardNo == P4ActivatedAbilityCatalog.GoldTokenUnlCardNo
                ? P4ActivatedAbilityCatalog.GoldTokenUnlResourceAbilityId : P4ActivatedAbilityCatalog.GoldTokenSfdResourceAbilityId;
            await game.Act("P1", new ActivateAbilityCommand(gold, ability, []));
            if (game.State.StackItems.Count > 1) await game.Top();
        }
        Assert.False(game.State.CardObjects.ContainsKey(gold));
        Assert.True(game.State.DepartedTokensThisTurn![gold].WasEquipment);
        Assert.Equal(paid.Source, Assert.Single(game.State.StackItems).EmpowerActivation!.Source);
        await game.ColdCheckpoint();
        var before = game.State.CardObjects["OBSERVER"].Power;
        await game.Top();
        if (borrowed)
        {
            Assert.Equal("OBSERVER", Assert.Single(game.State.StackItems).SourceObjectId);
            await game.Top();
        }
        Assert.Empty(game.State.StackItems);
        Assert.Equal(before + (borrowed ? 1 : 0), game.State.CardObjects["OBSERVER"].Power);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task ForgeDiscountSurvivesDestructionOfTheAnimatedGoldCopyingAnEnvoy()
    {
        var state = Put(await OriannaBoundLegendIntegrationTests.Initial("UNL-183/219"), "BF", "VEN·161", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "HOLDER", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        var (game, gold) = await Animate("VEN·128", copy: true, observer: "SFD·075/221", initial: state);
        // Assembling the glasses used the first equipment activation of that turn.
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new EndTurnCommand());
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, []));
        await game.TapRunes("P1", ["RUNE-2", "RUNE-3", "RUNE-4", "RUNE-5"]);
        await game.Act("P1", new RecycleRuneCommand("RUNE-6"));
        await game.Act("P1", new PlayCardCommand("OBSERVER", "SFD·075/221", [], Destination: "BASE"));
        await game.TapRunes("P1", ["RUNE-0", "RUNE-1"]);
        await game.Act("P1", new RecycleRuneCommand("Y1"));
        await game.Act("P1", new ActivateAbilityCommand(gold, "EMPOWER:0:0", []) {
            AbilityInstanceId = AbilityInstance(game, gold, "EMPOWER:0:0") });
        var paid = Assert.Single(game.State.StackItems).EmpowerActivation!;
        Assert.Equal(0, paid.PaidMana);
        Assert.Equal(1, paid.EquipmentManaReduction!.Amount);
        Assert.Equal("BF", Assert.Single(paid.EquipmentManaReduction.Sources).ObjectId);
        await game.ColdCheckpoint();

        await game.Act("P1", new PlayCardCommand("KILL", "SFD·163/221", [gold, "ALLY"]));
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(gold));
        Assert.Equal(paid.Source, Assert.Single(game.State.StackItems).EmpowerActivation!.CeasedSource!.Source);
        await game.ColdCheckpoint();
        var before = game.State.CardObjects["OBSERVER"].Power;
        await game.Top();
        var bonus = Assert.Single(game.State.StackItems);
        Assert.Equal("OBSERVER", bonus.SourceObjectId);
        Assert.Equal("FRIENDLY_EQUIPMENT_SKILL_RESOLVED", bonus.UnitEvent!.Timing);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal(before + 1, game.State.CardObjects["OBSERVER"].Power);
        Assert.Empty(game.State.StackItems);
        Assert.False(game.State.CardObjects["MODEL"].IsEmpowered);
        await game.Replay();
    }

    private static async Task Select(Driver game, string id)
    {
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Contains(id, choice.LegalObjectIds);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [id]));
    }

    private static async Task Recall(Driver game, string gold)
    {
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", [gold]));
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(gold));
        var departure = game.State.DepartedTokensThisTurn![gold];
        Assert.True(departure.WasUnit && departure.WasEquipment);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData("SFD·038/221")]
    [InlineData("UNL-183/219")]
    public async Task AnimatedGoldCanBeChosenForMight(string source)
    {
        var (game, gold) = await Animate(source == "UNL-183/219" ? "OGN·219/298" : source);
        if (source == "UNL-183/219")
        {
            await game.Act("P1", new PlayCardCommand("NEEKO", "RAD·167/167", [], Destination: "BASE"));
            await game.Top();
            await game.Act("P1", new PlayCardCommand("PLAY", "OGN·219/298", [], Destination: "BASE"));
        }
        else await game.Act("P1", new MoveUnitCommand("MODEL", "BASE", "BATTLEFIELD:BF", []));
        var power = game.State.CardObjects[gold].Power;
        await Select(game, gold);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal(power + 1, game.State.CardObjects[gold].Power);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task PatrollerContributesToDisarmAfterRecall()
    {
        var (game, gold) = await Animate("RAD·055/167", true);
        await game.Act("P1", new MoveUnitCommand("MODEL", "BASE", "BATTLEFIELD:OTHER", []));
        await Select(game, "FOE");
        var power = game.State.CardObjects["FOE"].Power;
        await Recall(game, gold);
        await game.Top();
        Assert.Equal(power - 2, game.State.CardObjects["FOE"].Power);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GrantedActivationResolvesWithoutItsSource(bool spendGold)
    {
        var initial = Put(await OriannaBoundLegendIntegrationTests.Initial("UNL-183/219"), "COUNTER", "SFD·136/221", "P2", "HAND");
        var (game, gold) = await Animate("OGN·219/298", initial: initial, tapCount: 8);
        await game.Act("P1", new PlayCardCommand("SPELL", "VEN·142", [gold]));
        await game.Top();
        var id = Assert.Single(game.Events(), e => e.Event.Kind == "TEMPORARY_ACTIVATED_ABILITY_GRANTED").Event.Payload["abilityId"];
        await game.Act("P1", new ActivateAbilityCommand(gold, (string)id!, [], OptionalCosts: ["RECYCLE_RUNE:POWER-RUNE"]));
        if (spendGold)
        {
            await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["ALLY"]));
            Assert.Equal(2, game.State.RunePools["P1"].Mana);
            await game.Act("P1", new PassPriorityCommand());
            await game.TapRunes("P2", ["P2R0", "P2R1"]);
            await game.Act("P2", new PlayCardCommand("COUNTER", "SFD·136/221", [game.State.StackItems[^1].StackItemId]));
            await game.Top();
            var request = game.State.PendingRuleChoice!.Request;
            var resource = Assert.Single(request.Options, o => o.Id.StartsWith($"RESOURCE:{gold}:", StringComparison.Ordinal));
            await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", [resource.Id]));
            var paidAt = game.State.Tick;
            Assert.Equal(paidAt, game.State.DepartedTokensThisTurn![gold].DepartedTick);
            await game.ColdCheckpoint();
            await game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", ["DECLINE"]));
            Assert.Equal(paidAt, game.State.DepartedTokensThisTurn![gold].DepartedTick);
            Assert.Equal(paidAt, Assert.Single(game.State.StackItems).TemporaryActivation!.CeasedSource!.DepartedTick);
            await game.ColdCheckpoint();
        }
        else await Recall(game, gold);
        await game.Top();
        Assert.Empty(game.State.StackItems);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData("VEN·124")]
    [InlineData("UNL-045/219")]
    public async Task AnimatedGoldCanPayAUnitCost(string skill)
    {
        var (game, gold) = await Animate(skill == "VEN·124" ? skill : "OGN·219/298");
        if (skill == "VEN·124")
        {
            await game.Act("P1", new ActivateAbilityCommand("MODEL", "EMPOWER:0:0", [],
                OptionalCosts: ["DESTROY_FRIENDLY_UNIT:" + gold]));
            Assert.False(game.State.CardObjects.ContainsKey(gold));
            await game.ColdCheckpoint();
            await game.Top();
            Assert.True(game.State.CardObjects["MODEL"].IsEmpowered);
        }
        else
        {
            await game.Act("P1", new ActivateAbilityCommand("SIGN", "FORGOTTEN_SIGNPOST_EXHAUST_MOVE_FRIENDLY_UNIT",
                ["ALLY"], OptionalCosts: ["EXHAUST_FRIENDLY_UNIT:" + gold]));
            await Recall(game, gold);
            await game.Top();
            Assert.Contains("ALLY", game.State.PlayerZones["P1"].Base);
        }
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData("RAD·133/167")]
    [InlineData("VEN·041")]
    [InlineData("VEN·135")]
    [InlineData("VEN·180")]
    [InlineData("VEN·136")]
    [InlineData("SFD·110/221")]
    [InlineData("OGN·238/298")]
    public async Task CopiedAttackUsesTheAnimatedUnit(string face)
    {
        var (game, gold) = await Animate(face, true);
        if (face == "VEN·136") await EmpowerCopy(game, gold, ["RECYCLE_RUNE:Y1", "RECYCLE_RUNE:Y2"]);
        await game.Act("P1", new MoveUnitCommand(gold, "BASE", "BATTLEFIELD:OTHER", []));
        Assert.Equal(gold, Assert.Single(game.State.StackItems).SourceObjectId);
        if (face != "SFD·110/221") await Select(game, face == "RAD·133/167" ? "ALLY" : "FOE");
        if (game.State.PendingPayment is { } payment)
            await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["PAY"]));
        await game.ColdCheckpoint();
        var power = game.State.CardObjects[gold].Power;
        await game.Top();
        switch (face)
        {
            case "RAD·133/167": Assert.Equal("OTHER", game.State.ObjectLocations["ALLY"].BattlefieldObjectId); break;
            case "VEN·041": Assert.Equal(3, game.State.CardObjects["FOE"].Damage); break; // One weapon and Void Gate.
            case "VEN·135" or "OGN·238/298": Assert.Contains("STUNNED", game.State.CardObjects["FOE"].UntilEndOfTurnEffects); break;
            case "SFD·110/221": Assert.Equal(power * 2, game.State.CardObjects[gold].Power); break;
            default: Assert.Contains("FOE", game.State.PlayerZones["P2"].Graveyard); break;
        }
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData("OGN·216/298", false)]
    [InlineData("OGN·239/298", false)]
    [InlineData("OGN·190/298", false)]
    [InlineData("UNL-172/219", false)]
    [InlineData("OGN·216/298", true)]
    [InlineData("OGN·239/298", true)]
    [InlineData("OGN·190/298", true)]
    [InlineData("UNL-172/219", true)]
    public async Task CopiedLastBreathUsesTheUnitBeforeDestruction(string face, bool physical)
    {
        var (game, gold) = await Animate(face, true, physical: physical);
        if (face == "OGN·190/298") await game.Act("P1", new MoveUnitCommand(gold, "BASE", "BATTLEFIELD:OTHER", []));
        await game.Act("P1", new PlayCardCommand("KILL", "SFD·163/221", [gold, "ALLY"]));
        await game.Top();
        if (physical)
        {
            Assert.Contains(gold, game.State.PlayerZones["P1"].Graveyard);
            Assert.Equal("SFD·022/221", game.State.CardObjects[gold].CardNo);
            var departure = Assert.Single(game.State.TypeChangesThisTurn!, c => c.DepartedFace is not null);
            Assert.Equal(gold, departure.ObjectId);
            Assert.Equal(face, departure.DepartedFace);
            Assert.True(departure.WasUnit && departure.WasEquipment);
        }
        else Assert.False(game.State.CardObjects.ContainsKey(gold));
        Assert.Equal(gold, Assert.Single(game.State.StackItems).SourceObjectId);
        var before = game.State.PlayerZones["P1"];
        await game.ColdCheckpoint();
        await game.Top();
        switch (face)
        {
            case "OGN·216/298": Assert.Equal(before.RuneDeck.Count - 1, game.State.PlayerZones["P1"].RuneDeck.Count); break;
            case "OGN·239/298": Assert.Equal(before.Base.Count + 3, game.State.PlayerZones["P1"].Base.Count); break;
            case "OGN·190/298": Assert.Contains("FOE", game.State.PlayerZones["P2"].Graveyard); break;
            default: Assert.Equal(before.Hand.Count + 1, game.State.PlayerZones["P1"].Hand.Count); break;
        }
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task CopiedMelCanBanishAfterEmpower()
    {
        var (game, gold) = await Animate("VEN·110", true);
        await EmpowerCopy(game, gold, ["DISCARD_HAND_CARD:SPELL"]);
        await Select(game, "FOE");
        await Recall(game, gold);
        await game.Top();
        Assert.Contains("FOE", game.State.PlayerZones["P2"].Banished);
        await game.ColdCheckpoint();
    }

    private static async Task EmpowerCopy(Driver game, string gold, string[] costs)
    {
        await game.Act("P1", new ActivateAbilityCommand(gold, "EMPOWER:0:0", [], OptionalCosts: costs) {
            AbilityInstanceId = AbilityInstance(game, gold, "EMPOWER:0:0") });
        await game.Top();
    }

    internal static string AbilityInstance(Driver game, string source, string ability)
        => (string)AbilityRequirement(game, source, ability)["abilityInstanceId"]!;

    internal static IReadOnlyDictionary<string, object?> AbilityRequirement(Driver game, string source, string ability)
    {
        var prompt = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Action == CommandTypes.ActivateAbility);
        var skills = Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(prompt.Metadata!["sourceRequirements"]);
        return Assert.Single(skills, s => s["sourceObjectId"] as string == source && s["abilityId"] as string == ability);
    }

    [Fact]
    public async Task ProgressObservesRenektonsSkillAfterTheGoldCopyIsDestroyed()
    {
        var (game, gold) = await Animate("VEN·092", true, "SFD·075/221");
        await game.Act("P1", new RecycleRuneCommand("POWER-RUNE"));
        await game.Act("P1", new PlayCardCommand("OBSERVER", "SFD·075/221", [], Destination: "BASE"));
        var power = game.State.CardObjects["OBSERVER"].Power;
        const string ability = "SELF-MIGHT:0";
        await game.Act("P1", new ActivateAbilityCommand(gold, ability, []) {
            AbilityInstanceId = AbilityInstance(game, gold, ability) });
        await game.Act("P1", new PlayCardCommand("KILL", "SFD·163/221", [gold, "ALLY"]));
        await game.Top();
        Assert.False(game.State.CardObjects.ContainsKey(gold));
        Assert.NotNull(Assert.Single(game.State.StackItems).SelfMightActivation!.CeasedSource);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal("OBSERVER", Assert.Single(game.State.StackItems).SourceObjectId);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal(power + 1, game.State.CardObjects["OBSERVER"].Power);
        Assert.Empty(game.State.StackItems);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData("RAD·130/167")]
    [InlineData("SFD·075/221")]
    public async Task DepartedGoldStillCountsAsEquipment(string observer)
    {
        var (game, gold) = await Animate("RAD·104/167", true, observer);
        if (observer == "SFD·075/221") await game.Act("P1", new RecycleRuneCommand("POWER-RUNE"));
        await game.Act("P1", new PlayCardCommand("OBSERVER", observer, [], Destination: "BASE"));
        if (observer == "RAD·130/167")
        {
            await game.Act("P1", new MoveUnitCommand(gold, "BASE", "BATTLEFIELD:BF", []));
            await HostileTakeoverDelayedControlTests.ToMain(game);
            await game.Act("P1", new PlayCardCommand("KILL", "SFD·163/221", [gold, "ALLY"]));
            await game.Top();
            var payment = Assert.IsType<PendingPaymentState>(game.State.PendingPayment);
            await game.Act("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["PAY"]));
            Assert.Equal(gold, Assert.Single(game.State.StackItems).FieldContext!.EquipmentDestruction!.Equipment.ObjectId);
            await game.ColdCheckpoint();
            await game.Top();
            Assert.DoesNotContain(gold, game.State.PlayerZones["P1"].Hand);
        }
        else
        {
            const string ability = P4ActivatedAbilityCatalog.RelentlessStalkerAbilityId;
            var power = game.State.CardObjects["OBSERVER"].Power;
            await game.Act("P1", new ActivateAbilityCommand(gold, ability, ["FOE"]) {
                AbilityInstanceId = AbilityInstance(game, gold, ability) });
            await Recall(game, gold);
            await game.Top();
            Assert.Contains("STUNNED", game.State.CardObjects["FOE"].UntilEndOfTurnEffects);
            Assert.Equal("OBSERVER", Assert.Single(game.State.StackItems).SourceObjectId);
            await game.ColdCheckpoint();
            await game.Top();
            Assert.Equal(power + 1, game.State.CardObjects["OBSERVER"].Power);
        }
        Assert.False(game.State.CardObjects.ContainsKey(gold));
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData("UNL-045/219")]
    [InlineData("SFD·057/221")]
    [InlineData("VEN·058")]
    public async Task TargetAndEquipmentChecksUseBothTypes(string skill)
    {
        var (game, gold) = await Animate(skill == "SFD·057/221" ? skill : "OGN·219/298", skill != "UNL-045/219");
        if (skill == "UNL-045/219")
        {
            await game.Act("P1", new MoveUnitCommand(gold, "BASE", "BATTLEFIELD:BF", []));
            await HostileTakeoverDelayedControlTests.ToMain(game);
            await game.Act("P1", new ActivateAbilityCommand("SIGN", "FORGOTTEN_SIGNPOST_EXHAUST_MOVE_FRIENDLY_UNIT",
                [gold], OptionalCosts: ["EXHAUST_FRIENDLY_UNIT:ALLY"]));
            await game.Top();
            Assert.Contains(gold, game.State.PlayerZones["P1"].Base);
        }
        else if (skill == "SFD·057/221")
        {
            await game.Act("P1", new PlayCardCommand("BOON", "OGN·136/298", [gold], Destination: "BASE"));
            var power = game.State.CardObjects[gold].Power;
            await game.Top();
            await game.Top();
            Assert.Equal(power + 2, game.State.CardObjects[gold].Power);
        }
        else
        {
            await game.Act("P1", new PlayCardCommand("PORO", "VEN·058", [], Destination: "BASE"));
            var hand = game.State.PlayerZones["P1"].Hand.Count;
            await game.Top();
            Assert.Equal(hand + 1, game.State.PlayerZones["P1"].Hand.Count);
        }
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData("RAD·086/167")]
    [InlineData("UNL-023/219")]
    [InlineData("SFD·202/221")]
    public async Task BattlefieldReferencesSurviveDeparture(string skill)
    {
        var takeover = skill == "SFD·202/221";
        var (game, gold) = await Animate(takeover ? "OGN·219/298" : skill, !takeover);
        await game.Act("P1", new MoveUnitCommand(gold, "BASE", "BATTLEFIELD:BF", []));
        await HostileTakeoverDelayedControlTests.ToMain(game);
        if (skill == "UNL-023/219")
        {
            await game.Act("P1", new RecycleRuneCommand("Y1"));
            await game.Act("P1", new HideCardCommand("SHADOW", "OGN·135/298", "BATTLEFIELD:BF", ["STANDBY_A"]));
            await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: CoreRuleEngine.TriggerResolutionOrderIds(game.State)));
            await Recall(game, gold);
            await game.Top();
            await game.Top();
        }
        else
        {
            await game.Act("P1", new EndTurnCommand());
            if (takeover)
            {
                await game.TapRunes("P2", Enumerable.Range(0, 8).Select(i => "P2R" + i));
                await game.Act("P2", new RecycleRuneCommand("P2R0", ["P2R0", "P2R1"]));
                await game.Act("P2", new PlayCardCommand("STEAL", skill, [gold]));
                await game.Top();
                await HostileTakeoverDelayedControlTests.ToMain(game);
                Assert.Equal("P2", game.State.CardObjects[gold].ControllerId);
            }
            await game.Act("P2", new EndTurnCommand());
            if (takeover)
            {
                await game.Act("P2", new PlayCardCommand("P2RETURN", "OGN·104/298", [gold]));
                await game.Top();
                await game.ColdCheckpoint();
                await HostileTakeoverDelayedControlTests.FinishEnd(game, "P2");
            }
            else
            {
                Assert.Equal(gold, Assert.Single(game.State.StackItems).SourceObjectId);
                await game.Act("P1", new TapRuneCommand("RUNE-0"));
                await Recall(game, gold);
                await game.Top();
                Assert.Contains(game.Events(), e => e.Event.Kind == "RUNES_CALLED"
                    && Equals(e.Event.Payload.GetValueOrDefault("sourceObjectId"), gold));
            }
        }
        Assert.False(game.State.CardObjects.ContainsKey(gold));
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData("SFD·038/221")]
    [InlineData("UNL-183/219")]
    public async Task AConfirmedUnitTargetCanBecomeOnlyEquipmentInResponse(string source)
    {
        var rengar = source == "UNL-183/219";
        var (game, gold) = await Animate(rengar ? "OGN·219/298" : source);
        if (rengar)
        {
            await game.Act("P1", new TapRuneCommand("Y1"));
            await game.Act("P1", new PlayCardCommand("NEEKO", "RAD·167/167", [], Destination: "BASE"));
            await game.Top();
        }
        await game.Act("P1", new PlayCardCommand("ROBOT", "VEN·051", []));
        await game.Top();
        await game.PlaceTokensInBase();
        var robot = Assert.Single(game.State.CardObjects.Values, c => c.TokenFactoryCardNo is not null && c.ObjectId != gold);
        Assert.Contains(CardObjectTags.UnitCard, robot.Tags);
        if (!rengar) await game.Act("P1", new MoveUnitCommand("MODEL", "BASE", "BATTLEFIELD:BF", []));
        await Select(game, robot.ObjectId);
        await game.Act("P1", new PlayCardCommand("ATTACH", "SFD·011/221", [robot.ObjectId, "GLASSES"]));
        await game.Top();
        var choice = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        await game.Act("P1", new PayCostCommand(choice.Request.Id, "RULE_REPLACEMENT", ["COPY:" + gold]));
        var copy = game.State.CardObjects[robot.ObjectId];
        Assert.Contains(CardObjectTags.EquipmentCard, copy.Tags);
        Assert.DoesNotContain(CardObjectTags.UnitCard, copy.Tags);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Empty(game.State.CardObjects[robot.ObjectId].UntilEndOfTurnPowerModifiers);
        await game.ColdCheckpoint();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PoroCountsTheEquipmentFaceEvenWhenTheGlassesMoveInResponse(bool robot)
    {
        var (game, gold) = await Animate("OGN·219/298");
        var host = "MODEL";
        if (robot)
        {
            await game.Act("P1", new PlayCardCommand("ROBOT", "VEN·051", []));
            await game.Top();
            await game.PlaceTokensInBase();
            host = Assert.Single(game.State.CardObjects.Values, c => c.TokenFactoryCardNo is not null && c.ObjectId != gold).ObjectId;
        }
        await TokenDepartureTests.CopyWithGlasses(game, host, gold);
        Assert.Contains(CardObjectTags.EquipmentCard, game.State.CardObjects[host].Tags);
        await game.Act("P1", new PlayCardCommand("PORO", "VEN·058", [], Destination: "BASE"));
        var witnesses = Assert.Single(game.State.StackItems).SourcePlayDraw!.OtherEquipment;
        Assert.Contains(witnesses, w => w.Source.ObjectId == host);
        await game.Act("P1", new PlayCardCommand("ATTACH", "SFD·011/221", ["ALLY", "GLASSES"]));
        await game.Top();
        var choice = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        await game.Act("P1", new PayCostCommand(choice.Request.Id, "RULE_REPLACEMENT", ["COPY:" + gold]));
        Assert.DoesNotContain(CardObjectTags.EquipmentCard, game.State.CardObjects[host].Tags);
        await game.ColdCheckpoint();
        var hand = game.State.PlayerZones["P1"].Hand.Count;
        await game.Top();
        Assert.Equal(hand + 1, game.State.PlayerZones["P1"].Hand.Count);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task PoroCountsAnimatedGearCopyingAnOrdinaryUnit()
    {
        var (game, gear) = await Animate("OGN·219/298", true, physical: true);
        Assert.Contains(CardObjectTags.EquipmentCard, game.State.CardObjects[gear].Tags);
        await game.Act("P1", new PlayCardCommand("PORO", "VEN·058", [], Destination: "BASE"));
        Assert.Contains(Assert.Single(game.State.StackItems).SourcePlayDraw!.OtherEquipment, w => w.Source.ObjectId == gear);
        await game.ColdCheckpoint();
        var hand = game.State.PlayerZones["P1"].Hand.Count;
        await game.Top();
        Assert.Equal(hand + 1, game.State.PlayerZones["P1"].Hand.Count);
        await game.ColdCheckpoint();
    }
}
