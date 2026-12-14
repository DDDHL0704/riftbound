using Riftbound.Contracts;
using Riftbound.Api;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class AntiBoostTests
{
    [Fact]
    public async Task FourthSameOpponentMatchDoesNotChangeRatingUntilBeijingMidnight()
    {
        var clock = new TestClock(DateTimeOffset.Parse("2026-12-13T15:59:50Z"));
        var store = new InMemoryMatchResultStore();
        var firstThree = new List<MatchResultRecord>();
        for (var index = 1; index <= 4; index++)
        {
            var result = await FinishAsync(index.ToString(), "alice", "bob", clock.GetUtcNow(), store);
            firstThree.Add(result);
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.All(firstThree.Take(3), result => Assert.All(result.Players,
            player => Assert.NotEqual("DAILY_OPPONENT_LIMIT", player.RatingChange!.SuppressedReason)));
        Assert.Equal(0, firstThree[3].Players[0].RatingChange!.Delta);
        Assert.Equal("DAILY_OPPONENT_LIMIT", firstThree[3].RatingSuppressedReason);
        Assert.All(firstThree[3].Players, player => Assert.Equal("DAILY_OPPONENT_LIMIT", player.RatingChange!.SuppressedReason));
        Assert.Equal(4, (await store.GetStandingAsync("2026-12", "alice", default)).Games);
        Assert.True(await store.VoidMatchAsync("1", "review", "admin", default));
        Assert.All((await store.GetMatchResultAsync("4", default))!.Players,
            player => Assert.Equal(0, player.RatingChange!.Delta));

        clock.Advance(TimeSpan.FromSeconds(10));
        var nextDay = await FinishAsync("5", "alice", "bob", clock.GetUtcNow(), store);
        Assert.Null(nextDay.RatingSuppressedReason);
        Assert.NotEqual(0, nextDay.Players.Single(player => player.PlayerId == "alice").RatingChange!.Delta);
    }

    [Fact]
    public async Task AdminVoidRestoresBothStandingsOnceAndKeepsTheMatchRecord()
    {
        var clock = new TestClock(DateTimeOffset.Parse("2026-12-13T00:00:00Z"));
        var store = new InMemoryMatchResultStore();
        var match = await FinishAsync("void-room", "alice", "bob", clock.GetUtcNow(), store);
        var audit = new InMemoryAdminAuditStore(clock);
        await audit.RecordAsync("void-match", "admin", match.RoomId, "verified report", default);
        var aliceOrder = (await store.GetStandingAsync("2026-12", "alice", default)).ReachedOrder;

        Assert.True(await store.VoidMatchAsync(match.RoomId, "verified report", "admin", default));
        Assert.True(await store.VoidMatchAsync(match.RoomId, "retry reason", "other-admin", default));
        var saved = (await store.GetMatchResultAsync(match.RoomId, default))!;
        Assert.True(saved.Voided);
        Assert.Equal("verified report", saved.VoidReason);
        Assert.Equal("admin", saved.VoidedBy);
        Assert.Equal(0, (await store.GetStandingAsync("2026-12", "alice", default)).Rating - LadderRules.StartingRating);
        Assert.Equal(0, (await store.GetStandingAsync("2026-12", "bob", default)).Rating - LadderRules.StartingRating);
        Assert.Equal(0, (await store.GetStandingAsync("2026-12", "alice", default)).Games);
        Assert.Equal(aliceOrder, (await store.GetStandingAsync("2026-12", "alice", default)).ReachedOrder);
        Assert.Null((await store.GetStandingAsync("2026-12", "alice", default)).Rank);
        Assert.Empty(await store.ListLeaderboardAsync(10, default));
        Assert.Empty((await store.GetLadderAsync(LadderRules.SeasonAt(clock.GetUtcNow()), 10, null, default)).Entries);
        Assert.Equal(new PlayerMatchStatsRecord("alice", 0, 0, 0, 0),
            await store.GetPlayerMatchStatsAsync("alice", default));
        Assert.Empty(await store.ListPlayerLegendsAsync("alice", default));
        var window = LadderRules.GetSeasonWindow("2026-12")!;
        Assert.Equal(0, (await store.GetLegendStatsAsync(window, default)).TotalMatches);
        Assert.Empty(await store.ListLegendMatchesAsync(window, ["LEGEND-A"], 10, default));
        Assert.True(Assert.Single(await PlayerProfileEndpoints.GetPlayerMatchesAsync("alice", null, store, default)).Voided);
        var auditRow = Assert.Single(await audit.ListAsync(10, default));
        Assert.Equal(("void-match", "admin", match.RoomId, "verified report"),
            (auditRow.Action, auditRow.Actor, auditRow.Target, auditRow.Reason));
    }

    [Fact]
    public async Task VoidingADrawDoesNotAddLossesOrChangeTieOrder()
    {
        var store = new InMemoryMatchResultStore();
        var now = DateTimeOffset.Parse("2026-12-13T00:00:00Z");
        await store.RecordFinalMatchResultAsync(new("draw-ab",
            [new("alice", "P1", 1, false), new("bob", "P2", 1, false)], null, now,
            MatchModes.Ranked), default);
        await store.RecordFinalMatchResultAsync(new("draw-ac",
            [new("alice", "P1", 1, false), new("carol", "P2", 1, false)], null, now.AddSeconds(1),
            MatchModes.Ranked), default);
        var before = (await store.GetLadderAsync(LadderRules.SeasonAt(now), 10, null, default)).Entries
            .Select(entry => entry.PlayerId).ToArray();
        Assert.Equal(new[] { "alice", "bob", "carol" }, before);

        Assert.True(await store.VoidMatchAsync("draw-ab", "report", "admin", default));
        var bob = await store.GetStandingAsync("2026-12", "bob", default);
        Assert.Equal((0, 0, 0), (bob.Games, bob.Wins, bob.Losses));
        var alice = await store.GetStandingAsync("2026-12", "alice", default);
        var carol = await store.GetStandingAsync("2026-12", "carol", default);
        Assert.Equal((1, 0, 0, 1), (alice.Games, alice.Wins, alice.Losses, alice.Rank));
        Assert.Equal((1, 0, 0, 2), (carol.Games, carol.Wins, carol.Losses, carol.Rank));
        Assert.Null(bob.Rank);
        var after = (await store.GetLadderAsync(LadderRules.SeasonAt(now), 10, null, default)).Entries
            .Select(entry => entry.PlayerId).ToArray();
        Assert.Equal(new[] { "alice", "carol" }, after);

        await FinishAsync("loss-ac", "carol", "alice", now.AddSeconds(2), store);
        Assert.True(await store.VoidMatchAsync("draw-ac", "report", "admin", default));
        Assert.Equal(1, (await store.GetStandingAsync("2026-12", "alice", default)).Losses);
    }

    [Fact]
    public async Task QueueUsesAnotherPairablePlayerAfterTheMostRecentOpponent()
    {
        var ladder = new FixedLadder(
            ("alice", 1000, "bob"),
            ("bob", 900, "alice"),
            ("carol", 1100, null));
        var sessions = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var queue = new RankedMatchmakingQueue(sessions, ladder, new TestClock(DateTimeOffset.Parse("2026-12-13T00:00:00Z")),
            roomIdFactory: () => "RE-MATCH");

        Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync("bob", "bob", default)).State);
        Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync("carol", "carol", default)).State);
        var matched = await queue.EnqueueAsync("alice", "alice", default);

        Assert.Equal(MatchmakingStates.Matched, matched.State);
        Assert.Equal("carol", matched.OpponentPlayerId);
        Assert.Equal("RE-MATCH", matched.RoomId);
    }

    private static async Task<MatchResultRecord> FinishAsync(string room, string winner, string loser,
        DateTimeOffset finished, InMemoryMatchResultStore store)
    {
        await store.RecordFinalMatchResultAsync(new MatchResultRecord(room,
            [new(winner, "P1", 8, true, "LEGEND-A"), new(loser, "P2", 0, false, "LEGEND-B")], winner, finished, MatchModes.Ranked), default);
        return (await store.GetMatchResultAsync(room, default))!;
    }

    private sealed class FixedLadder(params (string Player, int Rating, string? LatestOpponent)[] entries) : ILadderStore
    {
        public ValueTask<LadderStanding> GetStandingAsync(string season, string playerId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new LadderStanding(season, playerId, entries.Single(entry => entry.Player == playerId).Rating));

        public ValueTask<IReadOnlyDictionary<string, LadderStanding>> GetStandingsAsync(string season,
            IReadOnlyList<string> playerIds, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyDictionary<string, LadderStanding>>(playerIds.ToDictionary(player => player,
                player => new LadderStanding(season, player, entries.Single(entry => entry.Player == player).Rating), StringComparer.Ordinal));

        public ValueTask<LadderDto> GetLadderAsync(LadderSeasonDto season, int limit, string? playerId,
            CancellationToken cancellationToken) => ValueTask.FromResult(new LadderDto(season, [], null));

        public ValueTask SetAvatarAsync(string playerId, string? cardNo, CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public ValueTask<string?> GetLatestRankedOpponentAsync(string playerId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(entries.Single(entry => entry.Player == playerId).LatestOpponent);
    }

    private sealed class TestClock(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset now = initial;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan elapsed) => now += elapsed;
    }
}
