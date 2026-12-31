using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class TargetSelectionDrawTests
{
    private const string Jar = "SFD·142/221";
    private const string Wheel = "SFD·144/221";
    private const string Dancer = "SFD·195/221";
    private const string Irelia = "SFD·057/221";
    private const string Warp = "RAD·051/167";
    private const string Boost = "SFD·034/221";

    private static MatchState Position(string card)
        => AttackDamageDistributionTests.Spell(
            RadGearTestPosition.Put(RadGearTestPosition.Create(), "SOURCE", card, "P1", "BASE"),
            "SPELL", Boost, "P1");

    private static Task Pay(Driver game, bool accept = true) => IreliaTargetSelectionTriggerTests.Pay(game, accept);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DreamTreeCountsTheFirstSpellEvenWhenPayingRecallsItsTarget(bool brush)
    {
        const string glory = "OGN·207/298";
        var field = OfficialBattlefieldReplacementTests.Position(battlefield: "OGN·292/298");
        var state = brush ? (await OfficialBattlefieldReplacementTests.CreateBrush(field)).State
            : (await OfficialBattlefieldReplacementTests.Conquer(OfficialBattlefieldReplacementTests.WithoutLegend(field))).State;
        Assert.True(P6TokenFactoryCatalog.TryGetByCardNo(P6TokenFactoryCatalog.ZaunMinionTokenCardNo, out var factory));
        var minion = factory.CreateObject("MINION", "P1", "P1");
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["MINION"] = minion with { Power = 2, BoonCount = 1, Damage = 1, Tags = [.. minion.Tags, CardObjectTags.Boon] } } };
        state = RadUnitEffectTestFixture.Place(state, "MINION", "P1", "BATTLEFIELD", "BF");
        state = RadGearTestPosition.Put(state, "GLASS", "OGN·077/298", "P1", "BASE");
        state = RadGearTestPosition.Put(state, "GLORY", glory, "P1", "HAND");
        var game = new Driver(RadGearTestPosition.Put(state, "NEXT", Boost, "P1", "HAND"));
        Assert.True(CardBehaviorRegistry.TryGetByCardNo(glory, out var behavior));
        var cost = Assert.Single(CoreRuleEngine.BoonPlayCostChoices(game.State, "P1", behavior)).Id;

        await game.Act("P1", new PlayCardCommand("GLORY", glory, ["MINION"], OptionalCosts: [cost]));
        Assert.Contains("GLASS", game.State.PlayerZones["P1"].Graveyard);
        Assert.Contains("MINION", game.State.PlayerZones["P1"].Base);
        Assert.True(game.State.CardObjects["MINION"].IsExhausted);
        Assert.Contains("BATTLEFIELD_FRIENDLY_SPELL_DRAW_USED:P1:BF", game.State.UntilEndOfTurnEffects);
        if (!brush)
        {
            Assert.Equal(TriggerKinds.BattlefieldFriendlySpellDraw, game.State.StackItems[^1].SpellContext?.Kind);
            await game.Top();
            Assert.Contains("DRAW1", game.State.PlayerZones["P1"].Hand);
        }
        Assert.Equal("GLORY", Assert.Single(game.State.StackItems).SourceObjectId);
        await game.Top();
        await game.Act("P1", new PlayCardCommand("NEXT", Boost, ["UNIT"]));
        Assert.Equal("NEXT", Assert.Single(game.State.StackItems).SourceObjectId);
        await game.Top();
        Assert.Equal(brush ? 0 : 1, game.Events().Count(e => e.Event.Kind == "CARD_DRAWN"));
        await game.Replay();
    }

    [Theory]
    [InlineData(Jar)]
    [InlineData(Wheel)]
    [InlineData(Dancer)]
    [InlineData(Irelia)]
    public async Task TargetingTriggersSurviveReturningTheOnlyFriendlyUnitAsPayment(string observer)
    {
        var self = observer is Jar or Irelia;
        var state = RadGearTestPosition.Put(RadGearTestPosition.Create(), "ALLY",
            self ? observer : "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        if (!self) state = RadGearTestPosition.Put(state, "SOURCE", observer, "P1", observer == Dancer ? "LEGEND" : "BASE");
        var game = new Driver(RadGearTestPosition.Put(state, "SPELL", Warp, "P1", "HAND"));
        var generation = game.State.CardObjects["ALLY"].ObjectGeneration;
        await game.Act("P1", new PlayCardCommand("SPELL", Warp, ["ALLY"], OptionalCosts: ["RETURN_FRIENDLY_UNIT:ALLY"]));
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Hand);
        Assert.True(game.State.CardObjects["ALLY"].ObjectGeneration > generation);
        Assert.DoesNotContain("\"ALLY\"", JsonSerializer.Serialize(game.SnapshotFor("P2").Stack));
        Assert.Equal(2, game.State.StackItems.Count);
        var trigger = game.State.StackItems[^1];
        Assert.Equal(self ? "ALLY" : "SOURCE", trigger.SourceObjectId);
        if (self) Assert.Equal("HIDDEN", Assert.Single(game.Events(), e => e.Event.Kind == "TRIGGER_QUEUED").Event.Payload["sourceObjectId"]);
        if (observer == Irelia) Assert.Equal(generation, trigger.FieldContext!.SourceGeneration);
        else Assert.Equal(new ObjectBinding("ALLY", generation), trigger.UnitEvent!.Other!.Binding);
        if (observer is Wheel or Dancer) await Pay(game);
        await game.Top();
        Assert.Equal(observer is Jar or Wheel ? 1 : 0, game.Events().Count(e => e.Event.Kind == "CARD_DRAWN"));
        await game.Top();
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Hand);
        await game.Replay();
    }

    [Fact]
    public async Task EchoedWarpKeepsBothPublicSkillsButHidesReturnedIreliaThroughColdOrdering()
    {
        var state = RadGearTestPosition.Put(OfficialHoldSequenceTests.State("UNL-216/219"), "IRELIA", Irelia, "P1", "BATTLEFIELD", "F");
        string[] runes = ["BLUE1", "BLUE2", "BLUE3", "BLUE4"];
        foreach (var id in runes) state = RadGearTestPosition.Put(state, id, "OGN·089/298", "P1", "BASE");
        var game = new Driver(RadGearTestPosition.Put(state, "SPELL", Warp, "P1", "HAND"));
        await game.Act("P1", new PassPriorityCommand());
        Assert.Equal("NEXT_ECHO", Assert.Single(game.State.StackItems).HeldContext?.Kind);
        await game.Top();
        Assert.Single(game.State.UntilEndOfTurnEffects, effect => EchoCostRules.IsGrant(effect, "P1"));
        await game.TapRunes("P1", runes);
        await game.Act("P1", new RecycleRuneCommand("BLUE1"));
        await game.Act("P1", new RecycleRuneCommand("BLUE2"));
        var generation = game.State.CardObjects["IRELIA"].ObjectGeneration;
        await game.Act("P1", new PlayCardCommand("SPELL", Warp, ["IRELIA"],
            OptionalCosts: ["RETURN_FRIENDLY_UNIT:IRELIA", "ECHO"], RepeatChoices: [new("", ["IRELIA"])]));

        Assert.Contains("IRELIA", game.State.PlayerZones["P1"].Hand);
        Assert.True(game.State.CardObjects["IRELIA"].ObjectGeneration > generation);
        var waiting = game.State.TriggerQueue;
        Assert.Equal(2, waiting.Count);
        Assert.All(waiting, t => Assert.Equal(generation, t.FieldContext!.SourceGeneration));
        await game.ColdCheckpoint();
        var saved = game.Frame();
        CheckView(saved.PlayerViews["P1"].Snapshot, true);
        CheckView(saved.PlayerViews["P2"].Snapshot, false);
        CheckView(saved.SpectatorReplayFrame!.SpectatorSnapshot, false);
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: waiting.Reverse().Select(t => t.TriggerId).ToArray()));
        await game.Top();
        await game.Top();
        Assert.Single(game.State.StackItems);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "POWER_MODIFIED_UNTIL_END_OF_TURN");
        await game.Top();
        await game.Replay();

        void CheckView(SnapshotDto snapshot, bool owner)
        {
            var queue = JsonSerializer.SerializeToElement(snapshot.Timing["triggerQueue"]);
            Assert.Equal(2, queue.GetArrayLength());
            Assert.All(queue.EnumerateArray(), item =>
            {
                Assert.Equal(owner ? "IRELIA" : "HIDDEN", item.GetProperty("sourceObjectId").GetString());
                Assert.Equal(owner ? "VISIBLE" : "HIDDEN", item.GetProperty("sourceVisibility").GetString());
                Assert.Equal("FIELD_TARGETED_TRIGGER", item.GetProperty("effectKind").GetString());
            });
            if (!owner) Assert.DoesNotContain("IRELIA", queue.GetRawText());
        }
    }

    private static Driver GhostBay(bool wheel = false)
    {
        var state = RadGearTestPosition.Put(RadGearTestPosition.Create("UNL-214/219"), "ALLY", Jar, "P1", "BATTLEFIELD", "BF");
        state = RadGearTestPosition.Put(state, "RUNE", "OGN·089/298", "P1", "RUNE_DECK");
        if (wheel) state = RadGearTestPosition.Put(state, "WHEEL", Wheel, "P1", "BASE");
        return new Driver(RadGearTestPosition.Put(state, "SPELL", Warp, "P1", "HAND"));
    }

    [Fact]
    public async Task GhostBayPaymentTriggerResolvesBeforeJarsEarlierTargetDraw()
    {
        var game = GhostBay();
        await game.Act("P1", new PlayCardCommand("SPELL", Warp, ["ALLY"], OptionalCosts: ["RETURN_FRIENDLY_UNIT:ALLY"]));
        Assert.Empty(game.State.TriggerQueue);
        Assert.Equal(["SPELL", "ALLY", "BF"], game.State.StackItems.Select(i => i.SourceObjectId));
        Assert.DoesNotContain(CommandTypes.OrderTriggers, game.PromptFor("P1").EnabledActions());
        Assert.Equal(game.State.StackItems[^1].StackItemId, game.State.PendingPayment!.ResolvingStackItemId);
        await Pay(game);
        await game.Top();
        Assert.Contains("RUNE", game.State.PlayerZones["P1"].Base);
        Assert.True(game.State.CardObjects["RUNE"].IsExhausted);
        Assert.DoesNotContain("P1-D0", game.State.PlayerZones["P1"].Hand);
        await game.Top();
        Assert.Contains("P1-D0", game.State.PlayerZones["P1"].Hand);
        Assert.Equal(["RUNES_CALLED", "CARD_DRAWN"], game.Events().Select(e => e.Event.Kind)
            .Where(kind => kind is "RUNES_CALLED" or "CARD_DRAWN"));
        await game.Top();
        await game.Replay();
    }

    [Fact]
    public async Task OnlyTheTwoTargetSkillsCanTradePlacesBelowGhostBay()
    {
        var game = GhostBay(wheel: true);
        await game.Act("P1", new PlayCardCommand("SPELL", Warp, ["ALLY"], OptionalCosts: ["RETURN_FRIENDLY_UNIT:ALLY"]));
        await game.ColdCheckpoint();
        var queue = game.State.TriggerQueue;
        var bay = Assert.Single(queue, t => t.SourceObjectId == "BF").TriggerId;
        var targets = queue.Where(t => t.TriggeredByEventKind == "TARGET_CONFIRMED").Select(t => t.TriggerId).ToArray();
        Assert.Equal(2, targets.Length);
        await RadGearTestPosition.Reject(game.State, "P1", new OrderTriggersCommand(OrderedTriggerIds: [targets[0], bay, targets[1]]));
        foreach (var order in new[] { targets, targets.Reverse().ToArray() })
        {
            var branch = game.Fork();
            await branch.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: [bay, ..order]));
            Assert.Equal("BF", branch.State.StackItems[^1].SourceObjectId);
            Assert.Equal(order.Reverse().Select(id => queue.Single(t => t.TriggerId == id).SourceObjectId),
                branch.State.StackItems.Skip(1).Take(2).Select(i => i.SourceObjectId));
            await CommonTriggerTimingTests.Settle(branch, "PAY");
            Assert.Equal(2, branch.Events().Count(e => e.Event.Kind == "CARD_DRAWN"));
            await branch.Replay();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlySplitTargetAndBoonCostWhenEveryTriggerHasAKnownMoment(bool lethal)
    {
        const string glory = "OGN·207/298";
        var state = RadGearTestPosition.Put(RadGearTestPosition.Create("OGN·292/298"), "ALLY", "OGN·096/298", "P1", "BATTLEFIELD", "BF");
        state = CommonTriggerTimingTests.Change(state, "ALLY", c => c with {
            Power = c.Power + 1, BoonCount = 1, Damage = lethal ? c.Power : 0, Tags = [.. c.Tags, CardObjectTags.Boon] });
        state = RadGearTestPosition.Put(state, "DRAGON", "SFD·101/221", "P1", "BASE");
        var game = new Driver(RadGearTestPosition.Put(state, "GLORY", glory, "P1", "HAND"));
        Assert.True(CardBehaviorRegistry.TryGetByCardNo(glory, out var behavior));
        var cost = Assert.Single(CoreRuleEngine.BoonPlayCostChoices(game.State, "P1", behavior)).Id;
        await game.Act("P1", new PlayCardCommand("GLORY", glory, ["ALLY"], OptionalCosts: [cost]));

        if (lethal)
        {
            // The Sentinel's last breath has no payment receipt. Allow even the tree to resolve first.
            Assert.Contains("ALLY", game.State.PlayerZones["P1"].Graveyard);
            await game.ColdCheckpoint();
            var queue = game.State.TriggerQueue;
            Assert.Equal(3, queue.Count);
            Assert.All(queue, trigger => Assert.Null(trigger.InstructionOrder));
            string[] order = ["BF", "ALLY", "DRAGON"];
            var ids = order.Select(source => queue.Single(t => t.SourceObjectId == source).TriggerId).ToArray();
            await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: ids));
            Assert.Equal(order, game.State.StackItems.Skip(1).Reverse().Select(i => i.SourceObjectId));
        }
        else
        {
            Assert.Empty(game.State.TriggerQueue);
            Assert.Equal(["GLORY", "BF", "DRAGON"], game.State.StackItems.Select(i => i.SourceObjectId));
        }
        await CommonTriggerTimingTests.Settle(game, "PAY");
        Assert.Equal(lethal ? 2 : 1, game.Events().Count(e => e.Event.Kind == "CARD_DRAWN"));
        await game.Replay();
    }

    [Fact]
    public async Task RivenFromLuxDuringAltarPaymentResolvesBeforeTheEarlierWheelTriggerAfterRecovery()
    {
        const string glory = "OGN·207/298";
        var state = RadGearTestPosition.Put(RadGearTestPosition.Create("UNL-206/219"), "ALLY", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        state = CommonTriggerTimingTests.Change(state, "ALLY", c => c with {
            Power = c.Power + 1, BoonCount = 1, Damage = c.Power, Tags = [.. c.Tags, CardObjectTags.Boon] });
        state = RadGearTestPosition.Put(state, "WHEEL", Wheel, "P1", "BASE");
        state = RadGearTestPosition.Put(state, "LUX", "OGS·014/024", "P1", "BASE");
        state = RadGearTestPosition.Put(state, "RIVEN", "RAD·114/167", "P1", "BASE");
        state = RadGearTestPosition.Put(state, "GLORY", glory, "P1", "HAND");
        var game = new Driver(CommonTriggerTimingTests.Turn(state, "P2"));
        await game.Act("P2", new MoveUnitCommand("ENEMY", "BASE", "BATTLEFIELD:BF", []));
        await game.Act("P2", new PassFocusCommand());
        Assert.True(game.State.BattleState.IsActive);
        Assert.True(CardBehaviorRegistry.TryGetByCardNo(glory, out var behavior));
        var cost = Assert.Single(CoreRuleEngine.BoonPlayCostChoices(game.State, "P1", behavior)).Id;
        await game.Act("P1", new PlayCardCommand("GLORY", glory, ["ALLY"], OptionalCosts: [cost]));

        var chosenAt = game.State.Tick;
        var altar = game.State.PendingRuleChoice!.Request;
        Assert.Contains(altar.Options, o => o.Id.StartsWith("ALTAR:ALLY:BF", StringComparison.Ordinal));
        var lux = Assert.Single(altar.Options, o => o.Id.StartsWith("RESOURCE:LUX:", StringComparison.Ordinal));
        await game.Act("P1", new PayCostCommand(altar.Id, "RULE_REPLACEMENT", [lux.Id]));
        Assert.True(game.State.CardObjects["LUX"].IsExhausted);
        Assert.Equal(2, game.State.RunePools["P1"].SpellOnlyMana);
        var riven = Assert.Single(game.State.TriggerQueue);
        Assert.Equal("RIVEN", riven.SourceObjectId);
        Assert.Equal(game.State.Tick, riven.EnqueuedAtTick);
        Assert.True(riven.EnqueuedAtTick > chosenAt);
        await game.ColdCheckpoint();

        var resumed = game.State.PendingRuleChoice!.Request;
        await game.Act("P1", new PayCostCommand(resumed.Id, "RULE_REPLACEMENT", ["DECLINE"]));
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(["GLORY", "WHEEL", "RIVEN"], game.State.StackItems.Select(i => i.SourceObjectId));
        var queued = Assert.Single(game.Events(), e => e.Event.Kind == "TRIGGER_QUEUED"
            && Equals(e.Event.Payload["sourceObjectId"], "WHEEL"));
        Assert.Equal(chosenAt, queued.Event.Payload["enqueuedAtTick"]);
        await Pay(game);
        Assert.True(game.State.CardObjects["WHEEL"].IsExhausted);
        await game.Top();
        Assert.Equal(6, game.State.CardObjects["RIVEN"].Power);
        Assert.DoesNotContain("P1-D0", game.State.PlayerZones["P1"].Hand);
        await game.Top();
        Assert.Contains("P1-D0", game.State.PlayerZones["P1"].Hand);
        await game.Top();
        await game.Replay();
    }

    [Fact]
    public async Task NeitherRejectedPlayNorReturningJarAsCostAloneCountsAsTargetingHim()
    {
        var state = RadGearTestPosition.Put(RadGearTestPosition.Create("OGN·292/298"), "JAR", Jar, "P1", "BATTLEFIELD", "BF");
        state = RadUnitEffectTestFixture.Place(state, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        state = RadGearTestPosition.Put(state, "SPELL", Warp, "P1", "HAND");
        // CN 357.3: another friendly unit can pay, so the target may not.
        await RadGearTestPosition.Reject(state, "P1", new PlayCardCommand("SPELL", Warp, ["JAR"], OptionalCosts: ["RETURN_FRIENDLY_UNIT:JAR"]));
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("SPELL", Warp, ["ENEMY"], OptionalCosts: ["RETURN_FRIENDLY_UNIT:JAR"]));
        Assert.Contains("JAR", game.State.PlayerZones["P1"].Hand);
        Assert.Single(game.State.StackItems);
        Assert.DoesNotContain("BATTLEFIELD_FRIENDLY_SPELL_DRAW_USED:P1:BF", game.State.UntilEndOfTurnEffects);
        await game.Top();
        await game.Replay();
    }

    [Fact]
    public async Task WheelSeesUdyrTargetHimselfBeforeHisBoonCostDestroysHim()
    {
        var state = RadGearTestPosition.Put(Position(Wheel), "ALLY", "OGN·157/298", "P1", "BATTLEFIELD", "BF");
        state = CommonTriggerTimingTests.Change(state, "ALLY", c => c with {
            Power = 7, BoonCount = 1, Damage = 6, Tags = [.. c.Tags, CardObjectTags.Boon] });
        var game = new Driver(state);
        await game.Act("P1", new ActivateAbilityCommand("ALLY", "CONSUME_BOON_STUN_UNIT", ["ALLY"]));
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal("SOURCE", game.State.StackItems[^1].SourceObjectId);
        await Pay(game);
        await game.Top();
        Assert.Contains("P1-D0", game.State.PlayerZones["P1"].Hand);
        await game.Top();
        Assert.DoesNotContain("STUNNED", game.State.CardObjects["ALLY"].UntilEndOfTurnEffects);
        await game.Replay();
    }

    [Fact]
    public async Task JarDrawsWhenItsControllerConfirmsItAsASpellTargetBeforeThatSpellResolves()
    {
        var game = new Driver(Position(Jar)); var power = game.State.CardObjects["SOURCE"].Power;
        await game.Act("P1", new PlayCardCommand("SPELL", Boost, ["SOURCE"]));
        Assert.Equal(2, game.State.StackItems.Count); Assert.Null(game.State.PendingPayment);
        var trigger = game.State.StackItems[^1]; Assert.Equal("CAPTURED_UNIT_EVENT_ABILITY", trigger.EffectKind);
        Assert.True(trigger.UnitEvent!.TargetSelection!.Spell);
        Assert.Equal("SOURCE", trigger.UnitEvent.Other!.Binding.ObjectId); Assert.Empty(trigger.TargetObjectIds);
        await game.Top(); Assert.Contains("P1-D0", game.State.PlayerZones["P1"].Hand);
        Assert.Equal(power, game.State.CardObjects["SOURCE"].Power);
        await game.Top(); Assert.Equal(power + 2, game.State.CardObjects["SOURCE"].Power);
        await game.Replay();
    }

    [Fact]
    public async Task JarDrawsTwiceWhenStarfallSelectsItTwice()
    {
        const string starfall = "OGN·029/298";
        var game = new Driver(AttackDamageDistributionTests.Spell(Position(Jar), "FALL", starfall, "P1"));
        await game.Act("P1", new PlayCardCommand("FALL", starfall, ["SOURCE", "SOURCE"]));
        var draws = game.State.TriggerQueue;
        Assert.Equal(2, draws.Count);
        Assert.All(draws, trigger => Assert.Equal("SOURCE", trigger.SourceObjectId));
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: draws.Select(t => t.TriggerId).ToArray()));
        await game.Top();
        await game.Top();
        Assert.Contains("P1-D0", game.State.PlayerZones["P1"].Hand);
        Assert.Contains("P1-D1", game.State.PlayerZones["P1"].Hand);
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "CARD_DRAWN"));
        await game.Top();
        await game.Replay();
    }

    [Theory]
    [InlineData("other-unit")] [InlineData("opponent")] [InlineData("ability")]
    public async Task JarIgnoresOtherUnitsOpponentsAndNonSpellAbilities(string branch)
    {
        var initial = Position(Jar);
        if (branch == "opponent") {
            initial = AttackDamageDistributionTests.Spell(initial, "THEIR", Boost, "P2");
            initial = initial with { TurnPlayerId = "P2", ActivePlayerId = "P2" };
        }
        if (branch == "ability") initial = RadGearTestPosition.Put(initial, "FLOCK", "RAD·027/167", "P1", "BASE");
        var game = new Driver(initial);
        if (branch == "ability") {
            var ability = Assert.Single(P4ActivatedAbilityCatalog.GetAll(), a => a.SourceCardNo == "RAD·027/167"
                && a.Kind == ActivatedAbilityKinds.GrantUnitBoonOrTemporaryPower);
            await game.Act("P1", new ActivateAbilityCommand("FLOCK", ability.AbilityId, ["SOURCE"]));
        } else await game.Act(branch == "opponent" ? "P2" : "P1",
            new PlayCardCommand(branch == "opponent" ? "THEIR" : "SPELL", Boost,
                [branch == "other-unit" ? "ALLY" : "SOURCE"]));
        Assert.Single(game.State.StackItems); Assert.Empty(game.State.TriggerQueue);
        Assert.Null(game.State.PendingPayment); await game.Top();
        Assert.Equal(initial.PlayerZones["P1"].MainDeck, game.State.PlayerZones["P1"].MainDeck);
        await game.Replay();
    }

    [Fact]
    public async Task ReturningJarInResponseKeepsBothEarnedDrawsAndMasksTheDepartedSource()
    {
        var game = new Driver(AttackDamageDistributionTests.Spell(Position(Jar), "RETURN", "OGN·104/298", "P1"));
        await game.Act("P1", new PlayCardCommand("SPELL", Boost, ["SOURCE"]));
        var original = game.State.StackItems[^1].StackItemId;
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["SOURCE"]));
        await game.Top(); await game.Top(); Assert.Contains("SOURCE", game.State.PlayerZones["P1"].Hand);
        var pending = JsonSerializer.SerializeToElement(ResolutionResult.BuildSnapshots(game.State)["P2"].Stack,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var captured = Assert.Single(pending.EnumerateArray(), item => item.GetProperty("stackItemId").GetString() == original);
        Assert.DoesNotContain("SOURCE", JsonSerializer.Serialize(captured));
        await game.Top(); await game.Top();
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "CARD_DRAWN")); await game.Replay();
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task WheelPaysOneManaAndExhaustsForSpellOrAbilityTargetsBeforeDrawing(bool ability)
    {
        var initial = Position(Wheel);
        if (ability) initial = RadGearTestPosition.Put(initial, "FLOCK", "RAD·027/167", "P1", "BASE");
        var game = new Driver(initial);
        if (ability) {
            var action = Assert.Single(P4ActivatedAbilityCatalog.GetAll(), a => a.SourceCardNo == "RAD·027/167"
                && a.Kind == ActivatedAbilityKinds.GrantUnitBoonOrTemporaryPower);
            await game.Act("P1", new ActivateAbilityCommand("FLOCK", action.AbilityId, ["ALLY"]));
        } else await game.Act("P1", new PlayCardCommand("SPELL", Boost, ["ALLY"]));
        Assert.Equal(1, game.State.PendingPayment!.ManaCost); Assert.Equal(0, game.State.PendingPayment.PowerCost);
        var pool = game.State.RunePools["P1"]; Assert.False(game.State.CardObjects["SOURCE"].IsExhausted);
        await Pay(game); Assert.Equal(pool.Mana - 1, game.State.RunePools["P1"].Mana);
        Assert.Equal(pool.TotalPower, game.State.RunePools["P1"].TotalPower);
        Assert.True(game.State.CardObjects["SOURCE"].IsExhausted);
        Assert.DoesNotContain("P1-D0", game.State.PlayerZones["P1"].Hand);
        await game.Top(); Assert.Contains("P1-D0", game.State.PlayerZones["P1"].Hand);
        await game.Top(); await game.Replay();
    }

    [Fact]
    public async Task WheelObservesTheFriendlyTargetConfirmedForAnEarnedMovementSkill()
    {
        var s = RadGearTestPosition.Put(Position(Wheel), "KATO", "SFD·112/221", "P1", "BASE");
        var game = new Driver(s);
        await game.Act("P1", new MoveUnitCommand("KATO", "BASE", "BATTLEFIELD:BF", []));
        var confirmation = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("KATO", confirmation.SourceObjectId);
        Assert.Null(game.State.PendingPayment);
        await game.Act("P1", new ChooseCardsCommand(confirmation.ChoiceId, confirmation.ChoiceWindow, ["ALLY"]));
        Assert.Equal(1, game.State.PendingPayment!.ManaCost);
        Assert.Equal("SOURCE", Assert.Single(game.State.StackItems,
            item => item.StackItemId == game.State.PendingPayment.ResolvingStackItemId).SourceObjectId);
        var mana = game.State.RunePools["P1"].Mana;
        var before = game.State.CardObjects["ALLY"].Power;
        await Pay(game);
        Assert.Equal(mana - 1, game.State.RunePools["P1"].Mana);
        Assert.True(game.State.CardObjects["SOURCE"].IsExhausted);
        var wheel = game.State.StackItems[^1];
        Assert.Equal("SOURCE", wheel.SourceObjectId);
        Assert.False(wheel.UnitEvent!.TargetSelection!.Spell);
        Assert.Equal("ALLY", wheel.UnitEvent.Other!.Binding.ObjectId);
        await game.Top();
        Assert.Contains("P1-D0", game.State.PlayerZones["P1"].Hand);
        Assert.Equal(before, game.State.CardObjects["ALLY"].Power);
        await game.Top();
        Assert.Equal(before + 3, game.State.CardObjects["ALLY"].Power);
        Assert.Single(game.Events(), e => e.Event.Kind == "CARD_DRAWN");
        await game.Replay();
    }

    [Theory]
    [InlineData("decline")] [InlineData("no-mana")] [InlineData("exhausted")]
    [InlineData("enemy-target")] [InlineData("opponent")]
    public async Task WheelRequiresTheFriendlyTargetAndAnAcceptedPayableCost(string branch)
    {
        var initial = Position(Wheel);
        if (branch == "no-mana") initial = initial with { RunePools = new Dictionary<string, RunePool>(initial.RunePools) {
            ["P1"] = new(2, 30) } };
        if (branch == "exhausted") initial = initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["SOURCE"] = initial.CardObjects["SOURCE"] with { IsExhausted = true } } };
        if (branch == "opponent") {
            initial = AttackDamageDistributionTests.Spell(initial, "THEIR", Boost, "P2");
            initial = initial with { TurnPlayerId = "P2", ActivePlayerId = "P2" };
        }
        var game = new Driver(initial); await game.Act(branch == "opponent" ? "P2" : "P1",
            new PlayCardCommand(branch == "opponent" ? "THEIR" : "SPELL", Boost, [branch == "enemy-target" ? "ENEMY" : "ALLY"]));
        if (branch is "decline" or "no-mana") await Pay(game, false);
        Assert.Null(game.State.PendingPayment); Assert.Single(game.State.StackItems);
        await game.Top(); Assert.Equal(initial.PlayerZones["P1"].MainDeck, game.State.PlayerZones["P1"].MainDeck);
        Assert.Equal(branch == "exhausted", game.State.CardObjects["SOURCE"].IsExhausted);
        await game.Replay();
    }

    [Fact]
    public async Task RepeatedTargetSelectionsEarnSeparateWheelTriggersButCanOnlyExhaustOnce()
    {
        var game = new Driver(Position(Wheel));
        await game.Act("P1", new PlayCardCommand("SPELL", Boost, ["ALLY"], OptionalCosts: ["ECHO"],
            RepeatChoices: [new("", ["ALLY"])]));
        Assert.Equal(2, game.State.TriggerQueue.Count);
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: game.State.TriggerQueue.Select(t => t.TriggerId).ToArray()));
        await Pay(game); await game.Top(); Assert.Null(game.State.PendingPayment); Assert.Single(game.State.StackItems);
        await game.Top(); Assert.Single(game.Events(), e => e.Event.Kind == "CARD_DRAWN"); await game.Replay();
    }

    [Fact]
    public async Task AnEquipmentActuallyAnimatedByOriannaIsAFriendlyUnitTargetForTheWheel()
    {
        var initial = Position(Wheel);
        initial = OriannaEquipmentConsumerFixture.WithResources(initial with {
            CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
                ["LEGEND"] = OfficialGarenConquestBattlefieldCountTests.Printed("LEGEND", "RAD·145/167", "P1") },
            PlayerZones = new Dictionary<string, PlayerZones>(initial.PlayerZones) {
                ["P1"] = initial.PlayerZones["P1"] with { LegendZone = ["LEGEND"] } },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(initial.ObjectLocations) {
                ["LEGEND"] = new("P1", "LEGEND") } });
        var game = new Driver(initial);
        await OriannaEquipmentConsumerFixture.AnimateAtNextOwnMain(game, "SOURCE");
        Assert.Contains(CardObjectTags.UnitCard, game.State.CardObjects["SOURCE"].Tags);
        Assert.Contains(CardObjectTags.EquipmentCard, game.State.CardObjects["SOURCE"].Tags);
        var prefix = game.Events().Length;
        await game.Act("P1", new PlayCardCommand("SPELL", Boost, ["SOURCE"]));
        Assert.True(game.State.StackItems[^1].UnitEvent!.TargetSelection!.EquipmentUnit);
        await Pay(game); await game.Top(); await game.Top();
        Assert.Single(game.Events().Skip(prefix), e => e.Event.Kind == "CARD_DRAWN"); await game.Replay();
    }

    [Fact]
    public async Task OrdinaryEquipmentCannotBeSubmittedAsAUnitTargetToInventADraw()
        => await RadGearTestPosition.Reject(Position(Wheel), "P1", new PlayCardCommand("SPELL", Boost, ["SOURCE"]));

    [Theory]
    [InlineData("erase")] [InlineData("duplicate")] [InlineData("not-spell")] [InlineData("equipment-flag")]
    public async Task RecoveryRejectsErasedDuplicatedOrForgedTargetSelectionCaptures(string branch)
    {
        var game = new Driver(Position(Jar)); await game.Act("P1", new PlayCardCommand("SPELL", Boost, ["SOURCE"]));
        var state = game.State; var spell = state.StackItems[0]; var skill = state.StackItems[1];
        var selection = branch == "equipment-flag" ? skill.UnitEvent!.TargetSelection! with { EquipmentUnit = true }
            : skill.UnitEvent!.TargetSelection! with { Spell = false };
        var forged = state with { StackItems = branch switch {
            "erase" => [spell], "duplicate" => [spell, skill, skill],
            _ => [spell, skill with { UnitEvent = skill.UnitEvent! with {
                TargetSelection = selection } }] } };
        Assert.NotEmpty(ArmamentGrantedCombatTriggerTests.Errors(game, forged));
    }
}
