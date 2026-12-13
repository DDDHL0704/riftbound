using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Riftbound.Api.Hubs;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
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

    [Fact]
    public async Task SocialLobbyTracksPresenceAcrossTabsQueuesAndRooms()
    {
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var secondTab = fixture.Connect("alice-second").Hub;
        Assert.True((await secondTab.Authenticate("alice", SocialLobbyFixture.Key)).Authenticated);
        await fixture.Ladder.SetAvatarAsync("alice", "OGN-001", default);

        Assert.Equal(2, (await bob.ListOnlinePlayers()).Count);
        Assert.Equal(new PresenceDto("alice", "LOBBY"), Assert.Single(fixture.Events.PresenceMessages, entry => entry.Handle == "alice"));
        Assert.Equal(MatchmakingStates.Queued, (await secondTab.EnqueueMatchmaking("alice")).State);
        Assert.Equal("MATCHMAKING", (await bob.ListOnlinePlayers()).Players[0].Status);
        Assert.Equal(ErrorCodes.PlayerBusy, (await bob.InvitePlayer("alice", new())).ErrorCode);
        await alice.OnDisconnectedAsync(null);
        Assert.Equal("MATCHMAKING", (await bob.ListOnlinePlayers()).Players[0].Status);
        await secondTab.CancelMatchmaking("alice");
        Assert.Equal(MatchmakingStates.Queued, (await secondTab.EnqueueRankedMatchmaking("alice")).State);
        await secondTab.CancelRankedMatchmaking("alice");
        await secondTab.JoinRoom("RB-LOBBY", "alice");
        var player = (await bob.ListOnlinePlayers()).Players[0];
        Assert.Equal(new OnlinePlayerDto("alice", "IN_MATCH", "OGN-001", "白银", 1000), player);
        await secondTab.LeaveRoom();
        await secondTab.OnDisconnectedAsync(null);

        Assert.Equal(new[] { "LOBBY", "MATCHMAKING", "LOBBY", "MATCHMAKING", "LOBBY", "IN_MATCH", "LOBBY", "OFFLINE" },
            fixture.Events.PresenceMessages.Where(entry => entry.Handle == "alice").Select(entry => entry.Status));
        Assert.Equal(1, (await bob.ListOnlinePlayers()).Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LobbyKeepsCancellationWhenAnEnqueuePushIsDelayed(bool ranked)
    {
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var pause = new PausedStoreOperation();
        var otherTab = fixture.Connect("alice-second", _ => pause.WaitAsync(default).AsTask()).Hub;
        Assert.True((await otherTab.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);

        var enqueue = ranked ? otherTab.EnqueueRankedMatchmaking("alice") : otherTab.EnqueueMatchmaking("alice");
        try
        {
            await pause.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("MATCHMAKING", (await bob.ListOnlinePlayers()).Players.Single(player => player.Handle == "alice").Status);
            var cancel = ranked ? alice.CancelRankedMatchmaking("alice") : alice.CancelMatchmaking("alice");
            Assert.Equal(MatchmakingStates.Cancelled, (await cancel.WaitAsync(TimeSpan.FromSeconds(5))).State);
        }
        finally { pause.Continue.TrySetResult(); }

        Assert.Equal(MatchmakingStates.Cancelled, (await enqueue.WaitAsync(TimeSpan.FromSeconds(5))).State);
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
        var pause = new PausedStoreOperation();
        var otherTab = fixture.Connect("alice-second", _ => pause.WaitAsync(default).AsTask()).Hub;
        Assert.True((await otherTab.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);

        var enqueue = ranked ? otherTab.EnqueueRankedMatchmaking("alice") : otherTab.EnqueueMatchmaking("alice");
        MatchmakingQueueResult match;
        try
        {
            await pause.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using (await fixture.Sessions.AccountOperations.BeginAsync(default, "alice"))
            {
                var bobReceipt = await (ranked ? bob.EnqueueRankedMatchmaking("bob") : bob.EnqueueMatchmaking("bob"))
                    .WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(MatchmakingStates.Queued, bobReceipt.State);
            }
            match = Assert.IsType<MatchmakingQueueResult>(await fixture.MatchWaitingAsync(ranked));
            Assert.Equal(MatchmakingStates.Matched, match.State);
        }
        finally { pause.Continue.TrySetResult(); }

        var receipt = await enqueue.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(MatchmakingStates.Matched, receipt.State);
        Assert.Equal(match.RoomId, receipt.RoomId);
        Assert.Equal("bob", receipt.OpponentPlayerId);
        Assert.Equal("alice", receipt.PlayerSession?.PlayerId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PairingFailureRollsBackTheNewEntrantAndTheirLobbyStatus(bool ranked)
    {
        var fixture = new SocialLobbyFixture(new FailingPairSeatJournal());
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        Assert.Equal(MatchmakingStates.Queued, (await (ranked ? bob.EnqueueRankedMatchmaking("bob") : bob.EnqueueMatchmaking("bob"))).State);

        var rejected = await (ranked ? alice.EnqueueRankedMatchmaking("alice") : alice.EnqueueMatchmaking("alice"));
        Assert.Equal(MatchmakingStates.Rejected, rejected.State);
        var players = (await bob.ListOnlinePlayers()).Players.ToDictionary(player => player.Handle);
        Assert.Equal("LOBBY", players["alice"].Status);
        Assert.Equal("MATCHMAKING", players["bob"].Status);
        Assert.Null(await fixture.MatchWaitingAsync(ranked));
        var cancel = await (ranked ? alice.CancelRankedMatchmaking("alice") : alice.CancelMatchmaking("alice"));
        Assert.Equal(MatchmakingStates.Idle, cancel.State);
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
        Assert.True((await admin.SignIn("admin", SocialLobbyFixture.Key)).Authenticated);
        var previousTab = fixture.Connect("alice-previous").Hub;
        Assert.True((await previousTab.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        Assert.True((await alice.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        Assert.Equal(MatchmakingStates.Queued, (await previousTab.EnqueueMatchmaking("alice")).State);
        Assert.Equal(MatchmakingStates.Queued, (await previousTab.EnqueueRankedMatchmaking("alice")).State);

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
        Assert.Equal(MatchmakingStates.Queued, (await bob.EnqueueMatchmaking("bob")).State);
        Assert.Equal(MatchmakingStates.Queued, (await bob.EnqueueRankedMatchmaking("bob")).State);
        Assert.Null(await fixture.MatchWaitingAsync(false));
        Assert.Null(await fixture.MatchWaitingAsync(true));
        Assert.Equal("LOBBY", (await bob.ListOnlinePlayers()).Players.Single(player => player.Handle == "alice").Status);
    }

    private sealed class FailingPairSeatJournal : IMatchJournal
    {
        private bool failed;

        public ValueTask RecordAsync(MatchJournalEntry entry, CancellationToken cancellationToken)
        {
            if (!failed && entry.PlayerId == "alice" && entry.CommandType == MatchSession.RoomSeatCommandType)
            {
                failed = true;
                throw new InvalidOperationException("Seat write failed.");
            }
            return ValueTask.CompletedTask;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BothMatchedPlayersCanEnterWhenEnqueuingConnectionCancelsDuringLobbyPush(bool ranked)
    {
        var fixture = new SocialLobbyFixture();
        var (opponent, opponentClients) = await fixture.Register("alice");
        var queued = await (ranked ? opponent.EnqueueRankedMatchmaking("alice") : opponent.EnqueueMatchmaking("alice"));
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
            ? entrant.EnqueueRankedMatchmaking("bob") : entrant.EnqueueMatchmaking("bob"));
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
        var fixture = new SocialLobbyFixture();
        var (alice, aliceClients) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        await (ranked ? bob.EnqueueRankedMatchmaking("bob") : bob.EnqueueMatchmaking("bob"));
        var match = await (ranked ? alice.EnqueueRankedMatchmaking("alice") : alice.EnqueueMatchmaking("alice"));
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
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnteredAndLeftRoomDoesNotReceiveMatchmakingReplay(bool ranked)
    {
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        await (ranked ? bob.EnqueueRankedMatchmaking("bob") : bob.EnqueueMatchmaking("bob"));
        var match = await (ranked ? alice.EnqueueRankedMatchmaking("alice") : alice.EnqueueMatchmaking("alice"));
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
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        await (ranked ? bob.EnqueueRankedMatchmaking("bob") : bob.EnqueueMatchmaking("bob"));
        var match = await (ranked ? alice.EnqueueRankedMatchmaking("alice") : alice.EnqueueMatchmaking("alice"));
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
            await pause.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            signIn = resumed.Hub.SignIn("alice", SocialLobbyFixture.Key);
        }
        finally { pause.Continue.TrySetResult(); }

        Assert.Equal(DevelopmentMatchRemoval.Removed, await close.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True((await signIn.WaitAsync(TimeSpan.FromSeconds(5))).Authenticated);
        Assert.Empty(resumed.Clients.CallerClient.MatchmakingMessages);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedRoomGroupJoinLeavesSeatAvailableForMatchmakingReplay(bool ranked)
    {
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        await (ranked ? bob.EnqueueRankedMatchmaking("bob") : bob.EnqueueMatchmaking("bob"));
        var match = await (ranked ? alice.EnqueueRankedMatchmaking("alice") : alice.EnqueueMatchmaking("alice"));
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
    public async Task OtherModeCancellationDoesNotConsumeOriginalMatchmakingReplay(bool ranked)
    {
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        await (ranked ? bob.EnqueueRankedMatchmaking("bob") : bob.EnqueueMatchmaking("bob"));
        var match = await (ranked ? alice.EnqueueRankedMatchmaking("alice") : alice.EnqueueMatchmaking("alice"));
        var roomId = Assert.IsType<string>(match.RoomId);
        await alice.OnDisconnectedAsync(null);

        var recovered = fixture.Connect("alice-recovered");
        Assert.True((await recovered.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        var replay = Assert.IsType<MatchmakingStatusDto>(
            Assert.Single(recovered.Clients.CallerClient.MatchmakingMessages).Payload);
        Assert.Equal(roomId, replay.RoomId);
        var otherModeQueued = ranked
            ? await recovered.Hub.EnqueueMatchmaking("alice")
            : await recovered.Hub.EnqueueRankedMatchmaking("alice");
        Assert.Equal(MatchmakingStates.Queued, otherModeQueued.State);
        var otherModeCancelled = ranked
            ? await recovered.Hub.CancelMatchmaking("alice")
            : await recovered.Hub.CancelRankedMatchmaking("alice");
        Assert.Equal(MatchmakingStates.Cancelled, otherModeCancelled.State);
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
    public async Task CancellingAfterPairSeatsCommitReturnsMatchBeforeNotificationArrives(bool ranked)
    {
        var fixture = new SocialLobbyFixture();
        var waiting = fixture.Connect("alice");
        Assert.True((await waiting.Hub.Register("alice", SocialLobbyFixture.Key)).Authenticated);
        Assert.Equal(MatchmakingStates.Queued, (await (ranked
            ? waiting.Hub.EnqueueRankedMatchmaking("alice") : waiting.Hub.EnqueueMatchmaking("alice"))).State);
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
        var enqueue = ranked ? entrant.EnqueueRankedMatchmaking("bob") : entrant.EnqueueMatchmaking("bob");
        MatchmakingStatusDto cancelled;
        try
        {
            await pause.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var cancel = ranked ? waiting.Hub.CancelRankedMatchmaking("alice") : waiting.Hub.CancelMatchmaking("alice");
            cancelled = await cancel.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(MatchmakingStates.Matched, cancelled.State);
            Assert.Empty(waiting.Groups.Removed);
        }
        finally { pause.Continue.TrySetResult(); }

        var matched = await enqueue.WaitAsync(TimeSpan.FromSeconds(5));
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
    public async Task EarlierEnqueueReturnsMatchWithoutSendingSecondMatchedPush(bool ranked)
    {
        var pause = new PausedStoreOperation();
        var capacityChecks = 0;
        var fixture = new SocialLobbyFixture(canCreateSession: () =>
        {
            // Pause Alice after admission and before trying to pair. Bob can now finish the match.
            if (Interlocked.Increment(ref capacityChecks) == 2)
                pause.WaitAsync(default).AsTask().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            return true;
        });
        var (alice, aliceClients) = await fixture.Register("alice");
        var bob = fixture.Connect("bob", routeGroup: group =>
            group == GameHub.MatchmakingPlayerGroup("alice", ranked) ? aliceClients.CallerClient : null).Hub;
        Assert.True((await bob.Register("bob", SocialLobbyFixture.Key)).Authenticated);

        var first = Task.Run(() => ranked ? alice.EnqueueRankedMatchmaking("alice") : alice.EnqueueMatchmaking("alice"));
        MatchmakingStatusDto matched;
        try
        {
            await pause.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var second = ranked ? bob.EnqueueRankedMatchmaking("bob") : bob.EnqueueMatchmaking("bob");
            matched = await second.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(MatchmakingStates.Matched, matched.State);
        }
        finally { pause.Continue.TrySetResult(); }

        var receipt = await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(MatchmakingStates.Matched, receipt.State);
        Assert.Equal(matched.RoomId, receipt.RoomId);
        Assert.Equal(receipt, Assert.IsType<MatchmakingStatusDto>(
            Assert.Single(aliceClients.CallerClient.MatchmakingMessages).Payload));
    }

    [Fact]
    public async Task SocialLobbyReportsBothMatchedPlayersBeforeTheyJoin()
    {
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        await alice.EnqueueMatchmaking("alice");
        Assert.Equal(MatchmakingStates.Matched, (await bob.EnqueueMatchmaking("bob")).State);
        Assert.All((await bob.ListOnlinePlayers()).Players, entry => Assert.Equal("IN_MATCH", entry.Status));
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
        Assert.True((await bob.SubmitIntent(room, "bob", "deck", submit)).Accepted);
        Assert.True((await alice.Ready(room, "alice", "ready")).Accepted);
        Assert.True((await bob.Ready(room, "bob", "ready")).Accepted);
        Assert.True((await bob.SubmitIntent(room, "bob", "surrender", CityRaw(new SurrenderCommand()))).Accepted);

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

        var options = new InviteOptionsDto(OpeningRules.S5CityMode1, 3);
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
                using (await fixture.Lobby.EnterAsync(default))
                    await fixture.Lobby.ExpireInvitesAsync(fixture.Connect("timer").Clients);
                break;
            case "disconnect":
                var secondTab = fixture.Connect("bob-second").Hub;
                Assert.True((await secondTab.SignIn("bob", SocialLobbyFixture.Key)).Authenticated);
                await bob.OnDisconnectedAsync(null);
                Assert.Empty(fixture.Events.InviteResults);
                await secondTab.OnDisconnectedAsync(null);
                break;
            case "join": await bob.JoinRoom("RB-OTHER", "bob"); break;
            case "queue": await bob.EnqueueMatchmaking("bob"); break;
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
            TimeProvider.System, NullLogger<QuickMatchmakingService>.Instance, fixture.Lobby);
        await service.StartAsync(default);
        try
        {
            await pause.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var receipt = await alice.SendLobbyChat("during-matching", "still here").WaitAsync(TimeSpan.FromSeconds(5));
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

        public ValueTask<MatchmakingQueueResult> EnqueueAsync(string playerId, CancellationToken cancellationToken,
            Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null, Func<bool>? isCurrentConnection = null) =>
            throw new NotSupportedException();

        public ValueTask<MatchmakingQueueResult> CancelAsync(string playerId, CancellationToken cancellationToken,
            Func<MatchmakingQueueResult, IMatchSession?, ValueTask>? apply = null, Func<bool>? isCurrentConnection = null) =>
            throw new NotSupportedException();

        public void ForgetWaiting(string playerId) => throw new NotSupportedException();

        public ValueTask RemoveDisconnectedAsync(string playerId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class SocialLobbyFixture
    {
        public const string Key = "registered-test-key-1234";
        private readonly InMemoryPlayerIdentityStore identityStore = new();
        private readonly PlayerIdentityService identity;
        private readonly IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Riftbound:Admin:Handles:0"] = "admin" }).Build();
        private readonly PlayerConnections connections = new();
        private readonly InMemoryPublicMatchDirectory publicMatches = new();
        private readonly LobbyChat chat;
        private readonly InMemoryMatchmakingQueue quick;
        private readonly RankedMatchmakingQueue ranked;
        public RoomMessageClock Clock { get; } = new();
        public SocialLobby Lobby { get; }
        public InMemoryMatchSessionRegistry Sessions { get; }
        public InMemoryMatchResultStore Ladder { get; } = new();
        public RecordingGameClient Events { get; } = new();
        public List<string> InviteGroups { get; } = [];
        public List<IReadOnlyList<string>> ResultGroups { get; } = [];

        public SocialLobbyFixture(IMatchJournal? journal = null, Func<bool>? canCreateSession = null)
        {
            Sessions = new(new CoreRuleEngine(), journal ?? NoopMatchJournal.Instance);
            identity = new(identityStore);
            Lobby = new(Clock);
            chat = new(Clock);
            quick = new(Sessions, () => "RB-QUICK", connections, canCreateSession);
            ranked = new(Sessions, Ladder, Clock, connections, canCreateSession: canCreateSession);
        }

        public ValueTask<MatchmakingQueueResult?> MatchWaitingAsync(bool isRanked)
        {
            IMatchmakingQueue queue = isRanked ? ranked : quick;
            return queue.MatchWaitingAsync(default, (result, room) => Lobby.ApplyMatchmakingAsync(result, isRanked, room));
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
                playerIdentityStore: identityStore, playerConnections: connections,
                matchmakingQueue: quick, rankedQueue: ranked, publicMatches: publicMatches, matchResultStore: Ladder,
                socialLobby: Lobby, lobbyChat: chat, ladder: Ladder, clock: Clock)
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
    }
}
