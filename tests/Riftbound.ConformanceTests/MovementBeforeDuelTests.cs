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

    // CN 323.11–12, 344, 383.3: a trigger earned by the resolving skill also precedes the duel.
    private static void WaitingFor(Driver game, string source)
    {
        Assert.Equal(source, Assert.Single(game.State.StackItems).SourceObjectId);
        Assert.False(game.State.SpellDuelState.IsActive);
        Assert.False(game.State.CardObjects["ENEMY"].IsDefending);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind is "SPELL_DUEL_STARTED" or "BATTLE_ROLES_ESTABLISHED");
    }

    private static async Task ResolveDefense(Driver game)
    {
        Assert.True(game.State.SpellDuelState.IsActive);
        Assert.True(game.State.CardObjects["ENEMY"].IsDefending);
        Assert.Equal("MASK", Assert.Single(game.State.StackItems).SourceObjectId);
        await game.Top();
        Assert.Equal("P1", game.State.FocusPlayerId);
        Assert.Single(game.Events(), e => e.Event.Kind == "SPELL_DUEL_STARTED");
        await game.Replay();
    }

    [Fact]
    public async Task MerchantDiscardResolvesJinxBeforeDefense()
    {
        var state = Put(Defended(), "MERCHANT", "OGN·185/298", "P1", "BASE");
        state = Put(state, "JINX", "OGN·202/298", "P1", "BASE");
        state = CommonTriggerTimingTests.Change(state, "JINX", card => card with { IsExhausted = true });
        state = Put(state, "FODDER", "OGN·219/298", "P1", "HAND");
        var game = new Driver(Put(state, "KEEP", "OGN·219/298", "P1", "HAND"));
        await game.Act("P1", new MoveUnitCommand("MERCHANT", "BASE", "BATTLEFIELD:BF"));
        WaitingFor(game, "MERCHANT");
        await game.Top();
        var choice = Assert.IsType<PendingHandChoiceState>(game.State.PendingHandChoice);
        await game.Act("P1", new ChooseHandCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["FODDER"]));
        Assert.Contains("FODDER", game.State.PlayerZones["P1"].Graveyard);
        WaitingFor(game, "JINX");
        Assert.True(game.State.CardObjects["JINX"].IsExhausted);
        await game.Top();
        Assert.False(game.State.CardObjects["JINX"].IsExhausted);
        Assert.Equal(state.CardObjects["JINX"].Power + 1, game.State.CardObjects["JINX"].Power);
        await ResolveDefense(game);
    }

    [Fact]
    public async Task SecondDrawFromMovementConfirmsAndResolvesGemBeforeDefense()
    {
        var state = Put(Defended(), "MOVER", "SFD·048/221", "P1", "BASE");
        state = Put(state, "GEM", "UNL-074/219", "P1", "BASE");
        var game = new Driver(state with { DrawLedger = new(state.TurnNumber, new Dictionary<string, int> { ["P1"] = 1 }) });
        await game.Act("P1", new MoveUnitCommand("MOVER", "BASE", "BATTLEFIELD:BF"));
        WaitingFor(game, "MOVER");
        await game.Top();
        Assert.Equal(2, game.State.DrawLedger.Counts["P1"]);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("TRIGGER_CONFIRMATION", choice.ChoiceWindow);
        WaitingFor(game, "GEM");
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["MOVER"]));
        WaitingFor(game, "GEM");
        await game.Top();
        Assert.Equal(state.CardObjects["MOVER"].Power + 2, game.State.CardObjects["MOVER"].Power);
        await ResolveDefense(game);
    }

    // CN 323.5–6: occupancy is checked at open cleanup, after all responses and movement skills.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LastOccupantKeepsControlAndStandbyUntilTheChainOpens(bool returnInResponse)
    {
        var state = PutUnitInBase(Create(), "NILAH", "UNL-115/219", "P1");
        state = RadUnitEffectTestFixture.Place(state, "NILAH", "P1", "BATTLEFIELD", "BF");
        state = RadUnitEffectTestFixture.Place(state, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "SECRET", "OGN·135/298", "P1", "HAND");
        var game = new Driver(Put(state, "SONG", "RAD·098/167", "P2", "HAND"));
        await game.Act("P1", new HideCardCommand("SECRET", "OGN·135/298", "BATTLEFIELD:BF", ["STANDBY_A"]));
        await game.Act("P1", new MoveUnitCommand("NILAH", "BATTLEFIELD:BF", "BATTLEFIELD:OTHER", ["ROAM"]));
        WaitingFor(game, "NILAH");
        Assert.Empty(game.State.BattlefieldStates["BF"].OccupantControllerIds);
        AssertRetained();
        if (returnInResponse)
        {
            await game.Act("P1", new PassPriorityCommand());
            await game.Act("P2", new PlayCardCommand("SONG", "RAD·098/167", ["NILAH"], Destination: "BATTLEFIELD:BF"));
            await game.Top();
            Assert.Equal("BF", game.State.ObjectLocations["NILAH"].BattlefieldObjectId);
            Assert.Equal(2, game.State.StackItems.Count);
            AssertRetained();
            await game.Top();
            WaitingFor(game, "NILAH");
            await game.Top();
            Assert.Equal(2, game.State.PlayerExperience["P1"]);
            Assert.Empty(game.State.StackItems);
            AssertRetained();
            Assert.DoesNotContain(game.Events(), e => e.Event.Kind is "SPELL_DUEL_STARTED" or "BATTLE_ROLES_ESTABLISHED");
        }
        else
        {
            await game.Top();
            Assert.Equal(1, game.State.PlayerExperience["P1"]);
            Assert.Null(game.State.BattlefieldStates["BF"].ControllerId);
            Assert.Contains("SECRET", game.State.PlayerZones["P1"].Graveyard);
            var xp = Assert.Single(game.Events(), e => e.Event.Kind == "EXPERIENCE_GAINED");
            var lost = Assert.Single(game.Events(), e => e.Event.Kind == "BATTLEFIELD_CONTROL_LOST");
            var started = Assert.Single(game.Events(), e => e.Event.Kind == "SPELL_DUEL_STARTED");
            Assert.True(xp.Sequence < lost.Sequence && lost.Sequence < started.Sequence);
            Assert.Equal(xp.Tick, started.Tick);
        }
        await game.Replay();

        void AssertRetained()
        {
            Assert.Equal("P1", game.State.BattlefieldStates["BF"].ControllerId);
            Assert.True(game.State.CardObjects["SECRET"].IsFaceDown);
            Assert.Equal("BF", game.State.ObjectLocations["SECRET"].BattlefieldObjectId);
            Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "BATTLEFIELD_CONTROL_LOST");
        }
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
        await ResolveDefense(game);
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
