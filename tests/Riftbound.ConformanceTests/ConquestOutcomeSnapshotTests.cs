using System.Text.Json;
using System.Text.Json.Nodes;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class ConquestOutcomeSnapshotTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("SCORE", 0, false, false, null, "SCORE_GAINED")]
    [InlineData("WIN", 7, true, false, null, "SCORE_GAINED")]
    [InlineData("SCORED", 7, false, true, null, null)]
    [InlineData("DRAW_CARD", 7, false, false, null, "BATTLEFIELD_SCORE_REPLACED_BY_DRAW")]
    [InlineData("PREVENTED", 0, false, false, "BF", "BATTLEFIELD_SCORE_PREVENTED")]
    [InlineData("PREVENTED", 0, false, false, "TIANNA", "SCORE_GAIN_PREVENTED")]
    [InlineData("DRAW_CARD", 0, false, false, "OTTERPUS", "BATTLEFIELD_SCORE_REPLACED_BY_DRAW")]
    public async Task ForecastMatchesConquestAndSurvivesColdRestoreAndReconnect(
        string expectedKind, int score, bool otherScored, bool targetScored, string? source, string? expectedEvent)
    {
        var initial = Position(score, source) with
        {
            UntilEndOfTurnEffects = otherScored ? [BattlefieldTaskMarkers.ScoreGainedThisTurn("OTHER", "P1")]
                : targetScored ? [BattlefieldTaskMarkers.ScoreGainedThisTurn("BF", "P1")] : []
        };
        var game = new StandbyDefendObserverTests.Driver(initial);
        await game.Act("P1", new MoveUnitCommand("UNIT", "BASE", "BATTLEFIELD:BF", []));
        var before = await game.Act("P1", new PassFocusCommand());
        var live = Forecast(before.Snapshots["P1"]);
        Assert.True(Field(before.Snapshots["P1"]).Contested);
        Assert.Equal(new[] { "P1", "P2" }, live.Keys);
        var prediction = live["P1"];
        Assert.Equal(expectedKind, prediction.Kind);
        if (source is null) Assert.Null(prediction.SourceObjectIds);
        else Assert.Equal(new[] { source }, prediction.SourceObjectIds);
        if (source != "BF") Assert.Equal("SCORE", live["P2"].Kind);

        AssertSameForecast(live, before.Snapshots["P2"]);
        AssertSameForecast(live, ResolutionResult.BuildSpectatorSnapshot(before.State));

        // The driver cold-restores the journal after each accepted command.
        var restored = game.Session;
        AssertSameForecast(live, restored.SnapshotFor("P1"));
        var player = restored.EnsurePlayer("P1");
        var reconnected = restored.ReconnectPlayer(player.PlayerId, player.ReconnectToken);
        AssertSameForecast(live, restored.SnapshotFor(reconnected.PlayerId));

        var result = await game.Act("P2", new PassFocusCommand());
        var scoringEvents = result.Events.Where(e => e.Kind is "SCORE_GAINED" or "BATTLEFIELD_SCORE_REPLACED_BY_DRAW"
            or "BATTLEFIELD_SCORE_PREVENTED" or "SCORE_GAIN_PREVENTED").ToArray();
        if (expectedEvent is null) Assert.Empty(scoringEvents);
        else
        {
            var scoringEvent = Assert.Single(scoringEvents);
            Assert.Equal(expectedEvent, scoringEvent.Kind);
            if (source is "BF" or "TIANNA")
            {
                var key = source == "BF" ? "sourceObjectIds" : "preventingSourceObjectIds";
                Assert.Equal(prediction.SourceObjectIds, Assert.IsType<string[]>(scoringEvent.Payload[key]));
            }
        }

        Assert.Equal("P1", Field(result.Snapshots["P1"]).ControllerId);
        Assert.Equal(score + (expectedKind is "SCORE" or "WIN" ? 1 : 0), result.State.PlayerScores["P1"]);
        Assert.Equal(expectedKind == "WIN" ? "P1" : null, result.State.WinnerPlayerId);
        Assert.Equal(expectedKind == "DRAW_CARD", result.State.PlayerZones["P1"].Hand.Contains("DRAW1"));
        Assert.Equal(source != "BF", Field(result.Snapshots["P1"]).ScoredThisTurnPlayerIds.Contains("P1"));
        await RideTheWindCurrentMovementTests.Replay(initial, game);
    }

    [Theory]
    [InlineData("HAND")]
    [InlineData("MAIN_DECK")]
    [InlineData("BATTLEFIELD")]
    public void HiddenCardIdentitiesDoNotChangeThePublicForecast(string zone)
    {
        var state = Position(0, null) with { TurnNumber = 3 };
        var hidden = RadGearTestPosition.Put(state, "HIDDEN", "VEN·053", "P2", zone, zone == "BATTLEFIELD" ? "OTHER" : null);
        if (zone == "BATTLEFIELD")
            hidden = hidden with
            {
                CardObjects = new Dictionary<string, CardObjectState>(hidden.CardObjects)
                {
                    ["HIDDEN"] = hidden.CardObjects["HIDDEN"] with { IsFaceDown = true }
                }
            };
        var baseline = Forecast(ResolutionResult.BuildSpectatorSnapshot(state));
        Assert.Equal("SCORE", baseline["P1"].Kind);
        foreach (var snapshot in ResolutionResult.BuildSnapshots(hidden).Values.Append(ResolutionResult.BuildSpectatorSnapshot(hidden)))
            AssertSameForecast(baseline, snapshot);
    }

    private static MatchState Position(int score, string? source)
    {
        var state = ConquestLifecycleRegressionTests.State(source == "BF" ? "SFD·209/221" : "OGN·296/298") with
        {
            TurnNumber = source is "BF" or "OTTERPUS" ? 3 : 5,
            PlayerScores = new Dictionary<string, int> { ["P1"] = score, ["P2"] = 0 }
        };
        state = RadGearTestPosition.Put(state, "OTHER", "OGN·280/298", "P2", "BATTLEFIELD", "OTHER");
        return source switch
        {
            "OTTERPUS" => RadGearTestPosition.Put(state, "OTTERPUS", "VEN·053", "P2", "BASE"),
            "TIANNA" => RadGearTestPosition.Put(state, "TIANNA", "SFD·060/221", "P2", "BATTLEFIELD", "OTHER"),
            _ => state
        };
    }

    private static SnapshotTableBattlefieldDto Field(SnapshotDto snapshot)
        => Assert.Single(snapshot.Table!.Battlefields, field => field.BattlefieldObjectId == "BF");

    private static IReadOnlyDictionary<string, SnapshotConquestOutcomeDto> Forecast(SnapshotDto snapshot)
        => Field(snapshot).ConquestOutcomeByPlayer;

    private static void AssertSameForecast(IReadOnlyDictionary<string, SnapshotConquestOutcomeDto> expected, SnapshotDto snapshot)
        => Assert.True(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(expected, Json),
            JsonSerializer.SerializeToNode(Forecast(snapshot), Json)));
}
