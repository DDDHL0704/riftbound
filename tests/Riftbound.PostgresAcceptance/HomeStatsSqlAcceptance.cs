using System.Text.Json;
using Npgsql;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;

internal static class HomeStatsSqlAcceptance
{
    internal static async Task RunAsync(NpgsqlDataSource dataSource)
    {
        await VerifyLegendStatsAsync(dataSource);
        await VerifyAnnouncementsAsync(dataSource);
    }

    private static async Task VerifyLegendStatsAsync(NpgsqlDataSource dataSource)
    {
        var memory = new InMemoryMatchResultStore();
        var postgres = new PostgresMatchResultStore(dataSource);
        var suffix = Guid.NewGuid().ToString("N");
        var season = LadderRules.GetSeasonWindow("2038-05")!;
        string first = "RAD·001/100", second = "RAD·001/100a";
        (string Room, DateTimeOffset When, string Mode, string? First, string? Second)[] games =
        [
            ("before", season.StartUtc.AddSeconds(-1), MatchModes.Ranked, first, second),
            ("first", season.StartUtc, MatchModes.Ranked, first, second),
            ("mirror", season.EndUtc.AddSeconds(-1), MatchModes.Ranked, first, first),
            ("different", season.EndUtc.AddSeconds(-2), MatchModes.Ranked, second, null),
            ("after", season.EndUtc, MatchModes.Ranked, first, second),
            ("friend", season.EndUtc.AddSeconds(-1), MatchModes.Friend, first, second),
            ("sealed", season.EndUtc.AddSeconds(-1), MatchModes.Sealed, first, second),
            ("ai", season.EndUtc.AddSeconds(-1), "ai", first, second)
        ];
        try
        {
            foreach (var game in games)
            {
                var alice = "alice-" + suffix;
                var bob = "bob-" + suffix;
                MatchResultRecord result = new(game.Room + suffix,
                    [new(alice, "P1", 1, true, game.First), new(bob, "P2", 0, false, game.Second)],
                    alice, game.When, game.Mode);
                await memory.RecordMatchResultAsync(result, default);
                await postgres.RecordMatchResultAsync(result, default);
            }
            var aggregated = await postgres.GetLegendStatsAsync(season, default);
            Check(aggregated.TotalMatches == 3 && aggregated.Legends.Count == 2, "Unexpected ranked season population.");
            Same(await memory.GetLegendStatsAsync(season, default), aggregated);
            var cards = new[] { first, second };
            var recent = await postgres.ListLegendMatchesAsync(season, cards, 2, default);
            Check(recent.Select(match => match.RoomId).SequenceEqual(new[] { "mirror" + suffix, "different" + suffix }),
                "Unexpected ranked match order or limit.");
            Same(await memory.ListLegendMatchesAsync(season, cards, 2, default), recent);
            Same(await memory.ListLegendMatchesAsync(season, [second], 20, default),
                await postgres.ListLegendMatchesAsync(season, [second], 20, default));
        }
        finally
        {
            await using var command = dataSource.CreateCommand("""
                delete from matches where match_id = any(@rooms);
                delete from ladder_standings where player_id = any(@players);
                """);
            command.Parameters.AddWithValue("rooms", games.Select(game => game.Room + suffix).ToArray());
            command.Parameters.AddWithValue("players", new[] { "alice-" + suffix, "bob-" + suffix });
            await command.ExecuteNonQueryAsync();
        }
    }

    private static async Task VerifyAnnouncementsAsync(NpgsqlDataSource dataSource)
    {
        var postgres = new PostgresAnnouncementStore(dataSource);
        var idempotencyKey = Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UnixEpoch;
        try
        {
            var results = await Task.WhenAll(Enumerable.Range(1, 4).Select(index =>
                postgres.PostAsync(idempotencyKey, $"公告 {index}", now, now.AddSeconds(1), default).AsTask()));
            var announcement = results[0];
            Check(results.All(result => result == announcement), "Concurrent posts must return the original announcement.");
            var freshStore = new PostgresAnnouncementStore(dataSource);
            Check((await freshStore.ListPublicAsync(now, default)).Contains(announcement), "Persisted post missing.");
            Check(!(await freshStore.ListPublicAsync(now.AddSeconds(1), default)).Contains(announcement), "Expired post is public.");
            Check((await freshStore.ListAllAsync(default)).Count(item => item == announcement) == 1, "Admin list must include one original post.");
            await freshStore.DeleteAsync(announcement.Id, default);
            await freshStore.DeleteAsync(announcement.Id, default);
            Check(await freshStore.PostAsync(idempotencyKey, "重试", now, null, default) == announcement, "Deleted post receipt changed.");
            Check(!(await freshStore.ListAllAsync(default)).Contains(announcement), "The retry republished a deleted announcement.");
        }
        finally
        {
            await using var command = dataSource.CreateCommand("delete from announcements where client_id = @client_id;");
            command.Parameters.AddWithValue("client_id", idempotencyKey);
            await command.ExecuteNonQueryAsync();
        }
    }

    private static void Same<T>(T expected, T actual) =>
        Check(JsonSerializer.Serialize(expected) == JsonSerializer.Serialize(actual), "Memory and PostgreSQL responses differ.");

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
