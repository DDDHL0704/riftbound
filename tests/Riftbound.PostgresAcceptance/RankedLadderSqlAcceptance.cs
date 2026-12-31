using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;

internal static class RankedLadderSqlAcceptance
{
    internal static async Task RunAsync(NpgsqlDataSource dataSource, string output)
    {
        var suffix = Guid.NewGuid().ToString("N")[..18];
        var roomSuffix = suffix.ToUpperInvariant();
        var room = "SQL-RANKED-" + roomSuffix;
        var timeoutRoom = "SQL-RANKED-TIMEOUT-" + roomSuffix;
        var deadlineVoidRoom = "SQL-RANKED-VOID-" + roomSuffix;
        var banRoom = "SQL-RANKED-BAN-" + roomSuffix;
        var timeoutWinner = "winner-" + suffix;
        var timeoutLoser = "loser-" + suffix;
        var rewindRoom = "SQL-REWIND-RENAME-" + roomSuffix;
        var legacyRoom = "SQL-LEGACY-" + roomSuffix;
        var tournamentHistoryRoom = "SQL-TOURNAMENT-RECENT-" + roomSuffix;
        var voidRoom = "SQL-VOID-" + roomSuffix;
        var drawVoidRoom = "SQL-DRAW-VOID-" + roomSuffix;
        var drawKeepRoom = "SQL-DRAW-KEEP-" + roomSuffix;
        var afterDrawRoom = "SQL-AFTER-DRAW-" + roomSuffix;
        var renameRaceRoom = "SQL-VOID-RENAME-" + roomSuffix;
        var boostRooms = Enumerable.Range(1, 5).Select(index => $"SQL-BOOST-{index}-" + roomSuffix).ToArray();
        var voidAlice = "void-alice-" + suffix;
        var voidBob = "void-bob-" + suffix;
        var drawAlice = "draw-alice-" + suffix;
        var drawBob = "draw-bob-" + suffix;
        var drawCarol = "draw-carol-" + suffix;
        var renameLoser = "aa-void-loser-" + suffix;
        var renameLoserAfter = renameLoser + "-renamed";
        var renameWinner = "zz-void-winner-" + suffix;
        var boostAlice = "boost-alice-" + suffix;
        var boostBob = "boost-bob-" + suffix;
        var alice = "alice-" + suffix;
        var bob = "bob-" + suffix;
        var clock = new TestClock(DateTimeOffset.Parse("2026-12-31T15:59:59Z"));
        var results = new PostgresMatchResultStore(dataSource);
        var identities = new PostgresPlayerIdentityStore(dataSource);
        try
        {
            var registry = Registry();
            var session = await registry.GetOrCreateAsync(room, MatchSessionOptions.ForRanked(alice, bob), default);
            await session.EnsurePlayerAsync(alice, default);
            await session.EnsurePlayerAsync(bob, default);
            var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
            var deck = PreconstructedDeckCatalog.Build(catalog, OfficialDeckFormat.ChinaStandard20260724)
                .Single(item => item.Id == "lillia-lowcurve").Decklist;
            var submit = new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck, deck.RuneDeck, deck.Battlefields);
            foreach (var player in new[] { alice, bob })
            {
                var submitted = await session.SubmitDeckAsync(player, "deck", submit, null, default);
                Check(submitted.Accepted, $"Ranked deck rejected: {submitted.ErrorCode} {submitted.ErrorMessage}");
            }
            foreach (var player in new[] { alice, bob })
            {
                var ready = await session.ReadyAsync(player, "ready", null, default);
                Check(ready.Accepted, $"Ranked readiness rejected: {ready.ErrorCode} {ready.ErrorMessage}");
            }
            var finish = await session.SubmitAsync(bob, "resign", new SurrenderCommand(), null, default);
            Check(finish.Accepted, finish.ErrorMessage ?? "ranked surrender rejected");

            // No hub write is needed: the terminal journal command already settled the match.
            var result = await results.GetMatchResultAsync(room, default);
            Check(result is { Mode: "ranked" } && result.FinishedAtUtc == clock.GetUtcNow()
                && result.Players.All(player => player.LegendCardNo == deck.LegendCardNo), "missing ranked journal result");
            var december = LadderRules.SeasonAt(clock.GetUtcNow());
            await results.SetAvatarAsync(alice, deck.LegendCardNo, default);
            var page = await results.GetLadderAsync(december, 1, bob, default);
            Check(page.Entries is [{ Rating: 1016 }] && page.Entries[0].AvatarCardNo == deck.LegendCardNo
                && page.Me is { Rating: 984, Rank: 2 }, "incorrect ranked standings");

            var unranked = "new-" + suffix;
            var standings = await results.GetStandingsAsync(december.Id, [alice, bob, unranked], default);
            Check(standings[alice] is { Rating: 1016, Rank: 1 } && standings[alice].AvatarCardNo == deck.LegendCardNo
                && standings[bob] is { Rating: 984, Rank: 2 }
                && standings[unranked] is { Rating: LadderRules.StartingRating, Rank: null }, "incorrect batched standings");
            var profile = await results.GetPlayerProfileDataAsync(december.Id, alice, results, default);
            Check(profile.MatchStats is { TotalMatches: 1, Wins: 1, Losses: 0 }
                && profile.Standing is { Rating: 1016, Rank: 1, Wins: 1, Losses: 0 }
                && profile.Streak is { Won: true, Count: 1 }
                && profile.Modes is [{ Mode: MatchModes.Ranked, Matches: 1, Wins: 1 }]
                && profile.RatingHistory is [{ Rating: 1000 }, { Rating: 1016 }]
                && profile.RatingHistory[0].AtUtc == DateTimeOffset.Parse("2026-11-30T16:00:00Z"),
                "PostgreSQL profile did not read career and current-season results from one snapshot");

            clock.Advance(TimeSpan.FromSeconds(1));
            var restored = await Registry().GetOrCreateAsync(room, default);
            Check(restored.SnapshotFor(alice).Ranked, "ranked marker lost on restore");
            var duplicate = await restored.SubmitAsync(bob, "resign", new SurrenderCommand(), null, default);
            Check(duplicate.Accepted, "restored ranked duplicate rejected");
            var retry = MatchResultRecords.FromFinishedState(duplicate.State, clock.GetUtcNow());
            var secondStore = new PostgresMatchResultStore(dataSource);
            await Task.WhenAll(results.RecordFinalMatchResultAsync(retry, default).AsTask(),
                secondStore.RecordMatchResultAsync(retry, default).AsTask());
            var january = await secondStore.GetStandingAsync("2027-01", alice, default);
            var archived = await secondStore.GetStandingAsync(december.Id, alice, default);
            Check(january is { Rating: 1008, Rank: null, Wins: 0 } && archived is { Rating: 1016, Rank: 1, Wins: 1 },
                "retry changed Elo or previous season standings");
            Check((await secondStore.GetMatchResultAsync(room, default))!.Players.Single(player => player.PlayerId == alice)
                .RatingChange is { Delta: 16, Season: "2026-12" }, "rating change did not survive restart");

            await results.RecordMatchResultAsync(new(legacyRoom,
                [new(alice, "P1", 8, true), new(bob, "P2", 0, false)], alice, clock.GetUtcNow()), default);
            var recent = await results.ListMatchResultsForPlayerAsync(alice, 10, default);
            Check(recent.Count == 2 && recent[0].Mode is null && recent[0].Players.All(player => player.LegendCardNo is null
                && player.RatingChange is null), "legacy fields changed");
            Check(recent.All(match => match.Players.Count == 2 && match.Players.Any(player => player.PlayerId == alice)),
                "The one-query recent match read did not return both participant rows.");
            var legends = await results.ListPlayerLegendsAsync(alice, default);
            Check(legends is [{ Matches: 1, Wins: 1 }] && legends[0].LegendCardNo == deck.LegendCardNo,
                "legend stats counted legacy nulls");
            await results.SetAvatarAsync(alice, null, default);
            Check((await results.GetStandingAsync(december.Id, alice, default)).AvatarCardNo is null, "avatar was not cleared");

            // A rewind-enabled room restores the original result and its event messages into the retry cache.
            var rewind = await registry.GetOrCreatePlayerRoomAsync(rewindRoom, default);
            foreach (var player in new[] { alice, bob }) await rewind.EnsurePlayerAsync(player, default);
            foreach (var player in new[] { alice, bob })
                Check((await rewind.SubmitDeckAsync(player, "deck", submit, null, default)).Accepted, "rewind deck rejected");
            foreach (var player in new[] { alice, bob })
                Check((await rewind.ReadyAsync(player, "ready", null, default)).Accepted, "rewind readiness rejected");
            var rewindState = rewind.SnapshotFor(bob);
            var first = rewindState.ActivePlayerId;
            Check((await rewind.SubmitAsync(first, "mulligan", new MulliganCommand([]), null, default)).Accepted,
                "rewind first mulligan rejected");
            var second = first == alice ? bob : alice;
            Check((await rewind.SubmitAsync(second, "mulligan", new MulliganCommand([]), null, default)).Accepted,
                "rewind second mulligan rejected");
            var rewindFinish = await rewind.SubmitAsync(bob, "resign", new SurrenderCommand(), null, default);
            Check(rewindFinish.Accepted, rewindFinish.ErrorMessage ?? "rewind surrender rejected");
            await results.RecordMatchResultAsync(MatchResultRecords.FromFinishedState(rewindFinish.State, clock.GetUtcNow()), default);

            const string originalKey = "ranked-test-account";
            const string replacementKey = "replacement-account-key";
            var identity = new PlayerIdentityService(identities);
            Check((await identity.AuthenticateAsync(alice, originalKey, default)).Authenticated, "practice identity claim failed");
            Check(!await results.TrySetAccountAvatarAsync(alice, deck.LegendCardNo, originalKey, identity, default),
                "practice identity updated an avatar");
            // Promote a separate fresh identity through registration before the rename.
            await using (var clearPractice = dataSource.CreateCommand("delete from player_identity where handle=@handle"))
            {
                clearPractice.Parameters.AddWithValue("handle", alice);
                await clearPractice.ExecuteNonQueryAsync();
            }
            Check((await identity.RegisterAsync(alice, originalKey, default)).Authenticated,
                "could not register the account for the rename");
            Check(await results.TrySetAccountAvatarAsync(alice, deck.LegendCardNo, originalKey, identity, default),
                "registered account could not update its avatar");
            var replayReader = new MatchReplayReader(NullLogger<MatchReplayReader>.Instance, dataSource);
            var originalDirectory = (await replayReader.DirectoryAsync(room, alice, default)).Value
                ?? throw new InvalidOperationException("Missing finished ranked replay.");
            var beforeRename = (await replayReader.PageAsync(room, alice, originalDirectory.ReplayId, 1, 0, 1)).Value
                ?? throw new InvalidOperationException("Missing first ranked replay frame.");
            var renamed = alice + "-renamed";
            Check(await identities.RenameAsync(alice, renamed, default) == PlayerIdentityStatus.Verified,
                "could not rename after the match finished");
            var renamedHistory = await results.ListMatchResultsForPlayerAsync(renamed, 20, default);
            Check(renamedHistory.Count == 3 && renamedHistory.Any(match => match.RoomId == room
                    && match.Players.Any(player => player.PlayerId == renamed && player.RatingChange?.Delta == 16)
                    && match.Players.Any(player => player.PlayerId == bob))
                && renamedHistory.Any(match => match.RoomId == legacyRoom
                    && match.Players.Any(player => player.PlayerId == renamed)
                    && match.Players.Any(player => player.PlayerId == bob))
                && renamedHistory.Any(match => match.RoomId == rewindRoom
                    && match.Players.Any(player => player.PlayerId == renamed)
                    && match.Players.Any(player => player.PlayerId == bob))
                && (await results.ListMatchResultsForPlayerAsync(alice, 20, default)).Count == 0,
                "The single-query recent history did not follow the committed account rename: "
                    + JsonSerializer.Serialize(renamedHistory));
            var renamedProfile = await results.GetPlayerProfileDataAsync(december.Id, renamed, results, default);
            Check(renamedProfile.MatchStats is { TotalMatches: 3, Wins: 3 }
                && renamedProfile.Standing is { Rating: 1016, Rank: 1 }
                && renamedProfile.Modes.Any(row => row is { Mode: "", Matches: 1, Wins: 1 })
                && renamedProfile.Streak is { Won: true, Count: 3 },
                "PostgreSQL profile mixed renamed career results and current-season standings.");
            await results.RecordMatchResultAsync(new MatchResultRecord(tournamentHistoryRoom,
                [new(renamed, "P1", 1, false, ""), new(bob, "P2", 0, true)], bob, clock.GetUtcNow(), MatchModes.Tournament)
                { TournamentGameCompleted = false }, default);
            Check((await results.ListMatchResultsForPlayerAsync(renamed, 20, default))
                    .Single(match => match.RoomId == tournamentHistoryRoom) is { TournamentGameCompleted: false },
                "The one-query recent history did not preserve tournament completion metadata.");
            Check((await results.ListPlayerLegendsAsync(renamed, default)).All(row => !string.IsNullOrWhiteSpace(row.LegendCardNo)),
                "Blank legends appeared in player statistics.");
            var renamedResult = await results.GetMatchResultAsync(room, default);
            Check(renamedResult?.WinnerPlayerId == renamed
                && renamedResult.Players.Any(player => player.PlayerId == renamed && player.RatingChange?.PlayerId == renamed),
                "result and rating entry did not follow the account rename");
            var oldHandleRetry = await session.SubmitAsync(bob, "resign", new SurrenderCommand(), null, default);
            Check(oldHandleRetry is { Accepted: true, IsDuplicate: true },
                "finished ranked session did not return its saved terminal retry");
            await MatchResultRecords.RecordRankedFinishAsync(results, oldHandleRetry, clock);
            var afterRetry = await results.GetMatchResultAsync(room, default);
            Check(afterRetry?.WinnerPlayerId == renamed
                && afterRetry.Players.Any(player => player.PlayerId == renamed && player.RatingChange?.PlayerId == renamed),
                "a stale cached ranked retry replaced renamed result attribution");
            var replay = await Registry().GetOrCreateAsync(room, default);
            Check(replay.SnapshotFor(alice).Ranked, "historical replay inputs changed during rename");

            Check((await identity.RegisterAsync(alice, replacementKey, default)).Authenticated, "could not reclaim the old handle");
            // The replacement account knows the original player ID and the exact warm cache key.
            var forbidden = await replayReader.PageAsync(room, alice, originalDirectory.ReplayId, 1, 0, 1);
            Check(forbidden is { ErrorCode: "REPLAY_VIEW_FORBIDDEN", Value: null }
                && (await replayReader.DirectoryAsync(room, alice, default)) is { ErrorCode: "REPLAY_VIEW_FORBIDDEN", Value: null },
                "Reusing a retired handle granted access to another account's cached replay.");
            var currentDirectory = (await replayReader.DirectoryAsync(room, renamed, default)).Value
                ?? throw new InvalidOperationException("Renamed account lost its ranked replay.");
            var historyQuery = new PlayerHistoryQuery(renamed, 2, null, null, null, true);
            var pageOne = await results.ReadHistoryAsync(historyQuery, default);
            var pageTwo = await results.ReadHistoryAsync(historyQuery with { Before = pageOne.Next }, default);
            var allRows = pageOne.Items.Concat(pageTwo.Items).ToArray();
            Check(pageOne is { Total: 4, Items.Count: 2, Next: not null }
                && pageTwo is { Total: 4, Items.Count: 2, Next: null }
                && allRows.Select(row => row.Result.RoomId).SequenceEqual(new[] { tournamentHistoryRoom, rewindRoom, legacyRoom, room })
                && allRows.Where(row => row.ReplayAvailable).Select(row => row.Result.RoomId).SequenceEqual(new[] { rewindRoom, room }),
                "History skipped a same-time result or advertised a result without a board.");
            var rankedHistory = historyQuery with { Mode = MatchModes.Ranked, Won = true };
            Check((await results.ReadHistoryAsync(rankedHistory, default)) is
                { Total: 1, Items: [{ ReplayAvailable: true, Result.Players.Count: 2 }] }
                && (await results.ReadHistoryAsync(rankedHistory with { IncludeReplay = false }, default)) is
                    { Total: 1, Items: [{ ReplayAvailable: false, Result.Settings: null }] }
                && (await results.ReadHistoryAsync(rankedHistory with { Won = false }, default)).Total == 0
                && (await results.ReadHistoryAsync(historyQuery with { PlayerId = alice }, default)).Total == 0,
                "History filters or replay ownership failed after an account rename.");
            var afterRename = (await replayReader.PageAsync(room, renamed, currentDirectory.ReplayId, 1, 0, 1)).Value;
            Check(originalDirectory.SelfSeat == currentDirectory.SelfSeat
                && currentDirectory.Players.Single(p => p.PlayerId == alice).DisplayName == renamed
                && afterRename is not null && JsonElement.DeepEquals(beforeRename.Frames.Single().Frame, afterRename.Frames.Single().Frame),
                "Renaming the account changed its original replay perspective.");
            Check(!await results.TrySetAccountAvatarAsync(alice, deck.LegendCardNo, originalKey, identity, default)
                && (await results.GetStandingAsync(december.Id, alice, default)).AvatarCardNo is null
                && (await results.GetStandingAsync(december.Id, renamed, default)).AvatarCardNo == deck.LegendCardNo,
                "stale avatar credentials wrote to a different account after rename");

            var coldRewind = await Registry().GetOrCreateAsync(rewindRoom, default);
            var rewindRetry = await coldRewind.SubmitAsync(bob, "resign", new SurrenderCommand(), null, default);
            Check(rewindRetry is { Accepted: true, IsDuplicate: true, SuppressDuplicateReplay: true },
                "cold rewind recovery would broadcast a terminal command with retired handles");
            var rankedRetry = await replay.SubmitAsync(bob, "resign", new SurrenderCommand(), null, default);
            Check(rankedRetry is { Accepted: true, IsDuplicate: true, SuppressDuplicateReplay: true },
                "cold ranked recovery would broadcast a terminal command with retired handles");
            Check((await results.GetMatchResultAsync(rewindRoom, default))?.WinnerPlayerId == renamed,
                "cold rewind retry changed the canonical result");

            var boostStart = DateTimeOffset.Parse("2026-12-13T15:59:50Z");
            MatchResultRecord? fourth = null;
            for (var index = 0; index < boostRooms.Length; index++)
            {
                await results.RecordFinalMatchResultAsync(new(boostRooms[index],
                    [new(boostAlice, "P1", 8, true), new(boostBob, "P2", 0, false)], boostAlice,
                    boostStart.AddSeconds(index < 4 ? index : 10), MatchModes.Ranked), default);
                if (index == 3) fourth = await results.GetMatchResultAsync(boostRooms[index], default);
            }
            Check(fourth?.RatingSuppressedReason == "DAILY_OPPONENT_LIMIT"
                && fourth.Players.All(player => player.RatingChange is { Delta: 0, SuppressedReason: "DAILY_OPPONENT_LIMIT" }),
                "the fourth same-day ranked result did not suppress both ratings");
            var fifth = await results.GetMatchResultAsync(boostRooms[4], default);
            Check(fifth is { RatingSuppressedReason: null }
                && fifth.Players.Single(player => player.PlayerId == boostAlice).RatingChange?.Delta != 0,
                "Beijing midnight did not reset the daily ranked opponent count");
            Check(await results.VoidMatchAsync(boostRooms[0], "daily limit report", "admin-" + suffix, default)
                && (await results.GetMatchResultAsync(boostRooms[3], default)) is { RatingSuppressedReason: "DAILY_OPPONENT_LIMIT" } kept
                && kept.Players.All(player => player.RatingChange is { Delta: 0 }),
                "PostgreSQL recalculated a settled daily limit after a void");
            var boostProfile = await results.GetPlayerProfileDataAsync(december.Id, boostBob, results, default);
            Check(boostProfile.Streak is { Won: false, Count: 4 }
                && boostProfile.Modes is [{ Mode: MatchModes.Ranked, Matches: 4, Wins: 0 }]
                && boostProfile.RatingHistory.Count == 5 && boostProfile.RatingHistory[0].Rating == 1000
                && boostProfile.RatingHistory[1].AtUtc == boostStart.AddSeconds(1)
                && boostProfile.RatingHistory[2].Rating == boostProfile.RatingHistory[3].Rating
                && boostProfile.RatingHistory[^1].Rating == fifth!.Players.Single(p => p.PlayerId == boostBob).RatingChange!.After,
                "Profile missed a void or changed the recorded zero-delta or post-game rating.");

            await results.RecordFinalMatchResultAsync(new(voidRoom,
                [new(voidAlice, "P1", 8, true, "LEGEND-VOID-A"), new(voidBob, "P2", 0, false, "LEGEND-VOID-B")], voidAlice,
                DateTimeOffset.Parse("2026-12-13T12:00:00Z"), MatchModes.Ranked), default);
            var voidAliceOrder = (await results.GetStandingAsync("2026-12", voidAlice, default)).ReachedOrder;
            var audit = new PostgresAdminAuditStore(dataSource);
            Check(await results.VoidMatchAsync(voidRoom, "verified report", "admin-" + suffix, default),
                "PostgreSQL did not void the ranked match");
            Check(await results.VoidMatchAsync(voidRoom, "retry", "other-admin", default),
                "PostgreSQL repeated void request was not idempotent");
            var voided = await results.GetMatchResultAsync(voidRoom, default);
            var voidHistory = new PlayerHistoryQuery(voidAlice, 20, null, MatchModes.Ranked, null, true);
            Check((await results.ReadHistoryAsync(voidHistory, default)) is
                    { Total: 1, Items: [{ ReplayAvailable: false, Result.Voided: true }] }
                && (await results.ReadHistoryAsync(voidHistory with { Won = true }, default)).Total == 0
                && (await results.ReadHistoryAsync(voidHistory with { Won = false }, default)).Total == 0,
                "A voided result must be visible only without the win/loss filter.");
            Check(voided is { Voided: true, VoidReason: "verified report", VoidedBy: var voidActor }
                && voidActor == "admin-" + suffix
                && (await results.GetStandingAsync("2026-12", voidAlice, default)) is
                    { Rating: LadderRules.StartingRating, Games: 0, Rank: null } rolledBack
                && rolledBack.ReachedOrder == voidAliceOrder
                && (await results.GetStandingAsync("2026-12", voidBob, default)) is { Rating: LadderRules.StartingRating, Games: 0, Rank: null },
                "PostgreSQL void did not restore both standings or preserve its audit fields");
            Check(await results.GetPlayerMatchStatsAsync(voidAlice, default)
                    == new PlayerMatchStatsRecord(voidAlice, 0, 0, 0, 0)
                && (await results.ListPlayerLegendsAsync(voidAlice, default)).Count == 0
                && (await results.ListLeaderboardAsync(100, default)).All(entry => entry.PlayerId != voidAlice && entry.PlayerId != voidBob)
                && (await results.ListMatchResultsForPlayerAsync(voidAlice, 10, default)) is [{ Voided: true }],
                "PostgreSQL counted a voided match in player stats or hid its voided history receipt");
            var decemberWindow = LadderRules.GetSeasonWindow("2026-12")!;
            Check((await results.GetLegendStatsAsync(decemberWindow, default)).Legends.All(legend => legend.LegendCardNo != "LEGEND-VOID-A")
                && (await results.ListLegendMatchesAsync(decemberWindow, ["LEGEND-VOID-A"], 10, default)).Count == 0,
                "PostgreSQL included a voided result in home legend stats");
            Check(!(await results.GetLadderAsync(LadderRules.SeasonAt(DateTimeOffset.Parse("2026-12-13T12:00:00Z")),
                    100, voidAlice, default)).Entries.Any(entry => entry.PlayerId == voidAlice),
                "PostgreSQL kept players with only voided ranked games on the ladder");
            Check((await audit.ListAsync(10, default)).Any(entry => entry.Action == "void-match"
                    && entry.Target == voidRoom && entry.Reason == "verified report"),
                "PostgreSQL admin audit did not survive a fresh store read");

            var drawAt = DateTimeOffset.Parse("2026-12-13T13:00:00Z");
            await results.RecordFinalMatchResultAsync(new(drawVoidRoom,
                [new(drawAlice, "P1", 1, false), new(drawBob, "P2", 1, false)], null, drawAt, MatchModes.Ranked), default);
            await results.RecordFinalMatchResultAsync(new(drawKeepRoom,
                [new(drawAlice, "P1", 1, false), new(drawCarol, "P2", 1, false)], null, drawAt.AddSeconds(1), MatchModes.Ranked), default);
            var drawPlayersBefore = (await results.GetLadderAsync(LadderRules.SeasonAt(drawAt), 100, null, default))
                .Entries.Where(entry => entry.PlayerId == drawAlice || entry.PlayerId == drawBob || entry.PlayerId == drawCarol)
                .Select(entry => entry.PlayerId).ToArray();
            Check(drawPlayersBefore.SequenceEqual([drawAlice, drawBob, drawCarol]),
                "PostgreSQL did not apply the shared same-rating tie order before voiding");
            Check(await results.VoidMatchAsync(drawVoidRoom, "draw report", "admin-" + suffix, default),
                "PostgreSQL did not void a draw");
            var drawBobStanding = await results.GetStandingAsync("2026-12", drawBob, default);
            var drawAliceStanding = await results.GetStandingAsync("2026-12", drawAlice, default);
            var drawCarolStanding = await results.GetStandingAsync("2026-12", drawCarol, default);
            var drawPlayersAfter = (await results.GetLadderAsync(LadderRules.SeasonAt(drawAt), 100, null, default))
                .Entries.Where(entry => entry.PlayerId == drawAlice || entry.PlayerId == drawBob || entry.PlayerId == drawCarol)
                .Select(entry => entry.PlayerId).ToArray();
            Check(drawBobStanding is { Games: 0, Wins: 0, Losses: 0, Rank: null }
                && drawAliceStanding is { Games: 1, Wins: 0, Losses: 0, Rank: not null }
                && drawCarolStanding is { Games: 1, Wins: 0, Losses: 0, Rank: not null }
                && drawPlayersAfter.SequenceEqual([drawAlice, drawCarol]),
                "Voiding a PostgreSQL draw added a loss, kept an ineligible player, or changed an equal-rating order");
            await results.RecordFinalMatchResultAsync(new(afterDrawRoom,
                [new(drawAlice, "P1", 0, false), new(drawCarol, "P2", 8, true)], drawCarol,
                drawAt.AddSeconds(2), MatchModes.Ranked), default);
            Check(await results.VoidMatchAsync(drawKeepRoom, "second draw report", "admin-" + suffix, default)
                && (await results.GetStandingAsync("2026-12", drawAlice, default)).Losses == 1,
                "Voiding a PostgreSQL draw removed an unrelated loss");

            Check((await identities.RegisterAsync(renameLoser, PlayerKeyHasher.Hash("void-race-account"), default))
                    == PlayerIdentityStatus.Registered
                && (await identities.RegisterAsync(renameLoserAfter, PlayerKeyHasher.Hash("void-race-target"), default))
                    == PlayerIdentityStatus.Registered
                && (await identities.RegisterAsync(renameWinner, PlayerKeyHasher.Hash("void-winner-account"), default))
                    == PlayerIdentityStatus.Registered,
                "could not register accounts for the void/rename race");
            await results.RecordFinalMatchResultAsync(new(renameRaceRoom,
                [new(renameWinner, "P1", 8, true), new(renameLoser, "P2", 0, false)], renameWinner,
                DateTimeOffset.Parse("2026-12-13T14:00:00Z"), MatchModes.Ranked), default);
            await VerifyVoidWaitsForRenameAsync();
            var renamedVoid = await results.GetMatchResultAsync(renameRaceRoom, default);
            Check(renamedVoid is { Voided: true }
                && renamedVoid.Players.Any(player => player.PlayerId == renameLoserAfter
                    && player.RatingChange?.PlayerId == renameLoserAfter)
                && await results.GetStandingAsync("2026-12", renameLoserAfter, default) is
                    { Rating: LadderRules.StartingRating, Games: 0, Rank: null },
                "void and rename left a stale old-name ladder adjustment");

            var timeout = (MatchSession)await OpenRankedAsync(timeoutRoom);
            var actor = timeout.ReadRankedClock()!.Clock.RunningPlayerIds.Single();
            clock.Advance(TimeSpan.FromTicks(4_000));
            var decision = new TournamentGameLossDecision(1, timeoutLoser, RankedFinishReasons.Timeout);
            var timeoutId = $"timeout:{timeoutRoom}:{timeoutLoser}:{RankedFinishReasons.Timeout}";
            var loss = await timeout.ApplyGameLossAsync(timeoutId, decision, default);
            Check(loss.Accepted && loss.State.WinnerPlayerId == timeoutWinner,
                "ranked timeout decision did not finish the room");
            // Verify the journal transaction itself recorded the reason and settled the ladder.
            var timeoutResult = await secondStore.GetMatchResultAsync(timeoutRoom, default);
            Check(timeoutResult?.FinishReason == RankedFinishReasons.Timeout
                && timeoutResult.Players.Single(player => player.PlayerId == timeoutWinner).RatingChange?.Delta == 16,
                "ranked timeout result or rating was not stored");
            var timeoutFrame = await new PostgresMatchRecoveryStore(dataSource).LoadAsync(timeoutRoom, default);
            Check(timeoutFrame?.Commands.Last().RankedPlayerElapsedTicks?.GetValueOrDefault(actor) == 4_000,
                "ranked timeout did not round-trip the fractional clock through PostgreSQL");
            var restoredTimeout = (MatchSession)await Registry().GetOrCreateAsync(timeoutRoom, default);
            var retriedLoss = await new MatchTournamentAdjudicationService(secondStore, clock)
                .ApplyGameLossAsync(restoredTimeout, timeoutId, decision, default);
            Check(retriedLoss.IsDuplicate && retriedLoss.Events.Single().Payload["reason"] is RankedFinishReasons.Timeout,
                "ranked timeout replay did not return the original reason");

            var closed = await OpenRankedAsync(deadlineVoidRoom);
            var storage = new PostgresDevelopmentMatchStore(dataSource);
            const string banClosure = "OPPONENT_UNAVAILABLE";
            Check(!await storage.CloseUnstartedMatchmakingAsync(deadlineVoidRoom, banClosure, default),
                "a ban closed a ranked match after play started");
            var pending = await registry.CreatePairAsync(banRoom, MatchSessionOptions.ForRanked(timeoutWinner, timeoutLoser),
                timeoutWinner, timeoutLoser, default);
            var afterRestart = Registry();
            Check(await afterRestart.CloseUnfinishedRoomAsync(banRoom,
                    token => storage.CloseUnstartedMatchmakingAsync(banRoom, banClosure, token), default)
                == DevelopmentMatchRemoval.Removed && await results.GetMatchResultAsync(banRoom, default) is null,
                "a cold pregame ranked closure did not release the seats without settlement");
            // The database has committed but the original registry still has the live pair.
            Check(pending.Session.IsUnfinished
                && !await storage.CloseUnstartedMatchmakingAsync(banRoom, "MATCHMAKING_READY_TIMEOUT", default)
                && await registry.CloseUnfinishedRoomAsync(banRoom,
                    token => storage.CloseUnstartedMatchmakingAsync(banRoom, banClosure, token), default)
                    == DevelopmentMatchRemoval.Removed && !pending.Session.IsUnfinished,
                "a pregame retry must detach only for the same committed reason");
            try
            {
                await Registry().GetOrCreateAsync(banRoom, default);
                throw new InvalidOperationException("the pregame ranked room reopened after restart");
            }
            catch (MatchSessionException exception) when (exception.Code == ErrorCodes.MatchNotFound) { }

            var removal = await storage.FindRemovalCandidateAsync(deadlineVoidRoom, default);
            Check(removal is { IsRanked: true, State: null } && removal.HasParticipant(timeoutLoser),
                "the manual-removal query did not identify the ranked room without loading its full snapshot");
            Check(await storage.VoidUnfinishedRankedAsync(deadlineVoidRoom, RankedFinishReasons.SimultaneousDeadline, default)
                && !await storage.VoidUnfinishedRankedAsync(deadlineVoidRoom, RankedFinishReasons.BothDisconnected, default),
                "a different ranked void reason was accepted as a retry");
            var voidOutcome = await registry.CloseUnfinishedRoomAsync(deadlineVoidRoom,
                token => storage.VoidUnfinishedRankedAsync(deadlineVoidRoom, RankedFinishReasons.SimultaneousDeadline, token),
                default);
            Check(voidOutcome == DevelopmentMatchRemoval.Removed && !closed.IsUnfinished
                && await results.GetMatchResultAsync(deadlineVoidRoom, default) is null,
                "simultaneous deadlines did not close the room without settlement");
            await using (var tombstone = dataSource.CreateCommand(
                "select reason from development_removed_rooms where room_id = @room;"))
            {
                tombstone.Parameters.AddWithValue("room", deadlineVoidRoom);
                Check((await tombstone.ExecuteScalarAsync()) as string == RankedFinishReasons.SimultaneousDeadline,
                    "the ranked room tombstone did not store the supplied closure reason");
            }
            try
            {
                await Registry().GetOrCreateAsync(deadlineVoidRoom, default);
                throw new InvalidOperationException("voided ranked match reopened after restart");
            }
            catch (MatchSessionException exception) when (exception.Code == ErrorCodes.MatchNotFound) { }
            await using (var history = dataSource.CreateCommand("""
                select count(*) from command_log where match_id = @room;
                """))
            {
                history.Parameters.AddWithValue("room", deadlineVoidRoom);
                Check((long)(await history.ExecuteScalarAsync())! > 0, "voiding removed accepted history");
            }

            async Task<IMatchSession> OpenRankedAsync(string id)
            {
                var match = await registry.GetOrCreateAsync(id,
                    MatchSessionOptions.ForRanked(timeoutWinner, timeoutLoser), default);
                var players = new[] { timeoutWinner, timeoutLoser };
                foreach (var player in players) await match.EnsurePlayerAsync(player, default);
                foreach (var player in players)
                    Check((await match.SubmitDeckAsync(player, "deck", submit, null, default)).Accepted,
                        "ranked test deck rejected");
                foreach (var player in players)
                    Check((await match.ReadyAsync(player, "ready", null, default)).Accepted, "ranked readiness rejected");
                return match;
            }

            Directory.CreateDirectory(output);
            await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { page, january, archived, legends }));
        }
        finally
        {
            await using var cleanup = dataSource.CreateCommand("""
                delete from development_removed_rooms where room_id in (@deadline_void, @ban_room);
                delete from matches where match_id in (@room, @legacy, @rewind, @timeout, @deadline_void, @ban_room, @void, @draw_void, @draw_keep, @after_draw, @rename_race, @tournament_history)
                    or match_id = any(@boost_rooms);
                delete from ladder_standings where player_id in (@alice, @bob, @renamed, @void_alice, @void_bob,
                    @draw_alice, @draw_bob, @draw_carol, @rename_loser, @rename_loser_after, @rename_winner,
                    @boost_alice, @boost_bob, @timeout_winner, @timeout_loser);
                delete from player_avatars where player_id in (@alice, @renamed);
                delete from player_identity where handle in (@alice, @renamed, @rename_loser, @rename_loser_after, @rename_winner);
                delete from anti_cheat_admin_audit where target in (@void, @rename_race, @draw_void, @draw_keep) or target=any(@boost_rooms);
                """);
            cleanup.Parameters.AddWithValue("room", room);
            cleanup.Parameters.AddWithValue("rewind", rewindRoom);
            cleanup.Parameters.AddWithValue("timeout", timeoutRoom);
            cleanup.Parameters.AddWithValue("deadline_void", deadlineVoidRoom);
            cleanup.Parameters.AddWithValue("ban_room", banRoom);
            cleanup.Parameters.AddWithValue("timeout_winner", timeoutWinner);
            cleanup.Parameters.AddWithValue("timeout_loser", timeoutLoser);
            cleanup.Parameters.AddWithValue("legacy", legacyRoom);
            cleanup.Parameters.AddWithValue("tournament_history", tournamentHistoryRoom);
            cleanup.Parameters.AddWithValue("alice", alice);
            cleanup.Parameters.AddWithValue("bob", bob);
            cleanup.Parameters.AddWithValue("renamed", alice + "-renamed");
            cleanup.Parameters.AddWithValue("void", voidRoom);
            cleanup.Parameters.AddWithValue("draw_void", drawVoidRoom);
            cleanup.Parameters.AddWithValue("draw_keep", drawKeepRoom);
            cleanup.Parameters.AddWithValue("after_draw", afterDrawRoom);
            cleanup.Parameters.AddWithValue("rename_race", renameRaceRoom);
            cleanup.Parameters.AddWithValue("boost_rooms", boostRooms);
            cleanup.Parameters.AddWithValue("void_alice", voidAlice);
            cleanup.Parameters.AddWithValue("void_bob", voidBob);
            cleanup.Parameters.AddWithValue("draw_alice", drawAlice);
            cleanup.Parameters.AddWithValue("draw_bob", drawBob);
            cleanup.Parameters.AddWithValue("draw_carol", drawCarol);
            cleanup.Parameters.AddWithValue("rename_loser", renameLoser);
            cleanup.Parameters.AddWithValue("rename_loser_after", renameLoserAfter);
            cleanup.Parameters.AddWithValue("rename_winner", renameWinner);
            cleanup.Parameters.AddWithValue("boost_alice", boostAlice);
            cleanup.Parameters.AddWithValue("boost_bob", boostBob);
            await cleanup.ExecuteNonQueryAsync();
        }

        async Task VerifyVoidWaitsForRenameAsync()
        {
            await using var connection = await dataSource.OpenConnectionAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            int blockingPid;
            await using (var backend = new NpgsqlCommand("select pg_backend_pid()", connection, transaction))
                blockingPid = Convert.ToInt32(await backend.ExecuteScalarAsync());
            await using (var removeTarget = new NpgsqlCommand(
                "delete from player_identity where handle=@handle", connection, transaction))
            {
                removeTarget.Parameters.AddWithValue("handle", renameLoserAfter);
                Check(await removeTarget.ExecuteNonQueryAsync() == 1, "could not reserve the rename target handle");
            }

            var renameTask = identities.RenameAsync(renameLoser, renameLoserAfter, default).AsTask();
            var renamePid = await WaitForBlockedQueryAsync(
                "update player_identity set handle=", blockingPid);
            if (renamePid is null || renameTask.IsCompleted)
                throw new InvalidOperationException(
                    "PostgreSQL rename did not reach the reserved target while holding its source account lock");
            var voidTask = results.VoidMatchAsync(renameRaceRoom, "rename race", "admin-" + suffix, default).AsTask();
            Check(await WaitForBlockedQueryAsync("select handle from player_identity", renamePid.Value) is not null
                && !voidTask.IsCompleted,
                "PostgreSQL void did not wait for a participant account rename");

            await transaction.CommitAsync();
            Check(await renameTask == PlayerIdentityStatus.Verified,
                "PostgreSQL account rename failed during a pending void");
            Check(await voidTask, "PostgreSQL void failed after a participant was renamed");
        }

        async Task<int?> WaitForBlockedQueryAsync(string queryPrefix, int blockerPid)
        {
            for (var attempt = 0; attempt < 300; attempt++)
            {
                await using var waiting = dataSource.CreateCommand("""
                    select activity.pid from pg_stat_activity activity
                    where activity.wait_event_type = 'Lock'
                      and activity.query like @query_prefix || '%'
                      and @blocking_pid = any(pg_blocking_pids(activity.pid))
                    limit 1;
                    """);
                waiting.Parameters.AddWithValue("query_prefix", queryPrefix);
                waiting.Parameters.AddWithValue("blocking_pid", blockerPid);
                if (await waiting.ExecuteScalarAsync() is int pid) return pid;
                await Task.Delay(10);
            }
            return null;
        }

        InMemoryMatchSessionRegistry Registry() => new(new CoreRuleEngine(), new PostgresMatchJournal(dataSource),
            new PostgresMatchRecoveryStore(dataSource), new PostgresMatchPlayerStore(dataSource), MatchSessionOptions.Default,
            timeProvider: clock);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class TestClock(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset now = initial;
        public override DateTimeOffset GetUtcNow() => now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => now.UtcTicks;
        public void Advance(TimeSpan elapsed) => now += elapsed;
    }
}
