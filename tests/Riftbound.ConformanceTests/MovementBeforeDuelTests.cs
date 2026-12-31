using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class MovementBeforeDuelTests
{
    private static MatchState Defended()
    {
        var state = RadUnitEffectTestFixture.Place(Create(), "BF", "P2", "BATTLEFIELD", "BF");
        state = RadUnitEffectTestFixture.Place(state, "ENEMY", "P2", "BATTLEFIELD", "BF");
        return Put(state, "MASK", "OGN·060/298", "P2", "BASE");
    }

    [Theory]
    [InlineData("single")]
    [InlineData("group")]
    [InlineData("spell")]
    public async Task MovementResolvesBeforeTheDefenderAcquiresItsRole(string move)
    {
        var state = Put(Defended(), "BLADE", "VEN·011", "P1", "BASE");
        state = Put(state, "WIND", "OGN·173/298", "P1", "HAND");
        state = Put(state, "OTHER-UNIT", "OGN·219/298", "P1", "BASE");
        state = CommonTriggerTimingTests.Change(state, "BLADE", card => card with { AttachedToObjectId = "ALLY" });
        var game = new Driver(CoreRuleEngine.RecomputeRuleDerivedKeywords(state));
        if (move == "spell")
        {
            await game.Act("P1", new PlayCardCommand("WIND", "OGN·173/298", ["ALLY"], Destination: "BATTLEFIELD:BF"));
            await game.Top();
        }
        else
            await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:BF",
                SourceObjectIds: move == "group" ? ["ALLY", "OTHER-UNIT"] : null));

        Assert.False(game.State.SpellDuelState.IsActive);
        Assert.False(game.State.CardObjects["ENEMY"].IsDefending);
        Assert.Equal("VEN·011", Assert.Single(game.State.StackItems).CardNo);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "BATTLE_ROLES_ESTABLISHED");
        await game.Top();
        Assert.True(game.State.SpellDuelState.IsActive);
        Assert.True(game.State.CardObjects["ENEMY"].IsDefending);
        Assert.Equal("MASK", Assert.Single(game.State.StackItems).SourceObjectId);
        await game.Top();
        Assert.Equal("P1", game.State.FocusPlayerId);
        Assert.Single(game.Events(), e => e.Event.Kind == "SPELL_DUEL_STARTED");
        await game.Replay();
    }

    [Fact]
    public async Task ExhaustionCostAndItsInsightChoiceFinishBeforeAnEmptyFieldDuel()
    {
        var state = CommonTriggerTimingTests.Change(Create(), "BF", card => card with { ControllerId = null });
        var game = new Driver(Put(state, "ORACLE", "RAD·053/167", "P1", "BASE"));
        await game.Act("P1", new MoveUnitCommand("ORACLE", "BASE", "BATTLEFIELD:BF"));
        Assert.False(game.State.SpellDuelState.IsActive);
        Assert.Equal("EXHAUSTED", Assert.Single(game.State.StackItems).InsightContext!.Kind);
        await game.Top();
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("INSIGHT", choice.ChoiceWindow);
        Assert.False(game.State.SpellDuelState.IsActive);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [choice.LegalObjectIds[0]]));
        Assert.True(game.State.SpellDuelState.IsActive);
        Assert.Equal("P1", game.State.FocusPlayerId);
        await game.Replay();
    }

    [Fact]
    public async Task ReturningTheOnlyContesterInResponsePreventsTheBattle()
    {
        var state = Put(Defended(), "BLADE", "VEN·011", "P1", "BASE");
        state = CommonTriggerTimingTests.Change(state, "BLADE", card => card with { AttachedToObjectId = "ALLY" });
        state = Put(state, "RETURN", "OGN·104/298", "P1", "HAND");
        var game = new Driver(CoreRuleEngine.RecomputeRuleDerivedKeywords(state));
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:BF"));
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["ALLY"]));
        await game.Top();
        await game.Top();
        Assert.Empty(game.State.StackItems);
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Hand);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind is "SPELL_DUEL_STARTED" or "BATTLE_ROLES_ESTABLISHED");
        await game.Replay();
    }

    [Theory]
    [InlineData("UNL-022/219", "POWER_GAINED")]
    [InlineData("VEN·095", "TRIGGER_NOT_CONFIRMED")]
    public async Task ImmediateResourceOrDeclinedCostDoesNotLeaveTheContestWaiting(string mover, string finished)
    {
        var state = CommonTriggerTimingTests.Change(Create(), "BF", card => card with { ControllerId = null });
        var game = new Driver(Put(state, "MOVER", mover, "P1", "BASE"));
        await game.Act("P1", new MoveUnitCommand("MOVER", "BASE", "BATTLEFIELD:BF"));
        if (mover == "VEN·095")
        {
            var choice = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
            Assert.Equal("MOVEMENT_OPTIONAL_BURN", choice.Request.Kind);
            await game.Act("P1", new PayCostCommand(choice.Request.Id, "RULE_REPLACEMENT", ["DECLINE"]));
        }
        var done = Assert.Single(game.Events(), e => e.Event.Kind == finished);
        var opened = Assert.Single(game.Events(), e => e.Event.Kind == "SPELL_DUEL_STARTED");
        Assert.True(done.Sequence < opened.Sequence);
        Assert.Equal(done.Tick, opened.Tick);
        Assert.Empty(game.State.StackItems);
        Assert.Equal("P1", game.State.FocusPlayerId);
        await game.Replay();
    }
}
