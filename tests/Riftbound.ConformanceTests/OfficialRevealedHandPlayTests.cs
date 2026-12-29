using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.OfficialGraveyardRecastTests;
namespace Riftbound.ConformanceTests;

public sealed class OfficialRevealedHandPlayTests
{
    [Theory]
    [InlineData("OGN·208/298")]
    [InlineData("SFD·075/221")]
    [InlineData("SFD·071/221")]
    public async Task OwnerPlaysSelectedUnitToChosenEnemyControlledBattlefieldIgnoringAllCosts(string card)
    {
        var opened = await Open(Position(card));
        var p = opened.State.PendingEffectPlay!;
        Assert.Equal("P1", p.PlayerId);
        Assert.Contains("SPELL", p.RevealedHand!.Cards.Keys);
        Assert.Equal(new[]{"U"}, p.Sources.Keys);
        Restore(opened.State);
        var selected = await Select(opened.State, "U");
        Assert.Equal("P2", selected.State.PendingEffectPlay!.PlayerId);
        Assert.Equal("P2", selected.State.ActivePlayerId);
        Restore(selected.State);
        var cmd = new PlayCardCommand("U", card, [], Destination:"BATTLEFIELD:BF");
        var quote = new CoreRuleEngine().PreviewPlayCard(selected.State, "P2", PlayCostPreviewTests.Request(selected.State,cmd));
        Assert.True(quote.CanPay, quote.Message);
        Assert.Equal(0, quote.Cost!.Mana); Assert.Equal(0, quote.Cost.GenericPower + quote.Cost.PowerByTrait.Values.Sum());
        var done = await Act(selected.State, "P2", cmd);
        Assert.Null(done.State.PendingEffectPlay);
        Assert.Equal("BF", done.State.ObjectLocations["U"].BattlefieldObjectId);
        Assert.Contains("U", done.State.PlayerZones["P2"].Battlefields);
        Assert.Equal("P2", done.State.CardObjects["U"].ControllerId);
        Assert.DoesNotContain("STUNNED", done.State.CardObjects["U"].UntilEndOfTurnEffects);
        Assert.NotNull(Assert.Single(done.State.StackItems).UnitEvent!.SpellInstruction!.PlayedUnit);
        done = await Top(done.State);
        Assert.Contains("STUNNED", done.State.CardObjects["U"].UntilEndOfTurnEffects);
        Assert.DoesNotContain("STUNNED",done.State.CardObjects["BF"].UntilEndOfTurnEffects);
        Assert.Single(done.Events,e=>e.Kind=="STATUS_EFFECT_APPLIED");
        Assert.True(done.Events.Count(e=>e.Kind=="SPELL_DUEL_STARTED")<=1);
        var orderedEvents=done.Events.Select(e=>e.Kind).ToList();
        if(orderedEvents.Contains("SPELL_DUEL_STARTED"))Assert.True(orderedEvents.IndexOf("STACK_ITEM_RESOLVED")<orderedEvents.IndexOf("SPELL_DUEL_STARTED"));
        Assert.Contains("ALLY", done.State.PlayerZones["P2"].Base);
        Assert.Equal(RunePool.Empty, done.State.RunePools["P2"]);
        Assert.DoesNotContain(done.Events, e=>e.Kind=="UNIT_DESTROYED");
        Restore(done.State);
    }

    [Fact]
    public async Task HandIsPrivateUntilResolutionAndUnselectedCardsBecomePrivateAgain()
    {
        var initial = Position();
        string View(MatchState s) => JsonSerializer.Serialize(ResolutionResult.BuildSnapshots(s)["P1"]);
        Assert.DoesNotContain("UNL-200/219", View(initial));
        var cast = await Act(initial,"P1",new PlayCardCommand("C","UNL-139/219",["BF"]));
        Assert.DoesNotContain("UNL-200/219", View(cast.State));
        var opened = await Top(cast.State);
        Assert.Contains("UNL-200/219", View(opened.State));
        var shown=ResolutionResult.BuildSnapshots(opened.State)["P1"].Table!.Players.Single(p=>p.PlayerId=="P2").Zones;
        Assert.Equal(new[]{"SPELL","U"},shown.Hand);Assert.Equal(0,shown.HandHidden);
        Assert.DoesNotContain("OGN·097/298", View(opened.State)); // Unrelated deck identity stays hidden.
        var declined = await Select(opened.State);
        Assert.DoesNotContain("UNL-200/219", View(declined.State));
        var hidden=ResolutionResult.BuildSnapshots(declined.State)["P1"].Table!.Players.Single(p=>p.PlayerId=="P2").Zones;
        Assert.Empty(hidden.Hand);Assert.Equal(2,hidden.HandHidden);
        Assert.Equal(new[]{"U","SPELL"},declined.State.PlayerZones["P2"].Hand);
        Assert.Empty(declined.State.StackItems); Restore(declined.State);
    }

    [Fact]
    public async Task UnselectedHandIdentityIsAbsentFromLiveAndRestoredHistory()
    {
        var game = new VenBasicFlowSpellTests.Driver(Position()) { RecoverAfterEveryCommand = false };
        await game.Act("P1", new PlayCardCommand("C", "UNL-139/219", ["BF"]));
        await game.Top();
        Assert.Contains("SPELL", game.State.PendingEffectPlay!.RevealedHand!.Cards.Keys);
        await game.Act("P1", new ChooseCardsCommand(game.State.PendingEffectPlay.ChoiceId, "REVEALED_HAND_PLAY", ["U"]));
        Assert.Equal("STACK", game.State.ObjectLocations["U"].Zone);
        Assert.Equal("HAND", game.State.ObjectLocations["SPELL"].Zone);
        var live = await CheckHistory();
        await game.RestoreWithHistory();
        Assert.Equal(live, await CheckHistory());

        async Task<string> CheckHistory()
        {
            var history = await game.History("P1");
            Assert.Null(history.Error);
            var json = JsonSerializer.Serialize(history.Batches);
            Assert.Contains("HAND_REVEALED", json);
            Assert.Contains("UNL-200/219", json);
            Assert.DoesNotContain("\"SPELL\"", json);
            return json;
        }
    }

    [Fact]
    public async Task InvalidActorSourceDestinationAndAdditionalCostCannotMutateState()
    {
        var opened = await Open();
        await Reject(opened.State,"P2",new ChooseCardsCommand(opened.State.PendingEffectPlay!.ChoiceId,"REVEALED_HAND_PLAY",["U"]));
        await Reject(opened.State,"P1",new ChooseCardsCommand(opened.State.PendingEffectPlay!.ChoiceId,"REVEALED_HAND_PLAY",["SPELL"]));
        var selected = await Select(opened.State,"U");
        foreach(var command in new[]{new PlayCardCommand("U","OGN·208/298",[]),
            new PlayCardCommand("U","OGN·208/298",[],Destination:"BATTLEFIELD:BF2"),
            new PlayCardCommand("SPELL","UNL-200/219",["ALLY"],Destination:"BATTLEFIELD:BF"),
            new PlayCardCommand("U","OGN·208/298",[],Destination:"BATTLEFIELD:BF",OptionalCosts:["DESTROY_FRIENDLY_UNIT:ALLY"])})
            await Reject(selected.State,"P2",command);
        await Reject(selected.State,"P1",new PlayCardCommand("U","OGN·208/298",[],Destination:"BATTLEFIELD:BF"));
    }

    [Fact]
    public async Task PlayAbilityGetsItsOwnTargetsAndResponseAfterEntry()
    {
        var opened = await Open(Position("SFD·062/221"));
        var selected = await Select(opened.State,"U");
        var child = await Act(selected.State,"P2",new PlayCardCommand("U","SFD·062/221",["ALLY"],Destination:"BATTLEFIELD:BF"));
        child = await OrderEarnedPlaySkills(child);
        Assert.True(child.State.CardObjects["ALLY"].IsExhausted);
        Assert.DoesNotContain("STUNNED",child.State.CardObjects["U"].UntilEndOfTurnEffects);
        Assert.Equal(2, child.State.StackItems.Count); Restore(child.State);
        var done = await Top(child.State);
        Assert.False(done.State.CardObjects["ALLY"].IsExhausted);
        Assert.DoesNotContain("STUNNED",done.State.CardObjects["U"].UntilEndOfTurnEffects);
        done = await Top(done.State);
        Assert.Contains("STUNNED",done.State.CardObjects["U"].UntilEndOfTurnEffects); Restore(done.State);
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("chooser")]
    [InlineData("destination")]
    [InlineData("waiver")]
    [InlineData("reveal")]
    [InlineData("generation")]
    public async Task RecoveryRejectsForgedRevealedHandPermissions(string mutation)
    {
        var opened=await Open(); var p=opened.State.PendingEffectPlay!; var h=p.RevealedHand!;
        p=mutation switch {
            "owner"=>p with {RevealedHand=h with {OwnerId="P1"}},
            "chooser"=>p with {PlayerId="P2"},
            "destination"=>p with {RevealedHand=h with {BattlefieldId="BF2"}},
            "waiver"=>p with {IgnoreAllCosts=false},
            "reveal"=>p with {RevealedHand=h with {Cards=new Dictionary<string,long>{{"DECK",0}}}},
            _=>p with {Sources=new Dictionary<string,long>{{"U",99}}}
        };
        var bad=opened.State with {PendingEffectPlay=p};
        Assert.Contains("invalid effect play queue continuation",OfficialInsightAndSpellLockTests.Errors(bad));
    }

    [Fact]
    public async Task NoBattlefieldTargetOrEmptyHandDoesNotRevealOrDeadlock()
    {
        var initial=Position();
        await Reject(initial,"P1",new PlayCardCommand("C","UNL-139/219",["U"]));
        var empty=initial with {PlayerZones=new Dictionary<string,PlayerZones>(initial.PlayerZones){["P2"]=initial.PlayerZones["P2"] with {Hand=[]}}};
        var done=await Open(empty);Assert.Null(done.State.PendingEffectPlay);Assert.Empty(done.State.StackItems);
    }

    [Fact]
    public async Task AllCostWaiverOverridesSurchargesAndCannotBuyHaste()
    {
        var initial=Position("UNL-006/219") with {UntilEndOfTurnEffects=["BATTLEFIELD_HELD_NON_TOKEN_UNIT_COST_INCREASE:P2:3"]};
        var opened=await Open(initial);var selected=await Select(opened.State,"U");
        var play=new PlayCardCommand("U","UNL-006/219",[],Destination:"BATTLEFIELD:BF");
        await Reject(selected.State,"P2",play with {OptionalCosts=["HASTE"]});
        var done=await Act(selected.State,"P2",play);
        Assert.True(done.State.CardObjects["U"].IsExhausted);Assert.Equal(RunePool.Empty,done.State.RunePools["P2"]);
        Restore(done.State);
    }

    [Fact]
    public async Task AllCostWaiverAlsoRemovesWardOnThePlayedUnitsAbilityTarget()
    {
        var initial=Position("OGN·097/298");
        initial=initial with {CardObjects=new Dictionary<string,CardObjectState>(initial.CardObjects){
            ["ENEMY"]=new("ENEMY",cardNo:"SFD·071/221",power:6,ownerId:"P1",controllerId:"P1",tags:[CardObjectTags.UnitCard,"法盾"])},
            PlayerZones=new Dictionary<string,PlayerZones>(initial.PlayerZones){["P1"]=initial.PlayerZones["P1"] with {Base=["ENEMY"]}},
            ObjectLocations=new Dictionary<string,ObjectLocationState>(initial.ObjectLocations){["ENEMY"]=new("P1","BASE")}};
        var opened=await Open(initial);var selected=await Select(opened.State,"U");
        var play=new PlayCardCommand("U","OGN·097/298",["ENEMY"],Destination:"BATTLEFIELD:BF");
        var quote=new CoreRuleEngine().PreviewPlayCard(selected.State,"P2",PlayCostPreviewTests.Request(selected.State,play));
        Assert.True(quote.CanPay,quote.Message);Assert.Equal(0,quote.Cost!.GenericPower+quote.Cost.PowerByTrait.Values.Sum());
        var child=await OrderEarnedPlaySkills(await Act(selected.State,"P2",play));Assert.Equal(2, child.State.StackItems.Count);
        // Free permanent play does not waive its independent triggered ability cost.
        Assert.Equal(1,child.State.PendingPayment!.PowerCost);
        var payment=child.State.PendingPayment;
        var declined=await Act(child.State,"P2",new PayCostCommand(payment.PaymentId,payment.PaymentWindow,["DECLINE"]));
        Assert.Contains("U",declined.State.PlayerZones["P2"].Battlefields);
        Assert.Equal(0,declined.State.CardObjects["ENEMY"].UntilEndOfTurnPowerModifier);
        Assert.NotNull(Assert.Single(declined.State.StackItems).UnitEvent!.SpellInstruction!.PlayedUnit);
        declined=await Top(declined.State);
        Assert.Contains("STUNNED",declined.State.CardObjects["U"].UntilEndOfTurnEffects);Restore(declined.State);
    }

    [Fact]
    public async Task CannotPlayRestrictionRemainsEvenWhenAllCostsAreIgnored()
    {
        var initial=Position();initial=initial with {CardObjects=new Dictionary<string,CardObjectState>(initial.CardObjects){["BF"]=initial.CardObjects["BF"] with {CardNo="SFD·216/221"}}};
        var opened=await Open(initial);var selected=await Select(opened.State,"U");
        await Reject(selected.State,"P2",new PlayCardCommand("U","OGN·208/298",[],Destination:"BATTLEFIELD:BF"));
        Assert.Null(selected.State.PendingEffectPlay);
        Assert.Empty(selected.State.StackItems);
        Assert.Contains("U",selected.State.PlayerZones["P2"].Hand);
        Assert.Empty(selected.State.CardObjects["U"].UntilEndOfTurnEffects);
        var returned = Assert.Single(selected.Events, e => e.Kind == "EFFECT_PLAY_RETURNED");
        Assert.Equal("U", returned.Payload["sourceObjectId"]);
        Assert.Equal("HAND", returned.Payload["destinationZone"]);
        Restore(selected.State);
    }

    [Fact]
    public async Task StandbyRevealUsesTheSamePublicSelectionAndCrossPlayerContinuation()
    {
        var initial = StandbySourceRulesTests.Position("UNL-139/219");
        initial = StandbyTestDriver.WithUnitInHand(initial, "U", "OGN·208/298", "P2");
        // Actual placement and next turn establish provenance, then a real opponent spell opens priority.
        initial = await StandbySourceRulesTests.ReadyShadow("UNL-139/219", initial);
        var cast = await Act(initial, "P1", new RevealCardCommand("SHADOW", "UNL-139/219", ["F"],
            "STANDBY_REACTION", ["STANDBY_REVEAL_0"], "STACK"));
        Assert.NotNull(Assert.Single(cast.State.StackItems, i => i.SourceObjectId == "SHADOW").PlayedFromStandby);
        var opened = await Top(cast.State);
        Restore(opened.State);
        var selected = await Select(opened.State, "U");
        Assert.Equal("P2", selected.State.PendingEffectPlay!.PlayerId);
        var done = await Act(selected.State, "P2", new PlayCardCommand("U", "OGN·208/298", [], Destination: "BATTLEFIELD:F"));
        Assert.DoesNotContain("STUNNED", done.State.CardObjects["U"].UntilEndOfTurnEffects);
        Assert.Contains(done.State.StackItems, item => item.UnitEvent?.SpellInstruction?.PlayedUnit is not null);
        done = await Top(done.State);
        Assert.Contains("STUNNED", done.State.CardObjects["U"].UntilEndOfTurnEffects);
        Assert.Equal("F", done.State.ObjectLocations["U"].BattlefieldObjectId);
        Restore(done.State);
    }

    [Fact]
    public async Task PlayerAndSpectatorRecoveryHonorOnlyTheCurrentRevealWindow()
    {
        var opened=await Open();var closed=await Select(opened.State);
        foreach(var state in new[]{opened.State,closed.State})
        {
            var snapshots=ResolutionResult.BuildSnapshots(state);var prompts=ResolutionResult.BuildPrompts(state);
            var views=state.Seats.Keys.ToDictionary(id=>id,id=>new RecoveredPlayerView(id,state.Tick,0,snapshots[id],state.Tick,0,prompts[id]));
            var frame=MatchReplayRedactor.BuildSpectatorFrame(state.RoomId,state.Tick,0,[],state);
            var errors=MatchRecoveryValidator.ValidateComponentStateAndViews(state, views, frame);
            Assert.True(errors.Count==0,string.Join("\n",errors));
        }
    }

    internal static async Task<ResolutionResult> Open(MatchState? state=null)
    {
        var cast=await Act(state??Position(),"P1",new PlayCardCommand("C","UNL-139/219",["BF"]));
        return await Top(cast.State);
    }
    internal static Task<ResolutionResult> Select(MatchState state,params string[] ids)
        => Act(state,"P1",new ChooseCardsCommand(state.PendingEffectPlay!.ChoiceId,"REVEALED_HAND_PLAY",ids));
    private static async Task Reject(MatchState state,string player,GameCommand command)
    {
        var result=await new CoreRuleEngine().ResolveAsync(state,new("invalid",player,command.CmdType),command,default);
        Assert.False(result.Accepted);Assert.Equal(MatchStateHasher.Hash(state),MatchStateHasher.Hash(result.State));
    }
    internal static async Task<ResolutionResult> OrderEarnedPlaySkills(ResolutionResult result)
    {
        while (ResolutionResult.HasOpenOrderTriggersWindow(result.State))
        {
            var actor = ResolutionResult.OrderTriggersOrderingPlayerId(result.State)!;
            result = await Act(result.State, actor,
                new OrderTriggersCommand(OrderedTriggerIds: CoreRuleEngine.TriggerResolutionOrderIds(result.State)));
        }
        return result;
    }

    internal static MatchState Position(string unit="OGN·208/298")
    {
        var s=OfficialSpellCompletionTests.Position("UNL-139/219",withSources:false);
        return s with {
            RunePools=new Dictionary<string,RunePool>{{"P1",new(2,2)},{"P2",RunePool.Empty}},
            CardObjects=new Dictionary<string,CardObjectState>(s.CardObjects){
                ["BF"]=new("BF",cardNo:"OGN·296/298",ownerId:"P1",controllerId:"P1",tags:["CARD_TYPE:BATTLEFIELD"]),
                ["BF2"]=new("BF2",cardNo:"OGN·297/298",ownerId:"P2",controllerId:"P2",tags:["CARD_TYPE:BATTLEFIELD"]),
                ["U"]=new("U",cardNo:unit,ownerId:"P2",controllerId:"P2",tags:[CardObjectTags.UnitCard]),
                ["SPELL"]=new("SPELL",cardNo:"UNL-200/219",ownerId:"P2",controllerId:"P2",tags:[CardObjectTags.SpellCard]),
                ["DECK"]=new("DECK",cardNo:"OGN·097/298",ownerId:"P2",controllerId:"P2",tags:[CardObjectTags.UnitCard]),
                ["ALLY"]=new("ALLY",cardNo:"SFD·075/221",ownerId:"P2",controllerId:"P2",power:3,isExhausted:true,tags:[CardObjectTags.UnitCard,"机械"])},
            PlayerZones=new Dictionary<string,PlayerZones>(s.PlayerZones){
                ["P1"]=s.PlayerZones["P1"] with {Battlefields=["BF"]},
                ["P2"]=s.PlayerZones["P2"] with {Hand=["U","SPELL"],MainDeck=["DECK"],Base=["ALLY"],Battlefields=["BF2"]}},
            ObjectLocations=new Dictionary<string,ObjectLocationState>(s.ObjectLocations){
                ["BF"]=new("P1","BATTLEFIELD","BF"),["BF2"]=new("P2","BATTLEFIELD","BF2"),
                ["U"]=new("P2","HAND"),["SPELL"]=new("P2","HAND"),["DECK"]=new("P2","MAIN_DECK"),["ALLY"]=new("P2","BASE")}};
    }
}
