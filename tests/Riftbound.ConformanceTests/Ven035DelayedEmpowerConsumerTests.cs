using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed partial class Ven035DelayedEmpowerConsumerTests
{
    private const string No = "VEN·035";
    private const string UnitNo = "VEN·057";
    private const string Empower = "EMPOWER_THEN_REMOVE";
    private const string Remove = "REMOVE_THEN_EMPOWER";
    private const string Text = "{{反应}}（可在任意时机打出，甚至先于其他法术和技能的结算。）\n选择一个效果 —\n- 强化一名单位。回合结束时，解除其强化。\n- 解除一名{{已强化}}单位的强化。在回合结束时，强化该单位。";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    [Fact]
    public async Task ExactPrintingPreservesEveryPriorCatalogGroupAndMember()
    {
        var latestCatalog = await OfficialCardCatalog.LoadDefaultAsync();
        var catalog = latestCatalog with { Total = 1088, Cards = latestCatalog.Cards.Where(c => c.CardNo != "VEN·124").ToArray() }; var old = catalog.Cards.Where(c => c.CardNo != No).ToArray();
        Assert.Equal(1087, old.Length); Assert.Equal(1088, catalog.Cards.Count);
        var prior = FunctionalUnitBuilder.Build(old); var current = FunctionalUnitBuilder.Build(catalog.Cards);
        Assert.Equal(868, prior.Count); Assert.Equal(869, current.Count);
        var legacy = old.Where(c => c.CardNo != "VEN·128" && c.CardNo != "VEN·078").ToArray();
        Assert.Equal(1085, legacy.Length); Assert.Equal(866, FunctionalUnitBuilder.Build(legacy).Count);
        foreach (var group in prior) Assert.Equal(JsonSerializer.Serialize(group), JsonSerializer.Serialize(Assert.Single(current, c => c.Id == group.Id)));
        Assert.Equal(No, Assert.Single(Assert.Single(current, c => c.Cards.Any(card => card.CardNo == No)).Cards).CardNo);
        Assert.Equal(1089, latestCatalog.Cards.Count);
        var latestUnits = FunctionalUnitBuilder.Build(latestCatalog.Cards);
        Assert.Equal(870, latestUnits.Count);
        foreach (var unit in FunctionalUnitBuilder.Build(catalog.Cards))
            Assert.Equal(JsonSerializer.Serialize(unit), JsonSerializer.Serialize(Assert.Single(latestUnits, c => c.Id == unit.Id)));
        Assert.Equal("VEN·124", Assert.Single(Assert.Single(latestUnits, c => c.Cards.Any(card => card.CardNo == "VEN·124")).Cards).CardNo);
    }

    [Fact]
    public async Task ExactGreenReactionSeparatesTheTwoPrintedModesFromAnActivatedEmpowerKeyword()
    {
        var card = Assert.Single((await OfficialCardCatalog.LoadDefaultAsync()).Cards, c => c.CardNo == No);
        Assert.Equal(37723, card.Id); Assert.Equal("念化盈虚", card.CardName); Assert.Equal(Text, card.CardEffect);
        Assert.Equal(3, card.Energy); Assert.Equal(1, card.ReturnEnergy); Assert.Null(card.Power);
        Assert.Equal([RuneTrait.Green], card.CardColorList); Assert.Equal(["spell"], card.CardCategoryList);
        Assert.Empty(EmpowerParser.Parse(card.CardEffect)); Assert.Equal(1, PrintedPowerCostRules.ForCard(No).Amount);
        Assert.Equal(2, CardBehaviorRegistry.GetAll().Count(c => c.CardNo == No));
        foreach (var mode in new[] { Empower, Remove })
        {
            Assert.True(CardBehaviorRegistry.TryGetByCardNoAndMode(No, mode, out var behavior));
            Assert.Equal(3, behavior.ManaCost); Assert.Equal(1, behavior.RequiredTargetCount);
            Assert.Equal(mode == Remove ? CardTargetScopes.AnyEmpoweredUnit : CardTargetScopes.AnyUnit, behavior.TargetScope);
            Assert.True(behavior.CanPlayDuringPriority);
        }
    }

    [Theory]
    [InlineData(false, false, "P1")] [InlineData(false, true, "P1")] [InlineData(true, true, "P1")]
    [InlineData(false, false, "P2")] [InlineData(false, true, "P2")] [InlineData(true, true, "P2")]
    public async Task AnActualModePaysOneGreenAndReversesItsCapturedUnitAtThisTurnsEnd(bool remove, bool initiallyEmpowered, string owner)
    {
        var initial = Position(owner); var game = new Driver(initial);
        try
        {
            var unit = await PrepareTarget(game, owner, initiallyEmpowered); await game.Act("P1", new RecycleRuneCommand("STATUS-RUNE-1"));
            Assert.Equal(1, game.State.RunePools["P1"].PowerByTrait[RuneTrait.Green]);
            var mana = game.State.RunePools["P1"].Mana; var generation = game.State.CardObjects[unit].ObjectGeneration;
            await game.Act("P1", new PlayCardCommand("SPELL", No, [unit], Mode: remove ? Remove : Empower));
            Assert.Equal(mana - 3, game.State.RunePools["P1"].Mana); Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
            Assert.Equal(initiallyEmpowered, game.State.CardObjects[unit].IsEmpowered);
            var pending = Assert.Single(game.State.StackItems); Assert.Equal(No, pending.CardNo); Assert.Equal([unit], pending.TargetObjectIds);
            await game.Top(); Assert.Equal(!remove, game.State.CardObjects[unit].IsEmpowered);
            Assert.Equal(generation, game.State.CardObjects[unit].ObjectGeneration); Assert.Equal(owner, game.State.CardObjects[unit].OwnerId);
            Assert.Contains("SPELL", game.State.PlayerZones["P1"].Graveyard);
            await game.Act("P1", new EndTurnCommand()); await FinishEnd(game, "P1");
            Assert.Equal("P2", game.State.TurnPlayerId); Assert.Equal(remove, game.State.CardObjects[unit].IsEmpowered);
            Assert.Equal(generation, game.State.CardObjects[unit].ObjectGeneration); Assert.Equal(owner, game.State.CardObjects[unit].ControllerId);
            await game.Replay(); Restore(game.State);
        }
        finally { await Save($"mode-remove-{remove}-initial-{initiallyEmpowered}-owner-{owner}", initial, game); }
    }

    [Fact]
    public async Task TheRemovalModeRejectsAnActuallyUnempoweredUnitWithoutSpendingOrChangingState()
    {
        var initial = Position("P1"); var game = new Driver(initial);
        ResolutionResult? probe = null;
        try
        {
            var unit = await PrepareTarget(game, "P1", false); await game.Act("P1", new RecycleRuneCommand("STATUS-RUNE-1"));
            Assert.False(game.State.CardObjects[unit].IsEmpowered); var before = MatchStateHasher.Hash(game.State);
            var engine = new CoreRuleEngine(); var command = new PlayCardCommand("SPELL", No, [unit], Mode: Remove);
            var result = probe = await engine.ResolveAsync(game.State, new("remove-unempowered", "P1", CommandTypes.PlayCard), command, default);
            Assert.False(result.Accepted); Assert.Equal(ErrorCodes.InvalidTarget, result.ErrorCode); Assert.Empty(result.Events);
            Assert.Equal(before, MatchStateHasher.Hash(result.State)); await game.Replay(); Restore(game.State);
        }
        finally { await Save("removal-mode-unempowered-target", initial, game, probe); }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ActualSameGenerationRemovalChangesFutureMoveBirthButKeepsAnAlreadyEarnedDraw(bool moveFirst)
    {
        var initial = Position("P1"); var game = new Driver(initial);
        try
        {
            var unit = await PrepareTarget(game, "P1", true);
            await game.Act("P1", new EndTurnCommand()); await game.Act("P2", new EndTurnCommand());
            await TapRunes(game); await game.Act("P1", new RecycleRuneCommand("STATUS-RUNE-1"));
            Assert.False(game.State.CardObjects[unit].IsExhausted); var generation = game.State.CardObjects[unit].ObjectGeneration;
            var draws = Draws(game); string? earned = null;
            if (moveFirst)
            {
                await game.Act("P1", new MoveUnitCommand(unit, "BASE", "BATTLEFIELD:BF", []));
                earned = Assert.Single(game.State.StackItems, item => item.SourceObjectId == unit).StackItemId;
                if (game.State.PriorityPlayerId != "P1") await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
            }
            await game.Act("P1", new PlayCardCommand("SPELL", No, [unit], Mode: Remove)); await game.Top();
            Assert.False(game.State.CardObjects[unit].IsEmpowered); Assert.Equal(generation, game.State.CardObjects[unit].ObjectGeneration);
            Assert.Equal(draws, Draws(game));
            if (moveFirst)
            {
                Assert.Equal(earned, Assert.Single(game.State.StackItems, item => item.SourceObjectId == unit).StackItemId);
                await game.Top(); Assert.Equal(draws + 1, Draws(game));
            }
            else
            {
                await game.Act("P1", new MoveUnitCommand(unit, "BASE", "BATTLEFIELD:BF", []));
                Assert.DoesNotContain(game.State.StackItems, item => item.SourceObjectId == unit);
                Assert.DoesNotContain(game.State.TriggerQueue, item => item.SourceObjectId == unit); Assert.Equal(draws, Draws(game));
            }
            await FinishFieldWindow(game); Assert.Equal(1, game.State.CardObjects[unit].MovementCountThisTurn);
            await game.Act("P1", new EndTurnCommand()); await FinishEnd(game, "P1");
            Assert.True(game.State.CardObjects[unit].IsEmpowered); Assert.Equal(generation, game.State.CardObjects[unit].ObjectGeneration);
            await game.Replay(); Restore(game.State);
        }
        finally { await Save("same-generation-removal-move-first-" + moveFirst, initial, game); }
    }

    [Theory]
    [InlineData("P1", false)] [InlineData("P1", true)]
    [InlineData("P2", false)] [InlineData("P2", true)]
    public async Task CanonicalOpeningPaysActualGreenPowerAndColdRecoversBothModesWithoutRefundingTheSpell(string actor, bool remove)
    {
        var runes = Enumerable.Repeat("UNL-R03", 6).Concat(Enumerable.Repeat("UNL-R02", 6)).ToArray();
        var game = await VenEmpowerCanonicalOpeningTests.Open(actor, "lillia-lowcurve", "UNL-R03", [No, No, No, UnitNo, UnitNo, UnitNo], runeDeck: runes);
        try
        {
            await game.WaitFor(actor, 9, No, UnitNo); await game.Tap(actor);
            await game.Act(actor, new RecycleRuneCommand(game.Runes(actor).First(id => game.State.CardObjects[id].CardNo == "UNL-R03")));
            var unit = game.Hand(actor, UnitNo).First(); var beforeUnit = game.State.RunePools[actor].Mana;
            await game.Act(actor, new PlayCardCommand(unit, UnitNo, []));
            Assert.Equal(beforeUnit - 3, game.State.RunePools[actor].Mana); Assert.Equal(0, game.State.RunePools[actor].TotalPower);
            Assert.False(game.State.CardObjects[unit].IsEmpowered); await game.ColdCheckpoint();
            if (remove)
            {
                await game.Act(actor, new ActivateAbilityCommand(unit, "EMPOWER:0:0", []));
                Assert.Equal(3, Assert.Single(game.State.StackItems).EmpowerActivation!.PaidMana); await game.Top();
                Assert.True(game.State.CardObjects[unit].IsEmpowered);
            }
            await game.Act(actor, new RecycleRuneCommand(game.Runes(actor).First(id => game.State.CardObjects[id].CardNo == "UNL-R02")));
            Assert.Equal(1, game.State.RunePools[actor].PowerByTrait[RuneTrait.Green]);
            var mana = game.State.RunePools[actor].Mana; var spell = game.Hand(actor, No).First();
            var generation = game.State.CardObjects[unit].ObjectGeneration;
            await game.Act(actor, new PlayCardCommand(spell, No, [unit], Mode: remove ? Remove : Empower));
            Assert.Equal(mana - 3, game.State.RunePools[actor].Mana); Assert.Equal(0, game.State.RunePools[actor].TotalPower);
            Assert.Equal(remove, game.State.CardObjects[unit].IsEmpowered); Assert.Equal(No, Assert.Single(game.State.StackItems).CardNo);
            // The forgery helper also cold-recovers this unchanged accepted history.
            var pool = game.State.RunePools[actor];
            var refunded = game.State with { RunePools = new Dictionary<string, RunePool>(game.State.RunePools) {
                [actor] = pool with { Mana = pool.Mana + 3, PowerByTrait = new Dictionary<string, int>(pool.PowerByTrait) { [RuneTrait.Green] = 1 } } } };
            await game.RejectCoordinatedForgery("refunded-actual-ven035-three-mana-and-green", refunded);
            await game.Top(); Assert.Equal(!remove, game.State.CardObjects[unit].IsEmpowered);
            Assert.Equal(generation, game.State.CardObjects[unit].ObjectGeneration); Assert.Contains(spell, game.State.PlayerZones[actor].Graveyard);
            await game.ColdCheckpoint(); await game.Act(actor, new EndTurnCommand()); await FinishEnd(game, actor);
            Assert.Equal(remove, game.State.CardObjects[unit].IsEmpowered); Assert.Equal(generation, game.State.CardObjects[unit].ObjectGeneration);
            await game.ColdCheckpoint();
        }
        finally { await game.Save("ven035-canonical-" + actor + "-remove-" + remove); }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ActuallyCounteringEitherModeKeepsPaidCostsAndDoesNotChangeTheTargetOrObservedEndState(bool remove)
    {
        var initial = Add(Position("P1"), "COUNTER", "OGN·045/298", "P2");
        initial = initial with { RunePools = new Dictionary<string, RunePool>(initial.RunePools) {
            ["P2"] = new(5, 0, new Dictionary<string, int> { [RuneTrait.Green] = 1 }) } };
        var game = new Driver(initial);
        try
        {
            var unit = await PrepareTarget(game, "P1", true); await game.Act("P1", new RecycleRuneCommand("STATUS-RUNE-1"));
            var generation = game.State.CardObjects[unit].ObjectGeneration; var mana = game.State.RunePools["P1"].Mana;
            await game.Act("P1", new PlayCardCommand("SPELL", No, [unit], Mode: remove ? Remove : Empower));
            Assert.Equal(mana - 3, game.State.RunePools["P1"].Mana); Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
            var spell = Assert.Single(game.State.StackItems); Assert.Equal(No, spell.CardNo);
            var paid = JsonSerializer.Serialize(game.State.RunePools["P1"], Json);
            if (game.State.PriorityPlayerId != "P2") await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
            await game.Act("P2", new PlayCardCommand("COUNTER", "OGN·045/298", [spell.StackItemId]));
            Assert.Equal(4, game.State.RunePools["P2"].Mana); Assert.Equal(0, game.State.RunePools["P2"].TotalPower);
            await game.Top(); Assert.Empty(game.State.StackItems); Assert.Empty(game.State.TriggerQueue);
            Assert.Single(game.Events(), e => e.Event.Kind == "STACK_ITEM_COUNTERED" && (string?)e.Event.Payload.GetValueOrDefault("stackItemId") == spell.StackItemId);
            Assert.Contains("SPELL", game.State.PlayerZones["P1"].Graveyard); Assert.Contains("COUNTER", game.State.PlayerZones["P2"].Graveyard);
            Assert.Equal(paid, JsonSerializer.Serialize(game.State.RunePools["P1"], Json));
            Assert.True(game.State.CardObjects[unit].IsEmpowered); Assert.Equal(generation, game.State.CardObjects[unit].ObjectGeneration);
            await game.Act("P1", new EndTurnCommand()); await FinishEnd(game, "P1");
            Assert.True(game.State.CardObjects[unit].IsEmpowered); Assert.Equal(generation, game.State.CardObjects[unit].ObjectGeneration);
            await game.Replay(); Restore(game.State);
        }
        finally { await Save("actually-countered-mode-remove-" + remove, initial, game); }
    }

    [Theory]
    [InlineData("missing-mode")] [InlineData("unknown-mode")]
    [InlineData("no-target")] [InlineData("two-targets")]
    [InlineData("rune-target")] [InlineData("no-green")]
    public async Task GenericModeTargetAndGreenPaymentRejectionsPreserveTheActualPrefixState(string branch)
    {
        var initial = Position("P1"); var game = new Driver(initial); ResolutionResult? probe = null;
        try
        {
            var unit = await PrepareTarget(game, "P1", false);
            if (branch != "no-green") await game.Act("P1", new RecycleRuneCommand("STATUS-RUNE-1"));
            var mode = branch == "missing-mode" ? "" : branch == "unknown-mode" ? "FORGED" : Empower;
            string[] targets = branch switch { "no-target" => [], "two-targets" => [unit, "ALLY"], "rune-target" => ["STATUS-RUNE-2"], _ => [unit] };
            Assert.False(game.State.CardObjects[unit].IsEmpowered); var before = MatchStateHasher.Hash(game.State);
            var command = new PlayCardCommand("SPELL", No, targets, Mode: mode);
            probe = await new CoreRuleEngine().ResolveAsync(game.State, new("invalid-ven035-" + branch, "P1", CommandTypes.PlayCard), command, default);
            Assert.False(probe.Accepted); Assert.Empty(probe.Events); Assert.Equal(before, MatchStateHasher.Hash(probe.State));
            await game.Replay(); Restore(game.State);
        }
        finally { await Save("generic-rejection-" + branch, initial, game, probe); }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ResolvingAfterTheActualEndWindowKeepsTheImmediateModeWithoutSchedulingAnInverseForALaterTurn(bool remove)
    {
        // Rule359.3.e.16: an already-passed end window cannot become next turn's delayed trigger.
        var initial = Position("P1");
        initial = initial with {
            CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
                ["END-LEGEND"] = OfficialGarenConquestBattlefieldCountTests.Printed("END-LEGEND", "OGS·017/024", "P1") },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(initial.ObjectLocations) { ["END-LEGEND"] = new("P1", "LEGEND") },
            PlayerZones = new Dictionary<string, PlayerZones>(initial.PlayerZones) { ["P1"] = initial.PlayerZones["P1"] with { LegendZone = ["END-LEGEND"] } } };
        var game = new Driver(initial);
        try
        {
            var unit = await PrepareTarget(game, "P1", true); await game.Act("P1", new RecycleRuneCommand("STATUS-RUNE-1"));
            var generation = game.State.CardObjects[unit].ObjectGeneration; var mana = game.State.RunePools["P1"].Mana;
            await game.Act("P1", new EndTurnCommand());
            Assert.NotNull(game.State.EndStep); Assert.Equal(MatchPhases.TurnEnd, game.State.Phase);
            Assert.Single(game.Events(), e => e.Event.Kind == "TURN_END_STEP_STARTED");
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Equal("END_STEP_RUNE_TARGETS", choice.ChoiceWindow);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, []));
            var endAbility = Assert.Single(game.State.StackItems).StackItemId;
            await game.Act("P1", new PlayCardCommand("SPELL", No, [unit], Mode: remove ? Remove : Empower));
            Assert.Equal(mana - 3, game.State.RunePools["P1"].Mana); Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
            Assert.True(game.State.CardObjects[unit].IsEmpowered); await game.Top();
            Assert.Equal(!remove, game.State.CardObjects[unit].IsEmpowered);
            Assert.Equal(endAbility, Assert.Single(game.State.StackItems).StackItemId);
            Assert.NotNull(game.State.EndStep); Assert.Contains("SPELL", game.State.PlayerZones["P1"].Graveyard);
            await FinishEnd(game, "P1");
            Assert.Equal("P2", game.State.TurnPlayerId); Assert.Equal(!remove, game.State.CardObjects[unit].IsEmpowered);
            await game.Act("P2", new EndTurnCommand()); Assert.Equal("P1", game.State.TurnPlayerId);
            Assert.Equal(!remove, game.State.CardObjects[unit].IsEmpowered);
            await game.Act("P1", new EndTurnCommand());
            choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, []));
            await FinishEnd(game, "P1");
            Assert.Equal("P2", game.State.TurnPlayerId); Assert.Equal(!remove, game.State.CardObjects[unit].IsEmpowered);
            Assert.Equal(generation, game.State.CardObjects[unit].ObjectGeneration);
            Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "TURN_END_STEP_STARTED"));
            await game.Replay(); Restore(game.State);
        }
        finally { await Save("after-actual-end-window-remove-" + remove, initial, game); }
    }

    [Fact]
    public async Task AnActualReturnReplayAndNewEmpowerDoesNotLetTheOldTargetInverseReachItsNewGeneration()
    {
        var initial = Add(Position("P1"), "RETURN", "OGN·104/298");
        for (var i = 0; i < 3; i++) initial = Add(initial, "GENERATION-RUNE-" + i, "UNL-R03", "P1", "BASE");
        var game = new Driver(initial);
        try
        {
            var unit = await PrepareTarget(game, "P1", true);
            await game.Act("P1", new EndTurnCommand()); await game.Act("P2", new EndTurnCommand());
            await TapRunes(game); Assert.Equal(12, game.State.RunePools["P1"].Mana);
            await game.Act("P1", new RecycleRuneCommand("STATUS-RUNE-1"));
            var generation = game.State.CardObjects[unit].ObjectGeneration; var draws = Draws(game);
            await game.Act("P1", new PlayCardCommand("SPELL", No, [unit], Mode: Empower)); await game.Top();
            Assert.True(game.State.CardObjects[unit].IsEmpowered); Assert.Equal(generation, game.State.CardObjects[unit].ObjectGeneration);
            Assert.Equal(9, game.State.RunePools["P1"].Mana); Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
            await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", [unit])); await game.Top();
            Assert.Contains(unit, game.State.PlayerZones["P1"].Hand); Assert.False(game.State.CardObjects[unit].IsEmpowered);
            Assert.Equal(generation + 1, game.State.CardObjects[unit].ObjectGeneration);
            await game.Act("P1", new RecycleRuneCommand("GENERATION-RUNE-0"));
            await game.Act("P1", new PlayCardCommand(unit, UnitNo, []));
            Assert.False(game.State.CardObjects[unit].IsEmpowered); Assert.Equal(generation + 2, game.State.CardObjects[unit].ObjectGeneration);
            await game.Act("P1", new ActivateAbilityCommand(unit, "EMPOWER:0:0", [])); await game.Top();
            Assert.True(game.State.CardObjects[unit].IsEmpowered); Assert.Equal(2, game.State.RunePools["P1"].Mana);
            Assert.Equal(0, game.State.RunePools["P1"].TotalPower); Assert.Equal(draws, Draws(game));
            Assert.DoesNotContain(game.Events(), e => e.Event.Kind.StartsWith("UNIT_MOVED", StringComparison.Ordinal));
            Assert.Contains("SPELL", game.State.PlayerZones["P1"].Graveyard); Assert.Contains("RETURN", game.State.PlayerZones["P1"].Graveyard);
            await game.Act("P1", new EndTurnCommand()); await FinishEnd(game, "P1");
            Assert.Equal("P2", game.State.TurnPlayerId); Assert.True(game.State.CardObjects[unit].IsEmpowered);
            Assert.Equal(generation + 2, game.State.CardObjects[unit].ObjectGeneration);
            await game.Replay(); Restore(game.State);
        }
        finally { await Save("actual-return-replay-new-generation", initial, game); }
    }

    [Fact]
    public async Task ActualResponseRemovalInvalidatesThePaidEarlierModeWithoutRefundOrAnUnearnedDelayedSkill()
    {
        var initial = Add(Position("P1"), "RESPONSE", No, "P2");
        initial = initial with { RunePools = new Dictionary<string, RunePool>(initial.RunePools) { ["P2"] = new(0, 0) } };
        for (var i = 0; i < 3; i++) initial = Add(initial, "RESPONSE-RUNE-" + i, "UNL-R02", "P2", "BASE");
        var game = new Driver(initial);
        try
        {
            var unit = await PrepareTarget(game, "P1", true); await game.Act("P1", new RecycleRuneCommand("STATUS-RUNE-1"));
            var generation = game.State.CardObjects[unit].ObjectGeneration;
            await game.Act("P1", new PlayCardCommand("SPELL", No, [unit], Mode: Remove));
            var earlier = Assert.Single(game.State.StackItems).StackItemId;
            Assert.Equal(0, game.State.RunePools["P1"].Mana); Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
            var paid = JsonSerializer.Serialize(game.State.RunePools["P1"], Json);
            if (game.State.PriorityPlayerId != "P2") await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
            await game.TapRunes("P2", Enumerable.Range(0, 3).Select(i => "RESPONSE-RUNE-" + i));
            await game.Act("P2", new RecycleRuneCommand("RESPONSE-RUNE-0"));
            Assert.Equal(3, game.State.RunePools["P2"].Mana); Assert.Equal(1, game.State.RunePools["P2"].PowerByTrait[RuneTrait.Green]);
            await game.Act("P2", new PlayCardCommand("RESPONSE", No, [unit], Mode: Remove));
            Assert.True(game.State.CardObjects[unit].IsEmpowered); Assert.Equal(2, game.State.StackItems.Count);
            Assert.Equal(0, game.State.RunePools["P2"].Mana); Assert.Equal(0, game.State.RunePools["P2"].TotalPower);
            await game.Top(); Assert.False(game.State.CardObjects[unit].IsEmpowered);
            Assert.Equal(generation, game.State.CardObjects[unit].ObjectGeneration);
            Assert.Equal(earlier, Assert.Single(game.State.StackItems).StackItemId);
            Assert.Contains("RESPONSE", game.State.PlayerZones["P2"].Graveyard);
            await game.Top(); Assert.False(game.State.CardObjects[unit].IsEmpowered);
            Assert.Equal(paid, JsonSerializer.Serialize(game.State.RunePools["P1"], Json));
            Assert.Contains("SPELL", game.State.PlayerZones["P1"].Graveyard); Assert.Empty(game.State.StackItems);
            var scheduled = Assert.Single(game.Events(), e => e.Event.Kind == "DELAYED_EMPOWER_SCHEDULED");
            Assert.Equal("RESPONSE", scheduled.Event.Payload.GetValueOrDefault("sourceObjectId"));
            await game.Act("P1", new EndTurnCommand()); await FinishEnd(game, "P1");
            Assert.Equal("P2", game.State.TurnPlayerId); Assert.True(game.State.CardObjects[unit].IsEmpowered);
            Assert.Equal(generation, game.State.CardObjects[unit].ObjectGeneration);
            await game.Replay(); Restore(game.State);
        }
        finally { await Save("actual-response-removal-invalidates-earlier-paid-mode", initial, game); }
    }

    private static MatchState Position(string owner, string spellId = "SPELL")
    {
        var state = Add(VenUnitEntryBasicTests.Position(UnitNo), spellId, No);
        if (owner == "P2") state = Add(state, "ENEMY35", UnitNo, "P2");
        state = state with { TurnPlayerId = owner, ActivePlayerId = owner,
            RunePools = new Dictionary<string, RunePool> { ["P1"] = new(0, 0), ["P2"] = new(20, 0, new Dictionary<string, int> { [RuneTrait.Blue] = 1 }) } };
        for (var i = 0; i < 9; i++) state = Add(state, "STATUS-RUNE-" + i, i == 0 ? "UNL-R03" : "UNL-R02", "P1", "BASE");
        return state;
    }
    private static async Task<string> PrepareTarget(Driver game, string owner, bool empower)
    {
        var unit = owner == "P1" ? "UNIT" : "ENEMY35";
        var recover = game.RecoverAfterEveryCommand;
        game.RecoverAfterEveryCommand = false;
        try
        {
            if (owner == "P1") { await TapRunes(game); await game.Act("P1", new RecycleRuneCommand("STATUS-RUNE-0")); }
            await game.Act(owner, new PlayCardCommand(unit, UnitNo, []));
            if (empower) { await game.Act(owner, new ActivateAbilityCommand(unit, "EMPOWER:0:0", [])); await game.Top(); }
            if (owner == "P2") { await game.Act("P2", new EndTurnCommand()); await TapRunes(game); }
            await game.ColdCheckpoint();
            return unit;
        }
        finally { game.RecoverAfterEveryCommand = recover; }
    }
    private static async Task TapRunes(Driver game)
    {
        var runes = game.State.PlayerZones["P1"].Base.Where(id => game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)
            && !game.State.CardObjects[id].IsExhausted).ToArray();
        foreach (var batch in runes.Chunk(12)) await game.Act("P1", new TapRuneCommand(batch[0], batch));
    }
    private static async Task FinishEnd(Driver game, string player)
    {
        for (var i = 0; game.State.TurnPlayerId == player; i++)
        {
            Assert.InRange(i, 0, 15);
            if (game.State.TriggerQueue.Count > 0) await game.Act(game.State.TriggerQueue[0].ControllerId, new OrderTriggersCommand(OrderedTriggerIds: game.State.TriggerQueue.Select(item => item.TriggerId).ToArray()));
            else if (game.State.StackItems.Count > 0) await game.Top();
            else if (game.State.PriorityPlayerId is { } priority) await game.Act(priority, new PassPriorityCommand());
            else Assert.Fail("The actual end-step continuation did not expose its ordinary next action.");
        }
    }
    private static async Task FinishFieldWindow(Driver game)
    {
        for (var i = 0; game.State.TimingState != TimingStates.NeutralOpen; i++)
        {
            Assert.InRange(i, 0, 11);
            if (game.State.PriorityPlayerId is { } priority) await game.Act(priority, new PassPriorityCommand());
            else if (game.State.FocusPlayerId is { } focus) await game.Act(focus, new PassFocusCommand());
            else Assert.Fail("The actual movement did not expose the next response step.");
        }
    }
    private static async Task FinishEnd(VenEmpowerCanonicalOpeningTests.CanonicalGame game, string player)
    {
        for (var i = 0; game.State.TurnPlayerId == player; i++)
        {
            Assert.InRange(i, 0, 15);
            if (game.State.TriggerQueue.Count > 0) await game.Act(game.State.TriggerQueue[0].ControllerId, new OrderTriggersCommand(OrderedTriggerIds: game.State.TriggerQueue.Select(item => item.TriggerId).ToArray()));
            else if (game.State.StackItems.Count > 0) await game.Top();
            else if (game.State.PriorityPlayerId is { } priority) await game.Act(priority, new PassPriorityCommand());
            else Assert.Fail("The canonical end-step continuation did not expose its ordinary next action.");
        }
    }
    private static int Draws(Driver game) => game.Events().Count(e => e.Event.Kind == "CARD_DRAWN" && (string?)e.Event.Payload.GetValueOrDefault("playerId") == "P1");
    private static MatchState Add(MatchState state, string id, string no, string owner = "P1", string zone = "HAND") => state with {
        CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) { [id] = OfficialGarenConquestBattlefieldCountTests.Printed(id, no, owner) },
        ObjectLocations = new Dictionary<string, ObjectLocationState>(state.ObjectLocations) { [id] = new(owner, zone) },
        PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) { [owner] = zone == "BASE" ? state.PlayerZones[owner] with { Base = [..state.PlayerZones[owner].Base, id] }
            : state.PlayerZones[owner] with { Hand = [..state.PlayerZones[owner].Hand, id] } } };
    private static void Restore(MatchState state) => Assert.Equal(MatchStateHasher.Hash(state), MatchStateHasher.Hash(OfficialInsightAndSpellLockTests.Restore(state)));
    private static async Task Save(string label, MatchState initial, Driver game, ResolutionResult? directEngineProbe = null)
    {
        if (Environment.GetEnvironmentVariable("RIFTBOUND_VEN035_EVIDENCE") is not { Length: > 0 } output) return;
        Directory.CreateDirectory(output); await File.WriteAllTextAsync(Path.Combine(output, label + ".json"), JsonSerializer.Serialize(new {
            scope = "Exact CN VEN035 explicit midgame, physical P1 rune costs, real mode/turn/movement/status commands and original replay. Invalid-target probe is separate direct engine resolution. No same-generation status edit. Applicability/final L2/L3/whole-card OPEN",
            initial, final = game.State, commands = game.Commands(), events = game.Events(), directEngineProbe }, Json));
    }
}
