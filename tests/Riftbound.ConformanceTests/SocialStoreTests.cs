using Riftbound.Contracts;
using Riftbound.Api.Hubs;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class SocialStoreTests
{
    [Fact]
    public async Task DirectMessageChatUsesRoomChatLengthRateAndRetryRulesPerFriend()
    {
        var store = new InMemorySocialStore();
        foreach (var friend in new[] { "bob", "charlie" })
        {
            await store.RequestFriendAsync("alice", friend, DateTimeOffset.UnixEpoch, default);
            await store.RespondFriendAsync(friend, "alice", true, default);
        }
        var chat = new DirectMessageChat(new LadderTests.TestClock(DateTimeOffset.UnixEpoch));
        async Task<DirectMessageReceiptDto> Send(string target, string id, string text) =>
            (await chat.SendAsync(store, "alice", target, id, text, default)).Receipt;

        Assert.Equal(ErrorCodes.InvalidPayload, (await Send("bob", "long", new string('字', 41))).ErrorCode);
        var first = await Send("bob", "first", "hello");
        Assert.True(first.Accepted);
        for (var index = 0; index < 4; index++)
            Assert.True((await Send("bob", "client-" + index, " hello ")).Accepted);
        var limited = await Send("bob", "limited", "hello");
        Assert.Equal(ErrorCodes.ChatRateLimited, limited.ErrorCode);
        Assert.Equal(limited, await Send("bob", "limited", "retry"));
        Assert.Equal(first, await Send("bob", "first", ""));
        Assert.True((await Send("charlie", "other-friend", "hello")).Accepted);
    }

    [Fact]
    public async Task FailedDirectMessageWriteReleasesRateSlotAndRetryCanBroadcast()
    {
        var store = new InMemorySocialStore();
        await store.RequestFriendAsync("alice", "bob", DateTimeOffset.UnixEpoch, default);
        await store.RespondFriendAsync("bob", "alice", true, default);
        var chat = new DirectMessageChat(new LadderTests.TestClock(DateTimeOffset.UnixEpoch));
        for (var index = 0; index < 4; index++)
            Assert.True((await chat.SendAsync(store, "alice", "bob", $"sent-{index}", "hello", default)).Receipt.Accepted);

        await Assert.ThrowsAsync<IOException>(() => chat.SendAsync(new FailingDirectMessageStore(),
            "alice", "bob", "retry", "hello", default));
        var sent = await chat.SendAsync(store, "alice", "bob", "retry", "hello", default);
        Assert.True(sent.Receipt.Accepted);
        Assert.NotNull(sent.Message);
        var retry = await chat.SendAsync(store, "alice", "bob", "retry", "changed", default);
        Assert.Equal(sent.Receipt, retry.Receipt);
        Assert.Null(retry.Message);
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

        var first = await store.SendDirectMessageAsync("alice", "bob", "client-0", () => "message-0", DateTimeOffset.UnixEpoch, default);
        for (var index = 1; index < 201; index++)
        {
            var result = await store.SendDirectMessageAsync("alice", "bob", $"client-{index}",
                () => $"message-{index}", DateTimeOffset.UnixEpoch.AddSeconds(index), default);
            Assert.NotNull(result.Message);
        }
        var retry = await store.SendDirectMessageAsync("alice", "bob", "client-0",
            () => throw new InvalidOperationException("A persisted retry must skip validation."), DateTimeOffset.UnixEpoch, default);
        Assert.Equal(first.MessageId, retry.MessageId);
        Assert.Null(retry.Message);
        var page = await store.GetDirectMessagesAsync("bob", "alice", null, 50, default);
        Assert.Equal(50, page.Messages.Count);
        Assert.Equal("message-200", page.Messages[0].Text);
        var beforeFirst = await store.GetDirectMessagesAsync("bob", "alice", first.MessageId + 2, 50, default);
        Assert.Equal("message-1", Assert.Single(beforeFirst.Messages).Text);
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
        await store.SendDirectMessageAsync("alice", "bob", "first", () => "hello", DateTimeOffset.UnixEpoch, default);
        Assert.True(await store.RemoveFriendAsync("alice", "bob", default));
        Assert.False(await store.AreFriendsAsync("alice", "bob", default));
        Assert.True((await store.SendDirectMessageAsync("alice", "bob", "after-remove", () => "no",
            DateTimeOffset.UnixEpoch, default)).NotFriends);
        var history = await store.GetDirectMessagesAsync("bob", "alice", null, 50, default);
        Assert.Single(history.Messages);
        Assert.Equal(FriendResponseResult.NotFound,
            await store.RespondFriendAsync("bob", "alice", true, default));
    }
    private sealed class FailingDirectMessageStore : ISocialStore
    {
        public ValueTask<DirectMessageWriteResult> SendDirectMessageAsync(string from, string to, string clientMessageId,
            Func<string?> prepareText, DateTimeOffset sentAtUtc, CancellationToken cancellationToken)
        {
            Assert.Equal("hello", prepareText());
            return ValueTask.FromException<DirectMessageWriteResult>(new IOException("Simulated write failure"));
        }

        public ValueTask<FriendRequestResult> RequestFriendAsync(string from, string to, DateTimeOffset createdAtUtc,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<FriendResponseResult> RespondFriendAsync(string owner, string requester, bool accept,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<bool> RemoveFriendAsync(string owner, string other, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<bool> AreFriendsAsync(string owner, string other, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<IReadOnlyList<FriendRecord>> ListFriendsAsync(string owner, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<FriendRequestsDto> ListFriendRequestsAsync(string owner, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<DirectMessagesPageDto> GetDirectMessagesAsync(string owner, string other, long? beforeMessageId,
            int limit, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask MarkDirectMessagesReadAsync(string owner, string other, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

}
