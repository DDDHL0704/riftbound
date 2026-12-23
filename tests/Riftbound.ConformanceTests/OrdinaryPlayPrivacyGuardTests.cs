using System.Text.Json;
using System.Text.Json.Nodes;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class OrdinaryPlayPrivacyGuardTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task AModifierStaysPublicButOnlyItsOwnerSeesWhichHandCardItCameFrom()
    {
        var (_, driver) = await Resolved(); var state = driver.State;
        Assert.Contains("UNIT", state.PlayerZones["P1"].Hand);
        Assert.Equal("UNIT", Row(Snapshot(state, "P1"))["sourceObjectId"]!.GetValue<string>());
        var snapshots = ResolutionResult.BuildSnapshots(state); var prompts = ResolutionResult.BuildPrompts(state);
        foreach (var viewer in new[] { "P2", ProjectionViewers.Spectator })
        {
            var row = Row(Snapshot(state, viewer));
            Assert.Equal("HIDDEN", row["sourceObjectId"]!.GetValue<string>());
            Assert.DoesNotContain("UNIT", row["effectId"]!.GetValue<string>());
            Assert.Equal("ALLY", row["targetObjectId"]!.GetValue<string>()); Assert.Equal(3, row["powerDelta"]!.GetValue<int>());
            // A stored view that names the hand card again is refused.
            foreach (var (field, value) in new[] { ("sourceObjectId", "UNIT"), ("effectId", Row(Snapshot(state, "P1"))["effectId"]!.GetValue<string>()) })
            {
                var forged = Snapshot(state, viewer); Row(forged)[field] = value;
                var views = state.Seats.Keys.ToDictionary(id => id, id => new RecoveredPlayerView(id, state.Tick, 0, snapshots[id], state.Tick, 0, prompts[id]));
                var spectator = MatchReplayRedactor.BuildSpectatorFrame(state.RoomId, state.Tick, 0, [], state);
                Assert.Empty(MatchRecoveryValidator.ValidateComponentStateAndViews(state, views, spectator));
                if (viewer == "P2") views["P2"] = views["P2"] with { Snapshot = forged.Deserialize<SnapshotDto>(Json)! };
                else spectator = spectator with { SpectatorSnapshot = forged.Deserialize<SnapshotDto>(Json)! };
                Assert.NotEmpty(MatchRecoveryValidator.ValidateComponentStateAndViews(state, views, spectator));
            }
        }
    }

    [Fact]
    public async Task CoordinatedHistoricalAndArithmeticChangesStillFailTheCompleteOriginalLogReplay()
    {
        var (initial, driver) = await Resolved(); var state = driver.State;
        var play = Assert.Single(state.CardPlays.Resolved, p => p.CardNo == "VEN·026");
        var oldGeneration = state with { CardPlays = state.CardPlays with {
            Resolved = state.CardPlays.Resolved.Select(p => p == play ? p with { Source = p.Source with { Generation = 0 } } : p).ToArray(),
            Finalized = state.CardPlays.Finalized.Select(p => p.PlayId == play.PlayId ? p with { Source = p.Source with { Generation = 0 } } : p).ToArray() } };
        var modifier = Assert.Single(state.CardObjects["ALLY"].UntilEndOfTurnPowerModifiers);
        var changedAmount = state with { CardObjects = state.CardObjects.ToDictionary(p => p.Key, p => p.Key == "ALLY"
            ? p.Value with { Power = 8, UntilEndOfTurnPowerModifier = 4, UntilEndOfTurnPowerModifiers = [modifier with {
                PowerDelta = 4, RequestedPowerDelta = 4, EffectivePower = 8, ResultingPower = 8,
                EffectId = modifier.EffectId!.Replace(":3:1", ":4:1", StringComparison.Ordinal) }] } : p.Value) };
        foreach (var forged in new[] { oldGeneration, changedAmount }) {
            var replay = await MatchActionLogReplayer.VerifyFinalStateAsync(initial, driver.Commands(), forged,
                new CoreRuleEngine(), default, driver.Events());
            Assert.False(replay.IsMatch);
        }
        await driver.Replay();
    }

    private static async Task<(MatchState, Driver)> Resolved()
    {
        var initial = OfficialCopyIdentityTests.AddSpell(VenUnitEntryBasicTests.Position("VEN·026"), "RETURN", "OGN·104/298");
        var driver = new Driver(initial); await driver.Act("P1", new PlayCardCommand("UNIT", "VEN·026", [], Destination: "BASE"));
        var choice = driver.State.PendingCardChoice!;
        await driver.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, ["ALLY"]));
        await driver.Act("P1", new PlayCardCommand("RETURN", "OGN·104/298", ["UNIT"])); await driver.Top(); await driver.Top();
        Assert.Equal(7, driver.State.CardObjects["ALLY"].Power); return (initial, driver);
    }

    private static JsonNode Snapshot(MatchState state, string viewer) => JsonSerializer.SerializeToNode(
        viewer == ProjectionViewers.Spectator ? ResolutionResult.BuildSpectatorSnapshot(state) : ResolutionResult.BuildSnapshots(state)[viewer], Json)!;
    private static JsonObject Row(JsonNode snapshot) => Assert.Single(snapshot["timing"]!["continuousEffects"]!.AsArray().OfType<JsonObject>(),
        row => row["sourceCardNo"]?.GetValue<string>() == "VEN·026");
}
