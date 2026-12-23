using System.Text.Json;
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
        var room = await LookedInPrivate("CARD_TRICK");
        await room.Answer("answer", answer);

        Assert.Single(room.Sent("P1").Snapshots); Assert.Single(room.Sent("P1").Prompts);
        var opponent = room.Sent("P2");
        Assert.Equal(answer == "BANISH", opponent.Snapshots.Count + opponent.Prompts.Count + opponent.EventMessages.Count > 0);
    }

    [Fact]
    public async Task AnAnswerSentAgainShowsTheQuestionThatIsOpen()
    {
        var room = await LookedInPrivate("THREE");
        var first = await room.Answer("first", "KEEP");
        await room.Answer("second", "KEEP");
        await room.Hub.SubmitIntent(room.Session.RoomId, "P1", "first", first.Raw);

        Assert.Equal(JsonSerializer.Serialize(room.Session.PromptFor("P1")), JsonSerializer.Serialize(room.Sent("P1").Prompts[^1].Payload));
        Assert.Equal(JsonSerializer.Serialize(room.Session.SnapshotFor("P1")), JsonSerializer.Serialize(room.Sent("P1").Snapshots[^1].Payload));
        var opponent = room.Sent("P2");
        Assert.Equal(0, opponent.Snapshots.Count + opponent.Prompts.Count + opponent.EventMessages.Count);
    }

    // Both cards are banished within the step at which the look ended for everyone.
    [Fact]
    public async Task ReceiptsNeverNameTwoEventsAlike()
    {
        var room = await LookedInPrivate("THREE");
        var receipts = new[] { (await room.Answer("first", "BANISH")).Receipt, (await room.Answer("second", "BANISH")).Receipt };
        Assert.All(receipts, receipt => Assert.Contains("CARD_BANISHED", receipt.Followup!.EventKinds!));
        var names = receipts.SelectMany(receipt => receipt.Followup!.EventRefs!).ToArray();
        Assert.Equal(names.Length, names.Distinct().Count());
    }

    // P1 has looked at the top of their deck and found Nocturne there.
    private static async Task<LookedRoom> LookedInPrivate(string look)
    {
        var session = new MatchSession(PrivateLookPrivacyTests.Start(look, DeckObservationPlayTests.Nocturne).Initial,
            new CoreRuleEngine(), NoopMatchJournal.Instance);
        await Send("P1", new PlayCardCommand("TRICK", "OGN·183/298", []));
        await Send("P1", new PassPriorityCommand());
        await Send("P2", new PassPriorityCommand());

        var groups = new Dictionary<string, RecordingGameClient>(StringComparer.Ordinal);
        var clients = new RecordingHubClients(name => groups.TryGetValue(name, out var known) ? known : groups[name] = new());
        var hub = CreateHub(clients, new RecordingGroupManager(), "connection-1", new FixedMatchSessionRegistry(session), authenticatedHandle: "P1");
        await hub.JoinRoom(session.RoomId, "P1");
        groups.Clear();
        return new(session, hub, groups);

        async Task Send(string player, GameCommand command)
        {
            var sent = await session.SubmitAsync(player, Guid.NewGuid().ToString("N"), command, CityRaw(command), default);
            Assert.True(sent.Accepted, sent.ErrorMessage);
        }
    }

    private sealed record LookedRoom(MatchSession Session, GameHub Hub, IReadOnlyDictionary<string, RecordingGameClient> Groups)
    {
        public RecordingGameClient Sent(string player)
            => Groups.TryGetValue(GameHub.PlayerGroup(Session.RoomId, player), out var client) ? client : new();

        public async Task<(CommandReceiptDto Receipt, JsonElement Raw)> Answer(string id, string option)
        {
            var question = JsonSerializer.SerializeToElement(Session.SnapshotFor("P1").Timing).GetProperty("pendingPayment")
                .GetProperty("paymentId").GetString()!;
            var raw = CityRaw(new PayCostCommand(question, "RULE_REPLACEMENT", [option]));
            var receipt = await Hub.SubmitIntent(Session.RoomId, "P1", id, raw);
            Assert.True(receipt.Accepted, receipt.Message);
            return (receipt, raw);
        }
    }
}
