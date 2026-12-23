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
    public async Task MaduliMarksABattlefieldThatIsNoLongerWeaker()
    {
        var initial = Put(Put(Put(Create(), "MADULI", "UNL-144/219", "P1", "BASE"),
            "GUARD", Vanguard, "P2", "BATTLEFIELD", "OTHER"), "MIGHT", Might, "P2", "HAND");
        var game = new Driver(initial with { RunePools = new Dictionary<string, RunePool>(initial.RunePools) {
            ["P1"] = new(5, 0, new Dictionary<string, int> { [RuneTrait.Purple] = 1 }) } });
        await game.Act("P1", new ActivateAbilityCommand("MADULI", P4ActivatedAbilityCatalog.GatekeeperMaduliMoveAbilityId, ["OTHER"], []));
        AssertMarked(game.State, "MADULI", true);
        await Answer(game, "P2", "MIGHT", Might, "GUARD");
        AssertMarked(game.State, "MADULI", false);
        await game.Top();
        Assert.Contains("MADULI", game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    // 诡术妖姬 UNL-199：「该“映像”变为该处另一名单位的复制体」
    [Fact]
    public async Task LeblancMarksTheUnitToCopyThatLeftTheBattlefield()
    {
        var initial = Put(Put(Create(), "DISCARD", Vanguard, "P1", "HAND"), "BLINK", Blink, "P1", "HAND");
        initial = initial with { PlayerZones = new Dictionary<string, PlayerZones>(initial.PlayerZones) {
                ["P1"] = initial.PlayerZones["P1"] with { LegendZone = ["LEGEND"] } },
            CardObjects = new Dictionary<string, CardObjectState>(initial.CardObjects) {
                ["LEGEND"] = OfficialGarenConquestBattlefieldCountTests.Printed("LEGEND", "UNL-199/219", "P1") with { ControllerId = "P1" } },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(initial.ObjectLocations) { ["LEGEND"] = new("P1", "LEGEND") } };
        var game = new Driver(initial);
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
        await game.Act("P1", new PassFocusCommand()); await game.Act("P2", new PassFocusCommand());
        await Choose(game, "DISCARD"); await game.Top();
        var image = Assert.Single(OfficialTokenReplacementTests.Tokens(game.State)).ObjectId;
        await Choose(game, "ALLY");
        AssertMarked(game.State, "LEGEND", true);
        await Answer(game, "P1", "BLINK", Blink, "ALLY");
        AssertMarked(game.State, "LEGEND", false);
        await game.Top();
        Assert.Equal(0, game.State.CardObjects[image].Power);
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
    private static async Task Answer(Driver game, string player, string spell, string cardNo, string target)
    {
        if (game.State.PriorityPlayerId != player) await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        await game.Act(player, new PlayCardCommand(spell, cardNo, [target])); await game.Top();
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
