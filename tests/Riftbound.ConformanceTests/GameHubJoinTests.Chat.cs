using System.Text.Json;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Theory]
    [InlineData(MatchStatuses.InProgress)]
    [InlineData(MatchStatuses.Finished)]
    public async Task ChatBroadcastsToBothRoomConnectionsWithoutChangingMatch(string status)
    {
        var state = new MatchState("chat-room", 42, 3, "alice",
            new Dictionary<string, string> { ["alice"] = "P1", ["bob"] = "P2" }, status: status);
        var journal = new RecordingMatchJournal();
        var session = MatchSession.CreateDevelopmentResume(state, new CoreRuleEngine(), journal, NoopMatchPlayerStore.Instance);
        var fixture = new RoomMessageFixture(new FixedMatchSessionRegistry(session));
        var (sender, senderClient) = fixture.Connect("alice");
        var (opponent, opponentClient) = fixture.Connect("bob");
        var (_, outsiderClient) = fixture.Connect("spectator");
        await sender.JoinRoom(state.RoomId, "alice");
        await opponent.JoinRoom(state.RoomId, "bob");
        Assert.Single(senderClient.JoinedMessages);
        Assert.Single(opponentClient.JoinedMessages);
        var before = session.SnapshotFor("alice");
        var journalCount = journal.Entries.Count;

        var receipt = await sender.SendChat(state.RoomId, "alice", "client-id", " \t你\u0000好👋 \r\n");

        Assert.True(receipt.Accepted, receipt.ErrorMessage);
        Assert.Null(receipt.ErrorCode);
        Assert.Null(receipt.ErrorMessage);
        Assert.False(string.IsNullOrEmpty(receipt.MessageId));
        Assert.NotEqual("client-id", receipt.MessageId);
        var message = Assert.Single(senderClient.ChatMessages);
        Assert.Equal(message, Assert.Single(opponentClient.ChatMessages));
        Assert.Empty(outsiderClient.ChatMessages);
        Assert.Equal(MessageType.CHAT, message.Type);
        Assert.Equal(state.RoomId.ToUpperInvariant(), message.RoomId);
        Assert.Equal("alice", message.PlayerId);
        Assert.Equal(before.Tick, message.ServerTick);
        Assert.Equal(new ChatMessageDto(receipt.MessageId!, "alice", "你好👋", fixture.Clock.GetUtcNow()), message.Payload);
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(session.SnapshotFor("alice")));
        Assert.Equal(journalCount, journal.Entries.Count);
        Assert.Empty(senderClient.EventMessages);
        Assert.Empty(opponentClient.EventMessages);
    }

    [Fact]
    public async Task ChatRejectsUnauthenticatedMismatchedUnseatedAndInvalidTextWithoutBroadcast()
    {
        var fixture = new RoomMessageFixture();
        var (sender, senderClient) = fixture.Connect("alice");
        var (opponent, opponentClient) = fixture.Connect("bob");
        var (spectator, _) = fixture.Connect("spectator");
        var (anonymous, _) = fixture.Connect(null);
        var (secondTab, _) = fixture.Connect("alice");
        await fixture.Sessions.GetOrCreatePlayerRoomAsync("chat-room", default);
        await sender.JoinRoom("chat-room", "alice");
        await opponent.JoinRoom("chat-room", "bob");
        await spectator.JoinRoom("chat-room", "spectator");

        AssertChatRejected(ErrorCodes.AuthenticationRequired, await anonymous.SendChat("chat-room", "alice", "anon", "你好"));
        AssertChatRejected(ErrorCodes.IdentityMismatch, await sender.SendChat("chat-room", "bob", "impersonate", "你好"));
        AssertChatRejected(ErrorCodes.PlayerNotInRoom, await spectator.SendChat("chat-room", "spectator", "spectator", "你好"));
        AssertChatRejected(ErrorCodes.PlayerNotInRoom, await secondTab.SendChat("chat-room", "alice", "second-tab", "你好"));
        AssertChatRejected(ErrorCodes.PlayerNotInRoom, await sender.SendChat("missing", "alice", "missing", "你好"));
        var empty = await sender.SendChat("chat-room", "alice", "blank", " \t\u0000\r\n ");
        AssertChatRejected(ErrorCodes.InvalidPayload, empty);
        Assert.Equal(empty, await sender.SendChat("chat-room", "alice", "blank", "你好"));
        AssertChatRejected(ErrorCodes.InvalidPayload, await sender.SendChat("chat-room", "alice", "long", new string('哈', 41)));
        Assert.Empty(senderClient.ChatMessages);
        Assert.Empty(opponentClient.ChatMessages);
        Assert.Null(await fixture.Sessions.FindAsync("missing", default));
    }

    [Fact]
    public async Task ChatRateLimitUsesRollingWindowPerPlayerAndRoom()
    {
        var fixture = new RoomMessageFixture();
        var (sender, senderClient) = fixture.Connect("alice");
        var (opponent, opponentClient) = fixture.Connect("bob");
        var (otherRoom, otherRoomClient) = fixture.Connect("alice");
        await fixture.Sessions.GetOrCreatePlayerRoomAsync("chat-room", default);
        await sender.JoinRoom("chat-room", "alice");
        await opponent.JoinRoom("chat-room", "bob");
        await fixture.Sessions.GetOrCreatePlayerRoomAsync("another-room", default);
        await otherRoom.JoinRoom("another-room", "alice");
        var fortyCharacters = string.Concat(Enumerable.Repeat("👩‍💻", 40));

        for (var messageIndex = 0; messageIndex < 5; messageIndex++)
            Assert.True((await sender.SendChat("chat-room", "alice", $"send-{messageIndex}", fortyCharacters)).Accepted);
        fixture.Clock.Advance(TimeSpan.FromMilliseconds(9999));
        var limited = await sender.SendChat("chat-room", "alice", "limited", "你好");
        AssertChatRejected(ErrorCodes.ChatRateLimited, limited);
        Assert.Equal(5, senderClient.ChatMessages.Count);
        Assert.Equal(5, opponentClient.ChatMessages.Count);
        Assert.Empty(otherRoomClient.ChatMessages);

        Assert.True((await opponent.SendChat("chat-room", "bob", "send-0", "你好")).Accepted);
        Assert.True((await otherRoom.SendChat("another-room", "alice", "send-0", "你好")).Accepted);
        Assert.Single(otherRoomClient.ChatMessages);
        fixture.Clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(limited, await sender.SendChat("chat-room", "alice", "limited", "你好"));
        Assert.True((await sender.SendChat("chat-room", "alice", "after-window", "你好")).Accepted);
        Assert.Equal(7, opponentClient.ChatMessages.Count);
    }

    [Fact]
    public async Task ChatRetriesAcrossReconnectDoNotRebroadcastOrReplayHistory()
    {
        var fixture = new RoomMessageFixture();
        var (sender, senderClient) = fixture.Connect("alice");
        var (opponent, opponentClient) = fixture.Connect("bob");
        await fixture.Sessions.GetOrCreatePlayerRoomAsync("chat-room", default);
        await sender.JoinRoom("chat-room", "alice");
        await opponent.JoinRoom("chat-room", "bob");
        var receipt = await sender.SendChat("chat-room", "alice", "retry", "第一条");
        Assert.True(receipt.Accepted);
        Assert.Equal(receipt, await sender.SendChat("chat-room", "alice", "retry", "改过的内容"));
        Assert.Single(senderClient.ChatMessages);
        Assert.Single(opponentClient.ChatMessages);

        var session = Assert.IsType<PlayerSessionDto>(Assert.Single(senderClient.JoinedMessages).Payload);
        await sender.LeaveRoom();
        var (reconnect, reconnectClient) = fixture.Connect("alice");
        await reconnect.Reconnect("chat-room", "alice", session.ReconnectToken);
        Assert.Empty(reconnectClient.ChatMessages);
        Assert.Equal(receipt, await reconnect.SendChat("chat-room", "alice", "retry", "第一条"));
        AssertChatRejected(ErrorCodes.PlayerNotInRoom, await sender.SendChat("chat-room", "alice", "left", "你好"));
        Assert.True((await reconnect.SendChat("chat-room", "alice", "new", "第二条")).Accepted);
        Assert.Single(senderClient.ChatMessages);
        Assert.Single(reconnectClient.ChatMessages);
        Assert.Equal(2, opponentClient.ChatMessages.Count);

        await fixture.Sessions.GetOrCreatePlayerRoomAsync("another-room", default);
        await reconnect.JoinRoom("another-room", "alice");
        Assert.True((await opponent.SendChat("chat-room", "bob", "old-room", "再见")).Accepted);
        Assert.Single(reconnectClient.ChatMessages);
        AssertChatRejected(ErrorCodes.PlayerNotInRoom, await reconnect.SendChat("chat-room", "alice", "moved", "你好"));
    }

    [Fact]
    public async Task ChatRoomGroupsAreDistinctFromPrivatePlayerGroups()
    {
        var fixture = new RoomMessageFixture();
        var (first, firstClient) = fixture.Connect("alice");
        var (second, secondClient) = fixture.Connect("bob");
        await fixture.Sessions.GetOrCreatePlayerRoomAsync("chat-room", default);
        await first.JoinRoom("chat-room", "alice");
        await fixture.Sessions.GetOrCreatePlayerRoomAsync("chat-room:player:alice", default);
        await second.JoinRoom("chat-room:player:alice", "bob");
        Assert.True((await second.SendChat("chat-room:player:alice", "bob", "private", "你好")).Accepted);
        Assert.Empty(firstClient.ChatMessages);
        Assert.Single(secondClient.ChatMessages);
    }

    private static void AssertChatRejected(string code, ChatReceiptDto receipt)
    {
        Assert.False(receipt.Accepted);
        Assert.Null(receipt.MessageId);
        Assert.Equal(code, receipt.ErrorCode);
        Assert.Matches("[\\u4e00-\\u9fff]", receipt.ErrorMessage ?? string.Empty);
    }

    private sealed class RoomMessageFixture
    {
        private readonly RecordingGroupManager groups = new();
        private readonly Dictionary<string, RecordingGameClient> connections = new();
        private readonly RoomChat chat;
        private readonly RoomPing ping;

        public RoomMessageFixture(IMatchSessionRegistry? sessions = null)
        {
            Sessions = sessions ?? new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
            chat = new RoomChat(Clock);
            ping = new RoomPing(Clock);
        }

        public RoomMessageClock Clock { get; } = new();
        public IMatchSessionRegistry Sessions { get; }

        public (GameHub Hub, RecordingGameClient Client) Connect(string? playerId)
        {
            var connectionId = $"connection-{connections.Count}";
            IEnumerable<RecordingGameClient> Members(string group) => groups.Added.Except(groups.Removed)
                .Where(member => member.GroupName == group)
                .Select(member => connections[member.ConnectionId]);
            var clients = new RecordingHubClients(group => new RecordingGameClient(
                forwardChat: message =>
                {
                    foreach (var member in Members(group))
                        _ = member.Chat(message);
                },
                forwardPing: message =>
                {
                    foreach (var member in Members(group))
                        _ = member.Ping(message);
                }));
            connections.Add(connectionId, clients.CallerClient);
            var hub = new GameHub(Sessions, roomChat: chat, roomPing: ping)
            {
                Clients = clients, Groups = groups, Context = new TestHubCallerContext(connectionId, playerId)
            };
            return (hub, clients.CallerClient);
        }
    }

    private sealed class RoomMessageClock : TimeProvider
    {
        private TimeSpan elapsed;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => elapsed.Ticks;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch + elapsed;
        public void Advance(TimeSpan duration) => elapsed += duration;
    }
}
