using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Riftbound.Api;
using Riftbound.CardCatalog;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class PlayerProfileEndpointTests
{
    [Theory]
    [InlineData(1, false, 2, 1)]
    [InlineData(null, false, 2, 0)]
    [InlineData(3, true, 2, 1)]
    [InlineData(3, false, 1, 0)]
    [InlineData(3, false, 2, null)]
    public async Task RecentMatchesOmitBothGameWinsWithoutAValidSeriesScore(
        int? bestOf, bool voided, int winnerScore, int? loserScore)
    {
        var store = new InMemoryMatchResultStore();
        var players = new List<MatchResultPlayerRecord> { new("alice", "P1", winnerScore, true) };
        if (loserScore is { } score) players.Add(new("bob", "P2", score, false));
        await store.RecordMatchResultAsync(new MatchResultRecord("history", players, "alice",
            DateTimeOffset.UtcNow, Voided: voided) { BestOf = bestOf }, default);
        var match = Assert.Single(await PlayerProfileEndpoints.GetPlayerMatchesAsync("alice", null, store, default));
        var json = JsonSerializer.SerializeToElement(match, JsonSerializerOptions.Web);
        Assert.False(json.TryGetProperty("myGameWins", out _));
        Assert.False(json.TryGetProperty("opponentGameWins", out _));
        Assert.Equal(voided, match.Voided);
    }

    [Fact]
    public async Task PlayerProfileEndpointsReturnStatsAndRecentPublicMatches()
    {
        var store = new InMemoryMatchResultStore();
        await store.RecordMatchResultAsync(
            new MatchResultRecord(
                "profile-room-older",
                [
                    new MatchResultPlayerRecord("alice", "P1", 8, true),
                    new MatchResultPlayerRecord("bob", "P2", 4, false)
                ],
                "alice",
                DateTimeOffset.Parse("2026-06-29T01:00:00Z")),
            CancellationToken.None);
        await store.RecordMatchResultAsync(
            new MatchResultRecord(
                "profile-room-newer",
                [
                    new MatchResultPlayerRecord("charlie", "P1", 8, true),
                    new MatchResultPlayerRecord("alice", "P2", 7, false)
                ],
                "charlie",
                DateTimeOffset.Parse("2026-06-29T02:00:00Z")),
            CancellationToken.None);

        var profile = await PlayerProfileEndpoints.GetPlayerProfileAsync("Alice", store, store, TimeProvider.System, CancellationToken.None);
        Assert.Equal("alice", profile.Handle);
        Assert.Equal(2, profile.TotalMatches);
        Assert.Equal(1, profile.Wins);
        Assert.Equal(1, profile.Losses);
        Assert.Equal(0.5, profile.WinRate);

        var matches = await PlayerProfileEndpoints.GetPlayerMatchesAsync("Alice", 10, store, CancellationToken.None);
        Assert.Equal(["profile-room-newer", "profile-room-older"], matches.Select(match => match.RoomId).ToArray());
        Assert.All(matches, match =>
        {
            Assert.DoesNotContain("hand", match.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("deck", match.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Null(match.Mode);
            Assert.Null(match.MyLegendCardNo);
            Assert.Null(match.OpponentLegendCardNo);
            Assert.Null(match.RatingDelta);
        });
        Assert.Equal("charlie", matches[0].Opponent);
        Assert.False(matches[0].Won);
        Assert.Equal("bob", matches[1].Opponent);
        Assert.True(matches[1].Won);
    }

    [Fact]
    public async Task LeaderboardEndpointOrdersByWinsWinRateAndHandle()
    {
        var store = new InMemoryMatchResultStore();
        await store.RecordMatchResultAsync(
            Result("leader-room-1", "alice", "bob", winnerPlayerId: "alice", finishedAt: "2026-06-29T01:00:00Z"),
            CancellationToken.None);
        await store.RecordMatchResultAsync(
            Result("leader-room-2", "alice", "charlie", winnerPlayerId: "alice", finishedAt: "2026-06-29T02:00:00Z"),
            CancellationToken.None);
        await store.RecordMatchResultAsync(
            Result("leader-room-3", "charlie", "bob", winnerPlayerId: "charlie", finishedAt: "2026-06-29T03:00:00Z"),
            CancellationToken.None);

        var leaderboard = await PlayerProfileEndpoints.GetLeaderboardAsync(limit: 10, store, CancellationToken.None);

        Assert.Equal(
            ["1:alice:2:2:0:1", "2:charlie:2:1:1:0.5", "3:bob:2:0:2:0"],
            leaderboard.Select(entry => $"{entry.Rank}:{entry.Handle}:{entry.TotalMatches}:{entry.Wins}:{entry.Losses}:{entry.WinRate}").ToArray());
    }

    [Fact]
    public async Task RecentMatchesAreLimitedToTwenty()
    {
        var store = new InMemoryMatchResultStore();
        for (int i = 0; i < 24; i++)
            await store.RecordMatchResultAsync(Result($"room-{i}", "alice", "bob", "alice", "2026-06-29T01:00:00Z"), default);

        Assert.Equal(20, (await PlayerProfileEndpoints.GetPlayerMatchesAsync("alice", 50, store, default)).Count);
        Assert.Equal(20, (await PlayerProfileEndpoints.GetPlayerMatchesAsync("alice", null, store, default)).Count);
    }

    [Fact]
    public async Task AvatarRequiresTheOwnersKeyAndOnlyAcceptsLegends()
    {
        const string key = "player-avatar-alice-key";
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        Assert.Equal(PlayerIdentityStatus.Registered, (await identity.RegisterAsync("alice", key, default)).Status);
        var store = new InMemoryMatchResultStore();
        var request = new DefaultHttpContext().Request;
        var sessions = new InMemoryMatchSessionRegistry(new PlaceholderRuleEngine(), NoopMatchJournal.Instance);
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var legend = catalog.Cards.First(card => card.CardCategoryName == "传奇").CardNo;
        var unit = catalog.Cards.First(card => card.CardCategoryName == "单位").CardNo;
        request.Headers.Authorization = "Bearer some-other-player-key";
        Assert.Equal(401, await Update(legend));
        Assert.Null((await store.GetStandingAsync("2026-12", "alice", default)).AvatarCardNo);

        request.Headers.Authorization = "Bearer " + key;
        Assert.Equal(204, await Update(legend.ToLowerInvariant()));
        Assert.Equal(400, await Update(unit));
        Assert.Equal(legend, (await store.GetStandingAsync("2026-12", "alice", default)).AvatarCardNo);
        Assert.Equal(204, await Update(null));
        Assert.Null((await store.GetStandingAsync("2026-12", "alice", default)).AvatarCardNo);

        async Task<int?> Update(string? cardNo) =>
            (await PlayerProfileEndpoints.SetPlayerAvatarAsync("Alice", new(cardNo), request, identity, store, sessions.AccountOperations, default)
                as IStatusCodeHttpResult)?.StatusCode;
    }

    [Fact]
    public async Task AvatarRejectsPracticeIdentityWithTheRightKey()
    {
        const string key = "practice-avatar-account-key";
        var identity = new PlayerIdentityService(new InMemoryPlayerIdentityStore());
        Assert.True((await identity.AuthenticateAsync("practice", key, default)).Authenticated);
        var ladder = new InMemoryMatchResultStore();
        var request = new DefaultHttpContext().Request;
        request.Headers.Authorization = "Bearer " + key;
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var legend = catalog.Cards.First(card => card.CardCategoryName == "传奇").CardNo;

        var denied = await PlayerProfileEndpoints.SetPlayerAvatarAsync("practice", new(legend), request,
            identity, ladder, new AccountOperations(), default);

        Assert.Equal(401, Assert.IsAssignableFrom<IStatusCodeHttpResult>(denied).StatusCode);
        Assert.Null((await ladder.GetStandingAsync("2026-12", "practice", default)).AvatarCardNo);
    }

    private static MatchResultRecord Result(
        string roomId,
        string p1,
        string p2,
        string winnerPlayerId,
        string finishedAt)
    {
        return new MatchResultRecord(
            roomId,
            [
                new MatchResultPlayerRecord(p1, "P1", string.Equals(p1, winnerPlayerId, StringComparison.Ordinal) ? 8 : 4, string.Equals(p1, winnerPlayerId, StringComparison.Ordinal)),
                new MatchResultPlayerRecord(p2, "P2", string.Equals(p2, winnerPlayerId, StringComparison.Ordinal) ? 8 : 4, string.Equals(p2, winnerPlayerId, StringComparison.Ordinal))
            ],
            winnerPlayerId,
            DateTimeOffset.Parse(finishedAt));
    }
}
