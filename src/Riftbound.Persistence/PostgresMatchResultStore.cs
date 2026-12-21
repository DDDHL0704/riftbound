using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public sealed partial class PostgresMatchResultStore(NpgsqlDataSource dataSource, TimeProvider? timeProvider = null) : IMatchResultStore, ILadderStore, ILegendStatsStore
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private static readonly JsonSerializerOptions RatingJson = new(JsonSerializerDefaults.Web);

    public async ValueTask RecordFinalMatchResultAsync(MatchResultRecord result, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        // Upserting the stable parent locks the room until its result and both ratings commit.
        await LockMatchAsync(connection, transaction, result.RoomId, cancellationToken).ConfigureAwait(false);
        await RecordInTransactionAsync(connection, transaction, result, firstOnly: true, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask RecordMatchResultAsync(MatchResultRecord result, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await LockMatchAsync(connection, transaction, result.RoomId, cancellationToken).ConfigureAwait(false);
        await RecordInTransactionAsync(connection, transaction, result, firstOnly: false, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static async Task RecordInTransactionAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        MatchResultRecord result, bool firstOnly, CancellationToken cancellationToken)
    {
        var existing = await LoadResultAsync(connection, result.RoomId, cancellationToken, transaction).ConfigureAwait(false);
        if (existing is null)
            result = await PreserveCurrentSeatNamesAsync(connection, transaction, result, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            existing = existing with
            {
                Players = await LoadPlayersAsync(connection, result.RoomId, cancellationToken, transaction).ConfigureAwait(false)
            };
            result = MatchResultRecords.PreserveSavedPlayerNames(existing, result);
            if (firstOnly || result.Mode == MatchModes.Ranked || existing.Mode == MatchModes.Ranked
                || result.Mode == MatchModes.Quick && result.DecksBySeat is not null)
            {
                MatchResultRecords.RequireSameFinalResult(existing, result);
                return;
            }
        }

        if (result.Mode == MatchModes.Ranked)
            result = await SettleRankedAsync(connection, transaction, result, cancellationToken).ConfigureAwait(false);

        await UpsertResultAsync(connection, transaction, result, cancellationToken).ConfigureAwait(false);
        await ReplaceResultPlayersAsync(connection, transaction, result, cancellationToken).ConfigureAwait(false);
        await UpsertMatchAsync(connection, transaction, result, cancellationToken).ConfigureAwait(false);
        if (existing is null)
            await AddDeckUsageAsync(connection, transaction, result, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<MatchResultRecord> PreserveCurrentSeatNamesAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, MatchResultRecord result,
        CancellationToken cancellationToken)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        await using (var command = new NpgsqlCommand("""
            select seat, player_id from match_players where match_id=@room_id
            """, connection, transaction))
        {
            command.Parameters.AddWithValue("room_id", result.RoomId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                names[reader.GetString(0)] = reader.GetString(1);
        }
        if (result.Players.Any(player => !names.ContainsKey(player.Seat))) return result;
        var winner = result.Players.FirstOrDefault(player => player.PlayerId == result.WinnerPlayerId);
        return result with
        {
            WinnerPlayerId = winner is null ? null : names[winner.Seat],
            Players = result.Players.Select(player => player with
            {
                PlayerId = names[player.Seat],
                RatingChange = player.RatingChange is { } change ? change with { PlayerId = names[player.Seat] } : null
            }).ToArray()
        };
    }

    public async ValueTask<MatchResultRecord?> GetMatchResultAsync(
        string roomId,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var result = await LoadResultAsync(connection, roomId, cancellationToken).ConfigureAwait(false);
        return result is null
            ? null
            : result with
            {
                Players = await LoadPlayersAsync(connection, result.RoomId, cancellationToken).ConfigureAwait(false)
            };
    }

    public async ValueTask<PlayerMatchStatsRecord> GetPlayerMatchStatsAsync(
        string playerId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            select count(*)::int,
                   count(*) filter (where won)::int
            from match_result_players p
            join match_results r on r.match_id = p.match_id
            where p.player_id = @player_id and r.voided = false;
            """;
        var normalizedPlayerId = NormalizeRequired(playerId, nameof(playerId));
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("player_id", normalizedPlayerId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return new PlayerMatchStatsRecord(normalizedPlayerId, 0, 0, 0, 0);
        }

        var totalMatches = reader.GetInt32(0);
        var wins = reader.GetInt32(1);
        var losses = totalMatches - wins;
        return new PlayerMatchStatsRecord(
            normalizedPlayerId,
            totalMatches,
            wins,
            losses,
            totalMatches == 0 ? 0 : (double)wins / totalMatches);
    }

    public async ValueTask<int> CountCompletedMatchesAsync(string playerId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            select count(*)::int
            from match_result_players p
            join match_results r on r.match_id = p.match_id
            where p.player_id = @player_id and not r.voided
              and (r.mode is distinct from @tournament_mode or
                   coalesce(r.tournament_game_completed, r.finish_reason is null or r.finish_reason <> all(@forfeit_codes)));
            """);
        command.Parameters.AddWithValue("player_id", NormalizeRequired(playerId, nameof(playerId)));
        command.Parameters.AddWithValue("tournament_mode", MatchModes.Tournament);
        command.Parameters.AddWithValue("forfeit_codes", TournamentGameLossDecision.ForfeitCodes.ToArray());
        return (int)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    public async ValueTask<IReadOnlyList<MatchResultRecord>> ListMatchResultsForPlayerAsync(
        string playerId,
        int limit,
        CancellationToken cancellationToken)
    {
        const string sql = """
            with recent as (
                select mr.match_id, mr.winner_player_id, mr.finished_at, mr.mode, mr.finish_reason,
                       mr.rating_suppressed_reason, mr.voided, mr.void_reason, mr.voided_by, mr.voided_at,
                       mr.tournament_game_completed,
                       -- Only legacy results need the format from the last authoritative checkpoint.
                       coalesce(mr.best_of, (
                           select case s.payload #>> '{seriesState,bestOf}' when '3' then 3 when '1' then 1 end
                           from state_snapshots s
                           where s.match_id = mr.match_id
                           order by s.last_event_sequence desc, s.state_tick desc
                           limit 1
                       )) as best_of
                from match_results mr
                join match_result_players mine on mine.match_id = mr.match_id
                where mine.player_id = @player_id
                order by mr.finished_at desc, mr.match_id
                limit @limit
            )
            select recent.match_id, recent.winner_player_id, recent.finished_at, recent.mode, recent.finish_reason,
                   recent.rating_suppressed_reason, recent.voided, recent.void_reason, recent.voided_by, recent.voided_at,
                   recent.tournament_game_completed, recent.best_of,
                   player.player_id, player.seat, player.score, player.won, player.legend_card_no,
                   player.rating_change::text
            from recent
            join match_result_players player on player.match_id=recent.match_id
            order by recent.finished_at desc, recent.match_id,
                     case player.seat when 'P1' then 0 when 'P2' then 1 else 2 end, player.player_id;
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("player_id", NormalizeRequired(playerId, nameof(playerId)));
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 100));

        var results = new List<MatchResultRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        MatchResultRecord? current = null;
        var players = new List<MatchResultPlayerRecord>(2);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var roomId = reader.GetString(0);
            if (current is null || current.RoomId != roomId)
            {
                if (current is not null) results.Add(current with { Players = players.ToArray() });
                current = ReadResult(reader);
                players = new List<MatchResultPlayerRecord>(2);
            }

            players.Add(new MatchResultPlayerRecord(reader.GetString(12), reader.GetString(13), reader.GetInt32(14),
                reader.GetBoolean(15), NullableText(reader, 16),
                reader.IsDBNull(17) ? null : JsonSerializer.Deserialize<RatingChangeDto>(reader.GetString(17), RatingJson)));
        }
        if (current is not null) results.Add(current with { Players = players.ToArray() });

        return results;
    }

    public async ValueTask<IReadOnlyList<PlayerLeaderboardEntryRecord>> ListLeaderboardAsync(
        int limit,
        CancellationToken cancellationToken)
    {
        const string sql = """
            select p.player_id,
                   count(*)::int as total_matches,
                   count(*) filter (where won)::int as wins
            from match_result_players p
            join match_results r on r.match_id = p.match_id
            where r.voided = false
            group by p.player_id
            order by wins desc,
                     (case when count(*) = 0 then 0 else (count(*) filter (where won))::double precision / count(*) end) desc,
                     count(*) desc,
                     p.player_id
            limit @limit;
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 100));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        var entries = new List<PlayerLeaderboardEntryRecord>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var playerId = reader.GetString(0);
            var totalMatches = reader.GetInt32(1);
            var wins = reader.GetInt32(2);
            var losses = totalMatches - wins;
            entries.Add(new PlayerLeaderboardEntryRecord(
                playerId,
                totalMatches,
                wins,
                losses,
                totalMatches == 0 ? 0 : (double)wins / totalMatches));
        }

        return entries;
    }

    private static async Task LockMatchAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string roomId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            insert into matches (match_id, status) values (@room, 'FINISHED') on conflict (match_id) do nothing;
            select match_id from matches where match_id = @room for update;
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("room", NormalizeRequired(roomId, nameof(roomId)));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<IReadOnlyList<PlayerLegendDto>> ListPlayerLegendsAsync(string playerId, CancellationToken cancellationToken)
    {
        const string sql = """
            select legend_card_no, count(*)::int as games, count(*) filter (where won)::int
            from match_result_players
            where player_id = @player_id and legend_card_no ~ '[^[:space:]]'
              and match_id in (select match_id from match_results where voided = false)
            group by legend_card_no
            order by games desc, legend_card_no collate "C";
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("player_id", NormalizeRequired(playerId, nameof(playerId)));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var legends = new List<PlayerLegendDto>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var games = reader.GetInt32(1);
            var wins = reader.GetInt32(2);
            legends.Add(new(reader.GetString(0), games, wins, (double)wins / games));
        }
        return legends;
    }

    private static async Task UpsertMatchAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        MatchResultRecord result,
        CancellationToken cancellationToken)
    {
        const string sql = """
            insert into matches (match_id, status, winner_player_id, updated_at)
            values (@match_id, 'FINISHED', @winner_player_id, now())
            on conflict (match_id) do update
            set status = 'FINISHED',
                winner_player_id = excluded.winner_player_id,
                updated_at = now();
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("match_id", NormalizeRequired(result.RoomId, nameof(result.RoomId)));
        command.Parameters.AddWithValue("winner_player_id", NpgsqlDbType.Text, (object?)result.WinnerPlayerId ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task UpsertResultAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        MatchResultRecord result,
        CancellationToken cancellationToken)
    {
        const string sql = """
            insert into match_results (match_id, winner_player_id, finished_at, mode, finish_reason, rating_suppressed_reason,
                                       voided, void_reason, voided_by, voided_at, updated_at, tournament_game_completed, best_of)
            values (@match_id, @winner_player_id, @finished_at, @mode, @finish_reason, @rating_suppressed_reason,
                    @voided, @void_reason, @voided_by, @voided_at, now(), @tournament_game_completed, @best_of)
            on conflict (match_id) do update
            set winner_player_id = excluded.winner_player_id,
                finished_at = excluded.finished_at,
                mode = excluded.mode,
                finish_reason = excluded.finish_reason,
                rating_suppressed_reason = excluded.rating_suppressed_reason,
                voided = excluded.voided,
                void_reason = excluded.void_reason,
                voided_by = excluded.voided_by,
                voided_at = excluded.voided_at,
                tournament_game_completed = excluded.tournament_game_completed,
                best_of = excluded.best_of,
                updated_at = now();
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("match_id", NormalizeRequired(result.RoomId, nameof(result.RoomId)));
        command.Parameters.AddWithValue("winner_player_id", NpgsqlDbType.Text, (object?)result.WinnerPlayerId ?? DBNull.Value);
        command.Parameters.AddWithValue("finished_at", result.FinishedAtUtc.ToUniversalTime());
        command.Parameters.AddWithValue("mode", NpgsqlDbType.Text, (object?)result.Mode ?? DBNull.Value);
        command.Parameters.AddWithValue("finish_reason", NpgsqlDbType.Text, (object?)result.FinishReason ?? DBNull.Value);
        command.Parameters.AddWithValue("rating_suppressed_reason", NpgsqlDbType.Text, (object?)result.RatingSuppressedReason ?? DBNull.Value);
        command.Parameters.AddWithValue("tournament_game_completed", NpgsqlDbType.Boolean, (object?)result.TournamentGameCompleted ?? DBNull.Value);
        command.Parameters.AddWithValue("best_of", NpgsqlDbType.Integer, (object?)result.BestOf ?? DBNull.Value);
        command.Parameters.AddWithValue("voided", result.Voided);
        command.Parameters.AddWithValue("void_reason", NpgsqlDbType.Text, (object?)result.VoidReason ?? DBNull.Value);
        command.Parameters.AddWithValue("voided_by", NpgsqlDbType.Text, (object?)result.VoidedBy ?? DBNull.Value);
        command.Parameters.AddWithValue("voided_at", NpgsqlDbType.TimestampTz, (object?)result.VoidedAtUtc ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ReplaceResultPlayersAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        MatchResultRecord result,
        CancellationToken cancellationToken)
    {
        await using (var delete = new NpgsqlCommand(
            "delete from match_result_players where match_id = @match_id;",
            connection,
            transaction))
        {
            delete.Parameters.AddWithValue("match_id", NormalizeRequired(result.RoomId, nameof(result.RoomId)));
            await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        const string insertSql = """
            insert into match_result_players (match_id, player_id, seat, score, won, legend_card_no, rating_change,
                                              finished_at, history_mode)
            values (@match_id, @player_id, @seat, @score, @won, @legend, @rating, @finished_at, @history_mode);
            """;
        foreach (var player in result.Players)
        {
            await using var insert = new NpgsqlCommand(insertSql, connection, transaction);
            insert.Parameters.AddWithValue("match_id", NormalizeRequired(result.RoomId, nameof(result.RoomId)));
            insert.Parameters.AddWithValue("player_id", NormalizeRequired(player.PlayerId, nameof(player.PlayerId)));
            insert.Parameters.AddWithValue("seat", NormalizeRequired(player.Seat, nameof(player.Seat)));
            insert.Parameters.AddWithValue("score", Math.Max(0, player.Score));
            insert.Parameters.AddWithValue("won", player.Won);
            insert.Parameters.AddWithValue("finished_at", result.FinishedAtUtc.ToUniversalTime());
            insert.Parameters.AddWithValue("history_mode", NpgsqlDbType.Text, (object?)result.HistoryMode ?? DBNull.Value);
            insert.Parameters.AddWithValue("legend", NpgsqlDbType.Text, (object?)player.LegendCardNo ?? DBNull.Value);
            var rating = player.RatingChange is null ? null : JsonSerializer.Serialize(player.RatingChange, RatingJson);
            insert.Parameters.AddWithValue("rating", NpgsqlDbType.Jsonb, (object?)rating ?? DBNull.Value);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<MatchResultRecord?> LoadResultAsync(
        NpgsqlConnection connection,
        string roomId,
        CancellationToken cancellationToken,
        NpgsqlTransaction? transaction = null)
    {
        const string sql = """
            select match_id, winner_player_id, finished_at, mode, finish_reason, rating_suppressed_reason,
                   voided, void_reason, voided_by, voided_at, tournament_game_completed, best_of
            from match_results
            where match_id = @match_id;
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("match_id", NormalizeRequired(roomId, nameof(roomId)));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadResult(reader)
            : null;
    }

    private static async Task<IReadOnlyList<MatchResultPlayerRecord>> LoadPlayersAsync(
        NpgsqlConnection connection,
        string roomId,
        CancellationToken cancellationToken,
        NpgsqlTransaction? transaction = null)
    {
        const string sql = """
            select player_id, seat, score, won, legend_card_no, rating_change
            from match_result_players
            where match_id = @match_id
            order by case seat when 'P1' then 0 when 'P2' then 1 else 2 end, player_id;
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("match_id", NormalizeRequired(roomId, nameof(roomId)));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var players = new List<MatchResultPlayerRecord>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            players.Add(new MatchResultPlayerRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetBoolean(3),
                NullableText(reader, 4),
                reader.IsDBNull(5) ? null : JsonSerializer.Deserialize<RatingChangeDto>(reader.GetString(5), RatingJson)));
        }

        return players;
    }

    private static MatchResultRecord ReadResult(NpgsqlDataReader reader)
    {
        return new MatchResultRecord(
            reader.GetString(0),
            [],
            NullableText(reader, 1),
            reader.GetFieldValue<DateTimeOffset>(2),
            NullableText(reader, 3),
            NullableText(reader, 4),
            NullableText(reader, 5),
            !reader.IsDBNull(6) && reader.GetBoolean(6),
            NullableText(reader, 7), NullableText(reader, 8),
            reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9))
        {
            TournamentGameCompleted = reader.IsDBNull(10) ? null : reader.GetBoolean(10),
            BestOf = reader.IsDBNull(11) ? null : reader.GetInt32(11)
        };
    }

    private static string? NullableText(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static string NormalizeRequired(string? value, string name)
    {
        var normalized = (value ?? string.Empty).Trim();
        if (normalized.Length == 0)
        {
            throw new ArgumentException($"{name} is required.", name);
        }

        return normalized;
    }
}
