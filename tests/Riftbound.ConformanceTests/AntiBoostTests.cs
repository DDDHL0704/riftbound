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

        Assert.True(await store.VoidMatchAsync(match.RoomId, "verified report", "admin", default));
        Assert.True(await store.VoidMatchAsync(match.RoomId, "retry reason", "other-admin", default));
        var saved = (await store.GetMatchResultAsync(match.RoomId, default))!;
        Assert.True(saved.Voided);
        Assert.Equal("verified report", saved.VoidReason);
        Assert.Equal("admin", saved.VoidedBy);
        Assert.Equal(0, (await store.GetStandingAsync("2026-12", "alice", default)).Rating - LadderRules.StartingRating);
        Assert.Equal(0, (await store.GetStandingAsync("2026-12", "bob", default)).Rating - LadderRules.StartingRating);
        Assert.Equal(0, (await store.GetStandingAsync("2026-12", "alice", default)).Games);
        Assert.Empty(await store.ListLeaderboardAsync(10, default));
        Assert.True(Assert.Single(await PlayerProfileEndpoints.GetPlayerMatchesAsync("alice", null, store, default)).Voided);
        var auditRow = Assert.Single(await audit.ListAsync(10, default));
        Assert.Equal(("void-match", "admin", match.RoomId, "verified report"),
            (auditRow.Action, auditRow.Actor, auditRow.Target, auditRow.Reason));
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

        Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync("bob", default)).State);
        Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync("carol", default)).State);
        var matched = await queue.EnqueueAsync("alice", default);

        Assert.Equal(MatchmakingStates.Matched, matched.State);
        Assert.Equal("carol", matched.OpponentPlayerId);
        Assert.Equal("RE-MATCH", matched.RoomId);
    }

    private static async Task<MatchResultRecord> FinishAsync(string room, string winner, string loser,
        DateTimeOffset finished, InMemoryMatchResultStore store)
    {
        await store.RecordFinalMatchResultAsync(new MatchResultRecord(room,
            [new(winner, "P1", 8, true), new(loser, "P2", 0, false)], winner, finished, MatchModes.Ranked), default);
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
