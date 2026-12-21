using Microsoft.AspNetCore.Http;
using Riftbound.Api;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    private static PlayerPrivacyDto PrivacyValue(IResult result) =>
        Assert.IsType<PlayerPrivacyDto>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);

    [Fact]
    public async Task PrivacyNotifiesSpectatorRechecksAfterSavingAndReleasingTheAccount()
    {
        var fixture = new SocialLobbyFixture();
        await fixture.Register("alice");
        var reader = fixture.PrivacyEndpoints();
        var observed = new List<bool>();
        var writer = fixture.PrivacyEndpoints(async handle =>
        {
            Assert.Equal("alice", handle);
            var result = await reader.GetAsync(handle, Request(SocialLobbyFixture.Key), default).WaitAsync(TimeSpan.FromSeconds(5));
            observed.Add(PrivacyValue(result).FriendsMaySpectate);
        });
        await writer.PutAsync("alice", new(false), Request(SocialLobbyFixture.Key), default);
        await writer.PutAsync("alice", new(ShowInOnlineList: false), Request(SocialLobbyFixture.Key), default);
        await writer.PutAsync("alice", new(true), Request(SocialLobbyFixture.Key), default);
        Assert.Equal([false, true], observed);
    }

    [Fact]
    public async Task PrivacyRequiresTheRegisteredOwnerAndUpdatesOnlySpecifiedFields()
    {
        var fixture = new SocialLobbyFixture();
        await fixture.Register("alice");
        var api = fixture.PrivacyEndpoints();
        var owner = Request(SocialLobbyFixture.Key);
        var other = Guid.NewGuid().ToString("N");
        Assert.True((await fixture.Connect("other").Hub.Register("other", other)).Authenticated);
        Assert.True((await fixture.Connect("practice").Hub.Authenticate("practice", other)).Authenticated);
        var defaults = new PlayerPrivacyDto();
        Assert.Equal(defaults, PrivacyValue(await api.GetAsync(" Alice ", owner, default)));
        Assert.Equal("no-store", owner.HttpContext.Response.Headers.CacheControl.ToString());
        foreach (var handle in new[] { "alice", "practice" })
        {
            CheckError(await api.GetAsync(handle, Request(other), default), 401, ErrorCodes.AccountRequired);
            CheckError(await api.PutAsync(handle, new(false), Request(other), default), 401, ErrorCodes.AccountRequired);
        }
        CheckError(await api.GetAsync("alice", new DefaultHttpContext().Request, default), 401, ErrorCodes.AccountRequired);
        CheckError(await api.PutAsync("alice", new(), owner, default), 400, ErrorCodes.InvalidPayload);
        CheckError(await api.PutAsync("alice", new(false, "unknown"), owner, default), 400, ErrorCodes.InvalidPayload);
        Assert.Empty(fixture.Events.PrivacyChanges);
        Assert.Equal(defaults, PrivacyValue(await api.GetAsync("alice", owner, default)));
        var first = PrivacyValue(await api.PutAsync("Alice", new(FriendsMaySpectate: false), owner, default));
        Assert.Equal(defaults with { FriendsMaySpectate = false }, first);
        var saved = PrivacyValue(await api.PutAsync("alice", new(InvitesFrom: "friends", ShowInOnlineList: false), owner, default));
        Assert.Equal(new PlayerPrivacyDto(false, "friends", false), saved);
        Assert.Equal(saved, PrivacyValue(await api.GetAsync("alice", owner, default)));
        Assert.Equal(defaults, PrivacyValue(await api.GetAsync("other", Request(other), default)));
        Assert.Equal([first, saved], fixture.Events.PrivacyChanges);
        Assert.Equal(["account:alice", "account:alice"], fixture.InviteGroups);

        static void CheckError(IResult result, int status, string code)
        {
            Assert.Equal(status, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
            Assert.Equal(code, Assert.IsType<ErrorDto>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value).Code);
        }
    }

    [Fact]
    public async Task PrivacyHidesPublicPresenceAcrossTabsAndSignInButKeepsFriendsAndInvites()
    {
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var api = fixture.PrivacyEndpoints();
        var tab = fixture.Connect("alice-tab").Hub;
        Assert.True((await tab.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        Assert.True((await bob.RequestFriend("alice")).Accepted);
        Assert.True((await alice.RespondFriend("bob", true)).Accepted);
        var owner = Request(SocialLobbyFixture.Key);
        Assert.False(PrivacyValue(await api.PutAsync("alice", new(ShowInOnlineList: false), owner, default)).ShowInOnlineList);
        var online = await bob.ListOnlinePlayers();
        Assert.Equal(1, online.Count);
        Assert.Equal("bob", Assert.Single(online.Players).Handle);
        Assert.Equal(1, (await HomeEndpoints.GetSummaryAsync(fixture.Lobby, fixture.Sessions, default)).OnlinePlayers);
        Assert.Equal("LOBBY", Assert.Single((await bob.ListFriends()).Friends).Status);
        var invite = await bob.InvitePlayer("alice", new());
        Assert.True(invite.Accepted);
        await alice.OnDisconnectedAsync(null);
        var created = Assert.IsType<CreatePublicMatchResultDto>(await tab.CreatePublicMatch("alice"));
        Assert.Equal("CANCELLED", Assert.Single(fixture.Events.InviteResults).Outcome);
        Assert.Equal("WAITING", Assert.Single((await bob.ListFriends()).Friends).Status);
        await bob.JoinRoom(created.Match.RoomId, "bob");
        Assert.Equal("IN_MATCH", Assert.Single((await bob.ListFriends()).Friends).Status);
        await tab.OnDisconnectedAsync(null);
        Assert.Equal("OFFLINE", Assert.Single((await bob.ListFriends()).Friends).Status);
        var again = fixture.Connect("alice-back").Hub;
        Assert.True((await again.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        Assert.DoesNotContain((await bob.ListOnlinePlayers()).Players, row => row.Handle == "alice");
        Assert.Equal(["LOBBY", "OFFLINE"], Published());
        await api.PutAsync("alice", new(ShowInOnlineList: true), owner, default);
        Assert.Equal(["LOBBY", "OFFLINE", "LOBBY"], Published());
        Assert.Equal(2, (await bob.ListOnlinePlayers()).Count);

        string[] Published() => fixture.Events.PresenceMessages.Where(m => m.Handle == "alice").Select(m => m.Status).ToArray();
    }

    [Fact]
    public async Task PrivacyFollowsAccountRenameAndOnlyConfirmedFriendsCanInvite()
    {
        var fixture = new SocialLobbyFixture();
        await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var (admin, _) = await fixture.Register("admin");
        var owner = Request(SocialLobbyFixture.Key);
        var api = fixture.PrivacyEndpoints();
        var settings = PrivacyValue(await api.PutAsync("alice", new(false, "friends", false), owner, default));
        Assert.True((await admin.AdminRename("alice", "zara")).Accepted);
        var renamed = fixture.Connect("zara").Hub;
        Assert.True((await renamed.SignIn("zara", SocialLobbyFixture.Key)).Authenticated);
        Assert.Equal(settings, PrivacyValue(await api.GetAsync("zara", owner, default)));
        Assert.DoesNotContain((await bob.ListOnlinePlayers()).Players, player => player.Handle == "zara");
        Assert.Equal(ErrorCodes.NotFriends, (await bob.InvitePlayer("zara", new())).ErrorCode);
        Assert.True((await bob.RequestFriend("zara")).Accepted);
        Assert.Equal(ErrorCodes.NotFriends, (await bob.InvitePlayer("zara", new())).ErrorCode);
        Assert.Empty(fixture.Events.Invites);
        Assert.True((await renamed.RespondFriend("bob", true)).Accepted);
        var sent = await bob.InvitePlayer("zara", new());
        Assert.True(sent.Accepted);
        Assert.Equal("DECLINED", (await renamed.RespondInvite(sent.InviteId!, false)).Outcome);
        Assert.True((await bob.RemoveFriend("zara")).Accepted);
        Assert.Equal(ErrorCodes.NotFriends, (await bob.InvitePlayer("zara", new())).ErrorCode);
        await api.PutAsync("zara", new(InvitesFrom: "all"), owner, default);
        Assert.True((await bob.InvitePlayer("zara", new())).Accepted);
    }

    [Theory]
    [InlineData(false, true, true, false)]
    [InlineData(false, false, true, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, true, true)]
    public async Task PrivacyMatchedRematchNeedsBothSpectatorSettingsButBypassesInviteRestrictions(
        bool ranked, bool first, bool second, bool changeWhilePending)
    {
        var fixture = new SocialLobbyFixture();
        if (ranked) await fixture.CompleteRecordedMatchesAsync("alice", "bob");
        var (alice, _) = await fixture.Register("alice");
        var (bob, _) = await fixture.Register("bob");
        var api = fixture.PrivacyEndpoints();
        await api.PutAsync("alice", new(first), Request(SocialLobbyFixture.Key), default);
        await api.PutAsync("bob", new(second, "friends"), Request(SocialLobbyFixture.Key), default);
        var deck = await QueueDeckAsync();
        await (ranked ? alice.EnqueueRankedMatchmaking("alice", deck) : alice.EnqueueMatchmaking("alice", deck));
        var match = await (ranked ? bob.EnqueueRankedMatchmaking("bob", deck) : bob.EnqueueMatchmaking("bob", deck));
        var room = Assert.IsType<string>(match.RoomId);
        await alice.JoinRoom(room, "alice");
        await bob.JoinRoom(room, "bob");
        Assert.True((await alice.Ready(room, "alice", "ready")).Accepted);
        Assert.True((await bob.Ready(room, "bob", "ready")).Accepted);
        Assert.True((await bob.SubmitIntent(room, "bob", "end", CityRaw(new SurrenderCommand()))).Accepted);
        Assert.Equal(ErrorCodes.NotFriends, (await alice.InvitePlayer("bob", new())).ErrorCode);
        var invitation = await alice.InviteRematch(room);
        Assert.True(invitation.Accepted, invitation.ErrorMessage);
        Assert.Equal(first && second, Assert.Single(fixture.Events.Invites).Options.AllowSpectators);
        if (changeWhilePending)
            await api.PutAsync("bob", new(false), Request(SocialLobbyFixture.Key), default);
        var accepted = await bob.RespondInvite(invitation.InviteId!, true);
        var next = Assert.IsType<MatchSession>(await fixture.Sessions.FindAsync(Assert.IsType<string>(accepted.RoomId), default));
        Assert.Equal(MatchModes.Friend, next.Mode);
        Assert.Equal(first && second && !changeWhilePending, next.AllowSpectators);
    }

    [Fact]
    public async Task PrivacyMatchmakingPreferenceDoesNotOverrideAnOpenPlayerRoom()
    {
        var (fixture, alice, bob, source, _) = await FinishForRematch(new(AllowSpectators: true));
        await fixture.PrivacyEndpoints().PutAsync("bob", new(false, "friends"), Request(SocialLobbyFixture.Key), default);
        var invite = await alice.InviteRematch(source);
        var accepted = await bob.RespondInvite(invite.InviteId!, true);
        var next = await fixture.Sessions.FindAsync(Assert.IsType<string>(accepted.RoomId), default);
        Assert.True(next!.AllowSpectators);
    }
}
