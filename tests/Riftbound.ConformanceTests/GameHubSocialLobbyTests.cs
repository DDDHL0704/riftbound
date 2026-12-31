using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Riftbound.Api;
using Riftbound.Api.Hubs;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    // Only ends a hang: the first match of a cold test process can take many seconds on a busy machine.
    private static readonly TimeSpan HangLimit = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task SocialLobbyListsShowCurrentNamesWithoutChangingHandlesOrPublicVisibility()
    {
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var (carol, _) = await fixture.Register("carol");
        Assert.True((await alice.RequestFriend("bob")).Accepted);
        Assert.True((await bob.RespondFriend("alice", true)).Accepted);
        Assert.True((await alice.RequestFriend("carol")).Accepted);
        Assert.True((await carol.RespondFriend("alice", true)).Accepted);

        var hash = PlayerKeyHasher.Hash(SocialLobbyFixture.Key);
        Assert.Equal(PlayerIdentityStatus.Verified, await fixture.Identities.SetDisplayNameAsync("bob", hash, "小雨", default));
        var online = await alice.ListOnlinePlayers();
        Assert.Equal("小雨", Assert.Single(online.Players, row => row.Handle == "bob").DisplayName);
        Assert.Equal("alice", Assert.Single(online.Players, row => row.Handle == "alice").DisplayName);
        var friends = await alice.ListFriends();
        Assert.Equal("小雨", Assert.Single(friends.Friends, row => row.Handle == "bob").DisplayName);
        Assert.Equal("carol", Assert.Single(friends.Friends, row => row.Handle == "carol").DisplayName);
        var (json, binary) = GameHubMessagePackTests.Protocols();
        foreach (var protocol in new[] { json, binary })
        {
            var players = GameHubMessagePackTests.ReadCompletion(protocol, online).GetProperty("players");
            var contacts = GameHubMessagePackTests.ReadCompletion(protocol, friends).GetProperty("friends");
            Assert.Equal("小雨", players[1].GetProperty("displayName").GetString());
            Assert.Equal("小雨", contacts[0].GetProperty("displayName").GetString());
        }

        Assert.Equal(PlayerIdentityStatus.Verified, await fixture.Identities.SetDisplayNameAsync("bob", hash, "晴天", default));
        Assert.Equal("晴天", Assert.Single((await alice.ListOnlinePlayers()).Players, row => row.Handle == "bob").DisplayName);
        await fixture.PrivacyEndpoints().PutAsync("bob", new(ShowInOnlineList: false), Request(SocialLobbyFixture.Key), default);
        Assert.DoesNotContain((await alice.ListOnlinePlayers()).Players, row => row.Handle == "bob");
        Assert.Equal("晴天", Assert.Single((await alice.ListFriends()).Friends, row => row.Handle == "bob").DisplayName);
    }

    [Fact]
    public async Task SocialLobbyRejectsAnonymousAndPracticeConnections()
    {
        var fixture = new SocialLobbyFixture();
        var anonymous = fixture.Connect("anonymous");
        var computer = fixture.Connect("computer");
        var (alice, _) = await fixture.Register("alice");
        Assert.True((await computer.Hub.Authenticate("computer", "local-practice-key-1234")).Authenticated);

        foreach (var hub in new[] { anonymous.Hub, computer.Hub })
        {
            Assert.Equal(ErrorCodes.AccountRequired, (await hub.ListOnlinePlayers()).ErrorCode);
            Assert.Equal(ErrorCodes.AccountRequired, (await hub.InvitePlayer("alice", new())).ErrorCode);
            Assert.Equal(ErrorCodes.AccountRequired, (await hub.RespondInvite("missing", true)).ErrorCode);
            Assert.Equal(ErrorCodes.AccountRequired, (await hub.CancelInvite("missing")).ErrorCode);
            Assert.Equal(ErrorCodes.AccountRequired, (await hub.SendLobbyChat("one", "secret")).ErrorCode);
            Assert.Equal(ErrorCodes.AccountRequired, hub.GetLobbyChat().ErrorCode);
        }

        Assert.Empty(alice.GetLobbyChat().Messages);
        Assert.Empty(computer.Groups.Added);
        Assert.Equal("alice", Assert.Single((await alice.ListOnlinePlayers()).Players).Handle);
        Assert.Single(fixture.Events.PresenceMessages);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AuthenticatedPracticePlayerInRoomCannotQueueAgain(bool ranked)
    {
        var fixture = new SocialLobbyFixture();
        var practice = fixture.Connect("practice").Hub;
        Assert.True((await practice.Authenticate("practice", "local-practice-key-1234")).Authenticated);
        await fixture.Sessions.GetOrCreatePlayerRoomAsync("RB-PRACTICE-BUSY", default);
        await practice.JoinRoom("RB-PRACTICE-BUSY", "practice");

        var result = ranked
            ? await practice.EnqueueRankedMatchmaking("practice", await QueueDeckAsync())
            : await practice.EnqueueMatchmaking("practice", await QueueDeckAsync());

        Assert.Equal(MatchmakingStates.Rejected, result.State);
        Assert.Equal(ErrorCodes.PlayerBusy, result.ErrorCode);
        Assert.Equal(MatchmakingStates.Idle, (ranked
            ? await practice.CancelRankedMatchmaking("practice")
            : await practice.CancelMatchmaking("practice")).State);
    }

    [Fact]
    public async Task LeavingSoloWaitingRoomClosesItAndAllowsBothQueues()
    {
        var fixture = new SocialLobbyFixture();
        await fixture.CompleteRecordedMatchesAsync("alice");
        var (alice, _) = await fixture.Register("alice");
        var created = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatch("alice"));
        var roomId = created.Match.RoomId;
        Assert.Equal(1, fixture.Sessions.ActiveCount);
        Assert.Single(await fixture.PublicMatches.ListOpenAsync(default));

        await alice.LeaveRoom();

        Assert.Equal(["LOBBY", "WAITING", "LOBBY"], fixture.Events.PresenceMessages.Select(entry => entry.Status));
        Assert.Null(await fixture.Sessions.FindAsync(roomId, default));
        Assert.Empty(await fixture.PublicMatches.ListOpenAsync(default));
        Assert.Equal(new LobbySummaryDto(1, 0), await HomeEndpoints.GetSummaryAsync(fixture.Lobby, fixture.Sessions, default));
        Assert.Null(await fixture.Ladder.GetMatchResultAsync(roomId, default));
        Assert.Equal(MatchmakingStates.Queued, (await alice.EnqueueMatchmaking("alice", await QueueDeckAsync())).State);
        Assert.Equal(MatchmakingStates.Cancelled, (await alice.CancelMatchmaking("alice")).State);
        Assert.Equal(MatchmakingStates.Queued, (await alice.EnqueueRankedMatchmaking("alice", await QueueDeckAsync())).State);
        Assert.Equal(MatchmakingStates.Cancelled, (await alice.CancelRankedMatchmaking("alice")).State);
    }

    [Fact]
    public async Task MovingFromSoloWaitingRoomToAnotherRoomClosesTheOldRoom()
    {
        var fixture = new SocialLobbyFixture();
        await fixture.CompleteRecordedMatchesAsync("alice");
        var (alice, _) = await fixture.Register("alice");
        var first = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatch("alice"));

        var second = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatch("alice"));

        Assert.Null(await fixture.Sessions.FindAsync(first.Match.RoomId, default));
        Assert.Equal(1, fixture.Sessions.ActiveCount);
        Assert.Equal(second.Match.RoomId, Assert.Single(await fixture.PublicMatches.ListOpenAsync(default)).RoomId);
        await alice.LeaveRoom();
        Assert.Equal(0, fixture.Sessions.ActiveCount);
        Assert.Equal(MatchmakingStates.Queued, (await alice.EnqueueMatchmaking("alice", await QueueDeckAsync())).State);
        Assert.Equal(MatchmakingStates.Cancelled, (await alice.CancelMatchmaking("alice")).State);
        Assert.Equal(MatchmakingStates.Queued, (await alice.EnqueueRankedMatchmaking("alice", await QueueDeckAsync())).State);
        Assert.Equal(MatchmakingStates.Cancelled, (await alice.CancelRankedMatchmaking("alice")).State);
    }

    [Fact]
    public async Task SocialLobbyTracksPresenceAcrossTabsQueuesAndRooms()
    {
        var fixture = new SocialLobbyFixture();
        Assert.Equal(new LobbySummaryDto(0, 0), await HomeEndpoints.GetSummaryAsync(fixture.Lobby, fixture.Sessions, default));
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        await fixture.CompleteRecordedMatchesAsync("alice", "bob");
        var secondTab = fixture.Connect("alice-second").Hub;
        Assert.True((await secondTab.Authenticate("alice", SocialLobbyFixture.Key)).Authenticated);
        await fixture.Ladder.SetAvatarAsync("alice", "OGN-001", default);

        var online = await bob.ListOnlinePlayers();
        Assert.Equal(2, online.Count);
        Assert.Equal(new LobbySummaryDto(online.Count, 0), await HomeEndpoints.GetSummaryAsync(fixture.Lobby, fixture.Sessions, default));
        Assert.Equal(new PresenceDto("alice", "LOBBY"), Assert.Single(fixture.Events.PresenceMessages, entry => entry.Handle == "alice"));
        Assert.Equal(MatchmakingStates.Queued, (await secondTab.EnqueueMatchmaking("alice", await QueueDeckAsync())).State);
        Assert.Equal("BUSY", (await bob.ListOnlinePlayers()).Players[0].Status);
        Assert.Equal(ErrorCodes.PlayerBusy, (await bob.InvitePlayer("alice", new())).ErrorCode);
        await alice.OnDisconnectedAsync(null);
        Assert.Equal("BUSY", (await bob.ListOnlinePlayers()).Players[0].Status);
        await secondTab.CancelMatchmaking("alice");
        Assert.Equal(MatchmakingStates.Queued, (await secondTab.EnqueueRankedMatchmaking("alice", await QueueDeckAsync())).State);
        await secondTab.CancelRankedMatchmaking("alice");
        await fixture.Sessions.GetOrCreatePlayerRoomAsync("RB-LOBBY", default);
        await secondTab.JoinRoom("RB-LOBBY", "alice");
        await bob.JoinRoom("RB-LOBBY", "bob");
        Assert.Equal(new LobbySummaryDto(2, 1), await HomeEndpoints.GetSummaryAsync(fixture.Lobby, fixture.Sessions, default));
        var player = (await bob.ListOnlinePlayers()).Players[0];
        Assert.Equal(new OnlinePlayerDto("alice", "IN_MATCH", "OGN-001", "白银", 1000, "alice"), player);
        await secondTab.LeaveRoom();
        await secondTab.OnDisconnectedAsync(null);

        Assert.Equal(new[] { "LOBBY", "BUSY", "LOBBY", "BUSY", "LOBBY", "WAITING", "IN_MATCH", "LOBBY", "OFFLINE" },
            fixture.Events.PresenceMessages.Where(entry => entry.Handle == "alice").Select(entry => entry.Status));
        Assert.Equal(1, (await bob.ListOnlinePlayers()).Count);
        Assert.Equal(new LobbySummaryDto(1, 1), await HomeEndpoints.GetSummaryAsync(fixture.Lobby, fixture.Sessions, default));
    }

    [Theory]
    [InlineData(MatchFormats.Constructed)]
    [InlineData(MatchFormats.Sealed)]
    public async Task SocialLobbyPublishesWaitingUntilAnotherPlayerTakesTheSeat(string format)
    {
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        Assert.True((await alice.RequestFriend("bob")).Accepted);
        Assert.True((await bob.RespondFriend("alice", true)).Accepted);
        var options = new CreatePublicMatchOptionsDto(format, format == MatchFormats.Sealed ? "OGN" : null);
        var created = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatchWithOptions("alice", options));
        var roomId = created.Match.RoomId;

        Assert.Equal("WAITING", (await bob.ListOnlinePlayers()).Players.Single(p => p.Handle == "alice").Status);
        Assert.Equal("WAITING", Assert.Single((await bob.ListFriends()).Friends).Status);
        Assert.Equal(ErrorCodes.PlayerBusy, (await bob.InvitePlayer("alice", new())).ErrorCode);
        Assert.Equal(ErrorCodes.PlayerBusy, (await alice.InvitePlayer("bob", new())).ErrorCode);
        Assert.Equal(new PresenceDto("alice", "WAITING"), fixture.Events.PresenceMessages.Last());

        await bob.JoinRoom(roomId, "bob");
        await bob.JoinRoom(roomId, "bob");

        Assert.All((await bob.ListOnlinePlayers()).Players, player => Assert.Equal("IN_MATCH", player.Status));
        Assert.Equal("IN_MATCH", Assert.Single((await bob.ListFriends()).Friends).Status);
        Assert.Equal(["LOBBY", "WAITING", "IN_MATCH"], fixture.Events.PresenceMessages
            .Where(entry => entry.Handle == "alice").Select(entry => entry.Status));
        Assert.Equal(["LOBBY", "IN_MATCH"], fixture.Events.PresenceMessages
            .Where(entry => entry.Handle == "bob").Select(entry => entry.Status));
    }

    [Fact]
    public async Task SocialLobbyDoesNotAdvertisePracticeAsWaitingForAnotherPlayer()
    {
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        var created = Assert.IsType<CreatePublicMatchResultDto>(
            await alice.CreatePublicMatchWithOptions("alice", new(Practice: true)));
        Assert.Empty(await alice.ListPublicMatches());
        Assert.Empty(await fixture.PublicMatches.ListOpenAsync(default));
        Assert.Null(await alice.PreviewRoom(created.Match.RoomId));
        Assert.Equal("BUSY", Assert.Single((await alice.ListOnlinePlayers()).Players).Status);
        Assert.Equal(["LOBBY", "BUSY"], fixture.Events.PresenceMessages.Select(entry => entry.Status));
    }

    [Fact]
    public async Task MissingRoomPreviewAndJoinDoNotCreateASeatOrConsumeCapacity()
    {
        var journal = new RecordingMatchJournal();
        var fixture = new SocialLobbyFixture(journal);
        var (alice, clients) = await fixture.Register("alice");

        Assert.Null(await alice.PreviewRoom(" rb-absent "));
        await alice.JoinRoom(" rb-absent ", "alice");

        Assert.Equal(2, clients.CallerClient.Errors.Count);
        Assert.All(clients.CallerClient.Errors, message =>
        {
            Assert.Equal("RB-ABSENT", message.RoomId);
            Assert.Equal(new ErrorDto(ErrorCodes.MatchNotFound, "找不到房间，请核对房间号。"), message.Payload);
        });
        Assert.Empty(clients.CallerClient.JoinedMessages);
        Assert.Empty(clients.CallerClient.Snapshots);
        Assert.Empty(clients.CallerClient.Prompts);
        Assert.Empty(journal.Entries);
        Assert.Null(await fixture.Sessions.FindAsync("RB-ABSENT", default));
        Assert.Empty(fixture.Connections.RoomIdsFor("alice"));
        Assert.Equal(0, fixture.Sessions.ActiveCount);
        Assert.Empty(await fixture.PublicMatches.ListOpenAsync(default));
        Assert.NotNull(await alice.CreatePublicMatch("alice"));
    }

    [Theory]
    [InlineData(MatchFormats.Constructed)]
    [InlineData(MatchFormats.Sealed)]
    public async Task RoomSpectatorSettingSurvivesListingColdPreviewAndJoining(string format)
    {
        var fixture = new SocialLobbyFixture(recoveryEnabled: true);
        var (alice, _) = await fixture.Register("alice");
        var options = new CreatePublicMatchOptionsDto(format,
            SetCode: format == MatchFormats.Sealed ? "OGN" : null, AllowSpectators: false);
        var created = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatchWithOptions("alice", options));
        var id = created.Match.RoomId;
        Assert.False(created.Match.AllowSpectators);
        Assert.False(Assert.Single(await alice.ListPublicMatches()).AllowSpectators);
        var preview = Assert.IsType<RoomPreviewDto>(await alice.PreviewRoom(id));
        Assert.False(preview.AllowSpectators);
        var (json, binary) = GameHubMessagePackTests.Protocols();
        foreach (var protocol in new[] { json, binary })
        {
            Assert.False(GameHubMessagePackTests.ReadCompletion(protocol, created)
                .GetProperty("match").GetProperty("allowSpectators").GetBoolean());
            Assert.False(GameHubMessagePackTests.ReadCompletion(protocol, preview).GetProperty("allowSpectators").GetBoolean());
        }

        await alice.OnDisconnectedAsync(null);
        await fixture.RestartFromRecovery(id);
        var (bob, _) = await fixture.Register("bob");
        var cold = Assert.IsType<RoomPreviewDto>(await bob.PreviewRoom(id));
        Assert.Equal(preview.RoomId, cold.RoomId);
        Assert.Equal(preview.AllowSpectators, cold.AllowSpectators);
        Assert.False(preview.CanJoin);
        Assert.True(cold.CanJoin);
        Assert.Null(await fixture.Sessions.FindAsync(id, default));
        await bob.JoinRoom(id, "bob");
        var room = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(id, default));
        Assert.False(room.AllowSpectators);
        Assert.True(room.RewindAllowed);
        Assert.Equal(2, room.Players.Count);
    }

    [Fact]
    public async Task RoomPreviewDoesNotReserveTheLastSeatOrExposePrivatePlayerData()
    {
        var journal = new RecordingMatchJournal();
        var fixture = new SocialLobbyFixture(journal);
        var (alice, _) = await fixture.Register("alice");
        var (bob, b) = await fixture.Register("bob");
        var (carol, c) = await fixture.Register("carol");
        var room = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatch("alice")).Match.RoomId;
        var preview = Assert.IsType<RoomPreviewDto>(await bob.PreviewRoom($" {room.ToLowerInvariant()} "));
        Assert.Equal((room, "constructed", 1, true), (preview.RoomId, preview.RoomType, preview.OpenSeats, preview.CanJoin));
        Assert.Equal(preview.Players, (await carol.PreviewRoom(room))!.Players);
        var wire = System.Text.Json.JsonSerializer.SerializeToElement(preview, System.Text.Json.JsonSerializerOptions.Web);
        Assert.Equal(["allowSpectators", "bestOf", "canJoin", "canSpectate", "capacity", "createdAt", "format",
            "gameNumber", "hasPassword", "hostPlayerId", "mode", "openSeats", "openingRule", "phase", "players",
            "requiresJoinPassword", "requiresSpectatorPassword", "roomId", "roomType", "seatCount", "seatPolicy",
            "status", "turn", "twoPlayerDraft"], wire.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["handle", "score", "seat"], wire.GetProperty("players")[0].EnumerateObject().Select(p => p.Name).Order());
        Assert.False(wire.GetProperty("hasPassword").GetBoolean());
        Assert.True(wire.GetProperty("allowSpectators").GetBoolean());
        Assert.Single(journal.Entries);
        Assert.Single(await fixture.PublicMatches.ListOpenAsync(default));
        Assert.Empty(fixture.Connections.RoomIdsFor("bob"));
        Assert.Empty(fixture.Connections.RoomIdsFor("carol"));

        await Task.WhenAll(bob.JoinRoom(room, "bob"), carol.JoinRoom(room, "carol"));

        Assert.Single(b.CallerClient.JoinedMessages.Concat(c.CallerClient.JoinedMessages));
        var error = Assert.Single(b.CallerClient.Errors.Concat(c.CallerClient.Errors));
        Assert.Equal(ErrorCodes.RoomFull, Assert.IsType<ErrorDto>(error.Payload).Code);
        Assert.Equal(2, journal.Entries.Count);
        Assert.Equal(["LOBBY", "WAITING", "IN_MATCH"], fixture.Events.PresenceMessages
            .Where(entry => entry.Handle == "alice").Select(entry => entry.Status));
        Assert.True(await alice.PreviewRoom(room) is { OpenSeats: 0, CanJoin: false, Phase: "preparing" });
        Assert.Empty(await fixture.PublicMatches.ListOpenAsync(default));
    }

    [Fact]
    public async Task RoomPreviewLeavesColdWaitingRoomUnloadedUntilSecondPlayerJoins()
    {
        var fixture = new SocialLobbyFixture(recoveryEnabled: true);
        var (alice, _) = await fixture.Register("alice");
        var room = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatch("alice")).Match.RoomId;
        await alice.OnDisconnectedAsync(null);
        await fixture.RestartFromRecovery(room);
        var (bob, clients) = await fixture.Register("bob");

        Assert.True(await bob.PreviewRoom(room) is { RoomType: "constructed", OpenSeats: 1, CanJoin: true } cold
            && cold.RoomId == room);
        Assert.Null(await fixture.Sessions.FindAsync(room, default));
        await bob.JoinRoom(room, "bob");

        Assert.Empty(clients.CallerClient.Errors);
        Assert.Equal("P2", Assert.IsType<PlayerSessionDto>(Assert.Single(clients.CallerClient.JoinedMessages).Payload).Seat);
        var restored = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(room, default));
        Assert.Equal(["alice", "bob"], restored.Players);
        Assert.Equal(2, restored.EventSequence);
    }

    [Theory]
    [InlineData("   ", ErrorCodes.InvalidPayload)]
    [InlineData("RB-BAD/ROOM", ErrorCodes.InvalidPayload)]
    [InlineData("RB-MISSING", ErrorCodes.MatchNotFound)]
    public async Task InvalidRoomSwitchLeavesCurrentRoomAndLobbyPresenceUnchanged(string invalidRoomId, string expectedCode)
    {
        var fixture = new SocialLobbyFixture();
        var (alice, clients) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var created = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatch("alice"));

        await alice.JoinRoom(invalidRoomId, "alice");

        Assert.NotNull(await fixture.Sessions.FindAsync(created.Match.RoomId, default));
        Assert.Equal(1, fixture.Sessions.ActiveCount);
        Assert.True(fixture.Connections.IsInRoom("alice", created.Match.RoomId));
        Assert.Equal(created.Match.RoomId, Assert.Single(await fixture.PublicMatches.ListOpenAsync(default)).RoomId);
        Assert.Equal("WAITING", Assert.Single((await bob.ListOnlinePlayers()).Players, player => player.Handle == "alice").Status);
        Assert.Equal(new[] { "LOBBY", "WAITING" }, fixture.Events.PresenceMessages
            .Where(entry => entry.Handle == "alice").Select(entry => entry.Status));
        Assert.Equal(expectedCode, Assert.IsType<ErrorDto>(Assert.Single(clients.CallerClient.Errors).Payload).Code);
    }

    [Fact]
    public async Task FullDestinationPreservesSoloRoomAndWaitingPresence()
    {
        var fixture = new SocialLobbyFixture();
        var (alice, clients) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var secondTab = fixture.Connect("alice-second-tab").Hub;
        Assert.True((await secondTab.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        const string fullRoom = "FULL-DESTINATION";
        var full = await fixture.Sessions.GetOrCreatePlayerRoomAsync(fullRoom, default);
        await full.EnsurePlayerAsync("bob", default);
        await full.EnsurePlayerAsync("carol", default);
        var created = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatch("alice"));
        await secondTab.JoinRoom(created.Match.RoomId, "alice");

        await alice.JoinRoom(fullRoom, "alice");

        Assert.NotNull(await fixture.Sessions.FindAsync(created.Match.RoomId, default));
        Assert.Equal(2, fixture.Sessions.ActiveCount);
        Assert.Equal(created.Match.RoomId, Assert.Single(await fixture.PublicMatches.ListOpenAsync(default)).RoomId);
        Assert.Equal("WAITING", Assert.Single((await bob.ListOnlinePlayers()).Players, player => player.Handle == "alice").Status);
        Assert.Equal(ErrorCodes.RoomFull, Assert.IsType<ErrorDto>(Assert.Single(clients.CallerClient.Errors).Payload).Code);
    }

    [Fact]
    public async Task ClosingSoloRoomOnOneTabPreservesAnotherTabMatchPresence()
    {
        var fixture = new SocialLobbyFixture();
        var (alice, clients) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var secondTab = fixture.Connect("alice-match-tab").Hub;
        Assert.True((await secondTab.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        const string activeRoom = "ALICE-OTHER-TAB-MATCH";
        await fixture.Sessions.GetOrCreatePlayerRoomAsync(activeRoom, default);
        await secondTab.JoinRoom(activeRoom, "alice");
        await bob.JoinRoom(activeRoom, "bob");
        var waitingRoom = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatch("alice")).Match.RoomId;
        Assert.Equal("IN_MATCH", Assert.Single((await bob.ListOnlinePlayers()).Players,
            player => player.Handle == "alice").Status);

        var nextRoom = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatch("alice")).Match.RoomId;

        Assert.Null(await fixture.Sessions.FindAsync(waitingRoom, default));
        Assert.NotNull(await fixture.Sessions.FindAsync(activeRoom, default));
        Assert.Single(await fixture.PublicMatches.ListOpenAsync(default), match => match.RoomId == nextRoom);
        await alice.LeaveRoom();
        Assert.Empty(await fixture.PublicMatches.ListOpenAsync(default));
        Assert.Equal("IN_MATCH", Assert.Single((await bob.ListOnlinePlayers()).Players,
            player => player.Handle == "alice").Status);
        Assert.Null(await fixture.Sessions.FindAsync(nextRoom, default));
        Assert.Empty(clients.CallerClient.Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LobbyKeepsCancellationWhenAnEnqueuePushIsDelayed(bool ranked)
    {
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        await fixture.CompleteRecordedMatchesAsync("alice", "bob");
        var pause = new PausedStoreOperation();
        var otherTab = fixture.Connect("alice-second", _ => pause.WaitAsync(default).AsTask()).Hub;
        Assert.True((await otherTab.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);

        var enqueue = ranked ? otherTab.EnqueueRankedMatchmaking("alice", await QueueDeckAsync()) : otherTab.EnqueueMatchmaking("alice", await QueueDeckAsync());
        try
        {
            await pause.Started.Task.WaitAsync(HangLimit);
            Assert.Equal("BUSY", (await bob.ListOnlinePlayers()).Players.Single(player => player.Handle == "alice").Status);
            var cancel = ranked ? alice.CancelRankedMatchmaking("alice") : alice.CancelMatchmaking("alice");
            Assert.Equal(MatchmakingStates.Cancelled, (await cancel.WaitAsync(HangLimit)).State);
        }
        finally { pause.Continue.TrySetResult(); }

        Assert.Equal(MatchmakingStates.Cancelled, (await enqueue.WaitAsync(HangLimit)).State);
        Assert.Equal("LOBBY", (await bob.ListOnlinePlayers()).Players.Single(player => player.Handle == "alice").Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnqueueReceiptReflectsBackgroundMatchWhenItsQueuedPushIsDelayed(bool ranked)
    {
        var fixture = new SocialLobbyFixture();
        await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        await fixture.CompleteRecordedMatchesAsync("alice", "bob");
        var pause = new PausedStoreOperation();
        var otherTab = fixture.Connect("alice-second", _ => pause.WaitAsync(default).AsTask()).Hub;
        Assert.True((await otherTab.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);

        var enqueue = ranked ? otherTab.EnqueueRankedMatchmaking("alice", await QueueDeckAsync()) : otherTab.EnqueueMatchmaking("alice", await QueueDeckAsync());
        MatchmakingQueueResult match;
        try
        {
            await pause.Started.Task.WaitAsync(HangLimit);
            using (await fixture.Sessions.AccountOperations.BeginAsync(default, "alice"))
            {
                var bobReceipt = await (ranked ? bob.EnqueueRankedMatchmaking("bob", await QueueDeckAsync()) : bob.EnqueueMatchmaking("bob", await QueueDeckAsync()))
                    .WaitAsync(HangLimit);
                Assert.Equal(MatchmakingStates.Queued, bobReceipt.State);
            }
            match = Assert.IsType<MatchmakingQueueResult>(await fixture.MatchWaitingAsync(ranked));
            Assert.Equal(MatchmakingStates.Matched, match.State);
        }
        finally { pause.Continue.TrySetResult(); }

        var receipt = await enqueue.WaitAsync(HangLimit);
        Assert.Equal(MatchmakingStates.Matched, receipt.State);
        Assert.Equal(match.RoomId, receipt.RoomId);
        Assert.Equal("bob", receipt.OpponentPlayerId);
        Assert.Equal("alice", receipt.PlayerSession?.PlayerId);
    }

    [Theory]
    [InlineData("ban")]
    [InlineData("reset")]
    [InlineData("change")]
    public async Task ForcedDisconnectClearsBothQueuesBeforeSignInCanResume(string action)
    {
        const string newKey = "new-registered-test-account-key";
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        var (admin, _) = await fixture.Register("admin");
        await fixture.CompleteRecordedMatchesAsync("alice", "bob");
        Assert.True((await admin.SignIn("admin", SocialLobbyFixture.Key)).Authenticated);
        var previousTab = fixture.Connect("alice-previous").Hub;
        Assert.True((await previousTab.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        Assert.True((await alice.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        Assert.Equal(MatchmakingStates.Queued, (await previousTab.EnqueueMatchmaking("alice", await QueueDeckAsync())).State);
        Assert.Equal(MatchmakingStates.Queued, (await previousTab.EnqueueRankedMatchmaking("alice", await QueueDeckAsync())).State);

        var result = await (action switch
        {
            "ban" => admin.AdminBan("alice", "test reason"),
            "reset" => admin.AdminResetPassword("alice", newKey),
            _ => alice.ChangePassword(SocialLobbyFixture.Key, newKey)
        });
        Assert.True(result.Accepted);
        Assert.True(Assert.IsType<TestHubCallerContext>(previousTab.Context).Aborted);
        Assert.Equal(action != "change", Assert.IsType<TestHubCallerContext>(alice.Context).Aborted);
        if (action == "ban") Assert.True((await admin.AdminUnban("alice")).Accepted);

        var nextTab = fixture.Connect("alice-reconnected").Hub;
        Assert.True((await nextTab.SignIn("alice", action == "ban" ? SocialLobbyFixture.Key : newKey)).Authenticated);
        var (bob, _) = await fixture.Register("bob");
        Assert.Equal(MatchmakingStates.Queued, (await bob.EnqueueMatchmaking("bob", await QueueDeckAsync())).State);
        Assert.Equal(MatchmakingStates.Queued, (await bob.EnqueueRankedMatchmaking("bob", await QueueDeckAsync())).State);
        Assert.Null(await fixture.MatchWaitingAsync(false));
        Assert.Null(await fixture.MatchWaitingAsync(true));
        Assert.Equal("LOBBY", (await bob.ListOnlinePlayers()).Players.Single(player => player.Handle == "alice").Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BothMatchedPlayersCanEnterWhenEnqueuingConnectionCancelsDuringLobbyPush(bool ranked)
    {
        var deck = await QueueDeckAsync();
        var fixture = new SocialLobbyFixture();
        await fixture.CompleteRecordedMatchesAsync("alice", "bob");
        var (opponent, opponentClients) = await fixture.Register("alice");
        var queued = await (ranked ? opponent.EnqueueRankedMatchmaking("alice", deck) : opponent.EnqueueMatchmaking("alice", deck));
        Assert.Equal(MatchmakingStates.Queued, queued.State);
        opponentClients.CallerClient.MatchmakingMessages.Clear();

        using var cancellation = new CancellationTokenSource();
        var cancelDuringLobbyPush = false;
        var opponentGroup = GameHub.MatchmakingPlayerGroup("alice", ranked);
        var (entrant, entrantClients, _) = fixture.Connect("bob", connectionAborted: cancellation.Token,
            routeGroup: group =>
            {
                if (cancelDuringLobbyPush && group == SocialLobby.AllAccounts) cancellation.Cancel();
                return group == opponentGroup ? opponentClients.CallerClient : null;
            });
        Assert.True((await entrant.Register("bob", SocialLobbyFixture.Key)).Authenticated);
        cancelDuringLobbyPush = true;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ranked
            ? entrant.EnqueueRankedMatchmaking("bob", deck) : entrant.EnqueueMatchmaking("bob", deck));
        Assert.Empty(entrantClients.CallerClient.MatchmakingMessages);
        var matched = Assert.IsType<MatchmakingStatusDto>(Assert.Single(opponentClients.CallerClient.MatchmakingMessages).Payload);
        Assert.Equal(MatchmakingStates.Matched, matched.State);
        Assert.Equal("bob", matched.OpponentPlayerId);
        var roomId = Assert.IsType<string>(matched.RoomId);
        var seat = Assert.IsType<PlayerSessionDto>(matched.PlayerSession);
        Assert.Equal("alice", seat.PlayerId);

        await opponent.Reconnect(roomId, "alice", seat.ReconnectToken);
        var joined = Assert.Single(opponentClients.CallerClient.JoinedMessages);
        Assert.Equal(roomId, joined.RoomId);
        Assert.Equal("alice", Assert.IsType<PlayerSessionDto>(joined.Payload).PlayerId);

        await entrant.OnDisconnectedAsync(null);
        var reconnected = fixture.Connect("bob-reconnected");
        Assert.True((await reconnected.Hub.SignIn("bob", SocialLobbyFixture.Key)).Authenticated);
        var replayed = Assert.IsType<MatchmakingStatusDto>(Assert.Single(reconnected.Clients.CallerClient.MatchmakingMessages).Payload);
        Assert.Equal(MatchmakingStates.Matched, replayed.State);
        Assert.Equal(roomId, replayed.RoomId);
        Assert.Equal("alice", replayed.OpponentPlayerId);
        var reconnectedSeat = Assert.IsType<PlayerSessionDto>(replayed.PlayerSession);
        Assert.Equal("bob", reconnectedSeat.PlayerId);
        Assert.NotEqual(seat.ReconnectToken, reconnectedSeat.ReconnectToken);
        Assert.Single(reconnected.Clients.CallerClient.MatchmakingMessages);
        await reconnected.Hub.Reconnect(roomId, "bob", reconnectedSeat.ReconnectToken);
        Assert.Equal(roomId, Assert.Single(reconnected.Clients.CallerClient.JoinedMessages).RoomId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewLobbyTabDoesNotReceiveMatchForASeatAlreadyEntered(bool ranked)
    {
        var deck = await QueueDeckAsync();
        var fixture = new SocialLobbyFixture();
        await fixture.CompleteRecordedMatchesAsync("alice", "bob");
        var (alice, aliceClients) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        await (ranked ? bob.EnqueueRankedMatchmaking("bob", deck) : bob.EnqueueMatchmaking("bob", deck));
        var match = await (ranked ? alice.EnqueueRankedMatchmaking("alice", deck) : alice.EnqueueMatchmaking("alice", deck));
        var roomId = Assert.IsType<string>(match.RoomId);
        await alice.JoinRoom(roomId, "alice");
        Assert.Equal(roomId, Assert.Single(aliceClients.CallerClient.JoinedMessages).RoomId);

        var secondTab = fixture.Connect("alice-second");
        Assert.True((await secondTab.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        Assert.Empty(secondTab.Clients.CallerClient.MatchmakingMessages);

        await alice.OnDisconnectedAsync(null);
        var thirdTab = fixture.Connect("alice-third");
        Assert.True((await thirdTab.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        Assert.Empty(thirdTab.Clients.CallerClient.MatchmakingMessages);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ReplayedMatchmakingSeatRestoresInMatchPresenceAndRejectsInvite(bool ranked, bool unenteredPlayerSignsInFirst)
    {
        var fixture = new SocialLobbyFixture(recoveryEnabled: true);
        await fixture.CompleteRecordedMatchesAsync("alice", "bob");
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var match = ranked
            ? await bob.EnqueueRankedMatchmaking("bob", await QueueDeckAsync())
            : await bob.EnqueueMatchmaking("bob", await QueueDeckAsync());
        Assert.Equal(MatchmakingStates.Queued, match.State);
        var paired = ranked
            ? await alice.EnqueueRankedMatchmaking("alice", await QueueDeckAsync())
            : await alice.EnqueueMatchmaking("alice", await QueueDeckAsync());
        var room = Assert.IsType<string>(paired.RoomId);
        await alice.JoinRoom(room, "alice");
        await alice.OnDisconnectedAsync(null);
        await bob.OnDisconnectedAsync(null);
        await fixture.RestartFromRecovery(room);

        var (idlePlayer, idleClients) = await fixture.Register("carol");
        var aliceRestored = fixture.Connect("alice-restored");
        if (!unenteredPlayerSignsInFirst) await ReconnectAlice();

        // The same public calls must reveal nothing before or after a participant restores the game.
        Assert.Null(await idlePlayer.PreviewRoom(room));
        await idlePlayer.JoinRoom(room, "carol");
        Assert.Equal(2, idleClients.CallerClient.Errors.Count);
        Assert.All(idleClients.CallerClient.Errors, message =>
            Assert.Equal(new ErrorDto(ErrorCodes.MatchNotFound, "找不到房间，请核对房间号。"), message.Payload));
        Assert.Empty(idleClients.CallerClient.JoinedMessages);
        Assert.Equal(unenteredPlayerSignsInFirst, await fixture.Sessions.FindAsync(room, default) is null);
        var resumed = fixture.Connect("bob-restored");
        var beforeSignIn = fixture.Events.PresenceMessages.Count;
        Assert.True((await resumed.Hub.SignIn("bob", SocialLobbyFixture.Key)).Authenticated);
        var replay = Assert.IsType<MatchmakingStatusDto>(
            Assert.Single(resumed.Clients.CallerClient.MatchmakingMessages).Payload);
        Assert.Equal(MatchmakingStates.Matched, replay.State);
        Assert.Equal("BUSY", (await idlePlayer.ListOnlinePlayers()).Players.Single(player => player.Handle == "bob").Status);
        Assert.Equal(room, replay.RoomId);
        Assert.Equal("alice", replay.OpponentPlayerId);
        Assert.Equal(["BUSY"], fixture.Events.PresenceMessages.Skip(beforeSignIn)
            .Where(message => message.Handle == "bob").Select(message => message.Status));
        var quickBusy = await resumed.Hub.EnqueueMatchmaking("bob", await QueueDeckAsync());
        var rankedBusy = await resumed.Hub.EnqueueRankedMatchmaking("bob", await QueueDeckAsync());
        Assert.Equal((MatchmakingStates.Rejected, ErrorCodes.PlayerBusy), (quickBusy.State, quickBusy.ErrorCode));
        Assert.Equal((MatchmakingStates.Rejected, ErrorCodes.PlayerBusy), (rankedBusy.State, rankedBusy.ErrorCode));

        Assert.Equal("LOBBY", (await resumed.Hub.ListOnlinePlayers()).Players.Single(player => player.Handle == "carol").Status);
        Assert.Equal(ErrorCodes.PlayerBusy, (await idlePlayer.InvitePlayer("bob", new())).ErrorCode);
        Assert.Equal(ErrorCodes.PlayerBusy, (await resumed.Hub.InvitePlayer("carol", new())).ErrorCode);
        if (unenteredPlayerSignsInFirst) await ReconnectAlice();
        Assert.Single(resumed.Clients.CallerClient.MatchmakingMessages);
        await resumed.Hub.Reconnect(room, "bob", Assert.IsType<PlayerSessionDto>(replay.PlayerSession).ReconnectToken);
        Assert.Equal(room, Assert.Single(resumed.Clients.CallerClient.JoinedMessages).RoomId);
        Assert.Equal("BUSY", (await idlePlayer.ListOnlinePlayers()).Players.Single(player => player.Handle == "bob").Status);
        if (ranked && unenteredPlayerSignsInFirst)
        {
            // The login restored a seating room before either player entered it.
            Assert.True((await aliceRestored.Hub.Ready(room, "alice", "ready")).Accepted);
            Assert.True((await resumed.Hub.Ready(room, "bob", "ready")).Accepted);
            Assert.Equal(room, Assert.Single(fixture.Sessions.LiveMatchmakingClocks()).RoomId);
        }
        await aliceRestored.Hub.OnDisconnectedAsync(null);
        await resumed.Hub.OnDisconnectedAsync(null);
        await fixture.RestartFromRecovery(room);
        Assert.NotNull(await fixture.Sessions.GetOrCreateAsync(room, default));

        var afterEntry = fixture.Connect("bob-entered-before-restart");
        Assert.True((await afterEntry.Hub.SignIn("bob", SocialLobbyFixture.Key)).Authenticated);
        Assert.Empty(afterEntry.Clients.CallerClient.MatchmakingMessages);

        async Task ReconnectAlice()
        {
            Assert.True((await aliceRestored.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
            Assert.Empty(aliceRestored.Clients.CallerClient.MatchmakingMessages);
            await aliceRestored.Hub.Reconnect(room, "alice",
                Assert.IsType<PlayerSessionDto>(paired.PlayerSession).ReconnectToken);
            Assert.Equal(room, Assert.Single(aliceRestored.Clients.CallerClient.JoinedMessages).RoomId);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnteredAndLeftRoomDoesNotReceiveMatchmakingReplay(bool ranked)
    {
        var deck = await QueueDeckAsync();
        var fixture = new SocialLobbyFixture();
        await fixture.CompleteRecordedMatchesAsync("alice", "bob");
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        await (ranked ? bob.EnqueueRankedMatchmaking("bob", deck) : bob.EnqueueMatchmaking("bob", deck));
        var match = await (ranked ? alice.EnqueueRankedMatchmaking("alice", deck) : alice.EnqueueMatchmaking("alice", deck));
        var roomId = Assert.IsType<string>(match.RoomId);
        await alice.OnDisconnectedAsync(null);

        var resumed = fixture.Connect("alice-new");
        Assert.True((await resumed.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        var replay = Assert.IsType<MatchmakingStatusDto>(Assert.Single(resumed.Clients.CallerClient.MatchmakingMessages).Payload);
        Assert.Equal(MatchmakingStates.Matched, replay.State);
        Assert.Equal(roomId, replay.RoomId);
        await resumed.Hub.Reconnect(roomId, "alice", Assert.IsType<PlayerSessionDto>(replay.PlayerSession).ReconnectToken);
        Assert.Equal(roomId, Assert.Single(resumed.Clients.CallerClient.JoinedMessages).RoomId);
        await resumed.Hub.LeaveRoom();
        Assert.True((await fixture.Sessions.FindAsync(roomId, default))?.IsUnfinished);
        await resumed.Hub.OnDisconnectedAsync(null);
        var newTab = fixture.Connect("alice-after-leave");
        Assert.True((await newTab.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        Assert.Empty(newTab.Clients.CallerClient.MatchmakingMessages);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LobbySignInSkipsMatchmakingNotificationWhenRoomIsClosing(bool ranked)
    {
        var deck = await QueueDeckAsync();
        var fixture = new SocialLobbyFixture();
        await fixture.CompleteRecordedMatchesAsync("alice", "bob");
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        await (ranked ? bob.EnqueueRankedMatchmaking("bob", deck) : bob.EnqueueMatchmaking("bob", deck));
        var match = await (ranked ? alice.EnqueueRankedMatchmaking("alice", deck) : alice.EnqueueMatchmaking("alice", deck));
        var roomId = Assert.IsType<string>(match.RoomId);

        var pause = new PausedStoreOperation();
        var close = fixture.Sessions.CloseUnfinishedRoomAsync(roomId, async token =>
        {
            await pause.WaitAsync(token);
            return true;
        }, default).AsTask();
        var resumed = fixture.Connect("alice-new");
        Task<AuthResultDto> signIn;
        try
        {
            await pause.Started.Task.WaitAsync(HangLimit);
            signIn = resumed.Hub.SignIn("alice", SocialLobbyFixture.Key);
        }
        finally { pause.Continue.TrySetResult(); }

        Assert.Equal(DevelopmentMatchRemoval.Removed, await close.WaitAsync(HangLimit));
        Assert.True((await signIn.WaitAsync(HangLimit)).Authenticated);
        Assert.Empty(resumed.Clients.CallerClient.MatchmakingMessages);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedRoomGroupJoinLeavesSeatAvailableForMatchmakingReplay(bool ranked)
    {
        var deck = await QueueDeckAsync();
        var fixture = new SocialLobbyFixture();
        await fixture.CompleteRecordedMatchesAsync("alice", "bob");
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        await (ranked ? bob.EnqueueRankedMatchmaking("bob", deck) : bob.EnqueueMatchmaking("bob", deck));
        var match = await (ranked ? alice.EnqueueRankedMatchmaking("alice", deck) : alice.EnqueueMatchmaking("alice", deck));
        var roomId = Assert.IsType<string>(match.RoomId);
        var token = Assert.IsType<PlayerSessionDto>(match.PlayerSession).ReconnectToken;
        var failed = fixture.Connect("alice-failed", beforeGroupAdd: (group, _) =>
            group.StartsWith("room:", StringComparison.Ordinal)
                ? Task.FromException(new OperationCanceledException())
                : Task.CompletedTask);
        Assert.True((await failed.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        await Assert.ThrowsAsync<OperationCanceledException>(() => failed.Hub.Reconnect(roomId, "alice", token));
        await failed.Hub.OnDisconnectedAsync(null);

        var recovered = fixture.Connect("alice-recovered");
        Assert.True((await recovered.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        var replay = Assert.IsType<MatchmakingStatusDto>(
            Assert.Single(recovered.Clients.CallerClient.MatchmakingMessages).Payload);
        Assert.Equal(MatchmakingStates.Matched, replay.State);
        Assert.Equal(roomId, replay.RoomId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplaySeatRejectsBothQueuesAndRemainsAvailableForAnotherSignIn(bool ranked)
    {
        var deck = await QueueDeckAsync();
        var fixture = new SocialLobbyFixture();
        await fixture.CompleteRecordedMatchesAsync("alice", "bob");
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        await (ranked ? bob.EnqueueRankedMatchmaking("bob", deck) : bob.EnqueueMatchmaking("bob", deck));
        var match = await (ranked ? alice.EnqueueRankedMatchmaking("alice", deck) : alice.EnqueueMatchmaking("alice", deck));
        var roomId = Assert.IsType<string>(match.RoomId);
        await alice.OnDisconnectedAsync(null);

        var recovered = fixture.Connect("alice-recovered");
        Assert.True((await recovered.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        var replay = Assert.IsType<MatchmakingStatusDto>(
            Assert.Single(recovered.Clients.CallerClient.MatchmakingMessages).Payload);
        Assert.Equal(roomId, replay.RoomId);
        Assert.Equal(MatchmakingStates.Matched, replay.State);
        var quick = await recovered.Hub.EnqueueMatchmaking("alice", deck);
        var rankedResult = await recovered.Hub.EnqueueRankedMatchmaking("alice", deck);
        Assert.Equal((MatchmakingStates.Rejected, ErrorCodes.PlayerBusy), (quick.State, quick.ErrorCode));
        Assert.Equal((MatchmakingStates.Rejected, ErrorCodes.PlayerBusy), (rankedResult.State, rankedResult.ErrorCode));
        Assert.Single(recovered.Clients.CallerClient.MatchmakingMessages);
        await recovered.Hub.OnDisconnectedAsync(null);

        var next = fixture.Connect("alice-next");
        Assert.True((await next.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        var replayAgain = Assert.IsType<MatchmakingStatusDto>(
            Assert.Single(next.Clients.CallerClient.MatchmakingMessages).Payload);
        Assert.Equal(MatchmakingStates.Matched, replayAgain.State);
        Assert.Equal(roomId, replayAgain.RoomId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KickDuringGroupJoinDoesNotRestoreRevokedConnection(bool reconnect)
    {
        const string connectionId = "alice-joining";
        var fixture = new SocialLobbyFixture();
        var (admin, _) = await fixture.Register("admin");
        Assert.True((await admin.SignIn("admin", SocialLobbyFixture.Key)).Authenticated);
        var (bob, _) = await fixture.Register("bob");
        var pause = new PausedStoreOperation();
        var (alice, clients, _) = fixture.Connect(connectionId, beforeGroupAdd: (group, _) =>
            group == "room:RB-QUICK" ? pause.WaitAsync(default).AsTask() : Task.CompletedTask);
        Assert.True((await alice.Register("alice", SocialLobbyFixture.Key)).Authenticated);

        var deck = await QueueDeckAsync();
        Assert.Equal(MatchmakingStates.Queued, (await bob.EnqueueMatchmaking("bob", deck)).State);
        var match = await alice.EnqueueMatchmaking("alice", deck);
        Assert.Equal(MatchmakingStates.Matched, match.State);
        var token = Assert.IsType<PlayerSessionDto>(match.PlayerSession).ReconnectToken;

        var joining = reconnect ? alice.Reconnect("rb-quick", "alice", token) : alice.JoinRoom("rb-quick", "alice");
        try
        {
            await pause.Started.Task.WaitAsync(HangLimit);
            Assert.Contains(connectionId, fixture.Connections.ConnectionIdsInRoom("RB-QUICK"));
            var ban = await admin.AdminBan("alice", "test reason").WaitAsync(HangLimit);
            Assert.True(ban.Accepted, ban.Status);
            Assert.True(Assert.IsType<TestHubCallerContext>(alice.Context).Aborted);
        }
        finally { pause.Continue.TrySetResult(); }

        await joining.WaitAsync(HangLimit);
        Assert.False(fixture.Connections.IsRegisteredConnection(connectionId));
        Assert.False(fixture.Connections.IsConnected("alice"));
        Assert.DoesNotContain(connectionId, fixture.Connections.ConnectionIdsInRoom("RB-QUICK"));
        Assert.Empty(clients.CallerClient.JoinedMessages);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellingAfterPairSeatsCommitReturnsMatchBeforeNotificationArrives(bool ranked)
    {
        var deck = await QueueDeckAsync();
        var fixture = new SocialLobbyFixture();
        await fixture.CompleteRecordedMatchesAsync("alice", "bob");
        var waiting = fixture.Connect("alice");
        Assert.True((await waiting.Hub.Register("alice", SocialLobbyFixture.Key)).Authenticated);
        Assert.Equal(MatchmakingStates.Queued, (await (ranked
            ? waiting.Hub.EnqueueRankedMatchmaking("alice", deck) : waiting.Hub.EnqueueMatchmaking("alice", deck))).State);
        waiting.Clients.CallerClient.MatchmakingMessages.Clear();

        var pause = new PausedStoreOperation();
        var delivery = new RecordingGameClient(forwardMatchmaking: async message =>
        {
            await pause.WaitAsync(default);
            // A connection removed during cancellation would miss the group push.
            if (!waiting.Groups.Removed.Contains(("alice", GameHub.MatchmakingPlayerGroup("alice", ranked))))
                await waiting.Clients.CallerClient.Matchmaking(message);
        });
        var entrant = fixture.Connect("bob", routeGroup: group =>
            group == GameHub.MatchmakingPlayerGroup("alice", ranked) ? delivery : null).Hub;
        Assert.True((await entrant.Register("bob", SocialLobbyFixture.Key)).Authenticated);
        var enqueue = ranked ? entrant.EnqueueRankedMatchmaking("bob", deck) : entrant.EnqueueMatchmaking("bob", deck);
        MatchmakingStatusDto cancelled;
        try
        {
            await pause.Started.Task.WaitAsync(HangLimit);
            var cancel = ranked ? waiting.Hub.CancelRankedMatchmaking("alice") : waiting.Hub.CancelMatchmaking("alice");
            cancelled = await cancel.WaitAsync(HangLimit);
            Assert.Equal(MatchmakingStates.Matched, cancelled.State);
            Assert.Empty(waiting.Groups.Removed);
        }
        finally { pause.Continue.TrySetResult(); }

        var matched = await enqueue.WaitAsync(HangLimit);
        Assert.Equal(matched.RoomId, cancelled.RoomId);
        Assert.Equal(cancelled, Assert.IsType<MatchmakingStatusDto>(
            Assert.Single(waiting.Clients.CallerClient.MatchmakingMessages).Payload));
        var seat = Assert.IsType<PlayerSessionDto>(cancelled.PlayerSession);
        await waiting.Hub.Reconnect(Assert.IsType<string>(cancelled.RoomId), "alice", seat.ReconnectToken);
        Assert.Equal(cancelled.RoomId, Assert.Single(waiting.Clients.CallerClient.JoinedMessages).RoomId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationWaitsForOtherTabToFinishQueueAdmission(bool ranked)
    {
        var pause = new PausedStoreOperation();
        var fixture = new SocialLobbyFixture(canCreateSession: () =>
        {
            pause.WaitAsync(default).AsTask().WaitAsync(HangLimit).GetAwaiter().GetResult();
            return true;
        });
        await fixture.CompleteRecordedMatchesAsync("alice");
        var (alice, _) = await fixture.Register("alice");
        var otherTab = fixture.Connect("alice-cancelling");
        Assert.True((await otherTab.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        var deck = await QueueDeckAsync();

        var enqueue = Task.Run(() => ranked
            ? alice.EnqueueRankedMatchmaking("alice", deck)
            : alice.EnqueueMatchmaking("alice", deck));
        Task<MatchmakingStatusDto> cancel;
        try
        {
            await pause.Started.Task.WaitAsync(HangLimit);
            cancel = ranked
                ? otherTab.Hub.CancelRankedMatchmaking("alice")
                : otherTab.Hub.CancelMatchmaking("alice");
            Assert.False(cancel.IsCompleted);
        }
        finally { pause.Continue.TrySetResult(); }

        Assert.Equal(MatchmakingStates.Cancelled, (await cancel.WaitAsync(HangLimit)).State);
        await enqueue.WaitAsync(HangLimit);
        Assert.Equal("LOBBY", Assert.Single((await otherTab.Hub.ListOnlinePlayers()).Players).Status);
        Assert.Equal(MatchmakingStates.Idle, (await (ranked
            ? otherTab.Hub.CancelRankedMatchmaking("alice")
            : otherTab.Hub.CancelMatchmaking("alice"))).State);
        Assert.Equal(MatchmakingStates.Cancelled, Assert.IsType<MatchmakingStatusDto>(
            Assert.Single(otherTab.Clients.CallerClient.MatchmakingMessages).Payload).State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EarlierEnqueueReturnsMatchWithoutSendingSecondMatchedPush(bool ranked)
    {
        var deck = await QueueDeckAsync();
        var pause = new PausedStoreOperation();
        var capacityChecks = 0;
        var fixture = new SocialLobbyFixture(canCreateSession: () =>
        {
            // Pause Alice after admission and before trying to pair. Bob can now finish the match.
            if (Interlocked.Increment(ref capacityChecks) == 2)
                pause.WaitAsync(default).AsTask().WaitAsync(HangLimit).GetAwaiter().GetResult();
            return true;
        });
        await fixture.CompleteRecordedMatchesAsync("alice", "bob");
        var (alice, aliceClients) = await fixture.Register("alice");
        var bob = fixture.Connect("bob", routeGroup: group =>
            group == GameHub.MatchmakingPlayerGroup("alice", ranked) ? aliceClients.CallerClient : null).Hub;
        Assert.True((await bob.Register("bob", SocialLobbyFixture.Key)).Authenticated);

        var first = Task.Run(() => ranked ? alice.EnqueueRankedMatchmaking("alice", deck) : alice.EnqueueMatchmaking("alice", deck));
        MatchmakingStatusDto matched;
        try
        {
            await pause.Started.Task.WaitAsync(HangLimit);
            var second = ranked ? bob.EnqueueRankedMatchmaking("bob", deck) : bob.EnqueueMatchmaking("bob", deck);
            matched = await second.WaitAsync(HangLimit);
            Assert.Equal(MatchmakingStates.Matched, matched.State);
        }
        finally { pause.Continue.TrySetResult(); }

        var receipt = await first.WaitAsync(HangLimit);
        Assert.Equal(MatchmakingStates.Matched, receipt.State);
        Assert.Equal(matched.RoomId, receipt.RoomId);
        Assert.Equal(receipt, Assert.IsType<MatchmakingStatusDto>(
            Assert.Single(aliceClients.CallerClient.MatchmakingMessages).Payload));
    }
    [Fact]
    public async Task SocialLobbyKeepsMatchmakingPresenceForFriendsOnly()
    {
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var (carol, _) = await fixture.Register("carol");
        Assert.True((await carol.RequestFriend("alice")).Accepted);
        Assert.True((await alice.RespondFriend("carol", true)).Accepted);
        await alice.EnqueueMatchmaking("alice", await QueueDeckAsync());
        Assert.Equal("MATCHMAKING", Assert.Single((await carol.ListFriends()).Friends).Status);
        var matched = await bob.EnqueueMatchmaking("bob", await QueueDeckAsync());
        Assert.Equal(MatchmakingStates.Matched, matched.State);
        var room = Assert.IsType<string>(matched.RoomId);
        Assert.Equal("IN_MATCH", Assert.Single((await carol.ListFriends()).Friends).Status);
        Assert.Null(await carol.PreviewRoom(room));
        Assert.Empty(await carol.ListPublicMatches());
        await alice.JoinRoom(room, "alice");
        await bob.JoinRoom(room, "bob");
        Assert.True((await alice.Ready(room, "alice", "ready")).Accepted);
        Assert.True((await bob.Ready(room, "bob", "ready")).Accepted);
        Assert.Equal("IN_MATCH", Assert.Single((await carol.ListFriends()).Friends).Status);
        foreach (var player in new[] { "alice", "bob" })
        {
            Assert.Equal("BUSY", (await carol.ListOnlinePlayers()).Players.Single(p => p.Handle == player).Status);
            Assert.Equal(["LOBBY", "BUSY"], fixture.Events.PresenceMessages
                .Where(message => message.Handle == player).Select(message => message.Status));
        }
    }

    [Theory]
    [InlineData("quick")]
    [InlineData("ranked")]
    [InlineData("join")]
    [InlineData("create")]
    [InlineData("reconnect")]
    public async Task AccountDeckRoomEntryClearsBothQueuesAcrossTabs(string route)
    {
        var fixture = new SocialLobbyFixture();
        await fixture.CompleteRecordedMatchesAsync("alice", "bob");
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var secondTab = fixture.Connect("alice-second").Hub;
        Assert.True((await secondTab.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        const string roomId = "RB-DIRECT";
        PlayerSessionDto? existing = null;
        var deck = await QueueDeckAsync();
        Assert.Equal(MatchmakingStates.Queued, (await alice.EnqueueMatchmaking("alice", deck)).State);
        Assert.Equal(MatchmakingStates.Queued, (await secondTab.EnqueueRankedMatchmaking("alice", deck)).State);
        Assert.Equal(ErrorCodes.DeckLocked, (await alice.SaveDecks([Deck("one")])).ErrorCode);
        if (route is "join" or "reconnect")
        {
            var room = await fixture.Sessions.GetOrCreatePlayerRoomAsync(roomId, default);
            if (route == "reconnect") existing = await room.EnsurePlayerAsync("alice", default);
        }

        switch (route)
        {
            case "quick": Assert.Equal(MatchmakingStates.Matched, (await bob.EnqueueMatchmaking("bob", deck)).State); break;
            case "ranked": Assert.Equal(MatchmakingStates.Matched, (await bob.EnqueueRankedMatchmaking("bob", deck)).State); break;
            case "join": await secondTab.JoinRoom(roomId, "alice"); break;
            case "create": Assert.NotNull(await secondTab.CreatePublicMatch("alice")); break;
            case "reconnect": await secondTab.Reconnect(roomId, "alice", existing!.ReconnectToken); break;
        }

        Assert.True((await alice.SaveDecks([Deck("one")])).Accepted);
        // Both queues are cleared. Cancelling the mode that already paired the player returns the active match.
        Assert.Equal(route == "quick" ? MatchmakingStates.Matched : MatchmakingStates.Idle,
            (await alice.CancelMatchmaking("alice")).State);
        Assert.Equal(route == "ranked" ? MatchmakingStates.Matched : MatchmakingStates.Idle,
            (await secondTab.CancelRankedMatchmaking("alice")).State);
        var expected = route is "quick" or "ranked" ? "BUSY" : "WAITING";
        Assert.Equal(expected, (await bob.ListOnlinePlayers()).Players.Single(player => player.Handle == "alice").Status);
        Assert.Equal(ErrorCodes.PlayerBusy, (await alice.EnqueueMatchmaking("alice", deck)).ErrorCode);
    }

    [Fact]
    public async Task AccountDeckDisconnectReleasesBothQueueLocksAfterLastTabLeaves()
    {
        var fixture = new SocialLobbyFixture();
        await fixture.CompleteRecordedMatchesAsync("alice");
        var (alice, _) = await fixture.Register("alice");
        var secondTab = fixture.Connect("alice-second").Hub;
        Assert.True((await secondTab.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        var deck = await QueueDeckAsync();
        Assert.Equal(MatchmakingStates.Queued, (await alice.EnqueueMatchmaking("alice", deck)).State);
        Assert.Equal(MatchmakingStates.Queued, (await secondTab.EnqueueRankedMatchmaking("alice", deck)).State);
        await alice.OnDisconnectedAsync(null);
        Assert.Equal(ErrorCodes.DeckLocked, (await secondTab.DeleteDeck("one")).ErrorCode);
        await secondTab.OnDisconnectedAsync(null);

        var reconnected = fixture.Connect("alice-back").Hub;
        Assert.True((await reconnected.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        Assert.True((await reconnected.DeleteDeck("one")).Accepted);
        Assert.Equal(MatchmakingStates.Idle, (await reconnected.CancelMatchmaking("alice")).State);
        Assert.Equal(MatchmakingStates.Idle, (await reconnected.CancelRankedMatchmaking("alice")).State);
    }

    [Theory]
    [InlineData(false, "RB-QUICK")]
    [InlineData(true, "RB-RANKED")]
    public async Task AccountDeckPairedSeatFailureLeavesNoRoomAndUnlocksBothPlayers(bool ranked, string roomId)
    {
        var journal = new SecondSeatFailureJournal();
        var fixture = new SocialLobbyFixture(journal);
        await fixture.CompleteRecordedMatchesAsync("alice", "bob");
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var deck = await QueueDeckAsync();

        Assert.Equal(MatchmakingStates.Queued, (await Enqueue(alice, "alice")).State);
        var result = await Enqueue(bob, "bob");
        Assert.Equal(MatchmakingStates.Rejected, result.State);
        Assert.Equal(ErrorCodes.MatchmakingFailed, result.ErrorCode);
        Assert.Equal(new[] { "alice", "bob" }, journal.AttemptedPlayers);
        Assert.Empty(journal.Committed);
        Assert.Null(await fixture.Sessions.FindAsync(roomId, default));
        Assert.All((await alice.ListOnlinePlayers()).Players, player => Assert.Equal("LOBBY", player.Status));
        Assert.True((await alice.SaveDecks([Deck("after")])).Accepted);
        Assert.True((await bob.DeleteDeck("after")).Accepted);

        journal.FailSecondSeat = false;
        Assert.Equal(MatchmakingStates.Queued, (await Enqueue(alice, "alice")).State);
        Assert.Equal(MatchmakingStates.Matched, (await Enqueue(bob, "bob")).State);
        Assert.Equal(new[] { "alice", "bob" }, journal.Committed.Select(entry => entry.PlayerId));

        Task<MatchmakingStatusDto> Enqueue(GameHub hub, string player) =>
            ranked ? hub.EnqueueRankedMatchmaking(player, deck) : hub.EnqueueMatchmaking(player, deck);
    }

    [Fact]
    public async Task MatchmakingKeepsFirstSubmittedDeckAndOnlyProjectsOwnList()
    {
        var journal = new SecondSeatFailureJournal { FailSecondSeat = false };
        var fixture = new SocialLobbyFixture(journal);
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var lillia = await QueueDeckAsync();
        var jhin = await QueueDeckAsync("jhin-lowcurve");

        Assert.Equal(ErrorCodes.InvalidDeck, (await alice.EnqueueMatchmaking("alice", null)).ErrorCode);
        Assert.Equal(MatchmakingStates.Queued, (await alice.EnqueueMatchmaking("alice", lillia)).State);
        Assert.Equal(MatchmakingStates.Queued, (await alice.EnqueueMatchmaking("alice", jhin)).State);
        var matched = await bob.EnqueueMatchmaking("bob", jhin);
        Assert.Equal(MatchmakingStates.Matched, matched.State);

        var session = Assert.IsAssignableFrom<IMatchSession>(await fixture.Sessions.FindAsync(matched.RoomId!, default));
        var aliceView = session.SnapshotFor("alice");
        Assert.Equal(lillia.MainDeck, aliceView.QueuedDeck!.MainDeck);
        Assert.Equal(jhin.MainDeck, session.SnapshotFor("bob").QueuedDeck!.MainDeck);
        Assert.DoesNotContain(jhin.LegendCardNo, System.Text.Json.JsonSerializer.Serialize(aliceView), StringComparison.Ordinal);
        Assert.Null(ResolutionResult.BuildSpectatorSnapshot(journal.Committed.Last().AuthoritativeState).QueuedDeck);
    }

    [Fact]
    public async Task AccountDecksFollowRenameAndTheOldTabLosesAccess()
    {
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        var (admin, _) = await fixture.Register("admin");
        Assert.True((await admin.SignIn("admin", SocialLobbyFixture.Key)).Authenticated);
        var saved = await alice.SaveDecks([Deck("one", "Keep")]);
        Assert.True(saved.Accepted);

        Assert.True((await admin.AdminRename("alice", "zara")).Accepted);
        Assert.Equal(ErrorCodes.AccountRequired, (await alice.ListMyDecks()).ErrorCode);
        Assert.Equal(ErrorCodes.AccountRequired, (await alice.SaveDecks([Deck("one", "Changed")])).ErrorCode);
        Assert.Equal(ErrorCodes.AccountRequired, (await alice.DeleteDeck("one")).ErrorCode);
        var renamed = fixture.Connect("zara").Hub;
        Assert.True((await renamed.SignIn("zara", SocialLobbyFixture.Key)).Authenticated);
        var moved = Assert.Single((await renamed.ListMyDecks()).Decks);
        Assert.Equal("one", moved.Id);
        Assert.Equal("Keep", moved.Name);
        Assert.Equal(saved.Decks.Single().UpdatedAtUtc, moved.UpdatedAtUtc);
    }

    private sealed class SecondSeatFailureJournal : IMatchRoomSeatJournal
    {
        public bool FailSecondSeat { get; set; } = true;
        public List<string> AttemptedPlayers { get; } = [];
        public List<MatchJournalEntry> Committed { get; } = [];

        public ValueTask RecordAsync(MatchJournalEntry entry, CancellationToken cancellationToken) =>
            RecordRoomSeatsAsync([new(entry, "")], cancellationToken);

        public ValueTask RecordRoomSeatAsync(MatchJournalEntry entry, string reconnectTokenHash,
            CancellationToken cancellationToken) => RecordRoomSeatsAsync([new(entry, reconnectTokenHash)], cancellationToken);

        public ValueTask RecordRoomSeatsAsync(IReadOnlyList<RoomSeatWrite> seats, CancellationToken cancellationToken)
        {
            foreach (var write in seats)
            {
                AttemptedPlayers.Add(write.Entry.PlayerId);
                if (FailSecondSeat && write.Entry.ClientIntentId == "room-seat:P2")
                    throw new InvalidOperationException("The second seat could not be persisted.");
            }

            Committed.AddRange(seats.Select(write => write.Entry));
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task SocialLobbyReturnsBothPlayersToLobbyWhenMatchFinishes()
    {
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var sent = await alice.InvitePlayer("bob", new());
        var accepted = await bob.RespondInvite(sent.InviteId!, true);
        var room = Assert.IsType<string>(accepted.RoomId);
        await alice.JoinRoom(room, "alice");
        await bob.JoinRoom(room, "bob");

        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var deck = PreconstructedDeckCatalog.Build(catalog, OfficialDeckFormat.ChinaStandard20260724)
            .Single(item => item.Id == "lillia-lowcurve").Decklist;
        var submit = CityRaw(new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
            deck.MainDeck, deck.RuneDeck, deck.Battlefields));
        Assert.True((await alice.SubmitIntent(room, "alice", "deck", submit)).Accepted);
        Assert.Equal(new LobbySummaryDto(2, 1), await HomeEndpoints.GetSummaryAsync(fixture.Lobby, fixture.Sessions, default));
        Assert.True((await bob.SubmitIntent(room, "bob", "deck", submit)).Accepted);
        Assert.True((await alice.Ready(room, "alice", "ready")).Accepted);
        Assert.True((await bob.Ready(room, "bob", "ready")).Accepted);
        Assert.All((await alice.ListOnlinePlayers()).Players, entry => Assert.Equal("IN_MATCH", entry.Status));
        Assert.Equal(new LobbySummaryDto(2, 1), await HomeEndpoints.GetSummaryAsync(fixture.Lobby, fixture.Sessions, default));
        Assert.True((await bob.SubmitIntent(room, "bob", "surrender", CityRaw(new SurrenderCommand()))).Accepted);

        Assert.Equal(new LobbySummaryDto(2, 0), await HomeEndpoints.GetSummaryAsync(fixture.Lobby, fixture.Sessions, default));
        Assert.All((await alice.ListOnlinePlayers()).Players, entry => Assert.Equal("LOBBY", entry.Status));
        Assert.Equal(2, fixture.Events.PresenceMessages.TakeLast(2).Count(entry => entry.Status == "LOBBY"));
        var match = await fixture.Ladder.GetMatchResultAsync(room, default);
        Assert.Equal(MatchModes.Friend, match?.Mode);
        Assert.All(match!.Players, player => Assert.Null(player.RatingChange));
    }

    [Fact]
    public async Task SocialLobbyAcceptsInviteOnceAndReservesAHiddenFriendRoom()
    {
        var fixture = new SocialLobbyFixture();
        var (alice, aliceClients) = await fixture.Register("alice");
        var (bob, bobClients) = await fixture.Register("bob");
        var (other, otherClients) = await fixture.Register("other");
        Assert.Equal(ErrorCodes.CannotInviteSelf, (await alice.InvitePlayer("Alice", new())).ErrorCode);
        Assert.Equal(ErrorCodes.PlayerOffline, (await alice.InvitePlayer("unknown", new())).ErrorCode);

        var options = new InviteOptionsDto(OpeningRules.S5CityMode1, 3, AllowSpectators: false);
        var sent = await alice.InvitePlayer(" BOB ", options);
        Assert.True(sent.Accepted);
        Assert.Equal(new InviteDto(sent.InviteId!, "alice", options, fixture.Clock.GetUtcNow().AddSeconds(30)),
            Assert.Single(fixture.Events.Invites));
        Assert.Equal("account:bob", Assert.Single(fixture.InviteGroups));
        Assert.Equal(ErrorCodes.InvitePending, (await alice.InvitePlayer("other", new())).ErrorCode);
        Assert.Equal(ErrorCodes.InviteNotFound, (await other.RespondInvite(sent.InviteId!, true)).ErrorCode);
        Assert.Equal(ErrorCodes.InviteNotFound, (await bob.CancelInvite(sent.InviteId!)).ErrorCode);

        var bobTab = fixture.Connect("bob-second").Hub;
        Assert.True((await bobTab.SignIn("bob", SocialLobbyFixture.Key)).Authenticated);
        var attempts = await Task.WhenAll(bob.RespondInvite(sent.InviteId!, true), bobTab.RespondInvite(sent.InviteId!, true));
        var result = Assert.Single(attempts, attempt => attempt.Outcome == "ACCEPTED");
        Assert.Equal(ErrorCodes.InviteNotFound, Assert.Single(attempts, attempt => attempt.Outcome is null).ErrorCode);
        Assert.Equal(result, Assert.Single(fixture.Events.InviteResults));
        Assert.Equal(new[] { "account:alice", "account:bob" }, Assert.Single(fixture.ResultGroups));
        Assert.NotNull(result.RoomId);
        Assert.Empty(await alice.ListPublicMatches());
        var session = await fixture.Sessions.FindAsync(result.RoomId, default);
        Assert.NotNull(session);
        Assert.Equal(MatchModes.Friend, session.MatchMode);
        Assert.Equal(options.OpeningRule, session.OpeningRule);
        Assert.False(session.AllowSpectators);

        await other.JoinRoom(result.RoomId, "other");
        Assert.Equal(ErrorCodes.PlayerNotInRoom, Assert.IsType<ErrorDto>(Assert.Single(otherClients.CallerClient.Errors).Payload).Code);
        await alice.JoinRoom(result.RoomId, "alice");
        await bob.JoinRoom(result.RoomId, "bob");
        var aliceJoined = Assert.Single(aliceClients.CallerClient.JoinedMessages);
        var bobJoined = Assert.Single(bobClients.CallerClient.JoinedMessages);
        Assert.Equal(result.RoomId, aliceJoined.RoomId);
        Assert.Equal(result.RoomId, bobJoined.RoomId);
        Assert.Equal("P1", Assert.IsType<PlayerSessionDto>(aliceJoined.Payload).Seat);
        Assert.Equal("P2", Assert.IsType<PlayerSessionDto>(bobJoined.Payload).Seat);
    }

    [Theory]
    [InlineData("decline", "DECLINED")]
    [InlineData("cancel", "CANCELLED")]
    [InlineData("expiry", "EXPIRED")]
    [InlineData("disconnect", "OFFLINE")]
    [InlineData("join", "CANCELLED")]
    [InlineData("queue", "CANCELLED")]
    public async Task SocialLobbyFinishesInvitesAndReleasesSender(string action, string expectedOutcome)
    {
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        await fixture.Register("other");
        var inviteId = (await alice.InvitePlayer("bob", new())).InviteId!;
        switch (action)
        {
            case "decline": await bob.RespondInvite(inviteId, false); break;
            case "cancel": await alice.CancelInvite(inviteId); break;
            case "expiry":
                fixture.Clock.Advance(TimeSpan.FromSeconds(30));
                await using (var sends = new ClientSends(null))
                using (await fixture.Lobby.EnterAsync(default))
                    fixture.Lobby.ExpireInvites(fixture.Connect("timer").Clients, sends);
                break;
            case "disconnect":
                var secondTab = fixture.Connect("bob-second").Hub;
                Assert.True((await secondTab.SignIn("bob", SocialLobbyFixture.Key)).Authenticated);
                await bob.OnDisconnectedAsync(null);
                Assert.Empty(fixture.Events.InviteResults);
                await secondTab.OnDisconnectedAsync(null);
                break;
            case "join":
                await fixture.Sessions.GetOrCreatePlayerRoomAsync("RB-OTHER", default);
                await bob.JoinRoom("RB-OTHER", "bob");
                break;
            case "queue": await bob.EnqueueMatchmaking("bob", await QueueDeckAsync()); break;
        }

        Assert.Equal(new InviteResultDto(inviteId, expectedOutcome), Assert.Single(fixture.Events.InviteResults));
        Assert.Equal(new[] { "account:alice", "account:bob" }, Assert.Single(fixture.ResultGroups));
        Assert.Equal(ErrorCodes.InviteNotFound, (await alice.CancelInvite(inviteId)).ErrorCode);
        Assert.True((await alice.InvitePlayer("other", new())).Accepted);
    }

    [Fact]
    public async Task SocialLobbyChatSharesReceiptAcrossAccountTabs()
    {
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var second = fixture.Connect("alice-second").Hub;
        Assert.True((await second.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);

        var sent = await alice.SendLobbyChat("one", "  你好  ");
        Assert.True(sent.Accepted);
        Assert.Equal(sent, await second.SendLobbyChat("one", "retry"));
        var expected = new LobbyChatMessageDto(sent.MessageId!, "alice", "你好", fixture.Clock.GetUtcNow());
        Assert.Equal(expected, Assert.Single(fixture.Events.LobbyMessages));
        Assert.Equal(expected, Assert.Single(bob.GetLobbyChat().Messages));
    }

    [Fact]
    public async Task BackgroundQuickMatchingLeavesLobbyAvailableWhileQueueWaitsForStorage()
    {
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        var (_, clients, groups) = fixture.Connect("background");
        var pause = new PausedStoreOperation();
        using var service = new QuickMatchmakingService(new PausedQuickQueue(pause), new LobbyHubContext(clients, groups),
            TimeProvider.System, NullLogger<QuickMatchmakingService>.Instance, fixture.Lobby, fixture.RankedQueue);
        await service.StartAsync(default);
        try
        {
            await pause.Started.Task.WaitAsync(HangLimit);
            var receipt = await alice.SendLobbyChat("during-matching", "still here").WaitAsync(HangLimit);
            Assert.True(receipt.Accepted);
        }
        finally
        {
            pause.Continue.TrySetResult();
            await service.StopAsync(default);
        }
    }

    private sealed class LobbyHubContext(RecordingHubClients clients, RecordingGroupManager groups) : IHubContext<GameHub, IGameClient>
    {
        public IHubClients<IGameClient> Clients => clients;
        public IGroupManager Groups => groups;
    }

    private sealed class PausedQuickQueue(PausedStoreOperation pause) : IMatchmakingQueue
    {
        public async ValueTask<MatchmakingQueueResult?> MatchWaitingAsync(CancellationToken cancellationToken,
            Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null)
        {
            await pause.WaitAsync(cancellationToken);
            return null;
        }

        public ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, string connectionId, CancellationToken cancellationToken,
            Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null, Func<bool>? isCurrentConnection = null,
            MatchmakingDeckDto? deck = null) => throw new NotSupportedException();

        public ValueTask<MatchmakingQueueResult> CancelAsync(string playerId, CancellationToken cancellationToken,
            Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null, Func<bool>? isCurrentConnection = null) =>
            throw new NotSupportedException();

        public void ForgetWaiting(string playerId) => throw new NotSupportedException();
        public bool IsWaiting(string playerId) => throw new NotSupportedException();
        public ValueTask LeaveAsync(string playerId, string connectionId, CancellationToken cancellationToken,
            Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null) => throw new NotSupportedException();

        public bool LeaveWaitingConnection(string playerId, string connectionId) => throw new NotSupportedException();
    }

    private sealed class SocialLobbyFixture
    {
        public const string Key = "registered-test-key-1234";
        public InMemoryPlayerIdentityStore Identities { get; } = new();
        private readonly PlayerIdentityService identity;
        private readonly IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Riftbound:Admin:Handles:0"] = "admin" }).Build();
        private readonly PlayerConnections connections = new();
        private InMemoryPublicMatchDirectory publicMatches;
        private LobbyActivity activity;
        private readonly LobbyChat chat;
        private InMemoryMatchmakingQueue quick;
        private RankedMatchmakingQueue ranked;
        private readonly InMemoryAccountDeckStore accountDecks = new();
        private readonly InMemoryTournamentStore tournaments = new();
        private TournamentService? tournamentService;
        private TournamentHubService? tournamentHub;
        private readonly InMemorySocialStore socialStore = new();
        private readonly Func<bool>? canCreateSession;
        private readonly TimeProvider? roomTime;
        private readonly Func<long>? pairOpeningSeed;
        private readonly ColdRestartJournal? coldJournal;
        private readonly ColdRestartPlayerStore? coldPlayers;
        private readonly CleanupStore? developmentMatchStore;
        public RankedMatchmakingQueue RankedQueue => ranked;
        public InMemoryAnnouncementStore Announcements { get; } = new();
        public RoomMessageClock Clock { get; } = new();
        public SocialLobby Lobby { get; }
        public InMemoryMatchSessionRegistry Sessions { get; private set; }
        public InMemoryPublicMatchDirectory PublicMatches => publicMatches;
        public PlayerConnections Connections => connections;
        public InMemoryMatchResultStore Ladder { get; } = new();
        public RecordingGameClient Events { get; } = new();
        public SpectatorSubscriptions? Spectators { get; private set; }
        public List<IReadOnlyList<string>> CountGroups { get; } = [];
        public Channel<(string Recipient, object Message)> SpectatorMessages { get; } =
            Channel.CreateUnbounded<(string, object)>();

        public async Task<T> ReadSpectatorAsync<T>(string connection)
        {
            var (recipient, message) = await SpectatorMessages.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(connection, recipient);
            return Assert.IsType<T>(message);
        }

        public SpectatorSubscriptions EnableSpectators()
        {
            var clients = new RecordingHubClients(
                routeGroups: groups => { CountGroups.Add(groups); return Events; },
                routeClient: id => new RecordingGameClient(forwardSpectator: message =>
                {
                    if (message is SpectatorEndedDto ended) Events.SpectatorEnds.Add(ended);
                    SpectatorMessages.Writer.TryWrite((id, message));
                }));
            return Spectators = new(Sessions, connections, Identities, socialStore,
                new LobbyHubContext(clients, new RecordingGroupManager()), NullLogger<SpectatorSubscriptions>.Instance, tournaments);
        }

        public void EnableTournaments(Func<string>? roomIdFactory = null)
        {
            tournamentService = new(tournaments, Identities, accountDecks, Clock);
            ResetQueues(roomIdFactory);
            tournamentHub = new(tournaments, tournamentService, new TournamentRoomService(tournaments, Sessions),
                Sessions, Ladder, new MatchTournamentAdjudicationService(Ladder, Clock), connections,
                new LobbyHubContext(new RecordingHubClients(_ => Events), new RecordingGroupManager()), Clock,
                NullLogger<TournamentHubService>.Instance, Lobby, quick, ranked);
        }
        public PlayerPrivacyEndpoints PrivacyEndpoints(params RecheckFriendSpectators[] spectators)
        {
            var (_, clients, groups) = Connect("privacy-notifications");
            return new(identity, Sessions.AccountOperations, Lobby, new LobbyHubContext(clients, groups), spectators,
                NullLogger<PlayerPrivacyEndpoints>.Instance);
        }
        public List<string> InviteGroups { get; } = [];
        public List<IReadOnlyList<string>> ResultGroups { get; } = [];

        public SocialLobbyFixture(IMatchJournal? journal = null, Func<bool>? canCreateSession = null,
            bool recoveryEnabled = false, CleanupStore? developmentMatchStore = null, TimeProvider? roomClock = null,
            Func<long>? pairOpeningSeed = null)
        {
            roomTime = roomClock;
            this.pairOpeningSeed = pairOpeningSeed;
            this.canCreateSession = canCreateSession;
            this.developmentMatchStore = developmentMatchStore;
            if (recoveryEnabled)
            {
                coldJournal = new ColdRestartJournal();
                coldPlayers = new ColdRestartPlayerStore();
                Sessions = new(new CoreRuleEngine(), coldJournal, NoopMatchRecoveryStore.Instance, coldPlayers,
                    MatchSessionOptions.Default, timeProvider: roomTime) { PairOpeningSeed = pairOpeningSeed };
            }
            else
                Sessions = new(new CoreRuleEngine(), journal ?? NoopMatchJournal.Instance, NoopMatchRecoveryStore.Instance,
                    NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, timeProvider: roomClock);
            identity = new(Identities);
            Lobby = new(Clock);
            chat = new(Clock);
            quick = new(Sessions, () => "RB-QUICK", canCreateSession);
            ranked = new(Sessions, Ladder, Clock, canCreateSession: canCreateSession);
            publicMatches = new(Clock.GetUtcNow, connections);
            activity = new(Sessions, publicMatches, quick, ranked, tournaments, Clock);
        }

        public MatchJournalEntry LastEntry(string roomId) => coldJournal!.LastEntry(roomId);

        public async Task CheckReplay(string roomId)
        {
            var frame = coldJournal!.RecoveryFrame(roomId, coldPlayers!.EnteredSeats(roomId));
            Assert.Empty(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, new CoreRuleEngine(), default));
        }

        public Task RestartFromRecovery(string roomId)
        {
            var journal = Assert.IsType<ColdRestartJournal>(coldJournal);
            var players = Assert.IsType<ColdRestartPlayerStore>(coldPlayers);
            var frame = journal.RecoveryFrame(roomId, players.EnteredSeats(roomId));
            Sessions = new(new CoreRuleEngine(), journal, new ColdRestartRecoveryStore(frame, developmentMatchStore), players,
                MatchSessionOptions.Default, timeProvider: roomTime) { PairOpeningSeed = pairOpeningSeed };
            ResetQueues();
            return Task.CompletedTask;
        }

        private void ResetQueues(Func<string>? roomIdFactory = null)
        {
            quick = new(Sessions, roomIdFactory ?? (() => "RB-QUICK"), canCreateSession, connections, tournaments);
            ranked = new(Sessions, Ladder, Clock, roomIdFactory, canCreateSession,
                playerConnections: connections, tournaments: tournaments);
            publicMatches = new(Clock.GetUtcNow, connections);
            activity = new(Sessions, publicMatches, quick, ranked, tournaments, Clock);
        }

        public ValueTask<MatchmakingQueueResult?> MatchWaitingAsync(bool isRanked)
        {
            IMatchmakingQueue queue = isRanked ? ranked : quick;
            return queue.MatchWaitingAsync(default, (result, room) => GameHub.ApplyQueueChangeAsync(result, room, isRanked, quick, ranked, Lobby));
        }

        public (GameHub Hub, RecordingHubClients Clients, RecordingGroupManager Groups) Connect(
            string id, Func<WsServerMessage, Task>? forwardMatchmaking = null,
            CancellationToken connectionAborted = default, Func<string, IGameClient?>? routeGroup = null,
            Func<string, CancellationToken, Task>? beforeGroupAdd = null)
        {
            var groups = new RecordingGroupManager(beforeGroupAdd);
            var clients = new RecordingHubClients(group =>
            {
                if (group.StartsWith("account:", StringComparison.Ordinal)) InviteGroups.Add(group);
                return routeGroup?.Invoke(group) ?? Events;
            }, targets =>
            {
                ResultGroups.Add(targets);
                return Events;
            }, forwardMatchmaking);
            var hub = new GameHub(Sessions, configuration: configuration, playerIdentity: identity,
                playerIdentityStore: Identities, playerConnections: connections,
                matchmakingQueue: quick, rankedQueue: ranked, publicMatches: publicMatches, matchResultStore: Ladder,
                socialLobby: Lobby, lobbyChat: chat, socialStore: socialStore, ladder: Ladder, clock: Clock, accountDeckStore: accountDecks,
                announcements: Announcements, developmentMatchStore: developmentMatchStore, lobbyActivity: activity,
                spectators: Spectators, tournamentHub: tournamentHub, tournamentService: tournamentService,
                tournamentStore: tournamentHub is null ? null : tournaments)
            {
                Clients = clients, Groups = groups, Context = new TestHubCallerContext(id, null, connectionAborted)
            };
            return (hub, clients, groups);
        }

        public async Task<(GameHub Hub, RecordingHubClients Clients)> Register(string handle)
        {
            var (hub, clients, _) = Connect(handle);
            Assert.True((await hub.Register(handle, Key)).Authenticated);
            return (hub, clients);
        }

        public async Task CompleteRecordedMatchesAsync(params string[] players)
        {
            // These social tests exercise ranked queue behavior after the new-account eligibility gate.
            foreach (var player in players)
            for (var matchNumber = 1; matchNumber <= 3; matchNumber++)
            {
                await Ladder.RecordMatchResultAsync(new MatchResultRecord(
                    $"eligibility-{player}-{matchNumber}",
                    [new(player, "P1", 1, true), new($"opponent-{player}-{matchNumber}", "P2", 0, false)],
                    player,
                    Clock.GetUtcNow().AddMinutes(-matchNumber),
                    MatchModes.Quick), default);
            }
        }

        private sealed class ColdRestartRecoveryStore(MatchRecoveryFrame frame, CleanupStore? developmentMatchStore) : IMatchRecoveryStore
        {
            public ValueTask<bool> IsRemovedAsync(string roomId, CancellationToken cancellationToken) =>
                ValueTask.FromResult(developmentMatchStore?.Removed.Contains(roomId) == true);

            public ValueTask<MatchRecoveryFrame?> LoadAsync(string roomId, CancellationToken cancellationToken) =>
                ValueTask.FromResult<MatchRecoveryFrame?>(roomId == frame.RoomId
                    && developmentMatchStore?.Removed.Contains(roomId) != true ? frame : null);

            public ValueTask<IReadOnlyList<string>> ListUnenteredMatchmakingRoomsAsync(
                string playerId, CancellationToken cancellationToken) =>
                ValueTask.FromResult<IReadOnlyList<string>>(developmentMatchStore?.Removed.Contains(frame.RoomId) != true
                    && frame.AuthoritativeState!.Seats.ContainsKey(playerId)
                    && !frame.MatchmakingSeatsEntered.Contains(playerId, StringComparer.Ordinal) ? [frame.RoomId] : []);
        }

        private sealed class ColdRestartJournal : IMatchRoomSeatJournal
        {
            private readonly List<MatchJournalEntry> entries = [];
            public MatchJournalEntry LastEntry(string roomId) => entries.Last(entry => entry.RoomId == roomId);

            public ValueTask RecordAsync(MatchJournalEntry entry, CancellationToken cancellationToken)
            {
                entries.Add(entry);
                return ValueTask.CompletedTask;
            }

            public ValueTask RecordRoomSeatAsync(MatchJournalEntry entry, string reconnectTokenHash,
                CancellationToken cancellationToken) => RecordAsync(entry, cancellationToken);

            public ValueTask RecordRoomSeatsAsync(IReadOnlyList<RoomSeatWrite> seats, CancellationToken cancellationToken)
            {
                entries.AddRange(seats.Select(seat => seat.Entry));
                return ValueTask.CompletedTask;
            }

            public MatchRecoveryFrame RecoveryFrame(string roomId, IReadOnlyList<string> enteredSeats)
            {
                var roomEntries = entries.Where(entry => entry.RoomId == roomId).ToArray();
                var last = roomEntries[^1];
                var commands = roomEntries.Select(entry => new RecoveredCommand(entry.PlayerId,
                    entry.ClientIntentId, entry.CommandType, entry.RawCommand, entry.StartedTick,
                    entry.CompletedTick, entry.StartedEventSequence, entry.CompletedEventSequence,
                    entry.Accepted, entry.ErrorMessage)
                {
                    ErrorCode = entry.ErrorCode,
                    TypedCommand = entry.TypedCommand,
                    Clock = entry.Clock,
                    RuleInputs = entry.RuleInputs
                }).ToArray();
                var events = roomEntries.SelectMany(entry => entry.Events.Select((gameEvent, index) =>
                    new RecoveredEvent(entry.StartedEventSequence + index + 1, entry.CompletedTick, index, gameEvent))).ToArray();
                var views = last.Snapshots.ToDictionary(pair => pair.Key, pair => new RecoveredPlayerView(
                    pair.Key, last.CompletedTick, last.CompletedEventSequence, pair.Value,
                    last.CompletedTick, last.CompletedEventSequence, last.Prompts.GetValueOrDefault(pair.Key)));
                var initial = MatchState.Create(roomId) with
                {
                    Seed = roomEntries[0].OpeningSeed,
                    SessionOptions = last.AuthoritativeState.SessionOptions
                };
                var frame = new MatchRecoveryFrame(roomId, last.CompletedTick, last.CompletedEventSequence,
                    commands, events, views, [], last.AuthoritativeState, initial)
                {
                    OpeningSeed = roomEntries[0].OpeningSeed,
                    MatchmakingSeatsEntered = enteredSeats
                };
                var json = System.Text.Json.JsonSerializerOptions.Web;
                return System.Text.Json.JsonSerializer.Deserialize<MatchRecoveryFrame>(
                    System.Text.Json.JsonSerializer.Serialize(frame, json), json)!;
            }
        }

        private sealed class ColdRestartPlayerStore : IMatchPlayerStore
        {
            private readonly Dictionary<(string Room, string Player), string> hashes = [];
            private readonly HashSet<(string Room, string Player)> entered = [];

            public ValueTask SavePlayerSessionAsync(string roomId, string playerId, string seat, string reconnectTokenHash,
                CancellationToken cancellationToken, long openingSeed = 0)
            {
                hashes[(roomId, playerId)] = reconnectTokenHash;
                return ValueTask.CompletedTask;
            }

            public async ValueTask CommitRoomSeatAsync(MatchJournalEntry entry, string reconnectTokenHash,
                IMatchJournal targetJournal, CancellationToken cancellationToken)
            {
                await targetJournal.RecordAsync(entry, cancellationToken);
                hashes[(entry.RoomId, entry.PlayerId)] = reconnectTokenHash;
            }

            public async ValueTask CommitRoomSeatsAsync(IReadOnlyList<RoomSeatWrite> seats, IMatchJournal targetJournal,
                CancellationToken cancellationToken)
            {
                await ((IMatchRoomSeatJournal)targetJournal).RecordRoomSeatsAsync(seats, cancellationToken);
                foreach (var seat in seats)
                    hashes[(seat.Entry.RoomId, seat.Entry.PlayerId)] = seat.ReconnectTokenHash;
            }

            public ValueTask<bool> HasReconnectTokenHashAsync(string roomId, string playerId, string reconnectTokenHash,
                CancellationToken cancellationToken) =>
                ValueTask.FromResult(hashes.GetValueOrDefault((roomId, playerId)) == reconnectTokenHash);

            public ValueTask MarkMatchmakingSeatEnteredAsync(string roomId, string playerId, CancellationToken cancellationToken)
            {
                entered.Add((roomId, playerId));
                return ValueTask.CompletedTask;
            }

            public IReadOnlyList<string> EnteredSeats(string roomId) =>
                entered.Where(seat => seat.Room == roomId).Select(seat => seat.Player).ToArray();
        }
    }
}
