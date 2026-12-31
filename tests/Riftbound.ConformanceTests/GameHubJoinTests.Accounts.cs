using System.Text.Json;
using System.Text.Json.Serialization;
using Riftbound.Api.Hubs;
using Riftbound.CardCatalog;
using Microsoft.Extensions.Configuration;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ColdTerminalRetryChecksTheResultEvenWhenTheSeatWasReadBeforeRename(bool quick)
    {
        var fixture = new SocialLobbyFixture(recoveryEnabled: true);
        var (admin, _) = await fixture.Register("admin");
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        string room;
        if (quick)
        {
            var queued = await QueueDeckAsync();
            Assert.Equal(MatchmakingStates.Queued, (await alice.EnqueueMatchmaking("alice", queued)).State);
            room = Assert.IsType<string>((await bob.EnqueueMatchmaking("bob", queued)).RoomId);
            await alice.JoinRoom(room, "alice");
            await bob.JoinRoom(room, "bob");
            Assert.False((await fixture.Sessions.FindAsync(room, default))!.RewindAllowed);
        }
        else
        {
            room = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatch("alice")).Match.RoomId;
            await bob.JoinRoom(room, "bob");
            var deck = SubmitDeckJson(BuildValidDeck(await OfficialCardCatalog.LoadDefaultAsync(default)));
            Assert.True((await alice.SubmitIntent(room, "alice", "deck", deck)).Accepted);
            Assert.True((await bob.SubmitIntent(room, "bob", "deck", deck)).Accepted);
        }
        Assert.True((await alice.Ready(room, "alice", "ready")).Accepted);
        Assert.True((await bob.Ready(room, "bob", "ready")).Accepted);
        var resign = JsonSerializer.SerializeToElement(new { cmdType = CommandTypes.Surrender });
        var original = await alice.SubmitIntent(room, "alice", "finish", resign);
        Assert.True(original.Accepted);
        await alice.OnDisconnectedAsync(null);
        await bob.OnDisconnectedAsync(null);

        // The restart reads the journal before the old instance commits the rename.
        await fixture.RestartFromRecovery(room);
        Assert.True((await admin.AdminRename("bob", "robert")).Accepted);
        var retry = fixture.Connect("retry").Hub;
        Assert.True((await retry.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        var before = (fixture.Events.AllEventMessages.Count, fixture.Events.Snapshots.Count, fixture.Events.Prompts.Count);
        var receipt = await retry.SubmitIntent(room, "alice", "finish", resign);
        Assert.True(receipt.Accepted);
        Assert.Equal(original.ServerTick, receipt.ServerTick);
        Assert.Equal(before, (fixture.Events.AllEventMessages.Count, fixture.Events.Snapshots.Count, fixture.Events.Prompts.Count));
        Assert.Equal("robert", (await fixture.Ladder.GetMatchResultAsync(room, default))!.WinnerPlayerId);
        Assert.Equal(1, (await fixture.Ladder.GetPlayerMatchStatsAsync("robert", default)).Wins);
    }

    [Fact]
    public async Task RenamedFinishedMatchRetryKeepsCanonicalResultAndDoesNotRepublishOldNames()
    {
        const string roomId = "RENAMED-FINAL-ROOM";
        const string key = "rename-finished-retry-account-key";
        var accounts = new InMemoryPlayerIdentityStore();
        var identity = new PlayerIdentityService(accounts);
        foreach (var handle in new[] { "admin", "alice", "bob" })
            await identity.RegisterAsync(handle, key, default);
        var results = new InMemoryMatchResultStore();
        var journal = new RecordingMatchJournal();
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), journal);
        var connections = new PlayerConnections();
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Riftbound:Admin:Handles:0"] = "admin" }).Build();
        GameHub Connect(string handle, RecordingHubClients? clients = null) => CreateHub(
            clients ?? new RecordingHubClients(), new RecordingGroupManager(), handle, registry,
            configuration: config, playerIdentity: identity, playerIdentityStore: accounts,
            playerConnections: connections, matchResultStore: results);

        var admin = Connect("admin");
        var aliceClients = new RecordingHubClients();
        var alice = Connect("alice", aliceClients);
        var bobClients = new RecordingHubClients();
        var bob = Connect("bob", bobClients);
        Assert.True((await admin.SignIn("admin", key)).Authenticated);
        Assert.True((await alice.SignIn("alice", key)).Authenticated);
        Assert.True((await bob.SignIn("bob", key)).Authenticated);
        await registry.GetOrCreatePlayerRoomAsync(roomId, default);
        await alice.JoinRoom(roomId, "alice");
        await bob.JoinRoom(roomId, "bob");

        var catalog = await OfficialCardCatalog.LoadDefaultAsync(default);
        var deck = SubmitDeckJson(BuildValidDeck(catalog));
        Assert.True((await alice.SubmitIntent(roomId, "alice", "deck-alice", deck)).Accepted);
        Assert.True((await bob.SubmitIntent(roomId, "bob", "deck-bob", deck)).Accepted);
        Assert.True((await alice.Ready(roomId, "alice", "ready-alice")).Accepted);
        Assert.True((await bob.Ready(roomId, "bob", "ready-bob")).Accepted);

        var session = Assert.IsAssignableFrom<IMatchSession>(await registry.FindAsync(roomId, default));
        var first = session.SnapshotFor("alice").ActivePlayerId;
        var second = first == "alice" ? "bob" : "alice";
        var firstHub = first == "alice" ? alice : bob;
        var secondHub = second == "alice" ? alice : bob;
        Assert.True((await firstHub.SubmitIntent(roomId, first, "mulligan-first", MulliganJson([]))).Accepted);
        Assert.True((await secondHub.SubmitIntent(roomId, second, "mulligan-second", MulliganJson([]))).Accepted);

        var terminalPlayer = session.SnapshotFor("alice").ActivePlayerId;
        var terminalHub = terminalPlayer == "alice" ? alice : bob;
        var terminalClients = terminalPlayer == "alice" ? aliceClients : bobClients;
        terminalClients.GroupClient.AllEventMessages.Clear();
        var terminal = JsonDocument.Parse("""{"cmdType":"SURRENDER"}""").RootElement.Clone();
        var firstReceipt = await terminalHub.SubmitIntent(roomId, terminalPlayer, "terminal-retry", terminal);
        Assert.True(firstReceipt.Accepted, firstReceipt.Message);
        var beforeRename = await results.GetMatchResultAsync(roomId, default);
        Assert.NotNull(beforeRename);
        var winner = beforeRename.WinnerPlayerId!;
        var oldWinnerKey = winner == "alice" ? "alice" : "bob";
        var newWinnerName = winner == "alice" ? "alice-new" : "bob-new";

        Assert.True((await admin.AdminRename(oldWinnerKey, newWinnerName)).Accepted);
        terminalClients.GroupClient.AllEventMessages.Clear();
        var retryClients = new RecordingHubClients();
        var retryHub = CreateHub(retryClients, new RecordingGroupManager(),
            terminalPlayer == "alice" ? "alice" : "bob", registry,
            configuration: config, playerIdentity: identity, playerIdentityStore: accounts,
            playerConnections: connections, matchResultStore: results);
        Assert.True((await retryHub.SignIn(terminalPlayer, key)).Authenticated);
        var retry = await retryHub.SubmitIntent(roomId, terminalPlayer, "terminal-retry", terminal);
        Assert.True(retry.Accepted, retry.Message);
        Assert.Equal(JsonSerializer.Serialize(firstReceipt), JsonSerializer.Serialize(retry));
        Assert.Empty(retryClients.GroupClient.AllEventMessages);
        Assert.Empty(terminalClients.GroupClient.AllEventMessages);

        var final = await results.GetMatchResultAsync(roomId, default);
        Assert.Equal(newWinnerName, final!.WinnerPlayerId);
        Assert.Contains(final.Players, player => player.PlayerId == newWinnerName && player.Won);
        Assert.DoesNotContain(final.Players, player => player.PlayerId == oldWinnerKey);
        Assert.Equal(1, (await results.GetPlayerMatchStatsAsync(newWinnerName, default)).Wins);
        Assert.Equal(0, (await results.GetPlayerMatchStatsAsync(oldWinnerKey, default)).TotalMatches);
    }

    [Fact]
    public async Task AdminRenameToTheSameNormalizedHandleKeepsTheConnection()
    {
        const string key = "same-normalized-name-account-key";
        var accounts = new InMemoryPlayerIdentityStore();
        var identity = new PlayerIdentityService(accounts);
        await identity.RegisterAsync("admin", key, default);
        await identity.RegisterAsync("alice", key, default);
        var connections = new PlayerConnections();
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Riftbound:Admin:Handles:0"] = "admin" }).Build();
        var admin = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "admin", registry,
            configuration: configuration, playerIdentity: identity, playerIdentityStore: accounts);
        var playerClients = new RecordingHubClients();
        var player = CreateHub(playerClients, new RecordingGroupManager(), "alice", registry,
            playerIdentity: identity, playerConnections: connections);
        Assert.True((await admin.SignIn("admin", key)).Authenticated);
        Assert.True((await player.SignIn("alice", key)).Authenticated);

        Assert.Equal(nameof(PlayerIdentityStatus.InvalidHandle), (await admin.AdminRename("alice", "alice:2")).Status);
        Assert.True((await admin.AdminRename("Alice", " alice ")).Accepted);
        Assert.True(connections.IsRegisteredConnection("alice"));
        Assert.False(((TestHubCallerContext)player.Context).Aborted);
        Assert.True(connections.IsRegisteredConnection("alice"));
        Assert.True((await identity.SignInAsync("alice", key, default)).Authenticated);
    }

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
    public async Task RegisteredConnectionCanChangePasswordAndAddFriendWithoutSigningInAgain()
    {
        const string oldKey = "alice-account-key-1234";
        const string newKey = "alice-account-key-5678";
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        var connections = new PlayerConnections();
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var lobby = new SocialLobby(TimeProvider.System);
        var friends = new InMemorySocialStore();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Riftbound:Admin:Handles:0"] = "alice"
        }).Build();

        var alice = Connect("alice");
        var bob = Connect("bob");
        Assert.True((await alice.Register(" Alice ", oldKey)).Authenticated);
        Assert.True((await bob.Register("bob", "bob-account-key-1234")).Authenticated);
        Assert.True(connections.IsRegisteredConnection("alice"));
        Assert.Contains((await bob.ListOnlinePlayers()).Players, player => player.Handle == "alice" && player.Status == "LOBBY");
        Assert.True(alice.AmIAdmin());
        Assert.False(bob.AmIAdmin());
        Assert.True((await alice.ChangePassword(oldKey, newKey)).Accepted);
        Assert.True(await identity.VerifyAsync("alice", newKey, default));
        Assert.True((await alice.RequestFriend("bob")).Accepted);
        Assert.True((await bob.RespondFriend("alice", true)).Accepted);
        Assert.Equal("bob", Assert.Single((await alice.ListFriends()).Friends).Handle);

        GameHub Connect(string handle) =>
            CreateHub(new RecordingHubClients(), new RecordingGroupManager(), handle, registry, configuration: config,
                playerIdentity: identity, playerConnections: connections, socialLobby: lobby, socialStore: friends);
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
        Assert.Equal("账号已被封禁。", Assert.Single(adminEvents.GroupClient.KickedMessages).Reason);
        Assert.True(Assert.IsType<TestHubCallerContext>(player.Context).Aborted);
        Assert.False(connections.IsRegisteredConnection("alice-connection"));
        Assert.Equal(PlayerIdentityStatus.Banned, (await new PlayerIdentityService(identityStore).SignInAsync("alice", key, default)).Status);
        Assert.Equal(PlayerIdentityStatus.Banned, (await new PlayerIdentityService(identityStore).AuthenticateAsync("alice", key, default)).Status);
        await player.JoinRoom("banned-room", "alice");
        Assert.Empty(clientEvents.CallerClient.JoinedMessages);
        Assert.True((await admin.AdminUnban("alice")).Accepted);
        Assert.True((await new PlayerIdentityService(identityStore).SignInAsync("alice", key, default)).Authenticated);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public async Task LobbyReportRequiresAuthenticationAndAppearsWithoutRoomContext(string? roomId)
    {
        var accounts = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        var reports = new InMemoryIssueReportStore();
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Riftbound:Admin:Handles:0"] = "admin" }).Build();
        GameHub Connect(string id) => CreateHub(new RecordingHubClients(), new RecordingGroupManager(), id,
            registry, configuration: config, playerIdentity: accounts, issueReports: reports);

        var player = Connect("player");
        Assert.Equal(ErrorCodes.AuthenticationRequired,
            (await player.ReportIssue(roomId, "feedback", "before login", "v1")).ErrorCode);
        Assert.True((await player.Register("alice", Guid.NewGuid().ToString("N"))).Authenticated);
        Assert.Equal(ErrorCodes.InvalidPayload, (await player.ReportIssue(roomId, "", "text", "v1")).ErrorCode);
        Assert.Equal(ErrorCodes.InvalidPayload, (await player.ReportIssue(roomId, "blank", "   ", "v1")).ErrorCode);
        var text = new string('字', 499) + "😀";
        Assert.Equal(ErrorCodes.InvalidPayload, (await player.ReportIssue(roomId, "long", text + "!", "v1")).ErrorCode);
        var receipt = await player.ReportIssue(roomId, "feedback", $" {text} ", " v1 ");
        Assert.True(receipt.Accepted);
        Assert.Equal(receipt, await player.ReportIssue(roomId, "feedback", "retry", "v2"));
        Assert.Equal(0, registry.ActiveCount);
        var id = Assert.IsType<long>(receipt.ReportId);
        Assert.Null((await reports.GetAsync(id, default))!.PromptJson);

        var admin = Connect("admin");
        Assert.True((await admin.Register("admin", Guid.NewGuid().ToString("N"))).Authenticated);
        var summary = Assert.Single((await admin.AdminListReports(true)).Value!);
        Assert.Equal(id, summary.Id);
        Assert.Equal("alice", summary.Reporter);
        Assert.Equal(text, summary.Text);
        Assert.Equal("v1", summary.ClientVersion);
        Assert.Null(summary.RoomId);
        Assert.Null(summary.EventSequence);
        Assert.Null(summary.Prompt);
        Assert.Equal(summary, Assert.Single((await admin.AdminListReportsPage(false, 0, 1)).Value!));
        Assert.Equal(summary, (await admin.AdminGetReport(id)).Value);
    }

    [Fact]
    public async Task LobbyReportsShareRoomLimitAndRetryReceiptsWithoutCapturingAJoinedRoom()
    {
        var reports = new InMemoryIssueReportStore();
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var player = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "player", registry,
            playerIdentity: new PlayerIdentityService(new InMemoryPlayerIdentityStore()), issueReports: reports);
        Assert.True((await player.Register("alice", Guid.NewGuid().ToString("N"))).Authenticated);
        await registry.GetOrCreatePlayerRoomAsync("report-room", default);
        await player.JoinRoom("report-room", "alice");
        var room = await player.ReportIssue("report-room", "room", "in game", "v1");
        Assert.True(room.Accepted);
        var stored = await reports.GetAsync(room.ReportId!.Value, default);
        Assert.Equal("REPORT-ROOM", stored!.RoomId);
        Assert.NotNull(stored.EventSequence);
        Assert.NotNull(stored.PromptJson);

        for (var i = 1; i <= 9; i++)
            Assert.True((await player.ReportIssue("", $"lobby-{i}", "in lobby", "v1")).Accepted);
        var lobby = await reports.FindByClientIdAsync("alice", "lobby-1", default);
        Assert.NotNull(lobby);
        Assert.Null(lobby.RoomId);
        Assert.Null(lobby.EventSequence);
        Assert.Null(lobby.PromptJson);
        Assert.Equal(ErrorCodes.RateLimited, (await player.ReportIssue("", "extra", "extra", "v1")).ErrorCode);
        Assert.Equal(ErrorCodes.RateLimited, (await player.ReportIssue("report-room", "another", "extra", "v1")).ErrorCode);
        Assert.Equal(room, await player.ReportIssue(null, "room", "retry", "v2"));
        Assert.Equal(lobby.Id, (await player.ReportIssue(null, "lobby-1", "retry", "v2")).ReportId);
        Assert.Equal(10, (await reports.ListAsync(false, 0, 50, default)).Count);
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
        await registry.GetOrCreatePlayerRoomAsync("report-room", default);
        await alice.JoinRoom("report-room", "alice");
        Assert.Equal(ErrorCodes.PlayerNotInRoom, (await bob.ReportIssue("report-room", "bob-report", "text", "v1")).ErrorCode);
        var first = await alice.ReportIssue("report-room", "report-1", "  unexpected state  ", "web-1");
        var retry = await alice.ReportIssue("report-room", "report-1", "duplicate text", "web-2");
        Assert.True(first.Accepted);
        Assert.Equal(first.ReportId, retry.ReportId);
        var report = Assert.Single(await reports.ListAsync(false, 0, 50, default));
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
    public async Task AdminRenameMovesFriendshipsRequestsAndMessageReceiptsInMemory()
    {
        const string key = "rename-social-account-key";
        const string oldName = "alice";
        const string newName = "zara";
        var identityStore = new InMemoryPlayerIdentityStore();
        var identity = new PlayerIdentityService(identityStore);
        foreach (var handle in new[] { "admin", oldName, "bob", "charlie", "dana" })
            await identity.RegisterAsync(handle, key, default);
        var store = new InMemorySocialStore();
        var connections = new PlayerConnections();
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Riftbound:Admin:Handles:0"] = "admin" }).Build();
        var lobby = new SocialLobby(TimeProvider.System);
        var admin = Connect("admin");
        var alice = Connect(oldName);
        var bob = Connect("bob");
        foreach (var (hub, handle) in new[] { (admin, "admin"), (alice, oldName), (bob, "bob") })
            Assert.True((await hub.SignIn(handle, key)).Authenticated);

        var sentAt = DateTimeOffset.UnixEpoch;
        await store.RequestFriendAsync(oldName, "bob", sentAt, default);
        await store.RespondFriendAsync("bob", oldName, true, default);
        await store.RequestFriendAsync("charlie", oldName, sentAt, default);
        await store.RequestFriendAsync(oldName, "dana", sentAt, default);
        var outgoing = await alice.SendDirectMessage("bob", "outgoing", "one");
        Assert.True(outgoing.Accepted);
        Assert.True((await bob.MarkDirectMessagesRead(oldName)).Accepted);
        var incoming = await bob.SendDirectMessage(oldName, "incoming", "two");
        Assert.True(incoming.Accepted);

        Assert.True((await admin.AdminRename(oldName, newName)).Accepted);
        Assert.Equal(ErrorCodes.AccountRequired, (await alice.SendDirectMessage("bob", "after", "old")).ErrorCode);
        var renamed = Connect(newName);
        Assert.True((await renamed.SignIn(newName, key)).Authenticated);
        Assert.Equal(newName, Assert.Single((await bob.ListFriends()).Friends).Handle);
        Assert.Equal(0, Assert.Single((await bob.ListFriends()).Friends).Unread);
        Assert.Equal(1, Assert.Single((await renamed.ListFriends()).Friends).Unread);
        var requests = await renamed.ListFriendRequests();
        Assert.Equal(new FriendRequestDto("charlie", sentAt), Assert.Single(requests.Incoming));
        Assert.Equal(new FriendRequestDto("dana", sentAt), Assert.Single(requests.Outgoing));
        Assert.Equal(newName, Assert.Single((await store.ListFriendRequestsAsync("charlie", default)).Outgoing).Handle);
        Assert.Equal(newName, Assert.Single((await store.ListFriendRequestsAsync("dana", default)).Incoming).Handle);

        var history = (await renamed.GetDirectMessages("bob", null, 50)).Messages;
        Assert.Collection(history,
            message => Assert.Equal((incoming.MessageId, "bob", newName, "two"), ((long?)message.MessageId, message.From, message.To, message.Text)),
            message => Assert.Equal((outgoing.MessageId, newName, "bob", "one"), ((long?)message.MessageId, message.From, message.To, message.Text)));
        Assert.Equal(outgoing, await renamed.SendDirectMessage("bob", "outgoing", "retry"));
        Assert.Equal(incoming, await bob.SendDirectMessage(newName, "incoming", "retry"));
        Assert.Empty(await store.ListFriendsAsync(oldName, default));
        Assert.Empty((await store.GetDirectMessagesAsync("bob", oldName, null, 50, default)).Messages);

        GameHub Connect(string handle) => CreateHub(new RecordingHubClients(), new RecordingGroupManager(), handle, registry,
            configuration: config, playerIdentity: identity, playerIdentityStore: identityStore, playerConnections: connections,
            socialLobby: lobby, socialStore: store);
    }

    [Fact]
    public async Task AdminReportDetailContainsOnlyTheReportersLiveMulliganPrompt()
    {
        const string roomId = "report-mulligan";
        const string accountKey = "mulligan-report-account-key";
        var identityStore = new InMemoryPlayerIdentityStore();
        var identities = new PlayerIdentityService(identityStore);
        foreach (var handle in new[] { "admin", "alice", "bob" })
            await identities.RegisterAsync(handle, accountKey, default);

        var journal = new RecordingMatchJournal();
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), journal);
        var reports = new InMemoryIssueReportStore();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Riftbound:Admin:Handles:0"] = "admin"
        }).Build();
        var admin = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "admin", registry,
            configuration: configuration, playerIdentity: identities, playerIdentityStore: identityStore, issueReports: reports);
        var alice = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "alice", registry,
            playerIdentity: identities, issueReports: reports);
        var bobClients = new RecordingHubClients();
        var bob = CreateHub(bobClients, new RecordingGroupManager(), "bob", registry,
            playerIdentity: identities, issueReports: reports);
        await admin.SignIn("admin", accountKey);
        await alice.SignIn("alice", accountKey);
        await bob.SignIn("bob", accountKey);
        await registry.GetOrCreatePlayerRoomAsync(roomId, default);
        await alice.JoinRoom(roomId, "alice");
        await bob.JoinRoom(roomId, "bob");

        var deck = SubmitDeckJson(BuildValidDeck(await OfficialCardCatalog.LoadDefaultAsync(default)));
        Assert.True((await alice.SubmitIntent(roomId, "alice", "deck-alice", deck)).Accepted);
        Assert.True((await bob.SubmitIntent(roomId, "bob", "deck-bob", deck)).Accepted);
        Assert.True((await alice.Ready(roomId, "alice", "ready-alice")).Accepted);
        bobClients.GroupClient.Snapshots.Clear();
        bobClients.GroupClient.Prompts.Clear();
        Assert.True((await bob.Ready(roomId, "bob", "ready-bob")).Accepted);

        var active = SnapshotFor(bobClients, "alice").ActivePlayerId;
        var opponent = active == "alice" ? "bob" : "alice";
        var reporter = active == "alice" ? alice : bob;
        var otherPlayer = active == "alice" ? bob : alice;
        var ownSnapshot = SnapshotFor(bobClients, active);
        Assert.Equal(MatchPhases.Mulligan, ownSnapshot.Timing["phase"]);
        var ownHand = StringList(ZoneView(PlayerView(ownSnapshot, active))["hand"]);
        var state = journal.Entries[^1].AuthoritativeState;

        var submitted = await reporter.ReportIssue(roomId, "client-report", "unexpected mulligan", "v1");
        Assert.True(submitted.Accepted);
        var id = Assert.IsType<long>(submitted.ReportId);
        var summary = Assert.Single((await admin.AdminListReports(true)).Value!);
        Assert.Equal(id, summary.Id);
        Assert.Equal(journal.Entries[^1].CompletedEventSequence, summary.EventSequence);
        Assert.Null(summary.Prompt);
        Assert.Equal(ErrorCodes.AdminOnly, (await reporter.AdminGetReport(id)).ErrorCode);
        Assert.Equal(ErrorCodes.AdminOnly, (await otherPlayer.AdminGetReport(id)).ErrorCode);
        Assert.Equal(ErrorCodes.AdminOnly, (await otherPlayer.AdminListReportsPage(true, 0, 1)).ErrorCode);

        var detail = (await admin.AdminGetReport(id)).Value!.Prompt!.Value;
        var wireOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        wireOptions.Converters.Add(new JsonStringEnumConverter());
        PromptWireProjection.Configure(wireOptions);
        var expected = JsonSerializer.SerializeToElement(PromptFor(bobClients, active), wireOptions);
        Assert.True(JsonElement.DeepEquals(expected, detail));

        // The candidates reuse the reporter's visible hand IDs. No hidden zone enters the report.
        var mulligan = Assert.Single(detail.GetProperty("candidates").EnumerateArray(),
            candidate => candidate.GetProperty("action").GetString() == "MULLIGAN");
        Assert.NotEmpty(ownHand);
        Assert.Equal(ownHand, mulligan.GetProperty("sources").EnumerateArray().Select(source => source.GetProperty("id").GetString()));
        var json = detail.GetRawText();
        foreach (var hidden in state.PlayerZones[opponent].Hand.Concat(state.PlayerZones.Values
            .SelectMany(zones => zones.MainDeck.Concat(zones.RuneDeck))))
            Assert.DoesNotContain(JsonSerializer.Serialize(hidden), json, StringComparison.Ordinal);

        Assert.True((await admin.AdminResolveReport(id, "reviewed")).Accepted);
        Assert.Empty((await admin.AdminListReports(true)).Value!);
        Assert.True(Assert.Single((await admin.AdminListReports(false)).Value!).Resolved);
    }

    [Fact]
    public async Task AdminReportPromptStaysPrivateForSeatedAdminUntilTheWholeSeriesEnds()
    {
        var run = await CityRun.Create(OpeningRules.Standard, practice: false, bestOf: 3);
        var roomId = run.State.RoomId;
        var reports = new InMemoryIssueReportStore();
        var reporter = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "reporter", run.Registry,
            authenticatedHandle: "alice", issueReports: reports);
        await reporter.JoinRoom(roomId, "alice");
        var (deck, reserve) = await CityDeck();
        await ChooseCitySeriesOrder(run, "alice");
        foreach (var player in new[] { "alice", run.Other })
        {
            await run.Act(player, CityCommand(deck, reserve));
            await run.Act(player, new ChooseSeriesBattlefieldCommand(deck.Battlefields[0]));
        }
        await run.Act("alice", new ReadyCommand());
        await run.Act(run.Other, new ReadyCommand());

        var hand = run.State.PlayerZones["alice"].Hand.ToArray();
        Assert.NotEmpty(hand);
        var submitted = await reporter.ReportIssue(roomId, "report", "unexpected mulligan", "v1");
        Assert.True(submitted.Accepted, submitted.Message);
        var id = Assert.IsType<long>(submitted.ReportId);
        var savedPrompt = Assert.IsType<string>((await reports.GetAsync(id, default))!.PromptJson);
        foreach (var card in hand)
            Assert.Contains(JsonSerializer.Serialize(card), savedPrompt, StringComparison.Ordinal);

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Riftbound:Admin:Handles:0"] = run.Other,
            ["Riftbound:Admin:Handles:1"] = "alice"
        }).Build();
        var identities = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        var key = Guid.NewGuid().ToString("N");
        await identities.RegisterAsync(run.Other, key, default);
        var admin = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "admin", run.Registry,
            configuration: configuration, playerIdentity: identities, issueReports: reports);
        Assert.True((await admin.SignIn(run.Other, key)).Authenticated);

        async Task AssertHidden(GameHub viewer)
        {
            var result = await viewer.AdminGetReport(id);
            Assert.True(result.Success);
            Assert.Equal("unexpected mulligan", result.Value!.Text);
            Assert.Null(result.Value.Prompt);
            var json = JsonSerializer.Serialize(result, JsonSerializerOptions.Web);
            foreach (var card in hand)
                Assert.DoesNotContain(JsonSerializer.Serialize(card), json, StringComparison.Ordinal);
        }

        await AssertHidden(admin);
        await identities.RegisterAsync("alice", key, default);
        var owner = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "owner", run.Registry,
            configuration: configuration, playerIdentity: identities, issueReports: reports);
        Assert.True((await owner.SignIn("alice", key)).Authenticated);
        Assert.Equal(savedPrompt, (await owner.AdminGetReport(id)).Value!.Prompt!.Value.GetRawText());

        Assert.True((await admin.AdminResolveReport(id, "reviewed")).Accepted);
        await AssertHidden(admin);

        var store = new CleanupStore();
        await store.CreateResumeBaselineAsync(run.State, default);
        var cold = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var restarted = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "restarted", cold,
            configuration: configuration, playerIdentity: identities, developmentMatchStore: store, issueReports: reports);
        Assert.True((await restarted.SignIn(run.Other, key)).Authenticated);
        await AssertHidden(restarted);
        Assert.Equal(0, cold.ActiveCount);
        Assert.True(await store.DeleteUnfinishedAsync(roomId, null, default));
        Assert.NotNull((await restarted.AdminGetReport(id)).Value!.Prompt);

        await run.Act(run.Other, new SurrenderCommand());
        await AssertHidden(admin);
        await ChooseCitySeriesOrder(run, "alice");
        foreach (var player in new[] { "alice", run.Other })
            await run.Act(player, new ChooseSeriesBattlefieldCommand(deck.Battlefields[1]));
        Assert.Equal(reserve, run.Live.SnapshotFor("alice").OpeningSetup!.Sideboard);
        await AssertHidden(admin);
        await run.Act("alice", new ReadyCommand());
        await run.Act(run.Other, new ReadyCommand());

        var (setup, session, baseline) = await ResumeSavedMatch(run.State, run.Journal);
        Assert.NotEqual(roomId, baseline.RoomId);
        var resumed = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "resumed", setup.Registry,
            configuration: configuration, playerIdentity: identities, issueReports: reports);
        Assert.True((await resumed.SignIn(run.Other, key)).Authenticated);
        await AssertHidden(resumed);
        var ended = await SubmitResumeCommand(session, run.Journal, run.Other, new SurrenderCommand());
        Assert.Equal(MatchStatuses.Finished, ended.State.Status);
        var detail = (await resumed.AdminGetReport(id)).Value!;
        Assert.Equal("reviewed", detail.Resolution);
        Assert.Equal(savedPrompt, detail.Prompt!.Value.GetRawText());
    }

    [Fact]
    public async Task FailedSnapshotAndReconnectDoNotTakeTheOnlyRoomSlot()
    {
        InMemoryMatchSessionRegistry registry = null!;
        registry = new(new PlaceholderRuleEngine(), NoopMatchJournal.Instance, NoopMatchRecoveryStore.Instance,
            NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, canCreateSession: () => registry.ActiveCount == 0);
        var clients = new RecordingHubClients();
        var groups = new RecordingGroupManager();
        var hub = CreateHub(clients, groups, "alice", registry, authenticatedHandle: "alice");

        await hub.RequestSnapshot("missing-snapshot", "alice");
        await hub.Reconnect("missing-reconnect", "alice", "some-token");
        Assert.Equal(2, clients.CallerClient.Errors.Count);
        Assert.All(clients.CallerClient.Errors, message =>
            Assert.Equal(ErrorCodes.MatchNotFound, Assert.IsType<ErrorDto>(message.Payload).Code));
        Assert.Empty(groups.Added);
        Assert.Empty(await registry.ListAdminMatchesAsync(default));

        await registry.GetOrCreatePlayerRoomAsync("real-room", default);
        await hub.JoinRoom("real-room", "alice");
        var seat = Assert.IsType<PlayerSessionDto>(Assert.Single(clients.CallerClient.JoinedMessages).Payload);
        await hub.Reconnect("real-room", "alice", seat.ReconnectToken);
        Assert.Equal(2, clients.CallerClient.JoinedMessages.Count);
        Assert.Equal(1, registry.ActiveCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AdminRenameAndSeatAdmissionSerialize(bool renameFirst)
    {
        const string accountKey = "rename-race-account-key";
        var identityStore = new InMemoryPlayerIdentityStore();
        var identities = new PlayerIdentityService(identityStore);
        await identities.RegisterAsync("admin", accountKey, default);
        await identities.RegisterAsync("alice", accountKey, default);
        var pause = new PausedStoreOperation();
        IMatchJournal journal = renameFirst ? NoopMatchJournal.Instance : new PausedSeatJournal(pause);
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), journal);
        var connections = new PlayerConnections();
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Riftbound:Admin:Handles:0"] = "admin" }).Build();
        var admin = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "admin", registry,
            configuration: config, playerIdentity: identities, playerIdentityStore: identityStore, playerConnections: connections,
            matchResultStore: renameFirst ? new PausedResultRename(pause) : null);
        var aliceClients = new RecordingHubClients();
        var alice = CreateHub(aliceClients, new RecordingGroupManager(), "alice", registry,
            playerIdentity: identities, playerConnections: connections);
        await admin.SignIn("admin", accountKey);
        await alice.SignIn("alice", accountKey);

        var destination = await registry.GetOrCreatePlayerRoomAsync("rename-race", default);
        Task<PasswordChangeResult> rename;
        Task join;
        try
        {
            if (renameFirst)
            {
                rename = admin.AdminRename("alice", "renamed");
                await pause.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                join = alice.JoinRoom("rename-race", "alice");
                Assert.False(join.IsCompleted);
            }
            else
            {
                join = alice.JoinRoom("rename-race", "alice");
                await pause.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                rename = admin.AdminRename("alice", "renamed");
                Assert.False(rename.IsCompleted);
            }
        }
        finally { pause.Continue.TrySetResult(); }

        var result = await rename;
        await join;
        if (renameFirst)
        {
            Assert.True(result.Accepted);
            Assert.Equal(ErrorCodes.AuthenticationRequired, Assert.IsType<ErrorDto>(Assert.Single(aliceClients.CallerClient.Errors).Payload).Code);
            Assert.Empty(destination.Players);
        }
        else
        {
            Assert.Equal(ErrorCodes.PlayerInMatch, result.Status);
            Assert.Single(aliceClients.CallerClient.JoinedMessages);
            Assert.NotNull(await identityStore.FindAsync("alice", default));
        }
    }

    private sealed class PausedStoreOperation
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask WaitAsync(CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Continue.Task.WaitAsync(cancellationToken);
        }
    }

    private sealed class PausedSeatJournal(PausedStoreOperation pause) : IMatchJournal
    {
        public ValueTask RecordAsync(MatchJournalEntry entry, CancellationToken cancellationToken) => pause.WaitAsync(cancellationToken);
    }

    private sealed class PausedResultRename(PausedStoreOperation pause) : IMatchResultStore
    {
        public ValueTask RenamePlayerAsync(string oldPlayerId, string newPlayerId, CancellationToken cancellationToken) =>
            pause.WaitAsync(cancellationToken);

        public ValueTask RecordMatchResultAsync(MatchResultRecord result, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<MatchResultRecord?> GetMatchResultAsync(string roomId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<PlayerMatchStatsRecord> GetPlayerMatchStatsAsync(string playerId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<IReadOnlyList<PlayerLeaderboardEntryRecord>> ListLeaderboardAsync(int limit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<IReadOnlyList<MatchResultRecord>> ListMatchResultsForPlayerAsync(string playerId, int limit,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    [Fact]
    public async Task AdminCloseWaitsForRoomGroupMembershipAndRejectsLaterJoins()
    {
        const string key = "close-after-room-group-key";
        const string roomId = "CLOSE-ORDER";
        var accounts = new InMemoryPlayerIdentityStore();
        var identity = new PlayerIdentityService(accounts);
        await identity.RegisterAsync("admin", key, default);
        await identity.RegisterAsync("alice", key, default);
        var registry = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Riftbound:Admin:Handles:0"] = "admin" }).Build();
        var pause = new PausedStoreOperation();
        var groups = new RecordingGroupManager((group, token) =>
            group == "room:" + roomId ? pause.WaitAsync(token).AsTask() : Task.CompletedTask);
        var aliceClients = new RecordingHubClients();
        var alice = CreateHub(aliceClients, groups, "alice", registry, playerIdentity: identity);
        var adminClients = new RecordingHubClients(group =>
            groups.Added.Contains(("alice", group)) ? aliceClients.CallerClient : new RecordingGameClient());
        var admin = CreateHub(adminClients, new RecordingGroupManager(), "admin", registry,
            configuration: configuration, playerIdentity: identity, playerIdentityStore: accounts);
        await alice.SignIn("alice", key);
        await admin.SignIn("admin", key);

        await registry.GetOrCreatePlayerRoomAsync(roomId, default);
        var join = alice.JoinRoom(roomId, "alice");
        Task<PasswordChangeResult> close;
        try
        {
            await pause.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            close = admin.AdminEndMatch(roomId);
            Assert.False(close.IsCompleted);
        }
        finally { pause.Continue.TrySetResult(); }

        await join.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True((await close.WaitAsync(TimeSpan.FromSeconds(5))).Accepted);
        Assert.Single(aliceClients.CallerClient.JoinedMessages);
        Assert.Equal(roomId.ToUpperInvariant(), Assert.Single(aliceClients.CallerClient.RoomClosedMessages).RoomId);
        await alice.JoinRoom(roomId, "alice");
        Assert.Single(aliceClients.CallerClient.JoinedMessages);
        Assert.Equal(ErrorCodes.MatchNotFound, Assert.IsType<ErrorDto>(Assert.Single(aliceClients.CallerClient.Errors).Payload).Code);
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
        await registry.GetOrCreatePlayerRoomAsync("CLOSE-ME", default);
        await alice.JoinRoom("CLOSE-ME", "alice");
        await bob.JoinRoom("CLOSE-ME", "bob");
        var room = Assert.IsAssignableFrom<IMatchSession>(await registry.FindAsync("CLOSE-ME", default));

        Assert.True((await admin.AdminEndMatch("CLOSE-ME")).Accepted);
        Assert.Equal(new RoomClosedDto("CLOSE-ME", "管理员结束了这局"),
            Assert.Single(adminClients.GroupClient.RoomClosedMessages));
        Assert.False(room.IsUnfinished);
        Assert.Equal(0, registry.ActiveCount);
        Assert.Null(await results.GetMatchResultAsync("CLOSE-ME", default));
        Assert.Equal(0, await registry.ReleasePersistedRoomIdsAsync(default));
        var rejected = await Assert.ThrowsAsync<MatchSessionException>(
            () => registry.GetOrCreateAsync("CLOSE-ME", default).AsTask());
        Assert.Equal(ErrorCodes.MatchNotFound, rejected.Code);
    }

}
