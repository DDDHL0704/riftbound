using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Protocol;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Fact]
    public async Task RoomListRequiresAccountAndValidFilters()
    {
        var fixture = new SocialLobbyFixture();
        var (guest, clients, _) = fixture.Connect("guest");
        Assert.Null(await guest.ListPublicMatchesWithOptions(new()));
        Assert.Equal(ErrorCodes.AccountRequired, Assert.IsType<ErrorDto>(Assert.Single(clients.CallerClient.Errors).Payload).Code);

        var (user, loggedIn) = await fixture.Register("alice");
        RoomListQueryDto[] invalid =
        [
            new("quick"), new("ranked"), new("practice"), new("tournament"), new("friend", true),
            new(Status: "OTHER"), new(Limit: 0), new(Limit: 101), new(Cursor: "bad")
        ];
        foreach (var query in invalid)
        {
            Assert.Null(await user.ListPublicMatchesWithOptions(query));
            Assert.Equal(ErrorCodes.InvalidPayload, Assert.IsType<ErrorDto>(loggedIn.CallerClient.Errors[^1].Payload).Code);
        }
        Assert.Empty((await user.ListPublicMatchesWithOptions(new()))!.Matches);
    }

    [Fact]
    public async Task RoomListSharesPublicDraftFieldsButComputesPasswordPromptByViewer()
    {
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var (carol, _) = await fixture.Register("carol");
        var settings = DraftSettings(true) with { Access = "password", Password = NewRoomPassword(), AllowSpectators = false };
        var draft = (await alice.CreatePublicMatchWithOptions("alice", settings))!.Match;
        var sealedRoom = (await carol.CreatePublicMatchWithOptions("carol", new("sealed", "OGN")))!.Match;
        var query = new RoomListQueryDto("sealed", true, "WAITING");
        var page = (await bob.ListPublicMatchesWithOptions(query))!;
        var row = Assert.Single(page.Matches);
        Assert.Equal(draft.RoomId, row.RoomId);
        Assert.Equal(draft.CreatedAt, row.CreatedAt);
        Assert.Equal("alice", row.HostPlayerId);
        Assert.Equal(8, row.DraftPackCount);
        Assert.Equal(settings.DraftSets, row.DraftSets);
        Assert.Equal(settings.Packs, row.SealedPacks);
        Assert.True(row.HasPassword && row.CanJoin && row.RequiresJoinPassword);
        Assert.False(row.AllowSpectators);
        Assert.False(row.CanSpectate);
        Assert.False(row.RequiresSpectatorPassword);
        var owner = Assert.Single((await alice.ListPublicMatchesWithOptions(query))!.Matches);
        Assert.Same(owner.Players, row.Players);
        Assert.False(owner.CanJoin);
        Assert.False(owner.RequiresJoinPassword);
        Assert.Equal(row, Assert.Single((await bob.ListPublicMatchesWithOptions(query))!.Matches));
        var normal = Assert.Single((await bob.ListPublicMatchesWithOptions(new("sealed", false)))!.Matches);
        Assert.Equal(sealedRoom.RoomId, normal.RoomId);
        Assert.True(normal.CanJoin && normal.AllowSpectators);
        Assert.False(normal.RequiresJoinPassword);
        Assert.False(normal.CanSpectate);
        Assert.Equal(2, (await bob.ListPublicMatches()).Count);
        var preview = await bob.PreviewRoom(draft.RoomId);
        var (json, binary) = GameHubMessagePackTests.Protocols();
        foreach (var protocol in new[] { json, binary })
        {
            var input = GameHubMessagePackTests.ReadInvocation(protocol,
                new InvocationMessage("ListPublicMatchesWithOptions", [JsonSerializer.SerializeToElement(new { })]),
                typeof(RoomListQueryDto));
            Assert.Equal(new RoomListQueryDto(), Assert.IsType<RoomListQueryDto>(input.Arguments[0]));
            var wire = GameHubMessagePackTests.ReadCompletion(protocol, page);
            var room = Assert.Single(wire.GetProperty("matches").EnumerateArray());
            Assert.Equal(GameHubMessagePackTests.ReadCompletion(protocol, preview!).GetRawText(), room.GetRawText());
            Assert.Equal(new[] { "gameWins", "handle", "score", "seat" },
                Assert.Single(room.GetProperty("players").EnumerateArray()).EnumerateObject().Select(p => p.Name).Order());
            foreach (var key in new[] { "password", "passwordHash", "sealedPool", "draft", "deck", "reconnectToken", "displayName" })
                Assert.False(room.TryGetProperty(key, out _));
        }
    }

    [Fact]
    public async Task RoomListShowsAcceptedInvitesInSeatOrderAndKeepsOldWaitingFeedSeparate()
    {
        var fixture = new SocialLobbyFixture();
        var (zara, _) = await fixture.Register("zara");
        var (anna, _) = await fixture.Register("anna");
        var (viewer, _) = await fixture.Register("viewer");
        var sent = await zara.InvitePlayer("anna", new(OpeningRules.S5CityMode1, 3));
        Assert.Empty((await viewer.ListPublicMatchesWithOptions(new()))!.Matches);
        var result = await anna.RespondInvite(sent.InviteId!, true);
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        var row = Assert.Single((await viewer.ListPublicMatchesWithOptions(new("friend", Status: "PLAYING")))!.Matches);
        Assert.Equal(result.RoomId, row.RoomId);
        Assert.Equal("zara", row.HostPlayerId);
        Assert.Equal(new[] { "zara", "anna" }, row.Players.Select(p => p.Handle));
        Assert.Equal(OpeningRules.S5CityMode1, row.OpeningRule);
        Assert.Equal("reserved", row.SeatPolicy);
        Assert.Equal("preparing", row.Phase);
        Assert.False(row.CanJoin);
        Assert.False(row.HasPassword);
        Assert.Empty(await viewer.ListPublicMatches());
    }

    [Fact]
    public async Task RoomListPagesTiesAndStatusGroupsAndSharesOneRefresh()
    {
        var a = new Activity();
        var options = MatchSessionOptions.ForOpeningRule(OpeningRules.Standard);
        foreach (var id in new[] { "C", "A", "B" })
        {
            await a.Sessions.CreatePlayerRoomAsync(id, id.ToLowerInvariant(), options, default);
            await a.Rooms.CreateAsync(id, id.ToLowerInvariant(), new(), default);
        }
        await a.Sessions.JoinPlayerRoomAsync("A", "other", default);
        await a.Rooms.NotifyPlayerJoinedAsync("A", "other", default);
        var query = new RoomListQueryDto(Limit: 1);
        var pages = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ =>
            Task.Run(async () => await a.Lobby.ListRoomsAsync(query, "viewer", default))));
        var first = pages[0];
        Assert.Equal("B", Assert.Single(first.Matches).RoomId);
        Assert.All(pages, p => Assert.Same(first.Matches[0].Players, Assert.Single(p.Matches).Players));
        Assert.NotNull(first.NextCursor);
        var second = await a.Lobby.ListRoomsAsync(query with { Cursor = first.NextCursor }, "viewer", default);
        Assert.Equal("C", Assert.Single(second.Matches).RoomId);
        Assert.NotNull(second.NextCursor);
        var last = await a.Lobby.ListRoomsAsync(query with { Cursor = second.NextCursor }, "viewer", default);
        Assert.Equal("A", Assert.Single(last.Matches).RoomId);
        Assert.Null(last.NextCursor);
        var error = await Assert.ThrowsAsync<MatchSessionException>(async () =>
            await a.Lobby.ListRoomsAsync(new(Status: "PLAYING", Cursor: first.NextCursor), "viewer", default));
        Assert.Equal(ErrorCodes.InvalidPayload, error.Code);
        await a.Refresh();
        var refreshed = await a.Lobby.ListRoomsAsync(new(Status: "WAITING"), "viewer", default);
        Assert.Equal(new[] { "B", "C" }, refreshed.Matches.Select(r => r.RoomId));
        Assert.NotSame(first.Matches[0].Players, refreshed.Matches[0].Players);
    }

    [Fact]
    public async Task RoomListDropsDisconnectedHostAndDoesNotLoadArchivesBeforeReconnect()
    {
        var fixture = new SocialLobbyFixture(recoveryEnabled: true);
        var (alice, _) = await fixture.Register("alice");
        var (viewer, _) = await fixture.Register("viewer");
        var created = (await alice.CreatePublicMatch("alice"))!;
        var id = created.Match.RoomId;
        Assert.Single((await viewer.ListPublicMatchesWithOptions(new()))!.Matches);
        await alice.OnDisconnectedAsync(null);
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty((await viewer.ListPublicMatchesWithOptions(new()))!.Matches);
        await fixture.RestartFromRecovery(id);
        var (bob, _) = await fixture.Register("bob");
        Assert.Empty((await bob.ListPublicMatchesWithOptions(new()))!.Matches);
        Assert.Null(await fixture.Sessions.FindAsync(id, default));
        var back = fixture.Connect("back").Hub;
        Assert.True((await back.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        await back.Reconnect(id, "alice", created.PlayerSession.ReconnectToken);
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(id, Assert.Single((await bob.ListPublicMatchesWithOptions(new()))!.Matches).RoomId);
        await bob.JoinRoom(id, "bob");
        await back.OnDisconnectedAsync(null);
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        var full = Assert.Single((await bob.ListPublicMatchesWithOptions(new()))!.Matches);
        Assert.Equal(2, full.SeatCount);
        Assert.False(full.CanJoin);
    }
}
