using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class StackAbilitySourceTests
{
    // Only examine the presence of each context. These isolated records never enter a game.
    [Fact]
    public void EveryStackPropertyHasOneRole()
    {
        string[] abilities = [
            "EndAbility", "BombRebuild", "DestroyDeckPlay", "TurnUnitPlayBoon", "NextUnitPlayGrant",
            "TurnUnitPlayDraw", "DeckPlayReflexive", "StandbyObserver", "LastBreathMight", "LastBreathUnitCreation",
            "LastBreathRuneCall", "LastBreathDraw", "LastBreathBattlefieldDamage", "DelayedEmpower", "DelayedControlLoss",
            "EmpowerOtherObserver", "OutsideHandPlayObserver", "HighCostPlayObserver", "DelayedDestruction", "DamageDestruction",
            "GraveyardPlay", "MightySkill", "BattlefieldConquestMight", "BattlefieldConquestMill", "BattlefieldConquest",
            "UnitConquestReturn", "BattlefieldConquestConsumeBoon", "BattlefieldConquestDiscardDraw", "BattlefieldConquestReadyEquipment", "TargetedPowerAbility",
            "SimpleActivation", "NativeUnitActivation", "SourceBoonMight", "EmpowerActivation", "TemporaryActivation",
            "BorrowedExhaust", "SelfMovement", "SelfMightActivation", "RecycleMightActivation", "DamageDistribution",
            "AttachmentObserver", "Tempered", "LegendAttachment", "LegendDuelMovement", "LegendFieldEffect",
            "LegendUnitKeyword", "LegendUnitEffect", "LegendEquipmentReady", "LegendDiscardDraw", "NamedUnitSwap",
            "AzirMovement", "Equip", "CreatedTokenReady", "ReflexiveCopy", "UnitEntryContext",
            "UnitPlayMight", "SourcePlayDraw", "EmpowerInteraction", "ReadyObjectTrigger", "SourceReadied",
            "UnitEvent", "SourceUnitTokens", "UnitBattleWinDraw", "LegendBattleWinDraw", "KhazixBattleWin",
            "DravenBattleWinScore", "DravenBattleDeathScore", "DrawHandThreshold", "SivirRuneRecycle", "ConquestToken",
            "ConquestSource", "ConquestFlow", "RecastContext", "SpellContext", "HeldContext",
            "InsightContext", "DeathRevealContext", "HandDiscardObserver", "DeathObserver", "MovementObserver",
            "FieldContext", "LegendConquest", "ReflexiveDuel", "BattlefieldStart", "EphemeralStart",
            "BeginningRecycle", "BeginningRune", "BeginningDraw", "LocationDamage", "UnitConquest",
        ];
        string[] playAndResolutionData = [
            "ModeExecutions", "CompletedModeExecutions", "FlowPlay", "Showcase", "DeckPlaySequence", "DeckPlayConfirmationParent",
            "ResolutionDamageChoice", "MovementFollowUp", "SourceReplay", "SourceReplayDecisionCompleted", "PlayedFromStandby",
            "PlayedFromHand", "MovementDestinations", "TriggerCost", "TokenEntryPlan", "CompletedRepeatExecutions",
            "SelfCopySource", "PermanentPlaySource", "AfterPlayRecycle", "RecycledUnit", "PlayCost",
            "RepeatExecutions", "TargetStackSources", "CompletedHandExecutions", "CompletedDeckExecutions", "DeckChoiceCompleted",
            "InsightCompleted", "ReturnedEquipmentManaCost", "DestroyedUnitCosts", "StackItemId", "ControllerId",
            "SourceObjectId", "EffectKind", "CardNo", "TargetObjectIds", "DamageAmount",
            "EffectRepeatCount", "OptionalCosts", "PlayedAfterAnotherCardThisTurn", "Destination", "TimingContext",
            "TargetGenerations", "DepartedTokenTargets", "SourceConfirmed", "PermanentPlayTargetsPending", "EffectPlayCompleted",
            "EffectPlayCount", "TimingAlias", "LegendPlayCost", "UnitEventMovementBattlefield", "SelfMoveSourceGeneration",
        ];
        string[] pendingInstructions = ["ObservedDeckPlay", "ObservedPlayPermission", "DeckPlayPendingCard"];
        var properties = typeof(StackItemState).GetProperties().ToDictionary(p => p.Name);
        Assert.Equal(properties.Keys.Order(), abilities.Concat(playAndResolutionData).Concat(pendingInstructions).Order());
        Assert.True(CardBehaviorRegistry.TryGetByCardNo("SFD·034/221", out var spell));
        Assert.All(abilities.Concat(pendingInstructions), name =>
        {
            var item = new StackItemState(effectKind: spell.EffectKind);
            var property = properties[name];
            property.SetValue(item, System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(property.PropertyType));
            Assert.False(StackObjectRules.IsSpell(item), name);
            Assert.True(StackObjectRules.IsAbility(item) == abilities.Contains(name), name);
        });
    }

    [Fact]
    public async Task RengarTargetsAnEnemyWithAnAbilityRatherThanARedSpell()
    {
        var state = RengarUnitPlayConfirmationTests.WithLegend(Put(Create(), "UNIT", "OGN·219/298", "P1", "HAND"));
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["LEGEND"] = OfficialGarenConquestBattlefieldCountTests.Printed("LEGEND", "UNL-183/219", "P1") } };
        state = Put(state, "BUFF", "VEN·040", "P2", "HAND");
        var game = new Driver(Put(state, "COUNTER", "SFD·045/221", "P2", "HAND"));
        await game.Act("P1", new PlayCardCommand("UNIT", "OGN·219/298", []));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ENEMY"]));
        var item = Assert.Single(game.State.StackItems);
        Assert.NotNull(item.UnitPlayMight);
        Assert.Contains("COLOR:red", game.State.CardObjects["LEGEND"].Tags);
        if (game.State.PriorityPlayerId == "P1") await game.Act("P1", new PassPriorityCommand());
        await Reject(game.State, "P2", new PlayCardCommand("BUFF", "VEN·040", ["ENEMY"]));
        Assert.True(StackObjectRules.IsAbility(item));
        Assert.False(StackObjectRules.IsSpell(item));
        Assert.Contains("技能", GameEventText.StackAction(game.State, item));
        await game.PlayQuoted("P2", new("COUNTER", "SFD·045/221", [item.StackItemId]));
        await game.Top();
        Assert.Empty(game.State.StackItems);
        await game.Replay();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACounterKeepsTheSourceOfAnAbilityWhenTheImageCeases(bool lastBreath)
    {
        var state = Put(Create(), "ORIGINAL", lastBreath ? "RAD·126/167" : "RAD·027/167", "P1", "BASE");
        state = Put(state, "COPY", "UNL-200/219", "P1", "HAND");
        state = Put(state, "COUNTER", "SFD·045/221", "P2", "HAND");
        state = Put(state, "REMOVE", lastBreath ? "OGN·009/298" : "OGN·104/298", "P1", "HAND");
        if (lastBreath) state = RadUnitEffectTestFixture.Place(state, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(state);
        await game.PlayQuoted("P1", new("COPY", "UNL-200/219", ["ORIGINAL"]));
        await game.Top();
        await game.Top();
        var image = Assert.Single(game.State.CardObjects.Values,
            card => card.TokenFactoryCardNo == P6TokenFactoryCatalog.ImageTokenCardNo).ObjectId;
        if (lastBreath)
        {
            await game.Act("P1", new MoveUnitCommand(image, "BASE", "BATTLEFIELD:OTHER"));
            await game.PlayQuoted("P1", new("REMOVE", "OGN·009/298", [image]));
            await game.Top();
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ENEMY"]));
        }
        else
            await game.Act("P1", new ActivateAbilityCommand(image, P4ActivatedAbilityCatalog.PrismwingFlockAbilityId, ["ENEMY"]));
        var ability = Assert.Single(game.State.StackItems);
        Assert.Equal(image, ability.SourceObjectId);
        if (game.State.PriorityPlayerId == "P1") await game.Act("P1", new PassPriorityCommand());
        await game.PlayQuoted("P2", new("COUNTER", "SFD·045/221", [ability.StackItemId]));
        if (!lastBreath)
        {
            await game.Act("P2", new PassPriorityCommand());
            await game.PlayQuoted("P1", new("REMOVE", "OGN·104/298", [image]));
            await game.Top();
        }
        Assert.False(game.State.CardObjects.ContainsKey(image));
        Assert.Contains(image, game.State.DepartedTokensThisTurn!.Keys);
        Assert.Equal(image, game.State.StackItems[^1].TargetStackSources![ability.StackItemId]);
        await game.Top();
        Assert.Empty(game.State.StackItems);
        Assert.Equal(0, game.State.CardObjects["ENEMY"].Damage);
        Assert.DoesNotContain(CardObjectTags.Boon, game.State.CardObjects["ENEMY"].Tags);
        await game.Replay();
    }
}
