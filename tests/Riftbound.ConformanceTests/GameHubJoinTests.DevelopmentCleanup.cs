using System.Text.Json;
using System.Data.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Riftbound.Api;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Fact]
    public async Task UnfinishedListReturnsOnlyTheOrdinaryRoomWithoutRestoringTheTournament()
    {
        var journal = new TournamentRoomJournal();
        var tournament = await CreateTournamentRoom(false, journal);
        var table = journal.Entries[^1].AuthoritativeState;
        var registry = await RecoverTournamentRegistry(journal.Entries, journal);
        var player = tournament.Session.Players[0];
        await tournament.Registry.CreatePlayerRoomAsync("ORDINARY", player, null, default);
        var ordinary = journal.Entries[^1].AuthoritativeState;
        await registry.CreateDevelopmentResumeAsync(ordinary.RoomId, ordinary, default);

        var setup = new CleanupFixture();
        await setup.Identity.RegisterAsync(player, CleanupFixture.AliceKey, default);
        foreach (var state in new[] { table, ordinary })
            setup.Store.Matches.Add(state.RoomId, new(state.RoomId, state.Status, DateTimeOffset.UtcNow, state,
                state.Seats.Select(seat => new DevelopmentMatchPlayer(seat.Key, seat.Value)).ToArray(), null)
                { UsesCurrentRuleInputs = true });
        using var services = setup.Services();
        var result = await DevelopmentMatchEndpoints.ListAsync(player, Request(CleanupFixture.AliceKey),
            new CleanupEnvironment(Environments.Production), ResumeConfiguration(), setup.Identity, services, registry, default);
        var listed = Assert.Single(Assert.IsType<List<DevelopmentMatchListItem>>(
            Assert.IsAssignableFrom<IValueHttpResult>(result).Value));
        Assert.Equal(ordinary.RoomId, listed.RoomId);
        Assert.True(listed.CanRecoverDirectly);
        Assert.Null(await registry.FindAsync(table.RoomId, default));
    }

    [Fact]
    public async Task AdminCloseLeavesLobbyAvailableWhileDeletionWaitsForStorage()
    {
        const string key = "admin-close-account-key";
        const string roomId = "CLOSE-WITH-STORAGE";
        var setup = new CleanupFixture();
        var accounts = new InMemoryPlayerIdentityStore();
        var identity = new PlayerIdentityService(accounts);
        var lobby = new SocialLobby(TimeProvider.System);
        var chat = new LobbyChat(TimeProvider.System);
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Riftbound:Admin:Handles:0"] = "admin" }).Build();
        var admin = Connect("admin");
        var alice = Connect("alice");
        await identity.RegisterAsync("admin", key, default);
        await identity.RegisterAsync("alice", key, default);
        await admin.SignIn("admin", key);
        await alice.SignIn("alice", key);
        await setup.Registry.GetOrCreatePlayerRoomAsync(roomId, default);
        await alice.JoinRoom(roomId, "alice");
        setup.Store.Matches.Add(roomId, Candidate(roomId, DateTimeOffset.UtcNow));

        var pause = new PausedStoreOperation();
        setup.Store.BeforeDelete = pause.WaitAsync;
        var closing = admin.AdminEndMatch(roomId);
        try
        {
            await pause.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var receipt = await alice.SendLobbyChat("while-closing", "still here").WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(receipt.Accepted);
        }
        finally { pause.Continue.TrySetResult(); }
        Assert.True((await closing).Accepted);

        // A room left over from a failed join may exist only in memory.
        await setup.Registry.GetOrCreateAsync("EMPTY-LEGACY-ROOM", default);
        Assert.True((await admin.AdminEndMatch("EMPTY-LEGACY-ROOM")).Accepted);
        Assert.Equal(0, setup.Registry.ActiveCount);

        GameHub Connect(string handle) =>
            new(setup.Registry, configuration: config, playerIdentity: identity, playerIdentityStore: accounts,
                playerConnections: setup.Connections, developmentMatchStore: setup.Store, socialLobby: lobby, lobbyChat: chat)
            {
                Context = new TestHubCallerContext(handle, null),
                Clients = new RecordingHubClients(),
                Groups = new RecordingGroupManager()
            };
    }

    [Fact]
    public async Task DevelopmentCleanupRemovesOnlyEligibleRooms()
    {
        var now = DateTimeOffset.UnixEpoch.AddDays(10);
        var setup = new CleanupFixture();
        var journal = new RecordingMatchJournal();
        var sealedRoom = new MatchSession("reusable", setup.Engine, journal, NoopMatchPlayerStore.Instance,
            MatchSessionOptions.ForSealed("OGN"));
        await sealedRoom.EnsurePlayerAsync("alice", default);
        await sealedRoom.EnsurePlayerAsync("bob", default);
        var sealedState = journal.Entries[^1].AuthoritativeState;
        var candidates = new[]
        {
            Candidate("empty", now.AddHours(-1).AddTicks(-1), seating: true, seats: 1),
            Candidate("empty-boundary", now.AddHours(-1), seating: true, seats: 1),
            Candidate("two-seats", now.AddHours(-2), seating: true),
            Candidate("stale", now.AddDays(-3).AddTicks(-1)),
            Candidate("stale-boundary", now.AddDays(-3)),
            Candidate("old-missing", now, current: false) with { ResumeError = "SNAPSHOT_MISSING" },
            Candidate("old-invalid", now, current: false) with { ResumeError = "SNAPSHOT_INCOMPATIBLE" },
            Candidate("old-usable", now, current: false) with { State = new MatchState("old-usable", 0, 1, "alice",
                new Dictionary<string, string> { ["alice"] = "P1", ["bob"] = "P2" }) },
            Candidate("current-invalid", now) with { ResumeError = "SNAPSHOT_INCOMPATIBLE" },
            Candidate("reusable", now, current: false) with { State = sealedState, ResumeError = "SNAPSHOT_INCOMPATIBLE" },
            Candidate("stale-reusable", now.AddDays(-4), current: false) with
                { State = sealedState with { RoomId = "stale-reusable" }, ResumeError = "SNAPSHOT_INCOMPATIBLE" },
            Candidate("incomplete-pools", now, current: false) with
                { State = sealedState with { RoomId = "incomplete-pools", PlayerSealedPools = null },
                    ResumeError = "SNAPSHOT_INCOMPATIBLE" },
            Candidate("finished", now.AddDays(-4)) with { Status = MatchStatuses.Finished },
            Candidate("with-result", now.AddDays(-4)),
            Candidate("online", now.AddDays(-4))
        };
        foreach (var candidate in candidates) setup.Store.Matches.Add(candidate.RoomId, candidate);
        setup.Store.ResultRooms.Add("with-result");
        await setup.Registry.GetOrCreateAsync("online", default);
        setup.Connections.Register("online-connection", "alice");
        Assert.True(setup.Connections.TryEnterRoom("online-connection", "alice", "online"));

        await setup.Cleanup.CleanAsync(now, default);

        Assert.Equal(new[] { "empty", "incomplete-pools", "old-invalid", "old-missing", "stale", "stale-reusable" },
            setup.Store.Removed.Order(StringComparer.Ordinal));
        Assert.NotNull(await setup.Registry.FindAsync("online", default));
    }

    [Fact]
    public async Task DevelopmentRemoveRejectsInvalidRequestsAndEvictsAnOfflineRoom()
    {
        var setup = new CleanupFixture();
        await setup.RegisterPlayersAsync();
        var room = Candidate("target", DateTimeOffset.UtcNow);
        setup.Store.Matches.Add(room.RoomId, room);
        setup.Store.Matches.Add("finished", room with { RoomId = "finished", Status = MatchStatuses.Finished });
        setup.Store.Matches.Add("with-result", room with { RoomId = "with-result" });
        setup.Store.ResultRooms.Add("with-result");
        using var services = setup.Services();
        var session = await setup.Registry.GetOrCreatePlayerRoomAsync("target", default);
        await session.EnsurePlayerAsync("alice", default);

        var listedInProduction = await DevelopmentMatchEndpoints.ListAsync("alice", Request(CleanupFixture.AliceKey),
            new CleanupEnvironment(Environments.Production), ResumeConfiguration(), setup.Identity, services,
            setup.Registry, default);
        Assert.Equal(200, Assert.IsAssignableFrom<IStatusCodeHttpResult>(listedInProduction).StatusCode);

        CheckError(await Remove("target", "alice", CleanupFixture.BobKey), 401, ErrorCodes.AuthenticationRequired);
        CheckError(await Remove("RB-BAD/ROOM"), 400, ErrorCodes.InvalidPayload);
        CheckError(await Remove("target", "visitor", CleanupFixture.VisitorKey), 403, "NOT_A_PARTICIPANT");
        CheckError(await Remove("finished"), 404, ErrorCodes.MatchNotFound);
        CheckError(await Remove("with-result"), 404, ErrorCodes.MatchNotFound);
        Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(
            await Remove("target", environment: Environments.Production, enabled: false)).StatusCode);

        setup.Connections.Register("alice-connection", "alice");
        Assert.True(setup.Connections.TryEnterRoom("alice-connection", "alice", "target"));
        CheckError(await Remove("target"), 409, ErrorCodes.MatchInUse);
        Assert.Same(session, await setup.Registry.FindAsync("target", default));
        setup.Connections.Disconnect("alice-connection");

        Assert.Equal(204, Assert.IsAssignableFrom<IStatusCodeHttpResult>(
            await Remove("target", environment: Environments.Production)).StatusCode);
        Assert.Null(await setup.Registry.FindAsync("target", default));
        var retired = await Assert.ThrowsAsync<MatchSessionException>(
            () => session.EnsurePlayerAsync("bob", default).AsTask());
        Assert.Equal(ErrorCodes.MatchNotFound, retired.Code);
        Assert.Empty(await setup.Store.ListUnfinishedForPlayerAsync("alice", default));
        Assert.Empty(await setup.Store.ListUnfinishedForPlayerAsync("bob", default));
        Assert.Equal(2, setup.Store.Matches.Count);

        var clients = new RecordingHubClients();
        setup.Connections.Register("late-join", "bob");
        var hub = CreateHub(clients, new RecordingGroupManager(), "late-join", setup.Registry,
            playerConnections: setup.Connections, authenticatedHandle: "bob");
        await hub.JoinRoom("TARGET", "bob");
        Assert.Empty(clients.CallerClient.JoinedMessages);
        var error = Assert.IsType<ErrorDto>(Assert.Single(clients.CallerClient.Errors).Payload);
        Assert.Equal(ErrorCodes.MatchNotFound, error.Code);
        CheckError(await Remove("target"), 404, ErrorCodes.MatchNotFound);

        Task<IResult> Remove(string roomId, string player = "alice", string key = CleanupFixture.AliceKey,
            string environment = "Development", bool enabled = true) =>
            DevelopmentMatchEndpoints.RemoveAsync(roomId, new(player), Request(key),
                new CleanupEnvironment(environment), ResumeConfiguration(enabled), setup.Identity, services, setup.Registry, default);
    }

    [Fact]
    public async Task LeaveRoomAllowsRemovalAfterBothPlayersReturnToTheLobby()
    {
        var setup = new CleanupFixture();
        const string roomId = "LEAVE-CLEANUP";
        setup.Store.Matches.Add(roomId, Candidate(roomId, DateTimeOffset.UtcNow));
        using var services = setup.Services();
        var environment = new CleanupEnvironment(Environments.Development);
        var aliceClients = new RecordingHubClients();
        var bobClients = new RecordingHubClients();
        var alice = CreateHub(aliceClients, new RecordingGroupManager(), "alice-leave", setup.Registry,
            playerIdentity: setup.Identity, playerConnections: setup.Connections);
        var bob = CreateHub(bobClients, new RecordingGroupManager(), "bob-leave", setup.Registry,
            playerIdentity: setup.Identity, playerConnections: setup.Connections);

        await alice.LeaveRoom();
        Assert.True((await alice.Authenticate("alice", CleanupFixture.AliceKey)).Authenticated);
        Assert.True((await bob.Authenticate("bob", CleanupFixture.BobKey)).Authenticated);
        await setup.Registry.GetOrCreatePlayerRoomAsync(roomId, default);
        await alice.JoinRoom(roomId, "alice");
        await bob.JoinRoom(roomId, "bob");

        await alice.LeaveRoom();
        await alice.LeaveRoom();
        Assert.True(setup.Connections.IsConnected("alice"));
        Assert.False(setup.Connections.IsInRoom("alice", roomId));
        Assert.True(setup.Connections.IsInRoom("bob", roomId));
        CheckError(await Remove(), 409, ErrorCodes.MatchInUse);

        await bob.LeaveRoom();
        Assert.True(setup.Connections.IsConnected("bob"));
        Assert.Equal(204, Assert.IsAssignableFrom<IStatusCodeHttpResult>(await Remove()).StatusCode);
        Assert.Null(await setup.Registry.FindAsync(roomId, default));
        Assert.Empty(aliceClients.CallerClient.Errors);
        Assert.Empty(bobClients.CallerClient.Errors);

        Task<IResult> Remove() => DevelopmentMatchEndpoints.RemoveAsync(roomId, new("alice"),
            Request(CleanupFixture.AliceKey), environment, ResumeConfiguration(), setup.Identity, services, setup.Registry, default);
    }

    [Fact]
    public async Task DisconnectKeepsTheSeatAndAllowsReconnectFromANewConnection()
    {
        var setup = new CleanupFixture();
        var clients = new RecordingHubClients();
        const string roomId = "leave-and-reconnect";
        var hub = CreateHub(clients, new RecordingGroupManager(), "reconnect-after-leave", setup.Registry,
            playerIdentity: setup.Identity, playerConnections: setup.Connections);
        Assert.True((await hub.Authenticate("alice", CleanupFixture.AliceKey)).Authenticated);
        await setup.Registry.GetOrCreatePlayerRoomAsync(roomId, default);
        await hub.JoinRoom(roomId, "alice");
        var seat = Assert.IsType<PlayerSessionDto>(Assert.Single(clients.CallerClient.JoinedMessages).Payload);
        var session = Assert.IsAssignableFrom<IMatchSession>(await setup.Registry.FindAsync(roomId, default));
        var snapshot = JsonSerializer.Serialize(session.SnapshotFor("alice"));

        await hub.OnDisconnectedAsync(null);
        Assert.False(setup.Connections.IsConnected("alice"));
        Assert.False(setup.Connections.IsRoomInUse(roomId));
        Assert.Equal(snapshot, JsonSerializer.Serialize(session.SnapshotFor("alice")));

        var reconnectedClients = new RecordingHubClients();
        var reconnectedHub = CreateHub(reconnectedClients, new RecordingGroupManager(), "reconnected-alice",
            setup.Registry, playerIdentity: setup.Identity, playerConnections: setup.Connections);
        Assert.True((await reconnectedHub.Authenticate("alice", CleanupFixture.AliceKey)).Authenticated);
        await reconnectedHub.Reconnect(roomId, "alice", seat.ReconnectToken);
        var joined = Assert.Single(reconnectedClients.CallerClient.JoinedMessages);
        Assert.Equal(MessageType.RECONNECT, joined.Type);
        Assert.Equal(roomId.ToUpperInvariant(), joined.RoomId);
        Assert.Equal(seat.Seat, Assert.IsType<PlayerSessionDto>(joined.Payload).Seat);
        Assert.True(setup.Connections.IsRoomInUse(roomId));
        Assert.Same(session, await setup.Registry.FindAsync(roomId, default));
        Assert.Empty(clients.CallerClient.Errors);
    }

    [Fact]
    public async Task HubCanonicalizesLowercaseRoomIdsAcrossJoinReconnectAndLeave()
    {
        var setup = new CleanupFixture();
        var firstClients = new RecordingHubClients();
        var first = CreateHub(firstClients, new RecordingGroupManager(), "alice-lowercase", setup.Registry,
            playerIdentity: setup.Identity, playerConnections: setup.Connections);
        Assert.True((await first.Authenticate("alice", CleanupFixture.AliceKey)).Authenticated);

        await setup.Registry.GetOrCreatePlayerRoomAsync("rb-lowercase", default);
        await first.JoinRoom("rb-lowercase", "alice");
        var canonical = Assert.IsAssignableFrom<IMatchSession>(await setup.Registry.FindAsync("RB-LOWERCASE", default));
        await first.JoinRoom("RB-LOWERCASE", "alice");
        Assert.Same(canonical, await setup.Registry.FindAsync("rb-lowercase", default));
        Assert.Equal(1, setup.Registry.ActiveCount);
        Assert.Equal(2, firstClients.CallerClient.JoinedMessages.Count);
        Assert.All(firstClients.CallerClient.JoinedMessages, message => Assert.Equal("RB-LOWERCASE", message.RoomId));
        var seat = Assert.IsType<PlayerSessionDto>(firstClients.CallerClient.JoinedMessages[0].Payload);

        await first.OnDisconnectedAsync(null);
        var reconnectClients = new RecordingHubClients();
        var reconnect = CreateHub(reconnectClients, new RecordingGroupManager(), "alice-reconnected", setup.Registry,
            playerIdentity: setup.Identity, playerConnections: setup.Connections);
        Assert.True((await reconnect.Authenticate("alice", CleanupFixture.AliceKey)).Authenticated);
        await reconnect.Reconnect("rb-lowercase", "alice", seat.ReconnectToken);
        Assert.Same(canonical, await setup.Registry.FindAsync("RB-LOWERCASE", default));
        await reconnect.LeaveRoom();
        Assert.Null(await setup.Registry.FindAsync("RB-LOWERCASE", default));
        Assert.Equal(0, setup.Registry.ActiveCount);
    }

    [Fact]
    public async Task FailedFirstSeatPersistenceDoesNotRegisterAnEmptyRoomOrConsumeCapacity()
    {
        var setup = new CleanupFixture(new FailingMatchPlayerStore());
        var publicMatches = new InMemoryPublicMatchDirectory();
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Riftbound:Rooms:MaxActive"] = "1" }).Build();
        var clients = new RecordingHubClients();
        var hub = CreateHub(clients, new RecordingGroupManager(), "alice-seat-write-failure", setup.Registry,
            configuration: config, playerIdentity: setup.Identity, playerConnections: setup.Connections,
            publicMatches: publicMatches);
        Assert.True((await hub.Authenticate("alice", CleanupFixture.AliceKey)).Authenticated);

        Assert.Null(await hub.CreatePublicMatch("alice"));

        Assert.Equal(0, setup.Registry.ActiveCount);
        Assert.Empty(await publicMatches.ListOpenAsync(default));
        Assert.Equal(ErrorCodes.ServerBusy, Assert.IsType<ErrorDto>(Assert.Single(clients.CallerClient.Errors).Payload).Code);

        var retry = await hub.CreatePublicMatch("alice");
        Assert.NotNull(retry);
        Assert.Equal(1, setup.Registry.ActiveCount);
        Assert.Equal(retry.Match.RoomId, Assert.Single(await publicMatches.ListOpenAsync(default)).RoomId);
    }

    [Fact]
    public async Task PublicMatchDirectoryRejectsRoomIdsOutsideTheSharedFormat()
    {
        var publicMatches = new InMemoryPublicMatchDirectory();

        await Assert.ThrowsAsync<ArgumentException>(() => publicMatches.CreateAsync("RB-BAD/ROOM", "alice", default).AsTask());

        Assert.Empty(await publicMatches.ListOpenAsync(default));
    }

    [Fact]
    public async Task WaitingRoomCloseFailureAbortsNewRoomCreationWithoutChangingEitherRoom()
    {
        var setup = new CleanupFixture();
        var connections = setup.Connections;
        var publicMatches = new InMemoryPublicMatchDirectory(() => DateTimeOffset.UtcNow, connections);
        var clients = new RecordingHubClients();
        var hub = CreateHub(clients, new RecordingGroupManager(), "alice-close-failure", setup.Registry,
            playerIdentity: setup.Identity, playerConnections: connections, publicMatches: publicMatches,
            developmentMatchStore: setup.Store);
        Assert.True((await hub.Authenticate("alice", CleanupFixture.AliceKey)).Authenticated);
        var oldRoom = Assert.IsType<CreatePublicMatchResultDto>(await hub.CreatePublicMatch("alice")).Match.RoomId;
        setup.Store.Matches.Add(oldRoom, Candidate(oldRoom, DateTimeOffset.UtcNow, seating: true, seats: 1));
        setup.Store.FailDelete = true;

        Assert.Null(await hub.CreatePublicMatch("alice"));

        Assert.NotNull(await setup.Registry.FindAsync(oldRoom, default));
        Assert.Equal(1, setup.Registry.ActiveCount);
        Assert.True(connections.IsInRoom("alice", oldRoom));
        Assert.Single(await publicMatches.ListOpenAsync(default));
        var error = Assert.IsType<ErrorDto>(Assert.Single(clients.CallerClient.Errors).Payload);
        Assert.Equal(ErrorCodes.ServerBusy, error.Code);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("draft")]
    [InlineData("join")]
    [InlineData("reconnect")]
    public async Task SwitchingRoomsClosesTheSoloWaitingRoomOnTheOtherPage(string action)
    {
        var setup = new CleanupFixture();
        var directory = new InMemoryPublicMatchDirectory(() => DateTimeOffset.UtcNow, setup.Connections);
        var groups = new RecordingGroupManager();
        var firstClients = new RecordingHubClients();
        var first = Connect("first-page", firstClients);
        Assert.True((await first.Authenticate("alice", CleanupFixture.AliceKey)).Authenticated);
        var oldRoom = Assert.IsType<CreatePublicMatchResultDto>(await first.CreatePublicMatch("alice")).Match.RoomId;

        var secondClients = new RecordingHubClients(routeConnections: connections =>
        {
            Assert.Equal("first-page", Assert.Single(connections));
            return firstClients.CallerClient;
        });
        var second = Connect("second-page", secondClients);
        Assert.True((await second.Authenticate("alice", CleanupFixture.AliceKey)).Authenticated);

        const string destination = "DESTINATION";
        if (action == "create")
            Assert.NotNull(await second.CreatePublicMatch("alice"));
        else if (action == "draft")
            Assert.NotNull(await second.CreatePublicMatchWithOptions("alice", DraftSettings(false)));
        else if (action == "join")
        {
            await setup.Registry.GetOrCreatePlayerRoomAsync(destination, default);
            await second.JoinRoom(destination, "alice");
        }
        else
        {
            var session = await setup.Registry.GetOrCreatePlayerRoomAsync(destination, default);
            var seat = await session.EnsurePlayerAsync("alice", default);
            await second.Reconnect(destination, "alice", seat.ReconnectToken);
        }

        Assert.Equal(new RoomClosedDto(oldRoom, "你在另一个页面进了别的房间，这个房间已关闭。"),
            Assert.Single(firstClients.CallerClient.RoomClosedMessages));
        Assert.Empty(secondClients.CallerClient.RoomClosedMessages);
        Assert.NotEqual(oldRoom, Assert.Single(secondClients.CallerClient.JoinedMessages).RoomId);
        Assert.Null(await setup.Registry.FindAsync(oldRoom, default));
        Assert.Empty(setup.Connections.ConnectionIdsInRoom(oldRoom));
        Assert.Contains(("first-page", "room:" + oldRoom), groups.Removed);

        GameHub Connect(string connectionId, RecordingHubClients clients) =>
            CreateHub(clients, groups, connectionId, setup.Registry,
                playerIdentity: setup.Identity, playerConnections: setup.Connections, publicMatches: directory);
    }

    [Fact]
    public async Task SlowRoomSwitchNoticeDoesNotBlockAnotherPlayerFromJoiningTheDestination()
    {
        const string destination = "SWITCH-DESTINATION";
        var setup = new CleanupFixture();
        var directory = new InMemoryPublicMatchDirectory();
        var first = Connect("alice-first", new RecordingHubClients());
        Assert.True((await first.Authenticate("alice", CleanupFixture.AliceKey)).Authenticated);
        var oldRoom = Assert.IsType<CreatePublicMatchResultDto>(await first.CreatePublicMatch("alice")).Match.RoomId;
        var pause = new PausedStoreOperation();
        var oldRoomClient = new RecordingGameClient(
            forwardRoomClosed: _ => pause.WaitAsync(CancellationToken.None).AsTask());
        var switchingClients = new RecordingHubClients(routeConnections: connections =>
        {
            Assert.Equal("alice-first", Assert.Single(connections));
            return oldRoomClient;
        });
        var switching = Connect("alice-second", switchingClients);
        var bobClients = new RecordingHubClients();
        var bob = Connect("bob", bobClients);
        Assert.True((await switching.Authenticate("alice", CleanupFixture.AliceKey)).Authenticated);
        Assert.True((await bob.Authenticate("bob", CleanupFixture.BobKey)).Authenticated);

        await setup.Registry.GetOrCreatePlayerRoomAsync(destination, default);
        var switchTask = switching.JoinRoom(destination, "alice");
        Task? bobJoin = null;
        try
        {
            await pause.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            bobJoin = bob.JoinRoom(destination, "bob");
            await bobJoin.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(destination, Assert.Single(bobClients.CallerClient.JoinedMessages).RoomId);
            Assert.Empty(switchingClients.CallerClient.JoinedMessages);
        }
        finally
        {
            pause.Continue.TrySetResult();
            await switchTask.WaitAsync(TimeSpan.FromSeconds(5));
            if (bobJoin is not null) await bobJoin.WaitAsync(TimeSpan.FromSeconds(5));
        }

        Assert.Equal(oldRoom, Assert.Single(oldRoomClient.RoomClosedMessages).RoomId);
        Assert.Equal(destination, Assert.Single(switchingClients.CallerClient.JoinedMessages).RoomId);

        GameHub Connect(string connectionId, RecordingHubClients clients) =>
            CreateHub(clients, new RecordingGroupManager(), connectionId, setup.Registry,
                playerIdentity: setup.Identity, playerConnections: setup.Connections, publicMatches: directory);
    }

    [Fact]
    public async Task FailedDestinationSeatWriteKeepsSoloRoomAndLeavesNoPartialSeat()
    {
        const string destination = "FAILED-DESTINATION";
        var setup = new CleanupFixture(new FailingMatchPlayerStore(destination));
        var directory = new InMemoryPublicMatchDirectory(() => DateTimeOffset.UtcNow, setup.Connections);
        var lobby = new SocialLobby(TimeProvider.System);
        var firstClients = new RecordingHubClients();
        var first = Connect("alice-first", firstClients);
        Assert.True((await first.Register("alice", CleanupFixture.AliceKey)).Authenticated);
        var oldRoom = Assert.IsType<CreatePublicMatchResultDto>(await first.CreatePublicMatch("alice")).Match.RoomId;
        setup.Store.Matches.Add(oldRoom, Candidate(oldRoom, DateTimeOffset.UtcNow, seating: true, seats: 1));

        var switchingClients = new RecordingHubClients(routeConnections: connections =>
        {
            Assert.Equal("alice-first", Assert.Single(connections));
            return firstClients.CallerClient;
        });
        var switching = Connect("alice-second", switchingClients);
        Assert.True((await switching.SignIn("alice", CleanupFixture.AliceKey)).Authenticated);
        Assert.Equal("WAITING", Assert.Single((await switching.ListOnlinePlayers()).Players).Status);

        await setup.Registry.GetOrCreatePlayerRoomAsync(destination, default);
        await switching.JoinRoom(destination, "alice");
        await switching.JoinRoom(destination, "alice");

        Assert.NotNull(await setup.Registry.FindAsync(oldRoom, default));
        Assert.Empty(setup.Store.Removed);
        Assert.Equal(oldRoom, Assert.Single(await directory.ListOpenAsync(default)).RoomId);
        Assert.Equal(oldRoom, Assert.Single(setup.Connections.RoomIdsFor("alice")));
        Assert.Equal("WAITING", Assert.Single((await switching.ListOnlinePlayers()).Players).Status);
        Assert.Empty((await setup.Registry.FindAsync(destination, default))!.Players);
        Assert.Equal(2, setup.Registry.ActiveCount);
        Assert.Empty(firstClients.CallerClient.RoomClosedMessages);
        Assert.Empty(switchingClients.CallerClient.JoinedMessages);
        Assert.Equal(2, switchingClients.CallerClient.Errors.Count);
        Assert.All(switchingClients.CallerClient.Errors, error =>
            Assert.Equal(ErrorCodes.ServerBusy, Assert.IsType<ErrorDto>(error.Payload).Code));

        GameHub Connect(string connectionId, RecordingHubClients clients) =>
            CreateHub(clients, new RecordingGroupManager(), connectionId, setup.Registry,
                playerIdentity: setup.Identity, playerConnections: setup.Connections, publicMatches: directory,
                developmentMatchStore: setup.Store, socialLobby: lobby);
    }

    [Fact]
    public async Task FullDestinationKeepsSoloRoomAndPlayerSeated()
    {
        const string fullRoom = "FULL-DESTINATION";
        var setup = new CleanupFixture();
        var full = await setup.Registry.GetOrCreatePlayerRoomAsync(fullRoom, default);
        await full.EnsurePlayerAsync("bob", default);
        await full.EnsurePlayerAsync("carol", default);
        var connections = setup.Connections;
        var publicMatches = new InMemoryPublicMatchDirectory(() => DateTimeOffset.UtcNow, connections);
        var clients = new RecordingHubClients();
        var hub = CreateHub(clients, new RecordingGroupManager(), "alice-full-destination", setup.Registry,
            playerIdentity: setup.Identity, playerConnections: connections, publicMatches: publicMatches,
            developmentMatchStore: setup.Store);
        Assert.True((await hub.Authenticate("alice", CleanupFixture.AliceKey)).Authenticated);
        var oldRoom = Assert.IsType<CreatePublicMatchResultDto>(await hub.CreatePublicMatch("alice")).Match.RoomId;
        setup.Store.Matches.Add(oldRoom, Candidate(oldRoom, DateTimeOffset.UtcNow, seating: true, seats: 1));

        await hub.JoinRoom(fullRoom.ToLowerInvariant(), "alice");

        Assert.NotNull(await setup.Registry.FindAsync(oldRoom, default));
        Assert.Equal(2, setup.Registry.ActiveCount);
        Assert.Equal(oldRoom, await setup.Registry.FindActiveRoomForPlayerAsync("alice", default));
        Assert.True(connections.IsInRoom("alice", oldRoom));
        Assert.False(connections.IsInRoom("alice", fullRoom));
        Assert.Equal(ErrorCodes.RoomFull, Assert.IsType<ErrorDto>(Assert.Single(clients.CallerClient.Errors).Payload).Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SoloWaitingRoomIsDeletedOnAbandonOrAfterEmptyRoomGrace(bool connectionOnly)
    {
        var setup = new CleanupFixture();
        var connections = setup.Connections;
        var publicMatches = new InMemoryPublicMatchDirectory(() => DateTimeOffset.UtcNow, connections);
        var clients = new RecordingHubClients();
        var hub = CreateHub(clients, new RecordingGroupManager(), "abandon-persisted-room", setup.Registry,
            playerIdentity: setup.Identity, playerConnections: connections, publicMatches: publicMatches,
            developmentMatchStore: setup.Store);
        Assert.True((await hub.Authenticate("alice", CleanupFixture.AliceKey)).Authenticated);
        var created = Assert.IsType<CreatePublicMatchResultDto>(await hub.CreatePublicMatch("alice"));
        var roomId = created.Match.RoomId;
        var createdAt = DateTimeOffset.UtcNow;
        setup.Store.Matches.Add(roomId, Candidate(roomId, createdAt, seating: true, seats: 1));

        if (connectionOnly)
        {
            await hub.LeaveRoomConnection();
            Assert.False(connections.IsRoomInUse(roomId));
            Assert.Empty(await publicMatches.ListOpenAsync(default));
            var boundary = createdAt + DevelopmentMatchCleanup.EmptyRoomAge;
            await setup.Cleanup.CleanAsync(boundary, default);
            Assert.Contains(roomId, setup.Store.Matches.Keys);
            Assert.Equal(["alice"], (await setup.Registry.FindAsync(roomId, default))!.Players);
            await setup.Cleanup.CleanAsync(boundary.AddTicks(1), default);
        }
        else await hub.LeaveRoom();

        Assert.Contains(roomId, setup.Store.Removed);
        Assert.DoesNotContain(roomId, setup.Store.Matches.Keys);
        Assert.Null(await setup.Registry.FindAsync(roomId, default));
        Assert.Empty(await publicMatches.ListOpenAsync(default));
        Assert.Equal(0, setup.Registry.ActiveCount);
    }

    [Fact]
    public async Task ClosingRoomDoesNotClearConnectionThatMovedElsewhereDuringDeletion()
    {
        const string secondConnection = "alice-second-page";
        const string nextRoom = "NEXT-PAGE-ROOM";
        var setup = new CleanupFixture();
        var publicMatches = new InMemoryPublicMatchDirectory(() => DateTimeOffset.UtcNow, setup.Connections);
        var hub = CreateHub(new RecordingHubClients(), new RecordingGroupManager(), "alice-first-page", setup.Registry,
            playerIdentity: setup.Identity, playerConnections: setup.Connections,
            publicMatches: publicMatches, developmentMatchStore: setup.Store);
        Assert.True((await hub.Authenticate("alice", CleanupFixture.AliceKey)).Authenticated);
        var created = Assert.IsType<CreatePublicMatchResultDto>(await hub.CreatePublicMatch("alice"));
        var abandonedRoom = created.Match.RoomId;
        setup.Store.Matches.Add(abandonedRoom, Candidate(abandonedRoom, DateTimeOffset.UtcNow, seating: true, seats: 1));
        setup.Connections.Register(secondConnection, "alice");
        Assert.True(setup.Connections.TryEnterRoom(secondConnection, "alice", abandonedRoom));
        setup.Store.BeforeDelete = async _ =>
        {
            Assert.True(setup.Connections.TryEnterRoom(secondConnection, "alice", nextRoom));
            await publicMatches.CreateAsync(nextRoom, "alice", default);
        };

        await hub.LeaveRoom();

        Assert.True(setup.Connections.IsInRoom("alice", nextRoom));
        Assert.Equal(nextRoom, Assert.Single(await publicMatches.ListOpenAsync(default)).RoomId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DevelopmentResumeKeepsNewRoomEvenIfSourceRemovalFails(bool deleteFails)
    {
        var setup = new CleanupFixture();
        await setup.RegisterPlayersAsync();
        var original = await setup.Registry.GetOrCreatePlayerRoomAsync("source", default);
        await original.EnsurePlayerAsync("alice", default);
        await original.EnsurePlayerAsync("bob", default);
        var seeded = await original.SeedScenarioAsync("alice", "seed", "basic-play",
            JsonSerializer.SerializeToElement(new { cmdType = "DEV_SEED_SCENARIO", scenarioId = "basic-play" }), default);
        Assert.True(seeded.Accepted, seeded.ErrorMessage);
        setup.Store.Matches.Add("source", Candidate("source", DateTimeOffset.UtcNow, current: false) with { State = seeded.State });
        setup.Store.FailDelete = deleteFails;
        using var services = setup.Services();

        var response = await DevelopmentMatchEndpoints.ResumeAsync("source", new("alice"),
            Request(CleanupFixture.AliceKey), new CleanupEnvironment(Environments.Production),
            ResumeConfiguration(), setup.Identity, services, setup.Registry, setup.Engine, default);

        var resumed = Assert.IsType<ResumeDevelopmentMatchResponse>(Assert.IsAssignableFrom<IValueHttpResult>(response).Value);
        Assert.Equal("source", resumed.SourceRoomId);
        Assert.Equal(deleteFails, setup.Store.Matches.ContainsKey("source"));
        Assert.Equal(deleteFails, await setup.Registry.FindAsync("source", default) is not null);
        var newSession = Assert.IsAssignableFrom<IMatchSession>(await setup.Registry.FindAsync(resumed.RoomId, default));
        var reconnected = await newSession.ReconnectPlayerAsync("alice", resumed.PlayerSession.ReconnectToken, default);
        Assert.Equal("alice", reconnected.PlayerId);
        Assert.Equal("bob", (await newSession.EnsurePlayerAsync("bob", default)).PlayerId);
        Assert.Equal(seeded.State.Tick, setup.Store.Matches[resumed.RoomId].State!.Tick);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public async Task MixedSealedBestOfThreeResumesFromItsSavedPosition(int gameNumber, bool aliceWasReady)
    {
        var run = new SealedSubmittedOpeningTests.Run(bestOf: 3, packs: [new("OGN", 3), new("RAD", 4)]);
        await run.Join("alice");
        await run.Join("bob");
        await run.Choose();
        await SealedSubmittedOpeningTests.OpenCurrentGame(run, 3);
        var first = run.State.TurnPlayerId;
        var second = run.State.OpeningSecondActionPlayerId!;
        await run.Act(first, new MulliganCommand([]));
        await run.Act(second, new MulliganCommand([]));
        await run.Act(first, new EndTurnCommand());

        var aliceDeck = await SealedSubmittedOpeningTests.Deck(run.State.PlayerSealedPools!["alice"], false, false, 1);
        var bobDeck = await SealedSubmittedOpeningTests.Deck(run.State.PlayerSealedPools!["bob"], false, false, 1);
        if (gameNumber == 2)
        {
            await run.Act("bob", new SurrenderCommand());
            await run.Choose();
            await run.Act("alice", SealedDeckSubmission(aliceDeck));
            if (aliceWasReady)
                await run.Act("alice", new ReadyCommand());
            Assert.Equal(MatchStatuses.Seating, run.State.Status);
            Assert.Equal("alice", Assert.Single(run.State.PlayerDecklists).Key);
        }

        var source = run.State;
        var journal = new SealedSubmittedOpeningTests.Journal();
        var (setup, session, baseline) = await ResumeSavedMatch(source, journal);
        Assert.Equal(source.Tick, baseline.Tick);
        Assert.Equal(source.Status, baseline.Status);
        Assert.Equal(MatchStateHasher.HashValue(source.PlayerSealedPools), MatchStateHasher.HashValue(baseline.PlayerSealedPools));
        Assert.Equal(MatchStateHasher.HashValue(source.PlayerDecklists), MatchStateHasher.HashValue(baseline.PlayerDecklists));

        await session.EnsurePlayerAsync("bob", default);
        var series = Assert.IsType<MatchSeriesDto>(session.SnapshotFor("alice").Series);
        Assert.Equal(3, series.BestOf);
        Assert.Equal(gameNumber, series.GameNumber);
        Assert.Equal(gameNumber - 1, series.Wins["alice"]);
        Assert.Equal(0, series.Wins["bob"]);
        if (gameNumber == 2)
        {
            Assert.Equal(session.RoomId, Assert.IsType<CompletedSeriesGame>(baseline.LastCompletedSeriesGame).State.RoomId);
            Assert.Equal(MatchSeriesPhases.SubmittingDecks, series.Phase);
            Assert.Equal(aliceWasReady ? new[] { "alice" } : [], baseline.ReadyPlayerIds);
            if (aliceWasReady)
            {
                Assert.Contains(CommandTypes.Unready, session.PromptFor("alice").EnabledActions());
                var cancelled = await SubmitResumeCommand(session, journal, "alice", new UnreadyCommand());
                Assert.Empty(cancelled.State.ReadyPlayerIds);
                var revised = await SealedSubmittedOpeningTests.Deck(baseline.PlayerSealedPools!["alice"], true, false, 1);
                Assert.NotEqual(aliceDeck.LegendCardNo, revised.LegendCardNo);
                await SubmitResumeCommand(session, journal, "alice", SealedDeckSubmission(revised));
                aliceDeck = revised;
            }

            await SubmitResumeCommand(session, journal, "bob", SealedDeckSubmission(bobDeck));
            await SubmitResumeCommand(session, journal, "alice", new ReadyCommand());
            var opened = await SubmitResumeCommand(session, journal, "bob", new ReadyCommand());
            Assert.Equal(MatchPhases.Mulligan, opened.State.Phase);
            var secondGame = Assert.IsType<MatchSeriesDto>(opened.Snapshots["alice"].Series);
            Assert.Equal(2, secondGame.GameNumber);
            Assert.Equal(MatchSeriesPhases.Playing, secondGame.Phase);
            Assert.Equal(1, secondGame.Wins["alice"]);
            Assert.Equal(aliceDeck.MainDeck, opened.State.PlayerDecklists["alice"].MainDeck);
            Assert.Equal(aliceDeck.LegendCardNo, opened.State.PlayerDecklists["alice"].LegendCardNo);
            Assert.Equal(bobDeck.MainDeck, opened.State.PlayerDecklists["bob"].MainDeck);
        }
        else
        {
            Assert.Equal(MatchSeriesPhases.Playing, series.Phase);
            Assert.Equal(MatchStateHasher.Hash(source with { RoomId = session.RoomId }), MatchStateHasher.Hash(baseline));
            var continued = await SubmitResumeCommand(session, journal, source.TurnPlayerId, new EndTurnCommand());
            Assert.True(continued.State.Tick > source.Tick);
        }

        var restored = await RestoreResumedMatch(setup, baseline, journal);
        Assert.Equal(series.Wins, restored.SnapshotFor("alice").Series!.Wins);
        foreach (var player in source.Seats.Keys)
            Assert.Equal(MatchStateHasher.HashValue(session.SnapshotFor(player).SealedPool),
                MatchStateHasher.HashValue(restored.SnapshotFor(player).SealedPool));
    }

    [Fact]
    public async Task SingleSeatSealedResumeReplaysTheSecondPlayerJoiningAndOpening()
    {
        var run = new SealedSubmittedOpeningTests.Run(bestOf: 3, packs: [new("OGN", 3), new("RAD", 4)]);
        await run.Join("alice");
        var journal = new SealedSubmittedOpeningTests.Journal();
        var (setup, session, baseline) = await ResumeSavedMatch(run.State, journal);
        Assert.Equal(KeyValuePair.Create("alice", "P1"), Assert.Single(baseline.Seats));
        Assert.Empty(journal.Entries);

        var clients = new RecordingHubClients();
        var bob = CreateHub(clients, new RecordingGroupManager(), "resumed-second-seat", setup.Registry,
            playerIdentity: setup.Identity, playerConnections: setup.Connections);
        Assert.True((await bob.Authenticate("bob", CleanupFixture.BobKey)).Authenticated);
        await bob.JoinRoom(session.RoomId, "bob");
        Assert.Empty(clients.CallerClient.Errors);
        Assert.Equal("P2", Assert.IsType<PlayerSessionDto>(Assert.Single(clients.CallerClient.JoinedMessages).Payload).Seat);
        var seat = Assert.Single(journal.Entries);
        Assert.Equal("room-seat:P2", seat.ClientIntentId);
        Assert.Equal(baseline.Tick, seat.StartedTick);
        Assert.Equal("PLAYER_SEATED", Assert.Single(seat.Events).Kind);

        var series = Assert.IsType<MatchSeriesDto>(session.SnapshotFor("alice").Series);
        Assert.Equal(MatchSeriesPhases.ChoosingPlayOrder, series.Phase);
        var chooser = series.PlayOrderChooserPlayerId!;
        var chosen = await SubmitResumeCommand(session, journal, chooser, new ChoosePlayOrderCommand(chooser == "alice"));
        foreach (var player in new[] { "alice", "bob" })
        {
            var deck = await SealedSubmittedOpeningTests.Deck(chosen.State.PlayerSealedPools![player], false, false, 1);
            await SubmitResumeCommand(session, journal, player, SealedDeckSubmission(deck));
        }
        await SubmitResumeCommand(session, journal, "alice", new ReadyCommand());
        var opened = await SubmitResumeCommand(session, journal, "bob", new ReadyCommand());
        Assert.Equal(MatchPhases.Mulligan, opened.State.Phase);

        var restored = await RestoreResumedMatch(setup, baseline, journal);
        var first = ResolutionResult.OpeningMulliganPlayerId(opened.State)!;
        Assert.Contains(CommandTypes.Mulligan, restored.PromptFor(first).EnabledActions());
        Assert.Equal(new[] { "alice", "bob" }, restored.Players.Order(StringComparer.Ordinal));
        await SubmitResumeCommand(restored, journal, first, new MulliganCommand([]));
        var second = first == "alice" ? "bob" : "alice";
        var playing = await SubmitResumeCommand(restored, journal, second, new MulliganCommand([]));
        Assert.Equal(MatchPhases.Main, playing.State.Phase);
        await RestoreResumedMatch(setup, baseline, journal);
    }

    [Fact]
    public async Task DevelopmentResumeRespectsRoomCapacityBeforeWritingItsBaseline()
    {
        var mayCreate = true;
        var setup = new CleanupFixture(canCreateSession: () => mayCreate);
        await setup.RegisterPlayersAsync();
        var source = await setup.Registry.GetOrCreatePlayerRoomAsync("resume-capacity-source", default);
        await source.EnsurePlayerAsync("alice", default);
        var sourceState = new MatchState(source.RoomId, 0, 1, "alice",
            new Dictionary<string, string> { ["alice"] = "P1" }) with { RuleInputs = RuleInputIdentity.Current };
        setup.Store.Matches.Add(source.RoomId, Candidate(source.RoomId, DateTimeOffset.UtcNow, seats: 1) with {
            State = sourceState });
        mayCreate = false;
        using var services = setup.Services();

        var response = await DevelopmentMatchEndpoints.ResumeAsync(source.RoomId, new("alice"),
            Request(CleanupFixture.AliceKey), new CleanupEnvironment(Environments.Production),
            ResumeConfiguration(), setup.Identity, services, setup.Registry, setup.Engine, default);

        Assert.Equal(409, Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode);
        var error = Assert.IsType<DevelopmentMatchError>(Assert.IsAssignableFrom<IValueHttpResult>(response).Value);
        Assert.Equal(ErrorCodes.ServerBusy, error.ErrorCode);
        Assert.Single(setup.Store.Matches);
        Assert.Equal(1, setup.Registry.ActiveCount);
    }

    private static SubmitDeckCommand SealedDeckSubmission(OfficialDecklist deck) =>
        new(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck, deck.RuneDeck, deck.Battlefields);

    private static async Task<(CleanupFixture Setup, IMatchSession Session, MatchState Baseline)> ResumeSavedMatch(
        MatchState state, SealedSubmittedOpeningTests.Journal journal)
    {
        var source = JsonSerializer.Deserialize<MatchState>(JsonSerializer.Serialize(state, CityJson), CityJson)!;
        var setup = new CleanupFixture(new CityPlayers(), journal);
        await setup.RegisterPlayersAsync();
        setup.Store.Matches.Add(source.RoomId, new(source.RoomId, source.Status, DateTimeOffset.UtcNow, source,
            source.Seats.Select(seat => new DevelopmentMatchPlayer(seat.Key, seat.Value)).ToArray(), null));
        using var services = setup.Services();
        var response = await DevelopmentMatchEndpoints.ResumeAsync(source.RoomId, new("alice"),
            Request(CleanupFixture.AliceKey), new CleanupEnvironment(Environments.Production),
            ResumeConfiguration(), setup.Identity, services, setup.Registry, setup.Engine, default);
        var value = Assert.IsAssignableFrom<IValueHttpResult>(response).Value;
        Assert.True(value is ResumeDevelopmentMatchResponse, JsonSerializer.Serialize(value, CityJson));
        var resumed = Assert.IsType<ResumeDevelopmentMatchResponse>(value);
        Assert.Equal(source.RoomId, resumed.SourceRoomId);
        var session = Assert.IsAssignableFrom<IMatchSession>(await setup.Registry.FindAsync(resumed.RoomId, default));
        return (setup, session, Assert.IsType<MatchState>(setup.Store.Matches[resumed.RoomId].State));
    }

    private static async Task<ResolutionResult> SubmitResumeCommand(IMatchSession session,
        SealedSubmittedOpeningTests.Journal journal, string player, GameCommand command)
    {
        var intent = "resumed-game-" + journal.Entries.Count;
        var raw = CityRaw(command);
        var result = command switch
        {
            SubmitDeckCommand deck => await session.SubmitDeckAsync(player, intent, deck, raw, default),
            ReadyCommand => await session.ReadyAsync(player, intent, raw, default),
            _ => await session.SubmitAsync(player, intent, command, raw, default)
        };
        Assert.True(result.Accepted, result.ErrorMessage);
        return result;
    }

    private static async Task<IMatchSession> RestoreResumedMatch(CleanupFixture setup, MatchState baseline,
        SealedSubmittedOpeningTests.Journal journal)
    {
        var last = journal.Entries[^1];
        var commands = journal.Entries.Select(entry => new RecoveredCommand(entry.PlayerId, entry.ClientIntentId,
            entry.CommandType, entry.RawCommand, entry.StartedTick, entry.CompletedTick, entry.StartedEventSequence,
            entry.CompletedEventSequence, entry.Accepted, entry.ErrorMessage)
            { TypedCommand = entry.TypedCommand, ErrorCode = entry.ErrorCode, RuleInputs = entry.RuleInputs }).ToArray();
        var events = journal.Entries.SelectMany(entry => entry.Events.Select((item, index) => new RecoveredEvent(
            entry.StartedEventSequence + index + 1, entry.CompletedTick, index, item))).ToArray();
        var views = last.Snapshots.ToDictionary(pair => pair.Key, pair => new RecoveredPlayerView(pair.Key,
            last.CompletedTick, last.CompletedEventSequence, pair.Value, last.CompletedTick,
            last.CompletedEventSequence, last.Prompts[pair.Key]));
        var frame = new MatchRecoveryFrame(last.RoomId, last.CompletedTick, last.CompletedEventSequence,
            commands, events, views, [], last.AuthoritativeState, baseline)
            { IsDevelopmentResume = true, OpeningSeed = baseline.Seed };
        frame = JsonSerializer.Deserialize<MatchRecoveryFrame>(JsonSerializer.Serialize(frame, CityJson), CityJson)!;
        Assert.Empty(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, setup.Engine, default));
        return await new InMemoryMatchSessionRegistry(setup.Engine, journal, new CityRecovery(frame))
            .GetOrCreateAsync(last.RoomId, default);
    }

    private static DevelopmentMatchCandidate Candidate(string roomId, DateTimeOffset updatedAt,
        bool seating = false, int seats = 2, bool current = true) =>
        new(roomId, seating ? MatchStatuses.Seating : MatchStatuses.InProgress, updatedAt, null,
            seats == 1 ? [new("alice", "P1")] : [new("alice", "P1"), new("bob", "P2")], null)
        { UsesCurrentRuleInputs = current };

    private static HttpRequest Request(string token)
    {
        var request = new DefaultHttpContext().Request;
        request.Headers.Authorization = "Bearer " + token;
        return request;
    }

    private static IConfiguration ResumeConfiguration(bool enabled = true) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Riftbound:MatchResume:Enabled"] = enabled.ToString() })
        .Build();

    private static void CheckError(IResult result, int status, string code)
    {
        Assert.Equal(status, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(code, Assert.IsType<DevelopmentMatchError>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value).ErrorCode);
    }

    private sealed class CleanupFixture
    {
        internal const string AliceKey = "alice-cleanup-test-key";
        internal const string BobKey = "bob-cleanup-test-key";
        internal const string VisitorKey = "visitor-cleanup-test-key";
        internal readonly CoreRuleEngine Engine = new();
        internal readonly PlayerIdentityService Identity = new(new InMemoryPlayerIdentityStore());
        internal readonly PlayerConnections Connections = new();
        internal readonly CleanupStore Store = new();
        internal readonly InMemoryMatchSessionRegistry Registry;
        internal readonly DevelopmentMatchCleanup Cleanup;

        internal CleanupFixture(IMatchPlayerStore? playerStore = null, IMatchJournal? journal = null,
            Func<bool>? canCreateSession = null)
        {
            Registry = new(Engine, journal ?? NoopMatchJournal.Instance, Store, playerStore ?? NoopMatchPlayerStore.Instance,
                MatchSessionOptions.Default, canCreateSession: canCreateSession);
            Cleanup = new(Store, Registry, Connections, NullLogger<DevelopmentMatchCleanup>.Instance);
        }

        internal async Task RegisterPlayersAsync()
        {
            await Identity.AuthenticateAsync("alice", AliceKey, default);
            await Identity.AuthenticateAsync("bob", BobKey, default);
            await Identity.AuthenticateAsync("visitor", VisitorKey, default);
        }

        internal ServiceProvider Services() => new ServiceCollection()
            .AddSingleton<IDevelopmentMatchStore>(Store).AddSingleton(Cleanup).BuildServiceProvider();
    }

    private sealed class CleanupStore : IDevelopmentMatchStore, IMatchRecoveryStore
    {
        internal readonly Dictionary<string, DevelopmentMatchCandidate> Matches = new(StringComparer.OrdinalIgnoreCase);
        internal readonly HashSet<string> ResultRooms = new(StringComparer.OrdinalIgnoreCase);
        internal readonly HashSet<string> Removed = new(StringComparer.OrdinalIgnoreCase);
        internal bool FailDelete;
        internal Func<CancellationToken, ValueTask>? BeforeDelete;

        private bool Removable(DevelopmentMatchCandidate match) =>
            match.Status != MatchStatuses.Finished && !ResultRooms.Contains(match.RoomId);

        public ValueTask<IReadOnlyList<AdminMatchState>> ListActiveRoomsAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<AdminMatchState>>(Matches.Values.Where(Removable)
                .Select(match => new AdminMatchState(match.RoomId, match.StoredMode ?? match.State?.SessionOptions?.Mode ?? MatchModes.Friend,
                    match.Players.Select(player => player.PlayerId).ToArray(), match.Status, match.UpdatedAt, 0)).ToArray());

        public ValueTask<IReadOnlyList<DevelopmentMatchCandidate>> ListUnfinishedForPlayerAsync(string playerId,
            CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<DevelopmentMatchCandidate>>(
                Matches.Values.Where(match => Removable(match) && match.HasParticipant(playerId)).ToArray());

        public ValueTask<DevelopmentMatchCandidate?> FindUnfinishedAsync(string roomId, CancellationToken cancellationToken) =>
            FindRemovalCandidateAsync(roomId, cancellationToken);

        public ValueTask<DevelopmentMatchCandidate?> FindRoomAsync(string roomId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Matches.GetValueOrDefault(roomId));

        public ValueTask<DevelopmentMatchCandidate?> FindRemovalCandidateAsync(string roomId, CancellationToken cancellationToken)
            => ValueTask.FromResult(Matches.TryGetValue(roomId, out var match) && Removable(match) ? match : null);

        public ValueTask<IReadOnlyList<DevelopmentMatchCandidate>> ListCleanupCandidatesAsync(DateTimeOffset emptyBefore,
            DateTimeOffset staleBefore, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<DevelopmentMatchCandidate>>(Matches.Values.ToArray());

        public async ValueTask<bool> DeleteUnfinishedAsync(string roomId, DateTimeOffset? expectedUpdatedAt,
            CancellationToken cancellationToken)
        {
            if (BeforeDelete is not null) await BeforeDelete(cancellationToken);
            if (FailDelete) throw new TestDatabaseException("Simulated database failure.");
            if (!Matches.TryGetValue(roomId, out var match) || !Removable(match)
                || expectedUpdatedAt is { } expected && match.UpdatedAt != expected) return false;
            Matches.Remove(roomId);
            Removed.Add(roomId);
            return true;
        }

        public ValueTask<bool> CloseUnstartedMatchmakingAsync(string roomId, string reasonCode,
            CancellationToken cancellationToken)
        {
            if (!Matches.TryGetValue(roomId, out var room) || room is not { IsRanked: true, Status: MatchStatuses.Seating })
                return ValueTask.FromResult(false);
            Matches[roomId] = room with { Status = MatchStatuses.Finished };
            Removed.Add(roomId);
            return ValueTask.FromResult(true);
        }

        public ValueTask CreateResumeBaselineAsync(MatchState state, CancellationToken cancellationToken)
        {
            Matches.Add(state.RoomId, Candidate(state.RoomId, DateTimeOffset.UtcNow) with { State = state });
            return ValueTask.CompletedTask;
        }

        public ValueTask<MatchRecoveryFrame?> LoadAsync(string roomId, CancellationToken cancellationToken) =>
            Removed.Contains(roomId)
                ? throw new MatchSessionException(ErrorCodes.MatchNotFound, "找不到房间。")
                : ValueTask.FromResult<MatchRecoveryFrame?>(null);
    }

    private sealed class TestDatabaseException(string message) : DbException(message);

    private sealed class FailingMatchPlayerStore(string? roomId = null) : IMatchPlayerStore
    {
        private int commits;

        public ValueTask SavePlayerSessionAsync(string roomId, string playerId, string seat, string reconnectTokenHash,
            CancellationToken cancellationToken, long openingSeed = 0) => ValueTask.CompletedTask;

        public ValueTask CommitRoomSeatAsync(MatchJournalEntry entry, string reconnectTokenHash, IMatchJournal journal,
            CancellationToken cancellationToken)
        {
            if (roomId is null ? Interlocked.Increment(ref commits) == 1 : entry.RoomId == roomId)
                return ValueTask.FromException(new TestDatabaseException("Simulated first-seat write failure."));
            return journal.RecordAsync(entry, cancellationToken);
        }

        public ValueTask<bool> HasReconnectTokenHashAsync(string roomId, string playerId, string reconnectTokenHash,
            CancellationToken cancellationToken) => ValueTask.FromResult(false);
    }

    private sealed class CleanupEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = nameof(GameHubJoinTests);
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
