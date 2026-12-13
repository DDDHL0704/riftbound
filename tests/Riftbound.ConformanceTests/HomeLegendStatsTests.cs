using Microsoft.AspNetCore.Http;
using Riftbound.Api;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class HomeLegendStatsTests
{
    private static readonly DateTimeOffset DecemberStart = new(2026, 11, 30, 16, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset JanuaryStart = new(2026, 12, 31, 16, 0, 0, TimeSpan.Zero);
    private const string FirstCard = "OGN·001/100";
    private const string SecondCard = "OGN·001/100a";

    [Fact]
    public async Task HomeLegendStatsUseRankedResultsAndBeijingMonthBoundaries()
    {
        var store = new InMemoryMatchResultStore();
        await SaveAsync(store, "before", DecemberStart.AddTicks(-1));
        await SaveAsync(store, "first", DecemberStart);
        await SaveAsync(store, "last", JanuaryStart.AddTicks(-1), FirstCard, FirstCard);
        await SaveAsync(store, "after", JanuaryStart);
        await SaveAsync(store, "missing-legend", DecemberStart, null, null);
        foreach (var mode in new[] { MatchModes.Quick, MatchModes.Friend, MatchModes.Sealed, "ai" })
            await SaveAsync(store, mode, DecemberStart, mode: mode);

        var clock = new FixedClock(JanuaryStart);
        var summary = Payload<LegendStatsDto>(await HomeEndpoints.GetLegendsAsync("2026-12", store, clock, default));
        Assert.Equal("2026-12", summary.Season);
        Assert.Equal(3, summary.TotalMatches);
        Assert.Equal([new(FirstCard, 3, 2, 2.0 / 3), new PlayerLegendDto(SecondCard, 1, 0, 0)], summary.Legends);
        var next = Payload<LegendStatsDto>(await HomeEndpoints.GetLegendsAsync(null, store, clock, default));
        Assert.Equal("2027-01", next.Season);
        Assert.Equal(1, next.TotalMatches);
        Assert.Equal([FirstCard, SecondCard], next.Legends.Select(legend => legend.LegendCardNo));
        Assert.Equal(400, ((IStatusCodeHttpResult)await HomeEndpoints.GetLegendsAsync("2026-2", store, clock, default)).StatusCode);
    }

    [Fact]
    public async Task HomeLegendMatchesIncludeBothPlayersAndCapTheRoomLimit()
    {
        var store = new InMemoryMatchResultStore();
        var clock = new FixedClock(DecemberStart);
        for (var index = 0; index < 52; index++)
            await SaveAsync(store, $"room-{index}", DecemberStart.AddMinutes(index), null, index % 2 == 0 ? FirstCard : SecondCard);

        await SaveAsync(store, "other-mode", DecemberStart.AddDays(1), mode: MatchModes.Friend);
        await SaveAsync(store, "next-month", JanuaryStart);
        var cards = new[] { FirstCard, SecondCard };
        var recent = Payload<IReadOnlyList<LegendMatchDto>>(await HomeEndpoints.GetLegendMatchesAsync(null, cards, "2", store, clock, default));
        Assert.Equal(["room-51", "room-50"], recent.Select(match => match.RoomId));
        Assert.Equal(["alice", "bob"], recent[0].Players.Select(player => player.PlayerId));
        Assert.Equal(SecondCard, recent[0].Players[1].LegendCardNo);
        Assert.Equal(FirstCard, recent[1].Players[1].LegendCardNo);
        Assert.True(recent[0].Players[0].Won);
        Assert.NotNull(recent[0].Players[0].RatingDelta);
        Assert.Equal(20, Payload<IReadOnlyList<LegendMatchDto>>(
            await HomeEndpoints.GetLegendMatchesAsync(null, cards, null, store, clock, default)).Count);
        Assert.Equal(50, Payload<IReadOnlyList<LegendMatchDto>>(
            await HomeEndpoints.GetLegendMatchesAsync(null, cards, "51", store, clock, default)).Count);
        Assert.Equal(400, ((IStatusCodeHttpResult)await HomeEndpoints.GetLegendMatchesAsync(null, [], null, store, clock, default)).StatusCode);
        Assert.Equal(400, ((IStatusCodeHttpResult)await HomeEndpoints.GetLegendMatchesAsync(null, cards, "0", store, clock, default)).StatusCode);
    }

    private static T Payload<T>(IResult result) =>
        Assert.IsAssignableFrom<T>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);

    private static ValueTask SaveAsync(IMatchResultStore store, string room, DateTimeOffset when, string? first = FirstCard,
        string? second = SecondCard, string mode = MatchModes.Ranked) =>
        store.RecordMatchResultAsync(new(room, [new("alice", "P1", 1, true, first), new("bob", "P2", 0, false, second)],
            "alice", when, mode), default);

    private sealed class FixedClock(DateTimeOffset instant) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => instant;
    }
}
