using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

// CN 359.3.e.2: a skill checks its targets again when it resolves. The chain marks the ones it would now ignore,
// also when the chosen unit is still on the field.
public sealed class ChainTargetValidityTests
{
    private const string Blink = "OGS·011/024", Vanguard = "OGN·219/298", Might = "SFD·034/221";

    // 阿狸 OGN·119：「此处的一名敌方单位」
    [Fact]
    public async Task AnAttackSkillMarksAnEnemyThatIsNoLongerHere()
    {
        var initial = AttackDamageDistributionTests.Spell(AhriCombatMightTests.Board(), "BLINK", Blink, "P2");
        var game = new Driver(initial);
        await game.Act("P1", new MoveUnitCommand("HOST", "BASE", "BATTLEFIELD:F", []));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ENEMY1"]));
        await BlinkAway(game, "HOST", "ENEMY1");
        Assert.Empty(game.State.CardObjects["ENEMY1"].UntilEndOfTurnPowerModifiers);
        await game.Replay();
    }

    // 天际漫游者 VEN·060：「战场上的一名单位」
    [Fact]
    public async Task AnActivatedSkillMarksAUnitThatLeftTheBattlefield()
    {
        var initial = AttackDamageDistributionTests.Spell(VenActivatedUnitTests.InBase("VEN·060"), "BLINK", Blink, "P2");
        initial = LocalDestructionRecallTests.At(initial, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(initial);
        await game.Act("P1", new ActivateAbilityCommand("UNIT", "SKY_STRIDER_DISCARD_DAMAGE", ["ENEMY"],
            OptionalCosts: ["DISCARD_HAND_CARD:DISCARD"]));
        await BlinkAway(game, "UNIT", "ENEMY");
        Assert.Equal(0, game.State.CardObjects["ENEMY"].Damage);
        await game.Replay();
    }

    // 流光镜影 VEN·151：「战场上的一名单位」
    [Fact]
    public async Task ALegendSkillMarksAUnitThatLeftTheBattlefield()
    {
        var initial = AttackDamageDistributionTests.Spell(LegendEmpowerSpentEffectTests.EnemyPosition("VEN·151"), "BLINK", Blink, "P2");
        initial = initial with { RunePools = new Dictionary<string, RunePool>(initial.RunePools) { ["P2"] = new(2, 0) } };
        var game = new Driver(initial);
        await game.Act("P1", new LegendActCommand("LEGEND", LegendActionAbilityCatalog.MelLegendAbilityId, ["ENEMY"], []));
        await BlinkAway(game, "LEGEND", "ENEMY");
        Assert.Equal(initial.CardObjects["ENEMY"].Power, game.State.CardObjects["ENEMY"].Power);
        await game.Replay();
    }

    // 远古巨龙 UNL-118：「在每个位置选择最多一名敌方单位」
    [Fact]
    public async Task ElderDragonMarksOnlyTheUnitThatLeftTheLocationItWasChosenAt()
    {
        var game = new Driver(Put(Put(Put(Create(), "DRAGON", "UNL-118/219", "P1", "HAND"),
            "AWAY", Vanguard, "P2", "BATTLEFIELD", "OTHER"), "BLINK", Blink, "P2", "HAND"));
        await game.Act("P1", new PlayCardCommand("DRAGON", "UNL-118/219", []));
        await Choose(game, "AWAY", "ENEMY");
        Assert.Equal((true, true), (Marks(game.State, "DRAGON")["AWAY"], Marks(game.State, "DRAGON")["ENEMY"]));
        await Answer(game, "P2", "BLINK", Blink, "AWAY");
        Assert.Equal((false, true), (Marks(game.State, "DRAGON")["AWAY"], Marks(game.State, "DRAGON")["ENEMY"]));
        await game.Top();
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Graveyard);
        Assert.Contains("AWAY", game.State.PlayerZones["P2"].Base); Assert.Equal(0, game.State.CardObjects["AWAY"].Damage);
        await game.Replay();
    }

    // 黑影 UNL-194：「一名进攻此处的敌方单位」
    [Fact]
    public async Task ShadowMarksAUnitThatNoLongerAttacksHere()
    {
        var initial = AttackDamageDistributionTests.Spell(AttackDamageDistributionTests.Position("OGN·001/298"), "BLINK", Blink, "P1");
        var game = new Driver(initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["ENEMY1"] = initial.CardObjects["ENEMY1"] with { CardNo = "UNL-194/219", Power = 3 } } });
        await game.Act("P1", new MoveUnitCommand("HOST", "BASE", "BATTLEFIELD:F", []));
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new ActivateAbilityCommand("ENEMY1", P4ActivatedAbilityCatalog.ShadowStunAbilityId, ["HOST"], []));
        AssertMarked(game.State, "ENEMY1", true);
        await Answer(game, "P1", "BLINK", Blink, "HOST");
        AssertMarked(game.State, "ENEMY1", false);
        await game.Top();
        Assert.DoesNotContain("STUNNED", game.State.CardObjects["HOST"].UntilEndOfTurnEffects);
        await game.Replay();
    }

    // 守门者马杜里 UNL-144：「如果我的战力大于一处敌方控制的战场上所有敌方单位的战力总和」
    [Fact]
    public async Task MaduliCanActivateAtParityAndMoveAfterAResponse()
    {
        var state = Put(Put(Create(), "MADULI", "UNL-144/219", "P1", "BASE"), "MIGHT", Might, "P1", "HAND");
        state = Put(state, "GUARD", Vanguard, "P2", "BATTLEFIELD", "OTHER");
        foreach (var id in new[] { "ONE", "TWO" })
            state = Put(state, id, "OGN·096/298", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) {
            ["P1"] = new(5, 0, new Dictionary<string, int> { [RuneTrait.Purple] = 1 }) } });
        await game.Act("P1", new ActivateAbilityCommand("MADULI", P4ActivatedAbilityCatalog.GatekeeperMaduliMoveAbilityId, ["OTHER"], []));
        AssertMarked(game.State, "MADULI", true);
        await Answer(game, "P1", "MIGHT", Might, "MADULI");
        await game.Top();
        Assert.Equal("OTHER", game.State.ObjectLocations["MADULI"].BattlefieldObjectId);
        await game.Replay();
    }

    [Fact]
    public async Task MaduliKeepsALegalTargetWhenEnemyPowerRises()
    {
        var initial = Put(Put(Put(Create(), "MADULI", "UNL-144/219", "P1", "BASE"),
            "GUARD", Vanguard, "P2", "BATTLEFIELD", "OTHER"), "MIGHT", Might, "P2", "HAND");
        var game = new Driver(initial with { RunePools = new Dictionary<string, RunePool>(initial.RunePools) {
            ["P1"] = new(5, 0, new Dictionary<string, int> { [RuneTrait.Purple] = 1 }) } });
        await game.Act("P1", new ActivateAbilityCommand("MADULI", P4ActivatedAbilityCatalog.GatekeeperMaduliMoveAbilityId, ["OTHER"], []));
        AssertMarked(game.State, "MADULI", true);
        await Answer(game, "P2", "MIGHT", Might, "GUARD");
        AssertMarked(game.State, "MADULI", true);
        await game.Top();
        Assert.Contains("MADULI", game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    // 诡术妖姬 UNL-199：「该“映像”变为该处另一名单位的复制体」
    [Fact]
    public async Task LeblancMarksTheUnitToCopyThatLeftTheBattlefield()
    {
        var game = await LeblancCopiesAlly();
        var image = Assert.Single(OfficialTokenReplacementTests.Tokens(game.State)).ObjectId;
        AssertMarked(game.State, "LEGEND", true);
        await Answer(game, "P1", "BLINK", Blink, "ALLY");
        AssertMarked(game.State, "LEGEND", false);
        await game.Top();
        Assert.Equal(0, game.State.CardObjects[image].Power);
        await game.Replay();
    }

    [Fact]
    public async Task AnImageWithACopiedExhaustSkillCannotLendItToHeimer()
    {
        var board = Put(Create(), "HEIMER", "OGN·111/298", "P1", "BASE");
        board = board with { CardObjects = new Dictionary<string, CardObjectState>(board.CardObjects) {
            ["ALLY"] = OfficialGarenConquestBattlefieldCountTests.Printed("ALLY", "OGN·078/298", "P1")
                with { ControllerId = "P1" } } };
        var game = await LeblancCopiesAlly(board);
        await game.Top();
        var image = Assert.Single(OfficialTokenReplacementTests.Tokens(game.State));
        Assert.Equal("OGN·078/298", image.CardNo);
        var donors = BorrowedExhaustRules.Abilities(game.State, "P1", game.State.CardObjects["HEIMER"])
            .Select(pair => pair.Donor.ObjectId).ToArray();
        Assert.Contains("ALLY", donors);
        Assert.DoesNotContain(image.ObjectId, donors);
        await game.Replay();
    }

    // The image has entered at OTHER and P1 has chosen ALLY for it to copy.
    internal static async Task<Driver> LeblancCopiesAlly(MatchState? board = null)
    {
        var initial = Put(Put(board ?? Create(), "DISCARD", Vanguard, "P1", "HAND"), "BLINK", Blink, "P1", "HAND");
        initial = initial with { PlayerZones = new Dictionary<string, PlayerZones>(initial.PlayerZones) {
                ["P1"] = initial.PlayerZones["P1"] with { LegendZone = ["LEGEND"] } },
            CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
                ["LEGEND"] = OfficialGarenConquestBattlefieldCountTests.Printed("LEGEND", "UNL-199/219", "P1") with { ControllerId = "P1" } },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(initial.ObjectLocations) { ["LEGEND"] = new("P1", "LEGEND") } };
        var game = new Driver(initial);
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
        await game.Act("P1", new PassFocusCommand()); await game.Act("P2", new PassFocusCommand());
        await Choose(game, "DISCARD"); await game.Top();
        await Choose(game, "ALLY");
        return game;
    }

    // 阿兹尔 SFD·050：「选择一个受你控制的单位……如果该单位已配有武装，则你可以选择将其中一件武装贴附到我身上」
    [Fact]
    public async Task AzirMarksTheArmamentThatAnotherUnitCarriesNow()
    {
        var initial = Put(Put(Put(Put(Create(), "AZIR", "SFD·050/221", "P1", "BATTLEFIELD", "BF"),
            "THIRD", Vanguard, "P1", "BASE"), "GEAR", "SFD·022/221", "P1", "BASE"), "ATTACH", "SFD·011/221", "P1", "HAND");
        var game = new Driver(CoreRuleEngine.RecomputeRuleDerivedKeywords(initial with {
            CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
                ["GEAR"] = initial.CardObjects["GEAR"] with { AttachedToObjectId = "ALLY" } },
            RunePools = new Dictionary<string, RunePool>(initial.RunePools) {
                ["P1"] = new(5, 0, new Dictionary<string, int> { [RuneTrait.Green] = 1 }) } }));
        await game.Act("P1", new ActivateAbilityCommand("AZIR", P4ActivatedAbilityCatalog.AzirSwiftSwapAbilityId, ["ALLY", "GEAR"], []));
        Assert.Equal((true, true), (Marks(game.State, "AZIR")["ALLY"], Marks(game.State, "AZIR")["GEAR"]));
        await Answer(game, "P1", "ATTACH", "SFD·011/221", "THIRD", "GEAR");
        Assert.Equal((true, false), (Marks(game.State, "AZIR")["ALLY"], Marks(game.State, "AZIR")["GEAR"]));
        await game.Top();
        Assert.Null(game.State.PendingCardChoice);
        Assert.Equal(("BASE", "BATTLEFIELD"), (game.State.ObjectLocations["AZIR"].Zone, game.State.ObjectLocations["ALLY"].Zone));
        Assert.Equal("THIRD", game.State.CardObjects["GEAR"].AttachedToObjectId);
        await game.Replay();
    }

    // 妖异狐火 OGN·256：「任意数量的单位，这些单位总计战力不得高于4」
    [Fact]
    public async Task SpiritFireMarksItsLastUnitWhenThatUnitAloneIsTooStrong()
    {
        var initial = Put(Put(Put(Put(Put(Create(), "FIRE", "OGN·256/298", "P1", "HAND"),
            "GROWS", Vanguard, "P2", "BATTLEFIELD", "OTHER"), "LEAVES", Vanguard, "P2", "BATTLEFIELD", "OTHER"),
            "MIGHT", Might, "P2", "HAND"), "BLINK", Blink, "P2", "HAND");
        var game = new Driver(initial with { CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
            ["GROWS"] = initial.CardObjects["GROWS"] with { Power = 3 }, ["LEAVES"] = initial.CardObjects["LEAVES"] with { Power = 1 } } });
        await game.Act("P1", new PlayCardCommand("FIRE", "OGN·256/298", ["GROWS", "LEAVES"]));
        await Answer(game, "P2", "MIGHT", Might, "GROWS");
        // GROWS alone exceeds the cap, even while LEAVES is still on the battlefield.
        Assert.Equal((false, true), (Marks(game.State, "FIRE")["GROWS"], Marks(game.State, "FIRE")["LEAVES"]));
        await Answer(game, "P2", "BLINK", Blink, "LEAVES");
        Assert.Equal((false, false), (Marks(game.State, "FIRE")["GROWS"], Marks(game.State, "FIRE")["LEAVES"]));
        await game.Top();
        foreach (var option in new[] { "REMOVE:GROWS", "CONFIRM" })
        {
            var request = game.State.PendingRuleChoice!.Request;
            Assert.Equal(option, Assert.Single(request.Options).Id);
            await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", [option]));
        }
        Assert.Empty(game.State.StackItems);
        Assert.Contains("GROWS", game.State.PlayerZones["P2"].Battlefields); Assert.Contains("LEAVES", game.State.PlayerZones["P2"].Base);
        await game.Replay();
    }

    // 废弃大厅 UNL-205：「在此处控制的一名单位在本回合内+1」
    [Fact]
    public async Task TheAbandonedHallMarksAUnitThatIsNoLongerThere()
    {
        var game = new Driver(Put(Put(Put(Create("UNL-205/219"), "HERE", Vanguard, "P1", "BATTLEFIELD", "BF"),
            "MIGHT", Might, "P1", "HAND"), "BLINK", Blink, "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("MIGHT", Might, ["ALLY"])); await game.Top();
        await Choose(game, "HERE");
        AssertMarked(game.State, "BF", true);
        await Answer(game, "P1", "BLINK", Blink, "HERE");
        AssertMarked(game.State, "BF", false);
        await game.Top();
        Assert.Empty(game.State.StackItems); Assert.Empty(game.State.CardObjects["HERE"].UntilEndOfTurnPowerModifiers);
        await game.Replay();
    }

    private static Task Choose(Driver game, params string[] ids)
    {
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        return game.Act(choice.PlayerId, new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ids));
    }

    // The player answers the skill on the chain with a spell, which resolves first.
    private static async Task Answer(Driver game, string player, string spell, string cardNo, params string[] targets)
    {
        if (game.State.PriorityPlayerId != player) await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        await game.Act(player, new PlayCardCommand(spell, cardNo, targets)); await game.Top();
    }

    // P1's skill is on the chain. P2 answers by moving the chosen unit back to base, and then the skill resolves.
    private static async Task BlinkAway(Driver game, string source, string target)
    {
        AssertMarked(game.State, source, true);
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("BLINK", Blink, [target])); await game.Top();
        Assert.Equal("BASE", game.State.ObjectLocations[target].Zone);
        AssertMarked(game.State, source, false);
        await game.Top();
        Assert.DoesNotContain(game.State.StackItems, item => item.SourceObjectId == source);
    }

    internal static void AssertMarked(MatchState state, string source, bool valid)
        => Assert.Equal(valid, Assert.Single(Marks(state, source)).Value);

    // Both players and the spectators see the same mark for each target.
    internal static IReadOnlyDictionary<string, bool?> Marks(MatchState state, string source)
    {
        var targets = Assert.Single(state.StackItems, item => item.SourceObjectId == source).TargetObjectIds;
        IReadOnlyList<bool?>? shown = null;
        foreach (var view in ResolutionResult.BuildSnapshots(state).Values.Append(ResolutionResult.BuildSpectatorSnapshot(state)))
        {
            var item = view.Stack.Select(entry => Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(entry))
                .Single(entry => Equals(entry["sourceObjectId"], source));
            var marks = Assert.IsAssignableFrom<IReadOnlyList<bool?>>(item["targetValidity"]);
            Assert.Equal(shown ?? marks, marks);
            shown = marks;
        }
        return targets.Zip(shown!).ToDictionary(pair => pair.First, pair => pair.Second);
    }
}
