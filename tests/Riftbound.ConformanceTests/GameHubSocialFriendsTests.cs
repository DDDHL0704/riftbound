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
        var accountClients = new Dictionary<string, RecordingGameClient>(StringComparer.Ordinal);
        var anonymous = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "anonymous",
            playerIdentity: identity, socialLobby: lobby, socialStore: store);
        Assert.Equal(ErrorCodes.AccountRequired, (await anonymous.RequestFriend("bob")).ErrorCode);
        Assert.Equal(ErrorCodes.AccountRequired, (await anonymous.SendDirectMessage("bob", "one", "hello")).ErrorCode);
        Assert.Equal(ErrorCodes.AccountRequired, (await anonymous.ListFriends()).ErrorCode);
        Assert.Equal(ErrorCodes.AccountRequired, (await anonymous.ListFriendRequests()).ErrorCode);

        var alice = await Registered("alice");
        var bob = await Registered("bob");
        Assert.Equal(ErrorCodes.UnknownHandle, (await alice.Hub.RequestFriend("unknown")).ErrorCode);
        Assert.True((await alice.Hub.RequestFriend("bob")).Accepted);
        Assert.Equal("alice", Assert.Single((await bob.Hub.ListFriendRequests()).Incoming).Handle);
        Assert.True((await alice.Hub.RequestFriend("bob")).Accepted);
        Assert.Single((await bob.Hub.ListFriendRequests()).Incoming);
        Assert.Equal(new FriendRequestEventDto("alice"), Assert.Single(bob.Clients.CallerClient.FriendRequests));
        var accepted = await bob.Hub.RespondFriend("alice", true);
        Assert.True(accepted.Accepted);
        Assert.Equal(accepted, await bob.Hub.RespondFriend("alice", true));
        Assert.Equal(new FriendHandleDto("bob"), Assert.Single(alice.Clients.CallerClient.FriendsAdded));
        Assert.Equal(new FriendHandleDto("alice"), Assert.Single(bob.Clients.CallerClient.FriendsAdded));
        Assert.Contains((await alice.Hub.ListFriends()).Friends, friend => friend.Handle == "bob");
        Assert.Contains((await bob.Hub.ListFriends()).Friends, friend => friend.Handle == "alice");
        var removed = await alice.Hub.RemoveFriend("bob");
        Assert.True(removed.Accepted);
        Assert.Equal(removed, await alice.Hub.RemoveFriend("bob"));
        Assert.Equal(new FriendHandleDto("bob"), Assert.Single(alice.Clients.CallerClient.FriendsRemoved));
        Assert.Equal(new FriendHandleDto("alice"), Assert.Single(bob.Clients.CallerClient.FriendsRemoved));
        Assert.Empty((await alice.Hub.ListFriends()).Friends);
        Assert.Empty((await bob.Hub.ListFriends()).Friends);
        Assert.Equal(ErrorCodes.NotFriends, (await alice.Hub.SendDirectMessage("bob", "two", "no")).ErrorCode);

        async Task<(GameHub Hub, RecordingHubClients Clients)> Registered(string handle)
        {
            var clients = new RecordingHubClients(group => accountClients.GetValueOrDefault(group) ?? new RecordingGameClient());
            accountClients.Add(SocialLobby.AccountGroup(handle), clients.CallerClient);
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
        Assert.Contains((await alice.Hub.ListFriends()).Friends, friend => friend.Handle == "bob");
        Assert.Contains((await bob.Hub.ListFriends()).Friends, friend => friend.Handle == "alice");
        Assert.Single(alice.Clients.GroupClient.FriendRequests);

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
    public async Task SocialDirectMessagesDeduplicateBroadcastToEachTabAndMarkRead()
    {
        var store = new InMemorySocialStore();
        var lobby = new SocialLobby(TimeProvider.System);
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        var clock = new LadderTests.TestClock(DateTimeOffset.UnixEpoch);
        var directChat = new DirectMessageChat(clock);
        var connections = new List<(RecordingHubClients Clients, RecordingGroupManager Groups)>();
        var alice = await Registered("alice", "alice-main");
        var bob = await Registered("bob", "bob-main");
        await alice.Hub.RequestFriend("bob");
        await bob.Hub.RespondFriend("alice", true);
        var aliceSecond = await Registered("alice", "alice-second", signIn: true);
        var bobSecond = await Registered("bob", "bob-second", signIn: true);
        var stranger = await Registered("charlie", "charlie-main");

        var attempts = await Task.WhenAll(
            alice.Hub.SendDirectMessage("bob", "client-1", "  hello  "),
            aliceSecond.Hub.SendDirectMessage("bob", "client-1", "  hello  "));
        Assert.True(attempts[0].Accepted);
        Assert.Equal(attempts[0], attempts[1]);
        Assert.Equal(attempts[0], await aliceSecond.Hub.SendDirectMessage("bob", "client-1", "different"));
        var expected = new DirectMessageDto(attempts[0].MessageId!.Value, "alice", "bob", "hello", clock.GetUtcNow());
        foreach (var tab in new[] { alice, aliceSecond, bob, bobSecond })
            Assert.Equal(expected, Assert.Single(tab.Clients.CallerClient.DirectMessages));
        Assert.Empty(stranger.Clients.CallerClient.DirectMessages);
        Assert.Equal("hello", Assert.Single((await bob.Hub.GetDirectMessages("alice", null, 80)).Messages).Text);
        Assert.Equal(1, Assert.Single((await bob.Hub.ListFriends()).Friends).Unread);
        Assert.True((await bob.Hub.MarkDirectMessagesRead("alice")).Accepted);
        Assert.Equal(0, Assert.Single((await bob.Hub.ListFriends()).Friends).Unread);

        var recent = await bob.Hub.GetDirectMessages("alice", null, 50);
        Assert.Single(recent.Messages);

        async Task<(GameHub Hub, RecordingHubClients Clients)> Registered(string handle, string connectionId, bool signIn = false)
        {
            var groups = new RecordingGroupManager();
            var clients = new RecordingHubClients(routeGroups: targetGroups => new RecordingGameClient(
                forwardDirectMessage: message => Task.WhenAll(connections
                    .Where(connection => connection.Groups.Added.Any(entry => targetGroups.Contains(entry.GroupName)))
                    .Select(connection => connection.Clients.CallerClient.DirectMessage(message)))));
            connections.Add((clients, groups));
            var sessions = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
            var hub = new GameHub(sessions, playerIdentity: identity, socialLobby: lobby, socialStore: store,
                directMessageChat: directChat, clock: clock)
            {
                Clients = clients,
                Groups = groups,
                Context = new TestHubCallerContext(connectionId, null)
            };
            var key = "account-key-for-" + handle + "-1234";
            Assert.True((signIn ? await hub.SignIn(handle, key) : await hub.Register(handle, key)).Authenticated);
            return (hub, clients);
        }
    }
}
