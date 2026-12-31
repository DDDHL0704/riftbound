using System.Globalization;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public sealed class PostgresMatchRecoveryStore(NpgsqlDataSource dataSource) : IMatchRecoveryStore
{
    public bool SupportsFinishedSessionEviction => true;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async ValueTask<bool> ConfirmRemovalAsync(string roomId, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        // Read in a separate statement so its snapshot includes the commit we waited for.
        await PostgresDevelopmentMatchStore.LockRoomRemovalAsync(connection, transaction, roomId, cancellationToken)
            .ConfigureAwait(false);
        return await IsRemovedAsync(connection, roomId, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> IsRemovedAsync(string roomId, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await IsRemovedAsync(connection, roomId, cancellationToken).ConfigureAwait(false);
    }

    private static async ValueTask<bool> IsRemovedAsync(NpgsqlConnection connection, string roomId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "select exists(select 1 from development_removed_rooms where room_id = @room_id)", connection);
        command.Parameters.AddWithValue("room_id", roomId);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? false);
    }

    public async ValueTask<IReadOnlyList<string>> ListRemovedRoomsAsync(string[] roomIds, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "select room_id from development_removed_rooms where room_id = any(@ids)");
        command.Parameters.AddWithValue("ids", roomIds);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var removed = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            removed.Add(reader.GetString(0));
        return removed;
    }

    public async ValueTask<IReadOnlyList<string>> ListUnenteredMatchmakingRoomsAsync(
        string playerId, CancellationToken cancellationToken)
    {
        const string sql = """
            select m.match_id
            from match_players p
            join matches m on m.match_id = p.match_id
            join lateral (
                select payload from state_snapshots
                where match_id = m.match_id and last_event_sequence = m.last_event_sequence
                order by state_tick desc, id desc
                limit 1
            ) s on true
            where p.player_id = @player_id and p.connection_state <> 'ENTERED'
              and m.status in ('SEATING', 'IN_PROGRESS')
              and m.ruleset_version = @ruleset_version
              and s.payload->'sessionOptions'->>'mode' in ('quick', 'ranked')
            order by m.created_at desc, m.match_id;
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("player_id", playerId);
        command.Parameters.AddWithValue("ruleset_version", RuleInputIdentity.Current.IdentitySha256);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var rooms = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            rooms.Add(reader.GetString(0));
        return rooms;
    }

    public ValueTask<MatchRecoveryFrame?> LoadAsync(string roomId, CancellationToken cancellationToken) =>
        LoadCoreAsync(roomId, cancellationToken, playerRecovery: false);

    public ValueTask<MatchRecoveryFrame?> LoadForPlayerAsync(string roomId, CancellationToken cancellationToken) =>
        LoadCoreAsync(roomId, cancellationToken, playerRecovery: true);

    private async ValueTask<MatchRecoveryFrame?> LoadCoreAsync(string roomId, CancellationToken cancellationToken,
        bool playerRecovery)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var metadata = await LoadMetadataAsync(connection, roomId, cancellationToken).ConfigureAwait(false);
        if (metadata is null)
        {
            return null;
        }

        if (playerRecovery && RuleInputIdentityError(metadata) is { } identityError)
        {
            var seats = await LoadRecoverySeatsAsync(connection, roomId, cancellationToken).ConfigureAwait(false);
            return new MatchRecoveryFrame(roomId, metadata.CurrentTick, metadata.LastEventSequence,
                [], [], new Dictionary<string, RecoveredPlayerView>(StringComparer.Ordinal), [identityError])
            {
                OpeningSeed = long.TryParse(metadata.Seed, NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out var seed) ? seed : 0,
                RecoverySeats = seats
            };
        }

        var commands = await LoadCommandsAsync(connection, roomId, cancellationToken).ConfigureAwait(false);
        var events = await LoadEventsAsync(connection, roomId, cancellationToken).ConfigureAwait(false);
        var prompts = await LoadLatestPromptsAsync(connection, roomId, cancellationToken).ConfigureAwait(false);
        var playerViews = await LoadPlayerViewsAsync(connection, roomId, prompts, cancellationToken).ConfigureAwait(false);
        var inputErrors = new List<string>();
        long? openingSeed = long.TryParse(metadata.Seed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedSeed)
            && metadata.Seed == parsedSeed.ToString(CultureInfo.InvariantCulture)
            ? parsedSeed : null;
        if (openingSeed is null)
            inputErrors.Add("stored match opening seed is missing or invalid");
        if (RuleInputIdentityError(metadata) is { } ruleInputError)
            inputErrors.Add(ruleInputError);
        await ValidateStoredRuleInputsAsync(connection, roomId, inputErrors, cancellationToken).ConfigureAwait(false);
        MatchState? authoritativeState = null;
        try
        {
            authoritativeState = await LoadAuthoritativeStateAsync(
                connection, roomId, metadata.LastEventSequence, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            inputErrors.Add("authoritative state has an invalid or missing recorded rule input identity/payload");
        }
        // Every production seat is now an original atomic journal input.
        // Metadata alone cannot manufacture a seat or migrate a development room.
        if (authoritativeState is null)
            inputErrors.Add("stored match requires authoritative state with recorded rule input identity");
        if (authoritativeState is not null && openingSeed is not null && authoritativeState.Seed != openingSeed
            && !commands.Any(command => command.CommandType == "DEV_SEED_SCENARIO"
                || command.CommandType.StartsWith("DEV_SEED_SCENARIO:", StringComparison.Ordinal)))
            inputErrors.Add("authoritative state seed differs from recorded opening seed");
        var roomRules = authoritativeState is null ? default
            : await LoadRoomRulesAsync(connection, roomId, inputErrors, cancellationToken).ConfigureAwait(false);
        MatchState? replayInitialState = null;
        if (authoritativeState is not null && openingSeed is not null)
        {
            // A resumed room starts replay from its copied baseline instead of rebuilding
            // the old room's opening state from events that belong to another match.
            var initialState = metadata.DevelopmentResumeState;
            if (initialState is null && commands.Count > 0)
                initialState = await LoadReplayInitialStateAsync(connection, roomId, openingSeed.Value, cancellationToken,
                    commands[0].Accepted && commands[0].CommandType == MatchSession.RoomSeatCommandType).ConfigureAwait(false);
            if (initialState is not null)
                replayInitialState = initialState with
                {
                    RuleInputs = metadata.RuleInputs,
                    SessionOptions = roomRules.Options,
                    RecycleShuffleVersion = roomRules.RecycleShuffleVersion
                };
        }
        var spectatorEvents = authoritativeState is not null && inputErrors.Count == 0
            ? await LoadSpectatorEventsAsync(connection, roomId, metadata.LastEventSequence, events,
                inputErrors, cancellationToken).ConfigureAwait(false)
            : [];
        var enteredSeats = await LoadEnteredMatchmakingSeatsAsync(connection, roomId, cancellationToken).ConfigureAwait(false);
        var saved = new MatchRecoveryFrame(
            metadata.RoomId,
            metadata.CurrentTick,
            metadata.LastEventSequence,
            commands,
            events,
            playerViews,
            inputErrors,
            authoritativeState,
            replayInitialState)
        {
            OpeningSeed = openingSeed ?? 0,
            IsDevelopmentResume = metadata.DevelopmentResumeState is not null,
            MatchmakingSeatsEntered = enteredSeats,
            CurrentPlayerHandles = authoritativeState?.Status == MatchStatuses.Finished
                ? await LoadCurrentPlayerHandlesAsync(connection, roomId, cancellationToken).ConfigureAwait(false) : null
        };
        return MatchRecoveryValidator.ValidateStored(saved, spectatorEvents)
            .WithRebuiltPromptDisplays(prompts.Where(pair => pair.Value.RebuildDisplay).Select(pair => pair.Key).ToArray());
    }

    private static string? RuleInputIdentityError(MatchRecoveryMetadata metadata) =>
        !RuleInputIdentity.IsCurrent(metadata.RuleInputs)
        || metadata.RulesetVersion != metadata.RuleInputs?.IdentitySha256
        || metadata.FaqVersion != metadata.RuleInputs?.AuthoritySha256
            ? "stored match rule input identity/version is missing or differs from running inputs"
            : null;

    private static async Task<IReadOnlyDictionary<string, string>> LoadRecoverySeatsAsync(
        NpgsqlConnection connection, string roomId, CancellationToken cancellationToken)
    {
        const string sql = """
            select coalesce(replay_player_id, player_id), seat
            from match_players where match_id=@match_id
            order by case seat when 'P1' then 0 when 'P2' then 1 else 10 end, joined_at, player_id;
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("match_id", roomId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var seats = new Dictionary<string, string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            seats[reader.GetString(0)] = reader.GetString(1);
        return seats;
    }

    private static async Task<IReadOnlyList<string>> LoadEnteredMatchmakingSeatsAsync(
        NpgsqlConnection connection, string roomId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            select player_id from match_players where match_id=@room and connection_state='ENTERED'
            """, connection);
        command.Parameters.AddWithValue("room", roomId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var players = new HashSet<string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            players.Add(reader.GetString(0));
        return players.Order(StringComparer.Ordinal).ToArray();
    }

    private static async Task<IReadOnlyDictionary<string, string>> LoadCurrentPlayerHandlesAsync(
        NpgsqlConnection connection, string roomId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            select replay_player_id, player_id from match_players
            where match_id=@room and replay_player_id <> player_id
            """, connection);
        command.Parameters.AddWithValue("room", roomId);
        var handles = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            handles.Add(reader.GetString(0), reader.GetString(1));
        return handles;
    }

    private static async Task<MatchRecoveryMetadata?> LoadMetadataAsync(
        NpgsqlConnection connection,
        string roomId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            select m.match_id, m.current_tick, m.last_event_sequence, m.rule_inputs::text,
                   m.ruleset_version, m.faq_version, m.seed, m.development_resume_state::text, removed.room_id
            from (values (@match_id)) requested(room_id)
            left join matches m on m.match_id = requested.room_id
            left join development_removed_rooms removed
                   on removed.room_id = requested.room_id or removed.room_id = @canonical_room_id
            where m.match_id is not null or removed.room_id is not null;
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("match_id", roomId);
        command.Parameters.AddWithValue("canonical_room_id", RoomIdentifiers.Canonicalize(roomId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        // A closed room can still have match metadata and accepted history.
        if (!reader.IsDBNull(8))
            throw new MatchSessionException(ErrorCodes.MatchNotFound, "找不到房间。");

        return new MatchRecoveryMetadata(
            reader.GetString(0),
            reader.GetInt64(1),
            reader.GetInt64(2),
            reader.IsDBNull(3) ? null : ReadRuleInputs(reader.GetString(3)),
            reader.GetString(4), reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : Deserialize<MatchState>(reader.GetString(7)));
    }

    private static async Task<IReadOnlyList<RecoveredCommand>> LoadCommandsAsync(
        NpgsqlConnection connection,
        string roomId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            select coalesce(replay_player_id, player_id), client_intent_id, command_type,
                   started_tick, completed_tick,
                   started_event_sequence, completed_event_sequence,
                   accepted, error_message, payload::text, rule_inputs::text, payload->>'clock' as clock,
                   payload->>'rankedPlayerElapsedTicks' as ranked_elapsed_ticks
            from command_log
            where match_id = @match_id
            order by started_event_sequence, completed_event_sequence, id;
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("match_id", roomId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        var commands = new List<RecoveredCommand>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var payload = reader.GetString(9);
            var errorCode = ReadCommandErrorCode(payload);
            commands.Add(new RecoveredCommand(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                ReadRawCommand(payload),
                reader.GetInt64(3),
                reader.GetInt64(4),
                reader.GetInt64(5),
                reader.GetInt64(6),
                reader.GetBoolean(7),
                reader.IsDBNull(8) ? null : reader.GetString(8))
            {
                ErrorCode = errorCode,
                TypedCommand = ReadTypedCommand(reader.GetString(9)),
                RuleInputs = reader.IsDBNull(10) ? null : ReadRuleInputs(reader.GetString(10)),
                Clock = reader.IsDBNull(11) ? null : Deserialize<MatchClockDto>(reader.GetString(11)),
                RankedPlayerElapsedTicks = reader.IsDBNull(12) ? null : Deserialize<Dictionary<string, long>>(reader.GetString(12))
            });
        }

        return commands;
    }

    private static async Task<IReadOnlyList<RecoveredEvent>> LoadEventsAsync(
        NpgsqlConnection connection,
        string roomId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            select event_sequence, event_tick, event_order, payload::text
            from game_events
            where match_id = @match_id
            order by event_sequence;
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("match_id", roomId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        var events = new List<RecoveredEvent>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            events.Add(new RecoveredEvent(
                reader.GetInt64(0),
                reader.GetInt64(1),
                reader.GetInt32(2),
                Deserialize<GameEvent>(reader.GetString(3))));
        }

        return events;
    }

    private static async Task<IReadOnlyDictionary<string, RecoveredPlayerView>> LoadPlayerViewsAsync(
        NpgsqlConnection connection,
        string roomId,
        IReadOnlyDictionary<string, RecoveredPrompt> prompts,
        CancellationToken cancellationToken)
    {
        const string sql = """
            -- Pick each seat's last row first: sorting every step together with its payload spilled to disk.
            select coalesce(replay_player_id, player_id), snapshot_tick, last_event_sequence, payload::text
            from snapshots
            where id in (
                select distinct on (coalesce(replay_player_id, player_id)) id
                from snapshots
                where match_id = @match_id
                order by coalesce(replay_player_id, player_id), last_event_sequence desc, snapshot_tick desc, id desc
            )
            order by 1;
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("match_id", roomId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        var views = new Dictionary<string, RecoveredPlayerView>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var playerId = reader.GetString(0);
            prompts.TryGetValue(playerId, out var prompt);
            views[playerId] = new RecoveredPlayerView(
                playerId,
                reader.GetInt64(1),
                reader.GetInt64(2),
                Deserialize<SnapshotDto>(reader.GetString(3)),
                prompt?.Tick,
                prompt?.LastEventSequence,
                prompt?.Prompt);
        }

        return views;
    }

    private static async Task<IReadOnlyList<GameEvent>> LoadSpectatorEventsAsync(
        NpgsqlConnection connection, string roomId, long lastEventSequence, IReadOnlyList<RecoveredEvent> events,
        List<string> errors, CancellationToken cancellationToken)
    {
        if (events.Count == 0) return [];

        // Evaluate each event at its own command checkpoint. A later reveal
        // must not expose the same object in an earlier private event.
        const string sql = """
            select c.started_event_sequence, c.completed_event_sequence, s.payload::text
            from command_log c
            left join state_snapshots s on s.match_id = c.match_id
                and s.state_tick = c.completed_tick and s.last_event_sequence = c.completed_event_sequence
            where c.match_id = @match_id and c.accepted
                and c.completed_event_sequence > c.started_event_sequence
                and c.completed_event_sequence <= @last_event_sequence
            order by c.completed_event_sequence;
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("match_id", roomId);
        command.Parameters.AddWithValue("last_event_sequence", lastEventSequence);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var projected = new List<GameEvent>(events.Count);
        var cursor = 0;
        var covered = 0;
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var first = reader.GetInt64(0);
            var last = reader.GetInt64(1);
            var batch = new List<GameEvent>();
            while (cursor < events.Count && events[cursor].Sequence <= last)
            {
                if (events[cursor].Sequence > first) batch.Add(events[cursor].Event);
                cursor++;
            }
            try
            {
                var state = reader.IsDBNull(2) ? null : Deserialize<MatchState>(reader.GetString(2));
                if (state is null)
                {
                    errors.Add($"missing spectator event checkpoint at sequence {last}");
                    return [];
                }
                projected.AddRange(GameEventObjectRefProjector.ProjectEvents(batch, state));
                covered += batch.Count;
            }
            catch (JsonException)
            {
                errors.Add($"invalid spectator event checkpoint at sequence {last}");
                return [];
            }
        }
        // Check coverage before projection. Private explanations have no spectator event.
        if (covered == events.Count) return projected;
        errors.Add("spectator event history is missing command checkpoints");
        return [];
    }

    private static async Task<MatchState?> LoadAuthoritativeStateAsync(
        NpgsqlConnection connection,
        string roomId,
        long lastEventSequence,
        CancellationToken cancellationToken)
    {
        const string sql = """
            select payload::text
            from state_snapshots
            where match_id = @match_id
              and last_event_sequence = @last_event_sequence
            order by last_event_sequence desc, state_tick desc, id desc
            limit 1;
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("match_id", roomId);
        command.Parameters.AddWithValue("last_event_sequence", lastEventSequence);
        var payload = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return payload is string json ? Deserialize<MatchState>(json) : null;
    }

    private static async Task<MatchState> LoadReplayInitialStateAsync(
        NpgsqlConnection connection,
        string roomId,
        long openingSeed,
        CancellationToken cancellationToken,
        bool recordedRoomSeats = false)
    {
        if (recordedRoomSeats)
            return MatchState.Create(roomId) with { Seed = openingSeed };

        const string sql = """
            select coalesce(replay_player_id, player_id), seat
            from match_players
            where match_id = @match_id
            order by
                case seat
                    when 'P1' then 0
                    when 'P2' then 1
                    else 10
                end,
                joined_at,
                player_id;
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("match_id", roomId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        var seats = new Dictionary<string, string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            seats[reader.GetString(0)] = reader.GetString(1);
        }

        return MatchReplayInitialStateBuilder.FromSeats(roomId, seats) with { Seed = openingSeed };
    }

    private static async Task<(MatchSessionOptions? Options, MainDeckRecycleShuffleVersion RecycleShuffleVersion)> LoadRoomRulesAsync(
        NpgsqlConnection connection,
        string roomId,
        List<string> errors,
        CancellationToken cancellationToken)
    {
        // Recover the original room rules independently of the latest checkpoint.
        // Rejected commands may overwrite a checkpoint at the same tick, but cannot
        // change the configuration; all retained checkpoints must agree.
        const string sql = """
            select coalesce(payload->'sessionOptions', 'null'::jsonb)::text,
                   coalesce(payload->'recycleShuffleVersion', '0'::jsonb)::text
            from state_snapshots
            where match_id = @match_id
            group by 1, 2
            order by min(id);
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("match_id", roomId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        MatchSessionOptions? original = null;
        var originalShuffle = MainDeckRecycleShuffleVersion.LegacyHashSort;
        var found = false;
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                var recorded = JsonSerializer.Deserialize<MatchSessionOptions>(reader.GetString(0), JsonOptions);
                if (recorded is not null && !Enum.IsDefined(recorded.DeckFormat))
                    errors.Add("stored room deck format is invalid");
                if (found && (recorded ?? MatchSessionOptions.Default) != (original ?? MatchSessionOptions.Default))
                    errors.Add("stored room configuration changed during the recorded game");
                if (!found)
                    original = recorded;
            }
            catch (JsonException)
            {
                errors.Add("stored room configuration payload is invalid");
            }
            if (!int.TryParse(reader.GetString(1), NumberStyles.None, CultureInfo.InvariantCulture, out var version)
                || !Enum.IsDefined((MainDeckRecycleShuffleVersion)version))
                errors.Add("stored main-deck recycle shuffle version is invalid");
            else if (!found)
                originalShuffle = (MainDeckRecycleShuffleVersion)version;
            else if ((MainDeckRecycleShuffleVersion)version != originalShuffle)
                errors.Add("stored main-deck recycle shuffle version changed during the recorded game");
            found = true;
        }
        if (!found)
            errors.Add("stored room configuration checkpoint is missing");
        return (original, originalShuffle);
    }

    private static async Task<IReadOnlyDictionary<string, RecoveredPrompt>> LoadLatestPromptsAsync(
        NpgsqlConnection connection,
        string roomId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            -- Pick each seat's last row first: sorting every step together with its payload spilled to disk.
            select coalesce(replay_player_id, player_id), prompt_tick, last_event_sequence, payload::text,
                   coalesce(payload->>'rebuildDisplay' = 'true', false)
            from action_prompts
            where id in (
                select distinct on (coalesce(replay_player_id, player_id)) id
                from action_prompts
                where match_id = @match_id
                order by coalesce(replay_player_id, player_id), last_event_sequence desc, prompt_tick desc, id desc
            )
            order by 1;
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("match_id", roomId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        var prompts = new Dictionary<string, RecoveredPrompt>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            prompts[reader.GetString(0)] = new RecoveredPrompt(
                reader.GetInt64(1),
                reader.GetInt64(2),
                Deserialize<ActionPromptDto>(reader.GetString(3)), reader.GetBoolean(4));
        }

        return prompts;
    }

    private static string? ReadCommandErrorCode(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("errorCode", out var code)
            || code.ValueKind is not (JsonValueKind.Null or JsonValueKind.String))
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent,
                "recorded command error code is missing or has an invalid JSON type");
        return code.ValueKind == JsonValueKind.Null ? null : code.GetString();
    }

    private static TypedCommandInput? ReadTypedCommand(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        if (!document.RootElement.TryGetProperty("typedCommand", out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        return value.Deserialize<TypedCommandInput>(JsonOptions)
            ?? throw new JsonException("Unable to deserialize typed command input.");
    }

    private static JsonElement? ReadRawCommand(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        if (!document.RootElement.TryGetProperty("rawCommand", out var rawCommand)
            || rawCommand.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        return rawCommand.Clone();
    }

    private static T Deserialize<T>(string json)
    {
        return JsonSerializer.Deserialize<T>(json, JsonOptions)
            ?? throw new JsonException($"Unable to deserialize {typeof(T).Name} recovery payload.");
    }

    private sealed record MatchRecoveryMetadata(
        string RoomId,
        long CurrentTick,
        long LastEventSequence,
        RuleInputIdentity? RuleInputs,
        string RulesetVersion,
        string FaqVersion,
        string? Seed,
        MatchState? DevelopmentResumeState);

    private static RuleInputIdentity? ReadRuleInputs(string json)
    {
        try { return Deserialize<RuleInputIdentity>(json); }
        catch (JsonException) { return null; }
    }

    private static async Task ValidateStoredRuleInputsAsync(NpgsqlConnection connection, string roomId,
        List<string> errors, CancellationToken cancellationToken)
    {
        // Fixed internal table names; every persisted row, including rejected
        // commands and older snapshots, must belong to the same actual inputs.
        foreach (var table in new[] { "matches", "command_log", "game_events", "state_snapshots", "snapshots", "action_prompts" })
        {
            var payloadCheck = table switch
            {
                "command_log" => " or payload->'ruleInputs' is distinct from @rule_inputs or payload->>'rulesetVersion' is distinct from @ruleset_version or payload->>'faqVersion' is distinct from @faq_version",
                "state_snapshots" => " or payload->'ruleInputs' is distinct from @rule_inputs",
                _ => ""
            };
            var sql = $"select count(*) from {table} where match_id = @match_id and (rule_inputs is distinct from @rule_inputs or ruleset_version <> @ruleset_version or faq_version <> @faq_version{payloadCheck})";
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("match_id", roomId);
            command.Parameters.AddWithValue("rule_inputs", NpgsqlDbType.Jsonb,
                JsonSerializer.Serialize(RuleInputIdentity.Current, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            command.Parameters.AddWithValue("ruleset_version", RuleInputIdentity.Current.IdentitySha256);
            command.Parameters.AddWithValue("faq_version", RuleInputIdentity.Current.AuthoritySha256);
            if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is long count && count > 0)
                errors.Add($"{table} has {count} row(s) with missing or mismatched rule input identity/version");
        }
    }

    private sealed record RecoveredPrompt(
        long Tick,
        long LastEventSequence,
        ActionPromptDto Prompt,
        bool RebuildDisplay);
}
