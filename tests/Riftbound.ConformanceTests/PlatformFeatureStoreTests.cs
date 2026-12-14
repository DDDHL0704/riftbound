using System.Text.RegularExpressions;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

public sealed class PlatformFeatureStoreTests
{
    [Fact]
    public async Task AccountOperationsSerializeNormalizedHandlesAndLeaveOtherAccountsAvailable()
    {
        var operations = new AccountOperations();
        using var first = await operations.BeginAsync(default, " Alice ");
        var second = operations.BeginAsync(default, "alice").AsTask();
        Assert.False(second.IsCompleted);
        using var unrelated = await operations.BeginAsync(default, "bob").AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        first.Dispose();
        using var next = await second.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task CancelledRenameWaitReleasesItsAccountReservations()
    {
        var operations = new AccountOperations();
        using var inFlight = await operations.BeginAsync(default, "zara");
        using var cancellation = new CancellationTokenSource();
        var rename = operations.BeginRenameAsync("alice", "zara", cancellation.Token).AsTask();
        Assert.False(rename.IsCompleted);
        Assert.Null(operations.TryBegin("alice"));

        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await rename);
        using var afterCancellation = await operations.BeginAsync(default, "alice").AsTask()
            .WaitAsync(TimeSpan.FromSeconds(5));
        afterCancellation.Dispose();
        inFlight.Dispose();
        using var retryRename = await operations.BeginRenameAsync("alice", "zara", default).AsTask()
            .WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task PasswordChangeAndBanUseTheNormalizedAccountAndKeepRenameSalt()
    {
        var store = new InMemoryPlayerIdentityStore();
        var service = new PlayerIdentityService(store);
        const string oldKey = "old-account-key-1234";
        const string newKey = "new-account-key-5678";
        Assert.Equal(PlayerIdentityStatus.Registered, (await service.RegisterAsync("Alice", oldKey, default)).Status);
        Assert.Equal(PlayerIdentityStatus.Verified, await service.ChangeKeyAsync("alice", oldKey, newKey, default));
        Assert.Equal(PlayerIdentityStatus.WrongKey, await service.ChangeKeyAsync("alice", oldKey, newKey, default));
        Assert.True(await service.VerifyAsync("alice", newKey, default));
        Assert.Equal(PlayerIdentityStatus.Verified, await store.RenameAsync("alice", "alice", default));
        Assert.True(await service.VerifyAsync("alice", newKey, default));
        Assert.Equal(PlayerIdentityStatus.Verified, await store.RenameAsync("alice", "alice-new", default));
        var account = await store.FindAsync("alice-new", default);
        Assert.Equal("alice", account!.KeySaltHandle);
        Assert.Equal(PlayerIdentityStatus.Verified, await store.SetBannedAsync("alice-new", true, "review", default));
        Assert.Equal(PlayerIdentityStatus.Banned, (await service.SignInAsync("alice-new", newKey, default)).Status);
        Assert.Equal(PlayerIdentityStatus.Verified, await store.SetBannedAsync("alice-new", false, null, default));
        Assert.True((await service.SignInAsync("alice-new", newKey, default)).Authenticated);
    }

    [Fact]
    public async Task IssueReportRetriesAreIdempotentAndRateLimitIsPerReporter()
    {
        var store = new InMemoryIssueReportStore();
        for (var i = 0; i < 10; i++)
        {
            var result = await store.AddAsync("R1", "alice", i, "{}", $"issue {i}", "v1", $"id-{i}", DateTimeOffset.UtcNow.AddHours(-1), default);
            Assert.NotNull(result.Report);
            Assert.False(result.RateLimited);
        }
        var retry = await store.AddAsync("R1", "alice", 99, "{}", "duplicate", "v1", "id-0", DateTimeOffset.UtcNow.AddHours(-1), default);
        Assert.Equal(1, retry.Report!.Id);
        var overLimit = await store.AddAsync("R1", "alice", 11, "{}", "too many", "v1", "id-10", DateTimeOffset.UtcNow.AddHours(-1), default);
        Assert.True(overLimit.RateLimited);
        Assert.Equal(10, (await store.ListAsync(false, 0, 50, default)).Count);
    }

    [Fact]
    public async Task ReportPagesOrderAndFilterSummariesWithoutExposingPrompts()
    {
        var store = new InMemoryIssueReportStore();
        for (var i = 1; i <= 4; i++)
            await store.AddAsync("R1", "alice", i, """{"phase":"MULLIGAN"}""", $"issue {i}", "v1", $"id-{i}",
                DateTimeOffset.UtcNow.AddHours(-1), default);
        Assert.True(await store.ResolveAsync(3, "admin", "reviewed", default));

        var firstPage = await store.ListAsync(false, 0, 2, default);
        Assert.Equal([4L, 3L], firstPage.Select(report => report.Id));
        Assert.All(firstPage, report => Assert.Null(report.PromptJson));
        Assert.Equal([2L, 1L], (await store.ListAsync(false, 1, 2, default)).Select(report => report.Id));
        Assert.Equal([4L, 2L], (await store.ListAsync(true, 0, 2, default)).Select(report => report.Id));
        Assert.Equal(1L, Assert.Single(await store.ListAsync(true, 1, 2, default)).Id);
        Assert.Empty(await store.ListAsync(false, int.MaxValue, 100, default));
        Assert.Equal("""{"phase":"MULLIGAN"}""", (await store.GetAsync(3, default))!.PromptJson);
    }

    [Fact]
    public void PlayerNameColumnsInSqlMigrationsAreCoveredByAccountRename()
    {
        var root = FindRepositoryRoot();
        var sqlDirectory = Path.Combine(root, "src", "Riftbound.Persistence", "Sql");
        var migrations = Directory.GetFiles(sqlDirectory, "*.sql");
        // Account names may live in identity foreign keys or columns explicitly moved by the rename transaction.
        // replay_player_id and key_salt_handle preserve the original replay input and PBKDF2 salt.
        const string playerColumn = @"(player_id|handle|account_handle|organizer_handle|winner_player_id|reporter|resolved_by)";
        var playerNameColumns = new HashSet<string>(StringComparer.Ordinal);
        var cascadedColumns = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in migrations)
        {
            var sql = File.ReadAllText(path);
            foreach (Match table in Regex.Matches(sql,
                @"(?is)create\s+table\s+if\s+not\s+exists\s+(\w+)\s*\((.*?)\n\);"))
            {
                var tableName = table.Groups[1].Value.ToLowerInvariant();
                foreach (Match column in Regex.Matches(table.Groups[2].Value, $@"(?im)^\s*{playerColumn}\s+\w+[^\r\n]*"))
                {
                    var qualified = $"{tableName}.{column.Groups[1].Value.ToLowerInvariant()}";
                    playerNameColumns.Add(qualified);
                    if (Regex.IsMatch(column.Value, @"(?i)references\s+player_identity\(handle\)\s+on\s+update\s+cascade\b"))
                        cascadedColumns.Add(qualified);
                }
            }

            foreach (Match table in Regex.Matches(sql, @"(?is)alter\s+table\s+(?:if\s+exists\s+)?(\w+)\s+(.*?);"))
                foreach (Match column in Regex.Matches(table.Groups[2].Value,
                    $@"(?i)\badd\s+column\s+(?:if\s+not\s+exists\s+)?{playerColumn}\s+\w+"))
                    playerNameColumns.Add($"{table.Groups[1].Value.ToLowerInvariant()}.{column.Groups[1].Value.ToLowerInvariant()}");
        }

        var expectedColumns = new HashSet<string>(StringComparer.Ordinal)
        {
            "account_decks.account_handle", "action_prompts.player_id", "command_log.player_id",
            "direct_message_receipts.player_id", "direct_message_receipts.handle",
            "direct_messages.player_id", "direct_messages.handle",
            "friend_requests.player_id", "friend_requests.handle",
            "friends.player_id", "friends.handle",
            "issue_reports.reporter", "issue_reports.resolved_by", "ladder_standings.player_id",
            "match_players.player_id", "match_result_players.player_id", "match_results.winner_player_id",
            "matches.winner_player_id", "player_avatars.player_id", "player_identity.handle",
            "published_decks.account_handle", "snapshots.player_id",
            "tournament_entries.account_handle", "tournaments.organizer_handle"
        };
        Assert.Equal(expectedColumns.Order(StringComparer.Ordinal), playerNameColumns.Order(StringComparer.Ordinal));

        var renameStore = File.ReadAllText(Path.Combine(root, "src", "Riftbound.Persistence", "PostgresPlayerIdentityStore.cs"));
        var renameMethod = renameStore[renameStore.IndexOf("public async ValueTask<PlayerIdentityStatus> RenameAsync", StringComparison.Ordinal)..
            renameStore.IndexOf("public async ValueTask<PlayerIdentityStatus> SetBannedAsync", StringComparison.Ordinal)];
        var updatedColumns = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match update in Regex.Matches(renameMethod, @"(?is)update\s+(\w+)\s+set\s+(.*?)\s+where\b"))
        {
            var table = update.Groups[1].Value;
            // Friend pairs use LEAST and GREATEST to keep both endpoints in key order.
            foreach (Match assignment in Regex.Matches(update.Groups[2].Value,
                @"(?i)\b(\w+)\s*=\s*(?:(?:least|greatest)\(\s*)?@new\b(?!\s*::)"))
                updatedColumns.Add($"{table}.{assignment.Groups[1].Value}");
        }
        Assert.Equal(expectedColumns.Order(StringComparer.Ordinal),
            updatedColumns.Union(cascadedColumns, StringComparer.Ordinal).Order(StringComparer.Ordinal));
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "Riftbound.Persistence", "Sql"))) return directory.FullName;
        throw new DirectoryNotFoundException("Could not locate the Riftbound repository root.");
    }
}
