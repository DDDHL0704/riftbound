using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Theory]
    [InlineData("waiting", true)]
    [InlineData("waiting", false)]
    [InlineData("quick", true)]
    [InlineData("quick", false)]
    [InlineData("ranked", true)]
    [InlineData("ranked", false)]
    public async Task ReturningToResultsLeavesTheOtherDeviceWaitingOrMatching(string activity, bool reconnect)
    {
        var (fixture, desktop, bob, source, _) = await FinishForRematch(new());
        Assert.True((await bob.RequestFriend("alice")).Accepted);
        Assert.True((await desktop.RespondFriend("bob", true)).Accepted);
        var phone = await SignInOnDevice(fixture, "alice", "phone");
        await phone.JoinRoom(source, "alice");
        Assert.True(fixture.Connections.IsConnectionInRoom("phone", source));
        await phone.LeaveRoom();
        var ranked = activity == "ranked";
        var deck = await QueueDeckAsync();
        string? waiting = null;
        if (activity == "waiting")
            waiting = Assert.IsType<CreatePublicMatchResultDto>(await phone.CreatePublicMatch("alice")).Match.RoomId;
        else
        {
            if (ranked) await fixture.CompleteRecordedMatchesAsync("alice", "bob");
            var queued = await (ranked ? phone.EnqueueRankedMatchmaking("alice", deck) : phone.EnqueueMatchmaking("alice", deck));
            Assert.Equal(MatchmakingStates.Queued, queued.State);
        }

        var presence = fixture.Events.PresenceMessages.Count;
        await desktop.OnDisconnectedAsync(null);
        var page = await SignInOnDevice(fixture, "alice", "refreshed");
        if (reconnect)
            await page.Reconnect(source, "alice", FirstSeat(desktop).ReconnectToken);
        else
            await page.JoinRoom(source, "alice");
        Assert.Equal(source, FirstSeatMessage(page).RoomId);
        Assert.True(fixture.Connections.IsConnectionInRoom("refreshed", source));
        Assert.Equal(presence, fixture.Events.PresenceMessages.Count);
        Assert.Equal(waiting is null ? "MATCHMAKING" : "WAITING", Assert.Single((await bob.ListFriends()).Friends).Status);
        Assert.Equal(waiting is null ? "BUSY" : "WAITING",
            Assert.Single((await bob.ListOnlinePlayers()).Players, p => p.Handle == "alice").Status);

        Assert.Equal(ErrorCodes.PlayerBusy, (await bob.InviteRematch(source)).ErrorCode);
        if (waiting is not null)
        {
            Assert.Equal(waiting, Assert.Single(await bob.ListPublicMatches()).RoomId);
            Assert.True(fixture.Connections.IsConnectionInRoom("phone", waiting));
            await bob.JoinRoom(waiting, "bob");
            Assert.True(fixture.Connections.IsInRoom("bob", waiting));
        }
        else
        {
            var match = await (ranked ? bob.EnqueueRankedMatchmaking("bob", deck) : bob.EnqueueMatchmaking("bob", deck));
            Assert.Equal(MatchmakingStates.Matched, match.State);
            Assert.Equal("alice", match.OpponentPlayerId);
            // A second refresh must not erase the new seat reserved before its owner enters it.
            await page.JoinRoom(source, "alice");
            Assert.Equal("BUSY", Assert.Single((await bob.ListOnlinePlayers()).Players, p => p.Handle == "alice").Status);
        }
        Assert.Equal(ErrorCodes.PlayerBusy, (await page.InviteRematch(source)).ErrorCode);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ReturningFromWaitingRoomOnlyClosesItWhenTheLastConnectionLeaves(bool reconnect, bool shared)
    {
        var (fixture, alice, bob, source, _) = await FinishForRematch(new());
        var seat = FirstSeat(alice);
        var waiting = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatch("alice")).Match.RoomId;
        if (shared)
        {
            var phone = await SignInOnDevice(fixture, "alice", "phone");
            await phone.JoinRoom(waiting, "alice");
            Assert.True(fixture.Connections.IsConnectionInRoom("phone", waiting));
        }

        if (reconnect)
            await alice.Reconnect(source, "alice", seat.ReconnectToken);
        else
            await alice.JoinRoom(source, "alice");
        Assert.True(fixture.Connections.IsConnectionInRoom("alice", source));
        if (shared)
        {
            Assert.Equal(waiting, Assert.Single(await bob.ListPublicMatches()).RoomId);
            Assert.True(fixture.Connections.IsConnectionInRoom("phone", waiting));
            await bob.JoinRoom(waiting, "bob");
            Assert.True(fixture.Connections.IsInRoom("bob", waiting));
        }
        else
        {
            Assert.Null(await fixture.Sessions.FindAsync(waiting, default));
            Assert.Equal(MatchmakingStates.Queued, (await alice.EnqueueMatchmaking("alice", await QueueDeckAsync())).State);
        }
    }

    [Fact]
    public async Task ReturningToAPairedRoomDuringPreparationPlayOrBetweenGamesStillClosesSoloRooms()
    {
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var phone = await SignInOnDevice(fixture, "alice", "phone");
        var created = await alice.CreatePublicMatchWithOptions("alice", new(BestOf: 3));
        var id = Assert.IsType<CreatePublicMatchResultDto>(created).Match.RoomId;
        var sequence = 0;
        await bob.JoinRoom(id, "bob");
        await ReturnToTable(true);
        var room = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(id, default));
        if (room.SnapshotFor("alice").Series?.PlayOrderChooserPlayerId is { } chooser)
            await Act(chooser, new ChoosePlayOrderCommand(true));
        var deck = (await CityDeck()).Deck;
        foreach (var player in new[] { "alice", "bob" })
        {
            await Act(player, new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
                deck.MainDeck, deck.RuneDeck, deck.Battlefields));
            await Act(player, new ChooseSeriesBattlefieldCommand(deck.Battlefields[0]));
        }
        await Act("alice", new ReadyCommand());
        await Act("bob", new ReadyCommand());
        Assert.Equal(MatchStatuses.InProgress, room.Status);
        await ReturnToTable(false);
        await Act("bob", new SurrenderCommand());
        Assert.NotNull(room.SnapshotFor("alice").Series!.PlayOrderChooserPlayerId);
        await ReturnToTable(false);

        async Task Act(string player, GameCommand command)
        {
            var result = await (player == "alice" ? alice : bob).SubmitIntent(id, player, "act-" + sequence++, CityRaw(command));
            Assert.True(result.Accepted, result.Message);
        }

        async Task ReturnToTable(bool reconnect)
        {
            var waiting = Assert.IsType<CreatePublicMatchResultDto>(await phone.CreatePublicMatch("alice")).Match.RoomId;
            if (reconnect)
                await alice.Reconnect(id, "alice", FirstSeat(alice).ReconnectToken);
            else
                await alice.JoinRoom(id, "alice");
            Assert.Null(await fixture.Sessions.FindAsync(waiting, default));
            Assert.True(fixture.Connections.IsInRoom("alice", id));
        }
    }

    private static async Task<GameHub> SignInOnDevice(SocialLobbyFixture fixture, string player, string connection)
    {
        var hub = fixture.Connect(connection).Hub;
        Assert.True((await hub.SignIn(player, SocialLobbyFixture.Key)).Authenticated);
        return hub;
    }

    private static WsServerMessage FirstSeatMessage(GameHub hub) =>
        Assert.Single(Assert.IsType<RecordingHubClients>(hub.Clients).CallerClient.JoinedMessages);

    private static PlayerSessionDto FirstSeat(GameHub hub) => Assert.IsType<PlayerSessionDto>(FirstSeatMessage(hub).Payload);
}
