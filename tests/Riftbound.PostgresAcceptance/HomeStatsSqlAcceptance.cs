using System.Text.Json;
using Npgsql;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;

internal static class HomeStatsSqlAcceptance
{
    internal static async Task RunAsync(NpgsqlDataSource dataSource)
    {
        await VerifyLegendStatsAsync(dataSource);
        await VerifyTimedOutRankedResultAsync(dataSource);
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

    private static async Task VerifyTimedOutRankedResultAsync(NpgsqlDataSource dataSource)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var room = "HOME-TIMEOUT-" + suffix;
        var alice = "timeout-a-" + suffix;
        var bob = "timeout-b-" + suffix;
        var results = new PostgresMatchResultStore(dataSource);
        try
        {
            var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
            var deck = PreconstructedDeckCatalog.Build(catalog, OfficialDeckFormat.ChinaStandard20260724)
                .Single(item => item.Id == "lillia-lowcurve").Decklist;
            var session = new MatchSession(MatchState.Create(room), new CoreRuleEngine(), NoopMatchJournal.Instance,
                NoopMatchPlayerStore.Instance, MatchSessionOptions.ForRanked(alice, bob));
            await session.EnsurePlayerAsync(alice, default);
            await session.EnsurePlayerAsync(bob, default);
            var submit = new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo,
                deck.MainDeck, deck.RuneDeck, deck.Battlefields);
            Check((await session.SubmitDeckAsync(alice, "deck-a", submit, null, default)).Accepted, "Ranked timeout deck A was rejected.");
            Check((await session.SubmitDeckAsync(bob, "deck-b", submit, null, default)).Accepted, "Ranked timeout deck B was rejected.");
            Check((await session.ReadyAsync(alice, "ready-a", null, default)).Accepted, "Ranked timeout ready A was rejected.");
            Check((await session.ReadyAsync(bob, "ready-b", null, default)).Accepted, "Ranked timeout ready B was rejected.");
            var timeout = await new MatchTournamentAdjudicationService(results)
                .ApplyGameLossAsync(session,
                    "player-clock-timeout", new TournamentGameLossDecision(1, bob), default);
            Check(timeout.Accepted, "Ranked timeout adjudication was rejected.");
            var season = LadderRules.SeasonAt(DateTimeOffset.UtcNow);
            var matches = await results.ListLegendMatchesAsync(LadderRules.GetSeasonWindow(season.Id)!,
                [deck.LegendCardNo], 50, default);
            Check(matches.Any(match => match.RoomId == room),
                "A timed-out ranked finish was not counted in monthly legend matches.");
        }
        finally
        {
            await using var command = dataSource.CreateCommand("delete from matches where match_id = @room;");
            command.Parameters.AddWithValue("room", room);
            await command.ExecuteNonQueryAsync();
            await using var players = dataSource.CreateCommand("delete from ladder_standings where player_id = any(@players);");
            players.Parameters.AddWithValue("players", new[] { alice, bob });
            await players.ExecuteNonQueryAsync();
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
