using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class ZeroCombatDamageTests
{
    private const string Guard = "VEN·129", Crab = "UNL-053/219", Soldier = "OGN·219/298";

    [Theory]
    [InlineData(Guard, 3, null)]
    [InlineData("RAD·042/167", 2, null)]
    [InlineData(Soldier, 2, "OGN·050/298")]
    [InlineData(Crab, 2, null)]
    [InlineData(Crab, 2, "UNL-182/219")]
    public async Task NeitherSideCanDealDamage(string unit, int defenders, string? spell)
    {
        var state = Table(unit, defenders);
        string[] targets = spell switch { "OGN·050/298" => ["A", "D0", "D1"], "UNL-182/219" => ["D0"], _ => [] };
        foreach (var target in targets) state = Put(state, "S-" + target, spell!, "P1", "HAND");
        var game = new Driver(state);
        foreach (var target in targets)
        {
            await game.Act("P1", new PlayCardCommand("S-" + target, spell!, [target],
                Mode: spell == "UNL-182/219" ? "BATTLEFIELD_UNIT_POWER_MINUS_4" : ""));
            await game.Top();
        }
        await Declare(game);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind is "BATTLE_DAMAGE_ASSIGNMENT_OPENED" or "DAMAGE_APPLIED");
        Assert.Contains("A", game.State.PlayerZones["P1"].Base);
        await ContinueAfterBattle(game);
    }

    [Fact]
    public async Task DefendersAloneAssignAndAreNamedByTheEvent()
    {
        var game = new Driver(Table(Guard, 2));
        await Declare(game);
        var opened = Assert.Single(game.Events(), e => e.Event.Kind == "BATTLE_DAMAGE_ASSIGNMENT_OPENED");
        Assert.Equal("P2", opened.Event.Payload["assigningPlayerId"]);
        AssertAssigningPlayer(game, "P2");
        await Assign(game, "P2");
        await ContinueAfterBattle(game);
    }

    [Theory]
    [InlineData(Guard)]
    [InlineData(Soldier)]
    public async Task OnlyCombatDamageCanBeSubmittedWithoutPromptMetadataDuringAssignment(string unit)
    {
        var state = Table(unit, 2);
        foreach (var player in new[] { "P1", "P2" })
        {
            state = Put(state, player + "-HAND", Soldier, player, "HAND");
            state = Put(state, player + "-RUNE", "UNL-R04", player, "BASE");
            state = Put(state, player + "-SIGIL", "OGN·040/298", player, "BASE");
        }
        var game = new Driver(state);
        await Declare(game);
        foreach (var assigning in unit == Guard ? new[] { "P2" } : ["P1", "P2"])
        {
            AssertAssigningPlayer(game, assigning);
            foreach (var player in new[] { "P1", "P2" })
            {
                GameCommand[] commands = [
                    new MoveUnitCommand(player == "P1" ? "ALLY" : "ENEMY", "BASE", "BATTLEFIELD:OTHER", []),
                    new PlayCardCommand(player + "-HAND", Soldier, [], Destination: "BASE"),
                    new ActivateAbilityCommand(player + "-SIGIL", P4ActivatedAbilityCatalog.OgnRageSigilResourceAbilityId, []),
                    new TapRuneCommand(player + "-RUNE"),
                    new EndTurnCommand()
                ];
                foreach (var command in commands)
                {
                    var raw = JsonSerializer.SerializeToElement(command, command.GetType(), JsonSerializerOptions.Web);
                    await game.ActRetained(new(player, assigning + "-" + command.CmdType, raw), false);
                    Assert.Equal(ErrorCodes.PhaseNotAllowed, game.LastRetainedResult!.ErrorCode);
                }
            }
            // A third defender would stop both copies of VEN·129 from dealing damage, reducing the damage from 12 to 4.
            if (unit == Guard)
                Assert.Equal(12, CombatTestDriver.Assignments(game.PromptFor(assigning)).Sum(a => a.Damage));
            await Assign(game, assigning);
        }
        await ContinueAfterBattle(game);
    }

    [Theory]
    [InlineData("P1")]
    [InlineData("P2")]
    public async Task BothKhazixSkillsResolveBeforeTheDuelHandsOffToDamage(string controller)
    {
        const string khazix = "UNL-143/219";
        var attacking = controller == "P1";
        var state = attacking
            ? Put(Put(Table(Soldier, 1), "A", khazix, "P1", "BASE"), "A2", khazix, "P1", "BASE")
            : Put(Table(khazix, 2), "A", Soldier, "P1", "BASE");
        var game = new Driver(state);
        await game.Act("P1", new MoveUnitCommand("A", "BASE", "BATTLEFIELD:OTHER", [], attacking ? ["A", "A2"] : []));
        Assert.Equal(2, game.State.TriggerQueue.Count);
        Assert.Contains(CommandTypes.OrderTriggers, game.PromptFor(controller).EnabledActions());
        Assert.False(ResolutionResult.HasOpenBattleDamageAssignmentWindow(game.State));
        await game.ColdCheckpoint();
        await game.Act(controller, new OrderTriggersCommand(OrderedTriggerIds: CoreRuleEngine.TriggerResolutionOrderIds(game.State)));
        await game.Top();
        await game.Top();
        Assert.Equal(4, game.State.PlayerExperience[controller]);
        await DuelBecomesBattleTests.PassTheFocus(game);
        Assert.False(ResolutionResult.HasOpenBattleDamageAssignmentWindow(game.State));
        var battle = game.State.BattleState;
        await game.Act("P1", new DeclareBattleCommand("OTHER", battle.AttackerObjectIds, battle.DefenderObjectIds, ["COMBAT_ASSIGNMENT"]));
        Assert.True(ResolutionResult.HasOpenBattleDamageAssignmentWindow(game.State));
        await Assign(game, "P1");
        await Assign(game, "P2");
        await ContinueAfterBattle(game);
    }

    [Fact]
    public async Task NoPowerChangingResponseBetweenAssignments()
    {
        var game = new Driver(Put(Table(Soldier, 2), "SPELL", "UNL-063/219", "P2", "HAND"));
        await Declare(game);
        AssertAssigningPlayer(game, "P1");
        await Assign(game, "P1");
        AssertAssigningPlayer(game, "P2");
        Assert.DoesNotContain(CommandTypes.PlayCard, game.PromptFor("P2").EnabledActions());
        await Reject(game.State, "P2", new PlayCardCommand("SPELL", "UNL-063/219", ["A"]));
        await Assign(game, "P2");
        await ContinueAfterBattle(game);
    }

    private static MatchState Table(string unit, int defenders)
    {
        var state = Put(Create(), "A", unit, "P1", "BASE");
        for (var i = 0; i < defenders; i++) state = Put(state, "D" + i, unit, "P2", "BATTLEFIELD", "OTHER");
        return state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["OTHER"] = state.CardObjects["OTHER"] with { ControllerId = "P2" } } };
    }

    private static async Task Declare(Driver game)
    {
        await game.Act("P1", new MoveUnitCommand("A", "BASE", "BATTLEFIELD:OTHER", []));
        for (var i = 0; i < 2 && game.State.FocusPlayerId is { } player; i++)
            await game.Act(player, new PassFocusCommand());
        var battle = game.State.BattleState;
        await game.Act("P1", new DeclareBattleCommand("OTHER", battle.AttackerObjectIds, battle.DefenderObjectIds, ["COMBAT_ASSIGNMENT"]));
    }

    private static void AssertAssigningPlayer(Driver game, string player)
    {
        Assert.Equal(player, Assert.Single(game.State.Seats.Keys, p => game.PromptFor(p).Actionable));
        foreach (var view in new[] { game.SnapshotFor("P1"), game.SnapshotFor("P2"), ResolutionResult.BuildSpectatorSnapshot(game.State) })
        {
            Assert.Equal(player, view.ActivePlayerId);
            var window = Assert.IsType<Dictionary<string, object?>>(view.Timing["turnWindow"]);
            Assert.Equal(player, window["actingPlayerId"]);
            var tasks = Assert.IsAssignableFrom<IReadOnlyList<Dictionary<string, object?>>>(view.Timing["battlefieldTasks"]);
            var battle = Assert.Single(tasks, task => Equals("START_BATTLE", task["kind"]) && Equals("OTHER", task["battlefieldObjectId"]));
            Assert.Equal(player, battle["actingPlayerId"]);
        }
    }

    private static Task Assign(Driver game, string player)
    {
        var prompt = game.PromptFor(player);
        Assert.Contains(CommandTypes.AssignCombatDamage, prompt.EnabledActions());
        return game.Act(player, new AssignCombatDamageCommand(game.State.BattleState.BattleId!, "OTHER", CombatTestDriver.Assignments(prompt)));
    }

    private static async Task ContinueAfterBattle(Driver game)
    {
        Assert.Single(game.Events(), e => e.Event.Kind == "BATTLE_CLOSED");
        await game.ColdCheckpoint();
        // The practice policy needs an enabled candidate, not just an actionable prompt.
        var prompt = Assert.Single(game.State.Seats.Keys.Select(game.PromptFor), p => p.Actionable);
        Assert.Contains(prompt.Candidates!, c => c.Enabled && c.Action == CommandTypes.EndTurn);
        await game.Act(prompt.PlayerId, new EndTurnCommand());
        await game.Replay();
    }
}
