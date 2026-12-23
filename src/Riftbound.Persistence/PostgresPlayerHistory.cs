using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public sealed partial class PostgresMatchResultStore : IPlayerHistoryStore
{
    public async ValueTask<PlayerHistoryPage> ReadHistoryAsync(PlayerHistoryQuery query, CancellationToken cancellationToken)
    {
        // Count and seek share the same filters and PostgreSQL snapshot. Only the page
        // needs the cursor, opponent rows and checkpoint metadata.
        const string filter = """
            from match_result_players mine
            where mine.player_id = @player
              and (@mode is null or mine.history_mode = @mode)
              and (@won is null or (mine.won = @won and exists (
                  select 1 from match_results valid where valid.match_id = mine.match_id and not valid.voided)))
            """;
        var seek = query.Before is null ? "" : """
            and (mine.finished_at, mine.match_id collate "C") < (@before, @room)
            """;
        var sql = $$"""
            with page as materialized (
                select mine.match_id, mine.finished_at, mine.history_mode
                {{filter}}
                {{seek}}
                order by mine.finished_at desc, mine.match_id collate "C" desc
                limit @take
            ), recent as materialized (
                select r.match_id, r.winner_player_id, page.finished_at, page.history_mode, r.finish_reason,
                       r.rating_suppressed_reason, r.voided, r.void_reason, r.voided_by, r.voided_at,
                       r.tournament_game_completed,
                       coalesce(r.best_of, (
                           select case s.payload #>> '{seriesState,bestOf}' when '3' then 3 when '1' then 1 end
                           from state_snapshots s where s.match_id = r.match_id
                           order by s.last_event_sequence desc, s.state_tick desc limit 1
                       )) as best_of,
                       case when @own and not r.voided then exists (
                           select 1 from matches m
                           join match_players seat on seat.match_id = m.match_id and seat.player_id = @player
                           join match_players other on other.match_id = m.match_id and other.seat <> seat.seat
                           join state_snapshots last_step on last_step.match_id = m.match_id
                               and last_step.state_tick = m.current_tick and last_step.last_event_sequence = m.last_event_sequence
                           where m.match_id = r.match_id and m.status = 'FINISHED' and m.last_event_sequence > 0
                             and not exists (select 1 from development_removed_rooms d where d.room_id = m.match_id)
                             and (m.development_resume_state->>'status' = 'IN_PROGRESS' or exists (
                                 select 1 from game_events e where e.match_id = m.match_id and e.event_type = 'MATCH_STARTED'))
                       ) else false end as replay_available,
                       -- The settings of a room never change, and its first checkpoint has no board yet.
                       case when @own then (
                           select first_step.payload->'sessionOptions' from state_snapshots first_step
                           where first_step.match_id = r.match_id
                           order by first_step.last_event_sequence limit 1
                       )::text end as settings
                from page join match_results r using (match_id)
            )
            select recent.*, p.player_id, p.seat, p.score, p.won, p.legend_card_no, p.rating_change::text, totals.n
            from (select count(*) as n {{filter}}) totals
            left join recent on true
            left join match_result_players p on p.match_id = recent.match_id
            order by recent.finished_at desc, recent.match_id collate "C" desc, p.seat;
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("player", query.PlayerId);
        command.Parameters.AddWithValue("mode", NpgsqlDbType.Text, (object?)query.Mode ?? DBNull.Value);
        command.Parameters.AddWithValue("won", NpgsqlDbType.Boolean, (object?)query.Won ?? DBNull.Value);
        command.Parameters.AddWithValue("own", query.IncludeReplay);
        command.Parameters.AddWithValue("take", query.Limit + 1);
        if (query.Before is { } before)
        {
            command.Parameters.AddWithValue("before", before.FinishedAtUtc.ToUniversalTime());
            command.Parameters.AddWithValue("room", before.RoomId);
        }

        var rows = new List<PlayerHistoryRow>(query.Limit + 1);
        var players = new List<MatchResultPlayerRecord>(2);
        long total = 0;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            total = reader.GetInt64(20);
            if (reader.IsDBNull(0)) break; // The count survives an empty page.
            if (rows.Count == 0 || rows[^1].Result.RoomId != reader.GetString(0))
            {
                players = new(2);
                var settings = NullableText(reader, 13) is { } options
                    ? JsonSerializer.Deserialize<MatchSessionOptions>(options, JsonSerializerOptions.Web)?.InviteSettings : null;
                rows.Add(new(ReadResult(reader) with { Players = players, Settings = settings }, reader.GetBoolean(12)));
            }
            players.Add(new(reader.GetString(14), reader.GetString(15), reader.GetInt32(16), reader.GetBoolean(17),
                NullableText(reader, 18), reader.IsDBNull(19) ? null :
                    JsonSerializer.Deserialize<RatingChangeDto>(reader.GetString(19), RatingJson)));
        }
        return PlayerHistoryPage.FromRows(rows, total, query.Limit);
    }
}
