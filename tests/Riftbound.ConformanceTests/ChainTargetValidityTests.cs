using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

// CN 359.3.e.2: a skill checks its targets again when it resolves. The chain marks the ones it would now ignore,
// also when the chosen unit is still on the field.
public sealed class ChainTargetValidityTests
{
    private const string Blink = "OGS·011/024";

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
    {
        foreach (var view in ResolutionResult.BuildSnapshots(state).Values.Append(ResolutionResult.BuildSpectatorSnapshot(state)))
        {
            var item = view.Stack.Select(entry => Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(entry))
                .Single(entry => Equals(entry["sourceObjectId"], source));
            Assert.Equal(valid, Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<bool?>>(item["targetValidity"])));
        }
    }
}
