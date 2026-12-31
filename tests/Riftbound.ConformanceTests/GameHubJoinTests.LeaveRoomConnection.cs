using Microsoft.Extensions.Logging.Abstractions;
using Riftbound.Api;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Fact]
    public async Task CancellingReturnLetsOneTabSpectateWhileTheOtherStillHosts()
    {
        var fixture = new SocialLobbyFixture();
        fixture.EnableSpectators();
        var (_, _, live) = await StartSpectatorRoom(fixture, "carol", "david");
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        Assert.True((await alice.RequestFriend("bob")).Accepted);
        Assert.True((await bob.RespondFriend("alice", true)).Accepted);
        var waiting = (await alice.CreatePublicMatch("alice"))!.Match.RoomId;
        var (tab, clients, groups) = fixture.Connect("alice-tab");
        Assert.True((await tab.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        await tab.LeaveRoomConnection();
        await tab.JoinRoom(waiting, "alice");
        Assert.True(fixture.Connections.IsConnectionInRoom("alice-tab", waiting));
        await ExpectSpectatorError(ErrorCodes.PlayerInMatch, () => tab.JoinSpectator(live, new()));

        await tab.LeaveRoomConnection();
        await tab.LeaveRoomConnection();

        Assert.Empty(clients.CallerClient.Errors);
        Assert.Empty(fixture.Events.RoomClosedMessages);
        Assert.Contains(("alice-tab", "room:" + waiting), groups.Removed);
        Assert.Contains(("alice-tab", GameHub.PlayerGroup(waiting, "alice")), groups.Removed);
        Assert.True(fixture.Connections.IsLobbyConnection("alice-tab", "alice"));
        Assert.True(fixture.Connections.IsConnectionInRoom("alice", waiting));
        Assert.Equal(waiting, Assert.Single(await fixture.PublicMatches.ListOpenAsync(default)).RoomId);
        Assert.Equal("WAITING", Assert.Single((await bob.ListFriends()).Friends).Status);
        var watch = FrameData(await tab.JoinSpectator(live, new()));
        Assert.Equal(live, watch.RoomId);

        await bob.JoinRoom(waiting, "bob");
        Assert.True(fixture.Connections.IsConnectionInRoom("bob", waiting));
        Assert.Equal("IN_MATCH", Assert.Single((await bob.ListFriends()).Friends).Status);
        Assert.Equal(live, FrameData(await tab.SyncSpectator(watch.WatchId)).RoomId);
    }

    [Fact]
    public async Task LeavingOnlyTheConnectionKeepsTheMatchAndReconnectToken()
    {
        var fixture = new SocialLobbyFixture(recoveryEnabled: true);
        var (alice, clients) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        Assert.True((await alice.RequestFriend("bob")).Accepted);
        Assert.True((await bob.RespondFriend("alice", true)).Accepted);
        var created = (await alice.CreatePublicMatch("alice"))!;
        var room = created.Match.RoomId;
        await bob.JoinRoom(room, "bob");
        Assert.True((await alice.Ready(room, "alice", "ready")).Accepted);
        Assert.True((await bob.Ready(room, "bob", "ready")).Accepted);
        var before = fixture.LastEntry(room);

        await alice.LeaveRoomConnection();

        Assert.Same(before, fixture.LastEntry(room));
        Assert.Equal(MatchStatuses.InProgress, (await fixture.Sessions.FindAsync(room, default))!.Status);
        Assert.True(fixture.Connections.IsConnectionInRoom("bob", room));
        Assert.Equal("LOBBY", Assert.Single((await bob.ListFriends()).Friends).Status);
        await alice.Reconnect(room, "alice", created.PlayerSession.ReconnectToken);
        Assert.Empty(clients.CallerClient.Errors);
        Assert.Equal(MessageType.RECONNECT, clients.CallerClient.JoinedMessages.Last().Type);
        Assert.Equal("IN_MATCH", Assert.Single((await bob.ListFriends()).Friends).Status);
        await fixture.CheckReplay(room);
    }

    [Fact]
    public async Task OnlyTheLastRankedConnectionStartsDisconnectGrace()
    {
        var game = await OpenRankedPushGame();
        var room = game.Session.RoomId;
        using var clock = new RankedMatchClock(game.Registry, game.Connections, game.Clock,
            new(TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(2)),
            new MatchTournamentAdjudicationService(new InMemoryMatchResultStore(), game.Clock),
            new RecordingHubClients(), NullLogger<RankedMatchClock>.Instance);
        GameHub Tab(string id) => CreateHub(new RecordingHubClients(), new RecordingGroupManager(), id,
            game.Registry, authenticatedHandle: "alice", playerConnections: game.Connections,
            clock: game.Clock, rankedClock: clock);
        game.Connections.Register("alice-tab", "alice");
        var first = Tab("alice");
        var second = Tab("alice-tab");
        await first.JoinRoom(room, "alice");
        await second.JoinRoom(room, "alice");
        Assert.True(game.Connections.IsConnectionInRoom("alice-tab", room));
        Assert.Empty(clock.ViewFor(game.Session)!.DisconnectedSinceUtc);

        await second.LeaveRoomConnection();
        Assert.Empty(clock.ViewFor(game.Session)!.DisconnectedSinceUtc);
        game.Clock.Advance(TimeSpan.FromSeconds(5));
        var left = game.Clock.GetUtcNow();
        await first.LeaveRoomConnection();
        game.Clock.Advance(TimeSpan.FromSeconds(119));
        await first.LeaveRoomConnection();
        await clock.CheckAsync(default);
        Assert.Equal(left, clock.ViewFor(game.Session)!.DisconnectedSinceUtc["alice"]);
        Assert.Equal(MatchStatuses.InProgress, game.Session.Status);
        await VerifyPushRecovery(game);
    }
}
