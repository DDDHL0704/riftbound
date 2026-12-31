using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Riftbound.Api.Hubs;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed partial class GameHubJoinTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TournamentSpectatorSettingFollowsThePairingIntoANewAttemptAndRecovery(bool bestOfThree)
    {
        var journal = new TournamentRoomJournal();
        var run = await CreateTournamentRoom(bestOfThree, journal, allowSpectators: false,
            format: TournamentFormat.SingleElimination);
        var first = await RecoverTournamentRoom(run, journal);
        Assert.False(first.AllowSpectators);
        var tournaments = new TournamentService(run.Store, run.Accounts, run.Decks, TimeProvider.System);
        var replacement = new TournamentRoom(run.PairingId, 2, "RB-SECOND-ATTEMPT");
        await tournaments.SaveRoomAsync(run.TournamentId, replacement, default);
        var rooms = new TournamentRoomService(run.Store, run.Registry);
        var next = await rooms.OpenConstructedAsync(run.TournamentId, run.PairingId, replacement.Attempt, default);
        Assert.Equal(replacement.RoomId, next.RoomId);
        Assert.NotEqual(first.RoomId, next.RoomId);
        Assert.False(next.AllowSpectators);
        var restored = await RecoverTournamentRoom(run with { Session = next }, journal);
        Assert.False(restored.AllowSpectators);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TournamentRoomLocksRegistrationAndRecordsOneResultWithoutLadderPoints(bool bestOfThree)
    {
        var journal = new TournamentRoomJournal();
        var run = await CreateTournamentRoom(bestOfThree, journal);
        var session = run.Session;
        var roomId = session.RoomId;
        var results = new InMemoryMatchResultStore();
        var players = session.Players;
        var player = players[0];
        var opponent = players[1];
        var room = new TournamentRoomService(run.Store, run.Registry);
        Assert.Same(session, await room.OpenConstructedAsync(run.TournamentId, run.PairingId, 1, default));
        Assert.Equal(2, journal.Entries.Count);
        var rejected = await Assert.ThrowsAsync<MatchSessionException>(() => session.EnsurePlayerAsync("visitor", default).AsTask());
        Assert.Equal(ErrorCodes.PlayerNotInRoom, rejected.Code);
        var seed = await Assert.ThrowsAsync<MatchSessionException>(() =>
            session.SeedScenarioAsync(player, "seed", "test", null, default).AsTask());
        Assert.Equal(ErrorCodes.UnsupportedCommand, seed.Code);
        Assert.Equal(MatchModes.Tournament, session.SnapshotFor(player).Mode);
        Assert.Equal(run.Deck.MainDeck, session.SnapshotFor(player).QueuedDeck!.MainDeck);
        if (!bestOfThree)
        {
            AssertOpeningDeck(session.SnapshotFor(player), run.Deck, run.Reserve);
            Assert.Equal("READY", session.SnapshotFor(player).OpeningSetup!.Stage);
            var recovered = await RecoverTournamentRoom(run, journal);
            AssertOpeningDeck(recovered.SnapshotFor(opponent), run.Deck, run.Reserve);
            Assert.Null(MatchReplayRedactor.BuildSpectatorFrame(journal.Entries[^1]).SpectatorSnapshot.OpeningSetup);
        }
        var spectator = ResolutionResult.BuildSpectatorSnapshot(journal.Entries[^1].AuthoritativeState);
        Assert.Null(spectator.QueuedDeck);
        Assert.Null(spectator.OpeningSetup?.OwnDeck);

        var tournament = new TournamentHubRun(run, run.Registry, results);
        await tournament.Service.SweepAsync(default);
        var hubs = players.ToDictionary(handle => handle, handle => tournament.Hub(handle));
        foreach (var (handle, hub) in hubs)
            Assert.NotNull(await hub.JoinTournamentMatch(await Target(hub, run.TournamentId)));

        async Task<CommandReceiptDto> Submit(string handle, string id, GameCommand command) =>
            await hubs[handle].SubmitIntent(roomId, handle, id, CityRaw(command));

        var incoming = run.Reserve[0];
        var outgoing = run.Deck.MainDeck[1];
        var swapped = run.Deck with { MainDeck = [run.Deck.MainDeck[0], incoming, .. run.Deck.MainDeck.Skip(2)] };
        var swappedReserve = run.Reserve.Skip(1).Append(outgoing).ToArray();
        for (var game = 1; game <= (bestOfThree ? 2 : 1); game++)
        {
            if (bestOfThree)
            {
                var chooser = session.SnapshotFor(player).Series!.PlayOrderChooserPlayerId!;
                Assert.True((await Submit(chooser, $"order-{game}", new ChoosePlayOrderCommand(true))).Accepted);
                foreach (var handle in players)
                    Assert.True((await Submit(handle, $"field-{game}", new ChooseSeriesBattlefieldCommand(run.Deck.Battlefields[game - 1]))).Accepted);
            }
            if (game == 1)
            {
                var attempt = await Submit(player, "replace-registration", CityCommand(swapped, swappedReserve));
                Assert.False(attempt.Accepted);
                Assert.Equal(bestOfThree ? ErrorCodes.InvalidDeck : ErrorCodes.DeckLocked, attempt.ErrorCode);
            }
            else
            {
                Assert.False((await Submit(player, "change-pool", CityCommand(swapped, run.Reserve))).Accepted);
                Assert.True((await Submit(player, "exchange-sideboard", CityCommand(swapped, swappedReserve))).Accepted);
                Assert.Equal(run.Deck.MainDeck, session.SnapshotFor(player).QueuedDeck!.MainDeck);
                Assert.Equal(swapped.MainDeck, session.SnapshotFor(player).OpeningSetup!.OwnDeck!.MainDeck);
                Assert.Equal(run.Deck.MainDeck, session.SnapshotFor(opponent).OpeningSetup!.OwnDeck!.MainDeck);
                Assert.DoesNotContain(incoming, JsonSerializer.Serialize(
                    ResolutionResult.BuildSpectatorSnapshot(journal.Entries.Last(entry => entry.RoomId == roomId).AuthoritativeState), CityJson));
            }
            foreach (var handle in players)
                Assert.True((await Submit(handle, $"ready-{game}", new ReadyCommand())).Accepted);
            Assert.True((await Submit(opponent, $"surrender-{game}", new SurrenderCommand())).Accepted);
            if (bestOfThree && game == 1)
                Assert.Null(await results.GetMatchResultAsync(roomId, default));
        }
        var saved = Assert.IsType<MatchResultRecord>(await results.GetMatchResultAsync(roomId, default));
        Assert.Equal(player, saved.WinnerPlayerId);
        Assert.Equal(MatchModes.Tournament, saved.Mode);
        if (bestOfThree) Assert.Equal(2, Assert.Single(saved.Players, entry => entry.Won).Score);
        Assert.True((await Submit(opponent, bestOfThree ? "surrender-2" : "surrender-1", new SurrenderCommand())).Accepted);
        Assert.Equal(saved, await results.GetMatchResultAsync(roomId, default));
        Assert.Equal(1, (await results.GetPlayerMatchStatsAsync(player, default)).TotalMatches);
        Assert.Empty((await results.GetLadderAsync(LadderRules.SeasonAt(saved.FinishedAtUtc), 10, null, default)).Entries);
        await RecoverTournamentRoom(run, journal);
    }

    [Theory]
    [InlineData(false, TournamentResultReason.Withdrawal)]
    [InlineData(false, TournamentResultReason.Disconnect)]
    [InlineData(true, TournamentResultReason.Withdrawal)]
    [InlineData(true, TournamentResultReason.Disconnect)]
    public async Task TournamentForfeitIsReplayableAndOnlyCountsAfterACompletedGame(
        bool bestOfThree, TournamentResultReason forfeit)
    {
        var journal = new TournamentRoomJournal();
        var run = await CreateTournamentRoom(bestOfThree, journal);
        var session = run.Session;
        var winner = session.Players[0];
        var loser = session.Players[1];
        var results = new InMemoryMatchResultStore();
        var adjudicator = new MatchTournamentAdjudicationService(results);
        if (bestOfThree)
        {
            var chooser = session.SnapshotFor(winner).Series!.PlayOrderChooserPlayerId!;
            var order = new ChoosePlayOrderCommand(true);
            Assert.True((await session.SubmitAsync(chooser, "order", order, CityRaw(order), default)).Accepted);
            foreach (var handle in session.Players)
            {
                var field = new ChooseSeriesBattlefieldCommand(run.Deck.Battlefields[0]);
                Assert.True((await session.SubmitAsync(handle, "field", field, CityRaw(field), default)).Accepted);
                Assert.True((await session.ReadyAsync(handle, "ready", CityRaw(new ReadyCommand()), default)).Accepted);
            }
            var surrender = new SurrenderCommand();
            Assert.True((await session.SubmitAsync(winner, "surrender", surrender, CityRaw(surrender), default)).Accepted);
        }

        var decision = new TournamentGameLossDecision(bestOfThree ? 2 : 1, loser, ForfeitReason: forfeit);
        var applied = await adjudicator.ApplyGameLossAsync(Assert.IsType<MatchSession>(session), "forfeit", decision, default);
        Assert.True(applied.Accepted, applied.ErrorMessage);
        Assert.Equal(winner, applied.State.WinnerPlayerId);
        var saved = Assert.IsType<MatchResultRecord>(await results.GetMatchResultAsync(session.RoomId, default));
        Assert.Equal(TournamentGameLossDecision.ForfeitCode(forfeit), saved.FinishReason);
        Assert.Equal(bestOfThree, saved.TournamentGameCompleted);
        foreach (var handle in session.Players)
        {
            Assert.Equal(bestOfThree ? 1 : 0, await results.CountCompletedMatchesAsync(handle, default));
            Assert.Single(await results.ListMatchResultsForPlayerAsync(handle, 10, default));
        }
        Assert.Equal(0, Assert.Single(saved.Players, player => player.Won).Score);
        Assert.Equal(bestOfThree ? 1 : 0, Assert.Single(saved.Players, player => !player.Won).Score);
        var cold = await RecoverTournamentRoom(run, journal);
        var retried = await adjudicator.ApplyGameLossAsync(cold, "forfeit", decision, default);
        Assert.True(retried.IsDuplicate);
        Assert.Equal(saved, await results.GetMatchResultAsync(session.RoomId, default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TournamentPlayersClaimTheirSeatsAfterColdStartBeforeEitherPlayerEnters(bool bestOfThree)
    {
        var journal = new TournamentRoomJournal();
        var run = await CreateTournamentRoom(bestOfThree, journal);
        await new TournamentHubRun(run, run.Registry, new InMemoryMatchResultStore()).Service.SweepAsync(default);
        var matchJournal = journal.Entries.Where(entry => entry.RoomId == run.Session.RoomId).ToArray();
        var registry = await RecoverTournamentRegistry(matchJournal, journal);
        var cold = new TournamentHubRun(run, registry, new InMemoryMatchResultStore());
        var players = run.Session.Players;
        var first = cold.Hub(players[0]);
        var second = cold.Hub(players[1]);
        var target = await Target(first, run.TournamentId);

        var visitor = cold.Hub("visitor");
        Assert.Null(await visitor.JoinTournamentMatch(target));
        Assert.Null(await visitor.PreviewRoom(target.RoomId));
        Assert.Null(await first.JoinTournamentMatch(target with { RoomId = "RB-WRONG" }));
        Assert.Equal(new RoomPreviewDto(target.RoomId, "tournament", 0), await first.PreviewRoom(target.RoomId));
        Assert.Null(await registry.FindAsync(target.RoomId, default));
        await first.JoinRoom(target.RoomId, players[0]);
        Assert.False(cold.Connections.IsInRoom(players[0], target.RoomId));

        var claimed = await Task.WhenAll(first.JoinTournamentMatch(target), second.JoinTournamentMatch(target));
        Assert.Null(await visitor.PreviewRoom(target.RoomId));
        Assert.Equal(players.Order(), claimed.Select(seat => Assert.IsType<PlayerSessionDto>(seat).PlayerId).Order());
        Assert.Equal(new[] { "P1", "P2" }, claimed.Select(seat => seat!.Seat).Order());
        Assert.All(claimed, seat => Assert.False(string.IsNullOrWhiteSpace(seat!.ReconnectToken)));
        Assert.Equal(2, (await registry.FindAsync(target.RoomId, default))!.EventSequence);
        Assert.Equal(2, journal.Entries.Count(entry => entry.RoomId == target.RoomId));
        var room = (await run.Store.FindAsync(run.TournamentId, default))!.Rooms.Single(item => item.RoomId == target.RoomId);
        Assert.NotNull(room.FirstEnteredAt);
        Assert.NotNull(room.SecondEnteredAt);
        Assert.NotNull(room.PreparationDeadline);
        var otherTab = cold.Hub(players[0], "-other");
        Assert.False((await otherTab.Ready(target.RoomId, players[0], "other-tab")).Accepted);
    }

    [Theory]
    [InlineData(119, TournamentResultReason.Withdrawal)]
    [InlineData(120, TournamentResultReason.Disconnect)]
    public async Task WithdrawalBeforeNextSweepHonoursOpponentDisconnectDeadline(int seconds, TournamentResultReason reason)
    {
        var run = await CreateTournamentRoom(false, new TournamentRoomJournal());
        var results = new InMemoryMatchResultStore();
        var tournament = new TournamentHubRun(run, run.Registry, results);
        await tournament.Service.SweepAsync(default);
        var hubs = await JoinTournamentPlayers(run, tournament);
        var leaving = run.Session.Players[0];
        var absent = run.Session.Players[1];
        await hubs[absent].OnDisconnectedAsync(null);
        tournament.Clock.Advance(TimeSpan.FromSeconds(seconds));

        Assert.NotNull(await hubs[leaving].WithdrawTournament(run.TournamentId));
        await tournament.Service.SweepAsync(default);
        var state = (await run.Store.FindAsync(run.TournamentId, default))!;
        var decision = Assert.Single(state.Results, result => result.PairingId == run.PairingId).Decision;
        var winner = reason == TournamentResultReason.Disconnect ? leaving : absent;
        Assert.Equal(reason, decision.Reason);
        Assert.Equal(state.Entries.Single(entry => entry.Handle == winner).Id, decision.WinnerEntryId);
        Assert.Equal(winner, (await results.GetMatchResultAsync(run.Session.RoomId, default))!.WinnerPlayerId);
        Assert.NotNull(state.Entries.Single(entry => entry.Handle == leaving).WithdrawnAt);
        Assert.Null(state.Entries.Single(entry => entry.Handle == absent).WithdrawnAt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TournamentNoShowSettlesRoundAndSkipsRankedQualification(bool bestOfThree)
    {
        var journal = new TournamentRoomJournal();
        var run = await CreateTournamentRoom(bestOfThree, journal);
        var results = new InMemoryMatchResultStore();
        var tournament = new TournamentHubRun(run, run.Registry, results);
        var before = (await run.Store.FindAsync(run.TournamentId, default))!;
        await tournament.Service.SweepAsync(default);
        var state = (await run.Store.FindAsync(run.TournamentId, default))!;
        var single = state.Pairings[0];
        var dual = state.Pairings[1];
        var arrived = state.Entries.Single(entry => entry.Id == single.FirstEntryId);
        var hub = tournament.Hub(arrived.Handle);
        var target = await Target(hub, state.Id);
        Assert.NotNull(await hub.JoinTournamentMatch(target));
        tournament.Clock.Advance(TimeSpan.FromMinutes(10));
        var late = state.Entries.Single(entry => entry.Id == single.SecondEntryId);
        Assert.Null(await tournament.Hub(late.Handle).JoinTournamentMatch(target));
        await tournament.Service.SweepAsync(default);
        state = (await run.Store.FindAsync(run.TournamentId, default))!;
        Assert.Equal(2, state.CurrentRound);
        Assert.NotNull(state.Rounds[0].FinishedAt);
        var firstResult = Assert.Single(state.Results, result => result.PairingId == single.Id);
        Assert.Equal(TournamentOutcome.Win, firstResult.Decision.Outcome);
        Assert.Equal(arrived.Id, firstResult.Decision.WinnerEntryId);
        Assert.Equal(3, firstResult.FirstPoints);
        var secondResult = Assert.Single(state.Results, result => result.PairingId == dual.Id);
        Assert.Equal(TournamentOutcome.DoubleLoss, secondResult.Decision.Outcome);
        Assert.All(state.Entries.Where(entry => dual.Contains(entry.Id)), entry => Assert.NotNull(entry.WithdrawnAt));
        Assert.Null(state.Entries.Single(entry => entry.Id == late.Id).WithdrawnAt);
        Assert.Equal(state.Version, (await hub.GetTournament(state.Id))!.Tournament.Version);
        Assert.True((await hub.GetTournament(state.Id))!.IsRegistered);
        Assert.Equal(state.Id, Assert.Single((await hub.ListTournaments("Running", null))!.Tournaments).Id);
        Assert.True(state.Version > before.Version);
        foreach (var entrant in state.Entries)
        {
            Assert.Equal(0, await results.CountCompletedMatchesAsync(entrant.Handle, default));
            Assert.Single(await results.ListMatchResultsForPlayerAsync(entrant.Handle, 10, default));
        }

        // Rebuild a double forfeit from the journal and retry the trusted decision against a fresh result store.
        var dualRoom = state.Rooms.Single(room => room.PairingId == dual.Id);
        var entries = journal.Entries.Where(entry => entry.RoomId == dualRoom.RoomId).ToArray();
        var recovered = await RecoverTournamentRegistry(entries, journal);
        var originalFirst = state.Entries.Single(entry => entry.Id == dual.FirstEntryId).Handle;
        var cold = (MatchSession)await recovered.RequirePlayerRoomAsync(dualRoom.RoomId, originalFirst, default);
        var fallback = new InMemoryMatchResultStore();
        var verdict = await new MatchTournamentAdjudicationService(fallback).ApplyGameLossAsync(cold,
            $"deadline:NoShow:{originalFirst}:True", new(1, originalFirst, ForfeitReason: TournamentResultReason.NoShow, BothPlayers: true), default);
        Assert.True(verdict.Accepted && verdict.IsDuplicate);
        Assert.Equal(TournamentGameLossDecision.NoShowCode,
            (await fallback.GetMatchResultAsync(dualRoom.RoomId, default))!.FinishReason);
        Assert.Equal(TournamentGameLossDecision.NoShowCode, cold.GetCommittedTournamentFinish()!.FinishReason);
    }

    [Fact]
    public async Task TournamentDetailsListEntrantsInRegistrationOrderAndOmitWithdrawals()
    {
        var (store, alice, bob, created) = await CreateRegistrationAsync(allowSpectators: false);
        Assert.False(created.AllowSpectators);
        var settings = (await store.FindAsync(created.Id, default))!.Settings;
        var saved = JsonSerializer.Serialize(settings, JsonSerializerOptions.Web);
        Assert.False(JsonSerializer.Deserialize<TournamentSettings>(saved, JsonSerializerOptions.Web)!.AllowSpectators);
        var details = Assert.IsType<TournamentDetailDto>(await alice.GetTournament(created.Id));
        Assert.Empty(details.Standings);
        Assert.False(details.Tournament.AllowSpectators);
        Assert.Equal(new[] { "bob", "alice" }, details.Entrants);
        var json = JsonSerializer.SerializeToElement(details, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(new[] { "bob", "alice" }, json.GetProperty("entrants").Deserialize<string[]>());

        Assert.NotNull(await bob.WithdrawTournament(created.Id));
        var afterWithdrawal = Assert.IsType<TournamentDetailDto>(await alice.GetTournament(created.Id));
        Assert.Equal("alice", Assert.Single(afterWithdrawal.Entrants));
    }

    [Fact]
    public async Task TournamentCancellationReleasesEntrantsAndHidesOnlyTheCancelledTournament()
    {
        var (store, alice, bob, created) = await CreateRegistrationAsync();
        var before = Assert.IsType<TournamentDetailDto>(await alice.GetTournament(created.Id));
        Assert.True(before.CanCancel);
        Assert.False(before.CanStart);
        Assert.False((await bob.GetTournament(created.Id))!.CanCancel);
        Assert.Null(await bob.CancelTournament(created.Id));
        var errors = Assert.IsType<RecordingHubClients>(bob.Clients).CallerClient.Errors;
        Assert.Equal(ErrorCodes.AdminOnly, Assert.IsType<ErrorDto>(Assert.Single(errors).Payload).Code);
        Assert.Equal(before.Tournament, (await alice.GetTournament(created.Id))!.Tournament);

        var other = Assert.IsType<TournamentSummaryDto>(await bob.CreateTournament(new("另一场", "Swiss", "Constructed", 4)));
        var cancelled = Assert.IsType<TournamentSummaryDto>(await alice.CancelTournament(created.Id));
        Assert.Equal("Cancelled", cancelled.Status);
        Assert.Equal(0, cancelled.Entrants);
        Assert.Equal(before.Tournament.Version + 1, cancelled.Version);
        Assert.Equal(cancelled, await alice.CancelTournament(created.Id));
        Assert.Null(await bob.CancelTournament(created.Id));
        Assert.Equal(other, Assert.Single((await bob.ListTournaments(null, null))!.Tournaments));
        Assert.Equal(cancelled, Assert.Single((await bob.ListTournaments("Cancelled", null))!.Tournaments));
        var detail = Assert.IsType<TournamentDetailDto>(await alice.GetTournament(created.Id));
        Assert.False(detail.CanCancel);
        Assert.False(detail.CanStart);
        Assert.False(detail.IsRegistered);
        Assert.Empty(detail.Entrants);
        var state = Assert.IsType<TournamentState>(await store.FindAsync(created.Id, default));
        Assert.Empty(state.Results);
        Assert.Empty(state.Pairings);
        Assert.Equal(2, state.Entries.Length);
        foreach (var entry in state.Entries)
        {
            Assert.NotNull(entry.WithdrawnAt);
            Assert.Null(await store.FindActiveTournamentAsync(entry.Handle, default));
        }
        Assert.NotNull(await bob.RegisterTournament(other.Id, "registration"));
    }

    [Fact]
    public async Task TournamentCancellationRejectsAnAlreadyStartedTournament()
    {
        var run = await CreateTournamentRoom(false, new TournamentRoomJournal());
        var tournament = new TournamentHubRun(run, run.Registry, new InMemoryMatchResultStore());
        var organizer = tournament.Hub("alice");
        var before = Assert.IsType<TournamentDetailDto>(await organizer.GetTournament(run.TournamentId));
        Assert.False(before.CanCancel);
        Assert.Null(await organizer.CancelTournament(run.TournamentId));
        var errors = Assert.IsType<RecordingHubClients>(organizer.Clients).CallerClient.Errors;
        var error = Assert.IsType<ErrorDto>(Assert.Single(errors).Payload);
        Assert.Equal(ErrorCodes.InvalidPayload, error.Code);
        Assert.Contains("取消比赛", error.Message);
        Assert.Equal(before.Tournament, (await organizer.GetTournament(run.TournamentId))!.Tournament);
    }

    [Fact]
    public async Task TournamentListCursorIncludesAllRegistrationsAcrossPages()
    {
        var (_, alice, bob, created) = await CreateRegistrationAsync();
        var expected = new HashSet<Guid> { created.Id };
        for (var i = 0; i < 20; ++i)
            expected.Add((await alice.CreateTournament(new($"比赛 {i}", "Swiss", "Constructed", 4)))!.Id);

        var first = (await bob.ListTournaments(null, null))!;
        Assert.Equal(20, first.Tournaments.Count);
        Assert.NotNull(first.NextCursor);
        Assert.True(JsonSerializer.SerializeToElement(first, CityJson).GetProperty("hasMore").GetBoolean());
        var second = (await bob.ListTournaments(null, first.NextCursor))!;
        Assert.Single(second.Tournaments);
        Assert.Null(second.NextCursor);
        Assert.False(JsonSerializer.SerializeToElement(second, CityJson).GetProperty("hasMore").GetBoolean());
        var ordered = first.Tournaments.Concat(second.Tournaments).Select(item => item.Id);
        Assert.Equal(expected.Order(), ordered);
        Assert.Null(await bob.ListTournaments("Running", first.NextCursor));
        var end = (await bob.ListTournaments(null, second.Tournaments[0].Id))!;
        Assert.Empty(end.Tournaments);
        Assert.Null(end.NextCursor);
    }

    private static async Task<(InMemoryTournamentStore Store, GameHub Alice, GameHub Bob, TournamentSummaryDto Created)>
        CreateRegistrationAsync(bool allowSpectators = true)
    {
        var store = new InMemoryTournamentStore();
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var accounts = new InMemoryPlayerIdentityStore();
        var decks = new InMemoryAccountDeckStore();
        var tournament = new TournamentHubRun(store, registry, accounts, decks, new InMemoryMatchResultStore());
        var (deck, _) = await CityDeck();
        var saved = new DeckDto("registration", "报名卡组", deck.LegendCardNo, deck.ChampionCardNo, deck.Battlefields,
            deck.RuneDeck, deck.MainDeck, [], deck.AdditionalLegendCardNos);
        foreach (var handle in new[] { "alice", "bob" })
        {
            Assert.Equal(PlayerIdentityStatus.Registered, await accounts.RegisterAsync(handle, "test-hash", default));
            Assert.True((await decks.SaveAsync(handle, [saved], tournament.Clock.GetUtcNow(), default)).Accepted);
        }
        var alice = tournament.Hub("alice");
        var bob = tournament.Hub("bob");
        var created = Assert.IsType<TournamentSummaryDto>(
            await alice.CreateTournament(new("报名名单", "Swiss", "Constructed", 4, allowSpectators)));
        Assert.NotNull(await bob.RegisterTournament(created.Id, saved.Id));
        Assert.NotNull(await alice.RegisterTournament(created.Id, saved.Id));

        return (store, alice, bob, created);
    }

    [Fact]
    public async Task TournamentHubCompletesTwoRoundsWithPreparationTimeoutAndReconnect()
    {
        var journal = new TournamentRoomJournal();
        var run = await CreateTournamentRoom(false, journal, allowSpectators: false);
        var results = new InMemoryMatchResultStore();
        var tournament = new TournamentHubRun(run, run.Registry, results);
        var handles = new[] { "alice", "bob", "cathy", "david" };
        var hubs = handles.ToDictionary(handle => handle, handle => tournament.Hub(handle));
        var created = Assert.IsType<TournamentSummaryDto>(await hubs["alice"].CreateTournament(new("淘汰赛", "SingleElimination",
            "Constructed", 4)));
        Assert.True(created.AllowSpectators);
        Assert.Null(await hubs["bob"].RegisterTournament(created.Id, "registration"));
        Assert.Null(await hubs["bob"].StartTournament(created.Id));

        await tournament.Service.SweepAsync(default);
        var state = (await run.Store.FindAsync(run.TournamentId, default))!;
        var firstPlayers = state.Pairings.Select(pair => state.Entries.Single(entry => entry.Id == pair.FirstEntryId).Handle).ToArray();
        foreach (var (handle, hub) in hubs)
            Assert.NotNull(await hub.JoinTournamentMatch(await Target(hub, state.Id)));
        var ready = firstPlayers[0];
        var deadlineMatch = await Target(hubs[ready], state.Id);
        Assert.True((await hubs[ready].Ready(deadlineMatch.RoomId, ready, "ready-before-timeout")).Accepted);

        var rejoining = firstPlayers[1];
        var reconnectMatch = await Target(hubs[rejoining], state.Id);
        var seat = Assert.IsType<PlayerSessionDto>(await hubs[rejoining].JoinTournamentMatch(reconnectMatch));
        tournament.Connections.Disconnect(rejoining);
        await tournament.Service.SweepAsync(default);
        var interrupted = (await run.Store.FindAsync(state.Id, default))!.Rooms.Single(room => room.RoomId == reconnectMatch.RoomId);
        Assert.NotNull(interrupted.FirstDisconnectDeadline);
        tournament.Clock.Advance(TimeSpan.FromMinutes(1));
        const string waiting = "RB-TOURNAMENT-WAIT";
        await run.Registry.GetOrCreatePlayerRoomAsync(waiting, default);
        await tournament.Hub(rejoining, "-other-page").JoinRoom(waiting, rejoining);
        Assert.True(tournament.Connections.IsInRoom(rejoining, waiting));
        hubs[rejoining] = tournament.Hub(rejoining, "-reconnected");
        await hubs[rejoining].Reconnect(reconnectMatch.RoomId, rejoining, seat.ReconnectToken);
        Assert.True(tournament.Connections.IsInRoom(rejoining, reconnectMatch.RoomId));
        Assert.Null(await run.Registry.FindAsync(waiting, default));

        async Task Play(TournamentState current, TournamentPairing pairing)
        {
            var first = current.Entries.Single(entry => entry.Id == pairing.FirstEntryId).Handle;
            var second = current.Entries.Single(entry => entry.Id == pairing.SecondEntryId).Handle;
            var target = await Target(hubs[first], current.Id);
            Assert.False((await run.Registry.FindAsync(target.RoomId, default))!.AllowSpectators);
            if (!tournament.Connections.IsInRoom(first, target.RoomId))
                Assert.NotNull(await hubs[first].JoinTournamentMatch(target));
            if (!tournament.Connections.IsInRoom(second, target.RoomId))
                Assert.NotNull(await hubs[second].JoinTournamentMatch(target));
            Assert.True((await hubs[first].Ready(target.RoomId, first, "ready")).Accepted);
            Assert.True((await hubs[second].Ready(target.RoomId, second, "ready")).Accepted);
            Assert.True((await hubs[second].SubmitIntent(target.RoomId, second, "surrender", CityRaw(new SurrenderCommand()))).Accepted);
        }

        await Play(state, state.Pairings[1]);
        var resultSeat = FirstSeat(hubs[rejoining]);
        await hubs[rejoining].OnDisconnectedAsync(null);
        const string afterMatch = "RB-WAIT-AFTER-MATCH";
        await run.Registry.GetOrCreatePlayerRoomAsync(afterMatch, default);
        await tournament.Hub(rejoining, "-phone").JoinRoom(afterMatch, rejoining);
        hubs[rejoining] = tournament.Hub(rejoining, "-results");
        await hubs[rejoining].Reconnect(reconnectMatch.RoomId, rejoining, resultSeat.ReconnectToken);
        Assert.True(tournament.Connections.IsConnectionInRoom(rejoining + "-results", reconnectMatch.RoomId));
        Assert.True(tournament.Connections.IsConnectionInRoom(rejoining + "-phone", afterMatch));

        tournament.Clock.Advance(TimeSpan.FromMinutes(9));
        await tournament.Service.SweepAsync(default);
        state = (await run.Store.FindAsync(state.Id, default))!;
        Assert.Equal(2, state.CurrentRound);
        var timeout = Assert.Single(state.Results, result => result.Decision.Reason == TournamentResultReason.NoShow);
        Assert.Equal(state.Pairings[0].FirstEntryId, timeout.Decision.WinnerEntryId);
        Assert.All(state.Rooms.Where(room => room.PairingId.Round == 2), room => Assert.NotNull(room.OpenedAt));
        foreach (var pair in state.Pairings.Where(pair => pair.Id.Round == 2))
            await Play(state, pair);
        state = (await run.Store.FindAsync(state.Id, default))!;
        Assert.Equal(TournamentStatus.Finished, state.Status);
        Assert.All(state.Entries, entry => Assert.NotNull(entry.FinalPlace));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TournamentFirstGamePreparationPenalizesOnlyPlayersWithPendingActions(bool bothUnready)
    {
        var journal = new TournamentRoomJournal();
        var run = await CreateTournamentRoom(true, journal);
        var tournament = new TournamentHubRun(run, run.Registry, new InMemoryMatchResultStore());
        await tournament.Service.SweepAsync(default);
        var hubs = await JoinTournamentPlayers(run, tournament);
        var chooser = run.Session.SnapshotFor(run.Session.Players[0]).Series!.PlayOrderChooserPlayerId!;
        var other = run.Session.Players.Single(player => player != chooser);
        if (bothUnready)
        {
            Assert.True((await hubs[chooser].SubmitIntent(run.Session.RoomId, chooser, "order",
                CityRaw(new ChoosePlayOrderCommand(true)))).Accepted);
            foreach (var player in run.Session.Players)
                Assert.True((await hubs[player].SubmitIntent(run.Session.RoomId, player, "battlefield",
                    CityRaw(new ChooseSeriesBattlefieldCommand(run.Deck.Battlefields[0])))).Accepted);
        }

        tournament.Clock.Advance(TimeSpan.FromMinutes(10));
        await tournament.Service.SweepAsync(default);
        var state = (await run.Store.FindAsync(run.TournamentId, default))!;
        var result = Assert.Single(state.Results, result => result.PairingId == run.PairingId);
        Assert.Equal(TournamentResultReason.NoShow, result.Decision.Reason);
        var opponent = state.Entries.Single(entry => entry.Handle == other);
        Assert.Equal(bothUnready ? TournamentOutcome.DoubleLoss : TournamentOutcome.Win, result.Decision.Outcome);
        Assert.Equal(bothUnready ? (Guid?)null : opponent.Id, result.Decision.WinnerEntryId);
        Assert.Equal(bothUnready, opponent.WithdrawnAt is not null);
    }

    [Theory]
    [InlineData(0, 200)]
    [InlineData(1, 200)]
    [InlineData(0, -200)]
    [InlineData(1, 0)]
    public async Task TournamentSweepRespectsTheEarlierPreparationOrDisconnectDeadline(int seat, int offsetMs)
    {
        var run = await CreateTournamentRoom(false, new TournamentRoomJournal());
        var tournament = new TournamentHubRun(run, run.Registry, new InMemoryMatchResultStore());
        await tournament.Service.SweepAsync(default);
        var hubs = await JoinTournamentPlayers(run, tournament);
        var players = run.Session.Players;
        var ready = players[seat];
        Assert.True((await hubs[ready].Ready(run.Session.RoomId, ready, "ready")).Accepted);

        // The ready player drops close enough to minute eight for both
        // deadlines to land inside the same one-second sweep interval.
        tournament.Clock.Advance(TimeSpan.FromMinutes(8) + TimeSpan.FromMilliseconds(offsetMs));
        await hubs[ready].OnDisconnectedAsync(null);
        tournament.Clock.Advance(TimeSpan.FromMinutes(2) + TimeSpan.FromMilliseconds(500));
        await tournament.Service.SweepAsync(default);

        var state = (await run.Store.FindAsync(run.TournamentId, default))!;
        var result = Assert.Single(state.Results, item => item.PairingId == run.PairingId);
        var winner = offsetMs > 0 ? ready : players[1 - seat];
        Assert.Equal(offsetMs > 0 ? TournamentResultReason.NoShow : TournamentResultReason.Disconnect, result.Decision.Reason);
        Assert.Equal(state.Entries.Single(entry => entry.Handle == winner).Id, result.Decision.WinnerEntryId);
    }

    private static async Task<string> StartTournamentSeriesGame(TournamentRoomRun run,
        Dictionary<string, GameHub> hubs, int game)
    {
        var roomId = run.Session.RoomId;
        var players = run.Session.Players;
        var chooser = run.Session.SnapshotFor(players[0]).Series!.PlayOrderChooserPlayerId!;
        Assert.True((await hubs[chooser].SubmitIntent(roomId, chooser, $"order-{game}",
            CityRaw(new ChoosePlayOrderCommand(true)))).Accepted);
        foreach (var player in players)
            Assert.True((await hubs[player].SubmitIntent(roomId, player, $"field-{game}",
                CityRaw(new ChooseSeriesBattlefieldCommand(run.Deck.Battlefields[game - 1])))).Accepted);
        foreach (var player in players)
            Assert.True((await hubs[player].Ready(roomId, player, $"ready-{game}")).Accepted);
        return chooser;
    }

    [Fact]
    public async Task TournamentDetailsShowTheEarlierPreparationDeadlineBetweenGames()
    {
        var clock = new TournamentTestClock();
        var run = await CreateTournamentRoom(true, new TournamentRoomJournal(), clock);
        var tournament = new TournamentHubRun(run, run.Registry, new InMemoryMatchResultStore(), clock);
        await tournament.Service.SweepAsync(default);
        var hubs = await JoinTournamentPlayers(run, tournament);
        var player = run.Session.Players[0];
        var hub = hubs[player];
        await StartTournamentSeriesGame(run, hubs, 1);
        Assert.True((await hub.SubmitIntent(run.Session.RoomId, player, "surrender-1",
            CityRaw(new SurrenderCommand()))).Accepted);
        await tournament.Service.SweepAsync(default);

        // Leave with one minute to prepare and two minutes to reconnect.
        var preparation = clock.GetUtcNow().AddMinutes(10);
        clock.Advance(TimeSpan.FromMinutes(9));
        await hub.LeaveRoom();
        var pending = (await hub.GetTournament(run.TournamentId))!.MyMatch!;
        Assert.False(pending.HasStarted);
        Assert.Equal(preparation, pending.PreparationDeadline);
        Assert.Equal(clock.GetUtcNow().AddMinutes(2), pending.DisconnectDeadline);
        Assert.True(pending.PreparationDeadline < pending.DisconnectDeadline);

        Assert.NotNull(await hub.JoinTournamentMatch(await Target(hub, run.TournamentId)));
        await StartTournamentSeriesGame(run, hubs, 2);
        var playing = (await hub.GetTournament(run.TournamentId))!.MyMatch!;
        Assert.True(playing.HasStarted);
        Assert.Null(playing.DisconnectDeadline);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task TournamentBetweenGamesPreparationGetsTenMinutesAndSurvivesRecovery(int nextGame)
    {
        var clock = new TournamentTestClock();
        var journal = new TournamentRoomJournal();
        var deck = FullGameEndToEndTests.ConstructedSeriesDeck(await OfficialCardCatalog.LoadRuntimeAsync(),
            "OGN·263/298", "OGN·121/298") with { RuneDeck = Enumerable.Repeat("OGN·089/298", 12).ToArray() };
        var run = await CreateTournamentRoom(true, journal, clock, registration: deck);
        var results = new InMemoryMatchResultStore();
        var tournament = new TournamentHubRun(run, run.Registry, results, clock);
        await tournament.Service.SweepAsync(default);
        var hubs = await JoinTournamentPlayers(run, tournament);
        var roomId = run.Session.RoomId;
        var players = run.Session.Players;
        for (var game = 1; game < nextGame; game++)
        {
            var chooser = await StartTournamentSeriesGame(run, hubs, game);
            if (nextGame == 2)
            {
                // Spend power on turn one, the same turn number as the unopened game after surrender.
                await Play(chooser, "keep-first", new MulliganCommand([]));
                await Play(players.Single(player => player != chooser), "keep-second", new MulliganCommand([]));
                var opening = journal.Entries.Last(e => e.RoomId == roomId).AuthoritativeState;
                var zones = opening.PlayerZones[chooser];
                var runes = zones.Base.Where(id => opening.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).Take(2).ToArray();
                await Play(chooser, "tap", new TapRuneCommand(runes[0], runes));
                await Play(chooser, "recycle", new RecycleRuneCommand(runes[0]));
                await Play(chooser, "champion", new PlayCardCommand(Assert.Single(zones.ChampionZone), deck.ChampionCardNo, [], Destination: "BASE"));
                Assert.Equal(1, journal.Entries.Last(e => e.RoomId == roomId).AuthoritativeState.RunePools[chooser].PaidPowerThisTurn);

                async Task Play(string player, string id, GameCommand command)
                {
                    var result = await run.Session.SubmitAsync(player, id, command, CityRaw(command), default);
                    Assert.True(result.Accepted, result.ErrorMessage);
                }
            }
            // The previous preparation deadline expires while this game is in progress.
            clock.Advance(TimeSpan.FromMinutes(12));
            var loser = players[game - 1];
            var surrender = new SurrenderCommand();
            // Commit the game result before the background service can update the room timer.
            Assert.True((await run.Session.SubmitAsync(loser, $"surrender-{game}", surrender, CityRaw(surrender), default)).Accepted);
            Assert.False((await hubs[loser].GetTournament(run.TournamentId))!.MyMatch!.HasStarted);
        }

        var due = clock.GetUtcNow() + TimeSpan.FromMinutes(10);
        clock.Advance(TimeSpan.FromMinutes(9));
        var entries = journal.Entries.Where(entry => entry.RoomId == roomId).ToArray();
        var coldRegistry = await RecoverTournamentRegistry(entries, journal, clock);
        var cold = new TournamentHubRun(run, coldRegistry, results, clock);
        hubs = await JoinTournamentPlayers(run, cold);
        await cold.Service.SweepAsync(default);
        var state = (await run.Store.FindAsync(run.TournamentId, default))!;
        Assert.DoesNotContain(state.Results, result => result.PairingId == run.PairingId);
        var room = Assert.Single(state.Rooms, room => room.RoomId == roomId);
        Assert.Equal(due, room.PreparationDeadline);
        Assert.Equal(nextGame, room.PreparationGameNumber);

        var restored = (await coldRegistry.FindAsync(roomId, default))!;
        var pending = restored.SnapshotFor(players[0]).Series!.PlayOrderChooserPlayerId!;
        var waiting = players.Single(player => player != pending);
        if (nextGame == 3)
        {
            Assert.True((await hubs[pending].SubmitIntent(roomId, pending, "order-3",
                CityRaw(new ChoosePlayOrderCommand(true)))).Accepted);
            Assert.True((await hubs[waiting].SubmitIntent(roomId, waiting, "field-3",
                CityRaw(new ChooseSeriesBattlefieldCommand(run.Deck.Battlefields[2])))).Accepted);
        }

        clock.Advance(TimeSpan.FromMinutes(1));
        await cold.Service.SweepAsync(default);
        state = (await run.Store.FindAsync(run.TournamentId, default))!;
        var result = Assert.Single(state.Results, result => result.PairingId == run.PairingId);
        var winner = state.Entries.Single(entry => entry.Handle == waiting);
        Assert.Equal(TournamentOutcome.Win, result.Decision.Outcome);
        Assert.Equal(TournamentResultReason.NoShow, result.Decision.Reason);
        Assert.Equal(winner.Id, result.Decision.WinnerEntryId);
        Assert.Null(winner.WithdrawnAt);
        Assert.Equal(nextGame - 1, result.Decision.FirstGameWins + result.Decision.SecondGameWins);
        var terminal = journal.Entries.Where(entry => entry.RoomId == roomId).ToArray();
        Assert.False(terminal[^1].AuthoritativeState.SeriesState!.Games[^1].Started);
        var restarted = await RecoverTournamentRegistry(terminal, journal, clock);
        var finished = await restarted.RequirePlayerRoomAsync(roomId, pending, default);
        Assert.Equal(MatchStatuses.Finished, finished.Status);
        Assert.Equal(terminal[^1].CompletedEventSequence, finished.EventSequence);
        foreach (var player in players)
            Assert.Equal(1, await results.CountCompletedMatchesAsync(player, default));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TournamentFirstVisitWithoutCommittedArrivalStillHasTheFullArrivalWindow(bool first)
    {
        var journal = new TournamentRoomJournal();
        var run = await CreateTournamentRoom(false, journal);
        var tournament = new TournamentHubRun(run, run.Registry, new InMemoryMatchResultStore());
        await tournament.Service.SweepAsync(default);
        // Session.Players sorts handles, but arrival times belong to the pairing's seats.
        var before = (await run.Store.FindAsync(run.TournamentId, default))!;
        var pairing = Assert.Single(before.Pairings, item => item.Id == run.PairingId);
        var entryId = first ? pairing.FirstEntryId : pairing.SecondEntryId;
        var player = before.Entries.Single(entry => entry.Id == entryId).Handle;
        var hub = tournament.Hub(player);
        var target = await Target(hub, run.TournamentId);
        // Entry and rollback are real presence operations. No arrival has committed yet.
        Assert.True(tournament.Connections.TryEnterRoom(player, player, target.RoomId, TimeSpan.FromMinutes(2)));
        Assert.True(tournament.Connections.LeaveRoom(player, target.RoomId));
        tournament.Clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal(target, await Target(hub, run.TournamentId));
        Assert.NotNull(await hub.JoinTournamentMatch(target));
        await tournament.Service.SweepAsync(default);
        var table = (await run.Store.FindAsync(run.TournamentId, default))!.Rooms.Single(r => r.RoomId == target.RoomId);
        Assert.Equal(tournament.Clock.GetUtcNow(), first ? table.FirstEnteredAt : table.SecondEnteredAt);
        Assert.Null(first ? table.SecondEnteredAt : table.FirstEnteredAt);
        Assert.Null(first ? table.FirstDisconnectDeadline : table.SecondDisconnectDeadline);
        var cold = await RecoverTournamentRoom(run, journal);
        Assert.Equal(player, cold.TournamentProgress().Players[first ? 0 : 1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TournamentDetailsShowOnlyMyCurrentDisconnectGrace(bool closePage)
    {
        var run = await CreateTournamentRoom(false, new TournamentRoomJournal());
        var tournament = new TournamentHubRun(run, run.Registry, new InMemoryMatchResultStore());
        await tournament.Service.SweepAsync(default);
        var hubs = await JoinTournamentPlayers(run, tournament);
        var player = run.Session.Players[0];
        var opponent = hubs[run.Session.Players[1]];
        async Task<JsonElement> MyMatch(GameHub hub) =>
            JsonSerializer.SerializeToElement(await hub.GetTournament(run.TournamentId), JsonSerializerOptions.Web)
                .GetProperty("myMatch");

        Assert.False((await MyMatch(opponent)).GetProperty("hasStarted").GetBoolean());
        foreach (var (handle, hub) in hubs)
            Assert.True((await hub.Ready(run.Session.RoomId, handle, "ready")).Accepted);
        var lobby = tournament.Hub(player, "-lobby");
        Assert.False((await MyMatch(lobby)).TryGetProperty("disconnectDeadline", out _));
        if (closePage) await hubs[player].OnDisconnectedAsync(null);
        else await hubs[player].LeaveRoom();

        // The first read precedes the sweep. Neither reading nor persisting may restart the grace.
        var deadline = tournament.Clock.GetUtcNow().AddMinutes(2);
        var mine = await MyMatch(lobby);
        Assert.True(mine.GetProperty("hasStarted").GetBoolean());
        Assert.Equal(deadline, mine.GetProperty("disconnectDeadline").GetDateTimeOffset());
        Assert.False((await MyMatch(opponent)).TryGetProperty("disconnectDeadline", out _));
        tournament.Clock.Advance(TimeSpan.FromMinutes(1));
        await tournament.Service.SweepAsync(default);
        Assert.Equal(deadline, (await MyMatch(lobby)).GetProperty("disconnectDeadline").GetDateTimeOffset());
        Assert.NotNull(await lobby.JoinTournamentMatch(await Target(lobby, run.TournamentId)));
        Assert.False((await MyMatch(lobby)).TryGetProperty("disconnectDeadline", out _));
    }

    [Fact]
    public async Task TournamentConnectedPlayerCanEnterWhileOpponentsDisconnectAwaitsSettlement()
    {
        var journal = new TournamentRoomJournal();
        var run = await CreateTournamentRoom(false, journal);
        var tournament = new TournamentHubRun(run, run.Registry, new InMemoryMatchResultStore());
        await tournament.Service.SweepAsync(default);
        var hubs = await JoinTournamentPlayers(run, tournament);
        var player = run.Session.Players[0];
        var other = run.Session.Players[1];
        await hubs[other].OnDisconnectedAsync(null);
        tournament.Clock.Advance(TimeSpan.FromMinutes(2));
        var tab = tournament.Hub(player, "-new");
        Assert.NotNull(await tab.JoinTournamentMatch(await Target(tab, run.TournamentId)));
        Assert.Null((await tournament.Hub(other, "-late").GetTournament(run.TournamentId))!.MyMatch);
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tournament.Seat = new RecordingGameClient(forwardSnapshot: _ => blocked.Task);
        var updated = new TaskCompletionSource<TournamentSummaryDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        tournament.Accounts.OnTournamentUpdated = message => updated.TrySetResult(message.Tournament);
        var sweep = tournament.Service.SweepAsync(default);
        try
        {
            var summary = await updated.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotEmpty(tournament.Seat.Snapshots);
            Assert.False(sweep.IsCompleted);
            foreach (var page in new[] { tab, tournament.Hub(other, "-return") })
            {
                var detail = (await page.GetTournament(run.TournamentId))!;
                Assert.Null(detail.MyMatch);
                var table = Assert.Single(detail.Pairings, p => p.RoomId == run.Session.RoomId);
                Assert.Equal("Win", table.Outcome);
                Assert.Equal("Disconnect", table.Reason);
                Assert.Equal(player, table.Winner);
                Assert.Equal(summary, detail.Tournament);
            }
        }
        finally
        {
            blocked.TrySetResult();
            await sweep;
        }
        var state = (await run.Store.FindAsync(run.TournamentId, default))!;
        var result = Assert.Single(state.Results, item => item.PairingId == run.PairingId);
        Assert.Equal(TournamentResultReason.Disconnect, result.Decision.Reason);
        Assert.Equal(state.Entries.Single(e => e.Handle == player).Id, result.Decision.WinnerEntryId);
        await RecoverTournamentRoom(run, journal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TournamentFirstArrivalDisconnectGraceRunsBeforeTheOtherSeatArrives(bool connectionOnly)
    {
        var journal = new TournamentRoomJournal();
        var run = await CreateTournamentRoom(false, journal);
        var tournament = new TournamentHubRun(run, run.Registry, new InMemoryMatchResultStore());
        await tournament.Service.SweepAsync(default);
        // Exercise the second seat arriving ahead of the first.
        var before = (await run.Store.FindAsync(run.TournamentId, default))!;
        var pairing = Assert.Single(before.Pairings, item => item.Id == run.PairingId);
        var earlyPlayer = before.Entries.Single(entry => entry.Id == pairing.SecondEntryId).Handle;
        var latePlayer = before.Entries.Single(entry => entry.Id == pairing.FirstEntryId).Handle;
        var early = tournament.Hub(earlyPlayer);
        var late = tournament.Hub(latePlayer);
        var target = await Target(early, run.TournamentId);
        Assert.NotNull(await early.JoinTournamentMatch(target));
        tournament.Clock.Advance(TimeSpan.FromMinutes(1));
        if (connectionOnly) await early.LeaveRoomConnection();
        else await early.OnDisconnectedAsync(null);

        var deadline = tournament.Clock.GetUtcNow() + TimeSpan.FromMinutes(2);
        tournament.Clock.Advance(TimeSpan.FromMinutes(3));
        // The worker has not looked at this table since either seat arrived.
        Assert.Null((await tournament.Hub(earlyPlayer, "-again").GetTournament(run.TournamentId))!.MyMatch);
        Assert.NotNull((await late.GetTournament(run.TournamentId))!.MyMatch);
        Assert.NotNull(await late.JoinTournamentMatch(target));
        await tournament.Service.SweepAsync(default);

        var final = (await run.Store.FindAsync(run.TournamentId, default))!;
        var result = Assert.Single(final.Results, item => item.PairingId == run.PairingId);
        Assert.Equal(TournamentResultReason.Disconnect, result.Decision.Reason);
        Assert.Equal(pairing.FirstEntryId, result.Decision.WinnerEntryId);
        var room = Assert.Single(final.Rooms, item => item.RoomId == target.RoomId);
        Assert.Equal(deadline, room.SecondDisconnectDeadline);
        Assert.Null(room.FirstDisconnectDeadline);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task TournamentReconnectAfterDeadlinePreservesOriginalToken(bool coldStart, bool bothArrived)
    {
        var journal = new TournamentRoomJournal();
        var run = await CreateTournamentRoom(false, journal);
        var results = new InMemoryMatchResultStore();
        var tournament = new TournamentHubRun(run, run.Registry, results);
        await tournament.Service.SweepAsync(default);
        var player = run.Session.Players[0];
        var other = run.Session.Players[1];
        var old = tournament.Hub(player);
        var target = await Target(old, run.TournamentId);
        var seat = Assert.IsType<PlayerSessionDto>(await old.JoinTournamentMatch(target));
        if (bothArrived)
            Assert.NotNull(await tournament.Hub(other).JoinTournamentMatch(target));
        await old.OnDisconnectedAsync(null);
        await tournament.Service.SweepAsync(default);

        var players = new CityPlayers();
        var originalHash = ReconnectTokenHasher.Hash(seat.ReconnectToken);
        IMatchSessionRegistry registry = run.Registry;
        if (coldStart)
        {
            await players.SavePlayerSessionAsync(target.RoomId, player, seat.Seat, originalHash, default);
            var entries = journal.Entries.Where(entry => entry.RoomId == target.RoomId).ToArray();
            registry = await RecoverTournamentRegistry(entries, journal, tournament.Clock, players);
            tournament = new TournamentHubRun(run, registry, results, tournament.Clock);
        }

        var reconnecting = tournament.Hub(player, "-reconnect");
        var pending = Assert.IsType<TournamentMatchTargetDto>((await reconnecting.GetTournament(run.TournamentId))!.MyMatch);
        Assert.Equal(tournament.Clock.GetUtcNow().AddMinutes(2), pending.DisconnectDeadline);
        if (coldStart) Assert.Null(pending.HasStarted);
        tournament.Clock.Advance(TimeSpan.FromMinutes(2));
        var before = (await run.Store.FindAsync(run.TournamentId, default))!;
        Assert.DoesNotContain(before.Results, result => result.PairingId == run.PairingId);
        Assert.Null((await reconnecting.GetTournament(run.TournamentId))!.MyMatch);
        var caller = Assert.IsType<RecordingHubClients>(reconnecting.Clients).CallerClient;
        const string previousRoomId = "RB-PRIOR-ROOM";
        if (!coldStart)
        {
            await registry.GetOrCreatePlayerRoomAsync(previousRoomId, default);
            await reconnecting.JoinRoom(previousRoomId, player);
            Assert.Single(caller.JoinedMessages);
        }

        await reconnecting.Reconnect(target.RoomId, player, seat.ReconnectToken);
        var error = Assert.IsType<ErrorDto>(Assert.Single(caller.Errors).Payload);
        Assert.Equal(ErrorCodes.PhaseNotAllowed, error.Code);
        Assert.DoesNotContain(caller.JoinedMessages, message => message.RoomId == target.RoomId);
        Assert.Equal(before.Version, (await run.Store.FindAsync(run.TournamentId, default))!.Version);
        Assert.False(tournament.Connections.IsInRoom(player, target.RoomId));
        if (coldStart)
        {
            Assert.True(await players.HasReconnectTokenHashAsync(target.RoomId, player, originalHash, default));
            Assert.Null(await registry.FindAsync(target.RoomId, default));
        }
        else
        {
            Assert.Equal(seat, run.Session.ReconnectPlayer(player, seat.ReconnectToken));
            Assert.True(tournament.Connections.IsInRoom(player, previousRoomId));
            Assert.NotNull(await registry.FindAsync(previousRoomId, default));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TournamentRegistrationAndRenameShareAccountUntilEntryIsCommitted(bool registerFirst)
    {
        var journal = new TournamentRoomJournal();
        var fixture = new SocialLobbyFixture(journal);
        fixture.EnableTournaments();
        var (admin, _) = await fixture.Register("admin");
        Assert.True((await admin.SignIn("admin", SocialLobbyFixture.Key)).Authenticated);
        var (alice, _) = await fixture.Register("alice");
        var deck = await SaveLegalDeck(alice);
        var id = (await admin.CreateTournament(new("报名与改名", "Swiss", "Constructed", 4)))!.Id;

        Task<TournamentSummaryDto?> registration;
        Task<PasswordChangeResult> rename;
        // Hold the same real reservation so both requests arrive before either can edit the account.
        using (await fixture.Sessions.AccountOperations.BeginAsync(default, "alice"))
        {
            if (registerFirst)
            {
                registration = alice.RegisterTournament(id, deck.Id);
                rename = admin.AdminRename("alice", "zara");
            }
            else
            {
                rename = admin.AdminRename("alice", "zara");
                registration = alice.RegisterTournament(id, deck.Id);
            }
            Assert.False(registration.IsCompleted);
            Assert.False(rename.IsCompleted);
        }
        Assert.True((await rename.WaitAsync(HangLimit)).Accepted);
        Assert.Equal(registerFirst, await registration.WaitAsync(HangLimit) is not null);
        var (renamed, _, _) = fixture.Connect("new-tab");
        Assert.True((await renamed.SignIn("zara", SocialLobbyFixture.Key)).Authenticated);
        var details = (await renamed.GetTournament(id))!;
        Assert.Equal(registerFirst, details.IsRegistered);
        Assert.DoesNotContain("alice", details.Entrants);
        if (!registerFirst) Assert.NotNull(await renamed.RegisterTournament(id, deck.Id));
        Assert.Equal("zara", Assert.Single((await admin.GetTournament(id))!.Entrants));

        foreach (var name in new[] { "bob", "carol", "david" })
        {
            var (other, _) = await fixture.Register(name);
            Assert.NotNull(await other.RegisterTournament(id, (await SaveLegalDeck(other)).Id));
        }
        Assert.NotNull(await admin.StartTournament(id));
        var target = await Target(renamed, id);
        Assert.NotNull(await renamed.JoinTournamentMatch(target));
        var entries = journal.Entries.Where(entry => entry.RoomId == target.RoomId).ToArray();
        var cold = await RecoverTournamentRegistry(entries, journal);
        var room = await cold.RequirePlayerRoomAsync(target.RoomId, "zara", default);
        Assert.DoesNotContain("alice", room.Players);
        Assert.Equal(deck.MainDeck, room.SnapshotFor("zara").QueuedDeck!.MainDeck);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task TournamentRoundCommitAndMatchmakingSeatAreExclusive(bool ranked, bool advance)
    {
        var accounts = new InMemoryPlayerIdentityStore();
        var decks = new InMemoryAccountDeckStore();
        var initial = new InMemoryTournamentStore();
        var registration = new TournamentService(initial, accounts, decks, TimeProvider.System);
        var (deck, _) = await CityDeck();
        var saved = new DeckDto("registration", "报名卡组", deck.LegendCardNo, deck.ChampionCardNo, deck.Battlefields,
            deck.RuneDeck, deck.MainDeck, [], deck.AdditionalLegendCardNos);
        foreach (var handle in new[] { "host", "alice", "bob", "carol", "david", "free" })
            await accounts.RegisterAsync(handle, "test-hash", default);
        var state = await registration.CreateAsync("host", new("并发", TournamentFormat.Swiss,
            TournamentGameFormat.Constructed, 4), default);
        foreach (var handle in new[] { "alice", "bob", "carol", "david" })
        {
            await decks.SaveAsync(handle, [saved], DateTimeOffset.UtcNow, default);
            state = await registration.RegisterAsync(state.Id, handle, saved.Id, default);
        }
        var entrant = "alice";
        if (advance)
        {
            state = await registration.StartAsync(state.Id, "host", default);
            var first = state.Pairings[0];
            entrant = state.Entries.Single(e => e.Id == first.FirstEntryId).Handle;
            state = await registration.RecordResultAsync(state.Id, first.Id,
                new(TournamentOutcome.Win, first.FirstEntryId, FirstGameWins: 1), default);
        }

        for (var iteration = 0; iteration < 10; iteration++)
        {
            var store = new InMemoryTournamentStore();
            await store.CreateAsync(state, default);
            var service = new TournamentService(store, accounts, decks, TimeProvider.System);
            var pause = new PausedStoreOperation();
            var journal = new TournamentRoomJournal(pause);
            var sessions = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), journal);
            var hub = new TournamentHubRun(store, sessions, accounts, decks, new());
            IMatchmakingQueue queue = ranked
                ? new RankedMatchmakingQueue(sessions, new InMemoryMatchResultStore(), TimeProvider.System, () => "HELD", tournaments: store)
                : new InMemoryMatchmakingQueue(sessions, () => "HELD", tournaments: store);
            Task<TournamentState> Commit() => advance
                ? service.RecordResultAsync(state.Id, state.Pairings[1].Id,
                    new(TournamentOutcome.Win, state.Pairings[1].FirstEntryId, FirstGameWins: 1), default).AsTask()
                : service.StartAsync(state.Id, "host", default).AsTask();
            Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync(entrant, "one", default)).State);
            if (iteration % 2 == 0)
            {
                // Commit while the queue is still waiting for its destination room.
                Task<MatchmakingQueueResult> admission;
                pause.Continue.SetResult();
                using (await sessions.RoomOperations.BeginAsync(default, "HELD"))
                {
                    admission = queue.EnqueueAsync("free", "two", default).AsTask();
                    Assert.False(admission.IsCompleted);
                    await Commit().WaitAsync(HangLimit);
                }
                Assert.Equal(MatchmakingStates.Queued, (await admission.WaitAsync(HangLimit)).State);
                Assert.False(queue.IsWaiting(entrant));
                Assert.Null(await sessions.FindAsync("HELD", default));
            }
            else
            {
                var admission = queue.EnqueueAsync("free", "two", default).AsTask();
                await pause.Started.Task.WaitAsync(HangLimit);
                var commit = Commit();
                try { Assert.False(commit.IsCompleted); }
                finally { pause.Continue.TrySetResult(); }
                Assert.Equal(MatchmakingStates.Matched, (await admission.WaitAsync(HangLimit)).State);
                await commit.WaitAsync(HangLimit);
                var cold = await RecoverTournamentRegistry(journal.Entries, journal);
                Assert.Contains(entrant, (await cold.GetOrCreateAsync("HELD", default)).Players);
            }
            Assert.Equal(ErrorCodes.PlayerBusy, (await queue.EnqueueAsync(entrant, "retry", default)).ErrorCode);
            await hub.Service.SweepAsync(default).WaitAsync(HangLimit);
            var detail = (await hub.Hub(entrant).GetTournament(state.Id))!;
            Assert.Equal(advance ? 2 : 1, detail.Tournament.CurrentRound);
            var table = Assert.IsType<TournamentMatchTargetDto>(detail.MyMatch);
            Assert.Equal(hub.Clock.GetUtcNow().AddMinutes(10), table.ArrivalDeadline);
            Assert.Contains(entrant, (await sessions.FindAsync(table.RoomId, default))!.Players);
            if (iteration % 2 != 0)
                Assert.True((await sessions.FindAsync("HELD", default))!.IsUnfinished);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task TournamentNewRoundReleasesBothQueues(bool advance, bool matching)
    {
        var journal = new TournamentRoomJournal();
        var fixture = new SocialLobbyFixture(journal);
        var (host, id, hubs) = await RegisterQueueTournament(fixture);

        async Task Finish(TournamentPairingDto table)
        {
            var players = new[] { table.FirstPlayer!, table.SecondPlayer! };
            foreach (var name in players)
                Assert.NotNull(await hubs[name].JoinTournamentMatch(await Target(hubs[name], id)));
            foreach (var name in players)
                Assert.True((await hubs[name].Ready(table.RoomId!, name, "ready")).Accepted);
            var loser = table.SecondPlayer!;
            Assert.True((await hubs[loser].SubmitIntent(table.RoomId!, loser, "finish", CityRaw(new SurrenderCommand()))).Accepted);
        }

        var quick = "alice";
        var ranked = "bob";
        TournamentPairingDto? last = null;
        if (advance)
        {
            Assert.NotNull(await host.StartTournament(id));
            var tables = (await host.GetTournament(id))!.Pairings;
            quick = tables[0].FirstPlayer!;
            ranked = tables[0].SecondPlayer!;
            await Finish(tables[0]);
            last = tables[1];
        }

        var deck = await QueueDeckAsync();
        await fixture.CompleteRecordedMatchesAsync(ranked);
        Assert.Equal(MatchmakingStates.Queued, (await hubs[quick].EnqueueMatchmaking(quick, deck)).State);
        Assert.Equal(MatchmakingStates.Queued, (await hubs[ranked].EnqueueRankedMatchmaking(ranked, deck)).State);
        foreach (var name in new[] { quick, ranked })
            Assert.Equal(ErrorCodes.DeckLocked, (await hubs[name].DeleteDeck("missing")).ErrorCode);

        using var disconnected = new CancellationTokenSource();
        var candidate = fixture.Connect("free", connectionAborted: disconnected.Token).Hub;
        Assert.True((await candidate.Register("free", SocialLobbyFixture.Key)).Authenticated);
        if (matching)
        {
            // The final queue check owns the account and sees the new pairing before cancellation can run.
            Task<MatchmakingStatusDto> admission;
            Task<TournamentSummaryDto?> start;
            using (await fixture.Sessions.RoomOperations.BeginAsync(default, "RB-QUICK"))
            {
                admission = candidate.EnqueueMatchmaking("free", deck);
                Assert.False(admission.IsCompleted);
                start = host.StartTournament(id);
                // The organizer releases its account after commit, before cleanup waits on the queued seat.
                using (await fixture.Sessions.AccountOperations.BeginAsync(default, "host").AsTask().WaitAsync(HangLimit))
                    Assert.Equal(1, (await host.GetTournament(id))!.Tournament.CurrentRound);
            }
            Assert.Equal(MatchmakingStates.Queued, (await admission.WaitAsync(HangLimit)).State);
            Assert.NotNull(await start.WaitAsync(HangLimit));
        }
        else
        {
            // The only other quick candidate disconnects before the next pairing pass.
            using (await fixture.Sessions.AccountOperations.BeginAsync(default, quick))
                Assert.Equal(MatchmakingStates.Queued, (await candidate.EnqueueMatchmaking("free", deck)).State);
            disconnected.Cancel();
            if (last is null) Assert.NotNull(await host.StartTournament(id));
            else await Finish(last);
        }

        Assert.Null(await fixture.MatchWaitingAsync(false));
        foreach (var name in new[] { quick, ranked })
        {
            Assert.True((await hubs[name].DeleteDeck("missing")).Accepted);
            var message = Assert.Single(fixture.Events.MatchmakingMessages, m => m.PlayerId == name);
            Assert.Equal(MatchmakingStates.Idle, Assert.IsType<MatchmakingStatusDto>(message.Payload).State);
            Assert.Equal("LOBBY", fixture.Events.PresenceMessages.Last(m => m.Handle == name).Status);
            var target = await Target(hubs[name], id);
            Assert.Equal(advance ? 2 : 1, target.Round);
            Assert.NotNull(await hubs[name].JoinTournamentMatch(target));
            var entries = journal.Entries.Where(e => e.RoomId == target.RoomId).ToArray();
            var cold = await RecoverTournamentRegistry(entries, journal);
            Assert.Contains(name, (await cold.GetOrCreateAsync(target.RoomId, default)).Players);
        }
    }

    private static async Task<(GameHub Host, Guid Id, Dictionary<string, GameHub> Hubs)> RegisterQueueTournament(
        SocialLobbyFixture fixture, Func<string>? roomIdFactory = null)
    {
        fixture.EnableTournaments(roomIdFactory);
        var (host, _) = await fixture.Register("host");
        var id = (await host.CreateTournament(new("排队与比赛", "Swiss", "Constructed", 4)))!.Id;
        var hubs = new Dictionary<string, GameHub>();
        foreach (var name in new[] { "alice", "bob", "carol", "david" })
        {
            var (hub, _) = await fixture.Register(name);
            hubs.Add(name, hub);
            Assert.NotNull(await hub.RegisterTournament(id, (await SaveLegalDeck(hub)).Id));
        }
        return (host, id, hubs);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TournamentRemovalReachesOpponentWhenCallerDisconnectsOnNextCandidate(bool ranked)
    {
        var fixture = new SocialLobbyFixture();
        using var disconnected = new CancellationTokenSource();
        var attempts = 0;
        var (host, id, hubs) = await RegisterQueueTournament(fixture, () =>
        {
            if (++attempts == 2) disconnected.Cancel();
            return "RB-CANDIDATE";
        });
        var (spare, _) = await fixture.Register("spare");
        var caller = fixture.Connect("free", connectionAborted: disconnected.Token).Hub;
        Assert.True((await caller.Register("free", SocialLobbyFixture.Key)).Authenticated);
        if (ranked) await fixture.CompleteRecordedMatchesAsync("alice", "spare", "free");
        var deck = await QueueDeckAsync();
        Task<MatchmakingStatusDto> Queue(GameHub hub, string name) =>
            ranked ? hub.EnqueueRankedMatchmaking(name, deck) : hub.EnqueueMatchmaking(name, deck);

        Assert.Equal(MatchmakingStates.Queued, (await Queue(hubs["alice"], "alice")).State);
        using (await fixture.Sessions.AccountOperations.BeginAsync(default, "alice"))
            Assert.Equal(MatchmakingStates.Queued, (await Queue(spare, "spare")).State);
        Task<MatchmakingStatusDto> admission;
        Task<TournamentSummaryDto?> start;
        using (await fixture.Sessions.RoomOperations.BeginAsync(default, "RB-CANDIDATE"))
        {
            admission = Queue(caller, "free");
            Assert.Equal(1, attempts);
            start = host.StartTournament(id);
            using (await fixture.Sessions.AccountOperations.BeginAsync(default, "host").AsTask().WaitAsync(HangLimit))
                Assert.Equal(1, (await host.GetTournament(id))!.Tournament.CurrentRound);
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => admission.WaitAsync(HangLimit));
        Assert.NotNull(await start.WaitAsync(HangLimit));
        var message = Assert.Single(fixture.Events.MatchmakingMessages, m => m.PlayerId == "alice");
        Assert.Equal(MatchmakingStates.Idle, Assert.IsType<MatchmakingStatusDto>(message.Payload).State);
        Assert.Equal("LOBBY", fixture.Events.PresenceMessages.Last(m => m.Handle == "alice").Status);
    }

    [Fact]
    public async Task TournamentCleanupLeavesANewQueueEntryAfterTheTableSettled()
    {
        var fixture = new SocialLobbyFixture();
        var (host, id, hubs) = await RegisterQueueTournament(fixture);
        var deck = await QueueDeckAsync();
        var held = new Dictionary<string, IDisposable>();
        Task<TournamentSummaryDto?> start, withdrawal;
        string winner;
        try
        {
            // Hold every entrant so random pairing order cannot change where the first cleanup stops.
            foreach (var (name, hub) in hubs)
            {
                Assert.Equal(MatchmakingStates.Queued, (await hub.EnqueueMatchmaking(name, deck)).State);
                held[name] = await fixture.Sessions.AccountOperations.BeginAsync(default, name);
            }
            start = host.StartTournament(id);
            TournamentPairingDto second;
            using (await fixture.Sessions.AccountOperations.BeginAsync(default, "host").AsTask().WaitAsync(HangLimit))
                second = (await host.GetTournament(id))!.Pairings[1];
            winner = second.FirstPlayer!;
            var loser = second.SecondPlayer!;
            foreach (var name in new[] { winner, loser })
            {
                held[name].Dispose();
                held.Remove(name);
                Assert.Equal(MatchmakingStates.Cancelled, (await hubs[name].CancelMatchmaking(name)).State);
            }
            withdrawal = hubs[loser].WithdrawTournament(id);
            using (await fixture.Sessions.AccountOperations.BeginAsync(default, loser).AsTask().WaitAsync(HangLimit))
                Assert.False(start.IsCompleted);
            Assert.Equal(MatchmakingStates.Queued, (await hubs[winner].EnqueueMatchmaking(winner, deck)).State);
        }
        finally { foreach (var account in held.Values) account.Dispose(); }
        Assert.NotNull(await start.WaitAsync(HangLimit));
        Assert.NotNull(await withdrawal.WaitAsync(HangLimit));
        Assert.Equal(MatchmakingStates.Cancelled, (await hubs[winner].CancelMatchmaking(winner)).State);
    }

    [Fact]
    public async Task TournamentCleanupAndIdleReceiptBothNotifyTheEnqueuingPage()
    {
        var fixture = new SocialLobbyFixture();
        var (host, id, _) = await RegisterQueueTournament(fixture);
        var tab = fixture.Connect("second");
        Assert.True((await tab.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        var pause = new PausedStoreOperation();
        fixture.Events.BeforeFlush = () => pause.WaitAsync(default).AsTask();
        var enqueue = tab.Hub.EnqueueMatchmaking("alice", await QueueDeckAsync());
        try
        {
            await pause.Started.Task.WaitAsync(HangLimit);
            fixture.Events.BeforeFlush = null;
            Assert.NotNull(await host.StartTournament(id).WaitAsync(HangLimit));
        }
        finally { pause.Continue.TrySetResult(); }
        var receipt = await enqueue.WaitAsync(HangLimit);
        Assert.Equal(MatchmakingStates.Idle, receipt.State);
        var message = Assert.Single(fixture.Events.MatchmakingMessages, m => m.PlayerId == "alice");
        Assert.Equal(MatchmakingStates.Idle, Assert.IsType<MatchmakingStatusDto>(message.Payload).State);
        Assert.Equal(receipt, Assert.Single(tab.Clients.CallerClient.MatchmakingMessages).Payload);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task MatchmakingIdleReceiptPushesIdleAfterAnotherPageEntersARoom(bool ranked, bool sendingQueued)
    {
        var fixture = new SocialLobbyFixture();
        var (alice, _) = await fixture.Register("alice");
        if (ranked) await fixture.CompleteRecordedMatchesAsync("alice");
        await fixture.Sessions.GetOrCreatePlayerRoomAsync("RB-OTHER-TAB", default);
        var pause = new PausedStoreOperation();
        var tab = fixture.Connect("queue", sendingQueued ? _ => pause.WaitAsync(default).AsTask() : null);
        Assert.True((await tab.Hub.SignIn("alice", SocialLobbyFixture.Key)).Authenticated);
        if (!sendingQueued) fixture.Events.BeforeFlush = () => pause.WaitAsync(default).AsTask();
        var deck = await QueueDeckAsync();
        var enqueue = ranked ? tab.Hub.EnqueueRankedMatchmaking("alice", deck) : tab.Hub.EnqueueMatchmaking("alice", deck);
        try
        {
            await pause.Started.Task.WaitAsync(HangLimit);
            fixture.Events.BeforeFlush = null;
            await alice.JoinRoom("RB-OTHER-TAB", "alice").WaitAsync(HangLimit);
        }
        finally { pause.Continue.TrySetResult(); }
        var receipt = await enqueue.WaitAsync(HangLimit);
        Assert.Equal(MatchmakingStates.Idle, receipt.State);
        Assert.Equal(receipt, tab.Clients.CallerClient.MatchmakingMessages.LastOrDefault()?.Payload);
    }

    [Fact]
    public async Task TournamentCleanupChecksTheNextPlayerEvenWhenTheStoreIsUnavailable()
    {
        var run = await CreateTournamentRoom(false, new TournamentRoomJournal());
        var state = Assert.IsType<TournamentState>(await run.Store.FindAsync(run.TournamentId, default));
        var sessions = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), NoopMatchJournal.Instance);
        var queue = new InMemoryMatchmakingQueue(sessions);
        Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync("alice", "a", default)).State);
        using (await sessions.AccountOperations.BeginAsync(default, "alice"))
            Assert.Equal(MatchmakingStates.Queued, (await queue.EnqueueAsync("bob", "b", default)).State);

        // A closed data source fails every recheck before opening a connection, regardless of pairing order.
        var source = NpgsqlDataSource.Create("Host=localhost");
        await source.DisposeAsync();
        var store = new PostgresTournamentStore(source);
        var results = new InMemoryMatchResultStore();
        var log = new CleanupLog();
        var service = new TournamentHubService(store, new TournamentService(store, run.Accounts, run.Decks, TimeProvider.System),
            new TournamentRoomService(store, sessions), sessions, results, new MatchTournamentAdjudicationService(results, TimeProvider.System),
            new PlayerConnections(), new LobbyHubContext(new RecordingHubClients(), new RecordingGroupManager()),
            TimeProvider.System, log, quick: queue);
        await using var sends = new ClientSends(log);
        await service.ReleaseWaitingPlayersAsync(state, sends);
        foreach (var player in new[] { "alice", "bob" })
        {
            Assert.True(queue.IsWaiting(player));
            Assert.Single(log.Warnings, line => line.Contains(player) && line.Contains(state.Id.ToString()));
        }
    }

    private sealed class CleanupLog : ILogger<TournamentHubService>
    {
        internal List<string> Warnings { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> format)
        {
            if (level == LogLevel.Warning && exception is ObjectDisposedException) Warnings.Add(format(state, exception));
        }
    }

    private static async Task<Dictionary<string, GameHub>> JoinTournamentPlayers(TournamentRoomRun run, TournamentHubRun tournament)
    {
        var hubs = run.Session.Players.ToDictionary(player => player, player => tournament.Hub(player));
        foreach (var hub in hubs.Values)
            Assert.NotNull(await hub.JoinTournamentMatch(await Target(hub, run.TournamentId)));
        return hubs;
    }

    private static async Task<TournamentMatchTargetRequest> Target(GameHub hub, Guid id)
    {
        var match = Assert.IsType<TournamentMatchTargetDto>((await hub.GetTournament(id))!.MyMatch);
        return new(match.TournamentId, match.Round, match.Table, match.Attempt, match.RoomId);
    }

    private sealed class TournamentHubRun
    {
        private readonly InMemoryTournamentStore store;
        private readonly IMatchSessionRegistry registry;
        private readonly TournamentService tournaments;
        private readonly InMemoryMatchResultStore results;

        public TournamentHubRun(TournamentRoomRun run, IMatchSessionRegistry registry, InMemoryMatchResultStore results,
            TournamentTestClock? clock = null)
            : this(run.Store, registry, run.Accounts, run.Decks, results, clock)
        {
        }

        public TournamentHubRun(InMemoryTournamentStore store, IMatchSessionRegistry registry,
            InMemoryPlayerIdentityStore accounts, InMemoryAccountDeckStore decks, InMemoryMatchResultStore results,
            TournamentTestClock? clock = null)
        {
            Clock = clock ?? new();
            this.store = store;
            this.registry = registry;
            this.results = results;
            Connections = new PlayerConnections(Clock);
            tournaments = new TournamentService(store, accounts, decks, Clock);
            var clients = new RecordingHubClients(routeGroup: group => group == SocialLobby.AllAccounts ? Accounts : Seat,
                routeClient: id => new RecordingGameClient(
                    forwardSpectator: message => Audience.Writer.TryWrite((id, message))));
            var context = new LobbyHubContext(clients, new RecordingGroupManager());
            Spectators = new(registry, Connections, accounts, new InMemorySocialStore(),
                context, NullLogger<SpectatorSubscriptions>.Instance, store);
            Service = new TournamentHubService(store, tournaments, new TournamentRoomService(store, registry),
                registry, results, new MatchTournamentAdjudicationService(results, Clock), Connections,
                context, Clock, NullLogger<TournamentHubService>.Instance);
        }

        public RecordingGameClient Seat { get; set; } = new();
        public RecordingGameClient Accounts { get; } = new();
        public TournamentTestClock Clock { get; }
        public PlayerConnections Connections { get; }
        public TournamentHubService Service { get; }
        public SpectatorSubscriptions Spectators { get; }
        public Channel<(string Connection, object Message)> Audience { get; } = Channel.CreateUnbounded<(string, object)>();

        public async Task<T> Receive<T>(string connection)
        {
            var message = await Audience.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(connection, message.Connection);
            return Assert.IsType<T>(message.Message);
        }

        public GameHub Hub(string handle, string suffix = "")
        {
            var connectionId = handle + suffix;
            Connections.Register(connectionId, handle);
            var context = new TestHubCallerContext(connectionId, handle);
            context.Items["riftbound:registeredAccount"] = true;
            return new GameHub(registry, matchResultStore: results, playerConnections: Connections,
                clock: Clock, tournamentStore: store, tournamentHub: Service, tournamentService: tournaments, spectators: Spectators)
            {
                Context = context,
                Groups = new RecordingGroupManager(),
                Clients = new RecordingHubClients()
            };
        }
    }

    private sealed class TournamentTestClock : TimeProvider
    {
        private long ticks;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(ticks);
        public override long GetTimestamp() => ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public void Advance(TimeSpan time) => ticks += time.Ticks;
    }

    private static async Task<TournamentRoomRun> CreateTournamentRoom(bool bestOfThree, TournamentRoomJournal journal,
        TimeProvider? timeProvider = null, bool? allowSpectators = null, TournamentFormat format = TournamentFormat.Swiss,
        OfficialDecklist? registration = null)
    {
        var accounts = new InMemoryPlayerIdentityStore();
        var decks = new InMemoryAccountDeckStore();
        var store = new InMemoryTournamentStore();
        var clock = timeProvider ?? TimeProvider.System;
        var tournament = new TournamentService(store, accounts, decks, clock);
        var handles = new[] { "alice", "bob", "cathy", "david" };
        foreach (var handle in handles)
            Assert.Equal(PlayerIdentityStatus.Registered, await accounts.RegisterAsync(handle, "test-hash", default));
        var state = await tournament.CreateAsync(handles[0], new("构筑测试", format,
            bestOfThree ? TournamentGameFormat.ConstructedBestOfThree : TournamentGameFormat.Constructed, 4,
            AllowSpectators: allowSpectators), default);
        var (deck, reserve) = registration is null ? await CityDeck() : (registration, Array.Empty<string>());
        var saved = new DeckDto("registration", "报名卡组", deck.LegendCardNo, deck.ChampionCardNo, deck.Battlefields,
            deck.RuneDeck, deck.MainDeck, reserve, deck.AdditionalLegendCardNos);
        foreach (var handle in handles)
        {
            Assert.True((await decks.SaveAsync(handle, [saved], clock.GetUtcNow(), default)).Accepted);
            await tournament.RegisterAsync(state.Id, handle, saved.Id, default);
            Assert.True((await decks.SaveAsync(handle, [saved with { Sideboard = [] }], clock.GetUtcNow(), default)).Accepted);
        }
        state = await tournament.StartAsync(state.Id, handles[0], default);
        var pairingId = state.Pairings[0].Id;
        await tournament.SaveRoomAsync(state.Id, new(pairingId, 1, "RB-TOUR-TEST"), default);
        var registry = new InMemoryMatchSessionRegistry(new CoreRuleEngine(), journal,
            NoopMatchRecoveryStore.Instance, NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, timeProvider: timeProvider);
        var rooms = new TournamentRoomService(store, registry);
        var opened = await Task.WhenAll(rooms.OpenConstructedAsync(state.Id, pairingId, 1, default).AsTask(),
            rooms.OpenConstructedAsync(state.Id, pairingId, 1, default).AsTask());
        Assert.Same(opened[0], opened[1]);
        Assert.Equal(allowSpectators ?? true, opened[0].AllowSpectators);
        return new(store, registry, state.Id, pairingId, opened[0], deck, reserve, accounts, decks);
    }

    private static async Task<MatchSession> RecoverTournamentRoom(TournamentRoomRun run, TournamentRoomJournal journal)
    {
        var entries = journal.Entries.Where(entry => entry.RoomId == run.Session.RoomId).ToArray();
        var registry = await RecoverTournamentRegistry(entries, journal);
        var cold = Assert.IsType<MatchSession>(await registry.RequirePlayerRoomAsync(run.Session.RoomId, run.Session.Players[0], default));
        Assert.Equal(run.Session.Status, cold.Status);
        Assert.Equal(run.Session.AllowSpectators, cold.AllowSpectators);
        Assert.Equal(entries[^1].CompletedEventSequence, cold.EventSequence);
        Assert.Equal(run.Session.Players, cold.Players);
        return cold;
    }

    private static async Task<InMemoryMatchSessionRegistry> RecoverTournamentRegistry(
        IReadOnlyList<MatchJournalEntry> entries, TournamentRoomJournal journal, TimeProvider? timeProvider = null,
        IMatchPlayerStore? playerStore = null)
    {
        var first = entries[0];
        var last = entries[^1];
        var commands = entries.Select(entry => new RecoveredCommand(entry.PlayerId, entry.ClientIntentId,
            entry.CommandType, entry.RawCommand, entry.StartedTick, entry.CompletedTick, entry.StartedEventSequence,
            entry.CompletedEventSequence, entry.Accepted, entry.ErrorMessage)
        {
            ErrorCode = entry.ErrorCode,
            TypedCommand = entry.TypedCommand,
            Clock = entry.Clock
        }).ToArray();
        var events = entries.SelectMany(entry => entry.Events.Select((item, index) =>
            new RecoveredEvent(entry.StartedEventSequence + index + 1, entry.CompletedTick, index, item))).ToArray();
        var views = last.Snapshots.ToDictionary(view => view.Key, view => new RecoveredPlayerView(view.Key, last.CompletedTick,
            last.CompletedEventSequence, view.Value, last.CompletedTick, last.CompletedEventSequence, last.Prompts[view.Key]));
        var opening = MatchState.Create(last.RoomId) with { Seed = first.OpeningSeed, SessionOptions = last.AuthoritativeState.SessionOptions };
        var frame = new MatchRecoveryFrame(last.RoomId, last.CompletedTick, last.CompletedEventSequence, commands, events,
            views, [], last.AuthoritativeState, opening) { OpeningSeed = first.OpeningSeed };
        frame = JsonSerializer.Deserialize<MatchRecoveryFrame>(JsonSerializer.Serialize(frame, CityJson), CityJson)!;
        var engine = new CoreRuleEngine();
        Assert.Empty(await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, engine, default));
        return new InMemoryMatchSessionRegistry(engine, journal, new CityRecovery(frame),
            playerStore ?? NoopMatchPlayerStore.Instance, MatchSessionOptions.Default, timeProvider: timeProvider);
    }

    private sealed record TournamentRoomRun(InMemoryTournamentStore Store, InMemoryMatchSessionRegistry Registry, Guid TournamentId,
        TournamentPairingId PairingId, IMatchSession Session, OfficialDecklist Deck, string[] Reserve,
        InMemoryPlayerIdentityStore Accounts, InMemoryAccountDeckStore Decks);

    private sealed class TournamentRoomJournal(PausedStoreOperation? seating = null) : IMatchRoomSeatJournal
    {
        public List<MatchJournalEntry> Entries { get; } = [];

        public ValueTask RecordAsync(MatchJournalEntry entry, CancellationToken cancellationToken)
        {
            lock (Entries) Entries.Add(entry);
            return ValueTask.CompletedTask;
        }

        public ValueTask RecordRoomSeatAsync(MatchJournalEntry entry, string reconnectTokenHash,
            CancellationToken cancellationToken) => RecordAsync(entry, cancellationToken);

        public async ValueTask RecordRoomSeatsAsync(IReadOnlyList<RoomSeatWrite> seats, CancellationToken cancellationToken)
        {
            if (seating is not null) await seating.WaitAsync(cancellationToken);
            lock (Entries) Entries.AddRange(seats.Select(seat => seat.Entry));
        }
    }
}
