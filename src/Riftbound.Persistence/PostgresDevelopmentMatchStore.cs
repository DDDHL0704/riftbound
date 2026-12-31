using System.Globalization;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public interface IDevelopmentMatchStore
{
    ValueTask<IReadOnlyList<DevelopmentMatchCandidate>> ListUnfinishedForPlayerAsync(string playerId,
        CancellationToken cancellationToken);
    ValueTask<DevelopmentMatchCandidate?> FindUnfinishedAsync(string roomId, CancellationToken cancellationToken);
    ValueTask<string?> FindResumedRoomAsync(string sourceRoomId, CancellationToken cancellationToken) =>
        ValueTask.FromResult<string?>(null);
    ValueTask<DevelopmentMatchCandidate?> FindRoomAsync(string roomId, CancellationToken cancellationToken);
    ValueTask<IReadOnlyList<AdminMatchState>> ListActiveRoomsAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<AdminMatchState>>([]);
    ValueTask<IReadOnlyList<string>> ListMatchmakingClockRoomIdsAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<string>>([]);

    ValueTask<DevelopmentMatchCandidate?> FindRemovalCandidateAsync(string roomId, CancellationToken cancellationToken);
    ValueTask<IReadOnlyList<DevelopmentMatchCandidate>> ListCleanupCandidatesAsync(DateTimeOffset emptyBefore,
        DateTimeOffset staleBefore, CancellationToken cancellationToken);
    ValueTask<bool> DeleteUnfinishedAsync(string roomId, DateTimeOffset? expectedUpdatedAt, CancellationToken cancellationToken);
    ValueTask<bool> VoidUnfinishedRankedAsync(string roomId, string reasonCode, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
    ValueTask<bool> CloseUnstartedMatchmakingAsync(string roomId, string reasonCode, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
    ValueTask CreateResumeBaselineAsync(MatchState state, CancellationToken cancellationToken);
    async ValueTask<MatchClockDto?> CreateResumeBaselineAsync(string sourceRoomId, MatchState state,
        CancellationToken cancellationToken)
    {
        await CreateResumeBaselineAsync(state, cancellationToken).ConfigureAwait(false);
        return null;
    }
}

public sealed class PostgresDevelopmentMatchStore(NpgsqlDataSource dataSource) : IDevelopmentMatchStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public async ValueTask<IReadOnlyList<DevelopmentMatchCandidate>> ListUnfinishedForPlayerAsync(
        string playerId, CancellationToken cancellationToken)
        => await LoadAsync(playerId, null, unfinishedOnly: true, cancellationToken).ConfigureAwait(false);

    public async ValueTask<DevelopmentMatchCandidate?> FindUnfinishedAsync(string roomId,
        CancellationToken cancellationToken)
        => (await LoadAsync(null, roomId, unfinishedOnly: true, cancellationToken).ConfigureAwait(false)).SingleOrDefault();

    public async ValueTask<string?> FindResumedRoomAsync(string sourceRoomId, CancellationToken cancellationToken)
    {
        const string sql = "select resumed_room_id from development_resume_links where source_room_id=@source_room_id";
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("source_room_id", RoomIdentifiers.Canonicalize(sourceRoomId));
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
    }

    public async ValueTask<DevelopmentMatchCandidate?> FindRoomAsync(string roomId,
        CancellationToken cancellationToken)
        => (await LoadAsync(null, roomId, unfinishedOnly: false, cancellationToken).ConfigureAwait(false)).SingleOrDefault();

    public async ValueTask<IReadOnlyList<AdminMatchState>> ListActiveRoomsAsync(CancellationToken cancellationToken)
    {
        var sql = $"""
            select m.match_id, m.status, m.created_at, m.last_event_sequence,
                coalesce((select array_agg(p.player_id order by p.seat)
                    from match_players p where p.match_id = m.match_id), array[]::text[]),
                coalesce(s.payload->'sessionOptions'->>'mode',
                    case when s.payload->'sessionOptions'->>'deckFormat' = '2' then 'sealed' else 'friend' end)
            from matches m
            left join lateral (
                select payload from state_snapshots
                where match_id = m.match_id
                order by last_event_sequence desc, state_tick desc limit 1
            ) s on true
            where m.status <> 'FINISHED' and {PostgresTournamentStore.NotInterrupted}
            order by m.created_at desc;
            """;
        await using var command = dataSource.CreateCommand(sql);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var rooms = new List<AdminMatchState>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            rooms.Add(new(reader.GetString(0), reader.GetString(5), reader.GetFieldValue<string[]>(4),
                reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2), reader.GetInt64(3)));
        return rooms;
    }

    public async ValueTask<IReadOnlyList<string>> ListMatchmakingClockRoomIdsAsync(CancellationToken cancellationToken)
    {
        const string sql = """
            select m.match_id
            from matches m
            join lateral (
                select payload from state_snapshots
                where match_id=m.match_id
                order by last_event_sequence desc, state_tick desc limit 1
            ) s on true
            where m.status in ('SEATING', 'IN_PROGRESS')
              and (s.payload->'sessionOptions'->>'mode' = 'ranked'
                   or (m.status = 'SEATING' and s.payload->'sessionOptions'->>'mode' = 'quick'))
            order by m.match_id;
            """;
        await using var command = dataSource.CreateCommand(sql);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var roomIds = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) roomIds.Add(reader.GetString(0));
        return roomIds;
    }

    public async ValueTask<DevelopmentMatchCandidate?> FindRemovalCandidateAsync(string roomId,
        CancellationToken cancellationToken)
        => (await LoadAsync(null, roomId, unfinishedOnly: true, cancellationToken, loadSnapshot: false)
            .ConfigureAwait(false)).SingleOrDefault();

    public ValueTask<IReadOnlyList<DevelopmentMatchCandidate>> ListCleanupCandidatesAsync(
        DateTimeOffset emptyBefore, DateTimeOffset staleBefore, CancellationToken cancellationToken)
        => LoadAsync(null, null, unfinishedOnly: true, cancellationToken,
            emptyBefore: emptyBefore, staleBefore: staleBefore);

    private async ValueTask<IReadOnlyList<DevelopmentMatchCandidate>> LoadAsync(
        string? playerId, string? roomId, bool unfinishedOnly, CancellationToken cancellationToken,
        bool loadSnapshot = true, DateTimeOffset? emptyBefore = null, DateTimeOffset? staleBefore = null)
    {
        var sql = $"""
            select m.match_id, m.status, m.updated_at, case when @load_snapshot then s.payload::text end,
                seats.players::text, build.is_current, s.payload->'sessionOptions'->>'mode'
            from matches m
            cross join lateral (
                select coalesce(jsonb_agg(jsonb_build_object('playerId', p.player_id, 'seat', p.seat)
                         order by p.seat), '[]'::jsonb) as players, count(*) as player_count
                from match_players p where p.match_id = m.match_id
            ) seats
            cross join lateral (
                select (m.ruleset_version = @ruleset_version and m.faq_version = @faq_version) as is_current
            ) build
            left join lateral (
                select payload from state_snapshots where match_id = m.match_id
                order by state_tick desc, last_event_sequence desc, id desc limit 1
            ) s on true
            where (not @unfinished_only or (m.status <> 'FINISHED'
                   and {PostgresTournamentStore.NotInterrupted}
                   and not exists (select 1 from match_results r where r.match_id = m.match_id)))
              and (@player_id::text is null or exists (
                   select 1 from match_players mine where mine.match_id = m.match_id and mine.player_id = @player_id))
              and (@room_id::text is null or m.match_id = @room_id)
              and (@stale_before::timestamptz is null or m.updated_at < @stale_before
                   or (m.status = 'SEATING' and seats.player_count <= 1 and m.updated_at < @empty_before)
                   or not build.is_current)
            order by m.updated_at desc, m.match_id;
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("player_id", NpgsqlDbType.Text, (object?)playerId ?? DBNull.Value);
        command.Parameters.AddWithValue("room_id", NpgsqlDbType.Text, (object?)roomId ?? DBNull.Value);
        command.Parameters.AddWithValue("unfinished_only", unfinishedOnly);
        command.Parameters.AddWithValue("load_snapshot", loadSnapshot);
        command.Parameters.AddWithValue("empty_before", NpgsqlDbType.TimestampTz, (object?)emptyBefore ?? DBNull.Value);
        command.Parameters.AddWithValue("stale_before", NpgsqlDbType.TimestampTz, (object?)staleBefore ?? DBNull.Value);
        command.Parameters.AddWithValue("ruleset_version", RuleInputIdentity.Current.IdentitySha256);
        command.Parameters.AddWithValue("faq_version", RuleInputIdentity.Current.AuthoritySha256);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var matches = new List<DevelopmentMatchCandidate>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            matches.Add(ReadCandidate(reader, validateForResume: unfinishedOnly && loadSnapshot,
                forCleanup: staleBefore.HasValue));
        return matches;
    }

    private static DevelopmentMatchCandidate ReadCandidate(NpgsqlDataReader reader, bool validateForResume, bool forCleanup)
    {
        var (state, error) = ReadSnapshot(reader.IsDBNull(3) ? null : reader.GetString(3), validateForResume);
        var seats = JsonSerializer.Deserialize<IReadOnlyList<DevelopmentMatchPlayer>>(reader.GetString(4), JsonOptions) ?? [];
        return new DevelopmentMatchCandidate(reader.GetString(0), reader.GetString(1),
            reader.GetFieldValue<DateTimeOffset>(2), state, seats, error)
        {
            StoredMode = reader.IsDBNull(6) ? null : reader.GetString(6),
            UsesCurrentRuleInputs = reader.GetBoolean(5) && (forCleanup || state is not null && RuleInputIdentity.IsCurrentState(state))
        };
    }

    internal static (MatchState? State, string? Error) ReadSnapshot(string? payload, bool validateForResume)
    {
        if (payload is null) return (null, "SNAPSHOT_MISSING");
        try
        {
            var state = JsonSerializer.Deserialize<MatchState>(payload, JsonOptions);
            return (state, state is null || validateForResume && !CanImportState(state) ? "SNAPSHOT_INCOMPATIBLE" : null);
        }
        catch (JsonException) { return (null, "SNAPSHOT_INCOMPATIBLE"); }
    }

    private static bool CanImportState(MatchState state)
    {
        try
        {
            if (ResumedMatchState.In(state.RoomId, state) is not { } currentState) return false;
            var snapshots = ResolutionResult.BuildSnapshots(currentState);
            var prompts = ResolutionResult.BuildPrompts(currentState);
            var views = currentState.Seats.Keys.ToDictionary(player => player, player => new RecoveredPlayerView(
                player, currentState.Tick, 0, snapshots[player], currentState.Tick, 0, prompts[player]), StringComparer.Ordinal);
            var spectator = MatchReplayRedactor.BuildSpectatorFrame(currentState.RoomId, currentState.Tick, 0, [], currentState);
            return MatchRecoveryValidator.ValidateComponentStateAndViews(currentState, views, spectator).Count == 0;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or JsonException)
        {
            return false;
        }
    }

    internal static async Task LockRoomRemovalAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string roomId, CancellationToken cancellationToken)
    {
        await using var guard = new NpgsqlCommand(
            "select pg_advisory_xact_lock(hashtextextended(@room_id, 1))", connection, transaction);
        guard.Parameters.AddWithValue("room_id", roomId);
        await guard.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> DeleteUnfinishedAsync(string roomId, DateTimeOffset? expectedUpdatedAt,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        // The registry must retire the live session once the room is removed.
        cancellationToken.ThrowIfCancellationRequested();
        cancellationToken = CancellationToken.None;
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // Serialize report submission with room removal. A report that commits first keeps
        // the journal below, while a removal that wins first prevents a new report.
        await LockRoomRemovalAsync(connection, transaction, roomId, cancellationToken).ConfigureAwait(false);

        // A result's foreign key also locks this row. Take the lock before checking for results
        // so the delete sees any result that committed while it was waiting.
        await using (var lockRoom = new NpgsqlCommand(
            "select match_id from matches where match_id = @room_id for update", connection, transaction))
        {
            lockRoom.Parameters.AddWithValue("room_id", roomId);
            if (await lockRoom.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is null) return false;
        }

        await using var reportCheck = new NpgsqlCommand(
            "select exists (select 1 from issue_reports where room_id=@room_id)", connection, transaction);
        reportCheck.Parameters.AddWithValue("room_id", roomId);
        var hasReports = (bool)(await reportCheck.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? false);
        int changed;
        if (hasReports)
        {
            await using var close = new NpgsqlCommand("""
                update matches set status='FINISHED', updated_at=now()
                where match_id=@room_id and status <> 'FINISHED'
                  and (@updated_at::timestamptz is null or updated_at=@updated_at)
                  and not exists (select 1 from match_results where match_id=@room_id)
                """, connection, transaction);
            close.Parameters.AddWithValue("room_id", roomId);
            close.Parameters.AddWithValue("updated_at", NpgsqlDbType.TimestampTz, (object?)expectedUpdatedAt ?? DBNull.Value);
            changed = await close.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (changed > 0)
            {
                await using var tombstone = new NpgsqlCommand("""
                    insert into development_removed_rooms(room_id, reason)
                    values(@room_id, 'CLOSED_WITH_ISSUES')
                    on conflict(room_id) do update set reason=excluded.reason
                    """, connection, transaction);
                tombstone.Parameters.AddWithValue("room_id", roomId);
                await tombstone.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            await using var remove = new NpgsqlCommand("""
                delete from matches
                where match_id=@room_id and status <> 'FINISHED'
                  and (@updated_at::timestamptz is null or updated_at=@updated_at)
                  and not exists (select 1 from match_results where match_id=@room_id)
                """, connection, transaction);
            remove.Parameters.AddWithValue("room_id", roomId);
            remove.Parameters.AddWithValue("updated_at", NpgsqlDbType.TimestampTz, (object?)expectedUpdatedAt ?? DBNull.Value);
            changed = await remove.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (changed > 0)
            {
                await using var tombstone = new NpgsqlCommand("""
                    insert into development_removed_rooms(room_id)
                    values(@room_id)
                    on conflict(room_id) do nothing
                    """, connection, transaction);
                tombstone.Parameters.AddWithValue("room_id", roomId);
                await tombstone.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        if (changed == 0) return false;
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public ValueTask<bool> VoidUnfinishedRankedAsync(string roomId, string reasonCode,
        CancellationToken cancellationToken) =>
        CloseMatchmakingRoomAsync(roomId, MatchStatuses.InProgress, reasonCode, cancellationToken);

    public ValueTask<bool> CloseUnstartedMatchmakingAsync(string roomId, string reasonCode,
        CancellationToken cancellationToken) =>
        CloseMatchmakingRoomAsync(roomId, MatchStatuses.Seating, reasonCode, cancellationToken);

    private async ValueTask<bool> CloseMatchmakingRoomAsync(string roomId, string expectedStatus, string reasonCode,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // Close the room through the same tombstone used by AdminEndMatch. Keep its accepted journal.
        await using var close = new NpgsqlCommand("""
            update matches set status = 'FINISHED', updated_at = now()
            where match_id = @room_id and status = @expected_status;
            """, connection, transaction);
        close.Parameters.AddWithValue("room_id", roomId);
        close.Parameters.AddWithValue("expected_status", expectedStatus);
        if (await close.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
        {
            // A lost commit acknowledgement leaves the live session attached. Only the same
            // persisted decision authorizes retrying its detach and notification.
            await using var prior = new NpgsqlCommand("""
                select exists (select 1 from development_removed_rooms
                    where room_id = @room_id and reason = @reason);
                """, connection, transaction);
            prior.Parameters.AddWithValue("room_id", roomId);
            prior.Parameters.AddWithValue("reason", reasonCode);
            return (bool)(await prior.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
        }

        await using var record = new NpgsqlCommand("""
            insert into development_removed_rooms (room_id, reason)
            values (@room_id, @reason)
            on conflict (room_id) do nothing;
            """, connection, transaction);
        record.Parameters.AddWithValue("room_id", roomId);
        record.Parameters.AddWithValue("reason", reasonCode);
        await record.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async ValueTask CreateResumeBaselineAsync(MatchState state, CancellationToken cancellationToken) =>
        await CreateResumeBaselineAsync(null, state, cancellationToken).ConfigureAwait(false);

    public async ValueTask<MatchClockDto?> CreateResumeBaselineAsync(string? sourceRoomId, MatchState state,
        CancellationToken cancellationToken)
    {
        var identity = RuleInputIdentity.Current;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        // Between games the last game's clock stays visible and paused until the next opening.
        var clocks = sourceRoomId is not null && (state.Status == MatchStatuses.InProgress
            || state is { Status: MatchStatuses.Seating, LastCompletedSeriesGame: not null })
            ? await ReadResumeClocksAsync(connection, transaction, sourceRoomId, state, cancellationToken).ConfigureAwait(false)
            : new Dictionary<long, MatchClockDto>();
        var clock = clocks.GetValueOrDefault(state.Tick);
        const string matchSql = """
            insert into matches (match_id, status, current_tick, last_event_sequence, rule_inputs,
                ruleset_version, faq_version, seed, development_resume_state, updated_at)
            values (@match_id, @status, @tick, 0, @rule_inputs, @ruleset_version, @faq_version,
                @seed, @state, now());
            """;
        await using (var command = new NpgsqlCommand(matchSql, connection, transaction))
        {
            command.Parameters.AddWithValue("match_id", state.RoomId);
            command.Parameters.AddWithValue("status", state.Status);
            command.Parameters.AddWithValue("tick", state.Tick);
            command.Parameters.AddWithValue("rule_inputs", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(identity, JsonOptions));
            command.Parameters.AddWithValue("ruleset_version", identity.IdentitySha256);
            command.Parameters.AddWithValue("faq_version", identity.AuthoritySha256);
            command.Parameters.AddWithValue("seed", state.Seed.ToString(CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("state", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(state, JsonOptions));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        const string playerSql = """
            insert into match_players (match_id, player_id, seat, reconnect_token_hash, connection_state)
            values (@match_id, @player_id, @seat, null, 'DISCONNECTED');
            """;
        foreach (var (player, seat) in state.Seats)
        {
            await using var command = new NpgsqlCommand(playerSql, connection, transaction);
            command.Parameters.AddWithValue("match_id", state.RoomId);
            command.Parameters.AddWithValue("player_id", player);
            command.Parameters.AddWithValue("seat", seat);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        const string snapshotSql = """
            insert into state_snapshots (match_id, state_tick, last_event_sequence, ruleset_version,
                faq_version, rule_inputs, payload)
            values (@match_id, @tick, 0, @ruleset_version, @faq_version, @rule_inputs, @state);
            """;
        await using (var command = new NpgsqlCommand(snapshotSql, connection, transaction))
        {
            command.Parameters.AddWithValue("match_id", state.RoomId);
            command.Parameters.AddWithValue("tick", state.Tick);
            command.Parameters.AddWithValue("ruleset_version", identity.IdentitySha256);
            command.Parameters.AddWithValue("faq_version", identity.AuthoritySha256);
            command.Parameters.AddWithValue("rule_inputs", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(identity, JsonOptions));
            command.Parameters.AddWithValue("state", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(state, JsonOptions));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        var playerSnapshots = ResolutionResult.BuildSnapshots(state);
        var playerPrompts = ResolutionResult.BuildPrompts(state);
        foreach (var player in state.Seats.Keys)
        {
            const string playerSnapshotSql = """
                insert into snapshots (match_id, player_id, snapshot_tick, last_event_sequence,
                    ruleset_version, faq_version, rule_inputs, payload)
                values (@match_id, @player_id, @tick, 0, @ruleset_version, @faq_version, @rule_inputs, @payload);
                """;
            await using (var command = new NpgsqlCommand(playerSnapshotSql, connection, transaction))
            {
                command.Parameters.AddWithValue("match_id", state.RoomId);
                command.Parameters.AddWithValue("player_id", player);
                command.Parameters.AddWithValue("tick", state.Tick);
                command.Parameters.AddWithValue("ruleset_version", identity.IdentitySha256);
                command.Parameters.AddWithValue("faq_version", identity.AuthoritySha256);
                command.Parameters.AddWithValue("rule_inputs", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(identity, JsonOptions));
                command.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb,
                    JsonSerializer.Serialize(playerSnapshots[player] with { Clock = clock }, JsonOptions));
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            const string promptSql = """
                insert into action_prompts (match_id, player_id, prompt_tick, last_event_sequence,
                    ruleset_version, faq_version, rule_inputs, payload)
                values (@match_id, @player_id, @tick, 0, @ruleset_version, @faq_version, @rule_inputs, @payload);
                """;
            await using (var command = new NpgsqlCommand(promptSql, connection, transaction))
            {
                command.Parameters.AddWithValue("match_id", state.RoomId);
                command.Parameters.AddWithValue("player_id", player);
                command.Parameters.AddWithValue("tick", state.Tick);
                command.Parameters.AddWithValue("ruleset_version", identity.IdentitySha256);
                command.Parameters.AddWithValue("faq_version", identity.AuthoritySha256);
                command.Parameters.AddWithValue("rule_inputs", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(identity, JsonOptions));
                command.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(playerPrompts[player], JsonOptions));
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        if (sourceRoomId is not null)
        {
            await using var inherit = new NpgsqlCommand("""
                update matches as resumed set room_password_hash = original.room_password_hash
                from matches as original
                where resumed.match_id = @resumed and original.match_id = @source
                """, connection, transaction);
            inherit.Parameters.AddWithValue("source", RoomIdentifiers.Canonicalize(sourceRoomId));
            inherit.Parameters.AddWithValue("resumed", state.RoomId);
            if (await inherit.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new MatchSessionException(ErrorCodes.MatchNotFound, "原房间不存在，无法续开。");
            await using var link = new NpgsqlCommand("""
                insert into development_resume_links (source_room_id, resumed_room_id, clocks)
                values (@source_room_id, @resumed_room_id, @clocks);
                """, connection, transaction);
            link.Parameters.AddWithValue("source_room_id", RoomIdentifiers.Canonicalize(sourceRoomId));
            link.Parameters.AddWithValue("resumed_room_id", RoomIdentifiers.Canonicalize(state.RoomId));
            link.Parameters.AddWithValue("clocks", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(clocks, JsonOptions));
            await link.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return clock;
    }

    internal static MatchClockDto? ReadResumeClock(MatchState state, string json)
    {
        // A clock belongs to both seats. Drop an unreadable or mismatched checkpoint as a whole.
        try
        {
            var clock = JsonSerializer.Deserialize<MatchClockDto>(json, JsonOptions);
            return clock?.PlayerElapsedMs is { } elapsed && state.Seats.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(elapsed.Keys)
                ? clock with { MatchRunning = false, RunningPlayerIds = [] } : null;
        }
        catch (JsonException) { return null; }
    }

    private static async Task<Dictionary<long, MatchClockDto>> ReadResumeClocksAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, string sourceRoomId, MatchState state, CancellationToken cancellationToken)
    {
        // Another release may have to restart a choice that still matches today. Keep its origin too.
        long[] ticks = state.PendingRuleChoice is { } choice ? [state.Tick, choice.Origin.Tick] : [state.Tick];
        // Rewinds advance the journal independently of the rules tick. Find the last visit to each position.
        await using var command = new NpgsqlCommand("""
            select requested.tick, coalesce((
                select c.payload->>'clock' from command_log c
                where c.match_id = @source and c.accepted and c.command_type <> @setting
                    and c.completed_tick = (
                        select s.state_tick from state_snapshots s
                        where s.match_id = @source and s.payload->>'tick' = requested.tick::text
                        order by s.state_tick desc, s.last_event_sequence desc limit 1
                    )
                order by c.id desc limit 1
            ), previous.clocks->>(requested.tick::text))
            from unnest(@ticks) as requested(tick)
            left join development_resume_links previous on previous.resumed_room_id = @source;
            """, connection, transaction);
        command.Parameters.AddWithValue("source", RoomIdentifiers.Canonicalize(sourceRoomId));
        command.Parameters.AddWithValue("ticks", ticks);
        command.Parameters.AddWithValue("setting", CommandTypes.SetStopAtEveryWindow);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var clocks = new Dictionary<long, MatchClockDto>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!reader.IsDBNull(1) && ReadResumeClock(state, reader.GetString(1)) is { } clock)
                clocks[reader.GetInt64(0)] = clock;
        }
        return clocks;
    }
}

public sealed record DevelopmentMatchCandidate(string RoomId, string Status, DateTimeOffset UpdatedAt,
    MatchState? State, IReadOnlyList<DevelopmentMatchPlayer> Players, string? ResumeError)
{
    public bool UsesCurrentRuleInputs { get; init; }
    public string? StoredMode { get; init; }
    public bool IsRanked => (StoredMode ?? State?.SessionOptions?.Mode) == MatchModes.Ranked;
    public bool IsTournament => (StoredMode ?? State?.SessionOptions?.Mode) == MatchModes.Tournament;

    public bool HasParticipant(string playerId) => Players.Any(player => player.PlayerId == playerId);

    public string? ResumeErrorFor(string playerId)
    {
        if (IsRanked) return "RANKED_ROOM";
        if (IsTournament) return "TOURNAMENT_ROOM";
        if (ResumeError is not null) return ResumeError;
        if (State is null) return "SNAPSHOT_MISSING";
        if (!HasParticipant(playerId)) return "NOT_A_PARTICIPANT";
        if (!State.Seats.ContainsKey(playerId)) return "PLAYER_NOT_IN_SNAPSHOT";
        if (State.Status == MatchStatuses.Finished) return "MATCH_FINISHED";
        return null;
    }

    // Both pools under the names the players have now. The match keeps the names it was played under, so an
    // account renamed since then finds its pool by seat.
    public IReadOnlyDictionary<string, SealedPoolGeneration>? ReusableSealedPools()
    {
        // Resuming a draft preserves both players' selections. Reusing them as
        // unopened sealed packs would bypass the entire draft in a new room.
        if (State is not { SessionOptions: { DeckFormat: OfficialDeckFormat.Sealed, TwoPlayerDraftVersion: null },
                PlayerSealedPools: { Count: 2 } pools }
            || SealedRoomPools.Validate(State).Count > 0
            || !Players.Select(player => player.Seat).Order(StringComparer.Ordinal)
                .SequenceEqual(State.Seats.Values.Order(StringComparer.Ordinal)))
            return null;
        return Players.ToDictionary(player => player.PlayerId,
            player => pools[State.Seats.Single(seat => seat.Value == player.Seat).Key], StringComparer.Ordinal);
    }

    public bool HasReusableSealedPools() => ReusableSealedPools() is not null;

    public bool CanResume(string playerId) => ResumeErrorFor(playerId) is null;
}

public sealed record DevelopmentMatchPlayer(string PlayerId, string Seat);
