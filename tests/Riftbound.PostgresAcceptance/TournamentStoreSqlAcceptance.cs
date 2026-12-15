using System.Text.Json;
using Npgsql;
using Riftbound.CardCatalog;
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
        try
        {
            foreach (var handle in handles)
                Require(await identities.RegisterAsync(handle, "test-hash", default) == PlayerIdentityStatus.Registered,
                    "Account registration failed.");

            var first = (await service.CreateAsync(handles[0], settings, default)).Id;
            tournamentIds.Add(first);
            var second = (await service.CreateAsync(handles[0], settings, default)).Id;
            tournamentIds.Add(second);
            foreach (var handle in handles.Skip(1).Take(4))
                await service.RegisterAsync(first, handle, null, default);

            var races = await Task.WhenAll(Enroll(first), Enroll(second));
            Require(races.Count(accepted => accepted) == 1, "The same account registered in both tournaments.");
            var booked = await postgres.FindActiveTournamentAsync(handles[^1], default);
            Require(booked == (races[0] ? first : second), "Active membership differs from the winning registration.");
            await service.WithdrawAsync(booked!.Value, handles[^1], default);
            Require(await postgres.FindActiveTournamentAsync(handles[^1], default) is null, "Withdrawal retained membership.");

            var starts = await Task.WhenAll(service.StartAsync(first, handles[0], default).AsTask(),
                service.StartAsync(first, handles[0], default).AsTask());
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
            Require(afterRestart.Rooms.Single() == room && afterRestart.Entries.Any(entry => entry.Handle == renamed)
                && afterRestart.Organizer == renamedOrganizer, "Restart lost a room reservation or a renamed account.");
            var recoveredService = new TournamentService(reopened, identities, new PostgresAccountDeckStore(dataSource), TimeProvider.System);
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
            var finished = (await reopened.FindAsync(first, default))!;
            var expected = (await memory.FindAsync(first, default))!;
            Require(finished.Status == TournamentStatus.Finished && finished.Version == expected.Version,
                "Store implementations disagree on final status.");
            Require(JsonSerializer.Serialize(TournamentService.Standings(finished))
                == JsonSerializer.Serialize(TournamentService.Standings(expected)), "Store implementations disagree on standings.");
            Require(await reopened.FindActiveTournamentAsync(renamed, default) is null
                && (await reopened.ListAsync(TournamentStatus.Finished, default)).Any(state => state.Id == first),
                "Finishing did not release membership or list the tournament.");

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

            Directory.CreateDirectory(output);
            await File.WriteAllTextAsync(Path.Combine(output, "tournament-store.json"), JsonSerializer.Serialize(new
            {
                status = "PASSED",
                entrants = finished.Entries.Count(entry => entry.Seed is not null),
                rounds = finished.Rounds.Length,
                results = finished.Results.Length
            }));
            Console.WriteLine("Tournament SQL store preserved enrollment, rename, room, results and standings.");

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
                delete from tournaments where id = any(@tournaments);
                delete from player_identity where handle = any(@handles);
                """);
            cleanup.Parameters.AddWithValue("tournaments", tournamentIds.ToArray());
            cleanup.Parameters.AddWithValue("handles", handles.Append(renamed).Append(renamedOrganizer).ToArray());
            await cleanup.ExecuteNonQueryAsync();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
