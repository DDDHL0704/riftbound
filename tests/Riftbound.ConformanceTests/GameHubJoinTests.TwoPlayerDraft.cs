using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Protocol;
using Microsoft.Extensions.Configuration;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    private static CreatePublicMatchOptionsDto DraftSettings(bool mixed) => mixed
        ? new(MatchFormats.Sealed, BestOf: 3, TwoPlayerDraft: true, DraftSets: ["SFD", "OGN", "SFD", "RAD"])
        : new(MatchFormats.Sealed, "OGN", 3, TwoPlayerDraft: true);

    [Theory]
    [InlineData(false, 8)]
    [InlineData(true, 8)]
    public async Task TwoPlayerDraftListsOnlyTheConfigurationAndSeatsOneChallenger(bool mixed, int count)
    {
        var journal = new TournamentRoomJournal();
        var fixture = new SocialLobbyFixture(journal);
        var (alice, host) = await fixture.Register("alice");
        var (bob, b) = await fixture.Register("bob");
        var (carol, c) = await fixture.Register("carol");
        var settings = DraftSettings(mixed);
        var created = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatchWithOptions("alice", settings));
        var id = created.Match.RoomId;
        var matches = await bob.ListPublicMatches();
        var listed = Assert.Single(matches);
        Assert.Equal(created.Match, listed);
        Assert.Equal(MatchFormats.Sealed, listed.Format);
        Assert.Equal(MatchModes.Sealed, listed.Mode);
        Assert.Equal(3, listed.BestOf);
        Assert.Equal(settings.SetCode, listed.SetCode);
        var sets = settings.DraftSets ?? ["OGN", "OGN", "OGN", "OGN"];
        Assert.Equal(sets, listed.DraftSets);
        Assert.Equal(settings.Packs ?? [], listed.SealedPacks ?? []);
        var waiting = Assert.IsType<SnapshotDto>(Assert.Single(host.CallerClient.Snapshots).Payload);
        Assert.True(waiting.TwoPlayerDraft);
        Assert.Equal(sets, waiting.DraftSets);
        Assert.Null(waiting.Draft);
        Assert.Null(waiting.SealedPool);
        var preview = Assert.IsType<RoomPreviewDto>(await bob.PreviewRoom(id));
        Assert.Equal(MatchFormats.Sealed, preview.RoomType);
        Assert.Equal(1, preview.OpenSeats);
        Assert.Equal(preview.Players, (await carol.PreviewRoom(id))!.Players);
        Assert.Single(journal.Entries);
        Assert.Equal("WAITING", fixture.Lobby.Status("alice"));

        var (json, binary) = GameHubMessagePackTests.Protocols();
        foreach (var protocol in new[] { json, binary })
        {
            var request = GameHubMessagePackTests.ReadInvocation(protocol,
                new InvocationMessage("CreatePublicMatchWithOptions", ["alice", settings]),
                typeof(string), typeof(CreatePublicMatchOptionsDto));
            var decoded = Assert.IsType<CreatePublicMatchOptionsDto>(request.Arguments[1]);
            Assert.True(decoded.TwoPlayerDraft);
            Assert.Equal(settings.DraftSets, decoded.DraftSets);
            Assert.Equal(settings.Packs ?? [], decoded.Packs ?? []);
            var rows = GameHubMessagePackTests.ReadCompletion(protocol, matches);
            foreach (var row in new[] { rows[0], GameHubMessagePackTests.ReadCompletion(protocol, preview),
                GameHubMessagePackTests.ReadCompletion(protocol, created).GetProperty("match") })
            {
                Assert.True(row.GetProperty("twoPlayerDraft").GetBoolean());
                Assert.Equal(sets, row.GetProperty("draftSets").EnumerateArray().Select(set => set.GetString()));
                Assert.Equal(count, row.GetProperty("draftPackCount").GetInt32());
                foreach (var key in new[] { "seed", "cards", "draft", "firstPickSeat", "sealedPool", "reconnectToken" })
                    Assert.False(row.TryGetProperty(key, out _));
            }
        }

        await Task.WhenAll(bob.JoinRoom(id, "bob"), carol.JoinRoom(id, "carol"));
        Assert.Equal(ErrorCodes.RoomFull, Assert.IsType<ErrorDto>(
            Assert.Single(b.CallerClient.Errors.Concat(c.CallerClient.Errors)).Payload).Code);
        var joined = Assert.IsType<SnapshotDto>(Assert.Single(b.CallerClient.Snapshots.Concat(c.CallerClient.Snapshots)).Payload);
        var owner = Assert.IsType<SnapshotDto>(Assert.Single(fixture.Events.Snapshots).Payload);
        Assert.Equal(1, owner.Draft!.PickNumber);
        Assert.NotEqual(MatchStateHasher.HashValue(owner.Draft), MatchStateHasher.HashValue(joined.Draft));
        var prompts = fixture.Events.Prompts.Concat(b.CallerClient.Prompts).Concat(c.CallerClient.Prompts)
            .Select(message => Assert.IsType<ActionPromptDto>(message.Payload)).ToArray();
        Assert.Equal(2, prompts.Length);
        Assert.All(prompts, prompt =>
        {
            Assert.True(prompt.Actionable);
            Assert.Equal(CommandTypes.DraftPick, Assert.Single(prompt.Actions));
        });
        foreach (var protocol in new[] { json, binary })
        {
            var own = GameHubMessagePackTests.ReadCompletion(protocol, owner);
            Assert.Equal(sets, own.GetProperty("draftSets").EnumerateArray().Select(set => set.GetString()));
            var draft = own.GetProperty("draft");
            Assert.Equal(13, draft.GetProperty("cards").GetArrayLength());
            Assert.Empty(draft.GetProperty("picked").EnumerateArray());
            Assert.False(draft.TryGetProperty("picks", out _));
            Assert.False(draft.TryGetProperty("handStartTick", out _));
        }
        Assert.Equal("IN_MATCH", fixture.Lobby.Status("alice"));
        Assert.Empty(await alice.ListPublicMatches());
        Assert.Empty(fixture.Sessions.LiveMatches());
        var seated = Assert.IsType<RoomPreviewDto>(await alice.PreviewRoom(id));
        Assert.Equal((0, false, "preparing", count), (seated.OpenSeats, seated.CanJoin, seated.Phase, seated.DraftPackCount));
        var listedAfterJoin = Assert.Single((await alice.ListPublicMatchesWithOptions(new()))!.Matches);
        Assert.Equal(seated.Players, listedAfterJoin.Players);
        Assert.Null(listedAfterJoin.Turn);
        Assert.Equal(2, journal.Entries.Count);
    }

    [Fact]
    public async Task TwoPlayerDraftRejectsConflictingOptionsBeforeLeavingTheCurrentRoom()
    {
        var journal = new TournamentRoomJournal();
        var fixture = new SocialLobbyFixture(journal);
        var (alice, clients) = await fixture.Register("alice");
        var id = (await alice.CreatePublicMatch("alice"))!.Match.RoomId;
        var draft = DraftSettings(false);
        foreach (var invalid in new[]
        {
            new CreatePublicMatchOptionsDto(BestOf: 3, TwoPlayerDraft: true),
            draft with { BestOf = 1 }, draft with { Practice = true }, draft with { SetCode = null },
            draft with { OpeningRule = OpeningRules.S5CityMode2 }, draft with { ReuseSealedPoolsFromRoomId = id },
            draft with { Packs = [new("OGN", 8)] }, draft with { SetCode = null, Packs = [new("OGN", 5)] },
            draft with { SetCode = null, Packs = [new("OGN", 8)] },
            draft with { DraftSets = ["OGN", "OGN", "OGN", "OGN"] },
            DraftSettings(true) with { TwoPlayerDraft = false },
            DraftSettings(true) with { DraftSets = ["OGN", "SFD", "RAD"] },
            DraftSettings(true) with { DraftSets = ["OGN", "SFD", "RAD", "LGC"] }
        })
        {
            var errors = clients.CallerClient.Errors.Count;
            Assert.Null(await alice.CreatePublicMatchWithOptions("alice", invalid));
            Assert.Equal(errors + 1, clients.CallerClient.Errors.Count);
            Assert.Equal(ErrorCodes.InvalidPayload, Assert.IsType<ErrorDto>(clients.CallerClient.Errors[^1].Payload).Code);
        }
        Assert.Equal(id, Assert.Single(await alice.ListPublicMatches()).RoomId);
        Assert.True(fixture.Connections.IsInRoom("alice", id));
        Assert.Single(journal.Entries);
    }

    [Fact]
    public async Task TwoPlayerDraftAtCapacityDoesNotDiscardTheHostsWaitingRoom()
    {
        var setup = new CleanupFixture();
        var directory = new InMemoryPublicMatchDirectory(() => DateTimeOffset.UtcNow, setup.Connections);
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Riftbound:Rooms:MaxActive"] = "1" }).Build();
        var clients = new RecordingHubClients();
        var hub = CreateHub(clients, new RecordingGroupManager(), "draft-host", setup.Registry,
            configuration: config, playerIdentity: setup.Identity, playerConnections: setup.Connections, publicMatches: directory);
        Assert.True((await hub.Authenticate("alice", CleanupFixture.AliceKey)).Authenticated);
        var oldRoom = (await hub.CreatePublicMatch("alice"))!.Match.RoomId;
        Assert.Null(await hub.CreatePublicMatchWithOptions("alice", DraftSettings(false)));
        Assert.Equal(ErrorCodes.ServerBusy, Assert.IsType<ErrorDto>(Assert.Single(clients.CallerClient.Errors).Payload).Code);
        Assert.True(setup.Connections.IsInRoom("alice", oldRoom));
        Assert.Equal(oldRoom, Assert.Single(await hub.ListPublicMatches()).RoomId);
        Assert.NotNull(await setup.Registry.FindAsync(oldRoom, default));
        Assert.Equal(1, setup.Registry.ActiveCount);
    }

    [Fact]
    public async Task TwoPlayerDraftKeepsTheOriginalRulesWhenReopeningAnExistingRoom()
    {
        var sessions = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var draft = MatchSessionOptions.ForSealed(null, null, 3, true, ["OGN", "SFD", "OGN", "SFD"]);
        var (room, _) = await sessions.CreatePlayerRoomAsync("DRAFT", "alice", draft, default);
        var same = MatchSessionOptions.ForSealed(null, null, 3, true, [" ogn ", "sfd", "OGN", "SFD"]);
        Assert.Same(room, await sessions.GetOrCreateAsync("DRAFT", same, default));
        foreach (var change in new[] { MatchSessionOptions.ForSealed("OGN", 3),
            MatchSessionOptions.ForSealed(null, null, 3, true, ["SFD", "OGN", "OGN", "SFD"]) })
        {
            var error = await Assert.ThrowsAsync<MatchSessionException>(() =>
                sessions.GetOrCreateAsync("DRAFT", change, default).AsTask());
            Assert.Equal(ErrorCodes.InvalidPayload, error.Code);
        }
        Assert.Equal(1, room.EventSequence);
        Assert.True(room.SnapshotFor("alice").TwoPlayerDraft);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RecoveredSeatAllowsAuthenticatedJoinWithoutTokenAndKeepsOtherPlayersReconnect(
        bool preload, bool withOptions)
    {
        var fixture = new SocialLobbyFixture(recoveryEnabled: true);
        var (alice, _) = await fixture.Register("alice");
        var (bob, bobClients) = await fixture.Register("bob");
        var created = (await alice.CreatePublicMatchWithOptions("alice", DraftSettings(true)))!;
        var id = created.Match.RoomId;
        await bob.JoinRoom(id, "bob");
        var otherSeat = Assert.IsType<PlayerSessionDto>(Assert.Single(bobClients.CallerClient.JoinedMessages).Payload);
        var room = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(id, default));
        await PickFromHub(room, alice, bob, 1);
        var waiting = room.SnapshotFor("alice");
        Assert.True(waiting.Draft is { PickNumber: 1, Confirmed: true, OpponentConfirmed: false,
            Picked.Count: 1, Cards.Count: 12 });
        var waitPrompt = room.PromptFor("alice");
        Assert.False(waitPrompt.Actionable);
        Assert.Equal(["WAIT"], waitPrompt.Actions);
        Assert.Equal([CommandTypes.DraftPick], room.PromptFor("bob").Actions);
        var snapshot = MatchStateHasher.HashValue(waiting);
        var prompt = MatchStateHasher.HashValue(waitPrompt);
        await alice.OnDisconnectedAsync(null);
        await bob.OnDisconnectedAsync(null);
        await fixture.RestartFromRecovery(id);

        // The unfinished list restores a directly recoverable room before the player clicks Join.
        var preloaded = preload ? await fixture.Sessions.RequirePlayerRoomAsync(id, "alice", default) : null;
        var unverified = await Assert.ThrowsAsync<MatchSessionException>(() =>
            fixture.Sessions.JoinPlayerRoomAsync(id, "alice", default).AsTask());
        Assert.Equal(ErrorCodes.InvalidReconnectToken, unverified.Code);

        var other = fixture.Connect("other");
        Assert.True((await other.Hub.SignIn("bob", SocialLobbyFixture.Key)).Authenticated);
        await other.Hub.JoinRoom(id, "alice");
        Assert.Equal(ErrorCodes.IdentityMismatch,
            Assert.IsType<ErrorDto>(Assert.Single(other.Clients.CallerClient.Errors).Payload).Code);
        Assert.Empty(other.Clients.CallerClient.JoinedMessages);
        Assert.Empty(other.Clients.CallerClient.Snapshots);
        Assert.Empty(other.Clients.CallerClient.Prompts);
        Assert.Same(preloaded, await fixture.Sessions.FindAsync(id, default));

        var back = fixture.Connect("back");
        Assert.True((await back.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        if (withOptions)
            await back.Hub.JoinRoomWithOptions(id, "alice", new());
        else
            await back.Hub.JoinRoom(id, "alice");
        var caller = back.Clients.CallerClient;
        Assert.Empty(caller.Errors);
        var seat = Assert.IsType<PlayerSessionDto>(Assert.Single(caller.JoinedMessages).Payload);
        Assert.Equal(created.PlayerSession.Seat, seat.Seat);
        Assert.NotEqual(created.PlayerSession.ReconnectToken, seat.ReconnectToken);
        Assert.Equal(snapshot, MatchStateHasher.HashValue(Assert.Single(caller.Snapshots).Payload));
        Assert.Equal(prompt, MatchStateHasher.HashValue(Assert.Single(caller.Prompts).Payload));

        await other.Hub.Reconnect(id, "bob", otherSeat.ReconnectToken);
        Assert.Equal(MessageType.RECONNECT, Assert.Single(other.Clients.CallerClient.JoinedMessages).Type);
        await back.Hub.OnDisconnectedAsync(null);
        await other.Hub.OnDisconnectedAsync(null);
        await fixture.RestartFromRecovery(id);

        var again = fixture.Connect("again");
        Assert.True((await again.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        await again.Hub.Reconnect(id, "alice", created.PlayerSession.ReconnectToken);
        Assert.Equal(ErrorCodes.InvalidReconnectToken,
            Assert.IsType<ErrorDto>(Assert.Single(again.Clients.CallerClient.Errors).Payload).Code);
        Assert.Empty(again.Clients.CallerClient.JoinedMessages);
        await again.Hub.Reconnect(id, "alice", seat.ReconnectToken);
        Assert.Equal(MessageType.RECONNECT, Assert.Single(again.Clients.CallerClient.JoinedMessages).Type);
    }

    [Fact]
    public async Task TwoPlayerDraftColdPreviewAndReconnectPreserveThePrivateHand()
    {
        var fixture = new SocialLobbyFixture(recoveryEnabled: true);
        var (alice, _) = await fixture.Register("alice");
        var created = (await alice.CreatePublicMatchWithOptions("alice", DraftSettings(true)))!;
        var id = created.Match.RoomId;
        var preview = await alice.PreviewRoom(id);
        Assert.Equal(8, preview!.DraftPackCount);
        Assert.Equal(DraftSettings(true).DraftSets, preview.DraftSets);
        await alice.OnDisconnectedAsync(null);
        await fixture.RestartFromRecovery(id);
        var (bob, _) = await fixture.Register("bob");
        var cold = Assert.IsType<RoomPreviewDto>(await bob.PreviewRoom(id));
        Assert.Equal(preview.DraftPackCount, cold.DraftPackCount);
        Assert.Equal(preview.DraftSets, cold.DraftSets);
        Assert.Equal(preview.Players, cold.Players);
        Assert.True(cold.CanJoin);
        Assert.Null(await fixture.Sessions.FindAsync(id, default));
        await bob.JoinRoom(id, "bob");
        var room = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(id, default));
        var back = fixture.Connect("alice-back");
        Assert.True((await back.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        await back.Hub.Reconnect(id, "alice", created.PlayerSession.ReconnectToken);
        Assert.Equal(1, Assert.IsType<SnapshotDto>(Assert.Single(back.Clients.CallerClient.Snapshots).Payload).Draft!.PickNumber);
        await PickFromHub(room, back.Hub, bob, 1);
        var before = room.SnapshotFor("alice").Draft;
        await back.Hub.OnDisconnectedAsync(null);
        var again = fixture.Connect("alice-again");
        Assert.True((await again.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        await again.Hub.JoinRoom(id, "alice");
        var current = Assert.IsType<SnapshotDto>(Assert.Single(again.Clients.CallerClient.Snapshots).Payload);
        Assert.Equal(1, current.Draft!.PickNumber);
        Assert.True(current.Draft.Confirmed);
        Assert.Equal(MatchStateHasher.HashValue(before), MatchStateHasher.HashValue(current.Draft));
        Assert.Equal(3, room.EventSequence);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoPlayerDraftRematchRestartsOnceWithTheSameRulesAndFreshCards(bool mixed)
    {
        var settings = DraftSettings(mixed) with { AllowSpectators = false };
        var (fixture, alice, bob, source, journal) = await FinishForRematch(settings);
        var before = journal.Entries[^1].AuthoritativeState;
        var original = journal.Entries[0].AuthoritativeState.Draft!;
        Task<InviteReceiptDto>[] clicks;
        using (await fixture.Lobby.EnterAsync(default))
            clicks = [alice.InviteRematch(source), bob.InviteRematch(source)];
        var receipts = await Task.WhenAll(clicks);
        var invite = Assert.Single(fixture.Events.Invites);
        Assert.Equal(3, invite.Options.BestOf);
        Assert.True(invite.Rematch!.TwoPlayerDraft);
        Assert.False(invite.Options.AllowSpectators);
        var (json, binary) = GameHubMessagePackTests.Protocols();
        foreach (var protocol in new[] { json, binary })
        {
            var wire = GameHubMessagePackTests.ReadInvocation(protocol, new InvocationMessage("Invite", [invite]), typeof(JsonElement));
            var rematch = Assert.IsType<JsonElement>(Assert.Single(wire.Arguments)).GetProperty("rematch");
            Assert.True(rematch.GetProperty("twoPlayerDraft").GetBoolean());
            Assert.Equal(8, rematch.GetProperty("draftPackCount").GetInt32());
            Assert.Equal(before.SessionOptions!.DraftSets, rematch.GetProperty("draftSets").EnumerateArray().Select(v => v.GetString()));
            var fields = new List<string> { "format", "draftSets", "draftPackCount", "roomId", "twoPlayerDraft" };
            if (!mixed) fields.Add("setCode");
            Assert.Equal(fields.Order(),
                rematch.EnumerateObject().Select(field => field.Name).Order());
        }
        Assert.Equal(settings.SetCode, invite.Rematch.SetCode);
        Assert.Equal(settings.Packs ?? [], invite.Rematch.Packs ?? []);
        Assert.All(receipts, receipt => Assert.True(receipt.Accepted, receipt.ErrorMessage));
        var id = Assert.Single(receipts, receipt => receipt.RoomId is not null).RoomId!;
        Assert.Equal(new InviteResultDto(invite.InviteId, "ACCEPTED", id), Assert.Single(fixture.Events.InviteResults));
        var row = Assert.Single((await alice.ListPublicMatchesWithOptions(new(TwoPlayerDraft: true)))!.Matches);
        Assert.Equal(id, row.RoomId);
        Assert.Equal("preparing", row.Phase);
        Assert.False(row.HasPassword);
        Assert.False(row.AllowSpectators);
        Assert.False(row.CanJoin);
        var seats = journal.Entries.Where(entry => entry.RoomId != source).ToArray();
        Assert.Equal(2, seats.Length);
        Assert.All(seats, entry => Assert.Equal(id, entry.RoomId));
        var next = seats[^1].AuthoritativeState;
        Assert.NotEqual(before.Seed, next.Seed);
        Assert.False(next.SessionOptions!.AllowSpectators);
        Assert.False(original.Cards.SequenceEqual(next.Draft!.Cards));
        Assert.All(next.Draft.Picks, picks => Assert.Empty(picks));
        Assert.Equal(before.SessionOptions!.DraftSets, next.SessionOptions.DraftSets);
        Assert.Null(next.PlayerSealedPools);
        Assert.Empty(next.PlayerDecklists);
        Assert.Empty(await alice.ListPublicMatches());
        await alice.JoinRoom(id, "alice");
        await bob.JoinRoom(id, "bob");
        var room = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(id, default));
        Assert.Equal(MatchModes.Sealed, room.Mode);
        Assert.Equal(1, room.SnapshotFor("alice").Draft!.PickNumber);
        Assert.Equal(settings.Packs ?? [], room.SnapshotFor("bob").SealedPacks ?? []);
        await PickFromHub(room, alice, bob, 1);
    }

    private static async Task PickFromHub(MatchSession room, GameHub first, GameHub second, int number)
    {
        var draft = room.SnapshotFor("alice").Draft!;
        Assert.Equal((number + 1) / 2, draft.PickNumber);
        var actor = room.PromptFor("alice").Actionable ? "alice" : "bob";
        var prompt = room.PromptFor(actor);
        var raw = JsonSerializer.SerializeToElement(new { cmdType = CommandTypes.DraftPick, pickNumber = draft.PickNumber,
            copyId = Assert.Single(prompt.Candidates!).Sources![0].Id, promptId = prompt.PromptId, snapshotTick = prompt.SnapshotTick });
        var result = await (actor == "alice" ? first : second).SubmitIntent(room.RoomId, actor, $"pick-{number}", raw);
        Assert.True(result.Accepted, result.Message);
    }
}
