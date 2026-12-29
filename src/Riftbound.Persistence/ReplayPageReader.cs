using System.Data;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Npgsql;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Persistence;

internal sealed class ReplayPageReader(string roomId, ReplayOwner owner, ReplayGameIndex game,
    int from, int limit, ReplayCache cache, ILogger logger)
{
    private const int PageBytes = 256 * 1024;
    private static readonly JsonSerializerOptions StoredJson = CreateStoredOptions();
    private readonly int count = Math.Min(limit, game.Frames.Count - from);
    private readonly List<ReplayPageEntry> entries = [];
    private int bytes;

    private static JsonSerializerOptions CreateStoredOptions()
    {
        // MatchState supplies defaults for a new room. An old archive missing
        // its actual board must not silently turn into an empty new room.
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type != typeof(MatchState) && info.Type != typeof(GameEvent)) return;
            foreach (var property in info.Properties)
                if (property.Name is "roomId" or "tick" or "seats" or "status" or "playerZones" or "cardObjects"
                    or "objectLocations" or "kind" or "payload")
                    property.IsRequired = true;
        });
        return new(JsonSerializerDefaults.Web) { TypeInfoResolver = resolver };
    }

    internal async Task<ReplayReadResult<ReplayPage>> ReadAsync(NpgsqlConnection connection, CancellationToken token)
    {
        var cached = new byte[]?[count];
        var missing = new List<int>(count);
        for (var i = 0; i < count; i++)
        {
            cached[i] = cache.Frame(owner, game.GameNumber, from + i);
            if (cached[i] is null) missing.Add(from + i);
        }

        // One bounded query for the missing positions, not the intervening
        // history (which can contain arbitrarily long discarded branches).
        await using var command = missing.Count == 0 ? null : Steps(connection, missing.ToArray());
        await using var reader = command is null ? null : await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, token);
        for (var i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            var index = from + i;
            if (cached[i] is { } hit)
            {
                if (!Add(index, hit)) break;
                continue;
            }

            if (reader is null || !await reader.ReadAsync(token) || reader.GetInt32(0) != index || reader.IsDBNull(1))
                return Missing(index);
            var tick = reader.GetInt64(1);
            var sequence = reader.GetInt64(2);
            if (!reader.GetBoolean(3)) return Missing(index);
            var clock = reader.IsDBNull(4) ? null : reader.GetString(4);
            var events = await reader.GetFieldValueAsync<byte[]>(5, token);
            var state = await reader.GetFieldValueAsync<byte[]>(6, token);
            var result = Project(index, tick, sequence, state, events, clock);
            if (result.Value is null)
                return new(null, result.ErrorCode, result.Message, GameNumber: game.GameNumber, FrameIndex: index);
            if (!Add(index, result.Value)) break;
        }
        return new(Finish());
    }

    private ReplayReadResult<ReplayPage> Missing(int index) =>
        ReplayRead.Failure<ReplayPage>(roomId, logger, new InvalidDataException(), game.GameNumber, index);

    // Keep the decoded state and events scoped to this one synchronous call.
    // Only this seat’s masked JSON can outlive the request.
    internal ReplayReadResult<byte[]> Project(int index, long tick, long sequence, byte[] stateJson,
        byte[] eventsJson, string? clockJson)
    {
        try
        {
            var state = JsonSerializer.Deserialize<MatchState>(stateJson, StoredJson) ?? throw new JsonException();
            if (state.Seats.GetValueOrDefault(owner.PlayerId) != owner.Seat)
                throw new InvalidDataException("Stored replay seat mismatch.");
            var events = JsonSerializer.Deserialize<GameEvent[]>(eventsJson, StoredJson) ?? throw new JsonException();
            if (events.Any(e => e is null || string.IsNullOrEmpty(e.Kind) || e.Payload is null))
                throw new JsonException();
            var clock = clockJson is null ? null
                : sequence == 0 ? PostgresDevelopmentMatchStore.ReadResumeClock(state, clockJson)
                : JsonSerializer.Deserialize<MatchClockDto>(clockJson, StoredJson);
            var result = ReplayRead.Frame(roomId, logger, game, index, new(tick, sequence, state), events, owner.PlayerId, clock);
            if (result.Value is null)
                return new(null, result.ErrorCode, result.Message, GameNumber: game.GameNumber, FrameIndex: index);
            var json = JsonSerializer.SerializeToUtf8Bytes(result.Value, JsonSerializerOptions.Web);
            cache.StoreFrame(owner, game.GameNumber, index, json);
            return new(json);
        }
        catch (Exception error) when (error is JsonException or InvalidDataException)
        {
            return ReplayRead.Failure<byte[]>(roomId, logger, error, game.GameNumber, index);
        }
    }

    private bool Add(int index, byte[] json)
    {
        if (entries.Count > 0 && bytes + json.Length > PageBytes) return false;
        entries.Add(new(index, JsonSerializer.Deserialize<JsonElement>(json)));
        bytes += json.Length;
        return bytes < PageBytes;
    }

    private ReplayPage Finish()
    {
        var next = from + entries.Count;
        return new(roomId, owner.ReplayId, game.GameNumber, from,
            entries, next < game.Frames.Count ? next : null);
    }

    private NpgsqlCommand Steps(NpgsqlConnection connection, int[] indices)
    {
        const string sql = """
            select w.idx, s.state_tick, s.last_event_sequence,
                   (w.end_seq = 0 or c.id is not null) and coalesce(batch.valid, true),
                   case when w.end_seq = 0 then (
                       select r.clocks->>(w.tick::text) from development_resume_links r where r.resumed_room_id = @room
                   ) else c.payload->>'clock' end,
                   convert_to(coalesce(batch.events, '[]'::jsonb)::text, 'UTF8'),
                   convert_to(s.payload::text, 'UTF8')
            from unnest(@indices, @ticks, @starts, @ends) as w(idx, tick, start_seq, end_seq)
            left join state_snapshots s on s.match_id = @room and s.state_tick = w.tick
                and s.last_event_sequence = w.end_seq
            left join command_log c on c.match_id = @room and c.accepted and c.completed_tick = w.tick
                and c.started_event_sequence = w.start_seq and c.completed_event_sequence = w.end_seq
                and w.end_seq > 0
            cross join lateral (
                select jsonb_agg(e.payload order by e.event_sequence) as events,
                       bool_and(e.event_tick = w.tick and e.event_order = e.event_sequence - w.start_seq - 1
                           and e.event_type = e.payload->>'kind') as valid
                from game_events e where e.match_id = @room
                    and e.event_sequence > w.start_seq and e.event_sequence <= w.end_seq
            ) batch
            order by w.idx;
            """;
        var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("room", roomId);
        command.Parameters.AddWithValue("indices", indices);
        command.Parameters.AddWithValue("ticks", indices.Select(i => game.Frames[i].CompletedTick).ToArray());
        command.Parameters.AddWithValue("starts", indices.Select(i => game.Frames[i].StartedEventSequence).ToArray());
        command.Parameters.AddWithValue("ends", indices.Select(i => game.Frames[i].CompletedEventSequence).ToArray());
        return command;
    }
}
