using Npgsql;
using static Page;

// Read all parts of a checkpoint in one PostgreSQL snapshot. Never print a payload.
sealed partial class RetryChecks
{
    private sealed record History(long Tick, long Sequence, long Accepted, long Rejected,
        string Match, string Commands, string Events, string States, string Views, string Prompts,
        string Results, string Versions, string Connection);

    private async Task<History> HistoryNow()
    {
        // Historical rows are immutable. Compare their row versions, plus the actual contents
        // of the current checkpoint and both seats' replaceable views. Reconnecting rotates
        // the seat credential, which is not part of the game history.
        await using var query = db.CreateCommand("""
            select current_tick, last_event_sequence,
                (select count(*) from command_log where match_id=@room and accepted),
                (select count(*) from command_log where match_id=@room and not accepted),
                md5((to_jsonb(m)-'updated_at')::text),
                (select string_agg(id||':'||xmin::text, ',' order by id) from command_log where match_id=@room and accepted),
                coalesce((select string_agg(id||':'||xmin::text, ',' order by id) from game_events where match_id=@room),''),
                (select string_agg(case when state_tick=m.current_tick and s.last_event_sequence=m.last_event_sequence
                    then md5((to_jsonb(s)-'created_at')::text) else id||':'||xmin::text end, ',' order by id)
                    from state_snapshots s where match_id=@room),
                coalesce((select string_agg(md5((to_jsonb(s)-'id'-'created_at')::text), ',' order by player_id)
                    from snapshots s where match_id=@room),''),
                coalesce((select string_agg(md5((to_jsonb(p)-'id'-'created_at')::text), ',' order by player_id)
                    from action_prompts p where match_id=@room),''),
                concat((select xmin::text from match_results where match_id=@room), ':',
                    (select string_agg(xmin::text, ',' order by player_id) from match_result_players where match_id=@room)),
                concat(
                    (select string_agg(id||':'||xmin::text, ',' order by id) from command_log where match_id=@room and not accepted), '/',
                    (select string_agg(xmin::text, ',' order by id) from state_snapshots where match_id=@room), '/',
                    (select string_agg(id||':'||xmin::text, ',' order by id) from snapshots where match_id=@room), '/',
                    (select string_agg(id||':'||xmin::text, ',' order by id) from action_prompts where match_id=@room)),
                concat(m.updated_at, '/', (select string_agg(xmin::text, ',' order by seat) from match_players where match_id=@room))
            from matches m where match_id=@room
            """);
        query.Parameters.AddWithValue("room", room);
        await using var reader = await query.ExecuteReaderAsync(ct);
        Check(await reader.ReadAsync(ct), "missing room");
        return new(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3),
            reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetString(7),
            reader.GetString(8), reader.GetString(9), reader.GetString(10), reader.GetString(11), reader.GetString(12));
    }

    private NpgsqlCommand CommandRow(Page page, string id)
    {
        var command = db.CreateCommand("""
            select accepted, started_tick, completed_tick, started_event_sequence, completed_event_sequence
            from command_log where match_id=@room and player_id=@player and client_intent_id=@id
            """);
        command.Parameters.AddWithValue("room", room);
        command.Parameters.AddWithValue("player", page.Name);
        command.Parameters.AddWithValue("id", id);
        return command;
    }

    private async Task VerifyRow(Page page, string id, bool accepted, History before, History after)
    {
        await using var query = CommandRow(page, id);
        await using var row = await query.ExecuteReaderAsync(ct);
        Check(await row.ReadAsync(ct) && row.GetBoolean(0) == accepted &&
            row.GetInt64(1) == before.Tick && row.GetInt64(2) == after.Tick &&
            row.GetInt64(3) == before.Sequence && row.GetInt64(4) == after.Sequence && !await row.ReadAsync(ct),
            $"wrong durable command or event range {id}");
    }
}
