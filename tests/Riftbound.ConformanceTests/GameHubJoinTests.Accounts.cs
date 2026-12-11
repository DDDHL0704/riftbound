using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Fact]
    public async Task RegisteredConnectionCanCreateRoomAndSignedInConnectionCanJoin()
    {
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        var connections = new PlayerConnections();
        var publicMatches = new InMemoryPublicMatchDirectory();
        var aliceClients = new RecordingHubClients();
        var alice = CreateHub(aliceClients, new RecordingGroupManager(), "alice-connection", registry,
            playerIdentity: identity, publicMatches: publicMatches, playerConnections: connections);
        var bobClients = new RecordingHubClients();
        var bob = CreateHub(bobClients, new RecordingGroupManager(), "bob-connection", registry,
            playerIdentity: identity, publicMatches: publicMatches, playerConnections: connections);
        const string bobKey = "bob-account-key-1234";
        await identity.RegisterAsync("Bob", bobKey, default);

        Assert.Equal(new AuthResultDto(true, "Registered", "alice"),
            await alice.Register(" Alice ", "alice-account-key-1234"));
        Assert.True(connections.IsConnected("alice"));
        var created = await alice.CreatePublicMatch("Alice");
        Assert.NotNull(created);
        Assert.Equal("P1", created.PlayerSession.Seat);

        Assert.Equal(new AuthResultDto(true, "Verified", "bob"), await bob.SignIn(" BOB ", bobKey));
        Assert.True(connections.IsConnected("bob"));
        await bob.JoinRoom(created.Match.RoomId, "Bob");
        var joined = Assert.IsType<PlayerSessionDto>(Assert.Single(bobClients.CallerClient.JoinedMessages).Payload);
        Assert.Equal("bob", joined.PlayerId);
        Assert.Equal("P2", joined.Seat);
        Assert.Empty(aliceClients.CallerClient.Errors);
        Assert.Empty(bobClients.CallerClient.Errors);
    }

    [Theory]
    [InlineData(true, "HandleClaimed")]
    [InlineData(false, "WrongKey")]
    public async Task FailedAccountAuthenticationDoesNotBindConnection(bool register, string expectedStatus)
    {
        const string key = "alice-account-key-1234";
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        await identity.RegisterAsync("Alice", key, default);
        var connections = new PlayerConnections();
        var clients = new RecordingHubClients();
        var hub = CreateHub(clients, new RecordingGroupManager(), "connection",
            playerIdentity: identity, playerConnections: connections);

        var result = register ? await hub.Register("Alice", key) : await hub.SignIn("Alice", "wrong-account-key-4321");

        Assert.Equal(new AuthResultDto(false, expectedStatus, "alice"), result);
        Assert.False(connections.IsConnected("alice"));
        await hub.JoinRoom("identity-room", "Alice");
        Assert.Empty(clients.CallerClient.JoinedMessages);
        Assert.Equal(ErrorCodes.AuthenticationRequired,
            Assert.IsType<ErrorDto>(Assert.Single(clients.CallerClient.Errors).Payload).Code);
    }

    [Fact]
    public async Task AccountMethodsRejectChangingTheConnectionIdentity()
    {
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        var hub = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "connection",
            playerIdentity: identity);
        const string bobKey = "bob-account-key-1234";
        await identity.RegisterAsync("Bob", bobKey, default);
        await hub.Authenticate("Alice", "alice-account-key-1234");

        var mismatch = new AuthResultDto(false, "IDENTITY_MISMATCH", "alice");
        Assert.Equal(mismatch, await hub.Register("Carol", "carol-account-key-1234"));
        Assert.Equal(mismatch, await hub.SignIn("Bob", bobKey));
        Assert.Equal(PlayerIdentityStatus.UnknownHandle,
            (await identity.SignInAsync("Carol", "carol-account-key-1234", default)).Status);
    }
}
