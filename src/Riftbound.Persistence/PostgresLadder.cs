using System.Data;
using Npgsql;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public sealed partial class PostgresMatchResultStore
{
    // Keep this order aligned with LadderRules.OrderStandings.
    private const string StandingOrder = "rating desc, reached_order, player_id collate \"C\"";

    private long pairingRevision;
    public long PairingRevision => Volatile.Read(ref pairingRevision);

    public ValueTask RenamePlayerAsync(string oldPlayerId, string newPlayerId, CancellationToken cancellationToken)
    {
        // The identity transaction has already renamed the historical opponents in PostgreSQL.
        Interlocked.Increment(ref pairingRevision);
        return ValueTask.CompletedTask;
    }

    public async ValueTask<bool> VoidMatchAsync(string roomId, string reason, string actor, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        while (true)
        {
            var result = await TryVoidMatchAsync(connection, roomId, reason, actor, cancellationToken).ConfigureAwait(false);
            if (result.HasValue) return result.Value;
        }
    }

    private async Task<bool?> TryVoidMatchAsync(NpgsqlConnection connection, string roomId, string reason,
        string actor, CancellationToken cancellationToken)
    {
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var lockedPlayerIds = await LockResultPlayerAccountsAsync(connection, transaction, roomId, cancellationToken)
            .ConfigureAwait(false);
        await using (var lockRoom = new NpgsqlCommand(
            "select match_id from matches where match_id=@room for update", connection, transaction))
        {
            lockRoom.Parameters.AddWithValue("room", roomId);
            if (await lockRoom.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is null) return false;
        }
        var result = await LoadResultAsync(connection, roomId, cancellationToken, transaction).ConfigureAwait(false);
        if (result is null || result.Mode != MatchModes.Ranked) return false;
        // Every accepted admin request is audited, including retries. Only the first reverses ratings.
        await PostgresAdminAuditStore.RecordAsync(connection, transaction, "void-match", actor, roomId, reason,
            cancellationToken).ConfigureAwait(false);
        if (result.Voided)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        await using (var ladderGate = new NpgsqlCommand("select pg_advisory_xact_lock(146800651, 1)", connection, transaction))
            await ladderGate.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        result = result with
        {
            Players = await LoadPlayersAsync(connection, roomId, cancellationToken, transaction).ConfigureAwait(false)
        };
        // A rename may commit while we are waiting on the old handle. Release the old
        // locks before retrying so account locks always follow the same sort order.
        if (!lockedPlayerIds.ToHashSet(StringComparer.Ordinal).SetEquals(result.Players.Select(player => player.PlayerId)))
            return null;
        foreach (var player in result.Players)
        {
            if (player.RatingChange is not { } change) continue;
            var standing = await FindStandingAsync(connection, transaction, change.Season, player.PlayerId,
                cancellationToken).ConfigureAwait(false);
            await SaveStandingAsync(connection, transaction, standing with
            {
                Rating = standing.Rating - change.Delta,
                Games = Math.Max(0, standing.Games - 1),
                Wins = Math.Max(0, standing.Wins - (player.Won ? 1 : 0)),
                Losses = Math.Max(0, standing.Losses - (result.WinnerPlayerId is not null && !player.Won ? 1 : 0))
            }, cancellationToken, preserveReachedOrder: true).ConfigureAwait(false);
        }
        await using (var mark = new NpgsqlCommand("""
            update match_results set voided=true, void_reason=@reason, voided_by=@actor, voided_at=now(),
                rating_suppressed_reason='MATCH_VOIDED', updated_at=now()
            where match_id=@room and voided=false;
            """, connection, transaction))
        {
            mark.Parameters.AddWithValue("room", roomId);
            mark.Parameters.AddWithValue("reason", reason);
            mark.Parameters.AddWithValue("actor", actor);
            await mark.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        Interlocked.Increment(ref pairingRevision);
        return true;
    }

    public async ValueTask<string?> GetLatestRankedOpponentAsync(string playerId, CancellationToken cancellationToken)
    {
        const string sql = """
            select opponent.player_id
            from match_results r
            join match_result_players mine on mine.match_id = r.match_id and mine.player_id = @player
            join match_result_players opponent on opponent.match_id = r.match_id and opponent.player_id <> @player
            where r.mode = 'ranked' and r.voided = false
            order by r.finished_at desc, r.match_id desc
            limit 1;
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("player", playerId);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
    }

    public async ValueTask<LadderStanding> GetStandingAsync(string season, string playerId, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await FindStandingAsync(connection, null, season, playerId, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<PlayerProfileDataRecord> GetPlayerProfileDataAsync(string season, string playerId,
        IMatchResultStore matchResults, CancellationToken cancellationToken)
    {
        playerId = NormalizeRequired(playerId, nameof(playerId));
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken)
            .ConfigureAwait(false);

        var window = LadderRules.GetSeasonWindow(season)!;
        // Filter on the (player_id, match_id) index before the window. A draw breaks
        // both streaks, while voided games never enter the ordered results.
        await using var command = new NpgsqlCommand("""
            with mine as (
                select coalesce(r.mode, '') as mode, p.won,
                       bool_and(p.won) over recent as winning,
                       bool_and(not p.won and r.winner_player_id is not null) over recent as losing
                from match_result_players p join match_results r using (match_id)
                where p.player_id = @player and not r.voided
                window recent as (order by r.finished_at desc, r.match_id rows unbounded preceding)
            )
            select mode, count(*)::int, count(*) filter (where won)::int,
                   count(*) filter (where winning)::int, count(*) filter (where losing)::int
            from mine group by mode;

            select r.finished_at, (p.rating_change->>'after')::int, (p.rating_change->>'delta')::int
            from match_result_players p join match_results r using (match_id)
            where p.player_id = @player and r.mode = 'ranked' and not r.voided
              and r.finished_at >= @start and r.finished_at < @end and p.rating_change is not null
            order by r.finished_at, r.match_id desc;
            """, connection, transaction);
        command.Parameters.AddWithValue("player", playerId);
        AddSeasonParameters(command, window);
        var modes = new List<PlayerModeStatsDto>();
        var ranked = new List<(DateTimeOffset AtUtc, int After, int Delta)>();
        int winning = 0, losing = 0;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                modes.Add(new(reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2)));
                winning += reader.GetInt32(3);
                losing += reader.GetInt32(4);
            }
            await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                ranked.Add((reader.GetFieldValue<DateTimeOffset>(0), reader.GetInt32(1), reader.GetInt32(2)));
        }
        PlayerStreakDto? streak = winning + losing == 0 ? null : new(winning > 0, winning + losing);
        var standing = await FindStandingAsync(connection, transaction, season, playerId, cancellationToken)
            .ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return PlayerProfileDataRecord.From(standing, window, modes, streak, ranked);
    }

    public async ValueTask<LadderDto> GetLadderAsync(LadderSeasonDto season, int limit, string? playerId,
        CancellationToken cancellationToken)
    {
        var sql = $"""
            select s.player_id, s.rating, s.wins, s.losses, a.card_no
            from ladder_standings s
            left join player_avatars a using (player_id)
            where s.season_id = @season and s.games > 0
            order by {StandingOrder}
            limit @limit;
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        // The page and the caller's rank must reflect the same set of committed results.
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("season", season.Id);
        command.Parameters.AddWithValue("limit", limit);
        var entries = new List<LadderEntryDto>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var rank = entries.Count + 1;
                var rating = reader.GetInt32(1);
                entries.Add(new(rank, reader.GetString(0), rating, LadderRules.Tier(rating, rank),
                    reader.GetInt32(2), reader.GetInt32(3), NullableText(reader, 4)));
            }
        }
        var me = entries.FirstOrDefault(entry => entry.PlayerId == playerId);
        if (me is null && playerId is not null)
        {
            var standing = await FindStandingAsync(connection, transaction, season.Id, playerId, cancellationToken)
                .ConfigureAwait(false);
            if (standing.Rank is not null) me = standing.ToEntry();
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new(season, entries, me);
    }

    private static async Task<string[]> LockResultPlayerAccountsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string roomId, CancellationToken cancellationToken)
    {
        var playerIds = await LoadResultPlayerIdsAsync(connection, transaction, roomId, cancellationToken)
            .ConfigureAwait(false);
        foreach (var playerId in playerIds)
        {
            await using var accountLock = new NpgsqlCommand(
                "select handle from player_identity where handle=@player for update", connection, transaction);
            accountLock.Parameters.AddWithValue("player", playerId);
            await accountLock.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        }
        return playerIds;
    }

    private static async Task<string[]> LoadResultPlayerIdsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string roomId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            select player_id from match_result_players where match_id=@room order by player_id collate "C";
            """, connection, transaction);
        command.Parameters.AddWithValue("room", roomId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var playerIds = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            playerIds.Add(reader.GetString(0));
        return playerIds.ToArray();
    }

    public async ValueTask SetAvatarAsync(string playerId, string? cardNo, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await WriteAvatarAsync(connection, null, playerId, cardNo, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> TrySetAccountAvatarAsync(string playerId, string? cardNo, string accountKey,
        PlayerIdentityService identity, CancellationToken cancellationToken)
    {
        if (!PlayerIdentityService.HasValidKey(accountKey)) return false;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        // Read the current credential under the row lock. Rename and credential changes must wait for the write.
        await using (var owner = new NpgsqlCommand("""
            select key_hash, banned, ban_until_utc, is_registered from player_identity
            where handle=@player
            for share
            """, connection, transaction))
        {
            owner.Parameters.AddWithValue("player", playerId);
            await using var reader = await owner.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
                || reader.IsDBNull(3)
                || !reader.GetBoolean(3)
                || PlayerIdentityService.IsBanActive(reader.GetBoolean(1),
                    reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2), clock.GetUtcNow())
                || reader.GetString(0) != PlayerKeyHasher.Hash(accountKey.Trim()))
                return false;
        }
        await WriteAvatarAsync(connection, transaction, playerId, cardNo, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static async Task WriteAvatarAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction,
        string playerId, string? cardNo, CancellationToken cancellationToken)
    {
        const string upsert = """
            insert into player_avatars (player_id, card_no) values (@player, @card)
            on conflict (player_id) do update set card_no = excluded.card_no;
            """;
        await using var command = new NpgsqlCommand(cardNo is null ?
            "delete from player_avatars where player_id = @player" : upsert, connection, transaction);
        command.Parameters.AddWithValue("player", playerId);
        if (cardNo is not null) command.Parameters.AddWithValue("card", cardNo);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<LadderStanding> FindStandingAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction,
        string season, string playerId, CancellationToken cancellationToken) =>
        (await FindStandingsAsync(connection, transaction, season, [playerId], cancellationToken).ConfigureAwait(false))[playerId];

    public async ValueTask<IReadOnlyDictionary<string, LadderStanding>> GetStandingsAsync(
        string season, IReadOnlyList<string> playerIds, CancellationToken cancellationToken)
    {
        if (playerIds.Count == 0) return new Dictionary<string, LadderStanding>();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await FindStandingsAsync(connection, null, season, playerIds.ToArray(), cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyDictionary<string, LadderStanding>> FindStandingsAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction,
        string season, string[] playerIds, CancellationToken cancellationToken)
    {
        var sql = $"""
            with ranked as (
                select player_id, row_number() over (order by {StandingOrder})::int as rank
                from ladder_standings
                where season_id = @season and games > 0
                  -- Keep every tie, but skip the lower ladder and skip ranking entirely for unranked profiles.
                  and rating >= (select min(rating) from ladder_standings
                                 where season_id = @season and player_id = any(@players) and games > 0)
            )
            select s.season_id, s.rating, s.games, s.wins, s.losses, s.reached_order, a.card_no, ranked.rank, p.player_id
            from unnest(@players) as p(player_id)
            left join lateral (
                select season_id, rating, games, wins, losses, reached_order
                from ladder_standings
                where player_id = p.player_id and season_id <= @season
                order by season_id desc limit 1
            ) s on true
            left join ranked using (player_id)
            left join player_avatars a using (player_id);
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("season", season);
        command.Parameters.AddWithValue("players", playerIds);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var standings = new Dictionary<string, LadderStanding>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var playerId = reader.GetString(8);
            var rowSeason = NullableText(reader, 0);
            var avatar = NullableText(reader, 6);
            if (rowSeason == season)
            {
                standings[playerId] = new(season, playerId, reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3),
                    reader.GetInt32(4), reader.GetInt64(5), reader.IsDBNull(7) ? null : reader.GetInt32(7), avatar);
            }
            else
            {
                var rating = rowSeason is null ? LadderRules.StartingRating :
                    LadderRules.StartingRatingFor(season, rowSeason, reader.GetInt32(1));
                standings[playerId] = new(season, playerId, rating, AvatarCardNo: avatar);
            }
        }
        return standings;
    }

    private static async Task<MatchResultRecord> SettleRankedAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        MatchResultRecord result, CancellationToken cancellationToken)
    {
        MatchResultRecords.RequireRankedPlayers(result);
        // Both players and the leaderboard rank must be evaluated against one ordering of
        // settlements, including when two API processes finish different rooms at once.
        await using (var gate = new NpgsqlCommand("select pg_advisory_xact_lock(146800651, 1)", connection, transaction))
            await gate.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        var season = LadderRules.SeasonAt(result.FinishedAtUtc).Id;
        var players = result.Players.OrderBy(player => player.PlayerId, StringComparer.Ordinal).ToArray();
        var first = await FindStandingAsync(connection, transaction, season, players[0].PlayerId, cancellationToken).ConfigureAwait(false);
        var second = await FindStandingAsync(connection, transaction, season, players[1].PlayerId, cancellationToken).ConfigureAwait(false);
        var won = result.WinnerPlayerId is null ? (bool?)null : result.WinnerPlayerId == first.PlayerId;
        var localDate = result.FinishedAtUtc.ToOffset(TimeSpan.FromHours(8)).Date;
        await using var pairCount = new NpgsqlCommand("""
            select count(*) from match_results r
            join match_result_players p1 on p1.match_id = r.match_id and p1.player_id = @first
            join match_result_players p2 on p2.match_id = r.match_id and p2.player_id = @second
            where r.mode = 'ranked' and coalesce(r.voided, false) = false
              and (r.finished_at at time zone 'Asia/Shanghai')::date = @day;
            """, connection, transaction);
        pairCount.Parameters.AddWithValue("first", first.PlayerId);
        pairCount.Parameters.AddWithValue("second", second.PlayerId);
        pairCount.Parameters.AddWithValue("day", localDate);
        var sameDayMatches = Convert.ToInt32(await pairCount.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        var suppressed = sameDayMatches >= 3;
        var delta = suppressed ? 0 : LadderRules.EloDelta(first.Rating, second.Rating, won is null ? 0.5 : won.Value ? 1 : 0);
        await SaveStandingAsync(connection, transaction, first.Apply(delta, won, 0), cancellationToken).ConfigureAwait(false);
        await SaveStandingAsync(connection, transaction, second.Apply(-delta, !won, 0), cancellationToken).ConfigureAwait(false);

        for (var i = 0; i < players.Length; i++)
        {
            var before = i == 0 ? first : second;
            var after = await FindStandingAsync(connection, transaction, season, before.PlayerId, cancellationToken).ConfigureAwait(false);
            var change = LadderRules.Change(result, before, after);
            players[i] = players[i] with
            {
                RatingChange = suppressed ? change with { Delta = 0, SuppressedReason = "DAILY_OPPONENT_LIMIT" } : change
            };
        }
        return result with
        {
            Players = players,
            RatingSuppressedReason = suppressed ? "DAILY_OPPONENT_LIMIT" : null
        };
    }

    private static async Task SaveStandingAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        LadderStanding standing, CancellationToken cancellationToken, bool preserveReachedOrder = false)
    {
        const string sql = """
            insert into ladder_standings (season_id, player_id, rating, games, wins, losses, reached_order)
            values (@season, @player, @rating, @games, @wins, @losses, nextval('ladder_reached_order'))
            on conflict (season_id, player_id) do update
            set rating = excluded.rating, games = excluded.games, wins = excluded.wins, losses = excluded.losses,
                reached_order = case when ladder_standings.games > 0 and ladder_standings.rating = excluded.rating
                    then ladder_standings.reached_order else excluded.reached_order end;
            """;
        const string preserveOrderSql = """
            insert into ladder_standings (season_id, player_id, rating, games, wins, losses, reached_order)
            values (@season, @player, @rating, @games, @wins, @losses, @reached_order)
            on conflict (season_id, player_id) do update
            set rating = excluded.rating, games = excluded.games, wins = excluded.wins, losses = excluded.losses,
                reached_order = ladder_standings.reached_order;
            """;
        await using var command = new NpgsqlCommand(preserveReachedOrder ? preserveOrderSql : sql, connection, transaction);
        command.Parameters.AddWithValue("season", standing.Season);
        command.Parameters.AddWithValue("player", standing.PlayerId);
        command.Parameters.AddWithValue("rating", standing.Rating);
        command.Parameters.AddWithValue("games", standing.Games);
        command.Parameters.AddWithValue("wins", standing.Wins);
        command.Parameters.AddWithValue("losses", standing.Losses);
        if (preserveReachedOrder) command.Parameters.AddWithValue("reached_order", standing.ReachedOrder);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
