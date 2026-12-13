using Microsoft.AspNetCore.Http;
using Riftbound.Api;
using Riftbound.CardCatalog;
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

    [Fact]
    public async Task TimedOutRankedGameLossIsIncludedInHomeLegendStats()
    {
        var finishedAt = DecemberStart.AddDays(12);
        var clock = new FixedClock(finishedAt);
        var store = new InMemoryMatchResultStore();
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var deck = PreconstructedDeckCatalog.Build(catalog, OfficialDeckFormat.ChinaStandard20260724)
            .Single(item => item.Id == "lillia-lowcurve").Decklist;
        const string room = "ranked-timeout-home-stats";
        var session = new MatchSession(MatchState.Create(room),
            new CoreRuleEngine(), NoopMatchJournal.Instance, NoopMatchPlayerStore.Instance,
            MatchSessionOptions.ForRanked("alice", "bob"), clock);
        await session.EnsurePlayerAsync("alice", default);
        await session.EnsurePlayerAsync("bob", default);
        var submit = new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
            deck.MainDeck, deck.RuneDeck, deck.Battlefields);
        Assert.True((await session.SubmitDeckAsync("alice", "deck-a", submit, null, default)).Accepted);
        Assert.True((await session.SubmitDeckAsync("bob", "deck-b", submit, null, default)).Accepted);
        Assert.True((await session.ReadyAsync("alice", "ready-a", null, default)).Accepted);
        Assert.True((await session.ReadyAsync("bob", "ready-b", null, default)).Accepted);
        Assert.Equal(MatchStatuses.InProgress, session.Status);

        // The server's time-limit adjudicator records the same ranked game-loss path as tournament penalties.
        var timeout = await new MatchTournamentAdjudicationService(store, clock)
            .ApplyGameLossAsync(Assert.IsAssignableFrom<IMatchTournamentAdjudicator>(session),
                "player-clock-timeout", new TournamentGameLossDecision(1, "bob"), default);
        Assert.True(timeout.Accepted, timeout.ErrorMessage);
        var result = Assert.IsType<MatchResultRecord>(await store.GetMatchResultAsync(room, default));
        Assert.Equal(MatchModes.Ranked, result.Mode);
        Assert.Equal(finishedAt, result.FinishedAtUtc);
        Assert.All(result.Players, player => Assert.Equal(deck.LegendCardNo, player.LegendCardNo));

        var monthly = await store.GetLegendStatsAsync(LadderRules.GetSeasonWindow("2026-12")!, default);
        Assert.Equal(1, monthly.TotalMatches);
        Assert.Equal(new PlayerLegendDto(deck.LegendCardNo, 2, 1, 0.5), Assert.Single(monthly.Legends));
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
