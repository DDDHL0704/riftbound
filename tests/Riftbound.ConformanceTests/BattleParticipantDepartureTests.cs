using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.StandbyDefendObserverTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class BattleParticipantDepartureTests
{
    private const string PrecisionBomb = "RAD·096/167";
    private const string Reconsider = "OGN·104/298";
    private const string CleanupRecall = "BATTLE_CLEANUP_ATTACKER_RECALL";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DefenderMovedToAnotherBattlefieldLeavesTheFirstBattle(bool fightAtDestination)
    {
        var initial = Position();
        if (fightAtDestination)
            initial = RadGearTestPosition.Put(initial, "OTHER-DEFENDER", "OGN·010/298", "P1", "BATTLEFIELD", "BF");
        initial = RadGearTestPosition.Put(initial, "SPELL", PrecisionBomb, "P2", "HAND");
        var run = await Open(initial);

        await run.Act("P1", new PassFocusCommand());
        await run.Act("P2", new PlayCardCommand("SPELL", PrecisionBomb, ["DEFENDER", "BF"], Destination: "BATTLEFIELD:BF"));
        await run.Top();
        Assert.Equal("OTHER", run.State.SpellDuelState.BattlefieldObjectId);
        Assert.Equal(["ATTACKER"], run.State.BattleState.AttackerObjectIds);
        Assert.Empty(run.State.BattleState.DefenderObjectIds);
        Assert.Equal("BF", run.State.ObjectLocations["DEFENDER"].BattlefieldObjectId);
        Assert.False(run.State.CardObjects["DEFENDER"].IsDefending);
        var bomb = Assert.Single(run.State.PlayerZones["P2"].Battlefields,
            id => run.State.CardObjects[id].Tags.Contains(CardEquipmentKeywordNames.Deploy));
        Assert.Equal("BF", run.State.ObjectLocations[bomb].BattlefieldObjectId);

        await SacredProtectorTests.FinishCombat(run);
        AssertVictory(run, "OTHER", "P1", ["ATTACKER"], []);
        Assert.Equal("OTHER", run.State.ObjectLocations["ATTACKER"].BattlefieldObjectId);
        Assert.Equal("P1", run.State.CardObjects["OTHER"].ControllerId);
        Assert.Equal(1, run.State.PlayerScores["P1"]);
        Assert.DoesNotContain(run.Events(), e => e.Event.Kind == "DAMAGE_APPLIED"
            && Equals(e.Event.Payload.GetValueOrDefault("battlefieldId"), "OTHER"));

        Assert.Equal("BF", run.State.SpellDuelState.BattlefieldObjectId);
        if (fightAtDestination)
        {
            Assert.Equal(["DEFENDER"], run.State.BattleState.AttackerObjectIds);
            Assert.Equal(["OTHER-DEFENDER"], run.State.BattleState.DefenderObjectIds);
            await SacredProtectorTests.FinishCombat(run);
            AssertVictory(run, "BF", "P2", ["DEFENDER"], []);
        }
        else
        {
            await run.Act(run.State.FocusPlayerId!, new PassFocusCommand());
            await run.Act(run.State.FocusPlayerId!, new PassFocusCommand());
        }

        Assert.Equal("P2", run.State.CardObjects["BF"].ControllerId);
        Assert.Equal(1, run.State.PlayerScores["P2"]);
        Assert.Equal(["OTHER", "BF"], run.Events().Where(e => e.Event.Kind == "BATTLEFIELD_CONQUERED")
            .Select(e => Assert.IsType<string>(e.Event.Payload["battlefieldId"])).ToArray());
        Assert.DoesNotContain(run.Events(), e => e.Event.Kind is "UNIT_RECALLED_TO_BASE" or "BATTLE_NO_RESULT");
        await SacredProtectorTests.Replay(initial, run);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AttackerLeavingDuringTheDuelLetsTheDefenderKeepControl(bool returnToHand)
    {
        var spell = returnToHand ? Reconsider : PrecisionBomb;
        var initial = RadGearTestPosition.Put(Position(), "SPELL", spell, "P1", "HAND");
        var run = await Open(initial);

        await run.Act("P1", returnToHand
            ? new PlayCardCommand("SPELL", spell, ["ATTACKER"])
            : new PlayCardCommand("SPELL", spell, ["ATTACKER", "BF"], Destination: "BATTLEFIELD:BF"));
        await run.Top();
        Assert.Empty(run.State.BattleState.AttackerObjectIds);
        Assert.Equal(["DEFENDER"], run.State.BattleState.DefenderObjectIds);

        await SacredProtectorTests.FinishCombat(run);
        AssertVictory(run, "OTHER", "P2", [], ["DEFENDER"]);
        Assert.Equal("P2", run.State.CardObjects["OTHER"].ControllerId);
        Assert.Equal("OTHER", run.State.ObjectLocations["DEFENDER"].BattlefieldObjectId);
        if (returnToHand)
            Assert.Contains("ATTACKER", run.State.PlayerZones["P1"].Hand);
        else
            Assert.Equal("BF", run.State.ObjectLocations["ATTACKER"].BattlefieldObjectId);
        Assert.DoesNotContain(run.Events(), e => e.Event.Kind is "UNIT_RECALLED_TO_BASE" or "BATTLE_NO_RESULT");
        Assert.DoesNotContain(run.Events(), e => e.Event.Kind == "BATTLEFIELD_CONQUERED"
            && Equals(e.Event.Payload.GetValueOrDefault("battlefieldId"), "OTHER"));
        await SacredProtectorTests.Replay(initial, run);
    }

    [Fact]
    public async Task CleanupStillRecallsTheAttackerWhenBothSidesSurvive()
    {
        var initial = Position();
        initial = initial with
        {
            CardObjects = initial.CardObjects.ToDictionary(pair => pair.Key,
                pair => pair.Key is "ATTACKER" or "DEFENDER" ? pair.Value with { Power = 0 } : pair.Value)
        };
        var run = await Open(initial);

        await SacredProtectorTests.FinishCombat(run);
        var history = Assert.Single(run.State.BattleResolutions);
        Assert.Equal(CleanupRecall, history.Reason);
        Assert.Null(history.WinnerPlayerId);
        Assert.Equal(["DEFENDER"], history.SurvivingDefenderObjectIds);
        Assert.Contains("ATTACKER", run.State.PlayerZones["P1"].Base);
        Assert.Equal("P2", run.State.CardObjects["OTHER"].ControllerId);
        var recall = Assert.Single(run.Events(), e => e.Event.Kind == "UNIT_RECALLED_TO_BASE");
        Assert.Equal(CleanupRecall, recall.Event.Payload["reason"]);
        await SacredProtectorTests.Replay(initial, run);
    }

    [Fact]
    public async Task ReturningAfterBattleHidesTheParticipantAndItsResolutionId()
    {
        const string attacker = "PRIVATE-UNIT-137";
        var initial = RadGearTestPosition.Put(RadGearTestPosition.Create(), attacker, "OGN·219/298", "P1", "BASE");
        initial = RadGearTestPosition.Put(initial, "VICTIM", "RAD·027/167", "P2", "BATTLEFIELD", "OTHER");
        initial = RadGearTestPosition.Put(initial, "RETURN", Reconsider, "P1", "HAND");
        var run = new Driver(initial);
        await run.Act("P1", new MoveUnitCommand(attacker, "BASE", "BATTLEFIELD:OTHER", []));
        await SacredProtectorTests.FinishCombat(run);
        var history = Assert.Single(run.State.BattleResolutions);
        Assert.Contains(attacker, history.ResolutionId);
        Assert.Contains(attacker, System.Text.Json.JsonSerializer.Serialize(run.Session.SnapshotFor("P2").Timing));
        await run.Act("P1", new PlayCardCommand("RETURN", Reconsider, [attacker]));
        await run.Top();
        Assert.Contains(attacker, run.State.PlayerZones["P1"].Hand);
        Assert.Contains(history.ResolutionId, System.Text.Json.JsonSerializer.Serialize(run.Session.SnapshotFor("P1").Timing));
        foreach (var view in new[] { run.Session.SnapshotFor("P2"), ResolutionResult.BuildSpectatorSnapshot(run.State) })
        {
            var row = System.Text.Json.JsonSerializer.SerializeToElement(view.Timing["battleResolutions"])[0];
            Assert.Equal($"battle-result:{history.Tick}:CLOSED:OTHER:HIDDEN", row.GetProperty("resolutionId").GetString());
            Assert.Equal(history.Kind, row.GetProperty("kind").GetString());
            Assert.Equal(history.RelatedEventKinds, row.GetProperty("relatedEventKinds").EnumerateArray().Select(kind => kind.GetString()!));
            Assert.Equal("HIDDEN", row.GetProperty("attackerObjectIds")[0].GetString());
            Assert.Equal("HIDDEN", row.GetProperty("survivingAttackerObjectIds")[0].GetString());
            Assert.Contains("VICTIM", row.GetRawText());
            Assert.DoesNotContain(attacker, System.Text.Json.JsonSerializer.Serialize(view));
        }
        var saved = Assert.Single(Assert.IsType<Dictionary<string, object?>[]>(
            ResolutionResult.BuildSnapshots(run.State)["P2"].Timing["battleResolutions"]));
        Assert.Contains(Validate([]), e => e.Contains("battle resolution count", StringComparison.Ordinal));
        var stale = new Dictionary<string, object?>(saved)
        {
            ["resolutionId"] = history.ResolutionId,
            ["attackerObjectIds"] = new[] { "ALLY" },
            ["survivingAttackerObjectIds"] = new[] { "ALLY" }
        };
        var errors = Validate([stale]);
        Assert.Contains(errors, e => e.Contains("resolution id differs", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("attackerObjectIds differs", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("survivingAttackerObjectIds differs", StringComparison.Ordinal));
        await SacredProtectorTests.Replay(initial, run);

        IReadOnlyList<string> Validate(object[] battles)
        {
            var state = run.State;
            var sequence = run.Events()[^1].Sequence;
            var views = state.Seats.Keys.ToDictionary(id => id, id => new RecoveredPlayerView(id, state.Tick,
                sequence, run.Session.SnapshotFor(id), state.Tick, sequence, run.Session.PromptFor(id)));
            var snapshot = views["P2"].Snapshot;
            var timing = new Dictionary<string, object?>(snapshot.Timing) { ["battleResolutions"] = battles };
            views["P2"] = views["P2"] with { Snapshot = snapshot with { Timing = timing } };
            return MatchRecoveryValidator.Validate(state.RoomId, sequence, run.Commands(), run.Events(), views, state, state.Tick,
                MatchReplayRedactor.BuildSpectatorFrame(state.RoomId, state.Tick, sequence, [], state));
        }
    }

    private static MatchState Position()
    {
        var state = RadGearTestPosition.Create();
        state = RadGearTestPosition.Put(state, "ATTACKER", "RAD·075/167", "P1", "BASE");
        return RadGearTestPosition.Put(state, "DEFENDER", "RAD·027/167", "P2", "BATTLEFIELD", "OTHER");
    }

    private static async Task<Driver> Open(MatchState initial)
    {
        var run = new Driver(initial);
        await run.Act("P1", new MoveUnitCommand("ATTACKER", "BASE", "BATTLEFIELD:OTHER", []));
        Assert.Equal("OTHER", run.State.SpellDuelState.BattlefieldObjectId);
        Assert.Equal(["ATTACKER"], run.State.BattleState.AttackerObjectIds);
        Assert.Equal(["DEFENDER"], run.State.BattleState.DefenderObjectIds);
        return run;
    }

    private static void AssertVictory(Driver run, string battlefield, string winner, string[] attackers, string[] defenders)
    {
        var result = Assert.Single(run.State.BattleResolutions, r => r.BattlefieldId == battlefield);
        Assert.Equal("CLOSED", result.Kind);
        Assert.Equal(winner, result.WinnerPlayerId);
        Assert.Equal(attackers, result.SurvivingAttackerObjectIds);
        Assert.Equal(defenders, result.SurvivingDefenderObjectIds);
    }
}
