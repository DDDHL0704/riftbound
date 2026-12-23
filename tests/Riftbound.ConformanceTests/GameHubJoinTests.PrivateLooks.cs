using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    // Another message, even one with the same content, would tell the opponent that the player had something to answer.
    [Theory]
    [InlineData("KEEP")]
    [InlineData("BANISH")]
    public async Task OnlyThePlayerWhoLookedHearsThatTheCardWasKept(string answer)
    {
        var session = new MatchSession(DeckObservationPlayTests.Position(), new CoreRuleEngine(), NoopMatchJournal.Instance);
        async Task Send(string player, GameCommand command)
        {
            var sent = await session.SubmitAsync(player, Guid.NewGuid().ToString("N"), command, CityRaw(command), default);
            Assert.True(sent.Accepted, sent.ErrorMessage);
        }
        await Send("P1", new PlayCardCommand("TRICK", "OGN·183/298", []));
        await Send("P1", new PassPriorityCommand());
        await Send("P2", new PassPriorityCommand());

        var groups = new Dictionary<string, RecordingGameClient>(StringComparer.Ordinal);
        var clients = new RecordingHubClients(name => groups.TryGetValue(name, out var known) ? known : groups[name] = new());
        var hub = CreateHub(clients, new RecordingGroupManager(), "connection-1", new FixedMatchSessionRegistry(session), authenticatedHandle: "P1");
        await hub.JoinRoom(session.RoomId, "P1");
        groups.Clear();
        var question = session.SnapshotFor("P1").Timing;
        var choice = Assert.Single(System.Text.Json.JsonSerializer.SerializeToElement(question).EnumerateObject(), item => item.Name == "pendingPayment")
            .Value.GetProperty("paymentId").GetString()!;
        var receipt = await hub.SubmitIntent(session.RoomId, "P1", "answer", CityRaw(new PayCostCommand(choice, "RULE_REPLACEMENT", [answer])));
        Assert.True(receipt.Accepted, receipt.Message);

        var own = groups[GameHub.PlayerGroup(session.RoomId, "P1")];
        Assert.Single(own.Snapshots); Assert.Single(own.Prompts);
        var told = groups.TryGetValue(GameHub.PlayerGroup(session.RoomId, "P2"), out var other)
            && other.Snapshots.Count + other.Prompts.Count + other.EventMessages.Count > 0;
        Assert.Equal(answer == "BANISH", told);
    }
}
