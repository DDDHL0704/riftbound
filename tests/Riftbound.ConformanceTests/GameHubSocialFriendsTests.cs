using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Fact]
    public async Task SocialFriendsRequestAcceptRemoveAndValidateAccount()
    {
        var store = new InMemorySocialStore();
        var lobby = new SocialLobby(TimeProvider.System);
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        var anonymousClients = new RecordingHubClients();
        var anonymous = CreateHub(anonymousClients, new RecordingGroupManager(), "anonymous",
            playerIdentity: identity, socialLobby: lobby, socialStore: store);
        Assert.Equal(ErrorCodes.AccountRequired, (await anonymous.RequestFriend("bob")).ErrorCode);
        Assert.Equal(ErrorCodes.AccountRequired, (await anonymous.SendDirectMessage("bob", "one", "hello")).ErrorCode);
        Assert.Equal(ErrorCodes.AccountRequired, (await anonymous.ListFriends()).ErrorCode);
        Assert.Equal(ErrorCodes.AccountRequired, (await anonymous.ListFriendRequests()).ErrorCode);

        var alice = await Registered("alice");
        var bob = await Registered("bob");
        Assert.Equal(ErrorCodes.UnknownHandle, (await alice.Hub.RequestFriend("unknown")).ErrorCode);
        Assert.True((await alice.Hub.RequestFriend("bob")).Accepted);
        Assert.Equal(new FriendRequestEventDto("alice"), Assert.Single(bob.Clients.GroupClient.FriendRequests));
        Assert.True((await alice.Hub.RequestFriend("bob")).Accepted);
        Assert.Single(bob.Clients.GroupClient.FriendRequests);
        Assert.True((await bob.Hub.RespondFriend("alice", true)).Accepted);
        Assert.Equal(new FriendHandleDto("bob"), Assert.Single(alice.Clients.GroupClient.FriendsAdded));
        Assert.Equal(new FriendHandleDto("alice"), Assert.Single(bob.Clients.GroupClient.FriendsAdded));
        Assert.Contains((await alice.Hub.ListFriends()).Friends, friend => friend.Handle == "bob");
        Assert.True((await alice.Hub.RemoveFriend("bob")).Accepted);
        Assert.Equal(new FriendHandleDto("bob"), Assert.Single(alice.Clients.GroupClient.FriendsRemoved));
        Assert.Equal(new FriendHandleDto("alice"), Assert.Single(bob.Clients.GroupClient.FriendsRemoved));
        Assert.Equal(ErrorCodes.NotFriends, (await alice.Hub.SendDirectMessage("bob", "two", "no")).ErrorCode);

        async Task<(GameHub Hub, RecordingHubClients Clients)> Registered(string handle)
        {
            var clients = new RecordingHubClients();
            var hub = CreateHub(clients, new RecordingGroupManager(), handle,
                playerIdentity: identity, socialLobby: lobby, socialStore: store);
            Assert.True((await hub.Register(handle, "account-key-for-" + handle + "-1234")).Authenticated);
            return (hub, clients);
        }
    }

    [Fact]
    public async Task SocialFriendsMutualRequestsAndDeclinesHaveExpectedNotifications()
    {
        var store = new InMemorySocialStore();
        var lobby = new SocialLobby(TimeProvider.System);
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        var alice = await Registered("alice");
        var bob = await Registered("bob");

        await alice.Hub.RequestFriend("bob");
        Assert.True((await bob.Hub.RequestFriend("alice")).Accepted);
        Assert.Equal(new FriendHandleDto("alice"), Assert.Single(alice.Clients.GroupClient.FriendsAdded));
        Assert.Equal(new FriendHandleDto("bob"), Assert.Single(bob.Clients.GroupClient.FriendsAdded));
        Assert.Empty(alice.Clients.GroupClient.FriendRequests);

        var charlie = await Registered("charlie");
        await alice.Hub.RequestFriend("charlie");
        var notificationCount = alice.Clients.GroupClient.FriendRequests.Count;
        Assert.True((await charlie.Hub.RespondFriend("alice", false)).Accepted);
        Assert.Equal(notificationCount, alice.Clients.GroupClient.FriendRequests.Count);
        Assert.Empty((await charlie.Hub.ListFriendRequests()).Incoming);

        async Task<(GameHub Hub, RecordingHubClients Clients)> Registered(string handle)
        {
            var clients = new RecordingHubClients();
            var hub = CreateHub(clients, new RecordingGroupManager(), handle,
                playerIdentity: identity, socialLobby: lobby, socialStore: store);
            Assert.True((await hub.Register(handle, "account-key-for-" + handle + "-1234")).Authenticated);
            return (hub, clients);
        }
    }

    [Fact]
    public async Task SocialDirectMessagesDeduplicateBroadcastToTabsPaginateAndMarkRead()
    {
        var store = new InMemorySocialStore();
        var lobby = new SocialLobby(TimeProvider.System);
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        var clock = new LadderTests.TestClock(DateTimeOffset.UnixEpoch);
        var directChat = new DirectMessageChat(clock);
        var alice = await Registered("alice");
        var bob = await Registered("bob");
        await alice.Hub.RequestFriend("bob");
        await bob.Hub.RespondFriend("alice", true);
        var aliceSecond = await Registered("alice", signIn: true);
        var directMessageGroup = new RecordingGameClient();
        alice.Clients.RouteGroups = _ => directMessageGroup;
        aliceSecond.Clients.RouteGroups = _ => directMessageGroup;
        bob.Clients.RouteGroups = _ => directMessageGroup;

        var sent = await alice.Hub.SendDirectMessage("bob", "client-1", "  hello  ");
        Assert.True(sent.Accepted);
        Assert.Equal(sent, await aliceSecond.Hub.SendDirectMessage("bob", "client-1", "different"));
        Assert.Single(directMessageGroup.DirectMessages);
        Assert.Empty(aliceSecond.Clients.GroupClient.DirectMessages);
        Assert.Equal("hello", Assert.Single((await bob.Hub.GetDirectMessages("alice", null, 80)).Messages).Text);
        Assert.Equal(1, Assert.Single((await bob.Hub.ListFriends()).Friends).Unread);
        Assert.True((await bob.Hub.MarkDirectMessagesRead("alice")).Accepted);
        Assert.Equal(0, Assert.Single((await bob.Hub.ListFriends()).Friends).Unread);

        for (var index = 0; index < 55; index++)
        {
            clock.Advance(TimeSpan.FromSeconds(10));
            Assert.True((await alice.Hub.SendDirectMessage("bob", "next-" + index, "m" + index)).Accepted);
        }
        var recent = await bob.Hub.GetDirectMessages("alice", null, 50);
        Assert.Equal(50, recent.Messages.Count);
        Assert.NotNull(recent.NextBeforeMessageId);
        Assert.Equal(50, (await bob.Hub.GetDirectMessages("alice", recent.NextBeforeMessageId, 50)).Messages.Count);

        async Task<(GameHub Hub, RecordingHubClients Clients)> Registered(string handle, bool signIn = false)
        {
            var clients = new RecordingHubClients();
            var sessions = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
            var hub = new GameHub(sessions, playerIdentity: identity, socialLobby: lobby, socialStore: store,
                directMessageChat: directChat, clock: clock)
            {
                Clients = clients,
                Groups = new RecordingGroupManager(),
                Context = new TestHubCallerContext(handle + Guid.NewGuid().ToString("N"), null)
            };
            var key = "account-key-for-" + handle + "-1234";
            Assert.True((signIn ? await hub.SignIn(handle, key) : await hub.Register(handle, key)).Authenticated);
            return (hub, clients);
        }
    }
}
