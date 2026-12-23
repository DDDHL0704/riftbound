using System.Text.Json;
using Riftbound.Api;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RematchDealsFreshPrivatePoolsOnlyAfterAcceptance(bool mixed)
    {
        var settings = mixed
            ? new CreatePublicMatchOptionsDto(MatchFormats.Sealed, BestOf: 3, Packs: [new("OGN", 4), new("SFD", 3)], AllowSpectators: false)
            : new CreatePublicMatchOptionsDto(MatchFormats.Sealed, "OGN");
        var (fixture, alice, bob, source, journal) = await FinishForRematch(settings);
        var (other, otherClients) = await fixture.Register("other");
        Assert.Equal(ErrorCodes.PlayerNotInRoom, (await other.InviteRematch(source)).ErrorCode);
        Assert.Equal(ErrorCodes.PlayerNotInRoom, (await alice.InviteRematch("RB-OTHER")).ErrorCode);
        Assert.Equal(ErrorCodes.AccountRequired, (await fixture.Connect("guest").Hub.InviteRematch(source)).ErrorCode);

        var before = journal.Entries[^1].AuthoritativeState;
        var sent = await bob.InviteRematch(source);
        Assert.True(sent.Accepted);
        Assert.Null(sent.RoomId);
        Assert.Equal(fixture.Clock.GetUtcNow().AddSeconds(30), sent.ExpiresAtUtc);
        var invite = Assert.Single(fixture.Events.Invites);
        Assert.Equal("account:alice", Assert.Single(fixture.InviteGroups));
        Assert.Equal(InviteFor(settings) with { Packs = null }, invite.Options with { Packs = null });
        Assert.Equal(settings.Packs ?? [], invite.Options.Packs ?? []);
        var rematch = Assert.IsType<RematchDto>(invite.Rematch);
        Assert.Equal(source, rematch.RoomId);
        Assert.Equal(MatchFormats.Sealed, rematch.Format);
        Assert.Equal(settings.SetCode, rematch.SetCode);
        Assert.Equal(settings.Packs ?? [], rematch.Packs ?? []);
        var json = JsonSerializer.Serialize(invite, JsonSerializerOptions.Web);
        Assert.DoesNotContain("pool", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("seed", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("deck", json, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ErrorCodes.InvitePending, (await bob.InviteRematch(source)).ErrorCode);
        Assert.Equal(ErrorCodes.InviteNotFound, (await other.RespondInvite(invite.InviteId, true)).ErrorCode);
        Assert.All(journal.Entries, entry => Assert.Equal(source, entry.RoomId));

        var accepted = await alice.RespondInvite(invite.InviteId, true);
        Assert.Equal("ACCEPTED", accepted.Outcome);
        Assert.Equal(accepted, Assert.Single(fixture.Events.InviteResults));
        var id = Assert.IsType<string>(accepted.RoomId);
        Assert.NotEqual(source, id);
        Assert.Empty(await alice.ListPublicMatches());
        await other.JoinRoom(id, "other");
        Assert.Equal(ErrorCodes.PlayerNotInRoom, Assert.IsType<ErrorDto>(Assert.Single(otherClients.CallerClient.Errors).Payload).Code);
        await bob.JoinRoom(id, "bob");
        await alice.JoinRoom(id, "alice");
        Assert.True(fixture.Connections.IsInRoom("alice", id));
        Assert.True(fixture.Connections.IsInRoom("bob", id));
        var next = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(id, default));
        Assert.Equal(MatchModes.Sealed, next.Mode);
        Assert.Equal(settings.AllowSpectators, next.AllowSpectators);
        var state = journal.Entries[^1].AuthoritativeState;
        Assert.Null(state.SessionOptions!.SealedPoolOverridesByPlayer);
        Assert.Empty(state.PlayerDecklists);
        Assert.NotEqual(before.Seed, state.Seed);
        foreach (var player in new[] { "alice", "bob" })
        {
            var snapshot = next.SnapshotFor(player);
            Assert.Equal(settings.SetCode, snapshot.SetCode);
            Assert.Equal(settings.BestOf, snapshot.BestOf);
            Assert.Equal(settings.Packs ?? [], snapshot.SealedPacks ?? []);
            Assert.Equal(mixed ? 7 : 6, snapshot.SealedPool!.Packs.Count);
            Assert.Equal(1, snapshot.Series!.GameNumber);
            Assert.NotEqual(before.PlayerSealedPools![player].Seed, state.PlayerSealedPools![player].Seed);
        }
        var seats = journal.Entries.Where(entry => entry.RoomId == id).ToArray();
        var initial = MatchState.Create(id) with { Seed = seats[0].OpeningSeed, SessionOptions = state.SessionOptions };
        var replay = await MatchActionLogReplayer.VerifyFinalStateAsync(initial, seats.Select(ToRecoveredCommand).ToArray(),
            state, new CoreRuleEngine(), default, ToRecoveredEvents(seats));
        Assert.True(replay.IsMatch, string.Join(", ", replay.Errors));
    }

    [Fact]
    public async Task RematchIgnoresUnrelatedTabsAndNeverAutoAcceptsAnOrdinaryInvitation()
    {
        var (fixture, alice, bob, source, journal) = await FinishForRematch(new());
        var ordinary = await bob.InvitePlayer("alice", new(BestOf: 3));
        var sent = await alice.InviteRematch(source);
        Assert.True(sent.Accepted);
        Assert.Null(sent.RoomId);
        Assert.NotEqual(ordinary.InviteId, sent.InviteId);
        var tab = fixture.Connect("bob-lobby").Hub;
        Assert.True((await tab.SignIn("bob", SocialLobbyFixture.Key)).Authenticated);
        await tab.OnDisconnectedAsync(null);
        Assert.Empty(fixture.Events.InviteResults);
        await bob.LeaveRoom();
        Assert.Equal(new InviteResultDto(sent.InviteId!, "CANCELLED"), Assert.Single(fixture.Events.InviteResults));
        Assert.Equal("DECLINED", (await alice.RespondInvite(ordinary.InviteId!, false)).Outcome);
        Assert.All(journal.Entries, entry => Assert.Equal(source, entry.RoomId));
    }

    [Theory]
    [InlineData(OpeningRules.Standard)]
    [InlineData(OpeningRules.S5CityMode2)]
    public async Task RematchCrossedInvitationsReserveOneConstructedSeries(string rule)
    {
        var (fixture, alice, bob, source, journal) = await FinishForRematch(new(BestOf: 3, OpeningRule: rule, AllowSpectators: false));
        Task<InviteReceiptDto>[] clicks;
        using (await fixture.Lobby.EnterAsync(default))
            clicks = [alice.InviteRematch(source), bob.InviteRematch(source)];
        var receipts = await Task.WhenAll(clicks);
        var invite = Assert.Single(fixture.Events.Invites);
        Assert.Equal(MatchFormats.Constructed, invite.Rematch!.Format);
        Assert.Equal(rule, invite.Options.OpeningRule);
        Assert.False(invite.Options.AllowSpectators);
        Assert.Equal(3, invite.Options.BestOf);
        Assert.All(receipts, receipt =>
        {
            Assert.True(receipt.Accepted);
            Assert.Equal(invite.InviteId, receipt.InviteId);
        });
        var id = Assert.Single(receipts, receipt => receipt.RoomId is not null).RoomId!;
        Assert.Equal(new InviteResultDto(invite.InviteId, "ACCEPTED", id), Assert.Single(fixture.Events.InviteResults));
        Assert.Equal(ErrorCodes.InviteNotFound, (await bob.RespondInvite(invite.InviteId, true)).ErrorCode);
        Assert.Equal(ErrorCodes.PlayerBusy, (await alice.InviteRematch(source)).ErrorCode);
        var seats = journal.Entries.Where(entry => entry.RoomId != source).ToArray();
        Assert.Equal(2, seats.Length);
        Assert.All(seats, entry => Assert.Equal(id, entry.RoomId));
        var next = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(id, default));
        Assert.Equal(MatchModes.Friend, next.Mode);
        Assert.Equal(rule, next.OpeningRule);
        Assert.False(next.AllowSpectators);
        Assert.Equal(3, next.SnapshotFor("bob").Series!.BestOf);
        Assert.Empty(seats[^1].AuthoritativeState.PlayerDecklists);
    }

    [Theory]
    [InlineData("sender-leaves", "CANCELLED")]
    [InlineData("recipient-leaves", "CANCELLED")]
    [InlineData("disconnect", "OFFLINE")]
    [InlineData("lobby-tab", "CANCELLED")]
    [InlineData("timeout", "EXPIRED")]
    [InlineData("decline", "DECLINED")]
    [InlineData("cancel", "CANCELLED")]
    public async Task RematchEndsWithoutCreatingSeats(string action, string outcome)
    {
        var (fixture, alice, bob, source, journal) = await FinishForRematch(new());
        var id = (await alice.InviteRematch(source)).InviteId!;
        switch (action)
        {
            case "sender-leaves":
                await alice.LeaveRoom();
                Assert.Equal(ErrorCodes.RematchUnavailable, (await bob.InviteRematch(source)).ErrorCode);
                break;
            case "recipient-leaves": await bob.LeaveRoom(); break;
            case "disconnect":
                await alice.OnDisconnectedAsync(null);
                Assert.Equal(ErrorCodes.PlayerOffline, (await bob.InviteRematch(source)).ErrorCode);
                break;
            case "lobby-tab":
                var second = fixture.Connect("alice-lobby").Hub;
                Assert.True((await second.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
                await alice.OnDisconnectedAsync(null);
                break;
            case "timeout": fixture.Clock.Advance(TimeSpan.FromSeconds(30)); break;
            case "decline": await bob.RespondInvite(id, false); break;
            case "cancel": await alice.CancelInvite(id); break;
        }
        Assert.Equal(ErrorCodes.InviteNotFound, (await bob.RespondInvite(id, true)).ErrorCode);
        Assert.Equal(new InviteResultDto(id, outcome), Assert.Single(fixture.Events.InviteResults));
        Assert.All(journal.Entries, entry => Assert.Equal(source, entry.RoomId));
    }

    private static async Task<(SocialLobbyFixture Fixture, GameHub Alice, GameHub Bob, string Id, TournamentRoomJournal Journal)>
        FinishForRematch(CreatePublicMatchOptionsDto settings)
    {
        var journal = new TournamentRoomJournal();
        var fixture = new SocialLobbyFixture(journal);
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var created = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatchWithOptions("alice", settings));
        var id = created.Match.RoomId;
        Assert.Equal(settings.AllowSpectators, created.Match.AllowSpectators);
        Assert.Equal(settings.AllowSpectators, (await bob.PreviewRoom(id))!.AllowSpectators);
        if (settings.ReadPassword() is { } password)
            await bob.JoinRoomWithOptions(id, "bob", new() { Password = password });
        else
            await bob.JoinRoom(id, "bob");
        var room = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(id, default));
        var isSealed = settings.Format == MatchFormats.Sealed;
        var series = settings.BestOf == 3;
        if (settings.TwoPlayerDraft)
            for (var number = 1; number <= 104; number++)
                await PickFromHub(room, alice, bob, number);
        for (var game = 1; game <= (series ? 2 : 1); game++)
        {
            Assert.Equal(ErrorCodes.RematchUnavailable, (await alice.InviteRematch(id)).ErrorCode);
            if (room.SnapshotFor("alice").Series?.PlayOrderChooserPlayerId is { } chooser)
                await Act(chooser, new ChoosePlayOrderCommand(true));
            foreach (var player in new[] { "alice", "bob" })
            {
                var deck = isSealed
                    ? await SealedSubmittedOpeningTests.Deck(journal.Entries[^1].AuthoritativeState.PlayerSealedPools![player],
                        false, false, series ? 1 : 3)
                    : (await CityDeck()).Deck;
                if (isSealed || game == 1)
                    await Act(player, new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
                        deck.MainDeck, deck.RuneDeck, deck.Battlefields));
                if (!isSealed && series) await Act(player, new ChooseSeriesBattlefieldCommand(deck.Battlefields[game - 1]));
            }
            await Act("alice", new ReadyCommand());
            await Act("bob", new ReadyCommand());
            if (settings.TwoPlayerDraft)
            {
                var listed = Assert.IsType<LobbyMatchDto>(room.LobbyMatch());
                Assert.Equal(MatchModes.Sealed, listed.Mode);
                Assert.True(listed.TwoPlayerDraft);
                Assert.Equal(settings.AllowSpectators, listed.AllowSpectators);
                Assert.Equal(8, listed.DraftPackCount);
                Assert.Equal(room.SnapshotFor("alice").DraftSets, listed.DraftSets);
            }
            await Act("bob", new SurrenderCommand());
        }
        Assert.Equal(MatchStatuses.Finished, room.Status);
        Assert.All(journal.Entries, entry => Assert.Equal(settings.AllowSpectators,
            entry.AuthoritativeState.SessionOptions!.EffectiveAllowSpectators));
        return (fixture, alice, bob, id, journal);

        async Task Act(string player, GameCommand command)
        {
            var result = await (player == "alice" ? alice : bob).SubmitIntent(id, player, "act-" + journal.Entries.Count, CityRaw(command));
            Assert.True(result.Accepted, result.Message);
        }
    }
}
