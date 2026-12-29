using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using System.Text.Json;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class CombatDamageSnapshotTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 6)]
    [InlineData(2, 0)]
    public async Task DamageShownToBothSeatsAndSpectatorsUsesTheBattlePool(int companions, int expected)
    {
        var game = new Driver(SacredProtectorTests.DefenderPosition(companions));
        Assert.False(Objects(game.SnapshotFor("P1").Players, "P1").GetProperty("HOST").TryGetProperty("combatDamage", out _));
        await game.Act("P2", new MoveUnitCommand("ENEMY", "BASE", "BATTLEFIELD:F", []));
        Assert.True(game.State.BattleState.IsActive);
        Assert.Equal(6, SacredProtectorTests.DisplayPower(game.State, "HOST"));
        foreach (var viewer in game.State.Seats.Keys) Check(game.SnapshotFor(viewer).Players);
        Check(ResolutionResult.BuildViewingFrame(game.State, [], 1, game.State.Tick).Snapshot!.Players);

        void Check(IReadOnlyDictionary<string, object?> players)
        {
            var host = Objects(players, "P1").GetProperty("HOST");
            Assert.Equal(expected, host.GetProperty("combatDamage").GetInt32());
            var attacker = Objects(players, "P2").GetProperty("ENEMY");
            Assert.Equal(attacker.GetProperty("effectivePower").GetInt32(), attacker.GetProperty("combatDamage").GetInt32());
        }
    }

    private static JsonElement Objects(IReadOnlyDictionary<string, object?> players, string player)
        => JsonSerializer.SerializeToElement(players[player], new JsonSerializerOptions(JsonSerializerDefaults.Web))
            .GetProperty("objects");
}
