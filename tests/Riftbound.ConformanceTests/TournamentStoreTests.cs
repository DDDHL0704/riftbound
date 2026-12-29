using System.Collections.Immutable;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class TournamentStoreTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QueuedPairIsRecheckedTogetherWhenTournamentStarts(bool ranked)
    {
        var fixture = await Fixture.Create(4);
        var sessions = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        IMatchmakingQueue queue = ranked
            ? new RankedMatchmakingQueue(sessions, new InMemoryMatchResultStore(), TimeProvider.System, tournaments: fixture.Store)
            : new InMemoryMatchmakingQueue(sessions, RoomCodeGenerator.NewRoomId, tournaments: fixture.Store);
        var entrant = fixture.Handles[0];
        var free = fixture.Organizer;
        Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync(entrant, "one", default)).State);
        await fixture.Start();
        Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync(free, "two", default)).State);
        Assert.False(queue.IsWaiting(entrant));
        Assert.True(queue.IsWaiting(free));
        Assert.Equal(ErrorCodes.PlayerBusy, (await queue.EnqueueAsync(entrant, "again", default)).ErrorCode);
        var cold = new InMemoryTournamentStore();
        await cold.CreateAsync((await fixture.Store.FindAsync(fixture.Id, default))!, default);
        Assert.Equal(entrant, Assert.Single(await cold.FindPendingPlayersAsync([free, entrant], default)));
        Assert.Equal(MatchmakingStates.Matched, (await queue.EnqueueAsync(await fixture.RegisterAccount(), "three", default)).State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TournamentStartingDuringTheRoomWaitInvalidatesThePendingSet(bool ranked)
    {
        var fixture = await Fixture.Create(4);
        var sessions = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        IMatchmakingQueue queue = ranked
            ? new RankedMatchmakingQueue(sessions, new InMemoryMatchResultStore(), TimeProvider.System, () => "HELD", tournaments: fixture.Store)
            : new InMemoryMatchmakingQueue(sessions, () => "HELD", tournaments: fixture.Store);
        var entrant = fixture.Handles[0];
        var free = await fixture.RegisterAccount();
        await queue.EnqueueAsync(entrant, "one", default);
        Task<MatchmakingQueueResult> pairing;
        using (await sessions.RoomOperations.BeginAsync(default, "HELD"))
        {
            pairing = queue.EnqueueAsync(free, "two", default).AsTask();
            Assert.False(pairing.IsCompleted);
            await fixture.Start();
        }
        Assert.Equal(MatchmakingStates.Queued, (await pairing).State);
        Assert.Null(await sessions.FindAsync("HELD", default));
        Assert.Null(await queue.MatchWaitingAsync(default));
        Assert.False(queue.IsWaiting(entrant));
        Assert.True(queue.IsWaiting(free));
    }

    [Fact]
    public async Task OneCandidateBatchReusesTheSamePendingSetUntilPairingsChange()
    {
        var fixture = await Fixture.Create(5);
        var entries = fixture.Handles.Append(fixture.Organizer).Select(handle => new MatchmakingQueueEntry(handle, null)).ToArray();
        var batch = new MatchmakingBatch<MatchmakingQueueEntry>(entries, fixture.Store);
        var registration = await batch.PendingAsync(default);
        Assert.Empty(registration!);
        Assert.Same(registration, await batch.PendingAsync(default));
        var started = await fixture.Start();
        var pending = await batch.PendingAsync(default);
        Assert.Same(pending, await batch.PendingAsync(default));
        var tables = started.Pairings.Where(p => p.SecondEntryId is not null).ToArray();
        var players = started.Entries.Where(e => tables.Any(p => p.Contains(e.Id))).Select(e => e.Handle);
        Assert.True(pending!.SetEquals(players));
        await fixture.Service.RecordResultAsync(started.Id, tables[0].Id,
            new(TournamentOutcome.Win, tables[0].FirstEntryId, FirstGameWins: 1), default);
        var remaining = await batch.PendingAsync(default);
        Assert.True(remaining!.SetEquals(started.Entries.Where(e => tables[1].Contains(e.Id)).Select(e => e.Handle)));
        var cold = new InMemoryTournamentStore();
        await cold.CreateAsync((await fixture.Store.FindAsync(started.Id, default))!, default);
        Assert.True(remaining.SetEquals(await cold.FindPendingPlayersAsync(fixture.Handles.ToArray(), default)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WaitingScanSkipsAllPendingTablesAndMatchesTheTwoFreeAccounts(bool ranked)
    {
        var fixture = await Fixture.Create(4);
        var sessions = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        IMatchmakingQueue queue = ranked
            ? new RankedMatchmakingQueue(sessions, new InMemoryMatchResultStore(), TimeProvider.System, tournaments: fixture.Store)
            : new InMemoryMatchmakingQueue(sessions, RoomCodeGenerator.NewRoomId, tournaments: fixture.Store);
        var free = await fixture.RegisterAccount();
        var handles = fixture.Handles.Append(fixture.Organizer).Append(free).ToArray();
        for (var i = 0; i < handles.Length; i++)
        {
            // Keep earlier seats busy until all six players are waiting in the same scan.
            using var held = await sessions.AccountOperations.BeginAsync(default, handles[..i]);
            Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync(handles[i], handles[i], default)).State);
        }
        await fixture.Start();
        var match = await queue.MatchWaitingAsync(default);
        Assert.NotNull(match);
        Assert.Equal(MatchmakingStates.Matched, match.State);
        Assert.True(new HashSet<string> { fixture.Organizer, free }.SetEquals([match.PlayerId, match.OpponentPlayerId!]));
        Assert.Equal(0, queue.QueuedCount);
    }

    [Theory]
    [InlineData(4, 2)]
    [InlineData(5, 3)]
    [InlineData(8, 3)]
    [InlineData(9, 4)]
    [InlineData(16, 4)]
    public async Task SwissCompletesAllRoundsWithoutAvoidableRematchesOrRepeatedByes(int count, int rounds)
    {
        var fixture = await Fixture.Create(count);
        var state = await fixture.Start();
        Assert.Equal(rounds, state.TotalRounds);
        var version = state.Version;
        var duplicate = await fixture.Start();
        Assert.Equal(version, duplicate.Version);
        Assert.Equal(state.Seed, duplicate.Seed);
        Assert.Equal(state.Pairings, duplicate.Pairings);

        var meetings = new HashSet<(Guid, Guid)>();
        var byes = new HashSet<Guid>();
        for (var round = 1; round <= rounds; round++)
        {
            Assert.Equal(round, state.CurrentRound);
            var pairings = state.Pairings.Where(pairing => pairing.Id.Round == round).ToArray();
            var entrants = pairings.SelectMany(pair => new[] { pair.FirstEntryId, pair.SecondEntryId }).OfType<Guid>();
            Assert.Equal(count, entrants.Distinct().Count());
            Assert.Equal((count + 1) / 2, pairings.Length);
            foreach (var pairing in pairings)
            {
                var first = pairing.FirstEntryId!.Value;
                if (pairing.SecondEntryId is { } second)
                {
                    Assert.True(meetings.Add(first.CompareTo(second) < 0 ? (first, second) : (second, first)));
                    state = await fixture.Service.RecordResultAsync(state.Id, pairing.Id,
                        new(TournamentOutcome.Draw, null, DrawnGames: 1), default);
                }
                else
                {
                    Assert.True(byes.Add(first));
                    var result = Assert.Single(state.Results, result => result.PairingId == pairing.Id);
                    Assert.Equal(TournamentOutcome.Bye, result.Decision.Outcome);
                    Assert.Equal(3, result.FirstPoints);
                    Assert.Equal(0, result.Decision.FirstGameWins);
                }
            }
        }

        Assert.Equal(TournamentStatus.Finished, state.Status);
        Assert.All(state.Rounds, round => Assert.NotNull(round.FinishedAt));
        var standings = TournamentService.Standings(state);
        Assert.Equal(Enumerable.Range(1, count), standings.Select(standing => standing.Place));
        Assert.All(standings, standing => Assert.Equal(rounds + (byes.Contains(standing.EntryId) ? 2 : 0), standing.Points));
        Assert.Null(await fixture.Store.FindActiveTournamentAsync(fixture.Handles[0], default));
    }

    [Theory]
    [InlineData(5, 8)]
    [InlineData(9, 16)]
    [InlineData(16, 16)]
    public async Task EliminationGivesTopSeedsByesAndAdvancesWinnersInBracketOrder(int count, int bracketSize)
    {
        var fixture = await Fixture.Create(count, TournamentFormat.SingleElimination);
        var state = await fixture.Start();
        var seeds = state.Entries.ToDictionary(entry => entry.Id, entry => entry.Seed!.Value);
        Assert.Equal(bracketSize / 2, state.Pairings.Length);
        Assert.Equal(Enumerable.Range(1, bracketSize - count),
            state.Results.Select(result => seeds[result.Decision.WinnerEntryId!.Value]).Order());
        Assert.Equal(1, state.Pairings.Single(pair => pair.Contains(state.Entries.Single(entry => entry.Seed == 1).Id)).Id.Table);
        Assert.True(state.Pairings.Single(pair => pair.Contains(state.Entries.Single(entry => entry.Seed == 2).Id)).Id.Table
            > bracketSize / 4);

        var livePair = state.Pairings.First(pair => pair.SecondEntryId is not null);
        await AssertError(TournamentError.InvalidInput, () => fixture.Service.RecordResultAsync(
            state.Id, livePair.Id, new(TournamentOutcome.Draw, null, DrawnGames: 1), default));
        for (var round = 1; round <= state.TotalRounds; round++)
        {
            var pairs = state.Pairings.Where(pair => pair.Id.Round == round).ToArray();
            foreach (var pair in pairs.Where(pair => state.Results.All(result => result.PairingId != pair.Id)))
            {
                var firstWins = seeds[pair.FirstEntryId!.Value] < seeds[pair.SecondEntryId!.Value];
                state = await fixture.Service.RecordResultAsync(state.Id, pair.Id, new(TournamentOutcome.Win,
                    firstWins ? pair.FirstEntryId : pair.SecondEntryId, FirstGameWins: firstWins ? 1 : 0,
                    SecondGameWins: firstWins ? 0 : 1), default);
            }
            if (round < state.TotalRounds)
                Assert.Equal(state.Results.Where(result => result.PairingId.Round == round)
                    .OrderBy(result => result.PairingId.Table).Select(result => result.Decision.WinnerEntryId),
                    state.Pairings.Where(pair => pair.Id.Round == round + 1)
                        .SelectMany(pair => new[] { pair.FirstEntryId, pair.SecondEntryId }));
        }
        Assert.Equal(TournamentStatus.Finished, state.Status);
        Assert.Equal(1, state.Entries.Single(entry => entry.Seed == 1).FinalPlace);
        Assert.Equal(2, state.Entries.Single(entry => entry.Seed == 2).FinalPlace);
        Assert.Equal(2, state.Entries.Count(entry => entry.FinalPlace == 3));
    }

    [Fact]
    public async Task SwissByeMinimizesTotalPointGapAfterAvoidingRematches()
    {
        var fixture = await Fixture.Create(5);
        var state = await fixture.Start();
        var seeds = state.Entries.ToDictionary(entry => entry.Id, entry => entry.Seed!.Value);
        var meetings = new HashSet<(Guid First, Guid Second)>();
        for (var round = 1; round <= 2; round++)
        {
            var pairs = state.Pairings.Where(pair => pair.Id.Round == round).ToArray();
            Assert.Equal(6 - round, seeds[Assert.Single(pairs, pair => pair.SecondEntryId is null).FirstEntryId!.Value]);
            foreach (var pair in pairs.Where(pair => pair.SecondEntryId is not null))
            {
                var first = pair.FirstEntryId!.Value;
                var second = pair.SecondEntryId!.Value;
                meetings.Add((first, second));
                meetings.Add((second, first));
                state = await fixture.Service.RecordResultAsync(state.Id, pair.Id,
                    new(TournamentOutcome.Draw, null, DrawnGames: 1), default);
            }
        }

        var thirdRound = state.Pairings.Where(pair => pair.Id.Round == 3).ToArray();
        var bye = Assert.Single(thirdRound, pair => pair.SecondEntryId is null);
        Assert.Equal(2, seeds[bye.FirstEntryId!.Value]);
        var points = TournamentService.Standings(state).ToDictionary(standing => standing.EntryId, standing => standing.Points);
        var played = thirdRound.Where(pair => pair.SecondEntryId is not null).ToArray();
        Assert.Equal(2, played.Length);
        Assert.Equal(new[] { 2, 4 }, played.Select(pair => points[pair.FirstEntryId!.Value]).Order());
        Assert.All(played, pair =>
        {
            var first = pair.FirstEntryId!.Value;
            var second = pair.SecondEntryId!.Value;
            Assert.Equal(points[first], points[second]);
            Assert.DoesNotContain((first, second), meetings);
        });
    }

    [Theory]
    [InlineData(TournamentFormat.Swiss)]
    [InlineData(TournamentFormat.SingleElimination)]
    public async Task MidRoundWithdrawalAwardsTheOpponentAndAllowsNextRound(TournamentFormat format)
    {
        var fixture = await Fixture.Create(4, format);
        var state = await fixture.Start();
        var first = state.Pairings[0];
        var other = state.Pairings[1];
        var loser = state.Entries.Single(entry => entry.Id == first.FirstEntryId);
        var withdrawn = await fixture.Service.WithdrawAsync(state.Id, loser.Handle, default);
        Assert.Equal(state.Version + 1, withdrawn.Version);
        var loss = Assert.Single(withdrawn.Results);
        Assert.Equal(first.Id, loss.PairingId);
        Assert.Equal(new TournamentDecision(TournamentOutcome.Win, first.SecondEntryId, TournamentResultReason.Withdrawal), loss.Decision);
        Assert.Equal((0, 3), (loss.FirstPoints, loss.SecondPoints));
        Assert.Equal(loss.RecordedAt, withdrawn.Entries.Single(entry => entry.Id == loser.Id).WithdrawnAt);
        Assert.Null(await fixture.Store.FindActiveTournamentAsync(loser.Handle, default));
        Assert.Equal(withdrawn.Version, (await fixture.Service.WithdrawAsync(state.Id, loser.Handle, default)).Version);

        var next = await fixture.Service.RecordResultAsync(state.Id, other.Id,
            new(TournamentOutcome.Win, other.FirstEntryId, FirstGameWins: 1), default);
        Assert.NotNull(next.Rounds[0].FinishedAt);
        Assert.Equal(2, next.CurrentRound);
        var nextPairs = next.Pairings.Where(pair => pair.Id.Round == 2);
        Assert.DoesNotContain(nextPairs, pair => pair.Contains(loser.Id));
        Assert.Contains(nextPairs, pair => pair.Contains(first.SecondEntryId!.Value));
    }

    [Fact]
    public async Task RegistrationAndCapacityAreAtomicAndWithdrawalFreesMembership()
    {
        var fixture = await Fixture.Create(3, capacity: 4);
        var other = await fixture.Service.CreateAsync(fixture.Organizer, fixture.Settings, default);
        var handle = await fixture.RegisterAccount();
        Assert.Equal(3, (await fixture.Store.FindAsync(fixture.Id, default))!.Entries.Length);
        await AssertError(TournamentError.TooFewPlayers, fixture.Start);

        async Task<TournamentError?> Enter(Guid id)
        {
            try { await fixture.Service.RegisterAsync(id, handle, null, default); return null; }
            catch (TournamentException error) { return error.Code; }
        }

        var admissions = await Task.WhenAll(Task.Run(() => Enter(fixture.Id)), Task.Run(() => Enter(other.Id)));
        Assert.Single(admissions, result => result is null);
        Assert.Single(admissions, result => result == TournamentError.AlreadyEnrolled);
        var enrolled = (await fixture.Store.FindActiveTournamentAsync(handle, default))!.Value;
        var previous = (await fixture.Store.FindAsync(enrolled, default))!;
        Assert.Equal(previous.Version, (await fixture.Service.RegisterAsync(enrolled, handle, null, default)).Version);
        await fixture.Service.WithdrawAsync(enrolled, handle, default);
        Assert.Null(await fixture.Store.FindActiveTournamentAsync(handle, default));

        var contestants = await Task.WhenAll(fixture.RegisterAccount(), fixture.RegisterAccount());
        var writes = await Task.WhenAll(contestants.Select(account => Task.Run(async () =>
        {
            try { await fixture.Service.RegisterAsync(fixture.Id, account, null, default); return (TournamentError?)null; }
            catch (TournamentException error) { return error.Code; }
        })));
        Assert.Single(writes, result => result is null);
        Assert.Single(writes, result => result == TournamentError.Full);
        await AssertError(TournamentError.NotOrganizer, () => fixture.Service.StartAsync(fixture.Id, contestants[0], default));
        Assert.Equal(TournamentStatus.Running, (await fixture.Start()).Status);
    }

    [Fact]
    public async Task NoShowKeepsSingleLoserAndDropsBothPlayersOnDoubleLoss()
    {
        var fixture = await Fixture.Create(6);
        var state = await fixture.Start();
        var first = state.Pairings[0];
        var second = state.Pairings[1];
        var third = state.Pairings[2];
        var room = new TournamentRoom(first.Id, 1, " rb-test ");
        var reserved = await fixture.Service.SaveRoomAsync(state.Id, room, default);
        Assert.Equal("RB-TEST", Assert.Single(reserved.Rooms).RoomId);
        Assert.Equal(reserved.Version, (await fixture.Service.SaveRoomAsync(state.Id, room, default)).Version);
        var savedRoom = reserved.Rooms[0];
        var openedRoom = savedRoom with { OpenedAt = DateTimeOffset.UtcNow };
        await fixture.Service.SaveRoomAsync(state.Id, openedRoom, default, expected: savedRoom);
        await AssertError(TournamentError.RoomAlreadyReserved, () => fixture.Service.SaveRoomAsync(
            state.Id, savedRoom with { FirstEnteredAt = DateTimeOffset.UtcNow }, default, expected: savedRoom));

        var noShow = new TournamentDecision(TournamentOutcome.Win, first.FirstEntryId, TournamentResultReason.NoShow,
            RoomId: "RB-TEST", EventSequence: 2);
        var result = await fixture.Service.RecordResultAsync(state.Id, first.Id, noShow, default);
        Assert.Equal(result.Version, (await fixture.Service.RecordResultAsync(state.Id, first.Id, noShow, default)).Version);
        await AssertError(TournamentError.ConflictingResult, () => fixture.Service.RecordResultAsync(
            state.Id, first.Id, noShow with { WinnerEntryId = first.SecondEntryId }, default));
        result = await fixture.Service.RecordResultAsync(state.Id, second.Id,
            new(TournamentOutcome.DoubleLoss, null, TournamentResultReason.NoShow), default);
        result = await fixture.Service.RecordResultAsync(state.Id, third.Id,
            new(TournamentOutcome.Win, third.FirstEntryId, FirstGameWins: 1), default);

        Assert.Equal(2, result.CurrentRound);
        var next = result.Pairings.Where(pair => pair.Id.Round == 2).ToArray();
        Assert.Contains(next, pair => pair.Contains(first.SecondEntryId!.Value));
        Assert.DoesNotContain(next, pair => pair.Contains(second.FirstEntryId!.Value) || pair.Contains(second.SecondEntryId!.Value));
        Assert.Equal(2, result.Entries.Count(entry => entry.WithdrawnAt is not null));
        Assert.Equal(3, result.Results.Single(item => item.PairingId == first.Id).FirstPoints);
        var doubleLoss = result.Results.Single(item => item.PairingId == second.Id);
        Assert.Equal((0, 0), (doubleLoss.FirstPoints, doubleLoss.SecondPoints));
    }

    [Fact]
    public async Task RegistrationUsesTheOwnersConstructedDeckSnapshot()
    {
        var fixture = await Fixture.Create(0, gameFormat: TournamentGameFormat.ConstructedBestOfThree);
        var handle = await fixture.RegisterAccount();
        var (official, reserve) = await GameHubJoinTests.CityDeck();
        var deck = new DeckDto("deck", "之前", official.LegendCardNo, official.ChampionCardNo, official.Battlefields,
            official.RuneDeck, official.MainDeck, reserve, official.AdditionalLegendCardNos);
        await fixture.Decks.SaveAsync(fixture.Organizer, [deck], DateTimeOffset.UtcNow, default);
        await AssertError(TournamentError.InvalidInput, () => fixture.Service.RegisterAsync(fixture.Id, handle, deck.Id, default));
        await fixture.Decks.SaveAsync(handle, [deck], DateTimeOffset.UtcNow, default);
        var state = await fixture.Service.RegisterAsync(fixture.Id, handle, deck.Id, default);
        await fixture.Decks.SaveAsync(handle, [deck with { Name = "之后" }], DateTimeOffset.UtcNow, default);
        await fixture.Decks.DeleteAsync(handle, deck.Id, default);
        var duplicate = await fixture.Service.RegisterAsync(fixture.Id, handle, deck.Id, default);
        Assert.Equal(state.Version, duplicate.Version);
        Assert.Equal("之前", Assert.Single(duplicate.Entries).Deck!.Name);
        await AssertError(TournamentError.AlreadyEnrolled, () => fixture.Service.RegisterAsync(fixture.Id, handle, "other", default));
    }

    [Fact]
    public void SwissTiebreaksUseOpponentsThenGamesThenStoredSeed()
    {
        var entries = Enumerable.Range(1, 6).Select(seed => new TournamentEntry(
            Guid.NewGuid(), "player" + seed, DateTimeOffset.UnixEpoch, null, Seed: seed)).ToImmutableArray();
        var (a, b, c, d, e, f) = (entries[0].Id, entries[1].Id, entries[2].Id, entries[3].Id, entries[4].Id, entries[5].Id);
        var pairs = new TournamentPairing[] { new(new(1, 1), a, c), new(new(1, 2), b, d), new(new(2, 1), c, e), new(new(2, 2), d, f) };
        var scores = new TournamentResult[]
        {
            Result(pairs[0], a, 2, 0), Result(pairs[1], b, 2, 0),
            Result(pairs[2], c, 2, 0), Result(pairs[3], d, 2, 0)
        };
        var state = new TournamentState(Guid.NewGuid(), "host", new("瑞士轮", TournamentFormat.Swiss,
            TournamentGameFormat.ConstructedBestOfThree, 6), DateTimeOffset.UnixEpoch, TournamentStatus.Running,
            1, 7, 3, null, entries, [], [.. pairs], [], [.. scores]);
        AssertPrecedes(state, a, b);
        // Equal match rate, game rate and opponents' match rate. d has the better game rate.
        scores[0] = Result(pairs[0], a, 2, 0, draws: 1);
        scores[1] = Result(pairs[1], b, 2, 0, draws: 1);
        scores[2] = Result(pairs[2], c, 2, 1);
        AssertPrecedes(state with { Results = [.. scores] }, b, a);

        scores[1] = Result(pairs[1], b, 2, 0);
        scores[3] = Result(pairs[3], f, 1, 2);
        AssertPrecedes(state with { Results = [.. scores] }, a, b);
        scores[3] = Result(pairs[3], d, 2, 0);
        scores[2] = Result(pairs[2], c, 2, 0);
        AssertPrecedes(state with { Results = [.. scores] }, b, a);

        static TournamentResult Result(TournamentPairing pair, Guid winner, int first, int second, int draws = 0) => new(
            pair.Id, new(TournamentOutcome.Win, winner, FirstGameWins: first, SecondGameWins: second, DrawnGames: draws),
            winner == pair.FirstEntryId ? 3 : 0, winner == pair.SecondEntryId ? 3 : 0, DateTimeOffset.UnixEpoch);
        static void AssertPrecedes(TournamentState state, Guid before, Guid after)
        {
            var standings = TournamentService.Standings(state).ToDictionary(item => item.EntryId);
            Assert.Equal(standings[before].Points, standings[after].Points);
            Assert.True(standings[before].Place < standings[after].Place);
        }
    }

    private static async Task AssertError(TournamentError code, Func<ValueTask<TournamentState>> action)
    {
        var error = await Assert.ThrowsAsync<TournamentException>(async () => await action());
        Assert.Equal(code, error.Code);
    }

    private sealed class Fixture(TournamentSettings settings)
    {
        private readonly InMemoryPlayerIdentityStore accounts = new();
        private int accountNumber;
        public InMemoryTournamentStore Store { get; } = new();
        public InMemoryAccountDeckStore Decks { get; } = new();
        public TournamentSettings Settings => settings;
        public TournamentService Service => new(Store, accounts, Decks, TimeProvider.System);
        public string Organizer { get; private set; } = "";
        public Guid Id { get; private set; }
        public List<string> Handles { get; } = [];

        public static async Task<Fixture> Create(int players, TournamentFormat format = TournamentFormat.Swiss,
            TournamentGameFormat gameFormat = TournamentGameFormat.Sealed, int capacity = 16)
        {
            var fixture = new Fixture(new("小比赛", format, gameFormat, capacity,
                gameFormat == TournamentGameFormat.Sealed ? SealedSetCatalog.Available[0].SetCode : null));
            fixture.Organizer = await fixture.RegisterAccount();
            fixture.Id = (await fixture.Service.CreateAsync(fixture.Organizer, fixture.Settings, default)).Id;
            for (var i = 0; i < players; i++)
            {
                var handle = await fixture.RegisterAccount();
                fixture.Handles.Add(handle);
                await fixture.Service.RegisterAsync(fixture.Id, handle, null, default);
            }
            return fixture;
        }

        public async Task<string> RegisterAccount()
        {
            var handle = "tour-" + Interlocked.Increment(ref accountNumber);
            Assert.Equal(PlayerIdentityStatus.Registered, await accounts.RegisterAsync(handle, "test-hash", default));
            return handle;
        }

        public ValueTask<TournamentState> Start() => Service.StartAsync(Id, Organizer, default);
    }
}
