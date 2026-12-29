using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class LadderTests
{
    internal sealed class TestClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset now = start;
        public override DateTimeOffset GetUtcNow() => now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => now.UtcTicks;
        public void Advance(TimeSpan elapsed) => now += elapsed;
    }

    [Theory]
    [InlineData(1000, 1000, 1, 16)]
    [InlineData(1000, 1000, 0, -16)]
    [InlineData(1000, 1000, 0.5, 0)]
    [InlineData(1000, 1400, 1, 29)]
    [InlineData(1400, 1000, 0.5, -13)]
    public void EloUsesExpectedScore(int rating, int opponent, double score, int delta) =>
        Assert.Equal(delta, LadderRules.EloDelta(rating, opponent, score));

    [Theory]
    [InlineData(899, null, "黑铁")]
    [InlineData(900, null, "青铜")]
    [InlineData(999, null, "青铜")]
    [InlineData(1000, null, "白银")]
    [InlineData(1099, null, "白银")]
    [InlineData(1100, null, "黄金")]
    [InlineData(1199, null, "黄金")]
    [InlineData(1200, null, "铂金")]
    [InlineData(1299, null, "铂金")]
    [InlineData(1300, null, "钻石")]
    [InlineData(1449, 1, "钻石")]
    [InlineData(1450, 1, "王者")]
    [InlineData(1450, 3, "王者")]
    [InlineData(1450, 4, "大师")]
    [InlineData(1450, null, "大师")]
    public void TierUsesRatingAndRank(int rating, int? rank, string tier) =>
        Assert.Equal(tier, LadderRules.Tier(rating, rank));

    [Fact]
    public async Task BeijingRolloverKeepsFinalStandingsAndRestartsUnranked()
    {
        var store = new InMemoryMatchResultStore();
        var clock = new TestClock(DateTimeOffset.Parse("2026-12-31T15:59:59Z"));
        var december = LadderRules.SeasonAt(clock.GetUtcNow());
        await Win(store, clock, "dec", "alice", "bob");
        Assert.Equal("2026-12", december.Id);
        Assert.Equal(DateTimeOffset.Parse("2026-12-31T16:00:00Z"), december.EndsAtUtc);
        var archive = await store.GetStandingAsync(december.Id, "alice", default);
        Assert.Equal((1016, 1, "白银"), (archive.Rating, archive.Rank!.Value, LadderRules.Tier(archive.Rating, archive.Rank)));
        clock.Advance(TimeSpan.FromSeconds(1));

        var january = LadderRules.SeasonAt(clock.GetUtcNow());
        Assert.Equal("2027-01", january.Id);
        var fresh = await store.GetStandingAsync(january.Id, "alice", default);
        Assert.Equal(1008, fresh.Rating);
        Assert.Null(fresh.Rank);
        var page = await store.GetLadderAsync(january, 50, "alice", default);
        Assert.Empty(page.Entries);
        Assert.Null(page.Me);
        await Win(store, clock, "jan", "bob", "alice");
        Assert.Equal(992, (await store.GetMatchResultAsync("jan", default))!.Players[0].RatingChange!.Before);
        Assert.Equal(archive, await store.GetStandingAsync(december.Id, "alice", default));
    }

    [Fact]
    public async Task RepeatedAndConcurrentFinalWritesKeepOneDrawAndOneWin()
    {
        var store = new InMemoryMatchResultStore();
        var clock = new TestClock(DateTimeOffset.Parse("2026-12-01T01:00:00Z"));
        var draw = new MatchResultRecord("draw", [new("zoe", "P1", 0, false), new("bob", "P2", 0, false)],
            null, clock.GetUtcNow(), MatchModes.Ranked);
        await store.RecordFinalMatchResultAsync(draw, default);
        var tied = (await store.GetLadderAsync(LadderRules.SeasonAt(clock.GetUtcNow()), 50, null, default)).Entries;
        Assert.Equal(["bob", "zoe"], tied.Select(entry => entry.PlayerId));
        Assert.All(tied, entry => Assert.Equal((1000, 0, 0), (entry.Rating, entry.Wins, entry.Losses)));

        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(async () => await Win(store, clock, "win", "alice", "bob"))));
        await Win(store, clock, "win", "alice", "bob");
        var alice = await store.GetStandingAsync("2026-12", "alice", default);
        Assert.Equal((1016, 1, 1), (alice.Rating, alice.Games, alice.Wins));
    }

    [Theory]
    [InlineData(7, 0)]
    [InlineData(10, 10)]
    [InlineData(16, 20)]
    [InlineData(35, 30)]
    public async Task RankedQueueWidensWithElapsedTime(int wins, int matchSeconds)
    {
        var store = new InMemoryMatchResultStore();
        var clock = new TestClock(DateTimeOffset.Parse("2026-12-10T00:00:00Z"));
        for (var i = 0; i < wins; i++) await Win(store, clock, "rating-" + i, "alice", "opponent-" + i);
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var ranked = new RankedMatchmakingQueue(registry, store, clock, roomIdFactory: () => "RANKED");
        var quick = new InMemoryMatchmakingQueue(registry);
        Assert.Equal(MatchmakingStates.Queued, (await ranked.EnqueueAsync("alice", "alice-tab", default)).State);
        Assert.Equal(MatchmakingStates.Queued, (await ranked.EnqueueAsync("alice", "alice-tab", default)).State);
        Assert.Equal(MatchmakingStates.Queued, (await quick.EnqueueAsync("bob", "bob-tab", default)).State);
        Assert.Null(await ranked.MatchWaitingAsync(default));
        var result = await ranked.EnqueueAsync("bob", "bob-tab", default);
        if (matchSeconds > 0)
        {
            Assert.Equal(MatchmakingStates.Queued, result.State);
            clock.Advance(TimeSpan.FromSeconds(matchSeconds - 1));
            Assert.Null(await ranked.MatchWaitingAsync(default));
            clock.Advance(TimeSpan.FromSeconds(1));
            result = Assert.IsType<MatchmakingQueueResult>(await ranked.MatchWaitingAsync(default));
        }
        Assert.Equal(MatchmakingStates.Matched, result.State);
        Assert.Equal("RANKED", result.RoomId);
        Assert.Null(await ranked.MatchWaitingAsync(default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RankedQueueRechecksAfterWaitingForRoom(bool nextSeason)
    {
        var store = new InMemoryMatchResultStore();
        var clock = new TestClock(DateTimeOffset.Parse("2026-12-31T15:59:59Z"));
        await Win(store, clock, "earlier", "alice", "other");
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var queue = new RankedMatchmakingQueue(registry, store, clock, () => "HELD");
        await queue.EnqueueAsync("alice", "a", default);
        Task<MatchmakingQueueResult> pairing;
        using (await registry.RoomOperations.BeginAsync(default, "HELD"))
        {
            pairing = queue.EnqueueAsync("bob", "b", default).AsTask();
            Assert.False(pairing.IsCompleted);
            if (nextSeason) clock.Advance(TimeSpan.FromSeconds(1));
            else Assert.True(await store.VoidMatchAsync("earlier", "review", "admin", default));
        }
        Assert.Equal(MatchmakingStates.Queued, (await pairing).State);
        Assert.Equal(2, queue.QueuedCount);
        Assert.Null(await registry.FindAsync("HELD", default));
        Assert.Equal(MatchmakingStates.Matched, (await queue.MatchWaitingAsync(default))?.State);
        Assert.Equal(0, queue.QueuedCount);
    }

    [Fact]
    public async Task RankedQueueRecognizesRenamedOpponentEvenIfTheyHavePlayedSomeoneElse()
    {
        var store = new InMemoryMatchResultStore();
        var clock = new TestClock(DateTimeOffset.Parse("2026-12-10T00:00:00Z"));
        await Win(store, clock, "previous", "alice", "bob");
        clock.Advance(TimeSpan.FromSeconds(1));
        await Win(store, clock, "later", "bob", "someone");
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var queue = new RankedMatchmakingQueue(registry, store, clock);
        await queue.EnqueueAsync("alice", "a", default);
        await store.RenamePlayerAsync("bob", "renamed", default);
        // Keep all three queued until the worker can choose between the two candidates.
        using var hold = await registry.AccountOperations.BeginAsync(default, "alice");
        var entering = queue.EnqueueAsync("renamed", "b", default).AsTask();
        using (await registry.AccountOperations.BeginAsync(default, "renamed"))
        {
            hold.Dispose();
            Assert.Equal(MatchmakingStates.Queued, (await entering).State);
            using (await registry.AccountOperations.BeginAsync(default, "alice"))
                Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync("carol", "c", default)).State);
        }
        Assert.Equal("carol", (await queue.MatchWaitingAsync(default))?.OpponentPlayerId);
    }

    [Fact]
    public async Task RankedQueueRefreshesVoidedRatingBeforePairing()
    {
        var store = new InMemoryMatchResultStore();
        var clock = new TestClock(DateTimeOffset.Parse("2026-12-10T00:00:00Z"));
        for (var i = 0; i < 8; i++) await Win(store, clock, "win-" + i, "alice", "other-" + i);
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var queue = new RankedMatchmakingQueue(registry, store, clock);
        Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync("alice", "a", default)).State);
        Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync("bob", "b", default)).State);
        Assert.True(await store.VoidMatchAsync("win-7", "review", "admin", default));
        Assert.True(await store.VoidMatchAsync("win-6", "review", "admin", default));
        var paired = await queue.MatchWaitingAsync(default);
        Assert.Equal(MatchmakingStates.Matched, paired?.State);
        Assert.Equal("bob", paired?.OpponentPlayerId);
    }

    [Fact]
    public async Task RankedQueueRefreshesLatestOpponentAfterVoid()
    {
        var store = new InMemoryMatchResultStore();
        var clock = new TestClock(DateTimeOffset.Parse("2026-12-10T00:00:00Z"));
        await Win(store, clock, "previous", "alice", "bob");
        clock.Advance(TimeSpan.FromSeconds(1));
        await Win(store, clock, "later", "bob", "someone");
        clock.Advance(TimeSpan.FromSeconds(1));
        await Win(store, clock, "voided", "alice", "carol");
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var queue = new RankedMatchmakingQueue(registry, store, clock);
        Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync("alice", "a", default)).State);
        using (await registry.AccountOperations.BeginAsync(default, "alice"))
        {
            Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync("bob", "b", default)).State);
            using (await registry.AccountOperations.BeginAsync(default, "bob"))
                Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync("carol", "c", default)).State);
        }
        Assert.True(await store.VoidMatchAsync("voided", "review", "admin", default));
        Assert.Equal("carol", (await queue.MatchWaitingAsync(default))?.OpponentPlayerId);
    }

    [Fact]
    public async Task RankedQueueCachesNewSeasonRatingsWhilePlayersRemainQueued()
    {
        var clock = new TestClock(DateTimeOffset.Parse("2026-12-31T15:59:59Z"));
        var ladder = new CountingLadder();
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var queue = new RankedMatchmakingQueue(registry, ladder, clock);
        Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync("alice", "alice-tab", default)).State);
        Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync("bob", "bob-tab", default)).State);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(await queue.MatchWaitingAsync(default));
        Assert.Null(await queue.MatchWaitingAsync(default));
        Assert.True(queue.IsWaiting("alice"));
        Assert.True(queue.IsWaiting("bob"));
        Assert.Equal(1, ladder.Reads[("2027-01", "alice")]);
        Assert.Equal(1, ladder.Reads[("2027-01", "bob")]);

        // A 200-point gap is eligible at 20 seconds, while the old 400-point gap is not.
        clock.Advance(TimeSpan.FromSeconds(19));
        Assert.Equal(MatchmakingStates.Matched, (await queue.MatchWaitingAsync(default))?.State);
        Assert.Equal(1, ladder.Reads[("2027-01", "alice")]);
        Assert.Equal(1, ladder.Reads[("2027-01", "bob")]);
    }

    private sealed class CountingLadder : ILadderStore
    {
        public Dictionary<(string Season, string PlayerId), int> Reads { get; } = [];

        public ValueTask<LadderStanding> GetStandingAsync(string season, string playerId, CancellationToken cancellationToken)
        {
            var key = (season, playerId);
            Reads[key] = Reads.GetValueOrDefault(key) + 1;
            var rating = playerId != "alice" ? 1000 : season == "2026-12" ? 1400 : 1200;
            return ValueTask.FromResult(new LadderStanding(season, playerId, rating));
        }

        public ValueTask<IReadOnlyDictionary<string, LadderStanding>> GetStandingsAsync(
            string season, IReadOnlyList<string> playerIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<LadderDto> GetLadderAsync(
            LadderSeasonDto season, int limit, string? playerId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask SetAvatarAsync(string playerId, string? cardNo, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private static ValueTask Win(InMemoryMatchResultStore store, TimeProvider clock, string room, string winner, string loser) =>
        store.RecordFinalMatchResultAsync(new(room, [new(winner, "P1", 8, true), new(loser, "P2", 0, false)],
            winner, clock.GetUtcNow(), MatchModes.Ranked), default);
}
