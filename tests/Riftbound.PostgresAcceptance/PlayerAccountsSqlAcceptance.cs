using System.Text.Json;
using Npgsql;
using Riftbound.Engine;
using Riftbound.Persistence;

internal static class PlayerAccountsSqlAcceptance
{
    private const string AccountKey = "test-account-key-1234";
    private const string OtherKey = "other-account-key-5678";

    public static async Task RunAsync(NpgsqlDataSource dataSource, string output)
    {
        var registrationHandle = $"注册-{Guid.NewGuid():N}";
        var signInHandle = $"登录-{Guid.NewGuid():N}";
        var practiceHandle = $"练习-{Guid.NewGuid():N}";
        var preMigrationHandle = $"旧账号-{Guid.NewGuid():N}";
        try
        {
            await CheckRegistrationAsync(dataSource, registrationHandle);
            await CheckSignInAsync(dataSource, signInHandle);
            await CheckSocialEligibilityAsync(dataSource, signInHandle, practiceHandle, preMigrationHandle);
            await CheckRenameTransactionAsync(dataSource);
            await CheckIssueReportsAsync(dataSource);
        }
        finally
        {
            await using var connection = await dataSource.OpenConnectionAsync();
            await using var command = new NpgsqlCommand("delete from player_identity where handle = any(@handles)", connection);
            command.Parameters.AddWithValue("handles", new[] { registrationHandle, signInHandle, practiceHandle, preMigrationHandle });
            await command.ExecuteNonQueryAsync();
        }

        Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(output, "receipt.json"), JsonSerializer.Serialize(new
        {
            registration = "PASSED",
            signIn = "PASSED"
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
        Check((await identity.SignInAsync(preMigration, AccountKey, default)).Authenticated
            && await identity.IsRegisteredAsync(preMigration, default), "Explicit sign-in did not activate the old account.");
    }

    private static async Task CheckIssueReportsAsync(NpgsqlDataSource dataSource)
    {
        var reporter = $"report-{Guid.NewGuid():N}";
        var store = new PostgresIssueReportStore(dataSource);
        try
        {
            var first = await store.AddAsync("report-room", reporter, 4, "{}", "reported issue", "v1", "client-report-1", DateTimeOffset.UtcNow.AddHours(-1), default);
            var retry = await store.AddAsync("report-room", reporter, 99, "{}", "changed retry", "v2", "client-report-1", DateTimeOffset.UtcNow.AddHours(-1), default);
            Check(!first.RateLimited && !retry.RateLimited && first.Report!.Id == retry.Report!.Id,
                "PostgreSQL report retry did not return its original report.");
            Check(await store.CountRecentAsync(reporter, DateTimeOffset.UtcNow.AddHours(-1), default) == 1,
                "PostgreSQL report retry inserted a duplicate row.");
            var reportId = first.Report!.Id;
            var second = await store.AddAsync("report-room", reporter, 5, "{}", "another issue", "v1", "client-report-2",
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
        }
        finally
        {
            await using var connection = await dataSource.OpenConnectionAsync();
            await using var command = new NpgsqlCommand("delete from issue_reports where reporter=@reporter", connection);
            command.Parameters.AddWithValue("reporter", reporter);
            await command.ExecuteNonQueryAsync();
        }
    }

    private static async Task CheckRenameTransactionAsync(NpgsqlDataSource dataSource)
    {
        var oldHandle = $"rename-{Guid.NewGuid():N}";
        var roomId = $"rename-room-{Guid.NewGuid():N}";
        var newHandle = oldHandle + "-new";
        var identity = new PlayerIdentityService(new PostgresPlayerIdentityStore(dataSource));
        try
        {
            Check((await identity.RegisterAsync(oldHandle, AccountKey, default)).Authenticated, "Could not register rename test account.");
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

            var store = new PostgresPlayerIdentityStore(dataSource);
            Check(await store.RenameAsync(oldHandle, newHandle, default) == PlayerIdentityStatus.PlayerInMatch
                && (await identity.SignInAsync(oldHandle, AccountKey, default)).Authenticated
                && await store.FindAsync(newHandle, default) is null,
                "An unfinished durable room must reject rename without changing the account.");
            await using (var finish = dataSource.CreateCommand("update matches set status='FINISHED' where match_id=@room"))
            {
                finish.Parameters.AddWithValue("room", roomId);
                await finish.ExecuteNonQueryAsync();
            }

            var renamed = await store.RenameAsync(oldHandle, newHandle, default);
            Check(renamed == PlayerIdentityStatus.Verified, "PostgreSQL account rename did not succeed.");
            await using var verify = await dataSource.OpenConnectionAsync();
            foreach (var (table, column) in new[]
            {
                ("player_identity", "handle"), ("match_players", "player_id"),
                ("match_results", "winner_player_id"), ("match_result_players", "player_id"),
                ("ladder_standings", "player_id"), ("player_avatars", "player_id")
            })
            {
                await using var command = new NpgsqlCommand($"select count(*) from {table} where {column}=@player", verify);
                command.Parameters.AddWithValue("player", oldHandle + "-new");
                Check(Convert.ToInt32(await command.ExecuteScalarAsync()) == 1, $"Rename did not update {table}.{column}.");
            }
        }
        finally
        {
            await using var cleanup = await dataSource.OpenConnectionAsync();
            await using var command = new NpgsqlCommand("delete from matches where match_id=@room;                 delete from player_avatars where player_id in (@old, @new);                 delete from ladder_standings where player_id in (@old, @new);                 delete from player_identity where handle in (@old, @new);", cleanup);
            command.Parameters.AddWithValue("room", roomId);
            command.Parameters.AddWithValue("old", oldHandle);
            command.Parameters.AddWithValue("new", newHandle);
            await command.ExecuteNonQueryAsync();
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
