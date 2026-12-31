using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using static Riftbound.ConformanceTests.RadUnitEffectTestFixture;

namespace Riftbound.ConformanceTests;

// The journal driver cold-restores and replays every command, including each choice.
public sealed class BattlefieldCleanupTests
{
    private const string Standby = "OGN·135/298";
    private static HideCardCommand Hide() => new("SECRET", Standby, "BATTLEFIELD:BF", ["STANDBY_A"]);

    private static MatchState Board()
    {
        var state = CommonTriggerTimingTests.Change(Create(), "OTHER", card => card with { ControllerId = null });
        return Put(state, "SECRET", Standby, "P1", "HAND");
    }

    private static long Sequence(Driver game, string kind) =>
        Assert.Single(game.Events(), e => e.Event.Kind == kind).Sequence;

    private static long LostWithStandby(Driver game, params string[] controllers)
    {
        Assert.Null(game.State.BattlefieldStates["BF"].ControllerId);
        Assert.Empty(game.State.BattlefieldStates["BF"].StandbyObjectIds);
        Assert.Contains("SECRET", game.State.PlayerZones["P1"].Graveyard);
        var removed = Sequence(game, "BATTLEFIELD_STANDBY_REMOVED");
        var losses = game.Events().Where(e => e.Event.Kind == "BATTLEFIELD_CONTROL_LOST").ToArray();
        Assert.Equal(controllers, losses.Select(e => (string)e.Event.Payload["previousControllerId"]!));
        Assert.All(losses, e => Assert.Equal("BF", e.Event.Payload["battlefieldObjectId"]));
        Assert.True(losses[^1].Sequence < removed);
        return losses[^1].Sequence;
    }

    private static async Task<Driver> AmbushMinefieldAtEndStep(string defender)
    {
        var state = Place(Create("SFD·212/221"), "BF", "P2", "BATTLEFIELD", "BF");
        state = Put(state, "DEFENDER", defender, "P2", "BATTLEFIELD", "BF");
        state = Place(state, "ENEMY", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "ANNIE", "OGS·017/024", "P1", "LEGEND");
        state = Put(state, "RENGAR", "UNL-120/219", "P1", "HAND");
        state = Put(state, "BACK", "OGN·104/298", "P2", "HAND");
        state = Put(state, "RUNE", "UNL-R04", "P2", "RUNE_DECK");
        var game = new Driver(state with { PlayerScores = new Dictionary<string, int> { ["P1"] = 0, ["P2"] = 7 } });
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal("ANNIE", Assert.Single(game.State.StackItems).SourceObjectId);
        await game.Act("P1", new PlayCardCommand("RENGAR", "UNL-120/219", [], Destination: "BATTLEFIELD:BF"));
        await DuelBecomesBattleTests.Settle(game);
        Assert.Equal(MatchPhases.TurnEnd, game.State.Phase);
        Assert.Equal("BF", game.State.BattleState.BattlefieldObjectId);
        await DuelBecomesBattleTests.PassTheFocus(game);
        await game.Act("P1", new DeclareBattleCommand("BF", ["RENGAR"], ["DEFENDER"], ["COMBAT_ASSIGNMENT"]));
        return game;
    }

    private static async Task ReturnOtherGuard(Driver game)
    {
        await DuelBecomesBattleTests.Until(game, () => game.State.PriorityPlayerId == "P2");
        await game.Act("P2", new PlayCardCommand("BACK", "OGN·104/298", ["ENEMY"]));
        await game.Top();
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Hand);
        Assert.Equal("P2", game.State.BattlefieldStates["OTHER"].ControllerId);
        Assert.NotNull(game.State.PendingBattleResult);
        Assert.Single(game.State.StackItems);
    }

    // CN 309.2, 317.2.f, 323.5, 468.5–7: the final battle continuation
    // starts with an empty chain. Losing OTHER must precede P2's 315.2.b.2 Hold.
    private static async Task FinishMinefieldWithoutEmptyHold(Driver game)
    {
        Assert.Equal("CONTROL_TRIGGERS", game.State.PendingBattleResult!.Stage);
        Assert.Equal("BF", Assert.Single(game.State.StackItems).SourceObjectId);
        Assert.Equal("P1", game.State.BattlefieldStates["BF"].ControllerId);
        var milled = game.State.PlayerZones["P1"].MainDeck.Take(2).ToArray();
        await game.Top();
        Assert.Equal(milled, game.State.PlayerZones["P1"].Graveyard);
        Assert.Null(game.State.PendingBattleResult);
        Assert.Null(game.State.BattlefieldStates["OTHER"].ControllerId);
        var lost = Assert.Single(game.Events(), e => e.Event.Kind == "BATTLEFIELD_CONTROL_LOST");
        Assert.Equal("OTHER", lost.Event.Payload["battlefieldObjectId"]);
        Assert.Equal("P2", lost.Event.Payload["previousControllerId"]);
        Assert.True(lost.Sequence < Sequence(game, "TURN_PLAYER_ADVANCED"));
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "BATTLEFIELD_HELD");
        Assert.Equal((MatchStatuses.InProgress, "P2", MatchPhases.Main),
            (game.State.Status, game.State.TurnPlayerId, game.State.Phase));
        Assert.Equal((1, 7), (game.State.PlayerScores["P1"], game.State.PlayerScores["P2"]));
        await game.Replay();
    }

    [Fact]
    public async Task LastGuardReturnedDuringMinefieldConquestCannotWinByHoldingAnEmptyField()
    {
        var game = await AmbushMinefieldAtEndStep("OGN·210/298");
        Assert.Equal("BF", Assert.Single(game.State.StackItems).SourceObjectId);
        await ReturnOtherGuard(game);
        await FinishMinefieldWithoutEmptyHold(game);
    }

    [Fact]
    public async Task LastGuardReturnedDuringBattleCleanupStaysGoneThroughLastBreathAndConquest()
    {
        var game = await AmbushMinefieldAtEndStep("OGN·096/298");
        Assert.Equal("CLEANUP_TRIGGERS", game.State.PendingBattleResult!.Stage);
        Assert.Equal("DEFENDER", Assert.Single(game.State.StackItems).SourceObjectId);
        await ReturnOtherGuard(game);
        var draw = game.State.PlayerZones["P2"].MainDeck[0];
        await game.Top();
        Assert.Contains(draw, game.State.PlayerZones["P2"].Hand);
        Assert.True(Sequence(game, "UNIT_RETURNED_TO_HAND") < Sequence(game, "BATTLE_RESULT_DETERMINED"));
        await FinishMinefieldWithoutEmptyHold(game);
    }

    // CN 319–323, 323.5–6.a: an Ephemeral guard dies before Hold, even if
    // resolving that skill and scoring would otherwise be in the same command.
    [Fact]
    public async Task EphemeralLastGuardLosesControlAndStandbyBeforeHold()
    {
        Assert.True(P6TokenFactoryCatalog.TryGetByCardNo(P6TokenFactoryCatalog.FaerieTokenCardNo, out var factory));
        var state = CommonTriggerTimingTests.Change(Board(), "ALLY",
            _ => factory.CreateObject("ALLY", "P1", "P1", false));
        var game = new Driver(Place(state, "ALLY", "P1", "BATTLEFIELD", "BF"));
        await game.Act("P1", Hide());
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new EndTurnCommand());
        Assert.Equal("SCORE", game.State.TurnStartStep);
        Assert.Equal("ALLY", Assert.Single(game.State.StackItems).SourceObjectId);
        Assert.Equal("P1", game.State.BattlefieldStates["BF"].ControllerId);
        Assert.Contains("SECRET", game.State.BattlefieldStates["BF"].StandbyObjectIds);
        await game.Top();
        Assert.Equal(MatchPhases.Main, game.State.Phase);
        Assert.Equal(0, game.State.PlayerScores["P1"]);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "BATTLEFIELD_HELD");
        Assert.True(Sequence(game, "UNIT_DESTROYED") < LostWithStandby(game, "P1"));
        Assert.True(Sequence(game, "BATTLEFIELD_STANDBY_REMOVED") <
            game.Events().Last(e => e.Event.Kind == "RUNES_CALLED").Sequence);
        await game.Replay();
    }

    // CN 317.2.f, 323.5, 737: the recall must vacate the field before the extra turn.
    [Fact]
    public async Task TakeoverRecallLosesControlBeforeTimeWarpExtraTurn()
    {
        var state = Place(Board(), "BF", "P2", "BATTLEFIELD", "BF");
        state = Place(state, "ENEMY", "P2", "BATTLEFIELD", "BF");
        state = Put(state, "TAKE", "SFD·202/221", "P1", "HAND");
        var game = new Driver(Put(state, "WARP", "OGN·122/298", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("TAKE", "SFD·202/221", ["ENEMY"]));
        await game.Top();
        await HostileTakeoverDelayedControlTests.ToMain(game);
        Assert.Equal("P1", game.State.BattlefieldStates["BF"].ControllerId);
        Assert.Equal(1, game.State.PlayerScores["P1"]);
        await game.Act("P1", Hide());
        await game.Act("P1", new PlayCardCommand("WARP", "OGN·122/298", []));
        await game.Top();
        Assert.Equal("P1", game.State.ExtraTurnPlayerId);
        await game.Act("P1", new EndTurnCommand());
        Assert.NotNull(Assert.Single(game.State.StackItems).DelayedControlLoss);
        await game.Top();
        Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Base);
        Assert.Equal("P1", game.State.TurnPlayerId);
        Assert.Equal(state.TurnNumber + 1, game.State.TurnNumber);
        Assert.Equal(1, game.State.PlayerScores["P1"]);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "BATTLEFIELD_HELD");
        var lastLoss = LostWithStandby(game, "P2", "P1");
        Assert.True(Sequence(game, "UNIT_RECALLED_TO_CONTROLLER_BASE") < lastLoss);
        Assert.True(Sequence(game, "BATTLEFIELD_STANDBY_REMOVED") < Sequence(game, "TURN_PLAYER_ADVANCED"));
        await game.Replay();
    }

    // CN 190.3.a.1–2, 323.11, 464.2.c. The friendly mover arrives first
    // on one field and the enemy mover on the other, regardless of combat order.
    [Theory]
    [InlineData("BF", "OTHER")]
    [InlineData("OTHER", "BF")]
    public async Task EchoedVoidAssaultRecordsFirstEntrantAtEachField(string friendlyFirst, string enemyFirst)
    {
        var state = CommonTriggerTimingTests.Change(Board(), "BF", card => card with { ControllerId = null });
        state = Put(state, "GATE", "SFD·078/221", "P1", "BASE");
        state = Put(state, "ALLY2", "OGN·219/298", "P1", "BASE");
        state = Put(state, "ENEMY2", "OGN·219/298", "P2", "BASE");
        var game = new Driver(Put(state, "VOID", SequentialMovementTests.Spell, "P1", "HAND"));
        await game.Act("P1", new ActivateAbilityCommand("GATE", P4ActivatedAbilityCatalog.NextSpellEchoAbilityId, []));
        await game.Top();
        var first = "BATTLEFIELD:" + friendlyFirst;
        var second = "BATTLEFIELD:" + enemyFirst;
        await game.Act("P1", new PlayCardCommand("VOID", SequentialMovementTests.Spell, ["ALLY", "ENEMY"],
            OptionalCosts: ["ECHO"], MovementDestinations: [first, second],
            RepeatChoices: [new("", ["ALLY2", "ENEMY2"], [second, first])]));
        await game.Top();
        Assert.Equal(["ALLY", "ENEMY", "ALLY2", "ENEMY2"], game.Events()
            .Where(e => e.Event.Kind == "UNIT_MOVED_TO_BATTLEFIELD").Select(e => (string)e.Event.Payload["unitObjectId"]!));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(CoreRuleEngine.BattlefieldCombatChoiceWindow, choice.ChoiceWindow);
        Assert.Equal("P1", BattlefieldContestRules.Initiator(game.State, game.State.BattlefieldStates[friendlyFirst]));
        Assert.Equal("P2", BattlefieldContestRules.Initiator(game.State, game.State.BattlefieldStates[enemyFirst]));
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["BF"]));
        Assert.Equal("BF", game.State.SpellDuelState.BattlefieldObjectId);
        Assert.Equal(friendlyFirst == "BF" ? "P1" : "P2", game.State.FocusPlayerId);
        Assert.True(game.State.CardObjects[friendlyFirst == "BF" ? "ALLY" : "ENEMY"].IsAttacking);
        Assert.True(game.State.CardObjects[friendlyFirst == "BF" ? "ENEMY2" : "ALLY2"].IsDefending);
        await game.Replay();
    }

    // CN 204.4.b, 323.5: a response vacates BF. Declining the Patrol's
    // payment ends the pending group move, with no move event to drive cleanup.
    [Fact]
    public async Task DecliningPatrolGroupPaymentCleansTheFieldVacatedInResponse()
    {
        var state = Place(Board(), "ALLY", "P1", "BATTLEFIELD", "BF");
        state = Place(state, "OTHER", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "PATROL", "UNL-163/219", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "ENEMY2", "SFD·125/221", "P2", "BASE");
        state = Put(state, "MOVE", "UNL-054/219", "P1", "HAND");
        var game = new Driver(Put(state, "BACK", "OGN·104/298", "P1", "HAND"));
        await game.Act("P1", Hide());
        await game.Act("P1", new PlayCardCommand("MOVE", "UNL-054/219", ["ENEMY", "ENEMY2"], Destination: "BATTLEFIELD:OTHER"));
        await game.Act("P1", new PlayCardCommand("BACK", "OGN·104/298", ["ALLY"]));
        await game.Top();
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Hand);
        await game.Top();
        var choice = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
        Assert.Equal("IMPOSED_MOVEMENT_POWER_PAYMENT", choice.Request.Kind);
        Assert.Equal("P1", game.State.BattlefieldStates["BF"].ControllerId);
        Assert.Contains("SECRET", game.State.BattlefieldStates["BF"].StandbyObjectIds);
        await game.Act("P1", new PayCostCommand(choice.Request.Id, "RULE_REPLACEMENT", ["DECLINE"]));
        Assert.Empty(game.State.StackItems);
        Assert.Null(game.State.PendingRuleChoice);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "UNIT_MOVED_TO_BATTLEFIELD");
        Assert.True(Sequence(game, "MOVEMENT_COST_DECLINED") < LostWithStandby(game, "P1"));
        await game.Replay();
    }

    [Fact]
    public async Task MalzaharDestroysLastGuardAndCannotHideThere()
    {
        var state = Place(Board(), "ALLY", "P1", "BATTLEFIELD", "BF");
        var game = new Driver(Put(state, "MALZ", P4ActivatedAbilityCatalog.MalzaharCardNo, "P1", "BASE"));
        await game.Act("P1", new ActivateAbilityCommand("MALZ", P4ActivatedAbilityCatalog.MalzaharResourceAbilityId, ["ALLY"]));
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Graveyard);
        Assert.Empty(game.State.StackItems);
        Assert.Null(game.State.BattlefieldStates["BF"].ControllerId);
        Assert.True(Sequence(game, "UNIT_DESTROYED") < Sequence(game, "BATTLEFIELD_CONTROL_LOST"));
        var hash = MatchStateHasher.Hash(game.State);
        var denied = await game.TryAct("P1", Hide());
        Assert.False(denied.Accepted);
        Assert.Empty(denied.Events);
        Assert.Equal(hash, MatchStateHasher.Hash(denied.State));
        Assert.Equal(hash, MatchStateHasher.Hash(game.State));
        await game.Replay();
    }
}
