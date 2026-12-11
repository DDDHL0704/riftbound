using Microsoft.Extensions.Configuration;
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

    [Fact]
    public async Task ManagementRequiresConfiguredAdminAndPasswordChangeKeepsCurrentConnection()
    {
        var identities = new InMemoryPlayerIdentityStore();
        const string oldKey = "alice-account-key-1234";
        const string newKey = "alice-account-key-5678";
        await new PlayerIdentityService(identities).RegisterAsync("alice", oldKey, default);
        const string adminKey = "admin-account-key-1234";
        await new PlayerIdentityService(identities).RegisterAsync("admin", adminKey, default);
        var connections = new PlayerConnections();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Riftbound:Admin:Handles:0"] = " ADMIN "
        }).Build();
        var firstClients = new RecordingHubClients();
        var first = CreateHub(firstClients, new RecordingGroupManager(), "first", configuration: config,
            playerIdentity: new PlayerIdentityService(identities), playerConnections: connections);
        var secondClients = new RecordingHubClients();
        var second = CreateHub(secondClients, new RecordingGroupManager(), "second",
            playerIdentity: new PlayerIdentityService(identities), playerConnections: connections);
        await first.SignIn("alice", oldKey);
        await second.SignIn("alice", oldKey);
        var adminHub = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "admin", configuration: config,
            playerIdentity: new PlayerIdentityService(identities));
        await adminHub.SignIn("admin", adminKey);
        Assert.True(adminHub.AmIAdmin());

        Assert.True(first.AmIAdmin() is false);
        Assert.Equal(ErrorCodes.AdminOnly, (await first.AdminStats()).ErrorCode);
        var changed = await first.ChangePassword(oldKey, newKey);
        Assert.True(changed.Accepted);
        Assert.True(connections.IsRegisteredConnection("first"));
        Assert.False(connections.IsRegisteredConnection("second"));
        Assert.Equal(PlayerIdentityStatus.WrongKey,
            (await new PlayerIdentityService(identities).SignInAsync("alice", oldKey, default)).Status);
        Assert.True((await new PlayerIdentityService(identities).SignInAsync("alice", newKey, default)).Authenticated);
    }

    [Fact]
    public async Task AdminBanPushesKickAndPreventsConnectionCommands()
    {
        var identityStore = new InMemoryPlayerIdentityStore();
        const string key = "alice-account-key-1234";
        await new PlayerIdentityService(identityStore).RegisterAsync("alice", key, default);
        const string adminKey = "admin-account-key-1234";
        await new PlayerIdentityService(identityStore).RegisterAsync("admin", adminKey, default);
        var connections = new PlayerConnections();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Riftbound:Admin:Handles:0"] = "admin"
        }).Build();
        var adminEvents = new RecordingHubClients();
        var admin = CreateHub(adminEvents, new RecordingGroupManager(), "admin", configuration: config,
            playerIdentity: new PlayerIdentityService(identityStore), playerIdentityStore: identityStore,
            playerConnections: connections);
        await admin.SignIn("admin", adminKey);
        var clientEvents = new RecordingHubClients();
        var player = CreateHub(clientEvents, new RecordingGroupManager(), "alice-connection",
            playerIdentity: new PlayerIdentityService(identityStore), playerConnections: connections);
        await player.SignIn("alice", key);
        Assert.True((await admin.AdminBan("alice", "support review")).Accepted);
        Assert.Equal("support review", Assert.Single(adminEvents.GroupClient.KickedMessages).Reason);
        Assert.True(Assert.IsType<TestHubCallerContext>(player.Context).Aborted);
        Assert.False(connections.IsRegisteredConnection("alice-connection"));
        Assert.Equal(PlayerIdentityStatus.Banned, (await new PlayerIdentityService(identityStore).SignInAsync("alice", key, default)).Status);
        Assert.Equal(PlayerIdentityStatus.Banned, (await new PlayerIdentityService(identityStore).AuthenticateAsync("alice", key, default)).Status);
        await player.JoinRoom("banned-room", "alice");
        Assert.Empty(clientEvents.CallerClient.JoinedMessages);
        Assert.True((await admin.AdminUnban("alice")).Accepted);
        Assert.True((await new PlayerIdentityService(identityStore).SignInAsync("alice", key, default)).Authenticated);
    }

    [Fact]
    public async Task ReportIssueRequiresRoomSeatAndDeduplicatesClientId()
    {
        var identityStore = new InMemoryPlayerIdentityStore();
        var identity = new PlayerIdentityService(identityStore);
        const string aliceKey = "alice-account-key-1234";
        const string bobKey = "bob-account-key-1234";
        await identity.RegisterAsync("alice", aliceKey, default);
        await identity.RegisterAsync("bob", bobKey, default);
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var reports = new InMemoryIssueReportStore();
        var alice = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "alice-connection", registry,
            playerIdentity: identity, issueReports: reports);
        var bob = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "bob-connection", registry,
            playerIdentity: identity, issueReports: reports);
        await alice.SignIn("alice", aliceKey);
        await bob.SignIn("bob", bobKey);
        await alice.JoinRoom("report-room", "alice");
        Assert.Equal(ErrorCodes.PlayerNotInRoom, (await bob.ReportIssue("report-room", "bob-report", "text", "v1")).ErrorCode);
        var first = await alice.ReportIssue("report-room", "report-1", "  unexpected state  ", "web-1");
        var retry = await alice.ReportIssue("report-room", "report-1", "duplicate text", "web-2");
        Assert.True(first.Accepted);
        Assert.Equal(first.ReportId, retry.ReportId);
        var report = Assert.Single(await reports.ListAsync(false, default));
        Assert.Equal("unexpected state", report.Text);
        Assert.False((await alice.AdminListReports(false)).Success);
    }


    [Fact]
    public async Task AdminResetAndRenameUpdateLoginKeyAndStoredMatchHistory()
    {
        var identityStore = new InMemoryPlayerIdentityStore();
        const string playerKey = "alice-account-key-1234";
        const string newKey = "temporary-account-key-5678";
        const string adminKey = "admin-account-key-1234";
        var identities = new PlayerIdentityService(identityStore);
        await identities.RegisterAsync("alice", playerKey, default);
        await identities.RegisterAsync("admin", adminKey, default);
        var results = new InMemoryMatchResultStore();
        await results.RecordMatchResultAsync(new MatchResultRecord("history-room",
            [new MatchResultPlayerRecord("alice", "P1", 1, true), new MatchResultPlayerRecord("bob", "P2", 0, false)],
            "alice", DateTimeOffset.UtcNow), default);
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var session = await registry.GetOrCreateAsync("open-room", default);
        await session.EnsurePlayerAsync("alice", default);
        var admin = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "admin-connection", registry,
            configuration: new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Riftbound:Admin:Handles:0"] = "admin"
            }).Build(),
            playerIdentity: identities, playerIdentityStore: identityStore, matchResultStore: results);
        await admin.SignIn("admin", adminKey);

        Assert.Equal(ErrorCodes.PlayerInMatch, (await admin.AdminRename("alice", "alice-new")).Status);
        await registry.RemoveDevelopmentMatchAsync("open-room", new PlayerConnections(), _ => ValueTask.FromResult(true), default);
        Assert.True((await admin.AdminResetPassword("alice", newKey)).Accepted);
        Assert.Equal(PlayerIdentityStatus.WrongKey, (await identities.SignInAsync("alice", playerKey, default)).Status);
        Assert.True((await identities.SignInAsync("alice", newKey, default)).Authenticated);
        Assert.True((await admin.AdminRename("alice", "alice-new")).Accepted);
        Assert.Equal("alice", (await identityStore.FindAsync("alice-new", default))!.KeySaltHandle);
        Assert.True((await identities.SignInAsync("alice-new", newKey, default)).Authenticated);
        Assert.Equal(1, (await results.GetPlayerMatchStatsAsync("alice-new", default)).TotalMatches);
        Assert.Null(await identityStore.FindAsync("alice", default));
    }

    [Fact]
    public async Task AdminReportDetailIncludesPromptWhileListAndPlayersCannotSeeIt()
    {
        var identityStore = new InMemoryPlayerIdentityStore();
        var identities = new PlayerIdentityService(identityStore);
        const string adminKey = "admin-account-key-1234";
        await identities.RegisterAsync("admin", adminKey, default);
        var reports = new InMemoryIssueReportStore();
        await reports.AddAsync("room", "alice", 7, "{\"phase\":\"MAIN\"}", "issue", "v1", "client-id",
            DateTimeOffset.UtcNow.AddHours(-1), default);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Riftbound:Admin:Handles:0"] = "admin"
        }).Build();
        var admin = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "admin", configuration: configuration,
            playerIdentity: identities, playerIdentityStore: identityStore, issueReports: reports);
        await admin.SignIn("admin", adminKey);

        var list = await admin.AdminListReports(true);
        var summary = Assert.Single(list.Value!);
        Assert.Null(summary.Prompt);
        var detail = await admin.AdminGetReport(summary.Id);
        Assert.Equal("MAIN", detail.Value!.Prompt!.Value.GetProperty("phase").GetString());
        Assert.True((await admin.AdminResolveReport(summary.Id, "reviewed")).Accepted);
        Assert.Empty((await admin.AdminListReports(true)).Value!);
        Assert.True(Assert.Single((await admin.AdminListReports(false)).Value!).Resolved);
    }

    [Fact]
    public async Task AdminClosesOccupiedRoomWithoutRecordingAResult()
    {
        const string key = "account-key-for-close-test";
        var store = new InMemoryPlayerIdentityStore();
        var identity = new PlayerIdentityService(store);
        foreach (var handle in new[] { "admin", "alice", "bob" })
            await identity.RegisterAsync(handle, key, default);
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var connections = new PlayerConnections();
        var results = new InMemoryMatchResultStore();
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Riftbound:Admin:Handles:0"] = "admin" }).Build();
        var adminClients = new RecordingHubClients();
        var admin = CreateHub(adminClients, new RecordingGroupManager(), "admin", registry,
            configuration: config, playerIdentity: identity, playerIdentityStore: store, playerConnections: connections,
            matchResultStore: results);
        var alice = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "alice", registry,
            playerIdentity: identity, playerConnections: connections);
        var bob = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "bob", registry,
            playerIdentity: identity, playerConnections: connections);
        await admin.SignIn("admin", key);
        await alice.SignIn("alice", key);
        await bob.SignIn("bob", key);
        await alice.JoinRoom("CLOSE-ME", "alice");
        await bob.JoinRoom("CLOSE-ME", "bob");
        var room = Assert.IsAssignableFrom<IMatchSession>(await registry.FindAsync("CLOSE-ME", default));

        Assert.True((await admin.AdminEndMatch("CLOSE-ME")).Accepted);
        Assert.Equal(new RoomClosedDto("CLOSE-ME", "管理员结束了这局"),
            Assert.Single(adminClients.GroupClient.RoomClosedMessages));
        Assert.False(room.IsUnfinished);
        Assert.Equal(0, registry.ActiveCount);
        Assert.Null(await results.GetMatchResultAsync("CLOSE-ME", default));
        var rejected = await Assert.ThrowsAsync<MatchSessionException>(
            () => registry.GetOrCreateAsync("CLOSE-ME", default).AsTask());
        Assert.Equal(ErrorCodes.MatchNotFound, rejected.Code);
    }

}
