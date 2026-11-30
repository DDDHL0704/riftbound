using System.Text.Json;
using System.Text.Json.Nodes;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class DevelopmentResumeTests
{
    [Fact]
    public async Task ResumedPositionKeepsViewerProjectionsAndCanContinueWithFreshReconnectTokens()
    {
        var original = new MatchSession("old-room", new CoreRuleEngine());
        original.EnsurePlayer("dhl");
        original.EnsurePlayer("zzy");
        var seeded = await original.SeedScenarioAsync("dhl", "seed", "basic-play",
            JsonSerializer.SerializeToElement(new { cmdType = "DEV_SEED_SCENARIO", scenarioId = "basic-play" }), default);
        Assert.True(seeded.Accepted, seeded.ErrorMessage);

        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var resumedState = seeded.State with { RoomId = "new-room", RuleInputs = RuleInputIdentity.Current };
        var resumed = await registry.CreateDevelopmentResumeAsync("new-room", resumedState, default);
        var firstSeat = await resumed.EnsurePlayerAsync("dhl", default);
        var secondSeat = await resumed.EnsurePlayerAsync("zzy", default);

        Assert.Equal(seeded.State.Seats, resumedState.Seats);
        Assert.Equal("P1", firstSeat.Seat);
        Assert.Equal("P2", secondSeat.Seat);
        foreach (var player in new[] { "dhl", "zzy" })
        {
            Assert.Equal(JsonSerializer.Serialize(original.SnapshotFor(player)), JsonSerializer.Serialize(resumed.SnapshotFor(player)));
            Assert.Equal(JsonSerializer.Serialize(original.PromptFor(player) with { PromptId = null }),
                JsonSerializer.Serialize(resumed.PromptFor(player) with { PromptId = null }));
        }
        Assert.DoesNotContain("P1-UNIT-MIGHTY-FAERIE", JsonSerializer.Serialize(resumed.SnapshotFor("zzy")), StringComparison.Ordinal);
        var source = new DevelopmentMatchCandidate("old-room", MatchStatuses.InProgress, DateTimeOffset.UtcNow,
            seeded.State, [new("dhl", "P1"), new("zzy", "P2")], null);
        Assert.False(source.HasParticipant("intruder"));
        Assert.False(source.CanResume("intruder"));

        var command = new PlayCardCommand("P1-UNIT-MIGHTY-FAERIE", "SFD·125/221", []);
        var continued = await resumed.SubmitAsync("dhl", "continue-play", command,
            JsonSerializer.SerializeToElement(command, new JsonSerializerOptions(JsonSerializerDefaults.Web)), default);
        Assert.True(continued.Accepted, continued.ErrorMessage);
        Assert.Equal(seeded.State.Tick + 1, continued.State.Tick);
        Assert.DoesNotContain("P1-UNIT-MIGHTY-FAERIE", continued.State.PlayerZones["dhl"].Hand);

        var reconnected = await resumed.ReconnectPlayerAsync("dhl", firstSeat.ReconnectToken, default);
        Assert.NotEqual(firstSeat.ReconnectToken, reconnected.ReconnectToken);
        var reconnectedAgain = await resumed.ReconnectPlayerAsync("dhl", reconnected.ReconnectToken, default);
        Assert.NotEqual(reconnected.ReconnectToken, reconnectedAgain.ReconnectToken);
    }
}
