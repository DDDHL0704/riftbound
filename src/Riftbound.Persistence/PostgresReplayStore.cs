using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Persistence;

// A reassigned handle alone cannot identify the owner of a stored hand.
internal sealed record ReplayOwner(string ReplayId, string Account, string PlayerId, string Seat);
internal sealed record ReplayRoom(string RoomId, ReplayOwner Owner, string Mode, int? BestOf, long Tick,
    long LastSequence, IReadOnlyList<ReplayPlayer> Players);

internal static class PostgresReplayStore
{
    internal static async Task<ReplayReadResult<ReplayRoom>> RoomAsync(NpgsqlConnection connection,
        string roomId, string account, CancellationToken token)
    {
        const string sql = """
            select m.status, m.current_tick, m.last_event_sequence, m.created_at, r.updated_at,
                   r.voided, r.mode, r.best_of, p.seat, coalesce(p.replay_player_id, p.player_id), p.player_id
            from matches m
            left join match_results r on r.match_id = m.match_id
            left join match_players p on p.match_id = m.match_id
            where m.match_id = @room and not exists (
                select 1 from development_removed_rooms where room_id = m.match_id)
            order by p.seat;
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("room", roomId);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return new(null, ErrorCodes.MatchNotFound, "找不到房间");
        var status = reader.GetString(0);
        var tick = reader.GetInt64(1);
        var last = reader.GetInt64(2);
        var created = reader.GetDateTime(3);
        DateTime? resultUpdated = reader.IsDBNull(4) ? null : reader.GetDateTime(4);
        var voided = !reader.IsDBNull(5) && reader.GetBoolean(5);
        var mode = reader.IsDBNull(6) ? MatchModes.Friend : reader.GetString(6);
        int? bestOf = reader.IsDBNull(7) ? null : reader.GetInt32(7);
        var players = new List<ReplayPlayer>(2);
        ReplayPlayer? self = null;
        do
        {
            if (reader.IsDBNull(8)) continue;
            // Only match_players.player_id owns the seat today. The original
            // replay_player_id is used for projection, never to grant access.
            var currentAccount = reader.GetString(10);
            var player = new ReplayPlayer(reader.GetString(8), reader.GetString(9), currentAccount);
            players.Add(player);
            if (currentAccount == account) self = player;
        } while (await reader.ReadAsync(token));

        if (self is null) return new(null, "REPLAY_VIEW_FORBIDDEN", "只能回放自己参加的对局");
        if (status != MatchStatuses.Finished) return new(null, "REPLAY_NOT_FINISHED", "整场尚未结束");
        if (voided) return new(null, ErrorCodes.MatchVoided, "对局已作废");
        if (resultUpdated is null || players.Count != 2 || last == 0)
            return new(null, "REPLAY_UNAVAILABLE", "没有可播放的记录");

        // Stable across LRU eviction. This is a version, never a credential.
        var version = FormattableString.Invariant($"{roomId}:{created.Ticks}:{resultUpdated.Value.Ticks}:{tick}:{last}");
        var replayId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(version)));
        var owner = new ReplayOwner(replayId, account, self.PlayerId, self.Seat);
        return new(new(roomId, owner, mode, bestOf, tick, last, players));
    }

    internal static async Task<ReplayIndexData> IndexAsync(NpgsqlConnection connection, ReplayRoom room, CancellationToken token)
    {
        // At the same sequence the preceding event comes before the next
        // command. No raw commands, player snapshots or event bodies cross the wire.
        const string sql = """
            select m.development_resume_state->>'tick', m.development_resume_state->>'status',
                   m.development_resume_state #>> '{seriesState,games}',
                   s.payload #>> '{sessionOptions,deckFormat}', s.payload #>> '{seriesState,bestOf}'
            from matches m left join state_snapshots s on s.match_id = m.match_id
                and s.state_tick = @tick and s.last_event_sequence = @last
            where m.match_id = @room;

            select started_event_sequence as seq, true as is_command, command_type,
                   completed_tick, completed_event_sequence, null::text, null::text, null::text, null::text
            from command_log
            where match_id = @room and accepted and completed_event_sequence <> started_event_sequence
            union all
            select event_sequence, false, event_type, null, null,
                   case when event_type in ('MATCH_REWOUND','SERIES_GAME_COMPLETED') then payload #>> '{payload,gameNumber}' end,
                   case when event_type = 'MATCH_REWOUND' then payload #>> '{payload,targetStep}' end,
                   case when event_type = 'GAME_LOSS_AWARDED' then payload #>> '{payload,skipped}' end,
                   case when event_type in ('MATCH_WON','SERIES_GAME_COMPLETED') then payload #>> '{payload,winnerPlayerId}' end
            from game_events where match_id = @room
            order by seq, is_command;
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("room", room.RoomId);
        command.Parameters.AddWithValue("tick", room.Tick);
        command.Parameters.AddWithValue("last", room.LastSequence);
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, token);
        if (!await reader.ReadAsync(token)) throw new InvalidDataException("Missing replay metadata.");
        string? Text(int column) => reader.IsDBNull(column) ? null : reader.GetString(column);
        ReplayBaseline? baseline = null;
        if (Text(0) is { } initialTick)
        {
            if (!long.TryParse(initialTick, out var tick)) throw new JsonException();
            baseline = new(tick, Text(1) == MatchStatuses.InProgress,
                Text(2) is { } games ? JsonSerializer.Deserialize<MatchSeriesGameState[]>(games, JsonSerializerOptions.Web)
                    ?? throw new JsonException() : []);
        }
        var deckFormat = Text(3);
        var format = room.Mode == MatchModes.Sealed || deckFormat == ((int)OfficialDeckFormat.Sealed).ToString()
            ? MatchFormats.Sealed : MatchFormats.Constructed;
        var bestOf = room.BestOf ?? (Text(4) == "3" ? 3 : 1);

        var index = new MatchReplayIndex(room.LastSequence, baseline);
        if (!await reader.NextResultAsync(token)) throw new InvalidDataException("Missing replay headers.");
        while (await reader.ReadAsync(token))
        {
            var sequence = reader.GetInt64(0);
            var isCommand = reader.GetBoolean(1);
            var kind = reader.GetString(2);
            if (isCommand)
                index.Begin(new(kind, true, reader.GetInt64(3), sequence, reader.GetInt64(4)));
            else
                index.Append(new(sequence, kind, int.TryParse(Text(5), out var game) ? game : null,
                    long.TryParse(Text(6), out var target) ? target : null,
                    bool.TryParse(Text(7), out var skipped) ? skipped : null, Text(8)));
        }
        return new(format, bestOf, index.Complete());
    }
}
