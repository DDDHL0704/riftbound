using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class ExtraTurnQueueTests
{
    [Fact]
    public async Task TwoResolvedSpellsInsertTwoTurnsBeforeNormalPlayResumes()
    {
        const string spell = "OGN·122/298";
        var state = Put(Put(Create(), "ONE", spell, "P1", "HAND"), "TWO", spell, "P1", "HAND");
        var game = new Driver(state);
        foreach (var id in new[] { "ONE", "TWO" })
        {
            await game.Act("P1", new PlayCardCommand(id, spell, []));
            await game.Top();
            Assert.Contains(id, game.State.PlayerZones["P1"].Banished);
        }
        foreach (var next in new[] { "P1", "P1", "P2" })
        {
            await game.Act("P1", new EndTurnCommand());
            Assert.Equal(next, game.State.TurnPlayerId);
        }
        await game.Replay();
    }

    [Fact]
    public async Task OtherPlayersExtraTurnDoesNotReplaceTheirRegularTurn()
    {
        var game = new Driver(Create() with { ExtraTurnPlayerId = "P2" });
        foreach (var next in new[] { "P2", "P2", "P1" })
        {
            await game.Act(game.State.TurnPlayerId, new EndTurnCommand());
            Assert.Equal(next, game.State.TurnPlayerId);
        }
        await game.Replay();
    }

    [Fact]
    public async Task LegacySingleTurnUsesTheOldWireShapeAndIsConsumedOnce()
    {
        var legacy = Create() with { ExtraTurnPlayerId = "P1" };
        Assert.DoesNotContain("ExtraTurnTail", System.Text.Json.JsonSerializer.Serialize(legacy));
        var game = new Driver(legacy);
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal("P1", game.State.TurnPlayerId);
        Assert.Null(game.State.ExtraTurnPlayerId);
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal("P2", game.State.TurnPlayerId);
        await game.Replay();
    }
}
