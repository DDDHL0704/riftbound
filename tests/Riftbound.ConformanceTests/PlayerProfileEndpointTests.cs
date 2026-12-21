using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Riftbound.Api;
using Riftbound.CardCatalog;
using Riftbound.Engine;
using Riftbound.Contracts;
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
    public async Task ProfileCountsAllModesAndSkipsVoidsAcrossLongStreaksAndRenames()
    {
        var store = new InMemoryMatchResultStore();
        var now = DateTimeOffset.Parse("2026-12-11T12:00:00Z");
        var clock = new LadderTests.TestClock(now);
        Task<PlayerProfileDto> Profile(string handle) =>
            PlayerProfileEndpoints.GetPlayerProfileAsync(handle, store, store, clock, new InMemoryPlayerIdentityStore(), default);
        var empty = await Profile("alice");
        Assert.Null(empty.Streak);
        Assert.Empty(empty.Modes);
        Assert.Equal(new PlayerRatingPointDto(DateTimeOffset.Parse("2026-11-30T16:00:00Z"), 1000),
            Assert.Single(empty.RatingHistory));
        await Record("old", null, "bob", -30);
        for (var i = 1; i <= 24; i++)
            await Record($"win-{i}", i % 2 == 0 ? MatchModes.Sealed : MatchModes.Practice, "alice", -i);
        await Record("invalid", MatchModes.Ranked, "bob", -10);
        Assert.True(await store.VoidMatchAsync("invalid", "void", "admin", default));
        await store.RenamePlayerAsync("alice", "renamed", default);
        Assert.Empty((await Profile("alice")).Modes);
        var profile = await Profile(" Renamed ");
        Assert.Equal(new PlayerStreakDto(true, 24), profile.Streak);
        Assert.Equal(25, profile.TotalMatches);
        Assert.Equal([new PlayerModeStatsDto("practice", 12, 12), new("sealed", 12, 12), new("", 1, 0)], profile.Modes);
        Assert.Single(profile.RatingHistory);
        Assert.Equal(new PlayerStreakDto(false, 24), (await Profile("bob")).Streak);
        Assert.Empty(await PlayerProfileEndpoints.GetPlayerLegendsAsync("renamed", store, default));

        async Task Record(string room, string? mode, string winner, int minutes) =>
            await store.RecordMatchResultAsync(new(room,
                [new("alice", "P1", 0, winner == "alice", ""), new("bob", "P2", 0, winner == "bob")],
                winner, now.AddMinutes(minutes), mode), default);
    }

    [Fact]
    public async Task ProfileUsesSeasonResetAndRecordedRatingsIncludingZeroChanges()
    {
        var store = new InMemoryMatchResultStore();
        var start = DateTimeOffset.Parse("2026-11-30T16:00:00Z");
        var clock = new LadderTests.TestClock(start.AddDays(1));
        await Play(-1, "alice");
        var expected = new List<PlayerRatingPointDto> { new(start, 1008) };
        for (var i = 0; i < 4; i++)
        {
            await Play(i, i == 3 ? null : "alice");
            var saved = (await store.GetMatchResultAsync($"rank-{i}", default))!;
            var change = saved.Players.Single(p => p.PlayerId == "alice").RatingChange!;
            expected.Add(new(saved.FinishedAtUtc, change.After));
        }
        var profile = await PlayerProfileEndpoints.GetPlayerProfileAsync("alice", store, store, clock, new InMemoryPlayerIdentityStore(), default);
        Assert.Equal(expected, profile.RatingHistory);
        Assert.Equal(expected[^2].Rating, expected[^1].Rating);
        Assert.Null(profile.Streak);
        Assert.Equal(5, Assert.Single(profile.Modes).Matches);
        var wire = JsonSerializer.SerializeToElement(profile, JsonSerializerOptions.Web);
        Assert.Equal(JsonValueKind.Null, wire.GetProperty("streak").ValueKind);
        Assert.Equal(4, wire.GetProperty("modes")[0].GetProperty("wins").GetInt32());
        Assert.Equal(start, wire.GetProperty("ratingHistory")[0].GetProperty("atUtc").GetDateTimeOffset());

        async Task Play(int index, string? winner) =>
            await store.RecordFinalMatchResultAsync(new($"rank-{index}",
                [new("alice", "P1", 0, winner == "alice"), new("bob", "P2", 0, winner == "bob")],
                winner, start.AddMinutes(index), MatchModes.Ranked), default);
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

        var profile = await PlayerProfileEndpoints.GetPlayerProfileAsync("Alice", store, store, TimeProvider.System, new InMemoryPlayerIdentityStore(), CancellationToken.None);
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
    public async Task AvatarAcceptsOfficialCardsButRejectsPreviewsAndUnknownNumbers()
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
        Assert.Equal(legend, (await store.GetStandingAsync("2026-12", "alice", default)).AvatarCardNo);
        Assert.Equal(204, await Update($" {unit.ToLowerInvariant()} "));
        Assert.Equal(400, await Update("lgc·041/239"));
        Assert.Equal(400, await Update("NOT-A-CARD"));
        Assert.Equal(unit, (await store.GetStandingAsync("2026-12", "alice", default)).AvatarCardNo);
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
