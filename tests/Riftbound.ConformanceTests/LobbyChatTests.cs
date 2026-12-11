using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class LobbyChatTests
{
    [Fact]
    public void RetainsOnlyRecentFiftyMessagesAndDeduplicatesClientIds()
    {
        var lobby = new LobbyChat(TimeProvider.System);
        for (var index = 0; index < 52; index++)
        {
            var sent = lobby.Prepare($"player-{index}", $"client-{index}", $"message {index}");
            Assert.True(sent.Receipt.Accepted);
        }

        var recent = lobby.Recent();
        Assert.Equal(50, recent.Count);
        Assert.Equal("message 2", recent[0].Text);
        Assert.Equal("message 51", recent[^1].Text);
        var retry = lobby.Prepare("player-51", "client-51", "different body");
        Assert.Equal(recent[^1].MessageId, retry.Receipt.MessageId);
        Assert.Null(retry.Message);
    }

    [Fact]
    public void UsesRoomChatLengthAndRateLimitsAndKeepsRejectedReceipts()
    {
        var lobby = new LobbyChat(TimeProvider.System);
        var tooLong = lobby.Prepare("alice", "long", new string('字', 41));
        Assert.Equal(ErrorCodes.InvalidPayload, tooLong.Receipt.ErrorCode);
        Assert.Equal(tooLong.Receipt, lobby.Prepare("alice", "long", "short").Receipt);
        for (var index = 0; index < 5; index++)
            Assert.True(lobby.Prepare("alice", $"valid-{index}", "hello").Receipt.Accepted);
        var limited = lobby.Prepare("alice", "limited", "hello");
        Assert.Equal(ErrorCodes.ChatRateLimited, limited.Receipt.ErrorCode);
        Assert.Equal(limited.Receipt, lobby.Prepare("alice", "limited", "retry").Receipt);
        Assert.Equal(5, lobby.Recent().Count);
    }
}
