using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed partial class NamiHeldNextUnitTests
{
    [Fact]
    public async Task AReturnedNamiKeepsHerPublicDelayedSkillWhileBothGrantsWaitForOrdering()
    {
        var initial = RadGearTestPosition.Put(Position(), "OTHER", Nami, "P1", "BATTLEFIELD", "F");
        initial = RadGearTestPosition.Put(initial, "RETURN", "OGN·104/298", "P1", "HAND");
        var game = new Driver(initial);
        await game.Act("P2", new EndTurnCommand());
        await OrderBoth();
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["HOST"],
            OptionalCosts: ["TAP_RUNE:FUNDS-0"]));
        await game.Top();
        Assert.Contains("HOST", game.State.PlayerZones["P1"].Hand);
        await game.Act("P1", new PlayCardCommand("FIRST", Unit, [],
            OptionalCosts: ["TAP_RUNE:FUNDS-1", "TAP_RUNE:FUNDS-2"]));
        var returned = Assert.Single(game.State.TriggerQueue, item => item.SourceObjectId == "HOST");
        foreach (var view in new[] { game.SnapshotFor("P2"), ResolutionResult.BuildSpectatorSnapshot(game.State) })
        {
            var queue = JsonSerializer.SerializeToElement(view.Timing).GetProperty("triggerQueue");
            var skill = Assert.Single(queue.EnumerateArray(), item => item.GetProperty("triggerId").GetString() == returned.TriggerId);
            Assert.Equal("HIDDEN", skill.GetProperty("sourceObjectId").GetString());
            Assert.Equal("HIDDEN", skill.GetProperty("sourceVisibility").GetString());
            Assert.Equal(CoreRuleEngine.TurnUnitPlayBoonEffect, skill.GetProperty("effectKind").GetString());
        }
        var frame = game.Frame();
        var spectator = frame.SpectatorReplayFrame!;
        foreach (var view in new[] { frame.PlayerViews["P2"].Snapshot, spectator.SpectatorSnapshot })
        {
            var timing = Assert.IsType<Dictionary<string, object?>>(view.Timing);
            var rows = Assert.IsAssignableFrom<IEnumerable<object?>>(timing["triggerQueue"]);
            var row = rows.Cast<Dictionary<string, object?>>().Single(item => Equals(item["triggerId"], returned.TriggerId));
            Assert.Empty(Validate());
            row["sourceObjectId"] = "OTHER";
            row["sourceVisibility"] = "VISIBLE";
            Assert.NotEmpty(Validate());
            row["sourceObjectId"] = row["sourceVisibility"] = "HIDDEN";
            row["turnUnitPlayDraw"] = returned.TurnUnitPlayBoon;
            Assert.NotEmpty(Validate());
            row.Remove("turnUnitPlayDraw");
            row["extraSourceObjectId"] = "HOST";
            Assert.NotEmpty(Validate());
            row.Remove("extraSourceObjectId");
            Assert.Empty(Validate());
        }

        IReadOnlyList<string> Validate() => MatchRecoveryValidator.Validate(frame.RoomId, frame.LastEventSequence,
            frame.Commands, frame.Events, frame.PlayerViews, frame.AuthoritativeState!, frame.CurrentTick,
            spectator, initial.Tick, frame.IsDevelopmentResume ? initial.Seats : null);

        await game.ColdCheckpoint();
        await OrderBoth();
        Assert.False(game.State.CardObjects["FIRST"].IsExhausted);
        Assert.Equal(1, BoonRules.Count(game.State.CardObjects["FIRST"]));
        await game.ColdCheckpoint();

        async Task OrderBoth()
        {
            var ids = game.State.TriggerQueue.Select(item => item.TriggerId).ToArray();
            Assert.Equal(2, ids.Length);
            await game.Act("P1", new OrderTriggersCommand(OrderedTriggerIds: ids));
            await game.Top();
            await game.Top();
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task ARealReturnOfNamiBeforeOrAfterCreatingTheGrantKeepsTheEarnedDelayedSkill(bool beforeCreation)
    {
        var initial = RadGearTestPosition.Put(Position(), "RETURN", "OGN·104/298", "P1", "HAND");
        var game = new Driver(initial);
        await EarnHold(game);
        var capturedGeneration = game.State.CardObjects["HOST"].ObjectGeneration;
        if (!beforeCreation) await game.Top();
        // CN167: the main phase clears pools. Leave physical runes ready
        // when returning Nami during her held skill, then tap them in main.
        if (beforeCreation)
        {
            await game.TapRunes("P1", ["FUNDS-0", "FUNDS-1"]);
            await game.Act("P1", new RecycleRuneCommand("FUNDS-0"));
        }
        else await Fund(game, blue: true);
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["HOST"]));
        await game.Top();
        Assert.Contains("HOST", game.State.PlayerZones["P1"].Hand);
        Assert.True(game.State.CardObjects["HOST"].ObjectGeneration > capturedGeneration);
        if (beforeCreation)
        {
            Assert.Single(game.State.StackItems, item => item.UnitEvent?.CardNo == Nami);
            await game.Top();
            await Fund(game);
        }
        await game.ColdCheckpoint();
        await game.Act("P1", new PlayCardCommand("FIRST", Unit, []));
        Assert.True(game.State.CardObjects["FIRST"].IsExhausted);
        var skill = Assert.Single(game.State.StackItems);
        Assert.Equal(capturedGeneration, skill.TurnUnitPlayBoon!.Grant.Source.Generation);
        var opponent = ResolutionResult.BuildSnapshots(game.State)["P2"];
        Assert.DoesNotContain(skill.TurnUnitPlayBoon.Grant.Marker,
            JsonSerializer.Serialize(opponent));
        await game.ColdCheckpoint();
        await game.Top();
        Assert.False(game.State.CardObjects["FIRST"].IsExhausted);
        Assert.Equal(1, BoonRules.Count(game.State.CardObjects["FIRST"]));
        Assert.Contains("HOST", game.State.PlayerZones["P1"].Hand);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task ReturningThePlayedUnitDoesNotRefundTheGrantOrAffectItsNextIncarnation()
    {
        var initial = RadGearTestPosition.Put(Position(), "RETURN", "OGN·104/298", "P1", "HAND");
        var game = new Driver(initial);
        await EarnHold(game); await game.Top(); await Fund(game, blue: true);
        await game.Act("P1", new PlayCardCommand("FIRST", Unit, []));
        var generation = game.State.CardObjects["FIRST"].ObjectGeneration;
        Assert.NotNull(Assert.Single(game.State.StackItems).TurnUnitPlayBoon);
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["FIRST"]));
        await game.Top();
        Assert.Contains("FIRST", game.State.PlayerZones["P1"].Hand);
        Assert.True(game.State.CardObjects["FIRST"].ObjectGeneration > generation);
        await game.ColdCheckpoint();
        await game.Top();
        await game.Act("P1", new PlayCardCommand("FIRST", Unit, []));
        Assert.True(game.State.CardObjects["FIRST"].IsExhausted);
        Assert.Equal(0, BoonRules.Count(game.State.CardObjects["FIRST"]));
        Assert.Empty(game.State.StackItems);
        await game.ColdCheckpoint();
    }

    [Fact]
    public async Task AnUnusedGrantExpiresAndCannotAffectTheNextTurn()
    {
        var initial = RadGearTestPosition.Put(Position(), "RETURN", "OGN·104/298", "P1", "HAND");
        var game = new Driver(initial);
        await EarnHold(game); await game.Top(); await Fund(game, blue: true);
        await game.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["HOST"])); await game.Top();
        var created = game.Events().Count(e => e.Event.Kind == "UNIT_EVENT_TURN_PLAY_GRANT_CREATED");
        Assert.Equal(1, created);
        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new EndTurnCommand());
        Assert.Empty(game.State.StackItems);
        Assert.Equal(created, game.Events().Count(e => e.Event.Kind == "UNIT_EVENT_TURN_PLAY_GRANT_CREATED"));
        await Fund(game);
        await game.Act("P1", new PlayCardCommand("FIRST", Unit, []));
        Assert.True(game.State.CardObjects["FIRST"].IsExhausted);
        Assert.Equal(0, BoonRules.Count(game.State.CardObjects["FIRST"]));
        Assert.Empty(game.State.StackItems);
        await game.ColdCheckpoint();
    }
}
