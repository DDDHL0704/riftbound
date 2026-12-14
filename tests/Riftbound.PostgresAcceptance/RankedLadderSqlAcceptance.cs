using System.Text.Json;
using Npgsql;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;

internal static class RankedLadderSqlAcceptance
{
    internal static async Task RunAsync(NpgsqlDataSource dataSource, string output)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var roomSuffix = suffix.ToUpperInvariant();
        var room = "SQL-RANKED-" + roomSuffix;
        var timeoutRoom = "SQL-RANKED-TIMEOUT-" + roomSuffix;
        var voidRoom = "SQL-RANKED-VOID-" + roomSuffix;
        var timeoutWinner = "winner-" + suffix;
        var timeoutLoser = "loser-" + suffix;
        var rewindRoom = "SQL-REWIND-RENAME-" + roomSuffix;
        var legacyRoom = "SQL-LEGACY-" + roomSuffix;
        var alice = "alice-" + suffix;
        var bob = "bob-" + suffix;
        var clock = new TestClock(DateTimeOffset.Parse("2026-12-31T15:59:59Z"));
        var results = new PostgresMatchResultStore(dataSource);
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

            var identities = new PostgresPlayerIdentityStore(dataSource);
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
            var renamed = alice + "-renamed";
            Check(await identities.RenameAsync(alice, renamed, default) == PlayerIdentityStatus.Verified,
                "could not rename after the match finished");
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

            var timeout = await OpenRankedAsync(timeoutRoom);
            var decision = new TournamentGameLossDecision(1, timeoutLoser, RankedFinishReasons.Timeout);
            var timeoutId = $"timeout:{timeoutRoom}:{timeoutLoser}:{RankedFinishReasons.Timeout}";
            var loss = await ((MatchSession)timeout).ApplyGameLossAsync(timeoutId, decision, default);
            Check(loss.Accepted && loss.State.WinnerPlayerId == timeoutWinner,
                "ranked timeout decision did not finish the room");
            // Verify the journal transaction itself recorded the reason and settled the ladder.
            var timeoutResult = await secondStore.GetMatchResultAsync(timeoutRoom, default);
            Check(timeoutResult?.FinishReason == RankedFinishReasons.Timeout
                && timeoutResult.Players.Single(player => player.PlayerId == timeoutWinner).RatingChange?.Delta == 16,
                "ranked timeout result or rating was not stored");
            var restoredTimeout = (MatchSession)await Registry().GetOrCreateAsync(timeoutRoom, default);
            var retriedLoss = await new MatchTournamentAdjudicationService(secondStore, clock)
                .ApplyGameLossAsync(restoredTimeout, timeoutId, decision, default);
            Check(retriedLoss.IsDuplicate && retriedLoss.Events.Single().Payload["reason"] is RankedFinishReasons.Timeout,
                "ranked timeout replay did not return the original reason");

            var voided = await OpenRankedAsync(voidRoom);
            var storage = new PostgresDevelopmentMatchStore(dataSource);
            var removal = await storage.FindRemovalCandidateAsync(voidRoom, default);
            Check(removal is { IsRanked: true, State: null } && removal.HasParticipant(timeoutLoser),
                "the manual-removal query did not identify the ranked room without loading its full snapshot");
            var voidOutcome = await registry.CloseUnfinishedRoomAsync(voidRoom,
                token => storage.VoidUnfinishedRankedAsync(voidRoom, RankedFinishReasons.SimultaneousDeadline, token),
                default);
            Check(voidOutcome == DevelopmentMatchRemoval.Removed && !voided.IsUnfinished
                && await results.GetMatchResultAsync(voidRoom, default) is null,
                "simultaneous deadlines did not close the room without settlement");
            await using (var tombstone = dataSource.CreateCommand(
                "select reason from development_removed_rooms where room_id = @room;"))
            {
                tombstone.Parameters.AddWithValue("room", voidRoom);
                Check((await tombstone.ExecuteScalarAsync()) as string == RankedFinishReasons.SimultaneousDeadline,
                    "the ranked room tombstone did not store the supplied closure reason");
            }
            try
            {
                await Registry().GetOrCreateAsync(voidRoom, default);
                throw new InvalidOperationException("voided ranked match reopened after restart");
            }
            catch (MatchSessionException exception) when (exception.Code == ErrorCodes.MatchNotFound) { }
            await using (var kept = dataSource.CreateCommand("""
                select count(*) from command_log where match_id = @room;
                """))
            {
                kept.Parameters.AddWithValue("room", voidRoom);
                Check((long)(await kept.ExecuteScalarAsync())! > 0, "voiding removed accepted history");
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
                delete from development_removed_rooms where room_id = @void;
                delete from matches where match_id in (@room, @legacy, @rewind, @timeout, @void);
                delete from ladder_standings where player_id in (@alice, @bob, @renamed, @timeout_winner, @timeout_loser);
                delete from player_avatars where player_id in (@alice, @renamed);
                delete from player_identity where handle in (@alice, @renamed);
                """);
            cleanup.Parameters.AddWithValue("room", room);
            cleanup.Parameters.AddWithValue("rewind", rewindRoom);
            cleanup.Parameters.AddWithValue("timeout", timeoutRoom);
            cleanup.Parameters.AddWithValue("void", voidRoom);
            cleanup.Parameters.AddWithValue("timeout_winner", timeoutWinner);
            cleanup.Parameters.AddWithValue("timeout_loser", timeoutLoser);
            cleanup.Parameters.AddWithValue("legacy", legacyRoom);
            cleanup.Parameters.AddWithValue("alice", alice);
            cleanup.Parameters.AddWithValue("bob", bob);
            cleanup.Parameters.AddWithValue("renamed", alice + "-renamed");
            await cleanup.ExecuteNonQueryAsync();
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
        public void Advance(TimeSpan elapsed) => now += elapsed;
    }
}
