using System.Text.Json;
using Npgsql;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;

internal static class TournamentStoreSqlAcceptance
{
    internal static async Task RunAsync(NpgsqlDataSource dataSource, string output)
    {
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var handles = Enumerable.Range(0, 6).Select(index => $"tour-{suffix}-{index}").ToArray();
        var renamed = $"tour-{suffix}-renamed";
        var renamedOrganizer = $"tour-{suffix}-host";
        var postgres = new PostgresTournamentStore(dataSource);
        var identities = new PostgresPlayerIdentityStore(dataSource);
        var service = new TournamentService(postgres, identities, new PostgresAccountDeckStore(dataSource), TimeProvider.System);
        var settings = new TournamentSettings("SQL fixture", TournamentFormat.Swiss, TournamentGameFormat.Sealed, 6,
            SealedSetCatalog.Available[0].SetCode);
        var tournamentIds = new List<Guid>();
        var matchIds = new List<string>();
        try
        {
            foreach (var handle in handles)
                Require(await identities.RegisterAsync(handle, "test-hash", default) == PlayerIdentityStatus.Registered,
                    "Account registration failed.");

            var first = (await service.CreateAsync(handles[0], settings with { AllowSpectators = false }, default)).Id;
            tournamentIds.Add(first);
            var second = (await service.CreateAsync(handles[0], settings, default)).Id;
            tournamentIds.Add(second);
            Require(postgres.RegisteringCount == 2, "Live registration count differs from the committed tournaments.");
            foreach (var handle in handles.Skip(1).Take(4))
                await service.RegisterAsync(first, handle, null, default);

            var races = await Task.WhenAll(Enroll(first), Enroll(second));
            Require(races.Count(accepted => accepted) == 1, "The same account registered in both tournaments.");
            var booked = await postgres.FindActiveTournamentAsync(handles[^1], default);
            Require(booked == (races[0] ? first : second), "Active membership differs from the winning registration.");
            await service.WithdrawAsync(booked!.Value, handles[^1], default);
            Require(await postgres.FindActiveTournamentAsync(handles[^1], default) is null, "Withdrawal retained membership.");

            await service.RegisterAsync(second, handles[^1], null, default);
            var cancelled = await service.CancelAsync(second, handles[0], default);
            Require(postgres.RegisteringCount == 1, "Live registration count differs from the committed tournaments.");
            var restored = new PostgresTournamentStore(dataSource);
            var restoredCancellation = (await restored.FindAsync(second, default))!;
            Require(restoredCancellation.Status == TournamentStatus.Cancelled
                && restoredCancellation.Entries.Length > 0 && restoredCancellation.Entries.All(entry => entry.WithdrawnAt is not null)
                && restoredCancellation.Results.IsEmpty && await restored.FindActiveTournamentAsync(handles[^1], default) is null
                && (await restored.ListAsync(TournamentStatus.Registration, default)).All(state => state.Id != second),
                "Cancelled tournament or active registration came back after recovery.");
            var retry = await service.CancelAsync(second, handles[0], default);
            Require(retry.Status == TournamentStatus.Cancelled && retry.Version == cancelled.Version,
                "Retrying cancellation changed the saved tournament.");

            Require((await restored.FindPendingPlayersAsync([handles[1], handles[2]], default)).Count == 0,
                "Registration alone blocked matchmaking.");
            var starts = await Task.WhenAll(service.StartAsync(first, handles[0], default).AsTask(),
                service.StartAsync(first, handles[0], default).AsTask());
            Require(postgres.RegisteringCount == 0, "Live registration count differs from the committed tournaments.");
            Require(starts[0].Seed == starts[1].Seed && starts[0].Version == starts[1].Version, "Concurrent start reseeded.");
            var baseline = (await postgres.FindAsync(first, default))!;
            Require(baseline.TotalRounds == 2 && baseline.Pairings.Length == 2 && baseline.Entries.Count(e => e.Seed is not null) == 4,
                "Round one did not survive storage.");
            Require(await identities.RenameAsync(handles[1], renamed, default) == PlayerIdentityStatus.Verified,
                "Account rename did not migrate the tournament entry.");
            Require(await identities.RenameAsync(handles[0], renamedOrganizer, default) == PlayerIdentityStatus.Verified,
                "Account rename did not migrate the organizer.");
            Require(await postgres.FindActiveTournamentAsync(renamed, default) == first
                && await postgres.FindActiveTournamentAsync(handles[1], default) is null, "Rename failed to move membership.");

            var room = new TournamentRoom(baseline.Pairings[0].Id, 1, $"RB-TOUR-{suffix.ToUpperInvariant()}",
                OpenedAt: DateTimeOffset.UnixEpoch, ArrivalDeadline: DateTimeOffset.UnixEpoch.AddMinutes(10));
            await service.SaveRoomAsync(first, room, default);

            // Use fresh store instances and connections for the same tournament.
            var reopened = new PostgresTournamentStore(dataSource);
            var afterRestart = (await reopened.FindAsync(first, default))!;
            Require(afterRestart.Settings.AllowSpectators == false, "Restart lost the tournament spectator setting.");
            Require(afterRestart.Rooms.Single() == room && afterRestart.Entries.Any(entry => entry.Handle == renamed)
                && afterRestart.Organizer == renamedOrganizer, "Restart lost a room reservation or a renamed account.");
            var recoveredService = new TournamentService(reopened, identities, new PostgresAccountDeckStore(dataSource), TimeProvider.System);
            Require((await reopened.FindPendingPlayersAsync([handles[1], renamed], default)).SetEquals([renamed]),
                "Pending pair lookup used the name from before the rename.");
            Require((await reopened.FindPendingPlayersAsync([handles[2], handles[3]], default)).Count == 2,
                "Pair lookup missed one active entrant.");
            var a = afterRestart.Pairings[0];
            var b = afterRestart.Pairings[1];
            var decision = new TournamentDecision(TournamentOutcome.Win, a.FirstEntryId,
                FirstGameWins: 1, RoomId: room.RoomId, EventSequence: 21);
            await Task.WhenAll(
                recoveredService.RecordResultAsync(first, a.Id, decision, default).AsTask(),
                recoveredService.RecordResultAsync(first, b.Id, new(TournamentOutcome.Draw, null, DrawnGames: 1), default).AsTask());
            var next = (await reopened.FindAsync(first, default))!;
            var duplicate = await recoveredService.RecordResultAsync(first, a.Id, decision, default);
            Require(next.Version == duplicate.Version && next.CurrentRound == 2 && next.Results.Length == 2
                && next.Rounds[0].FinishedAt is not null, "Concurrent settlement lost results or generated a duplicate round.");

            // Restore the same state through the memory adapter and complete identical inputs.
            var memory = new InMemoryTournamentStore();
            await memory.CreateAsync(next, default);
            var memoryService = new TournamentService(memory, identities, new InMemoryAccountDeckStore(), TimeProvider.System);
            foreach (var pairing in next.Pairings.Where(pairing => pairing.Id.Round == 2))
            {
                var result = new TournamentDecision(TournamentOutcome.Win, pairing.FirstEntryId, FirstGameWins: 1);
                await recoveredService.RecordResultAsync(first, pairing.Id, result, default);
                await memoryService.RecordResultAsync(first, pairing.Id, result, default);
            }
            Require((await reopened.FindPendingPlayersAsync([renamed, handles[2]], default)).Count == 0,
                "A finished tournament still blocked matchmaking.");
            var finished = (await reopened.FindAsync(first, default))!;
            var expected = (await memory.FindAsync(first, default))!;
            Require(finished.Status == TournamentStatus.Finished && finished.Version == expected.Version,
                "Store implementations disagree on final status.");
            Require(JsonSerializer.Serialize(TournamentService.Standings(finished))
                == JsonSerializer.Serialize(TournamentService.Standings(expected)), "Store implementations disagree on standings.");
            Require(await reopened.FindActiveTournamentAsync(renamed, default) is null
                && (await reopened.ListAsync(TournamentStatus.Finished, default)).Any(state => state.Id == first),
                "Finishing did not release membership or list the tournament.");

            var page = await reopened.ListSummariesAsync([TournamentStatus.Finished], first, 1, default);
            Require(page.Count == 1 && page[0] == finished.Summary() && !page[0].AllowSpectators
                && page[0].Entrants == 4 && page[0].CurrentRound == 2,
                "The cursor must include the exact finished summary, including renamed and withdrawn entrants.");

            var withdrawal = (await recoveredService.CreateAsync(renamedOrganizer, settings, default)).Id;
            tournamentIds.Add(withdrawal);
            foreach (var handle in new[] { renamed, handles[2], handles[3], handles[4] })
                await recoveredService.RegisterAsync(withdrawal, handle, null, default);
            var started = await recoveredService.StartAsync(withdrawal, renamedOrganizer, default);
            var withdrawnPair = started.Pairings[0];
            var remainingPair = started.Pairings[1];
            var dropped = started.Entries.Single(entry => entry.Id == withdrawnPair.FirstEntryId);
            await recoveredService.WithdrawAsync(withdrawal, dropped.Handle, default);
            var committed = (await postgres.FindAsync(withdrawal, default))!;
            var waiting = committed.Entries.Single(entry => entry.Id == remainingPair.FirstEntryId).Handle;
            var released = committed.Entries.Single(entry => entry.Id == withdrawnPair.SecondEntryId).Handle;
            Require((await new PostgresTournamentStore(dataSource).FindPendingPlayersAsync([released, waiting], default))
                .SetEquals([waiting]), "A completed table blocked the released opponent or released a pending player.");
            var forfeit = committed.Results.Single();
            Require(committed.Version == started.Version + 1 && forfeit.PairingId == withdrawnPair.Id
                && forfeit.Decision == new TournamentDecision(TournamentOutcome.Win, withdrawnPair.SecondEntryId,
                    TournamentResultReason.Withdrawal) && forfeit is { FirstPoints: 0, SecondPoints: 3 }
                && committed.Entries.Single(entry => entry.Id == dropped.Id).WithdrawnAt == forfeit.RecordedAt
                && await postgres.FindActiveTournamentAsync(dropped.Handle, default) is null,
                "Withdrawal must commit the dropped entry and its opponent's win together.");
            await recoveredService.RecordResultAsync(withdrawal, remainingPair.Id,
                new(TournamentOutcome.Win, remainingPair.FirstEntryId, FirstGameWins: 1), default);
            var following = (await postgres.FindAsync(withdrawal, default))!;
            var nextPairs = following.Pairings.Where(pair => pair.Id.Round == 2).ToArray();
            Require(following.CurrentRound == 2 && following.Rounds[0].FinishedAt is not null
                && nextPairs.All(pair => !pair.Contains(dropped.Id))
                && nextPairs.Any(pair => pair.Contains(withdrawnPair.SecondEntryId!.Value)),
                "Round one did not finish and advance after a player withdrew.");
            var finalPair = nextPairs.Single(pair => pair.SecondEntryId is not null);
            var completed = await recoveredService.RecordResultAsync(withdrawal, finalPair.Id,
                new(TournamentOutcome.Draw, null, DrawnGames: 1), default);
            Require(completed.Status == TournamentStatus.Finished, "Withdrawal fixture did not release its entrants.");

            var newest = await reopened.ListSummariesAsync([TournamentStatus.Finished], withdrawal, 2, default);
            Require(newest.Count == 2 && newest[0].Id == withdrawal && newest[1].Id == first,
                "The second page lost a finished tournament or included the cancelled registration.");

            await VerifyConstructedRoomsAsync(dataSource, reopened, recoveredService, renamedOrganizer,
                [renamed, .. handles.Skip(2).Take(3)], suffix, tournamentIds, matchIds);
            Directory.CreateDirectory(output);
            await File.WriteAllTextAsync(Path.Combine(output, "tournament-store.json"), JsonSerializer.Serialize(new
            {
                status = "PASSED",
                entrants = finished.Entries.Count(entry => entry.Seed is not null),
                rounds = finished.Rounds.Length,
                results = finished.Results.Length
            }));
            Console.WriteLine("Tournament SQL preserved enrollment, rename, room reservations, results, standings and constructed rooms.");

            async Task<bool> Enroll(Guid id)
            {
                try
                {
                    await service.RegisterAsync(id, handles[^1], null, default);
                    return true;
                }
                catch (TournamentException ex) when (ex.Code == TournamentError.AlreadyEnrolled)
                {
                    return false;
                }
            }
        }
        finally
        {
            await using var cleanup = dataSource.CreateCommand("""
                delete from matches where match_id = any(@matches);
                delete from tournaments where id = any(@tournaments);
                delete from player_identity where handle = any(@handles);
                """);
            cleanup.Parameters.AddWithValue("tournaments", tournamentIds.ToArray());
            cleanup.Parameters.AddWithValue("matches", matchIds.ToArray());
            cleanup.Parameters.AddWithValue("handles", handles.Append(renamed).Append(renamedOrganizer).ToArray());
            await cleanup.ExecuteNonQueryAsync();
        }
    }

    private static async Task VerifyConstructedRoomsAsync(NpgsqlDataSource dataSource, ITournamentStore store,
        TournamentService tournaments, string organizer, string[] handles, string suffix, List<Guid> tournamentIds,
        List<string> matchIds)
    {
        var accounts = new PostgresAccountDeckStore(dataSource);
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var deck = PreconstructedDeckCatalog.Build(catalog, OfficialDeckFormat.ChinaStandard20260724)
            .Single(item => item.Id == "lillia-lowcurve").Decklist;
        var registration = new DeckDto("tournament-deck", "Tournament deck", deck.LegendCardNo, deck.ChampionCardNo,
            deck.Battlefields, deck.RuneDeck, deck.MainDeck, [], deck.AdditionalLegendCardNos);
        foreach (var handle in handles)
            Require((await accounts.SaveAsync(handle, [registration], DateTimeOffset.UtcNow, default)).Accepted, "Saving fixture deck failed.");

        var journal = new PostgresMatchJournal(dataSource);
        var recovery = new PostgresMatchRecoveryStore(dataSource);
        var players = new PostgresMatchPlayerStore(dataSource);
        var results = new PostgresMatchResultStore(dataSource);
        var resumes = new PostgresDevelopmentMatchStore(dataSource);
        var engine = new CoreRuleEngine();
        foreach (var format in new[] { TournamentGameFormat.Constructed, TournamentGameFormat.ConstructedBestOfThree })
        {
            var tournament = await tournaments.CreateAsync(organizer, new("Constructed SQL", TournamentFormat.Swiss, format, 4), default);
            tournamentIds.Add(tournament.Id);
            foreach (var handle in handles)
                await tournaments.RegisterAsync(tournament.Id, handle, registration.Id, default);
            tournament = await tournaments.StartAsync(tournament.Id, organizer, default);
            var pairing = tournament.Pairings[0];
            var roomId = $"RB-TOUR-{suffix.ToUpperInvariant()}-{(int)format}";
            matchIds.Add(roomId);
            await tournaments.SaveRoomAsync(tournament.Id, new(pairing.Id, 1, roomId), default);
            var rooms = new TournamentRoomService(store, new InMemoryMatchSessionRegistry(engine, journal, recovery, players));
            var opened = await rooms.OpenConstructedAsync(tournament.Id, pairing.Id, 1, default);
            var reopened = new TournamentRoomService(store, new InMemoryMatchSessionRegistry(engine, journal, recovery, players));
            var claimed = await Task.WhenAll(opened.Players.Select(handle =>
                reopened.ClaimAsync(tournament.Id, pairing.Id, 1, handle, default).AsTask()));
            var session = claimed[0].Session;
            Require(claimed.All(claim => ReferenceEquals(claim.Session, session))
                && claimed.Select(claim => claim.Seat.Seat).Order().SequenceEqual(new[] { "P1", "P2" }),
                "Both entrants should claim their existing cold seats without a token.");
            var afterClaim = new InMemoryMatchSessionRegistry(engine, journal, recovery, players);
            foreach (var (_, seat) in claimed)
            {
                var resumed = await afterClaim.ReconnectAsync(roomId, seat.PlayerId, seat.ReconnectToken, default);
                Require(resumed.Player.Seat == seat.Seat, "Cold claim did not persist an entrant's reconnect token.");
            }
            Require(opened.EventSequence == 2 && session.EventSequence == 2 && session.Players.SequenceEqual(opened.Players),
                "Cold open must preserve both seats without another seat write.");
            Require((await resumes.FindUnfinishedAsync(roomId, default))?.ResumeErrorFor(session.Players[0]) == "TOURNAMENT_ROOM"
                && (await resumes.FindRemovalCandidateAsync(roomId, default))?.IsTournament == true,
                "Tournament rooms must remain under tournament control.");

            var decision = new TournamentGameLossDecision(1, session.Players[1], ForfeitReason: TournamentResultReason.NoShow);
            var finish = await ((IMatchTournamentAdjudicator)session).ApplyGameLossAsync("no-show", decision, default);
            Require(finish.Accepted, finish.ErrorMessage ?? "Tournament forfeit was rejected.");
            var result = await results.GetMatchResultAsync(roomId, default);
            Require(result is { Mode: MatchModes.Tournament, FinishReason: "TOURNAMENT_NO_SHOW" }
                && result.WinnerPlayerId == session.Players[0] && result.Players.All(player => player.RatingChange is null),
                "The terminal journal command must settle tournament history without rating changes.");
            foreach (var handle in session.Players)
                Require(await results.CountCompletedMatchesAsync(handle, default) == 0
                    && (await results.ListMatchResultsForPlayerAsync(handle, 10, default)).Any(match => match.RoomId == roomId),
                    "A no-show must stay in match history without counting toward ranked qualification.");
            var frame = await recovery.LoadAsync(roomId, default) ?? throw new InvalidOperationException("Missing recovery frame.");
            Require(frame.IsConsistent && (await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, engine, default)).Count == 0,
                "The terminal tournament journal could not be replayed.");
            Require((await results.GetLadderAsync(LadderRules.SeasonAt(result!.FinishedAtUtc), 10, null, default)).Entries
                .All(entry => !session.Players.Contains(entry.PlayerId)), "Tournament result changed the ladder.");

            await VerifyRankedGateRequiresCompletedTournamentGameAsync(tournaments, rooms, results,
                tournament.Id, pairing.Id, roomId, deck.Battlefields[0], format, matchIds);

            var winner = tournament.Entries.Single(entry => entry.Handle == result.WinnerPlayerId);
            tournament = await tournaments.RecordResultAsync(tournament.Id, pairing.Id,
                new(TournamentOutcome.Win, winner.Id, TournamentResultReason.NoShow, RoomId: roomId, EventSequence: frame.LastEventSequence),
                default);
            while (tournament.Status == TournamentStatus.Running)
            {
                var unplayed = tournament.Pairings.First(match => match.Id.Round == tournament.CurrentRound
                    && tournament.Results.All(saved => saved.PairingId != match.Id));
                tournament = await tournaments.RecordResultAsync(tournament.Id, unplayed.Id,
                    new(TournamentOutcome.DoubleLoss, null, TournamentResultReason.NoShow), default);
            }
        }

        // Use the same interruption decision as the recovery worker, leaving the original journal intact.
        var interrupted = await tournaments.CreateAsync(organizer,
            new("Interrupted SQL", TournamentFormat.Swiss, TournamentGameFormat.Constructed, 4), default);
        tournamentIds.Add(interrupted.Id);
        foreach (var handle in handles)
            await tournaments.RegisterAsync(interrupted.Id, handle, registration.Id, default);
        interrupted = await tournaments.StartAsync(interrupted.Id, organizer, default);
        var table = interrupted.Pairings[0].Id;
        var interruptedId = $"RB-STOP-{suffix.ToUpperInvariant()}";
        matchIds.Add(interruptedId);
        await tournaments.SaveRoomAsync(interrupted.Id, new(table, 1, interruptedId), default);
        var service = new TournamentRoomService(store, new InMemoryMatchSessionRegistry(engine, journal, recovery, players));
        var game = await service.OpenConstructedAsync(interrupted.Id, table, 1, default);
        var identities = new PostgresPlayerIdentityStore(dataSource);
        var oldName = game.Players[0];
        var newName = $"new-{suffix}";
        Require((await resumes.ListActiveRoomsAsync(default)).Any(row => row.RoomId == interruptedId)
            && await identities.RenameAsync(oldName, newName, default) == PlayerIdentityStatus.PlayerInMatch,
            "Open tournament rooms must still block renaming.");
        await tournaments.RecordResultAsync(interrupted.Id, table,
            new(TournamentOutcome.Interrupted, null, TournamentResultReason.RecoveryIncompatible), default);
        var cold = new PostgresDevelopmentMatchStore(dataSource);
        Require((await cold.ListActiveRoomsAsync(default)).All(row => row.RoomId != interruptedId)
            && await cold.FindUnfinishedAsync(interruptedId, default) is null,
            "An interrupted tournament table was still advertised as active.");
        Require(await identities.RenameAsync(oldName, newName, default) == PlayerIdentityStatus.Verified,
            "An interrupted tournament still blocks renaming.");
        try
        {
            var original = (await new PostgresMatchRecoveryStore(dataSource).LoadAsync(interruptedId, default))!;
            Require(original.IsConsistent && original.LastEventSequence == game.EventSequence
                && (await MatchActionLogReplayer.ValidateRecoveryFrameAsync(original, engine, default)).Count == 0,
                "Interrupting the table or renaming a player altered its original journal.");
        }
        finally
        {
            Require(await identities.RenameAsync(newName, oldName, default) == PlayerIdentityStatus.Verified, "Restore name failed.");
        }
    }

    private static async Task VerifyRankedGateRequiresCompletedTournamentGameAsync(TournamentService tournaments,
        TournamentRoomService rooms, IMatchResultStore results, Guid tournamentId, TournamentPairingId pairingId,
        string baseRoomId, string battlefield, TournamentGameFormat format, List<string> matchIds)
    {
        var cases = new List<(TournamentResultReason Reason, bool CompleteGame)>
        {
            (TournamentResultReason.Withdrawal, false),
            (TournamentResultReason.Disconnect, false)
        };
        if (format == TournamentGameFormat.ConstructedBestOfThree)
            cases.Add((TournamentResultReason.Disconnect, true));

        for (var index = 0; index < cases.Count; index++)
        {
            var (reason, completeGame) = cases[index];
            var attempt = index + 2;
            var roomId = $"{baseRoomId}-{attempt}";
            matchIds.Add(roomId);
            await tournaments.SaveRoomAsync(tournamentId, new(pairingId, attempt, roomId), default);
            var match = await rooms.OpenConstructedAsync(tournamentId, pairingId, attempt, default);
            var before = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var handle in match.Players)
                before[handle] = await results.CountCompletedMatchesAsync(handle, default);
            if (completeGame)
            {
                var chooser = match.SnapshotFor(match.Players[0]).Series!.PlayOrderChooserPlayerId!;
                await Submit(chooser, "order", new ChoosePlayOrderCommand(true));
                foreach (var handle in match.Players)
                    await Submit(handle, "field", new ChooseSeriesBattlefieldCommand(battlefield));
                foreach (var handle in match.Players)
                    Require((await match.ReadyAsync(handle, "ready", null, default)).Accepted, "Tournament ready failed.");
                await Submit(match.Players[0], "surrender", new SurrenderCommand());
            }

            var decision = new TournamentGameLossDecision(completeGame ? 2 : 1, match.Players[1], ForfeitReason: reason);
            var terminal = await ((IMatchTournamentAdjudicator)match).ApplyGameLossAsync("forfeit", decision, default);
            Require(terminal.Accepted, terminal.ErrorMessage ?? "Tournament forfeit failed.");
            Require((await results.GetMatchResultAsync(roomId, default))?.TournamentGameCompleted == completeGame,
                "The tournament result did not persist whether a game was completed.");
            foreach (var handle in match.Players)
                Require(await results.CountCompletedMatchesAsync(handle, default) == before[handle] + (completeGame ? 1 : 0)
                    && (await results.ListMatchResultsForPlayerAsync(handle, 10, default)).Any(result => result.RoomId == roomId),
                    "Ranked qualification must count tournament forfeits only after a completed game, for both seats.");

            async Task Submit(string player, string intent, GameCommand command)
            {
                var receipt = await match.SubmitAsync(player, intent, command, null, default);
                Require(receipt.Accepted, receipt.ErrorMessage ?? "Tournament setup command failed.");
            }
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
