using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Fact]
    public async Task SpectatorSubscriptionCountsAccountsAcrossTabsAndResendsToReconnectingPlayer()
    {
        var fixture = new SocialLobbyFixture();
        var subscriptions = fixture.EnableSpectators();
        var (alice, aliceClients) = await fixture.Register("alice");
        var (bob, bobClients) = await fixture.Register("bob");
        var (carol, viewer) = await fixture.Register("carol");
        var (dan, _) = await fixture.Register("dan");
        var created = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatch("alice"));
        var id = created.Match.RoomId;
        await bob.JoinRoom(id, "bob");
        Assert.Equal(new SpectatorCountDto(id, 0, 0), Assert.Single(aliceClients.CallerClient.SpectatorCounts));
        Assert.Equal(new SpectatorCountDto(id, 0, 0), Assert.Single(bobClients.CallerClient.SpectatorCounts));
        await ExpectSpectatorError(ErrorCodes.MatchNotStarted, () => carol.SubscribeSpectatorAsync(id));
        Assert.True((await alice.Ready(id, "alice", "ready")).Accepted);
        Assert.True((await bob.Ready(id, "bob", "ready")).Accepted);
        var room = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(id, default));
        var sequence = room.EventSequence;
        var first = await carol.SubscribeSpectatorAsync(id);
        Assert.Same(first, await carol.SubscribeSpectatorAsync(id));
        var tab = fixture.Connect("carol-new");
        Assert.True((await tab.Hub.SignIn("carol", SocialLobbyFixture.Key)).Authenticated);
        var groupsBefore = tab.Groups.Added.Count;
        var second = await tab.Hub.SubscribeSpectatorAsync(id);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(groupsBefore, tab.Groups.Added.Count);
        Assert.Empty(fixture.Connections.RoomIdsFor("carol"));
        Assert.Empty(viewer.CallerClient.JoinedMessages);
        Assert.Empty(viewer.CallerClient.Snapshots);
        Assert.Empty(viewer.CallerClient.Prompts);
        Assert.Equal(new SpectatorCountDto(id, 1, 1), Assert.Single(fixture.Events.SpectatorCounts));
        await ExpectSpectatorError(ErrorCodes.SpectatorNotJoined, () => dan.RecheckSpectatorAsync(second.Id));
        dan.UnsubscribeSpectator(second.Id);
        var other = await dan.SubscribeSpectatorAsync(id);
        Assert.Equal(new SpectatorCountDto(id, 2, 2), subscriptions.Count(room));
        await carol.OnDisconnectedAsync(null);
        Assert.Same(second, await tab.Hub.RecheckSpectatorAsync(second.Id));
        Assert.Equal(sequence, room.EventSequence);
        Assert.Equal(["alice", "bob"], room.Players);

        await alice.OnDisconnectedAsync(null);
        var reconnected = fixture.Connect("alice-new");
        Assert.True((await reconnected.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        await reconnected.Hub.Reconnect(id, "alice", created.PlayerSession.ReconnectToken);
        Assert.Equal(new SpectatorCountDto(id, 2, 2), Assert.Single(reconnected.Clients.CallerClient.SpectatorCounts));
        dan.UnsubscribeSpectator(other.Id);
        dan.UnsubscribeSpectator(other.Id);
        await tab.Hub.SignOut();
        Assert.Equal(new SpectatorCountDto(id, 0, 4), subscriptions.Count(room));
        Assert.Equal([1, 2, 1, 0], fixture.Events.SpectatorCounts.Select(c => c.Count));
        Assert.Equal([1L, 2L, 3L, 4L], fixture.Events.SpectatorCounts.Select(c => c.Revision));
        Assert.All(fixture.CountGroups, groups => Assert.Equal(
            new[] { $"room:{id}:player:alice", $"room:{id}:player:bob" }, groups));
        Assert.Empty(fixture.Events.SpectatorEnds);

        var (json, binary) = GameHubMessagePackTests.Protocols();
        foreach (var protocol in new[] { json, binary })
        {
            var payload = GameHubMessagePackTests.ReadCompletion(protocol, subscriptions.Count(room));
            Assert.Equal(["roomId", "count", "revision"], payload.EnumerateObject().Select(p => p.Name));
        }
    }

    [Fact]
    public async Task SpectatorSubscriptionChecksSeatPasswordAndSwitchesWithoutAStaleLeave()
    {
        var fixture = new SocialLobbyFixture();
        var subscriptions = fixture.EnableSpectators();
        var (carol, clients) = await fixture.Register("carol");
        var (alice, _, room) = await StartSpectatorRoom(fixture, "alice", "bob");
        var password = NewRoomPassword();
        var (_, _, locked) = await StartSpectatorRoom(fixture, "dave", "erin",
            new(Access: "password") { Password = password });
        await ExpectSpectatorError(ErrorCodes.AccountRequired, () => fixture.Connect("guest").Hub.SubscribeSpectatorAsync(room));
        await ExpectSpectatorError(ErrorCodes.PlayerInMatch, () => alice.SubscribeSpectatorAsync(locked, password));
        var aliceTab = fixture.Connect("alice-lobby");
        Assert.True((await aliceTab.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        await ExpectSpectatorError(ErrorCodes.PlayerInMatch, () => aliceTab.Hub.SubscribeSpectatorAsync(room));

        var first = await carol.SubscribeSpectatorAsync(room);
        await ExpectSpectatorError(ErrorCodes.RoomPasswordRequired, () => carol.SubscribeSpectatorAsync(locked));
        await ExpectSpectatorError(ErrorCodes.RoomPasswordInvalid, () => carol.SubscribeSpectatorAsync(locked, NewRoomPassword()));
        Assert.Same(first, await carol.RecheckSpectatorAsync(first.Id));
        var second = await carol.SubscribeSpectatorAsync(locked, password);
        Assert.Equal(new SpectatorEndedDto(room, first.Id, "replaced"), Assert.Single(fixture.Events.SpectatorEnds));
        Assert.Equal(["carol"], fixture.EndRecipients);
        carol.UnsubscribeSpectator(first.Id);
        await ExpectSpectatorError(ErrorCodes.SpectatorNotJoined, () => carol.RecheckSpectatorAsync(first.Id));
        Assert.Same(second, await carol.RecheckSpectatorAsync(second.Id));
        Assert.Equal(ErrorCodes.SpectatorReadOnly, (await carol.Pass(locked, "carol", "pass")).ErrorCode);
        Assert.Equal(ErrorCodes.SpectatorReadOnly, (await carol.RequestEventHistory(locked, 0, 10)).Error?.Code);
        await carol.RequestSnapshot(locked, "carol");
        Assert.Null(await carol.RequestPromptDiagnostics(locked));
        Assert.Empty(clients.CallerClient.Snapshots);
        Assert.Equal(ErrorCodes.SpectatorReadOnly, (await carol.SendChat(locked, "carol", "chat", "hi")).ErrorCode);
        Assert.Equal(ErrorCodes.SpectatorReadOnly, (await carol.SendPing(locked, "carol", "ping", "bob")).ErrorCode);
        Assert.Null(await carol.CreatePublicMatch("carol"));
        Assert.Empty(fixture.Connections.RoomIdsFor("carol"));
        Assert.True(subscriptions.IsWatching("carol"));
        await carol.OnDisconnectedAsync(null);
        var after = fixture.Connect("carol-after");
        Assert.True((await after.Hub.SignIn("carol", SocialLobbyFixture.Key)).Authenticated);
        await ExpectSpectatorError(ErrorCodes.RoomPasswordRequired, () => after.Hub.SubscribeSpectatorAsync(locked));
        Assert.False(subscriptions.IsWatching("carol"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SpectatorSubscriptionRechecksBothPlayersAndSurvivingFriendship(bool ranked)
    {
        var fixture = new SocialLobbyFixture();
        var subscriptions = fixture.EnableSpectators();
        if (ranked) await fixture.CompleteRecordedMatchesAsync("alice", "bob");
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var (carol, _) = await fixture.Register("carol");
        var (dan, _) = await fixture.Register("dan");
        var api = fixture.PrivacyEndpoints(subscriptions.RecheckFriendSpectatorsAsync);
        var deck = await QueueDeckAsync();
        await (ranked ? alice.EnqueueRankedMatchmaking("alice", deck) : alice.EnqueueMatchmaking("alice", deck));
        var match = await (ranked ? bob.EnqueueRankedMatchmaking("bob", deck) : bob.EnqueueMatchmaking("bob", deck));
        var id = Assert.IsType<string>(match.RoomId);
        await alice.JoinRoom(id, "alice");
        await bob.JoinRoom(id, "bob");
        Assert.True((await alice.Ready(id, "alice", "ready")).Accepted);
        Assert.True((await bob.Ready(id, "bob", "ready")).Accepted);

        Assert.True((await carol.RequestFriend("alice")).Accepted);
        await ExpectSpectatorError(ErrorCodes.SpectatingDisabled, () => carol.SubscribeSpectatorAsync(id));
        Assert.True((await alice.RespondFriend("carol", true)).Accepted);
        await api.PutAsync("carol", new(false), Request(SocialLobbyFixture.Key), default);
        var watch = await carol.SubscribeSpectatorAsync(id);
        Assert.True((await carol.RequestFriend("bob")).Accepted);
        Assert.True((await bob.RespondFriend("carol", true)).Accepted);
        Assert.True((await alice.RemoveFriend("carol")).Accepted);
        Assert.Same(watch, await carol.RecheckSpectatorAsync(watch.Id));
        Assert.True((await carol.RemoveFriend("bob")).Accepted);
        Assert.Equal(new SpectatorEndedDto(id, watch.Id, "revoked"), Assert.Single(fixture.Events.SpectatorEnds));

        Assert.True((await alice.RequestFriend("carol")).Accepted);
        Assert.True((await carol.RespondFriend("alice", true)).Accepted);
        Assert.True((await dan.RequestFriend("bob")).Accepted);
        Assert.True((await bob.RespondFriend("dan", true)).Accepted);
        await carol.SubscribeSpectatorAsync(id);
        await dan.SubscribeSpectatorAsync(id);
        await api.PutAsync("bob", new(false), Request(SocialLobbyFixture.Key), default);
        Assert.False(subscriptions.IsWatching("carol"));
        Assert.False(subscriptions.IsWatching("dan"));
        Assert.Equal(0, fixture.Events.SpectatorCounts[^1].Count);
        await ExpectSpectatorError(ErrorCodes.SpectatingDisabled, () => carol.SubscribeSpectatorAsync(id));
        await api.PutAsync("bob", new(true), Request(SocialLobbyFixture.Key), default);
        Assert.False(subscriptions.IsWatching("carol"));
        await carol.SubscribeSpectatorAsync(id);
        await api.PutAsync("alice", new(false), Request(SocialLobbyFixture.Key), default);
        Assert.False(subscriptions.IsWatching("carol"));
        Assert.All(fixture.Events.SpectatorEnds, e => Assert.Equal("revoked", e.Reason));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SpectatorSubscriptionWaitsForPlayThenSurvivesSealedSideboarding(bool draft)
    {
        var journal = new TournamentRoomJournal();
        var fixture = new SocialLobbyFixture(journal);
        var subscriptions = fixture.EnableSpectators();
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var (carol, _) = await fixture.Register("carol");
        var (dan, _) = await fixture.Register("dan");
        var settings = new CreatePublicMatchOptionsDto(MatchFormats.Sealed, "OGN", 3, TwoPlayerDraft: draft);
        var id = (await alice.CreatePublicMatchWithOptions("alice", settings))!.Match.RoomId;
        await bob.JoinRoom(id, "bob");
        var room = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(id, default));
        await ExpectSpectatorError(ErrorCodes.MatchNotStarted, () => carol.SubscribeSpectatorAsync(id));
        if (draft)
            for (var number = 1; number <= 72; number++)
                await PickFromHub(room, alice, bob, number);
        var chooser = room.SnapshotFor("alice").Series!.PlayOrderChooserPlayerId!;
        await Act(chooser, new ChoosePlayOrderCommand(true));
        foreach (var player in new[] { "alice", "bob" })
        {
            var deck = await SealedSubmittedOpeningTests.Deck(
                journal.Entries[^1].AuthoritativeState.PlayerSealedPools![player], false, false, 1);
            await Act(player, new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
                deck.MainDeck, deck.RuneDeck, deck.Battlefields));
        }
        await Act("alice", new ReadyCommand());
        await ExpectSpectatorError(ErrorCodes.MatchNotStarted, () => carol.SubscribeSpectatorAsync(id));
        await Act("bob", new ReadyCommand());
        var watch = await carol.SubscribeSpectatorAsync(id);
        await Act("bob", new SurrenderCommand());
        Assert.Equal(MatchStatuses.Seating, room.Status);
        Assert.Same(watch, await carol.RecheckSpectatorAsync(watch.Id));
        await dan.SubscribeSpectatorAsync(id);
        Assert.Equal(2, subscriptions.Count(room).Count);
        Assert.Empty(fixture.Events.SpectatorEnds);

        async Task Act(string player, GameCommand command)
        {
            var receipt = await (player == "alice" ? alice : bob).SubmitIntent(
                id, player, "act-" + journal.Entries.Count, CityRaw(command));
            Assert.True(receipt.Accepted, receipt.Message);
        }
    }

    [Theory]
    [InlineData("closed")]
    [InlineData("finished")]
    [InlineData("revoked")]
    public async Task SpectatorSubscriptionEndsWithRoomOrAccount(string reason)
    {
        var fixture = new SocialLobbyFixture();
        var subscriptions = fixture.EnableSpectators();
        var (admin, _) = await fixture.Register("admin");
        var (carol, _) = await fixture.Register("carol");
        var (_, bob, id) = await StartSpectatorRoom(fixture, "alice", "bob");
        var watch = await carol.SubscribeSpectatorAsync(id);
        if (reason == "finished")
            Assert.True((await bob.SubmitIntent(id, "bob", "end", CityRaw(new SurrenderCommand()))).Accepted);
        else if (reason == "closed")
            Assert.True((await admin.AdminEndMatch(id)).Accepted);
        else
            Assert.True((await admin.AdminBanPlayer("carol", "moderation", null)).Accepted);
        Assert.False(subscriptions.IsWatching("carol"));
        Assert.Equal(new SpectatorEndedDto(id, watch.Id, reason), Assert.Single(fixture.Events.SpectatorEnds));
        Assert.Equal(["carol"], fixture.EndRecipients);
        Assert.Equal([1, 0], fixture.Events.SpectatorCounts.Select(c => c.Count));
        await ExpectSpectatorError(reason switch
        {
            "closed" => ErrorCodes.MatchNotFound,
            "finished" => ErrorCodes.MatchFinished,
            _ => ErrorCodes.AccountRequired
        }, () => carol.SubscribeSpectatorAsync(id));
    }

    [Fact]
    public async Task SpectatorSubscriptionHonorsRoomSwitchAndExcludesPracticeWithoutRestoringRooms()
    {
        var fixture = new SocialLobbyFixture();
        fixture.EnableSpectators();
        var (viewer, _) = await fixture.Register("viewer");
        var (_, _, id) = await StartSpectatorRoom(fixture, "alice", "bob", new(AllowSpectators: false));
        await ExpectSpectatorError(ErrorCodes.SpectatingDisabled, () => viewer.SubscribeSpectatorAsync(id));
        var (host, _) = await fixture.Register("host");
        var practice = (await host.CreatePublicMatchWithOptions("host", new(Practice: true)))!.Match.RoomId;
        await ExpectSpectatorError(ErrorCodes.SpectatingUnsupported, () => viewer.SubscribeSpectatorAsync(practice));
        await ExpectSpectatorError(ErrorCodes.MatchNotFound, () => viewer.SubscribeSpectatorAsync("RB-MISSING"));
        Assert.Null(await fixture.Sessions.FindAsync("RB-MISSING", default));
        Assert.Empty(fixture.Events.SpectatorCounts);
        Assert.DoesNotContain(typeof(GameHub).GetMethods(), method => method.Name.Contains("Spectator"));
    }

    private static async Task<(GameHub First, GameHub Second, string Id)> StartSpectatorRoom(SocialLobbyFixture fixture,
        string first, string second, CreatePublicMatchOptionsDto? options = null)
    {
        var (a, _) = await fixture.Register(first);
        var (b, _) = await fixture.Register(second);
        var id = (await a.CreatePublicMatchWithOptions(first, options ?? new()))!.Match.RoomId;
        if (options?.ReadPassword() is { } password)
            await b.JoinRoomWithOptions(id, second, new() { Password = password });
        else await b.JoinRoom(id, second);
        Assert.True((await a.Ready(id, first, "ready")).Accepted);
        Assert.True((await b.Ready(id, second, "ready")).Accepted);
        Assert.Equal(MatchStatuses.InProgress, (await fixture.Sessions.FindAsync(id, default))!.Status);
        return (a, b, id);
    }

    private static async Task ExpectSpectatorError(string code, Func<Task<SpectatorWatch>> attempt)
    {
        var error = await Assert.ThrowsAsync<MatchSessionException>(attempt);
        Assert.Equal(code, error.Code);
    }
}
