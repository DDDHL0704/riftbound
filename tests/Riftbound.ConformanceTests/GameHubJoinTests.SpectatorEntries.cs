using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Fact]
    public async Task SpectatorEntriesKeepBothRoundsOfATournamentOnTheTournamentPage()
    {
        var fixture = new SocialLobbyFixture();
        fixture.EnableSpectators();
        fixture.EnableTournaments();
        var (viewer, _) = await fixture.Register("viewer");
        var players = new Dictionary<string, GameHub>();
        var (deck, _) = await CityDeck();
        var saved = new DeckDto("registration", "报名卡组", deck.LegendCardNo, deck.ChampionCardNo, deck.Battlefields,
            deck.RuneDeck, deck.MainDeck, [], deck.AdditionalLegendCardNos);
        foreach (var name in new[] { "alice", "bob", "carol", "dan" })
        {
            var (hub, _) = await fixture.Register(name);
            players.Add(name, hub);
            Assert.True((await hub.SaveDecks([saved])).Accepted);
            await Befriend(viewer, "viewer", hub, name);
        }
        var organizer = players["alice"];
        var tournament = Assert.IsType<TournamentSummaryDto>(
            await organizer.CreateTournament(new("换桌测试", "Swiss", "Constructed", 4)));
        foreach (var player in players.Values)
            Assert.NotNull(await player.RegisterTournament(tournament.Id, saved.Id));
        Assert.NotNull(await organizer.StartTournament(tournament.Id));
        var tables = new HashSet<string>();
        foreach (var round in new[] { 1, 2 })
        {
            var details = (await viewer.GetTournament(tournament.Id))!;
            Assert.All(details.Pairings, pair => Assert.False(pair.CanSpectate));
            var pairings = details.Pairings.Where(p => p.Round == round).ToArray();
            Assert.Equal(2, pairings.Length);
            foreach (var pair in pairings)
            {
                var first = players[pair.FirstPlayer!];
                var second = players[pair.SecondPlayer!];
                var target = await Target(first, tournament.Id);
                Assert.Equal(round, target.Round);
                Assert.True(tables.Add(target.RoomId));
                Assert.NotNull(await first.JoinTournamentMatch(target));
                Assert.NotNull(await second.JoinTournamentMatch(await Target(second, tournament.Id)));
                Assert.True((await first.Ready(target.RoomId, pair.FirstPlayer!, "ready")).Accepted);
                Assert.True((await second.Ready(target.RoomId, pair.SecondPlayer!, "ready")).Accepted);
                fixture.Clock.Advance(TimeSpan.FromSeconds(1));
                Assert.Empty((await viewer.ListPublicMatchesWithOptions(new()))!.Matches);
                var friends = (await viewer.ListFriends()).Friends;
                Assert.Equal("IN_MATCH", friends.Single(p => p.Handle == pair.FirstPlayer).Status);
                Assert.All(friends, friend =>
                {
                    Assert.False(friend.CanSpectate);
                    Assert.Null(friend.RoomId);
                });
                Assert.Null(await viewer.PreviewRoom(target.RoomId));
                var live = Assert.Single((await viewer.GetTournament(tournament.Id))!.Pairings, p => p.CanSpectate);
                Assert.Equal((round, target.Table, target.RoomId), (live.Round, live.Table, live.RoomId));
                var watch = FrameData(await viewer.JoinSpectator(live.RoomId!, new()));
                Assert.True((await second.SubmitIntent(target.RoomId, pair.SecondPlayer!, "end",
                    CityRaw(new SurrenderCommand()))).Accepted);
                var final = await fixture.ReadSpectatorAsync<SpectatorFrameDto>("viewer");
                Assert.Equal((watch.WatchId, "matchEnded"), (final.WatchId, final.Frame.Phase));
                Assert.Equal(new SpectatorEndedDto(target.RoomId, watch.WatchId, "finished"),
                    await fixture.ReadSpectatorAsync<SpectatorEndedDto>("viewer"));
                Assert.DoesNotContain((await viewer.GetTournament(tournament.Id))!.Pairings, p => p.CanSpectate);
            }
        }
        Assert.Equal(4, tables.Count);
    }

    private static async Task Befriend(GameHub viewer, string viewerName, GameHub player, string playerName)
    {
        Assert.True((await viewer.RequestFriend(playerName)).Accepted);
        Assert.True((await player.RespondFriend(viewerName, true)).Accepted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SpectatorEntriesMatchActualQueueAccessForBothPlayersFriendsAndStrangers(bool ranked)
    {
        var fixture = new SocialLobbyFixture();
        var subscriptions = fixture.EnableSpectators();
        var privacy = fixture.PrivacyEndpoints(subscriptions.RecheckFriendSpectatorsAsync);
        if (ranked) await fixture.CompleteRecordedMatchesAsync("alice", "bob");
        var (alice, _) = await fixture.Register("alice");
        var (bob, bobClients) = await fixture.Register("bob");
        var (carol, _) = await fixture.Register("carol");
        var (dan, _) = await fixture.Register("dan");
        var (eve, _) = await fixture.Register("eve");
        await Befriend(alice, "alice", bob, "bob");
        await Befriend(carol, "carol", alice, "alice");
        await Befriend(dan, "dan", alice, "alice");
        await Befriend(dan, "dan", bob, "bob");
        Assert.True((await eve.RequestFriend("alice")).Accepted);
        var deck = await QueueDeckAsync();
        await (ranked ? alice.EnqueueRankedMatchmaking("alice", deck) : alice.EnqueueMatchmaking("alice", deck));
        var match = await (ranked ? bob.EnqueueRankedMatchmaking("bob", deck) : bob.EnqueueMatchmaking("bob", deck));
        var id = Assert.IsType<string>(match.RoomId);
        await CheckFriends(dan, 2, false);
        await alice.JoinRoom(id, "alice");
        await bob.JoinRoom(id, "bob");
        Assert.True((await alice.Ready(id, "alice", "ready")).Accepted);
        await CheckFriends(carol, 1, false);
        Assert.Empty((await eve.ListFriends()).Friends);
        var changes = fixture.Events.FriendActivityChanges;
        Assert.True((await bob.Ready(id, "bob", "ready")).Accepted);
        Assert.Equal(changes + 1, fixture.Events.FriendActivityChanges);
        Assert.Equal(["account:carol", "account:dan"], fixture.ResultGroups[^1].Order());
        var secondTab = fixture.Connect("alice-other").Hub;
        Assert.True((await secondTab.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        foreach (var (hub, opponent) in new[] { (secondTab, "bob"), (alice, "bob"), (bob, "alice") })
        {
            var friends = (await hub.ListFriends()).Friends;
            Assert.Equal("IN_MATCH", friends.Single(row => row.Handle == opponent).Status);
            Assert.All(friends, row => Assert.True(row is { CanSpectate: false, RoomId: null }));
        }
        await ExpectSpectatorError(ErrorCodes.PlayerInMatch, () => secondTab.JoinSpectator(id, new()));
        await ExpectSpectatorError(ErrorCodes.PlayerInMatch, () => bob.JoinSpectator(id, new()));
        Assert.Empty((await eve.ListFriends()).Friends);
        await ExpectSpectatorError(ErrorCodes.SpectatingDisabled, () => eve.JoinSpectator(id, new()));
        Assert.Null(await carol.PreviewRoom(id));
        Assert.Empty((await carol.ListPublicMatchesWithOptions(new()))!.Matches);
        Assert.Equal("BUSY", (await eve.ListOnlinePlayers()).Players.Single(p => p.Handle == "alice").Status);
        await privacy.PutAsync("carol", new(false), Request(SocialLobbyFixture.Key), default);

        foreach (var (first, second) in new[] { (true, true), (false, true), (false, false), (true, false), (true, true) })
        {
            await privacy.PutAsync("alice", new(first), Request(SocialLobbyFixture.Key), default);
            await privacy.PutAsync("bob", new(second), Request(SocialLobbyFixture.Key), default);
            var allowed = first && second;
            await CheckFriends(carol, 1, allowed);
            await CheckFriends(dan, 2, allowed);
            foreach (var viewer in new[] { carol, dan })
            {
                if (allowed)
                    FrameData(await viewer.JoinSpectator(id, new()));
                else
                    await ExpectSpectatorError(ErrorCodes.SpectatingDisabled, () => viewer.JoinSpectator(id, new()));
            }
        }

        Assert.Equal(2, fixture.Events.SpectatorEnds.Count);
        Assert.All(fixture.Events.SpectatorEnds, ended => Assert.Equal("revoked", ended.Reason));
        Assert.True((await alice.RemoveFriend("dan")).Accepted);
        await CheckFriends(dan, 1, true);
        Assert.True(subscriptions.IsWatching("dan"));
        Assert.True((await carol.RemoveFriend("alice")).Accepted);
        Assert.Empty((await carol.ListFriends()).Friends);
        Assert.False(subscriptions.IsWatching("carol"));
        await ExpectSpectatorError(ErrorCodes.SpectatingDisabled, () => carol.JoinSpectator(id, new()));

        var current = FrameData(await dan.JoinSpectator(id, new()));
        await dan.OnDisconnectedAsync(null);
        var back = fixture.Connect("dan-back").Hub;
        Assert.True((await back.SignIn("dan", SocialLobbyFixture.Key)).Authenticated);
        await CheckFriends(back, 1, true);
        await ExpectSpectatorError(ErrorCodes.SpectatorNotJoined, () => back.SyncSpectator(current.WatchId));
        var renewed = FrameData(await back.JoinSpectator(id, new()));
        Assert.NotEqual(current.WatchId, renewed.WatchId);
        changes = fixture.Events.FriendActivityChanges;
        await privacy.PutAsync("alice", new(false), Request(SocialLobbyFixture.Key), default);
        Assert.Equal(changes + 1, fixture.Events.FriendActivityChanges);
        Assert.Contains("account:dan", fixture.ResultGroups[^1]);
        Assert.DoesNotContain("account:carol", fixture.ResultGroups[^1]);
        Assert.DoesNotContain("account:eve", fixture.ResultGroups[^1]);
        Assert.Contains(new SpectatorEndedDto(id, renewed.WatchId, "revoked"), fixture.Events.SpectatorEnds);
        await CheckFriends(back, 1, false);
        await ExpectSpectatorError(ErrorCodes.SpectatorNotJoined, () => back.SyncSpectator(renewed.WatchId));
        await privacy.PutAsync("alice", new(true), Request(SocialLobbyFixture.Key), default);
        await CheckFriends(back, 1, true);
        Assert.False(subscriptions.IsWatching("dan-back"));
        var seat = Assert.IsType<PlayerSessionDto>(Assert.Single(bobClients.CallerClient.JoinedMessages).Payload);
        await bob.OnDisconnectedAsync(null);
        Assert.True(Assert.Single((await back.ListFriends()).Friends) is { Status: "OFFLINE", RoomId: null, CanSpectate: false });
        bob = fixture.Connect("bob-back").Hub;
        Assert.True((await bob.SignIn("bob", SocialLobbyFixture.Key)).Authenticated);
        await bob.Reconnect(id, "bob", seat.ReconnectToken);
        await CheckFriends(back, 1, true);
        Assert.True((await bob.SubmitIntent(id, "bob", "end", CityRaw(new SurrenderCommand()))).Accepted);
        Assert.True(Assert.Single((await back.ListFriends()).Friends) is { RoomId: null, CanSpectate: false });

        async Task CheckFriends(GameHub hub, int count, bool allowed)
        {
            var list = await hub.ListFriends();
            Assert.Null(list.ErrorCode);
            Assert.Equal(count, list.Friends.Count);
            Assert.All(list.Friends, row =>
            {
                Assert.Equal("IN_MATCH", row.Status);
                Assert.Equal(allowed, row.CanSpectate);
                Assert.Equal(allowed ? id : null, row.RoomId);
            });
            var (json, binary) = GameHubMessagePackTests.Protocols();
            foreach (var protocol in new[] { json, binary })
            {
                var wire = GameHubMessagePackTests.ReadCompletion(protocol, list).GetProperty("friends")[0];
                Assert.Equal(allowed, wire.GetProperty("canSpectate").GetBoolean());
                Assert.Equal(allowed ? id : null, wire.GetProperty("roomId").GetString());
                Assert.False(wire.TryGetProperty("players", out _));
                Assert.False(wire.TryGetProperty("friendsMaySpectate", out _));
            }
        }
    }

    [Fact]
    public async Task SpectatorEntriesUseTheSamePasswordAttemptBudgetAsSeatAdmission()
    {
        var fixture = new SocialLobbyFixture();
        fixture.EnableSpectators();
        var (viewer, messages) = await fixture.Register("viewer");
        var password = NewRoomPassword();
        var settings = new CreatePublicMatchOptionsDto(Access: "password") { Password = password };
        var (_, _, playing) = await StartSpectatorRoom(fixture, "alice", "bob", settings);
        var (host, _) = await fixture.Register("host");
        var waiting = (await host.CreatePublicMatchWithOptions("host", settings))!.Match.RoomId;
        for (var i = 0; i < 4; i++)
            await viewer.JoinRoomWithOptions(waiting, "viewer", new() { Password = NewRoomPassword() });
        Assert.Equal(4, messages.CallerClient.Errors.Count);
        Assert.All(messages.CallerClient.Errors, message =>
            Assert.Equal(ErrorCodes.RoomPasswordInvalid, Assert.IsType<ErrorDto>(message.Payload).Code));
        await ExpectSpectatorError(ErrorCodes.RoomPasswordInvalid, () => viewer.JoinSpectator(playing, new() { Password = NewRoomPassword() }));
        await ExpectSpectatorError(ErrorCodes.RoomPasswordRateLimited, () => viewer.JoinSpectator(playing, new() { Password = password }));
        Assert.Empty(fixture.Events.SpectatorCounts);
    }

    [Fact]
    public async Task SpectatorEntriesAgreeAcrossRoomListPreviewPasswordAdmissionAndReconnect()
    {
        var fixture = new SocialLobbyFixture();
        var subscriptions = fixture.EnableSpectators();
        var (viewer, _) = await fixture.Register("viewer");
        var (alice, bob, open) = await StartSpectatorRoom(fixture, "alice", "bob");
        var password = NewRoomPassword();
        var (_, _, locked) = await StartSpectatorRoom(fixture, "carol", "dan",
            new(Access: "password") { Password = password });
        var (_, _, closed) = await StartSpectatorRoom(fixture, "erin", "frank",
            new(Access: "password", AllowSpectators: false) { Password = password });

        await Check(viewer, open, true, false);
        await Check(viewer, locked, true, true);
        await Check(viewer, closed, false, false);
        await Check(alice, locked, false, false);
        await Check(bob, open, false, false);
        var tab = fixture.Connect("alice-lobby").Hub;
        Assert.True((await tab.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        await Check(tab, open, false, false);
        await Check(tab, locked, true, true);
        await Befriend(viewer, "viewer", alice, "alice");
        Assert.True(Assert.Single((await viewer.ListFriends()).Friends) is { Status: "IN_MATCH", RoomId: null, CanSpectate: false });
        await ExpectSpectatorError(ErrorCodes.SpectatingDisabled, () => viewer.JoinSpectator(closed, new() { Password = password }));
        await ExpectSpectatorError(ErrorCodes.RoomPasswordInvalid, () => viewer.JoinSpectator(locked, new() { Password = NewRoomPassword() }));
        Assert.False(subscriptions.IsWatching("viewer"));
        Assert.Empty(fixture.Events.SpectatorCounts);
        var first = FrameData(await viewer.JoinSpectator(locked, new() { Password = password }));
        Assert.Empty(fixture.Connections.RoomIdsFor("viewer"));
        await viewer.OnDisconnectedAsync(null);
        var back = fixture.Connect("viewer-back").Hub;
        Assert.True((await back.SignIn("viewer", SocialLobbyFixture.Key)).Authenticated);
        await Check(back, locked, true, true);
        await ExpectSpectatorError(ErrorCodes.RoomPasswordRequired, () => back.JoinSpectator(locked, new()));
        Assert.NotEqual(first.WatchId, FrameData(await back.JoinSpectator(locked, new() { Password = password })).WatchId);
        FrameData(await back.JoinSpectator(open, new()));
        Assert.True((await bob.SubmitIntent(open, "bob", "end", CityRaw(new SurrenderCommand()))).Accepted);
        // A cached playing row cannot give a finished room a new subscription.
        Assert.False((await back.ListPublicMatchesWithOptions(new()))!.Matches.Single(r => r.RoomId == open).CanSpectate);

        async Task Check(GameHub hub, string room, bool allowed, bool challenge)
        {
            var row = (await hub.ListPublicMatchesWithOptions(new()))!.Matches.Single(r => r.RoomId == room);
            var preview = Assert.IsType<RoomPreviewDto>(await hub.PreviewRoom(room));
            Assert.Equal((allowed, challenge), (row.CanSpectate, row.RequiresSpectatorPassword));
            Assert.Equal((allowed, challenge), (preview.CanSpectate, preview.RequiresSpectatorPassword));
        }
    }
}
