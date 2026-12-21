using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Protocol;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    private static string NewRoomPassword() => Guid.NewGuid().ToString("N");

    [Fact]
    public void RoomPasswordInputsAreWriteOnlyInBothProtocolsAndExcludedFromNormalizedSettings()
    {
        var (json, binary) = GameHubMessagePackTests.Protocols();
        var password = NewRoomPassword();
        foreach (var protocol in new[] { json, binary })
        {
            var create = GameHubMessagePackTests.ReadInvocation(protocol,
                new InvocationMessage("CreatePublicMatchWithOptions", ["alice",
                    JsonSerializer.SerializeToElement(new { access = "password", password, allowSpectators = false })]),
                typeof(string), typeof(CreatePublicMatchOptionsDto));
            var join = GameHubMessagePackTests.ReadInvocation(protocol,
                new InvocationMessage("JoinRoomWithOptions", ["ROOM", "bob", JsonSerializer.SerializeToElement(new { password })]),
                typeof(string), typeof(string), typeof(JoinRoomOptionsDto));
            var request = Assert.IsType<CreatePublicMatchOptionsDto>(create.Arguments[1]);
            var input = Assert.IsType<JoinRoomOptionsDto>(join.Arguments[2]);
            Assert.True(RoomPassword.Create(request)!.Matches(input.ReadPassword()!));
            var normalized = PublicMatchCreation.Normalize(request);
            Assert.Null(normalized.ReadPassword());
            Assert.Null(normalized.Access);
            Assert.False(normalized.AllowSpectators);
            foreach (var dto in new RoomPasswordInput[] { request, input, normalized })
            {
                // A regression must not print the supplied credential in the test failure.
                Assert.Equal(-1, dto.ToString().IndexOf(password, StringComparison.Ordinal));
                Assert.False(GameHubMessagePackTests.ReadCompletion(protocol, dto).TryGetProperty("password", out _));
            }
        }
    }

    [Fact]
    public async Task RoomPasswordRejectsAmbiguousOrInvalidCreationBeforeSwitchingRooms()
    {
        var fixture = new SocialLobbyFixture();
        var (alice, client) = await fixture.Register("alice");
        var open = Assert.IsType<CreatePublicMatchResultDto>(
            await alice.CreatePublicMatchWithOptions("alice", new(Access: "public")));
        Assert.False(open.Match.HasPassword);
        var input = NewRoomPassword();
        CreatePublicMatchOptionsDto locked = new(Access: "password");
        foreach (var request in new[]
        {
            new CreatePublicMatchOptionsDto { Password = input },
            new(Access: "public") { Password = input },
            new(Access: "private"), locked, locked with { Password = string.Empty },
            locked with { Password = new string(' ', 5) }, locked with { Password = input[..3] },
            locked with { Password = input + input[0] }, locked with { Password = input, Practice = true }
        })
        {
            Assert.Null(await alice.CreatePublicMatchWithOptions("alice", request));
            Assert.Equal(ErrorCodes.InvalidPayload, Assert.IsType<ErrorDto>(client.CallerClient.Errors[^1].Payload).Code);
        }
        Assert.Equal(open.Match, Assert.Single(await alice.ListPublicMatches()));
        Assert.True(fixture.Connections.IsInRoom("alice", open.Match.RoomId));
        var shortInput = input[..3] + char.ConvertFromUtf32(0x1F600);
        Assert.NotNull(RoomPassword.Create(locked with { Password = shortInput }));
        Assert.Throws<ArgumentException>(() => RoomPassword.Create(locked with { Password = shortInput[1..] }));
    }

    [Theory]
    [InlineData("constructed")]
    [InlineData("sealed")]
    [InlineData("draft")]
    public async Task RoomPasswordChecksBothJoinMethodsBeforeLeavingOrDealingAndOnlySeatsOneGuest(string format)
    {
        var journal = new TournamentRoomJournal();
        var fixture = new SocialLobbyFixture(journal);
        var (alice, a) = await fixture.Register("alice");
        var (bob, b) = await fixture.Register("bob");
        var (carol, c) = await fixture.Register("carol");
        var old = (await bob.CreatePublicMatch("bob"))!.Match.RoomId;
        var password = " " + NewRoomPassword()[..12] + "A ";
        var settings = format switch
        {
            "draft" => DraftSettings(true),
            "sealed" => new CreatePublicMatchOptionsDto(MatchFormats.Sealed, "OGN"),
            _ => new CreatePublicMatchOptionsDto(BestOf: 3, OpeningRule: OpeningRules.S5CityMode2)
        };
        var created = Assert.IsType<CreatePublicMatchResultDto>(await alice.CreatePublicMatchWithOptions("alice",
            settings with { Access = "password", Password = password, AllowSpectators = false }));
        var id = created.Match.RoomId;
        var match = Assert.Single(await bob.ListPublicMatches(), row => row.RoomId == id);
        Assert.Equal(created.Match, match);
        Assert.True(match.HasPassword);
        Assert.False(match.AllowSpectators);
        var preview = Assert.IsType<RoomPreviewDto>(await bob.PreviewRoom(id));
        Assert.True(preview.HasPassword);
        var session = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(id, default));
        var options = new JoinRoomOptionsDto { Password = password };
        await bob.JoinRoom(id, "bob", password);
        await bob.JoinRoomWithOptions(id, "bob", new());
        await bob.JoinRoomWithOptions(id, "alice", options);
        await bob.JoinRoomWithOptions(id, "bob", new() { Password = password.Trim() });
        await bob.JoinRoomWithOptions(id, "bob", new() { Password = password.ToLowerInvariant() });
        Assert.Equal([ErrorCodes.RoomPasswordRequired, ErrorCodes.RoomPasswordRequired, ErrorCodes.IdentityMismatch,
            ErrorCodes.RoomPasswordInvalid, ErrorCodes.RoomPasswordInvalid],
            b.CallerClient.Errors.Select(e => Assert.IsType<ErrorDto>(e.Payload).Code));
        Assert.True(fixture.Connections.IsInRoom("bob", old));
        Assert.Single(b.CallerClient.JoinedMessages);
        Assert.Single(b.CallerClient.Snapshots);
        Assert.Single(journal.Entries, entry => entry.RoomId == id);
        Assert.Equal(["alice"], session.Players);
        await alice.JoinRoom(id, "alice");
        Assert.Empty(a.CallerClient.Errors);
        Assert.Equal(2, a.CallerClient.JoinedMessages.Count);
        var (tab, host, _) = fixture.Connect("owner-tab");
        Assert.True((await tab.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        await tab.Reconnect(id, "alice", created.PlayerSession.ReconnectToken);
        Assert.Equal(MessageType.RECONNECT, Assert.Single(host.CallerClient.JoinedMessages).Type);
        var denied = await Assert.ThrowsAsync<MatchSessionException>(() => session.EnsurePlayerAsync("bob", default).AsTask());
        Assert.Equal(ErrorCodes.RoomPasswordRequired, denied.Code);
        await Task.WhenAll(bob.JoinRoomWithOptions(id.ToLowerInvariant(), "Bob", options),
            carol.JoinRoomWithOptions(id, "carol", options));
        var seat = Assert.Single(b.CallerClient.JoinedMessages.Concat(c.CallerClient.JoinedMessages), m => m.RoomId == id);
        Assert.Equal("P2", Assert.IsType<PlayerSessionDto>(seat.Payload).Seat);
        Assert.Equal(ErrorCodes.RoomFull, Assert.IsType<ErrorDto>(
            Assert.Single(b.CallerClient.Errors.Skip(5).Concat(c.CallerClient.Errors)).Payload).Code);
        Assert.Equal(2, journal.Entries.Count(entry => entry.RoomId == id));
        Assert.DoesNotContain(await alice.ListPublicMatches(), row => row.RoomId == id);
        var encoded = session.PasswordLock!.EncodeForStorage();
        var material = JsonSerializer.Serialize(new { created, match, preview, b.CallerClient.Errors, journal.Entries });
        foreach (var secret in encoded.Split(':').Skip(1).Append(password.Trim()))
            Assert.Equal(-1, material.IndexOf(secret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task RoomPasswordRollingLimitSpansRoomsTabsAndSpectatorChecksButNotOtherAccounts()
    {
        var clock = new RoomMessageClock();
        var fixture = new SocialLobbyFixture(roomClock: clock);
        var (alice, _) = await fixture.Register("alice");
        var (bob, client) = await fixture.Register("bob");
        var (carol, _) = await fixture.Register("carol");
        var (other, second, _) = fixture.Connect("other-tab");
        Assert.True((await other.SignIn("bob", SocialLobbyFixture.Key)).Authenticated);
        var input = NewRoomPassword();
        var settings = new CreatePublicMatchOptionsDto(Access: "password") { Password = input };
        var first = (await alice.CreatePublicMatchWithOptions("alice", settings))!.Match.RoomId;
        var next = (await carol.CreatePublicMatchWithOptions("carol", settings))!.Match.RoomId;
        var room = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(first, default));
        var another = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(next, default));
        Assert.False(room.PasswordLock!.SameLock(another.PasswordLock!));
        await bob.JoinRoomWithOptions(first, "bob", new() { Password = NewRoomPassword() });
        clock.Advance(TimeSpan.FromSeconds(10));
        for (var i = 0; i < 3; i++)
            await bob.JoinRoomWithOptions(next, "bob", new() { Password = NewRoomPassword() });
        Assert.Equal(4, client.CallerClient.Errors.Count);
        Assert.All(client.CallerClient.Errors, e =>
            Assert.Equal(ErrorCodes.RoomPasswordInvalid, Assert.IsType<ErrorDto>(e.Payload).Code));
        var denied = await Assert.ThrowsAsync<MatchSessionException>(() =>
            fixture.Sessions.VerifySpectatorPasswordAsync(room, "bob", NewRoomPassword(), default).AsTask());
        Assert.Equal(ErrorCodes.RoomPasswordInvalid, denied.Code);
        await bob.OnDisconnectedAsync(null);
        clock.Advance(TimeSpan.FromSeconds(49));
        var correct = new JoinRoomOptionsDto { Password = input };
        await other.JoinRoomWithOptions(next, "bob", correct);
        Assert.Equal(ErrorCodes.RoomPasswordRateLimited, Assert.IsType<ErrorDto>(Assert.Single(second.CallerClient.Errors).Payload).Code);
        await fixture.Sessions.VerifySpectatorPasswordAsync(room, "carol", input, default);
        Assert.Equal(["alice"], room.Players);
        var missing = await Assert.ThrowsAsync<MatchSessionException>(() =>
            fixture.Sessions.VerifySpectatorPasswordAsync(room, "carol", null, default).AsTask());
        Assert.Equal(ErrorCodes.RoomPasswordRequired, missing.Code);
        clock.Advance(TimeSpan.FromSeconds(1));
        await other.JoinRoomWithOptions(first, "bob", correct);
        Assert.Single(second.CallerClient.JoinedMessages);
        Assert.Equal(["alice", "bob"], room.Players);
    }

    [Fact]
    public async Task RoomPasswordRematchAndNamedInviteHaveNoLock()
    {
        var (fixture, alice, bob, source, _) = await FinishForRematch(
            new(Access: "password", AllowSpectators: false) { Password = NewRoomPassword() });
        var sent = await alice.InviteRematch(source);
        var accepted = await bob.RespondInvite(sent.InviteId!, true);
        var room = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(accepted.RoomId!, default));
        Assert.False(room.HasPassword);
        Assert.False(room.AllowSpectators);
        var (carol, _) = await fixture.Register("carol");
        var (dan, _) = await fixture.Register("dan");
        var invite = await carol.InvitePlayer("dan", new());
        var pair = await dan.RespondInvite(invite.InviteId!, true);
        Assert.False((await fixture.Sessions.FindAsync(pair.RoomId!, default))!.HasPassword);
    }
}
