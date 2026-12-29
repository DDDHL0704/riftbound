using System.Text.Json;
using System.Text.Json.Nodes;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class DuelContestSnapshotTests
{
    [Fact]
    public async Task TheDuelKeepsTheFieldContestedAfterTheLastAttackerLeaves()
    {
        var state = Put(DuelBecomesBattleTests.Position(), "GUARD", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(Put(state, "BLINK", "OGS·011/024", "P1", "HAND"));
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
        await game.Act("P1", new PlayCardCommand("BLINK", "OGS·011/024", ["ALLY"]));
        await DuelBecomesBattleTests.Settle(game);
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Base);
        Assert.Equal("OTHER", game.State.SpellDuelState.BattlefieldObjectId);
        AssertStatus(true);
        await DuelBecomesBattleTests.PassTheFocus(game);
        AssertStatus(false);

        void AssertStatus(bool contested)
        {
            foreach (var viewer in game.State.Seats.Keys)
            {
                var field = game.SnapshotFor(viewer).Table!.Battlefields.Single(f => f.BattlefieldObjectId == "OTHER");
                Assert.Equal(contested, field.Contested);
                Assert.Equal(contested ? "CONTESTED" : "CONTROLLED", field.Status);
            }
        }
    }

    [Fact]
    public async Task AnEmptySnapshotCannotHideTheBattleBetweenTwoPresentUnits()
    {
        var game = new Driver(Put(DuelBecomesBattleTests.Position(), "GUARD", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER"));
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
        var state = game.State;
        Assert.Equal("OTHER", state.SpellDuelState.BattlefieldObjectId);
        Assert.Equal(2, state.BattlefieldStates["OTHER"].OccupantControllerIds.Count);
        var sequence = game.Events().Last().Sequence;
        var views = state.Seats.Keys.ToDictionary(p => p, p => new RecoveredPlayerView(p, state.Tick, sequence,
            game.SnapshotFor(p), state.Tick, sequence, game.PromptFor(p)));
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var snapshot = JsonSerializer.SerializeToNode(views["P1"].Snapshot, json)!;
        var field = snapshot["lanes"]!["battlefields"]!.AsArray().Single(f => (string?)f!["battlefieldObjectId"] == "OTHER")!;
        field["occupantObjectIds"] = new JsonArray();
        field["occupantControllerIds"] = new JsonArray();
        var tasks = snapshot["timing"]!["battlefieldTasks"]!.AsArray();
        tasks.Remove(tasks.Single(item => (string?)item!["kind"] == "START_BATTLE"));
        var duel = tasks.Single(item => (string?)item!["kind"] == "START_SPELL_DUEL")!;
        duel["participantObjectIds"] = new JsonArray();
        duel["participantControllerIds"] = new JsonArray();
        views["P1"] = views["P1"] with { Snapshot = snapshot.Deserialize<SnapshotDto>(json)! };
        var errors = MatchRecoveryValidator.Validate(state.RoomId, sequence, game.Commands(), game.Events(), views, state, state.Tick);
        Assert.Contains(errors, error => error.Contains("kind START_BATTLE is required", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FocusStillPermitsSwiftResourceAfterTheOnlyAttackerFlashesHome(bool defended)
    {
        var state = DuelBecomesBattleTests.Position();
        if (defended) state = Put(state, "GUARD", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "MALZ", "OGN·113/298", "P1", "BASE");
        var game = new Driver(Put(state, "BLINK", "OGS·011/024", "P1", "HAND"));
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
        await game.Act("P1", new PlayCardCommand("BLINK", "OGS·011/024", ["ALLY"]));
        await DuelBecomesBattleTests.Settle(game);
        Assert.Equal("P2", game.State.FocusPlayerId);
        await game.Act("P2", new PassFocusCommand());
        Assert.Equal("P1", game.State.FocusPlayerId);
        Assert.True(game.State.BattlefieldStates["OTHER"].Contested);
        if (!defended)
        {
            Assert.Empty(game.State.BattlefieldStates["OTHER"].OccupantControllerIds);
            Assert.DoesNotContain(game.State.PendingTaskQueue.Tasks, t => t.Kind == "START_BATTLE");
        }
        var action = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Enabled && c.Action == CommandTypes.ActivateAbility);
        var sources = Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(action.Metadata!["sourceRequirements"]);
        var row = Assert.Single(sources, r => Equals(r["sourceObjectId"], "MALZ"));
        var targets = Assert.IsAssignableFrom<IReadOnlyDictionary<string, IReadOnlyList<ActionPromptChoiceDto>>>(row["targetChoicesByIndex"]);
        Assert.Contains(targets.Values.SelectMany(t => t), t => t.Id == "ALLY");
        var power = game.State.RunePools["P1"].TotalPower;
        await game.Act("P1", new ActivateAbilityCommand("MALZ", P4ActivatedAbilityCatalog.MalzaharResourceAbilityId, ["ALLY"]));
        Assert.Equal(power + 2, game.State.RunePools["P1"].TotalPower);
        Assert.Contains("ALLY", game.State.PlayerZones["P1"].Graveyard);
        Assert.True(game.State.BattlefieldStates["OTHER"].Contested);
        // 获得资源不传递焦点，对手在发动前已经让过。
        Assert.Equal("P1", game.State.FocusPlayerId);
        Assert.Equal("P2", Assert.Single(game.State.PassedFocusPlayerIds));
        await game.Act("P1", new PassFocusCommand());
        Assert.Null(game.State.FocusPlayerId);
        Assert.False(game.State.BattlefieldStates["OTHER"].Contested);
    }
}
