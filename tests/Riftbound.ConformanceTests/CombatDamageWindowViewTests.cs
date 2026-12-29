using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

/// <summary>
/// A damage window works its numbers out once and shows them to both players and to spectators. They must be the numbers
/// each question gets when it is asked alone, on a table just read from a save.
/// </summary>
public sealed class CombatDamageWindowViewTests
{
    private const string Captain = "OGN·015/298", Garen = "OGS·013/024", Poro = "OGN·210/298", Dragonhorn = "VEN·118",
        BackRow = "UNL-090/219", Disciple = "VEN·117", Spider = "VEN·097", BulwarkTemple = "VEN·159", PlainField = "OGN·296/298";

    // 法荣队长 and 盖伦 raise the units beside them; 均衡寺院 raises 壁垒 units; 慎的弟子 and 小蜘蛛 count the friends beside them.
    [Theory]
    [InlineData(BulwarkTemple, new[] { Dragonhorn, BackRow }, 17, 11)]
    [InlineData(BulwarkTemple, new[] { Disciple, Dragonhorn }, 17, 11)]
    [InlineData(PlainField, new[] { Spider, Spider, BackRow }, 17, 8)]
    public async Task EveryoneReadsTheSameDamageAsWhenEachNumberIsWorkedOutAlone(string field, string[] defenders, int attack, int defense)
    {
        var game = new Driver(Table(field, [Captain, Garen, Poro], defenders));
        var attackers = new[] { "A0", "A1", "A2" };
        await game.Act("P1", new MoveUnitCommand("A0", "BASE", "BATTLEFIELD:BF", [], attackers));
        for (var step = 0; step < 4 && game.State.FocusPlayerId is { } player; step++) await game.Act(player, new PassFocusCommand());
        var battle = game.State.BattleState;
        await game.Act("P1", new DeclareBattleCommand("BF", battle.AttackerObjectIds, battle.DefenderObjectIds, ["COMBAT_ASSIGNMENT"]));

        var totals = new Dictionary<string, int>();
        while (ResolutionResult.HasOpenBattleDamageAssignmentWindow(game.State))
        {
            var assigning = ResolutionResult.BattleDamageAssigningPlayerId(game.State)!;
            await game.ColdCheckpoint();
            var view = CompareEveryView(game.State, assigning);
            totals[assigning] = view.GetProperty("totalAssignableDamage").GetInt32();
            if (assigning == "P1" && defenders.Contains(BackRow))
                await RadGearTestPosition.Reject(game.State, "P1", new AssignCombatDamageCommand(battle.BattleId!, "BF",
                    view.GetProperty("assignableDamagePool").EnumerateObject()
                        .Select(source => new CombatDamageAssignmentDto(source.Name, "D" + Array.IndexOf(defenders, BackRow), source.Value.GetInt32())).ToArray()));
            await game.Act(assigning, new AssignCombatDamageCommand(battle.BattleId!, "BF", CombatTestDriver.Assignments(game.PromptFor(assigning))));
        }
        Assert.Equal((attack, defense), (totals["P1"], totals["P2"]));
        Assert.Equal(attack, Dealt("ATTACKER"));
        Assert.Equal(defense, Dealt("DEFENDER"));
        await game.Replay();

        int Dealt(string role) => game.Events().Where(entry => entry.Event.Kind == "DAMAGE_APPLIED" && Equals(entry.Event.Payload.GetValueOrDefault("combatRole"), role))
            .Sum(entry => Convert.ToInt32(entry.Event.Payload["damage"]));
    }

    private static JsonElement CompareEveryView(MatchState state, string assigning)
    {
        var alone = JsonSerializer.Deserialize<MatchState>(JsonSerializer.Serialize(state, Web), Web)!;
        var battle = alone.BattleState;
        using (new ActionPromptBuilder.PromptBuildCacheScope(state))
        {
            var window = state.BattleState;
            Assert.Same(ResolutionResult.BattleDamagePoolFor(state, window),
                CoreRuleEngine.BuildCombatDamagePool(state, window));
        }
        var expected = new Dictionary<string, object?>
        {
            ["damagePool"] = ResolutionResult.BattleParticipantObjectIds(battle).ToDictionary(id => id,
                id => Math.Max(0, CoreRuleEngine.ResolveAssignmentBattleCombatPower(alone, battle, id, out _, out _)),
                StringComparer.Ordinal),
            ["lethalDamageThreshold"] = ResolutionResult.BattleLethalDamageThresholdFor(alone, battle),
            ["allLegalTargets"] = ResolutionResult.BattleDamageLegalTargetsFor(alone, battle),
            ["suggestedDamageByTarget"] = CoreRuleEngine.SuggestCombatDamageByTarget(alone, battle,
                ResolutionResult.BattleDamageRequiredSourceIdsForPlayer(alone, battle, assigning))
        };
        var prompts = ResolutionResult.BuildPrompts(state);
        foreach (var (player, prompt) in prompts)
        {
            var metadata = JsonSerializer.SerializeToElement(prompt.View!.Metadata, Web);
            foreach (var (key, value) in expected) Assert.Equal(JsonSerializer.Serialize(value, Web), metadata.GetProperty(key).GetRawText());
            Assert.Equal(player == assigning ? "PENDING_ASSIGNMENT" : "WAITING_FOR_ASSIGNMENT", metadata.GetProperty("battleState").GetString());
        }
        foreach (var snapshot in ResolutionResult.BuildSnapshots(state).Values.Append(ResolutionResult.BuildSpectatorSnapshot(state)))
        {
            var shown = JsonSerializer.Serialize(snapshot, Web);
            foreach (var key in new[] { "damagePool", "lethalDamageThreshold" })
                Assert.Contains($"\"{key}\":{JsonSerializer.Serialize(expected[key], Web)}", shown);
        }
        return JsonSerializer.SerializeToElement(prompts[assigning].View!.Metadata, Web);
    }

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static MatchState Table(string field, string[] attackers, string[] defenders)
    {
        var state = RadGearTestPosition.Create(field);
        for (var i = 0; i < attackers.Length; i++) state = RadGearTestPosition.Put(state, "A" + i, attackers[i], "P1", "BASE");
        for (var i = 0; i < defenders.Length; i++) state = RadGearTestPosition.Put(state, "D" + i, defenders[i], "P2", "BATTLEFIELD", "BF");
        return state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["BF"] = state.CardObjects["BF"] with { ControllerId = "P2" },
            // The 强攻 printed on 莽莽魄罗 is given when it is played.
            ["A2"] = state.CardObjects["A2"] with { Tags = [.. state.CardObjects["A2"].Tags, CardCombatKeywordNames.Assault] } } };
    }
}
