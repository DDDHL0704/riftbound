using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Theory]
    [InlineData("set")]
    [InlineData("mixed")]
    [InlineData("draft")]
    [InlineData("draft-sets")]
    public async Task AnInvitationOpensTheRoomThatTheSameSettingsCreate(string kind)
    {
        CreatePublicMatchOptionsDto settings = kind switch
        {
            "set" => new(MatchFormats.Sealed, "ven"),
            "mixed" => new(MatchFormats.Sealed, BestOf: 3, Packs: [new("OGN", 4), new("SFD", 3)], AllowSpectators: false),
            "draft" => new(MatchFormats.Sealed, "OGN", BestOf: 3, TwoPlayerDraft: true),
            _ => new(MatchFormats.Sealed, BestOf: 3, TwoPlayerDraft: true, DraftSets: ["OGN", "SFD", "OGN", "UNL"])
        };
        var (fixture, alice, bob, journal) = await TwoInTheLobby();
        var created = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatchWithOptions("alice", settings));
        var expected = journal.Entries[^1].AuthoritativeState.SessionOptions!;
        await alice.LeaveRoom();
        Assert.Null(await fixture.Sessions.FindAsync(created.Match.RoomId, default));

        var sent = await alice.InvitePlayer("bob", InviteFor(settings));
        Assert.True(sent.Accepted, sent.ErrorMessage);
        var invite = Assert.Single(fixture.Events.Invites);
        Assert.Null(invite.Rematch);
        Assert.Equal((MatchFormats.Sealed, settings.SetCode?.ToUpperInvariant(), settings.BestOf, settings.AllowSpectators,
            settings.TwoPlayerDraft), (invite.Options.Format, invite.Options.SetCode, invite.Options.BestOf,
            invite.Options.AllowSpectators, invite.Options.TwoPlayerDraft));
        Assert.Equal(settings.Packs ?? [], invite.Options.Packs ?? []);
        Assert.Equal(settings.DraftSets ?? [], invite.Options.DraftSets ?? []);

        var id = Assert.IsType<string>((await bob.RespondInvite(invite.InviteId, true)).RoomId);
        var room = journal.Entries[^1].AuthoritativeState;
        Assert.Equal(id, room.RoomId);
        Assert.Equal(expected with { PrivatePlayerIds = ["alice", "bob"] }, room.SessionOptions);
        await alice.JoinRoom(id, "alice");
        await bob.JoinRoom(id, "bob");
        var session = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(id, default));
        foreach (var player in new[] { "alice", "bob" })
        {
            Assert.True(fixture.Connections.IsInRoom(player, id));
            var view = session.SnapshotFor(player);
            Assert.Equal(settings.TwoPlayerDraft, view.Draft is not null);
            Assert.Equal(!settings.TwoPlayerDraft, view.SealedPool is not null);
        }
    }

    [Fact]
    public async Task AnInvitationRefusesWhatANewRoomRefusesBeforeAnyoneIsAsked()
    {
        var (fixture, alice, _, journal) = await TwoInTheLobby();
        CreatePublicMatchOptionsDto[] refused =
        [
            new(MatchFormats.Sealed),
            new(MatchFormats.Sealed, "LGC"),
            new(MatchFormats.Sealed, "OGN", BestOf: 2),
            new(MatchFormats.Sealed, Packs: [new("OGN", 5)]),
            new(MatchFormats.Sealed, Packs: [new("OGN", 6), new("LGC", 1)]),
            new(MatchFormats.Sealed, "OGN", Packs: [new("OGN", 6)]),
            new(MatchFormats.Sealed, "OGN", OpeningRule: OpeningRules.S5CityMode1),
            new(MatchFormats.Sealed, "OGN", DraftSets: ["OGN", "OGN", "OGN", "OGN"]),
            new(MatchFormats.Sealed, BestOf: 3, TwoPlayerDraft: true, DraftSets: ["OGN", "SFD", "LGC", "UNL"]),
            new(MatchFormats.Sealed, BestOf: 3, TwoPlayerDraft: true, DraftSets: ["OGN", "SFD"]),
            new(MatchFormats.Constructed, "OGN"),
            new(MatchFormats.Constructed, TwoPlayerDraft: true),
            new(MatchFormats.Constructed, BestOf: 2),
            new("cube"),
            new(OpeningRule: "unknown")
        ];
        foreach (var settings in refused)
        {
            var reason = Assert.Throws<ArgumentException>(() => PublicMatchCreation.Normalize(settings)).Message;
            Assert.Equal(new InviteReceiptDto(false, null, null, ErrorCodes.InvalidPayload, reason),
                await alice.InvitePlayer("bob", InviteFor(settings)));
        }
        Assert.Empty(fixture.Events.Invites);
        Assert.Empty(journal.Entries);
        // No refused invitation holds the sender back.
        Assert.True((await alice.InvitePlayer("bob", new())).Accepted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheSettingsInMyHistoryInviteToTheSameTable(bool sealedPool)
    {
        var settings = sealedPool
            ? new CreatePublicMatchOptionsDto(MatchFormats.Sealed, BestOf: 3, Packs: [new("OGN", 4), new("SFD", 3)], AllowSpectators: false)
            : new CreatePublicMatchOptionsDto(BestOf: 3, OpeningRule: OpeningRules.S5CityMode2);
        var (fixture, alice, bob, source, journal) = await FinishForRematch(settings);
        var played = journal.Entries[^1].AuthoritativeState.SessionOptions!;
        await alice.LeaveRoom();
        await bob.LeaveRoom();

        var last = Assert.Single((await fixture.Ladder.ReadHistoryAsync(new("alice", 1, null, null, null, true), default)).Items).Result;
        Assert.Equal(source, last.RoomId);
        var opponent = Assert.Single(last.Players, player => player.PlayerId != "alice").PlayerId;
        Assert.Equal("LOBBY", Assert.Single((await alice.ListOnlinePlayers()).Players, player => player.Handle == opponent).Status);

        // The page sends back exactly what it received.
        var again = JsonSerializer.Deserialize<InviteOptionsDto>(
            JsonSerializer.Serialize(last.Settings, JsonSerializerOptions.Web), JsonSerializerOptions.Web)!;
        var sent = await alice.InvitePlayer(opponent, again);
        Assert.True(sent.Accepted, sent.ErrorMessage);
        var id = Assert.IsType<string>((await bob.RespondInvite(sent.InviteId!, true)).RoomId);
        var room = journal.Entries[^1].AuthoritativeState;
        Assert.Equal(id, room.RoomId);
        Assert.Equal(played with { PrivatePlayerIds = ["alice", "bob"], Mode = room.SessionOptions!.Mode }, room.SessionOptions);
        Assert.Equal(sealedPool ? MatchModes.Sealed : MatchModes.Friend, (await fixture.Sessions.FindAsync(id, default))!.Mode);
    }

    private static InviteOptionsDto InviteFor(CreatePublicMatchOptionsDto room) => new(room.OpeningRule, room.BestOf,
        room.AllowSpectators, room.Format, room.SetCode, room.Packs, room.TwoPlayerDraft, room.DraftSets);

    private static async Task<(SocialLobbyFixture Fixture, Riftbound.Api.Hubs.GameHub Alice, Riftbound.Api.Hubs.GameHub Bob,
        TournamentRoomJournal Journal)> TwoInTheLobby()
    {
        var journal = new TournamentRoomJournal();
        var fixture = new SocialLobbyFixture(journal);
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        return (fixture, alice, bob, journal);
    }
}
