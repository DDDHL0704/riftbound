using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Protocol;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Fact]
    public async Task SpectatorLiveSendsOnlyCommittedBoardsAndResetsBothDirectionsOfARewind()
    {
        var journal = new TournamentRoomJournal();
        var fixture = new SocialLobbyFixture(journal);
        fixture.EnableSpectators();
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var (viewer, _) = await fixture.Register("carol");
        var id = (await alice.CreatePublicMatch("alice"))!.Match.RoomId;
        await bob.JoinRoom(id, "bob");
        var deck = await QueueDeckAsync();
        foreach (var name in new[] { "alice", "bob" })
            await Play(name, "deck", new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
                deck.MainDeck, deck.RuneDeck, deck.Battlefields));
        await Play("alice", "ready", new ReadyCommand());
        await Play("bob", "ready", new ReadyCommand());

        var session = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(id, default));
        var initial = journal.Entries[^1].AuthoritativeState;
        var join = await viewer.JoinSpectator(id, new());
        var first = FrameData(join);
        Assert.Equal((id, 0L, 1), (first.RoomId, first.Seq, first.Frame.GameNumber));
        Assert.All(first.Frame.Snapshot!.Table.Players, seat =>
        {
            Assert.Equal("spectator", seat.Perspective);
            Assert.Empty(seat.Zones.Hand);
            Assert.True(seat.Zones.HandHidden > 0);
        });
        var actor = initial.ActivePlayerId;
        var other = actor == "alice" ? "bob" : "alice";
        var mulligan = new MulliganCommand(initial.PlayerZones[actor].Hand.Take(1).ToArray());
        await Play(actor, "mulligan", mulligan);
        var played = await Read(1, false);
        var (json, binary) = GameHubMessagePackTests.Protocols();
        foreach (var protocol in new[] { json, binary })
        {
            var receipt = GameHubMessagePackTests.ReadCompletion(protocol, join);
            var wire = GameHubMessagePackTests.ReadInvocation(protocol,
                new InvocationMessage("SpectatorFrame", [played]), typeof(JsonElement));
            Assert.Equal(JsonValueKind.Null, receipt.GetProperty("error").ValueKind);
            var push = Assert.IsType<JsonElement>(Assert.Single(wire.Arguments));
            foreach (var data in new[] { receipt.GetProperty("data"), push })
            {
                Assert.Equal(first.WatchId, data.GetProperty("watchId").GetString());
                var encoded = data.GetRawText();
                foreach (var zone in initial.PlayerZones.Values)
                    foreach (var hidden in zone.Hand.Concat(zone.MainDeck).Concat(zone.RuneDeck))
                        Assert.DoesNotContain(JsonSerializer.Serialize(hidden), encoded);
                foreach (var key in new[] { "reconnectToken", "prompt", "rewindTargets", "sealedPool", "queuedDeck" })
                    Assert.DoesNotContain(JsonSerializer.Serialize(key), encoded);
            }
        }

        await Play(actor, "mulligan", mulligan);
        var own = await (actor == "alice" ? alice : bob).RequestRewindTargets(id);
        var otherHub = other == "alice" ? alice : bob;
        var opponent = await otherHub.RequestRewindTargets(id);
        Assert.Null(own.Error);
        Assert.Null(opponent.Error);
        var target = opponent.Targets[^1];
        var chosenName = OfficialCardSourceIdentityGroups.KnownDisplayName(initial.CardObjects[mulligan.HandObjectIds[0]].CardNo);
        Assert.NotNull(chosenName);
        Assert.Contains($"「{chosenName}」", own.Targets[^1].Description);
        Assert.Equal("调整起手牌", target.Description);
        Assert.Equal(own.Targets[^1] with { Description = "调整起手牌" }, target);
        Assert.Equal(ErrorCodes.SpectatorReadOnly, (await viewer.RequestRewindTargets(id)).Error?.Code);
        await Play(other, "request", new RequestRewindCommand(target.Step));
        await Read(2, false);
        var request = session.SnapshotFor(actor).RewindRequest!;
        await Play(actor, "accept", new AcceptRewindCommand(request.RequestStep));
        var restored = await Read(3, true);
        Assert.True(restored.Frame.Snapshot!.Tick > played.Frame.Snapshot!.Tick);
        var undo = (await otherHub.RequestRewindTargets(id)).Targets[^1];
        Assert.Equal(RewindTargetKinds.UndoRewind, undo.Kind);
        await Play(other, "undo", new RequestRewindCommand(undo.Step));
        await Read(4, false);
        await Play(actor, "undo-accept", new AcceptRewindCommand(session.SnapshotFor(actor).RewindRequest!.RequestStep));
        var back = await Read(5, true);
        var sync = FrameData(await viewer.SyncSpectator(first.WatchId));
        Assert.Equal((back.Seq, back.Frame.Snapshot!.Tick), (sync.Seq, sync.Frame.Snapshot!.Tick));
        Assert.Equal(new SpectatorLeftDto(first.WatchId, true), viewer.LeaveSpectator(first.WatchId).Data);
        await Play("bob", "finish", new SurrenderCommand());
        Assert.False(fixture.SpectatorMessages.Reader.TryRead(out _));

        async Task Play(string name, string intent, GameCommand command)
        {
            var receipt = await (name == "alice" ? alice : bob).SubmitIntent(id, name, intent, CityRaw(command));
            Assert.True(receipt.Accepted, receipt.Message);
        }

        async Task<SpectatorFrameDto> Read(long seq, bool reset)
        {
            var pushed = await fixture.ReadSpectatorAsync<SpectatorFrameDto>("carol");
            Assert.Equal((id, first.WatchId, seq, reset), (pushed.RoomId, pushed.WatchId, pushed.Seq, pushed.Reset));
            Assert.Equal(session.SnapshotFor(actor).Tick, pushed.Frame.Snapshot!.Tick);
            if (reset) Assert.Empty(pushed.Frame.Events);
            return pushed;
        }
    }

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
        await ExpectSpectatorError(ErrorCodes.MatchNotStarted, () => carol.JoinSpectator(id, new()));
        Assert.True((await alice.Ready(id, "alice", "ready")).Accepted);
        Assert.True((await bob.Ready(id, "bob", "ready")).Accepted);
        var room = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(id, default));
        var sequence = room.EventSequence;
        var first = FrameData(await carol.JoinSpectator(id, new()));
        Assert.Equal(first.WatchId, FrameData(await carol.JoinSpectator(id, new())).WatchId);
        var tab = fixture.Connect("carol-new");
        Assert.True((await tab.Hub.SignIn("carol", SocialLobbyFixture.Key)).Authenticated);
        var groupsBefore = tab.Groups.Added.Count;
        var second = FrameData(await tab.Hub.JoinSpectator(id, new()));
        Assert.NotEqual(first.WatchId, second.WatchId);
        Assert.Equal(groupsBefore, tab.Groups.Added.Count);
        Assert.Empty(fixture.Connections.RoomIdsFor("carol"));
        Assert.Empty(viewer.CallerClient.JoinedMessages);
        Assert.Empty(viewer.CallerClient.Snapshots);
        Assert.Empty(viewer.CallerClient.Prompts);
        Assert.Equal(new SpectatorCountDto(id, 1, 1), Assert.Single(fixture.Events.SpectatorCounts));
        await ExpectSpectatorError(ErrorCodes.SpectatorNotJoined, () => dan.SyncSpectator(second.WatchId));
        dan.LeaveSpectator(second.WatchId);
        var other = FrameData(await dan.JoinSpectator(id, new()));
        Assert.Equal(new SpectatorCountDto(id, 2, 2), subscriptions.Count(room));
        await carol.OnDisconnectedAsync(null);
        Assert.Equal(second.WatchId, FrameData(await tab.Hub.SyncSpectator(second.WatchId)).WatchId);
        Assert.Equal(sequence, room.EventSequence);
        Assert.Equal(["alice", "bob"], room.Players);

        await alice.OnDisconnectedAsync(null);
        var reconnected = fixture.Connect("alice-new");
        Assert.True((await reconnected.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        await reconnected.Hub.Reconnect(id, "alice", created.PlayerSession.ReconnectToken);
        Assert.Equal(new SpectatorCountDto(id, 2, 2), Assert.Single(reconnected.Clients.CallerClient.SpectatorCounts));
        dan.LeaveSpectator(other.WatchId);
        dan.LeaveSpectator(other.WatchId);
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
        await ExpectSpectatorError(ErrorCodes.AccountRequired, () => fixture.Connect("guest").Hub.JoinSpectator(room, new()));
        await ExpectSpectatorError(ErrorCodes.PlayerInMatch, () => alice.JoinSpectator(locked, new() { Password = password }));
        var aliceTab = fixture.Connect("alice-lobby");
        Assert.True((await aliceTab.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        await ExpectSpectatorError(ErrorCodes.PlayerInMatch, () => aliceTab.Hub.JoinSpectator(room, new()));

        var first = FrameData(await carol.JoinSpectator(room, new()));
        await ExpectSpectatorError(ErrorCodes.RoomPasswordRequired, () => carol.JoinSpectator(locked, new()));
        await ExpectSpectatorError(ErrorCodes.RoomPasswordInvalid, () => carol.JoinSpectator(locked, new() { Password = NewRoomPassword() }));
        Assert.Equal(first.WatchId, FrameData(await carol.SyncSpectator(first.WatchId)).WatchId);
        var second = FrameData(await carol.JoinSpectator(locked, new() { Password = password }));
        Assert.Equal(new SpectatorEndedDto(room, first.WatchId, "replaced"), Assert.Single(fixture.Events.SpectatorEnds));
        Assert.Equal(Assert.Single(fixture.Events.SpectatorEnds), await fixture.ReadSpectatorAsync<SpectatorEndedDto>("carol"));
        carol.LeaveSpectator(first.WatchId);
        await ExpectSpectatorError(ErrorCodes.SpectatorNotJoined, () => carol.SyncSpectator(first.WatchId));
        Assert.Equal(second.WatchId, FrameData(await carol.SyncSpectator(second.WatchId)).WatchId);
        Assert.Equal(ErrorCodes.SpectatorReadOnly, (await carol.Pass(locked, "carol", "pass")).ErrorCode);
        Assert.Equal(ErrorCodes.SpectatorReadOnly, (await carol.RequestEventHistory(locked, 0, 10)).Error?.Code);
        Assert.Equal(ErrorCodes.SpectatorReadOnly, (await carol.RequestRewindTargets(locked)).Error?.Code);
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
        await ExpectSpectatorError(ErrorCodes.SpectatorNotJoined, () => after.Hub.SyncSpectator(second.WatchId));
        await ExpectSpectatorError(ErrorCodes.RoomPasswordRequired, () => after.Hub.JoinSpectator(locked, new()));
        var joined = FrameData(await after.Hub.JoinSpectator(locked, new() { Password = password }));
        Assert.NotEqual(second.WatchId, joined.WatchId);
        Assert.Equal(0, joined.Seq);
        Assert.False(subscriptions.IsWatching("carol"));
    }

    [Fact]
    public async Task SpectatorAccessEndsBeforeSlowPrivacyNotificationCompletes()
    {
        var fixture = new SocialLobbyFixture(recoveryEnabled: true);
        var subscriptions = fixture.EnableSpectators();
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var (viewer, _) = await fixture.Register("carol");
        await Befriend(viewer, "carol", alice, "alice");
        var deck = await QueueDeckAsync();
        Assert.Equal(MatchmakingStates.Queued, (await alice.EnqueueMatchmaking("alice", deck)).State);
        var id = Assert.IsType<string>((await bob.EnqueueMatchmaking("bob", deck)).RoomId);
        await alice.JoinRoom(id, "alice");
        await bob.JoinRoom(id, "bob");
        Assert.True((await alice.Ready(id, "alice", "ready")).Accepted);
        Assert.True((await bob.Ready(id, "bob", "ready")).Accepted);
        var watch = FrameData(await viewer.JoinSpectator(id, new()));

        var pause = new PausedStoreOperation();
        fixture.Events.BeforeFlush = () => pause.WaitAsync(default).AsTask();
        var api = fixture.PrivacyEndpoints(subscriptions.RecheckFriendSpectatorsAsync);
        var saving = api.PutAsync("alice", new(FriendsMaySpectate: false), Request(SocialLobbyFixture.Key), default);
        try
        {
            await pause.Started.Task.WaitAsync(HangLimit);
            var ended = await fixture.ReadSpectatorAsync<SpectatorEndedDto>("carol").WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(new SpectatorEndedDto(id, watch.WatchId, "revoked"), ended);
            Assert.False(subscriptions.IsWatching("carol"));
            Assert.False(saving.IsCompleted);
        }
        finally { pause.Continue.TrySetResult(); }
        Assert.False(PrivacyValue(await saving).FriendsMaySpectate);
        await fixture.RestartFromRecovery(id);
        Assert.Equal(watch.Frame.Snapshot!.Tick, (await fixture.Sessions.GetOrCreateAsync(id, default)).SnapshotFor("alice").Tick);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LeavingAnAdminClosedRoomRemovesBothGroupsAndAllowsSpectating(bool connectionOnly)
    {
        var fixture = new SocialLobbyFixture(recoveryEnabled: true);
        fixture.EnableSpectators();
        var (admin, _) = await fixture.Register("admin");
        var (viewer, _, groups) = fixture.Connect("carol");
        Assert.True((await viewer.Register("carol", SocialLobbyFixture.Key)).Authenticated);
        var closed = (await viewer.CreatePublicMatch("carol"))!.Match.RoomId;
        var (_, _, live) = await StartSpectatorRoom(fixture, "alice", "bob");
        Assert.True((await admin.AdminEndMatch(closed)).Accepted);
        Assert.False(fixture.Connections.IsConnectionInRoom("carol", closed));

        if (connectionOnly) await viewer.LeaveRoomConnection();
        else await viewer.LeaveRoom();
        Assert.Contains(("carol", "room:" + closed), groups.Removed);
        Assert.Contains(("carol", GameHub.PlayerGroup(closed, "carol")), groups.Removed);
        var watch = FrameData(await viewer.JoinSpectator(live, new()));
        Assert.Equal(live, watch.RoomId);
        await fixture.RestartFromRecovery(live);
        Assert.Equal(watch.Frame.Snapshot!.Tick, (await fixture.Sessions.GetOrCreateAsync(live, default)).SnapshotFor("alice").Tick);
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
        await ExpectSpectatorError(ErrorCodes.SpectatingDisabled, () => carol.JoinSpectator(id, new()));
        Assert.True((await alice.RespondFriend("carol", true)).Accepted);
        await api.PutAsync("carol", new(false), Request(SocialLobbyFixture.Key), default);
        var watch = FrameData(await carol.JoinSpectator(id, new()));
        var actor = watch.Frame.Snapshot!.ActivePlayerId;
        var played = await (actor == "alice" ? alice : bob).SubmitIntent(id, actor, "keep", CityRaw(new MulliganCommand([])));
        Assert.True(played.Accepted, played.Message);
        var pushed = await fixture.ReadSpectatorAsync<SpectatorFrameDto>("carol");
        Assert.Equal((watch.WatchId, 1L), (pushed.WatchId, pushed.Seq));
        Assert.All(pushed.Frame.Snapshot!.Table.Players, seat => Assert.Empty(seat.Zones.Hand));
        Assert.True((await carol.RequestFriend("bob")).Accepted);
        Assert.True((await bob.RespondFriend("carol", true)).Accepted);
        Assert.True((await alice.RemoveFriend("carol")).Accepted);
        Assert.Equal(watch.WatchId, FrameData(await carol.SyncSpectator(watch.WatchId)).WatchId);
        Assert.True((await carol.RemoveFriend("bob")).Accepted);
        Assert.Equal(new SpectatorEndedDto(id, watch.WatchId, "revoked"), Assert.Single(fixture.Events.SpectatorEnds));

        Assert.True((await alice.RequestFriend("carol")).Accepted);
        Assert.True((await carol.RespondFriend("alice", true)).Accepted);
        Assert.True((await dan.RequestFriend("bob")).Accepted);
        Assert.True((await bob.RespondFriend("dan", true)).Accepted);
        FrameData(await carol.JoinSpectator(id, new()));
        FrameData(await dan.JoinSpectator(id, new()));
        await api.PutAsync("bob", new(false), Request(SocialLobbyFixture.Key), default);
        Assert.False(subscriptions.IsWatching("carol"));
        Assert.False(subscriptions.IsWatching("dan"));
        Assert.Equal(0, fixture.Events.SpectatorCounts[^1].Count);
        await ExpectSpectatorError(ErrorCodes.SpectatingDisabled, () => carol.JoinSpectator(id, new()));
        await api.PutAsync("bob", new(true), Request(SocialLobbyFixture.Key), default);
        Assert.False(subscriptions.IsWatching("carol"));
        FrameData(await carol.JoinSpectator(id, new()));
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
        await ExpectSpectatorError(ErrorCodes.MatchNotStarted, () => carol.JoinSpectator(id, new()));
        Assert.False(Assert.Single((await carol.ListPublicMatchesWithOptions(new()))!.Matches).CanSpectate);
        if (draft)
            for (var number = 1; number <= 104; number++)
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
        await ExpectSpectatorError(ErrorCodes.MatchNotStarted, () => carol.JoinSpectator(id, new()));
        await Act("bob", new ReadyCommand());
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(Assert.Single((await carol.ListPublicMatchesWithOptions(new()))!.Matches).CanSpectate);
        var watch = FrameData(await carol.JoinSpectator(id, new()));
        Assert.Equal("playing", watch.Frame.Phase);
        await Act("bob", new SurrenderCommand());
        var terminal = await fixture.ReadSpectatorAsync<SpectatorFrameDto>("carol");
        Assert.Equal((1, "gameEnded", 1L), (terminal.Frame.GameNumber, terminal.Frame.Phase, terminal.Seq));
        Assert.NotNull(terminal.Frame.Snapshot);
        Assert.Contains(terminal.Frame.Events, e => e.Kind == "SERIES_GAME_COMPLETED");
        var waiting = await fixture.ReadSpectatorAsync<SpectatorFrameDto>("carol");
        Assert.Equal((2, "betweenGames", 2L), (waiting.Frame.GameNumber, waiting.Frame.Phase, waiting.Seq));
        Assert.Null(waiting.Frame.Snapshot);
        Assert.Empty(waiting.Frame.Events);
        Assert.Equal(1, waiting.Frame.Wins!["alice"]);
        Assert.Equal(MatchStatuses.Seating, room.Status);
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(Assert.Single((await dan.ListPublicMatchesWithOptions(new()))!.Matches) is
            { Phase: "betweenGames", CanSpectate: true, Turn: null });
        Assert.True((await dan.PreviewRoom(id))!.CanSpectate);
        Assert.Equal(watch.WatchId, FrameData(await carol.SyncSpectator(watch.WatchId)).WatchId);
        Assert.Equal("betweenGames", FrameData(await dan.JoinSpectator(id, new())).Frame.Phase);
        Assert.Equal(2, subscriptions.Count(room).Count);
        Assert.Empty(fixture.Events.SpectatorEnds);

        async Task Act(string player, GameCommand command)
        {
            var receipt = await (player == "alice" ? alice : bob).SubmitIntent(
                id, player, "act-" + journal.Entries.Count, CityRaw(command));
            Assert.True(receipt.Accepted, receipt.Message);
        }
    }

    [Fact]
    public async Task AdminClosureReleasesAllLobbyReferencesWhilePlayersStayOnline()
    {
        var fixture = new SocialLobbyFixture();
        fixture.EnableSpectators();
        var (admin, _) = await fixture.Register("admin");
        var (alice, bob, room) = await StartSpectatorRoom(fixture, "alice", "bob");
        var (tab, _, _) = fixture.Connect("other-tab");
        Assert.True((await tab.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        await tab.JoinRoom(room, "alice");
        var seats = new[] { ("alice", "alice"), ("alice", "other-tab"), ("bob", "bob") };
        foreach (var (player, connection) in seats)
            Assert.Equal(room, fixture.Lobby.RoomFor(player, connection)?.RoomId);

        Assert.True((await admin.AdminEndMatch(room)).Accepted);
        foreach (var (player, connection) in seats)
            Assert.Null(fixture.Lobby.RoomFor(player, connection));
        await alice.LeaveRoom();
        await bob.LeaveRoom();
        Assert.Equal(SocialLobby.Lobby, fixture.Lobby.Status("alice"));
        Assert.Equal(SocialLobby.Lobby, fixture.Lobby.Status("bob"));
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
        var watch = FrameData(await carol.JoinSpectator(id, new()));
        if (reason == "finished")
            Assert.True((await bob.SubmitIntent(id, "bob", "end", CityRaw(new SurrenderCommand()))).Accepted);
        else if (reason == "closed")
            Assert.True((await admin.AdminEndMatch(id)).Accepted);
        else
            Assert.True((await admin.AdminBanPlayer("carol", "moderation", null)).Accepted);
        if (reason == "finished")
        {
            Assert.True(fixture.Lobby.AtFinishedRoom("alice", id));
            var terminal = await fixture.ReadSpectatorAsync<SpectatorFrameDto>("carol");
            Assert.Equal(watch.WatchId, terminal.WatchId);
            Assert.Equal("matchEnded", terminal.Frame.Phase);
            Assert.Equal("bob 认输", Assert.Single(terminal.Frame.Events, e => e.Kind == "PLAYER_SURRENDERED").Description);
            Assert.Equal("alice 赢得对局", Assert.Single(terminal.Frame.Events, e => e.Kind == "MATCH_WON").Description);
            Assert.NotNull(terminal.Frame.Snapshot);
        }
        Assert.Equal(new SpectatorEndedDto(id, watch.WatchId, reason),
            await fixture.ReadSpectatorAsync<SpectatorEndedDto>("carol"));
        Assert.False(subscriptions.IsWatching("carol"));
        Assert.Equal([1, 0], fixture.Events.SpectatorCounts.Select(c => c.Count));
        await ExpectSpectatorError(reason switch
        {
            "closed" => ErrorCodes.MatchNotFound,
            "finished" => ErrorCodes.MatchFinished,
            _ => ErrorCodes.AccountRequired
        }, () => carol.JoinSpectator(id, new()));
    }

    [Fact]
    public async Task SpectatorSubscriptionHonorsRoomSwitchAndExcludesPracticeWithoutRestoringRooms()
    {
        var fixture = new SocialLobbyFixture();
        fixture.EnableSpectators();
        var (viewer, _) = await fixture.Register("viewer");
        var (_, _, id) = await StartSpectatorRoom(fixture, "alice", "bob", new(AllowSpectators: false));
        await ExpectSpectatorError(ErrorCodes.SpectatingDisabled, () => viewer.JoinSpectator(id, new()));
        var (host, _) = await fixture.Register("host");
        var practice = (await host.CreatePublicMatchWithOptions("host", new(Practice: true)))!.Match.RoomId;
        await ExpectSpectatorError(ErrorCodes.SpectatingUnsupported, () => viewer.JoinSpectator(practice, new()));
        await ExpectSpectatorError(ErrorCodes.MatchNotFound, () => viewer.JoinSpectator("RB-MISSING", new()));
        Assert.Null(await fixture.Sessions.FindAsync("RB-MISSING", default));
        Assert.Empty(fixture.Events.SpectatorCounts);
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

    private static SpectatorFrameDto FrameData(SpectatorResultDto<SpectatorFrameDto> receipt)
    {
        Assert.Null(receipt.Error);
        var data = Assert.IsType<SpectatorFrameDto>(receipt.Data);
        Assert.True(data.Reset);
        Assert.Empty(data.Frame.Events);
        return data;
    }

    private static async Task ExpectSpectatorError(string code, Func<Task<SpectatorResultDto<SpectatorFrameDto>>> attempt)
    {
        var receipt = await attempt();
        Assert.Null(receipt.Data);
        Assert.Equal(code, receipt.Error?.Code);
    }
}
