using Riftbound.Contracts;
using Riftbound.Api.Hubs;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class SocialStoreTests
{
    [Fact]
    public void DirectMessageChatUsesRoomChatLengthRateAndRetryRulesPerFriend()
    {
        var clock = new LadderTests.TestClock(DateTimeOffset.UnixEpoch);
        var chat = new DirectMessageChat(clock);
        Assert.Equal(ErrorCodes.InvalidPayload, chat.Prepare("alice", "bob", "long", new string('字', 41)).Receipt.ErrorCode);
        for (var index = 0; index < 5; index++)
            Assert.True(chat.Prepare("alice", "bob", "client-" + index, " hello ").Receipt.Accepted);
        var limited = chat.Prepare("alice", "bob", "limited", "hello");
        Assert.Equal(ErrorCodes.ChatRateLimited, limited.Receipt.ErrorCode);
        Assert.Equal(limited.Receipt, chat.Prepare("alice", "bob", "limited", "retry").Receipt);
        Assert.True(chat.Prepare("alice", "charlie", "other-friend", "hello").Receipt.Accepted);
    }

    [Fact]
    public async Task MutualRequestsBecomeFriendsAndDeclinedRequestsDisappear()
    {
        var store = new InMemorySocialStore();
        Assert.Equal(FriendRequestResult.Added,
            await store.RequestFriendAsync("alice", "bob", DateTimeOffset.UnixEpoch, default));
        Assert.Equal(FriendResponseResult.Declined,
            await store.RespondFriendAsync("bob", "alice", false, default));
        Assert.Empty((await store.ListFriendRequestsAsync("alice", default)).Outgoing);
        Assert.Equal(FriendRequestResult.Added,
            await store.RequestFriendAsync("bob", "alice", DateTimeOffset.UnixEpoch, default));
        Assert.Equal(FriendRequestResult.BecameFriends,
            await store.RequestFriendAsync("alice", "bob", DateTimeOffset.UnixEpoch, default));
        Assert.True(await store.AreFriendsAsync("alice", "bob", default));
        Assert.Equal(FriendRequestResult.AlreadyExists,
            await store.RequestFriendAsync("alice", "bob", DateTimeOffset.UnixEpoch, default));
    }

    [Fact]
    public async Task DirectMessagesDeduplicateKeepTwoHundredAndTrackUnread()
    {
        var store = new InMemorySocialStore();
        await store.RequestFriendAsync("alice", "bob", DateTimeOffset.UnixEpoch, default);
        await store.RespondFriendAsync("bob", "alice", true, default);

        for (var index = 0; index < 201; index++)
        {
            var result = await store.SendDirectMessageAsync("alice", "bob", $"client-{index}", $"message-{index}", DateTimeOffset.UnixEpoch.AddSeconds(index), default);
            Assert.False(result.Duplicate);
        }
        var retry = await store.SendDirectMessageAsync("alice", "bob", "client-200", "changed", DateTimeOffset.UtcNow, default);
        Assert.True(retry.Duplicate);
        Assert.Equal("message-200", retry.Message!.Text);
        var page = await store.GetDirectMessagesAsync("bob", "alice", null, 50, default);
        Assert.Equal(50, page.Messages.Count);
        Assert.Equal("message-200", page.Messages[0].Text);
        Assert.DoesNotContain(page.Messages, message => message.Text == "message-0");
        Assert.Equal(200, (await store.ListFriendsAsync("bob", default)).Single().Unread);
        await store.MarkDirectMessagesReadAsync("bob", "alice", default);
        Assert.Equal(0, (await store.ListFriendsAsync("bob", default)).Single().Unread);
    }

    [Fact]
    public async Task MessagesCannotBeSentAfterRemovingFriendButHistoryRemains()
    {
        var store = new InMemorySocialStore();
        await store.RequestFriendAsync("alice", "bob", DateTimeOffset.UnixEpoch, default);
        await store.RespondFriendAsync("bob", "alice", true, default);
        await store.SendDirectMessageAsync("alice", "bob", "first", "hello", DateTimeOffset.UnixEpoch, default);
        Assert.True(await store.RemoveFriendAsync("alice", "bob", default));
        Assert.False(await store.AreFriendsAsync("alice", "bob", default));
        var history = await store.GetDirectMessagesAsync("bob", "alice", null, 50, default);
        Assert.Single(history.Messages);
        Assert.Equal(FriendResponseResult.NotFound,
            await store.RespondFriendAsync("bob", "alice", true, default));
    }
}
