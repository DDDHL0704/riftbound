using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class HookDeckPlayTests
{
    internal const string Hook="OGN·242/298";

    private static MatchState HelmetPosition(string hostCardNo = "OGN·219/298")
    {
        var initial = RadGearTestPosition.Put(Position(hostCardNo), "HELMET", "OGN·228/298", "P1", "BASE");
        Assert.True(BoonRules.TryGrant(initial.CardObjects["HOST"], initial.PlayerZones, initial.CardObjects, out var host));
        return initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) { ["HOST"] = host } };
    }

    // DOC-15 §2.1: the death occurs before the Hook places its chosen card on the chain.
    [Fact]
    public async Task HelmetMustChooseBeforeTheHookUnitCanEnter()
    {
        var initial = RadGearTestPosition.Put(HelmetPosition(), "FRIEND", "OGN·219/298", "P1", "BASE");
        var game = Driver(initial, "helmet-before-entrant");
        await Activate(game);
        await game.Top();
        await DeckPlaySequenceTests.Select(game, "HOOK_TOP");
        var moved = Assert.Single(game.Events(), e => e.Event.Kind == "TRIGGERS_MOVED_TO_STACK");
        Assert.Equal(game.State.StackItems[^1].StackItemId, moved.Event.Payload["topStackItemId"]);
        var target = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("TRIGGER_CONFIRMATION", target.ChoiceWindow);
        Assert.Contains("FRIEND", target.LegalObjectIds);
        Assert.DoesNotContain("HOOK_TOP", target.LegalObjectIds);
        Assert.Null(game.State.PendingEffectPlay);
        await game.Act("P1", new ChooseCardsCommand(target.ChoiceId, target.ChoiceWindow, ["FRIEND"]));
        await game.Act("P1", new PlayCardCommand("HOOK_TOP", "OGN·096/298", []));
        await game.Top();
        Assert.Equal(1, game.State.CardObjects["FRIEND"].BoonCount);
        Assert.Equal(0, game.State.CardObjects["HOOK_TOP"].BoonCount);
        await RideTheWindCurrentMovementTests.Replay(initial, game);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task HelmetConfirmsBeforeObservedPlayAndHookPlay(bool playObserved, bool orderHelmets)
    {
        var initial = DeckObservationPlayTests.WithNocturne(
            RadGearTestPosition.Put(HelmetPosition(), "FRIEND", "OGN·219/298", "P1", "BASE"), "HOOK_OTHER", "P1");
        if (orderHelmets)
        {
            initial = RadGearTestPosition.Put(initial, "HELMET2", "OGN·228/298", "P1", "BASE");
            initial = RadGearTestPosition.Put(initial, "FRIEND2", "OGN·219/298", "P1", "BASE");
        }
        var game = Driver(initial, $"helmet-observed-{playObserved}-{orderHelmets}");
        await Activate(game);
        await game.Top();
        await DeckObservationPlayTests.Decide(game, true);
        await DeckPlaySequenceTests.Select(game, "HOOK_TOP");

        if (orderHelmets)
        {
            Assert.Null(game.State.PendingEffectPlay);
            await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: CoreRuleEngine.TriggerResolutionOrderIds(game.State)));
            var moved = Assert.Single(game.Events(), e => e.Event.Kind == "TRIGGERS_MOVED_TO_STACK");
            Assert.Equal(game.State.StackItems[^1].StackItemId, moved.Event.Payload["topStackItemId"]);
        }
        foreach (var recipient in orderHelmets ? new[] { "FRIEND", "FRIEND2" } : new[] { "FRIEND" })
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.StartsWith("HELMET", choice.SourceObjectId);
            Assert.DoesNotContain("HOOK_OTHER", choice.LegalObjectIds);
            Assert.DoesNotContain("HOOK_TOP", choice.LegalObjectIds);
            Assert.Null(game.State.PendingEffectPlay);
            await DeckPlaySequenceTests.Select(game, recipient);
        }
        var observed = Assert.IsType<PendingEffectPlayState>(game.State.PendingEffectPlay);
        Assert.Equal("HOOK_OTHER", Assert.Single(observed.Sources).Key);
        if (playObserved)
            await game.Act("P1", new PlayCardCommand("HOOK_OTHER", DeckObservationPlayTests.Nocturne, []));
        else
            await game.Act("P1", new ChooseCardsCommand(observed.ChoiceId, "EFFECT_PLAY", []));
        await game.Act("P1", new PlayCardCommand("HOOK_TOP", "OGN·096/298", []));
        await game.Top();
        if (orderHelmets)
        {
            await game.Top();
            Assert.Equal(1, game.State.CardObjects["FRIEND2"].BoonCount);
        }
        Assert.Equal(1, game.State.CardObjects["FRIEND"].BoonCount);
        Assert.Equal(playObserved, game.State.PlayerZones["P1"].Base.Contains("HOOK_OTHER"));
        await RideTheWindCurrentMovementTests.Replay(initial, game);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HelmetAndLastBreathInsightShareOneDeathBeforeTheObservedPlay(bool helmetFirst)
    {
        var initial = DeckObservationPlayTests.WithNocturne(
            RadGearTestPosition.Put(HelmetPosition("UNL-062/219"), "FRIEND", "OGN·219/298", "P1", "BASE"), "HOOK_OTHER", "P1");
        var game = Driver(initial, $"helmet-insight-{helmetFirst}");
        await Activate(game);
        await game.Top();
        await DeckObservationPlayTests.Decide(game, true);
        await DeckPlaySequenceTests.Select(game, "HOOK_TOP");

        var group = Assert.Single(CoreRuleEngine.TriggerOrderGroups(game.State));
        Assert.Equal(2, group.Length);
        var helmet = Assert.Single(game.State.TriggerQueue, t => t.SourceObjectId == "HELMET");
        var insight = Assert.Single(game.State.TriggerQueue, t => t.InsightContext is not null);
        Assert.Equal(Assert.Single(game.State.ObservedDeckPlays!).Id, insight.BeforeDeckSlotId);
        var order = new[] { helmet.TriggerId, insight.TriggerId };
        if (!helmetFirst) Array.Reverse(order);
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: order));
        Assert.Equal("HELMET", game.State.PendingCardChoice!.SourceObjectId);
        await DeckPlaySequenceTests.Select(game, "FRIEND");
        var observed = Assert.IsType<PendingEffectPlayState>(game.State.PendingEffectPlay);
        Assert.Contains("HOOK_OTHER", observed.Sources.Keys);
        await game.Act("P1", new ChooseCardsCommand(observed.ChoiceId, "EFFECT_PLAY", []));
        await game.Act("P1", new PlayCardCommand("HOOK_TOP", "OGN·096/298", []));
        Assert.Equal(helmetFirst ? "HELMET" : "HOST", game.State.StackItems[^1].SourceObjectId);
        await game.Top();
        await game.Top();
        Assert.Equal(1, game.State.CardObjects["FRIEND"].BoonCount);
        await RideTheWindCurrentMovementTests.Replay(initial, game);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheFirstObservedDecisionDoesNotPutItsCardBackIntoTheHookLook(bool playFirst)
    {
        var initial = DeckObservationPlayTests.WithNocturne(
            RadGearTestPosition.Put(Position("OGN·219/298"), "NOCT2", DeckObservationPlayTests.Nocturne, "P1", "MAIN_DECK"), "HOOK_OTHER", "P1");
        var game = Driver(initial, $"hook-two-observed-{playFirst}");
        await Activate(game);
        await game.Top();
        await DeckObservationPlayTests.Decide(game, true);
        await DeckObservationPlayTests.Decide(game, true);
        await DeckPlaySequenceTests.Select(game, "HOOK_TOP");
        var first = Assert.IsType<PendingEffectPlayState>(game.State.PendingEffectPlay);
        var firstId = Assert.Single(first.Sources).Key;
        if (playFirst)
            await game.Act("P1", new PlayCardCommand(firstId, DeckObservationPlayTests.Nocturne, []));
        else
            await game.Act("P1", new ChooseCardsCommand(first.ChoiceId, "EFFECT_PLAY", []));

        // The driver has cold-restored the choice for the second observed card.
        var second = Assert.IsType<PendingEffectPlayState>(game.State.PendingEffectPlay);
        Assert.NotEqual(firstId, Assert.Single(second.Sources).Key);
        await game.Act("P1", new ChooseCardsCommand(second.ChoiceId, "EFFECT_PLAY", []));
        await game.Act("P1", new PlayCardCommand("HOOK_TOP", "OGN·096/298", []));
        Assert.Contains("HOOK_TOP", game.State.PlayerZones["P1"].Base);
        Assert.Contains(Assert.Single(second.Sources).Key, game.State.PlayerZones["P1"].Banished);
        Assert.Contains(firstId, playFirst ? game.State.PlayerZones["P1"].Base : game.State.PlayerZones["P1"].Banished);
        await RideTheWindCurrentMovementTests.Replay(initial, game);
    }

    [Fact]
    public async Task BrightFutureKeepsTheUntargetedBanishTriggerBelowBothSpells()
    {
        const string spell = "UNL-091/219";
        var initial = ZedLegendBanishTests.Legend(DeckPlaySequenceTests.TopCard(DeckPlaySequenceTests.TopCard(
            DeckPlaySequenceTests.Position(DeckPlaySequenceTests.BrightFuture), "P1_TOP", spell), "P2_TOP", spell));
        initial = initial with { RunePools = new Dictionary<string, RunePool>(initial.RunePools) { ["P2"] = new(0, 20) } };
        var game = Driver(initial, "bright-future-legend");
        await game.Act("P1", new PlayCardCommand("PARENT", DeckPlaySequenceTests.BrightFuture, []));
        await game.Top();
        await DeckPlaySequenceTests.Select(game, "P1_TOP");
        await DeckPlaySequenceTests.Select(game, "P2_TOP");
        foreach (var player in new[] { "P2", "P1" })
            await game.Act(player, new PlayCardCommand(player + "_TOP", spell, []));
        Assert.Equal(["LEGEND", "P2_TOP", "P1_TOP"], game.State.StackItems.Select(s => s.SourceObjectId));
        await game.Top();
        await game.Top();
        Assert.False(game.State.CardObjects["LEGEND"].IsEmpowered);
        await game.Top();
        Assert.True(game.State.CardObjects["LEGEND"].IsEmpowered);
        await RideTheWindCurrentMovementTests.Replay(initial, game);
    }

    [Fact]
    public async Task EchoInsightConfirmsRecycleBeforeDrawBeforeTheObservedPlay()
    {
        var initial = RadGearTestPosition.Put(RadGearTestPosition.Create(), "KARMA", "OGN·235/298", "P2", "BATTLEFIELD", "OTHER");
        initial = RadGearTestPosition.Put(initial, "TAKE", "OGN·203/298", "P1", "HAND");
        initial = RadGearTestPosition.Put(initial, "GATE", "SFD·078/221", "P1", "BASE");
        initial = RadGearTestPosition.Put(initial, "GEM", "UNL-074/219", "P1", "BASE");
        initial = RadGearTestPosition.Put(initial, "SPELL", "VEN·056", "P1", "HAND");
        for (var i = 6; i < 12; i++)
            initial = RadGearTestPosition.Put(initial, "P1-D" + i,
                i == 7 ? DeckObservationPlayTests.Nocturne : "OGN·219/298", "P1", "MAIN_DECK");
        var game = Driver(initial, "echo-recycle-draw-observe");
        await game.Act("P1", new PlayCardCommand("TAKE", "OGN·203/298", ["KARMA"]));
        await game.Top();
        await game.Act("P1", new ActivateAbilityCommand("GATE", P4ActivatedAbilityCatalog.NextSpellEchoAbilityId, []));
        await game.Top();
        await game.Act("P1", new PlayCardCommand("SPELL", "VEN·056", [], OptionalCosts: ["ECHO"]));
        await game.Top();
        await DeckPlaySequenceTests.Select(game, "P1-D0", "P1-D1", "P1-D2", "P1-D3", "P1-D4");
        await DeckObservationPlayTests.Decide(game, true);
        await DeckPlaySequenceTests.Select(game);
        await DeckPlaySequenceTests.Select(game, "P1-D8", "P1-D9", "P1-D10", "P1-D11");
        Assert.Empty(game.State.TriggerQueue);
        foreach (var source in new[] { "KARMA", "GEM" })
        {
            Assert.Equal(source, Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice).SourceObjectId);
            await DeckPlaySequenceTests.Select(game, "ALLY");
        }
        await game.Act("P1", new PlayCardCommand("P1-D7", DeckObservationPlayTests.Nocturne, []));
        Assert.Equal(["KARMA", "GEM"], game.State.StackItems.Select(i => i.SourceObjectId));
        await game.Top();
        Assert.Equal(0, game.State.CardObjects["ALLY"].BoonCount);
        await game.Top();
        Assert.Equal(1, game.State.CardObjects["ALLY"].BoonCount);
        await RideTheWindCurrentMovementTests.Replay(initial, game);
    }

    [Fact]
    public async Task TheLaterReflexiveEmpowerResolvesBeforeTheRecycleBoon()
    {
        const string unit = "OGN·219/298";
        var initial = RecycledCardBoonTests.AddKarma(Ven089PhysicalPaidPeekConsumerTests.Position(unit), "OGN·235/298");
        var game = new VenBasicFlowSpellTests.Driver(initial);
        await Ven089PhysicalPaidPeekConsumerTests.Open(game);
        await Ven089PhysicalPaidPeekConsumerTests.Select(game, "PEEK-0", true);
        await game.Act("P1", new PlayCardCommand("PEEK-0", unit, []));
        var target = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("KARMA", target.SourceObjectId);
        await game.Act("P1", new ChooseCardsCommand(target.ChoiceId, target.ChoiceWindow, ["PEEK-0"]));
        await game.ColdCheckpoint();
        await game.Top();
        Assert.True(game.State.CardObjects["PEEK-0"].IsEmpowered);
        Assert.Equal(0, game.State.CardObjects["PEEK-0"].BoonCount);
        await game.Top();
        Assert.Equal(1, game.State.CardObjects["PEEK-0"].BoonCount);
        await game.Replay();
    }

    [Fact]
    public async Task EchoInsightConfirmsTheFirstDrawTriggerBeforeTheSecondLookCanPlayAUnit()
    {
        var initial = DeckObservationPlayTests.WithNocturne(RadGearTestPosition.Put(
            RadGearTestPosition.Put(InsightRepeatTests.Position(), "GEM", "UNL-074/219", "P1", "BASE"),
            "FRIEND", "OGN·219/298", "P1", "BASE"), "D6", "P1");
        var game = Driver(initial, "echo-draw-before-observation");
        await game.Act("P1", new PlayCardCommand("SPELL", "VEN·056", [], OptionalCosts: ["ECHO"]));
        await game.Top();
        await DeckPlaySequenceTests.Select(game);
        await DeckPlaySequenceTests.Select(game, "D1", "D2", "D3", "D4", "D5");
        await DeckObservationPlayTests.Decide(game, true);
        await DeckPlaySequenceTests.Select(game);
        await DeckPlaySequenceTests.Select(game, "D3", "D4", "D5", "D7");
        var target = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("GEM", target.SourceObjectId);
        Assert.DoesNotContain("D6", target.LegalObjectIds);
        await DeckPlaySequenceTests.Select(game, "FRIEND");
        await game.Act("P1", new PlayCardCommand("D6", DeckObservationPlayTests.Nocturne, []));
        await game.Top();
        await RideTheWindCurrentMovementTests.Replay(initial, game);
    }

    [Fact]
    public async Task BothBrightFutureRecyclesConfirmBeforeEitherUnit()
    {
        var initial = DeckPlaySequenceTests.Position(DeckPlaySequenceTests.BrightFuture);
        foreach (var player in new[] { "P1", "P2" })
        {
            initial = RadGearTestPosition.Put(initial, player + "_EXTRA", "OGN·219/298", player, "MAIN_DECK");
            initial = RecycledCardBoonTests.AddKarma(initial, "OGN·235/298", player, player + "_K");
        }
        var game = Driver(initial, "bright-future-boons");
        await game.Act("P1", new PlayCardCommand("PARENT", DeckPlaySequenceTests.BrightFuture, []));
        await game.Top();
        await DeckPlaySequenceTests.Select(game, "P1_TOP");
        await DeckPlaySequenceTests.Select(game, "P2_TOP");
        foreach (var player in new[] { "P1", "P2" })
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Equal(player + "_K", choice.SourceObjectId);
            Assert.DoesNotContain(player + "_TOP", choice.LegalObjectIds);
            await DeckPlaySequenceTests.Select(game, player + "_K");
        }
        foreach (var player in new[] { "P2", "P1" })
            await game.Act(player, new PlayCardCommand(player + "_TOP", "OGN·096/298", []));
        await game.Top();
        await game.Top();
        Assert.Equal(1, game.State.CardObjects["P1_K"].BoonCount);
        Assert.Equal(1, game.State.CardObjects["P2_K"].BoonCount);
        await RideTheWindCurrentMovementTests.Replay(initial, game);
    }

    [Fact]
    public async Task EchoReinforceConfirmsEachRecycleBetweenSuccessivePlays()
    {
        const string card = SingleDeckPlaySequenceTests.Reinforce;
        var initial = RecycledCardBoonTests.AddKarma(DeckPlayPendingBeforeParentTests.EchoPosition(card), "OGN·235/298");
        var game = Driver(initial, "reinforce-boons");
        await game.Act("P1", new PlayCardCommand("PARENT", card, [], OptionalCosts: ["ECHO"]));
        await game.Top();
        await DeckPlaySequenceTests.Select(game, "P1_TOP");
        await DeckPlaySequenceTests.Select(game, "P1_SECOND");
        await game.Act("P1", new PlayCardCommand("P1_TOP", "OGN·096/298", []));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Contains("P1_TOP", choice.LegalObjectIds);
        Assert.DoesNotContain("P1_SECOND", choice.LegalObjectIds);
        await DeckPlaySequenceTests.Select(game, "P1_TOP");
        await game.Act("P1", new PlayCardCommand("P1_SECOND", "OGN·096/298", []));
        await DeckPlaySequenceTests.Select(game, "P1_SECOND");
        await game.Top();
        await game.Top();
        Assert.Equal(1, game.State.CardObjects["P1_TOP"].BoonCount);
        Assert.Equal(1, game.State.CardObjects["P1_SECOND"].BoonCount);
        await RideTheWindCurrentMovementTests.Replay(initial, game);
    }

    [Fact]
    public async Task WithoutAnotherUnitTheEarlierHelmetIsDiscardedBeforeEntry()
    {
        var initial = HelmetPosition();
        var game = Driver(initial, "helmet-no-target");
        await Activate(game);
        await game.Top();
        await DeckPlaySequenceTests.Select(game, "HOOK_TOP");
        Assert.NotNull(game.State.PendingEffectPlay);
        Assert.Single(game.State.StackItems);
        await game.Act("P1", new PlayCardCommand("HOOK_TOP", "OGN·096/298", []));
        Assert.Null(game.State.PendingCardChoice);
        Assert.Empty(game.State.StackItems);
        Assert.Equal(0, game.State.CardObjects["HOOK_TOP"].BoonCount);
        await RideTheWindCurrentMovementTests.Replay(initial, game);
    }

    [Fact]
    public async Task TwoEarlierHelmetsOrderFirstAndTheLaterRecycleCanTargetTheNewUnit()
    {
        var initial = RecycledCardBoonTests.AddKarma(HelmetPosition("OGN·096/298"), "OGN·235/298");
        initial = RadGearTestPosition.Put(initial, "HELMET2", "OGN·228/298", "P1", "BASE");
        initial = RadGearTestPosition.Put(initial, "FRIEND", "OGN·219/298", "P1", "BASE");
        var game = Driver(initial, "helmets-and-karma");
        await Activate(game);
        await game.Top();
        await DeckPlaySequenceTests.Select(game, "HOOK_TOP");
        await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: CoreRuleEngine.TriggerResolutionOrderIds(game.State)));
        foreach (var recipient in new[] { "FRIEND", "KARMA" })
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.StartsWith("HELMET", choice.SourceObjectId);
            Assert.DoesNotContain("HOOK_TOP", choice.LegalObjectIds);
            await DeckPlaySequenceTests.Select(game, recipient);
        }
        await game.Act("P1", new PlayCardCommand("HOOK_TOP", "OGN·096/298", []));
        Assert.Equal("KARMA", game.State.PendingCardChoice!.SourceObjectId);
        await DeckPlaySequenceTests.Select(game, "HOOK_TOP");
        await game.Top();
        Assert.Equal(1, game.State.CardObjects["HOOK_TOP"].BoonCount);
        // 被摧毁的警觉的哨兵还有绝念抽牌，和两顶头盔一起按玩家选定的顺序结算。
        Assert.Equal(3, game.State.StackItems.Count);
        Assert.Single(game.State.StackItems, i => i.LastBreathDraw is not null);
        await game.Top();
        await game.Top();
        await game.Top();
        Assert.Equal(1, game.State.CardObjects["FRIEND"].BoonCount);
        Assert.Equal(1, game.State.CardObjects["KARMA"].BoonCount);
        await RideTheWindCurrentMovementTests.Replay(initial, game);
    }

    [Fact]
    public async Task AUniqueEligibleUnitStillRequiresAnOptionalBanishChoiceAndRealFreePlayConfirmation()
    {
        var initial=Position();var driver=Driver(initial,"unique-unit");await Activate(driver);await driver.Top();
        Assert.Contains("HOST",driver.State.PlayerZones["P1"].Graveyard);
        var choice=Assert.IsType<PendingCardChoiceState>(driver.State.PendingCardChoice);Assert.Equal("DECK_PLAY_SELECTION",choice.ChoiceWindow);
        Assert.Equal(["HOOK_TOP"],choice.LegalObjectIds);Assert.Equal(0,choice.RequiredCount);
        await DeckPlaySequenceTests.Select(driver,"HOOK_TOP");
        Assert.Equal("STACK",driver.State.ObjectLocations["HOOK_TOP"].Zone);Assert.False(driver.State.PendingEffectPlay!.IgnoreAllCosts);
        var mana=driver.State.RunePools["P1"].Mana;await driver.Act("P1",new PlayCardCommand("HOOK_TOP","OGN·096/298",[]));
        Assert.Equal(mana,driver.State.RunePools["P1"].Mana);Assert.Contains("HOOK_TOP",driver.State.PlayerZones["P1"].Base);
        await RideTheWindCurrentMovementTests.Replay(initial,driver);
    }

    [Fact]
    public async Task TheControllerCanDeclineTheOnlyEligibleUnitWithoutAutomaticPlay()
    {
        var initial=Position();var driver=Driver(initial,"unique-decline");await Activate(driver);await driver.Top();
        var choice=driver.State.PendingCardChoice!;await driver.Act("P1",new ChooseCardsCommand(choice.ChoiceId,choice.ChoiceWindow,[]));
        Assert.Null(driver.State.PendingEffectPlay);Assert.Empty(driver.State.PlayerZones["P1"].Banished);
        Assert.DoesNotContain(driver.Events(),e=>e.Event.Kind=="UNIT_PLAYED_TO_BASE");
        Assert.Equal(2,Assert.Single(driver.Events(),e=>e.Event.Kind=="CARDS_RECYCLED").Event.Payload["count"]);
        await RideTheWindCurrentMovementTests.Replay(initial,driver);
    }

    [Theory]
    [InlineData("OGN·208/298")]
    [InlineData("SFD·044/221")]
    [InlineData("UNL-166/219")]
    [InlineData("RAD·061/167")]
    [InlineData("RAD·061a/167")]
    public async Task FreePendingPlayWaivesPrintedManaPowerAndPaysMandatoryAdditionalCosts(string card)
    {
        var initial=DeckPlaySequenceTests.TopCard(Position("SFD·148/221"),"HOOK_TOP",card);
        initial=HandDiscardObserverTests.Put(initial,"EXTRA","UNL-166/219","P1","BASE");
        initial=initial with {RunePools=new Dictionary<string,RunePool>(initial.RunePools){["P1"]=new(1,0,new Dictionary<string,int>{[RuneTrait.Yellow]=1})}};
        var driver=Driver(initial,"free-"+card.Replace('·','-').Replace('/','-'));await Activate(driver);await driver.Top();await DeckPlaySequenceTests.Select(driver,"HOOK_TOP");
        Assert.Equal(RunePool.Empty,driver.State.RunePools["P1"]);Assert.False(driver.State.PendingEffectPlay!.IgnoreAllCosts);
        var play=new PlayCardCommand("HOOK_TOP",card,[]);
        await RadGearTestPosition.Reject(driver.State,"P1",play);
        var fee=card=="SFD·044/221"?"RETURN_FRIENDLY_EQUIPMENT:GEAR":card.StartsWith("RAD·061",StringComparison.Ordinal)
            ?"RETURN_FRIENDLY_UNIT:EXTRA":card=="UNL-166/219"?"DESTROY_FRIENDLY_TRAIT_UNIT:EXTRA":"DESTROY_FRIENDLY_UNIT:EXTRA";
        await driver.Act("P1",play with {OptionalCosts=[fee]});Assert.Equal(RunePool.Empty,driver.State.RunePools["P1"]);
        if(card=="SFD·044/221")Assert.Contains("GEAR",driver.State.PlayerZones["P1"].Hand);
        else if(card.StartsWith("RAD·061",StringComparison.Ordinal))Assert.Contains("EXTRA",driver.State.PlayerZones["P1"].Hand);
        else Assert.Contains("EXTRA",driver.State.PlayerZones["P1"].Graveyard);
        Assert.Contains("HOOK_TOP",driver.State.PlayerZones["P1"].Base);await RideTheWindCurrentMovementTests.Replay(initial,driver);
    }

    [Fact]
    public async Task ARealReactionReturningTheTargetStillLooksButSuppliesNoKilledUnitMight()
    {
        var initial=AttackDamageDistributionTests.Spell(Position(),"RETURN","UNL-128/219","P2");
        initial=OfficialHoldSequenceTests.AddUnit(initial,"P2_TARGET","OGN·001/298","F","P2");initial=LocalDestructionRecallTests.At(initial,"P2_TARGET","P2","BASE");
        var driver=Driver(initial,"target-returned");await Activate(driver);await driver.Act("P1",new PassPriorityCommand());
        await driver.Act("P2",new PlayCardCommand("RETURN","UNL-128/219",["P2_TARGET","HOST"]));await driver.Top();await driver.Top();
        Assert.Contains("HOST",driver.State.PlayerZones["P1"].Hand);await LookWithoutALegalUnit(driver);
        Assert.DoesNotContain(driver.Events(),e=>e.Event.Kind=="UNIT_PLAYED_TO_BASE");
        Assert.Equal(2,Assert.Single(driver.Events(),e=>e.Event.Kind=="CARDS_RECYCLED").Event.Payload["count"]);
        await RideTheWindCurrentMovementTests.Replay(initial,driver);
    }

    [Fact]
    public async Task ActualAssembledMightIsCapturedBeforeTheTargetAndItsEquipmentLeaveTheField()
    {
        var initial=DeckPlaySequenceTests.TopCard(AttachedRuleTextTests.AddSong(Position("SFD·125/221"),"BOOST"),"HOOK_TOP","OGN·208/298");
        initial=HandDiscardObserverTests.Put(initial,"EXTRA","OGN·096/298","P1","BASE");
        initial=initial with {CardObjects=new Dictionary<string,CardObjectState>(initial.CardObjects){["BOOST"]=initial.CardObjects["BOOST"] with {CardNo="SFD·033/221"}}};
        var driver=Driver(initial,"real-assembled-might");await driver.Act("P1",new AssembleEquipmentCommand("BOOST","HOST",["ASSEMBLE_GREEN"]));await driver.Top();
        await Activate(driver);await driver.Top();Assert.Equal(5,driver.State.StackItems.Last().DestroyDeckPlay!.KilledMight);
        await DeckPlaySequenceTests.Select(driver,"HOOK_TOP");await driver.Act("P1",new PlayCardCommand("HOOK_TOP","OGN·208/298",[],OptionalCosts:["DESTROY_FRIENDLY_UNIT:EXTRA"]));
        Assert.Contains("EXTRA",driver.State.PlayerZones["P1"].Graveyard);
        Assert.Contains("HOOK_TOP",driver.State.PlayerZones["P1"].Base);await RideTheWindCurrentMovementTests.Replay(initial,driver);
    }

    [Fact]
    public async Task AnActuallyCreatedSandSoldierCanBeKilledAndItsMightSurvivesItsCessation()
    {
        var initial=AttackDamageDistributionTests.Spell(Position(),"SANDCRAFT","SFD·031/221","P1");var driver=Driver(initial,"actual-killed-token");
        await driver.Act("P1",new PlayCardCommand("SANDCRAFT","SFD·031/221",[]));await driver.Top();
        await driver.PlaceTokensInBase();
        var token=Assert.Single(driver.State.CardObjects.Values,c=>c.TokenFactoryCardNo==P6TokenFactoryCatalog.SandSoldierTokenCardNo).ObjectId;
        await Activate(driver,token);await driver.Top();Assert.False(driver.State.CardObjects.ContainsKey(token));
        Assert.Equal(2,driver.State.StackItems.Last().DestroyDeckPlay!.KilledMight);await DeckPlaySequenceTests.Select(driver,"HOOK_TOP");
        await driver.Act("P1",new PlayCardCommand("HOOK_TOP","OGN·096/298",[]));Assert.Contains("HOOK_TOP",driver.State.PlayerZones["P1"].Base);
        await RideTheWindCurrentMovementTests.Replay(initial,driver);
    }

    [Fact]
    public async Task ARealReturnReactionCanCeaseTheDeclaredTokenBeforeTheHookWithoutInventingKilledMight()
    {
        var initial=AttackDamageDistributionTests.Spell(Position(),"SANDCRAFT","SFD·031/221","P1");
        initial=AttackDamageDistributionTests.Spell(initial,"RETURN","UNL-128/219","P2");
        initial=OfficialHoldSequenceTests.AddUnit(initial,"P2_TARGET","OGN·001/298","F","P2");initial=LocalDestructionRecallTests.At(initial,"P2_TARGET","P2","BASE");
        var driver=Driver(initial,"declared-token-returned");await driver.Act("P1",new PlayCardCommand("SANDCRAFT","SFD·031/221",[]));await driver.Top();
        await driver.PlaceTokensInBase();
        var token=Assert.Single(driver.State.CardObjects.Values,c=>c.TokenFactoryCardNo==P6TokenFactoryCatalog.SandSoldierTokenCardNo).ObjectId;
        await Activate(driver,token);await driver.Act("P1",new PassPriorityCommand());await driver.Act("P2",new PlayCardCommand("RETURN","UNL-128/219",["P2_TARGET",token]));await driver.Top();
        Assert.False(driver.State.CardObjects.ContainsKey(token));await driver.Top();await LookWithoutALegalUnit(driver);
        Assert.Equal(2,Assert.Single(driver.Events(),e=>e.Event.Kind=="CARDS_RECYCLED").Event.Payload["count"]);
        await RideTheWindCurrentMovementTests.Replay(initial,driver);
    }

    [Fact]
    public async Task ARealDeathReplacementLeavesNoKilledUnitReferentButStillRecyclesTheLookedCards()
    {
        var initial=Position();initial=LocalDestructionRecallTests.At(initial,"HOST","P1","BATTLEFIELD","F");
        initial=initial with {CardObjects=new Dictionary<string,CardObjectState>(initial.CardObjects){["REPLACER"]=new("REPLACER",cardNo:"OGN·077/298",ownerId:"P1",controllerId:"P1",tags:[CardObjectTags.EquipmentCard])},
            ObjectLocations=new Dictionary<string,ObjectLocationState>(initial.ObjectLocations){["REPLACER"]=new("P1","BASE")},
            PlayerZones=new Dictionary<string,PlayerZones>(initial.PlayerZones){["P1"]=initial.PlayerZones["P1"] with {Base=initial.PlayerZones["P1"].Base.Append("REPLACER").ToArray()}}};
        var driver=Driver(initial,"real-replaced-death");await Activate(driver);await driver.Top();
        Assert.Contains("REPLACER",driver.State.PlayerZones["P1"].Graveyard);
        Assert.Contains(driver.Events(),e=>e.Event.Kind=="UNIT_RECALLED_TO_BASE" && e.Event.Payload["sourceObjectId"] as string=="REPLACER");
        Assert.Contains("HOST",driver.State.PlayerZones["P1"].Base);Assert.DoesNotContain("HOST",driver.State.PlayerZones["P1"].Graveyard);
        await LookWithoutALegalUnit(driver);
        Assert.DoesNotContain(driver.Events(),e=>e.Event.Kind=="UNIT_PLAYED_TO_BASE");Assert.Equal(2,Assert.Single(driver.Events(),e=>e.Event.Kind=="CARDS_RECYCLED").Event.Payload["count"]);
        await RideTheWindCurrentMovementTests.Replay(initial,driver);
    }

    [Fact]
    public async Task KillingTheOnlyFriendlyUnitRetainsBattlefieldControlThroughTheRealPendingPlay()
    {
        var initial=LocalDestructionRecallTests.At(Position(),"HOST","P1","BATTLEFIELD","F");var driver=Driver(initial,"sole-unit-controlled-field");
        await Activate(driver);await driver.Top();await DeckPlaySequenceTests.Select(driver,"HOOK_TOP");
        Assert.Equal("P1",driver.State.CardObjects["F"].ControllerId);
        await driver.Act("P1",new PlayCardCommand("HOOK_TOP","OGN·096/298",[],Destination:"BATTLEFIELD:F"));
        Assert.Equal("F",driver.State.ObjectLocations["HOOK_TOP"].BattlefieldObjectId);Assert.Equal("P1",driver.State.CardObjects["F"].ControllerId);
        await RideTheWindCurrentMovementTests.Replay(initial,driver);
    }

    [Fact]
    public async Task ARealMoonfallResponseMakesTheKilledUnitsMightZeroBeforeSelection()
    {
        var initial=AttackDamageDistributionTests.Spell(Position("SFD·125/221"),"MOONFALL","UNL-063/219","P2");var driver=Driver(initial,"real-zero-might");
        await Activate(driver);await driver.Act("P1",new PassPriorityCommand());await driver.Act("P2",new PlayCardCommand("MOONFALL","UNL-063/219",["HOST"]));await driver.Top();
        if(driver.State.PendingCardChoice is {ChoiceWindow:"INSIGHT"} insight)await driver.Act("P2",new ChooseCardsCommand(insight.ChoiceId,insight.ChoiceWindow,[]));
        await driver.Top();Assert.Equal(0,driver.State.StackItems.Last().DestroyDeckPlay!.KilledMight);
        Assert.Equal(["HOOK_TOP"],driver.State.PendingCardChoice!.LegalObjectIds);await DeckPlaySequenceTests.Select(driver,"HOOK_TOP");
        await driver.Act("P1",new PlayCardCommand("HOOK_TOP","OGN·096/298",[]));await RideTheWindCurrentMovementTests.Replay(initial,driver);
    }

    [Theory]
    [InlineData("source-generation")]
    [InlineData("target-generation")]
    [InlineData("might")]
    [InlineData("missing-kill")]
    [InlineData("private-frame")]
    [InlineData("token-factory")]
    [InlineData("ability")]
    [InlineData("not-prepared")]
    [InlineData("cost")]
    [InlineData("kind")]
    [InlineData("repeat")]
    public async Task RecoveryRejectsForgedKillHistorySelectionAndFreePlayPermission(string mutation)
    {
        var driver=new StandbyDefendObserverTests.Driver(Position());await Activate(driver);await driver.Top();await DeckPlaySequenceTests.Select(driver,"HOOK_TOP");
        var p=driver.State.PendingEffectPlay!;var context=p.Parent.DestroyDeckPlay!;
        var bad=context;
        if(mutation=="source-generation")bad=context with {Source=context.Source with {Generation=999}};
        if(mutation=="target-generation")bad=context with {Target=context.Target with {Generation=999}};
        if(mutation=="might")bad=context with {KilledMight=99};
        if(mutation=="missing-kill")bad=context with {KilledMight=null,KilledFrame=null};
        if(mutation=="not-prepared")bad=context with {Prepared=false};
        if(mutation=="ability")bad=context with {AbilityId="FORGED-ABILITY"};
        if(mutation=="private-frame")bad=context with {KilledFrame=context.KilledFrame! with {
            PlayerZones=new Dictionary<string,PlayerZones>(context.KilledFrame.PlayerZones){["P1"]=context.KilledFrame.PlayerZones["P1"] with {MainDeck=["HOOK_OTHER"]}}}};
        if(mutation=="token-factory")bad=context with {DeclaredFrame=context.DeclaredFrame with {
            CardObjects=new Dictionary<string,CardObjectState>(context.DeclaredFrame.CardObjects){["HOST"]=context.DeclaredFrame.CardObjects["HOST"] with {TokenFactoryCardNo="FORGED-TOKEN"}}}};
        var parent=p.Parent with {DestroyDeckPlay=bad};
        var forged=p with {Parent=parent,IgnoreAllCosts=mutation=="cost"?true:p.IgnoreAllCosts};
        if(mutation=="kind")forged=forged with {Parent=parent with {DeckPlaySequence=parent.DeckPlaySequence! with {Kind="SINGLE_PUBLIC_PLAY"}}};
        if(mutation=="repeat")forged=forged with {Parent=parent with {EffectRepeatCount=2}};
        Assert.Contains(OfficialInsightAndSpellLockTests.Errors(driver.State with {PendingEffectPlay=forged}),e=>e.Contains("deck"));
    }

    internal static async Task Activate(StandbyDefendObserverTests.Driver driver,string target="HOST")
    {
        var ability=Assert.Single(P4ActivatedAbilityCatalog.GetAll(),a=>a.SourceCardNo==Hook&&a.Kind==ActivatedAbilityKinds.DestroyFriendlyUnitLookTopPlayPowerPlusOneRecycleRest);
        await driver.Act("P1",new ActivateAbilityCommand("GEAR",ability.AbilityId,[target]));
    }

    internal static MatchState Position(string target="OGN·096/298")
    {
        Assert.True(CardBehaviorRegistry.TryGetByCardNo(target,out var unit));
        var state=ArmamentMightTests.Position(Hook,target,unit.SourceUnitPower);
        state=state with {CardObjects=new Dictionary<string,CardObjectState>(state.CardObjects){["GEAR"]=state.CardObjects["GEAR"] with {Tags=[CardObjectTags.EquipmentCard]}}};
        var oldDeck=state.PlayerZones["P1"].MainDeck.ToHashSet();
        state=state with {CardObjects=state.CardObjects.Where(p=>!oldDeck.Contains(p.Key)).ToDictionary(),
            ObjectLocations=state.ObjectLocations.Where(p=>!oldDeck.Contains(p.Key)).ToDictionary()};
        state=state with {CardObjects=new Dictionary<string,CardObjectState>(state.CardObjects){
            ["HOOK_TOP"]=new("HOOK_TOP",cardNo:"OGN·096/298",manaCost:2,power:1,ownerId:"P1",controllerId:"P1",tags:[CardObjectTags.UnitCard]),
            ["HOOK_OTHER"]=new("HOOK_OTHER",cardNo:"SFD·042/221",manaCost:2,ownerId:"P1",controllerId:"P1",tags:[CardObjectTags.EquipmentCard])},
            ObjectLocations=new Dictionary<string,ObjectLocationState>(state.ObjectLocations){["HOOK_TOP"]=new("P1","MAIN_DECK"),["HOOK_OTHER"]=new("P1","MAIN_DECK")},
            PlayerZones=new Dictionary<string,PlayerZones>(state.PlayerZones){["P1"]=state.PlayerZones["P1"] with {MainDeck=["HOOK_TOP","HOOK_OTHER"]}},
            RunePools=new Dictionary<string,RunePool>(state.RunePools){["P1"]=new(20,20),["P2"]=new(20,20)}};
        return state;
    }

    // The player still sees the cards. Going on without a stop would tell the opponent that none of them could be played.
    private static async Task LookWithoutALegalUnit(StandbyDefendObserverTests.Driver driver)
    {
        Assert.Empty(driver.State.PendingCardChoice!.LegalObjectIds);await DeckPlaySequenceTests.Select(driver);
        Assert.Null(driver.State.PendingCardChoice);Assert.Null(driver.State.PendingEffectPlay);
    }

    internal static StandbyDefendObserverTests.Driver Driver(MatchState state,string branch)
    {
        var root=Environment.GetEnvironmentVariable("RIFTBOUND_HOOK_DECK_EVIDENCE");return new(state,string.IsNullOrWhiteSpace(root)?null:Path.Combine(root,branch));
    }
}
