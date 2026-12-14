using Npgsql;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public sealed partial class PostgresMatchResultStore
{
    public async ValueTask<LegendStatsDto> GetLegendStatsAsync(LadderSeasonWindow season, CancellationToken cancellationToken)
    {
        // Keep the room total and legend counts on the same snapshot, including rooms with missing card metadata.
        const string sql = """
            with ranked_matches as (
                select match_id from match_results
                where mode = 'ranked' and not voided and finished_at >= @start and finished_at < @end
            )
            select null::text, count(*)::int, 0 from ranked_matches
            union all
            select p.legend_card_no, count(*)::int, count(*) filter (where p.won)::int
            from ranked_matches m
            join match_result_players p on p.match_id = m.match_id
            where p.legend_card_no is not null
            group by p.legend_card_no;
            """;
        await using var command = dataSource.CreateCommand(sql);
        AddSeasonParameters(command, season);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var totalMatches = 0;
        var legends = new List<PlayerLegendDto>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var matches = reader.GetInt32(1);
            if (reader.IsDBNull(0))
                totalMatches = matches;
            else
            {
                var wins = reader.GetInt32(2);
                legends.Add(new(reader.GetString(0), matches, wins, (double)wins / matches));
            }
        }
        return new(season.Id, totalMatches, legends.OrderByDescending(legend => legend.Matches)
            .ThenBy(legend => legend.LegendCardNo, StringComparer.Ordinal).ToArray());
    }

    public async ValueTask<IReadOnlyList<LegendMatchDto>> ListLegendMatchesAsync(
        LadderSeasonWindow season, string[] cards, int limit, CancellationToken cancellationToken)
    {
        // Select rooms before joining both players. A mirror match uses only one slot in the page.
        const string sql = """
            with recent_matches as (
                select m.match_id, m.finished_at
                from match_results m
                where m.mode = 'ranked' and not m.voided and m.finished_at >= @start and m.finished_at < @end
                  and exists (select 1 from match_result_players p
                              where p.match_id = m.match_id and p.legend_card_no = any(@cards))
                order by m.finished_at desc, m.match_id collate "C"
                limit @limit
            )
            select m.match_id, m.finished_at, p.player_id, p.legend_card_no, p.won, (p.rating_change->>'delta')::int
            from recent_matches m
            join match_result_players p on p.match_id = m.match_id
            order by m.finished_at desc, m.match_id collate "C",
                     case p.seat when 'P1' then 0 when 'P2' then 1 else 2 end, p.seat collate "C", p.player_id collate "C";
            """;
        await using var command = dataSource.CreateCommand(sql);
        AddSeasonParameters(command, season);
        command.Parameters.AddWithValue("cards", cards);
        command.Parameters.AddWithValue("limit", limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var rows = new List<(string RoomId, DateTimeOffset FinishedAtUtc, LegendMatchPlayerDto Player)>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add((reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1),
                new(reader.GetString(2), NullableText(reader, 3), reader.GetBoolean(4),
                    reader.IsDBNull(5) ? null : reader.GetInt32(5))));
        }
        return rows.GroupBy(row => (row.RoomId, row.FinishedAtUtc))
            .Select(group => new LegendMatchDto(group.Key.RoomId, group.Key.FinishedAtUtc,
                group.Select(row => row.Player).ToArray()))
            .ToArray();
    }

    private static void AddSeasonParameters(NpgsqlCommand command, LadderSeasonWindow season)
    {
        command.Parameters.AddWithValue("start", season.StartUtc);
        command.Parameters.AddWithValue("end", season.EndUtc);
    }
}
