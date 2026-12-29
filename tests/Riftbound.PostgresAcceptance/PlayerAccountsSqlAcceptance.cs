using System.Text.Json;
using Npgsql;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;

internal static class PlayerAccountsSqlAcceptance
{
    private const string AccountKey = "test-account-key-1234";
    private const string OtherKey = "other-account-key-5678";

    public static async Task RunAsync(NpgsqlDataSource dataSource, string output)
    {
        var registrationHandle = $"注册-{Guid.NewGuid():N}"[..24];
        var signInHandle = $"登录-{Guid.NewGuid():N}"[..24];
        var practiceHandle = $"练习-{Guid.NewGuid():N}"[..24];
        var preMigrationHandle = $"旧账号-{Guid.NewGuid():N}"[..24];
        var banHandle = $"封禁-{Guid.NewGuid():N}"[..24];
        try
        {
            await CheckRegistrationAsync(dataSource, registrationHandle);
            await CheckSignInAsync(dataSource, signInHandle);
            await CheckDisplayNamesAsync(dataSource);
            await CheckTemporaryBanAsync(dataSource, banHandle);
            await CheckVoidedGameAsync(dataSource);
            await CheckSocialEligibilityAsync(dataSource, signInHandle, practiceHandle, preMigrationHandle);
            await CheckRenameTransactionAsync(dataSource);
            // A finished sealed room stays under the names it was played with, and its pools still go to the same people.
            await SealedSeriesSqlAcceptance.RunAsync(dataSource, Path.Combine(output, "renamed-sealed-pools"), poolReuseOnly: true);
            await CheckIssueReportsAsync(dataSource);
            await CheckReportedMatchClosureAsync(dataSource);
        }
        finally
        {
            await using var connection = await dataSource.OpenConnectionAsync();
            await using var command = new NpgsqlCommand("""
                delete from anti_cheat_admin_audit where target=@ban_handle;
                delete from player_avatars where player_id = any(@handles);
                delete from player_identity where handle = any(@handles);
                """, connection);
            command.Parameters.AddWithValue("ban_handle", banHandle);
            command.Parameters.AddWithValue("handles", new[] { registrationHandle, signInHandle, practiceHandle, preMigrationHandle, banHandle });
            await command.ExecuteNonQueryAsync();
        }

        Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(output, "receipt.json"), JsonSerializer.Serialize(new
        {
            registration = "PASSED",
            signIn = "PASSED",
            reportedMatchClosure = "PASSED"
        }));
    }

    private static async Task CheckRegistrationAsync(NpgsqlDataSource dataSource, string handle)
    {
        var first = new PlayerIdentityService(new PostgresPlayerIdentityStore(dataSource));
        var second = new PlayerIdentityService(new PostgresPlayerIdentityStore(dataSource));

        // Separate store instances can only agree on the winner through the database.
        var results = await Task.WhenAll(
            first.RegisterAsync(handle, AccountKey, default).AsTask(),
            second.RegisterAsync(handle, OtherKey, default).AsTask());
        Check(results.Count(result => result is { Authenticated: true, Status: PlayerIdentityStatus.Registered }) == 1
            && results.Count(result => result is { Authenticated: false, Status: PlayerIdentityStatus.HandleClaimed }) == 1,
            "Concurrent PostgreSQL registration must have exactly one winner.");

        var winnerKey = results[0].Authenticated ? AccountKey : OtherKey;
        var loserKey = results[0].Authenticated ? OtherKey : AccountKey;
        Check(await first.RegisterAsync(handle, winnerKey, default)
            == new PlayerIdentityResult(false, PlayerIdentityStatus.HandleClaimed, handle),
            "PostgreSQL accepted duplicate registration with the winning key.");
        Check(await second.VerifyAsync(handle, winnerKey, default)
            && !await second.VerifyAsync(handle, loserKey, default),
            "PostgreSQL registration did not preserve the winning key.");
    }

    private static async Task CheckDisplayNamesAsync(NpgsqlDataSource dataSource)
    {
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var alice = "a" + suffix;
        var bob = "b" + suffix;
        var renamed = "c" + suffix;
        var race = "d" + suffix;
        var name = "Rain" + suffix;
        var key = PlayerKeyHasher.Hash(AccountKey);
        var first = new PostgresPlayerIdentityStore(dataSource);
        var second = new PostgresPlayerIdentityStore(dataSource);
        try
        {
            Check(await first.RegisterAsync(alice, key, default) == PlayerIdentityStatus.Registered
                && await second.RegisterAsync(bob, key, default) == PlayerIdentityStatus.Registered,
                "Display name accounts did not register.");
            Check(await first.SetDisplayNameAsync(alice, key, name, default) == PlayerIdentityStatus.Verified
                && await second.SetDisplayNameAsync(bob, key, name.ToUpperInvariant(), default) == PlayerIdentityStatus.HandleClaimed
                && await second.ClaimOrVerifyAsync(name.ToLowerInvariant(), key, default) == PlayerIdentityStatus.HandleClaimed
                && await second.RenameAsync(bob, name.ToLowerInvariant(), default) == PlayerIdentityStatus.HandleClaimed,
                "A nickname was claimed by another account.");
            Check(await first.RenameAsync(alice, renamed, default) == PlayerIdentityStatus.Verified
                && await first.SetDisplayNameAsync(renamed, key, bob, default) == PlayerIdentityStatus.HandleClaimed
                && await first.SetDisplayNameAsync(renamed, PlayerKeyHasher.Hash(OtherKey), race, default) == PlayerIdentityStatus.WrongKey,
                "Rename, handle reservation or owner verification failed.");
            var names = await second.GetDisplayNamesAsync([alice, renamed, bob], default);
            Check(names.Count == 1 && names[renamed] == name, "A rejected write or rename changed the nickname.");

            // Different connections must serialize the two columns even when neither has a row for the key yet.
            var results = await Task.WhenAll(
                first.SetDisplayNameAsync(renamed, key, race.ToUpperInvariant(), default).AsTask(),
                second.RegisterAsync(race, key, default).AsTask());
            Check(results.Count(status => status == PlayerIdentityStatus.HandleClaimed) == 1
                && results.Count(status => status is PlayerIdentityStatus.Verified or PlayerIdentityStatus.Registered) == 1,
                "Registration and nickname must have exactly one winner.");
        }
        finally
        {
            await using var cleanup = dataSource.CreateCommand("delete from player_identity where handle = any(@handles)");
            cleanup.Parameters.AddWithValue("handles", new[] { alice, bob, renamed, race, name.ToLowerInvariant() });
            await cleanup.ExecuteNonQueryAsync();
        }
    }

    private static async Task CheckSignInAsync(NpgsqlDataSource dataSource, string handle)
    {
        var identity = new PlayerIdentityService(new PostgresPlayerIdentityStore(dataSource));
        Check(await identity.SignInAsync(handle, OtherKey, default)
            == new PlayerIdentityResult(false, PlayerIdentityStatus.UnknownHandle, handle),
            "PostgreSQL sign-in did not report an unknown handle.");
        Check(await identity.RegisterAsync(handle, AccountKey, default)
            == new PlayerIdentityResult(true, PlayerIdentityStatus.Registered, handle),
            "PostgreSQL sign-in claimed an unknown handle.");

        var returning = new PlayerIdentityService(new PostgresPlayerIdentityStore(dataSource));
        Check(await returning.SignInAsync($"  {handle.ToUpperInvariant()}  ", AccountKey, default)
            == new PlayerIdentityResult(true, PlayerIdentityStatus.Verified, handle),
            "A fresh PostgreSQL store did not verify the persisted account.");
        Check(await returning.SignInAsync(handle, OtherKey, default)
            == new PlayerIdentityResult(false, PlayerIdentityStatus.WrongKey, handle),
            "PostgreSQL sign-in did not reject the wrong key.");
    }

    private static async Task CheckVoidedGameAsync(NpgsqlDataSource source)
    {
        var suffix = Guid.NewGuid().ToString("N")[..10];
        string alice = "a-" + suffix, bob = "b-" + suffix, room = "VOID-" + suffix.ToUpperInvariant();
        var results = new PostgresMatchResultStore(source);
        var recovery = new PostgresMatchRecoveryStore(source);
        var engine = new CoreRuleEngine();
        InMemoryMatchSessionRegistry Registry() => new(engine, new PostgresMatchJournal(source), recovery,
            new PostgresMatchPlayerStore(source));
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var deck = PreconstructedDeckCatalog.Build(catalog, OfficialDeckFormat.ChinaStandard20260724)
            .Single(item => item.Id == "lillia-lowcurve").Decklist;
        var fingerprint = DeckPlazaRules.Fingerprint(new(deck.LegendCardNo, deck.ChampionCardNo,
            deck.MainDeck, deck.RuneDeck, deck.Battlefields, deck.AdditionalLegendCardNos), catalog);
        try
        {
            var match = await Registry().GetOrCreateAsync(room, MatchSessionOptions.ForRanked(alice, bob), default);
            foreach (var player in new[] { alice, bob }) await match.EnsurePlayerAsync(player, default);
            var submit = new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck, deck.RuneDeck, deck.Battlefields);
            foreach (var player in new[] { alice, bob })
                Check((await match.SubmitDeckAsync(player, "deck", submit, null, default)).Accepted, "Ranked deck rejected.");
            foreach (var player in new[] { alice, bob })
                Check((await match.ReadyAsync(player, "ready", null, default)).Accepted, "Ranked ready rejected.");
            Check((await match.SubmitAsync(bob, "finish", new SurrenderCommand(), null, default)).Accepted, "Surrender rejected.");
            Check(await results.GetLatestRankedOpponentAsync(alice, default) == bob, "Missing latest opponent.");
            Check(await results.VoidMatchAsync(room, "review", "admin", default), "Ranked void failed.");
            Check(await results.VoidMatchAsync(room, "retry", "admin", default), "Void retry failed.");
            var fresh = new PostgresMatchResultStore(source);
            Check((await fresh.GetMatchResultAsync(room, default)) is { Voided: true, VoidReason: "review" }
                && await fresh.GetLatestRankedOpponentAsync(alice, default) is null, "Void did not survive restart.");
            var rows = await new PostgresAdminAuditStore(source).ListAsync(10, default);
            Check(rows.Where(row => row.Target == room && row.Action == "void-match" && row.Actor == "admin")
                .Select(row => row.Reason).SequenceEqual(["retry", "review"]), "Missing audit of a void or retry.");
            var frame = (await recovery.LoadAsync(room, default))!;
            Check((await MatchActionLogReplayer.ValidateRecoveryFrameAsync(frame, engine, default)).Count == 0
                && (await Registry().GetOrCreateAsync(room, default)).Status == MatchStatuses.Finished,
                "Voiding changed the game log.");
        }
        finally
        {
            await using var cleanup = source.CreateCommand("""
                delete from deck_usage where fingerprint=@fingerprint;
                delete from anti_cheat_admin_audit where target=@room;
                delete from matches where match_id=@room;
                delete from ladder_standings where player_id in (@alice, @bob);
                """);
            cleanup.Parameters.AddWithValue("fingerprint", fingerprint);
            cleanup.Parameters.AddWithValue("room", room);
            cleanup.Parameters.AddWithValue("alice", alice);
            cleanup.Parameters.AddWithValue("bob", bob);
            await cleanup.ExecuteNonQueryAsync();
        }
    }

    private static async Task CheckTemporaryBanAsync(NpgsqlDataSource dataSource, string handle)
    {
        var clock = new TestClock(DateTimeOffset.Parse("2026-12-13T00:00:00Z"));
        var store = new PostgresPlayerIdentityStore(dataSource, clock);
        var identity = new PlayerIdentityService(store);
        Check((await identity.RegisterAsync(handle, AccountKey, default)).Authenticated,
            "could not register the temporary-ban account");
        var until = clock.GetUtcNow().AddMinutes(2);
        Check(await store.SetBannedAsync(handle, true, "review", default, until, "admin") == PlayerIdentityStatus.Verified,
            "PostgreSQL could not store a timed ban");
        Check((await new PlayerIdentityService(new PostgresPlayerIdentityStore(dataSource, clock))
                .SignInAsync(handle, AccountKey, default)).Status == PlayerIdentityStatus.Banned,
            "a fresh PostgreSQL identity store did not enforce the persisted timed ban");
        var account = await store.FindAsync(handle, default);
        Check(account is { Banned: true, BanReason: "review", BanSetBy: "admin", BanUntilUtc: not null }
            && account.BanUntilUtc == until, "PostgreSQL lost the timed-ban reason, operator, or expiry");

        clock.Advance(TimeSpan.FromMinutes(2));
        Check((await new PlayerIdentityService(new PostgresPlayerIdentityStore(dataSource, clock))
                .SignInAsync(handle, AccountKey, default)).Authenticated,
            "PostgreSQL did not allow sign-in after a temporary ban expired");
        var avatars = new PostgresMatchResultStore(dataSource, clock);
        Check(await avatars.TrySetAccountAvatarAsync(handle, "AVATAR-EXPIRED-BAN", AccountKey, identity, default)
            && (await avatars.GetStandingAsync("2026-12", handle, default)).AvatarCardNo == "AVATAR-EXPIRED-BAN",
            "PostgreSQL kept an expired ban active for avatar changes");
        Check((await store.FindAsync(handle, default)) is { Banned: false, BanUntilUtc: null }
            && await store.ChangeKeyAsync(handle, PlayerKeyHasher.Hash(AccountKey), PlayerKeyHasher.Hash(OtherKey), default)
                == PlayerIdentityStatus.Verified,
            "PostgreSQL kept an expired ban active for account changes");
        Check(await store.SetBannedAsync(handle, false, null, default, actor: "admin") == PlayerIdentityStatus.Verified,
            "PostgreSQL could not persist the expired-ban removal operation");
        var operations = await new PostgresAdminAuditStore(dataSource).ListAsync(10, default);
        Check(operations.Where(entry => entry.Target == handle && entry.Actor == "admin")
            .Select(entry => entry.Action).SequenceEqual(["unban", "ban"]),
            "The account writes did not produce exactly one audit row each");
    }

    private static async Task CheckSocialEligibilityAsync(NpgsqlDataSource dataSource, string registered, string practice, string preMigration)
    {
        var identity = new PlayerIdentityService(new PostgresPlayerIdentityStore(dataSource));
        Check(await identity.IsRegisteredAsync(registered, default), "Registered account flag was not persisted.");
        Check((await identity.AuthenticateAsync(practice, AccountKey, default)).Authenticated
            && !(await identity.SignInAsync(practice, AccountKey, default)).Authenticated
            && !await identity.IsRegisteredAsync(practice, default), "A practice identity appeared as an account.");

        await using var insert = dataSource.CreateCommand(
            "insert into player_identity (handle, key_hash, is_registered) values (@handle, @hash, null)");
        insert.Parameters.AddWithValue("handle", preMigration);
        insert.Parameters.AddWithValue("hash", PlayerKeyHasher.Hash(AccountKey));
        await insert.ExecuteNonQueryAsync();
        Check(!(await identity.SignInAsync(preMigration, OtherKey, default)).Authenticated
            && !await identity.IsRegisteredAsync(preMigration, default), "An invalid sign-in activated an old account.");
        Check(!await new PostgresMatchResultStore(dataSource).TrySetAccountAvatarAsync(
                preMigration, "AVATAR-PRE-MIGRATION", AccountKey, identity, default),
            "An old identity without a confirmed account type changed its avatar");
        Check((await identity.SignInAsync(preMigration, AccountKey, default)).Authenticated
            && await identity.IsRegisteredAsync(preMigration, default), "Explicit sign-in did not activate the old account.");
        var settings = await new PostgresPlayerIdentityStore(dataSource).ReadPrivacyAsync([registered, preMigration, practice], default);
        Check(settings.Count == 2 && settings[registered] == new PlayerPrivacyDto() && settings[preMigration] == new PlayerPrivacyDto(),
            "Privacy defaults or practice-account exclusion changed.");
    }

    private static async Task CheckIssueReportsAsync(NpgsqlDataSource dataSource)
    {
        var reporter = $"report-{Guid.NewGuid():N}";
        var room = $"report-room-{Guid.NewGuid():N}";
        var store = new PostgresIssueReportStore(dataSource);
        await using (var connection = await dataSource.OpenConnectionAsync())
        await using (var command = new NpgsqlCommand(
            "insert into matches(match_id,status) values(@room,'IN_PROGRESS')", connection))
        {
            command.Parameters.AddWithValue("room", room);
            await command.ExecuteNonQueryAsync();
        }
        try
        {
            var first = await store.AddAsync(room, reporter, 4, "{}", "reported issue", "v1", "client-report-1", DateTimeOffset.UtcNow.AddHours(-1), default);
            var retry = await store.AddAsync(room, reporter, 99, "{}", "changed retry", "v2", "client-report-1", DateTimeOffset.UtcNow.AddHours(-1), default);
            Check(!first.RateLimited && !retry.RateLimited && first.Report!.Id == retry.Report!.Id,
                "PostgreSQL report retry did not return its original report.");
            Check(await store.CountRecentAsync(reporter, DateTimeOffset.UtcNow.AddHours(-1), default) == 1,
                "PostgreSQL report retry inserted a duplicate row.");
            var reportId = first.Report!.Id;
            var second = await store.AddAsync(room, reporter, 5, "{}", "another issue", "v1", "client-report-2",
                DateTimeOffset.UtcNow.AddHours(-1), default);
            await using (var tie = dataSource.CreateCommand(
                "update issue_reports set created_at = now() + interval '1 minute' where reporter = @reporter"))
            {
                tie.Parameters.AddWithValue("reporter", reporter);
                await tie.ExecuteNonQueryAsync();
            }

            var firstPage = await store.ListAsync(false, 0, 1, default);
            var secondPage = await store.ListAsync(false, 1, 1, default);
            Check(firstPage.Single().Id == second.Report!.Id && secondPage.Single().Id == reportId,
                "PostgreSQL report pages did not break timestamp ties by descending ID.");
            Check(firstPage.Single().PromptJson is null && secondPage.Single().PromptJson is null,
                "PostgreSQL report summaries loaded the prompt.");
            Check(await store.ResolveAsync(second.Report!.Id, "admin", "handled", default),
                "PostgreSQL report could not be resolved.");
            Check((await store.ListAsync(true, 0, 1, default)).Single().Id == reportId,
                "PostgreSQL report pages did not filter resolved reports before paging.");
            var resolved = await store.GetAsync(second.Report!.Id, default);
            Check(resolved is { Resolved: true, ResolvedBy: "admin", Resolution: "handled", PromptJson: "{}" },
                "PostgreSQL report resolution was not persisted.");

            // The two room reports and the lobby reports share one reporter's hourly allowance.
            var since = DateTimeOffset.UtcNow.AddHours(-1);
            var lobby = await store.AddAsync(null, reporter, null, null, "lobby issue", "web", "lobby-1", since, default);
            Check(lobby.Report is not null, "PostgreSQL rejected a lobby report without a match.");
            var lobbyId = lobby.Report!.Id;
            var reopened = new PostgresIssueReportStore(dataSource);
            var detail = await reopened.GetAsync(lobbyId, default);
            Check(detail is { RoomId: null, EventSequence: null, PromptJson: null, Text: "lobby issue" },
                "PostgreSQL did not persist SQL nulls for the lobby report.");
            var summary = (await reopened.ListAsync(true, 0, 100, default)).Single(item => item.Id == lobbyId);
            Check(summary == detail && await reopened.FindByClientIdAsync(reporter, "lobby-1", default) == detail,
                "Lobby report summary, detail and client ID lookup disagree.");
            for (var i = 2; i <= 8; i++)
                Check((await store.AddAsync(null, reporter, null, null, $"issue {i}", "web", $"lobby-{i}", since, default))
                    .Report is not null, "PostgreSQL rejected lobby feedback before the shared limit.");
            var duplicate = await reopened.AddAsync(null, reporter, null, null, "retry", "web", "lobby-1", since, default);
            Check(!duplicate.RateLimited && duplicate.Report == detail,
                "PostgreSQL lost the original lobby receipt at the limit.");
            var excess = await reopened.AddAsync(null, reporter, null, null, "extra", "web", "lobby-9", since, default);
            Check(excess.RateLimited && await store.CountRecentAsync(reporter, since, default) == 10,
                "PostgreSQL did not share the room and lobby feedback limit.");
        }
        finally
        {
            await using var connection = await dataSource.OpenConnectionAsync();
            await using var command = new NpgsqlCommand("""
                delete from issue_reports where reporter=@reporter;
                delete from matches where match_id=@room;
                """, connection);
            command.Parameters.AddWithValue("reporter", reporter);
            command.Parameters.AddWithValue("room", room);
            await command.ExecuteNonQueryAsync();
        }
    }

    private static async Task CheckReportedMatchClosureAsync(NpgsqlDataSource dataSource)
    {
        var room = $"AUD-015-{Guid.NewGuid():N}".ToUpperInvariant();
        var reporter = $"aud-015-player-{Guid.NewGuid():N}";
        var engine = new CoreRuleEngine();
        var journal = new PostgresMatchJournal(dataSource);
        var players = new PostgresMatchPlayerStore(dataSource);
        var registry = new InMemoryMatchSessionRegistry(engine, journal,
            new PostgresMatchRecoveryStore(dataSource), players);
        try
        {
            var session = await registry.GetOrCreateAsync(room, default);
            await session.EnsurePlayerAsync(reporter, default);
            await session.EnsurePlayerAsync($"aud-015-opponent-{Guid.NewGuid():N}", default);
            var report = await new PostgresIssueReportStore(dataSource).AddAsync(
                room, reporter, session.EventSequence, "{\"prompt\":true}", "keep this replay", "acceptance", "aud-015-report",
                DateTimeOffset.UtcNow.AddHours(-1), default);
            Check(report.Report is not null, "Could not create the AUD-015 issue report.");

            var store = new PostgresDevelopmentMatchStore(dataSource);
            Check(await registry.CloseUnfinishedRoomAsync(room,
                    token => store.DeleteUnfinishedAsync(room, null, token), default)
                == DevelopmentMatchRemoval.Removed, "Reported match was not closed by administrative removal.");
            Check(!session.IsUnfinished && registry.ActiveCount == 0,
                "Closing a reported match did not release the active-room slot.");
            await using var connection = await dataSource.OpenConnectionAsync();
            await using var state = new NpgsqlCommand(
                "select status from matches where match_id=@room", connection);
            state.Parameters.AddWithValue("room", room);
            Check((string?)await state.ExecuteScalarAsync() == "FINISHED",
                "A reported match was deleted instead of marked closed.");
            await using var history = new NpgsqlCommand("""
                select (select count(*) from command_log where match_id=@room),
                       (select count(*) from game_events where match_id=@room),
                       (select count(*) from state_snapshots where match_id=@room)
                """, connection);
            history.Parameters.AddWithValue("room", room);
            await using (var reader = await history.ExecuteReaderAsync())
            {
                Check(await reader.ReadAsync() && reader.GetInt64(0) > 0 && reader.GetInt64(1) > 0 && reader.GetInt64(2) > 0,
                    "A reported match did not retain commands, events, and state snapshots.");
            }
            await using var preserved = new NpgsqlCommand(
                "select count(*) from issue_reports where room_id=@room", connection);
            preserved.Parameters.AddWithValue("room", room);
            Check(Convert.ToInt32(await preserved.ExecuteScalarAsync()) == 1,
                "The issue report was removed with its reported match.");
            await using var result = new NpgsqlCommand(
                "select count(*) from match_results where match_id=@room", connection);
            result.Parameters.AddWithValue("room", room);
            Check(Convert.ToInt32(await result.ExecuteScalarAsync()) == 0,
                "Closing a reported match recorded a result or settlement.");
            Check((await store.ListActiveRoomsAsync(default)).All(item => item.RoomId != room),
                "A closed reported match remained in the active-room list.");
            Check(await new PostgresMatchRecoveryStore(dataSource).IsRemovedAsync(room, default),
                "A closed reported match did not get a removal tombstone.");
            try
            {
                await new PostgresMatchRecoveryStore(dataSource).LoadAsync(room, default);
                throw new InvalidOperationException("A closed reported match could be re-entered after restart.");
            }
            catch (MatchSessionException exception) when (exception.Code == ErrorCodes.MatchNotFound) { }
        }
        finally
        {
            await using var cleanup = await dataSource.OpenConnectionAsync();
            await using var command = new NpgsqlCommand("""
                delete from issue_reports where room_id=@room;
                delete from matches where match_id=@room;
                delete from development_removed_rooms where room_id=@room;
                """, cleanup);
            command.Parameters.AddWithValue("room", room);
            await command.ExecuteNonQueryAsync();
        }
    }

    private static async Task CheckRenameTransactionAsync(NpgsqlDataSource dataSource)
    {
        var prefix = $"rename-{Guid.NewGuid():N}"[..14];
        var oldHandle = prefix + "-m";
        var newHandle = prefix + "-z";
        var earlyFriend = prefix + "-a";
        var lateFriend = prefix + "-y";
        var requester = prefix + "-requester";
        var recipient = prefix + "-recipient";
        var roomId = prefix + "-room";
        var store = new PostgresPlayerIdentityStore(dataSource);
        var identity = new PlayerIdentityService(store);
        var social = new PostgresSocialStore(dataSource);
        try
        {
            foreach (var handle in new[] { oldHandle, earlyFriend, lateFriend, requester, recipient })
                Check((await identity.RegisterAsync(handle, AccountKey, default)).Authenticated, "Could not register rename test account.");
            await store.UpdatePrivacyAsync(oldHandle, new(FriendsMaySpectate: false, InvitesFrom: InvitePolicies.Friends), default);
            await store.UpdatePrivacyAsync(oldHandle, new(ShowInOnlineList: false), default);
            var decks = new PostgresAccountDeckStore(dataSource);
            var saved = await decks.SaveAsync(oldHandle, [new DeckDto("rename-deck", "Keep this deck", "", "", [], [], [], [])],
                DateTimeOffset.UnixEpoch, default);
            Check(saved.Accepted, "Could not seed the rename test deck.");
            var sentAt = DateTimeOffset.UnixEpoch;
            foreach (var friend in new[] { earlyFriend, lateFriend })
            {
                await social.RequestFriendAsync(oldHandle, friend, sentAt, default);
                await social.RespondFriendAsync(friend, oldHandle, true, default);
            }
            await social.RequestFriendAsync(requester, oldHandle, sentAt, default);
            await social.RequestFriendAsync(oldHandle, recipient, sentAt, default);
            var outgoing = await social.SendDirectMessageAsync(oldHandle, lateFriend, "outgoing", () => "one", sentAt, default);
            await social.MarkDirectMessagesReadAsync(lateFriend, oldHandle, default);
            var incoming = await social.SendDirectMessageAsync(lateFriend, oldHandle, "incoming", () => "two", sentAt.AddSeconds(1), default);
            Check(outgoing.MessageId is not null && incoming.MessageId is not null, "Could not seed rename test messages.");

            await using (var connection = await dataSource.OpenConnectionAsync())
            await using (var transaction = await connection.BeginTransactionAsync())
            {
                await using (var command = new NpgsqlCommand("insert into matches(match_id,status) values(@room,'SEATING')", connection, transaction))
                {
                    command.Parameters.AddWithValue("room", roomId);
                    await command.ExecuteNonQueryAsync();
                }
                await using (var command = new NpgsqlCommand("insert into match_players(match_id,player_id,seat) values(@room,@player,'P1')", connection, transaction))
                {
                    command.Parameters.AddWithValue("room", roomId);
                    command.Parameters.AddWithValue("player", oldHandle);
                    await command.ExecuteNonQueryAsync();
                }
                await using (var command = new NpgsqlCommand("insert into match_results(match_id,winner_player_id,finished_at) values(@room,@player,now())", connection, transaction))
                {
                    command.Parameters.AddWithValue("room", roomId);
                    command.Parameters.AddWithValue("player", oldHandle);
                    await command.ExecuteNonQueryAsync();
                }
                await using (var command = new NpgsqlCommand("insert into match_result_players(match_id,player_id,seat,score,won) values(@room,@player,'P1',1,true)", connection, transaction))
                {
                    command.Parameters.AddWithValue("room", roomId);
                    command.Parameters.AddWithValue("player", oldHandle);
                    await command.ExecuteNonQueryAsync();
                }
                await using (var command = new NpgsqlCommand("insert into ladder_standings(season_id,player_id,rating,games,wins,losses,reached_order) values('2099-12',@player,1000,1,1,0,1)", connection, transaction))
                {
                    command.Parameters.AddWithValue("player", oldHandle);
                    await command.ExecuteNonQueryAsync();
                }
                await using (var command = new NpgsqlCommand("insert into player_avatars(player_id,card_no) values(@player,'TST·001/001')", connection, transaction))
                {
                    command.Parameters.AddWithValue("player", oldHandle);
                    await command.ExecuteNonQueryAsync();
                }
                await transaction.CommitAsync();
            }

            Check(await store.RenameAsync(oldHandle, newHandle, default) == PlayerIdentityStatus.PlayerInMatch
                && (await identity.SignInAsync(oldHandle, AccountKey, default)).Authenticated
                && await store.FindAsync(newHandle, default) is null,
                "An unfinished durable room must reject rename without changing the account.");
            Check(await social.AreFriendsAsync(oldHandle, lateFriend, default)
                && !await social.AreFriendsAsync(newHandle, lateFriend, default),
                "A rejected rename changed friendship keys.");
            Check((await decks.ListAsync(oldHandle, default)).Single().Id == "rename-deck"
                && (await decks.ListAsync(newHandle, default)).Count == 0, "Rejected rename moved the account deck.");
            await using (var finish = dataSource.CreateCommand("update matches set status='FINISHED' where match_id=@room"))
            {
                finish.Parameters.AddWithValue("room", roomId);
                await finish.ExecuteNonQueryAsync();
            }

            // A collision in the last social table must roll back earlier updates too.
            await using (var collision = dataSource.CreateCommand("""
                insert into direct_message_receipts(player_id, handle, client_message_id, message_id)
                values(@new, @friend, 'outgoing', @id)
                """))
            {
                collision.Parameters.AddWithValue("new", newHandle);
                collision.Parameters.AddWithValue("friend", lateFriend);
                collision.Parameters.AddWithValue("id", outgoing.MessageId!.Value);
                await collision.ExecuteNonQueryAsync();
            }
            Check(await store.RenameAsync(oldHandle, newHandle, default) == PlayerIdentityStatus.HandleClaimed
                && (await identity.SignInAsync(oldHandle, AccountKey, default)).Authenticated
                && await social.AreFriendsAsync(oldHandle, lateFriend, default)
                && (await social.GetDirectMessagesAsync(oldHandle, lateFriend, null, 50, default)).Messages.Count == 2,
                "A social receipt collision left a partially renamed account.");
            Check((await decks.ListAsync(oldHandle, default)).Single().Id == "rename-deck"
                && (await decks.ListAsync(newHandle, default)).Count == 0, "Rename rollback did not restore deck ownership.");
            await using (var clear = dataSource.CreateCommand("delete from direct_message_receipts where player_id=@new"))
            {
                clear.Parameters.AddWithValue("new", newHandle);
                await clear.ExecuteNonQueryAsync();
            }

            var renamed = await store.RenameAsync(oldHandle, newHandle, default);
            Check(renamed == PlayerIdentityStatus.Verified, "PostgreSQL account rename did not succeed.");
            var privacy = await new PostgresPlayerIdentityStore(dataSource).ReadPrivacyAsync([oldHandle, newHandle], default);
            Check(privacy.Count == 1 && privacy[newHandle] == new PlayerPrivacyDto(false, InvitePolicies.Friends, false),
                "Renaming the account lost a partial privacy update.");
            var movedDeck = (await new PostgresAccountDeckStore(dataSource).ListAsync(newHandle, default)).Single();
            Check(movedDeck.Id == "rename-deck" && movedDeck.Name == "Keep this deck"
                && movedDeck.UpdatedAtUtc == DateTimeOffset.UnixEpoch && (await decks.ListAsync(oldHandle, default)).Count == 0,
                "Rename must move the account deck without changing its contents or timestamp.");
            Check(await social.AreFriendsAsync(newHandle, earlyFriend, default)
                && await social.AreFriendsAsync(newHandle, lateFriend, default)
                && (await social.ListFriendsAsync(oldHandle, default)).Count == 0,
                "Friendship keys did not follow the rename in both directions.");
            Check((await social.ListFriendsAsync(lateFriend, default)).Single().Unread == 0
                && (await social.ListFriendsAsync(newHandle, default)).Single(row => row.Handle == lateFriend).Unread == 1,
                "Rename changed direct-message read markers.");
            var requests = await social.ListFriendRequestsAsync(newHandle, default);
            Check(requests.Incoming.Single().Handle == requester && requests.Outgoing.Single().Handle == recipient
                && (await social.ListFriendRequestsAsync(requester, default)).Outgoing.Single().Handle == newHandle
                && (await social.ListFriendRequestsAsync(recipient, default)).Incoming.Single().Handle == newHandle,
                "Friend requests did not follow the rename in both directions.");
            var messages = (await social.GetDirectMessagesAsync(newHandle, lateFriend, null, 50, default)).Messages;
            Check(messages.Count == 2
                && messages[0] == (incoming.Message! with { To = newHandle })
                && messages[1] == (outgoing.Message! with { From = newHandle })
                && (await social.GetDirectMessagesAsync(oldHandle, lateFriend, null, 50, default)).Messages.Count == 0,
                "Direct message history did not follow the rename.");
            var sentRetry = await social.SendDirectMessageAsync(newHandle, lateFriend, "outgoing",
                () => throw new InvalidOperationException("A retry must reuse its send receipt."), sentAt, default);
            var receivedRetry = await social.SendDirectMessageAsync(lateFriend, newHandle, "incoming",
                () => throw new InvalidOperationException("A retry must reuse its send receipt."), sentAt, default);
            Check(sentRetry.MessageId == outgoing.MessageId && receivedRetry.MessageId == incoming.MessageId,
                "Direct message receipts did not follow the rename.");

            await using var verify = await dataSource.OpenConnectionAsync();
            foreach (var (table, column) in new[]
            {
                ("player_identity", "handle"), ("match_players", "player_id"),
                ("match_results", "winner_player_id"), ("match_result_players", "player_id"),
                ("ladder_standings", "player_id"), ("player_avatars", "player_id")
            })
            {
                await using var command = new NpgsqlCommand($"select count(*) from {table} where {column}=@player", verify);
                command.Parameters.AddWithValue("player", newHandle);
                Check(Convert.ToInt32(await command.ExecuteScalarAsync()) == 1, $"Rename did not update {table}.{column}.");
            }
        }
        finally
        {
            await using var cleanup = await dataSource.OpenConnectionAsync();
            await using var command = new NpgsqlCommand("""
                delete from matches where match_id=@room;
                delete from player_avatars where player_id in (@old, @new);
                delete from ladder_standings where player_id in (@old, @new);
                delete from direct_message_receipts where player_id=any(@handles) or handle=any(@handles);
                delete from direct_messages where player_id=any(@handles) or handle=any(@handles);
                delete from friend_requests where player_id=any(@handles) or handle=any(@handles);
                delete from friends where player_id=any(@handles) or handle=any(@handles);
                delete from player_identity where handle=any(@handles);
                """, cleanup);
            command.Parameters.AddWithValue("room", roomId);
            command.Parameters.AddWithValue("old", oldHandle);
            command.Parameters.AddWithValue("new", newHandle);
            command.Parameters.AddWithValue("handles", new[] { oldHandle, newHandle, earlyFriend, lateFriend, requester, recipient });
            await command.ExecuteNonQueryAsync();
        }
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
