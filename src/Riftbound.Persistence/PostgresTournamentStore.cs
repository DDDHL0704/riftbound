using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public sealed class PostgresTournamentStore(NpgsqlDataSource dataSource) : ITournamentStore
{
    // A version interruption settles the pairing without appending an artificial game command.
    internal static readonly string NotInterrupted = $"""
        not exists (
            select 1 from tournament_pairing_rooms tr
            join tournament_results r using (tournament_id, round, table_number)
            where tr.room_id = m.match_id and r.data->'decision'->>'outcome' = '{(int)TournamentOutcome.Interrupted}'
        )
        """;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private int registeringCount;
    public int RegisteringCount => Volatile.Read(ref registeringCount);

    // Seed once after schema initialization. Lobby polling never loads tournament records.
    internal async Task LoadRegisteringCountAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("select count(*)::int from tournaments where status = @status", connection);
        command.Parameters.AddWithValue("status", (int)TournamentStatus.Registration);
        registeringCount = (int)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    // Read one statement snapshot, including when a round is being settled concurrently.
    private const string ReadSql = """
        select jsonb_build_object(
            'id', t.id, 'organizer', t.organizer_handle, 'settings', t.settings,
            'createdAt', t.created_at, 'status', t.status, 'version', t.version,
            'seed', t.seed, 'totalRounds', t.total_rounds, 'finishedAt', t.finished_at,
            'entries', coalesce((select jsonb_agg(e.data || jsonb_build_object('handle', e.account_handle) order by e.position)
                from tournament_entries e where e.tournament_id = t.id), '[]'::jsonb),
            'rounds', coalesce((select jsonb_agg(r.data order by r.number)
                from tournament_rounds r where r.tournament_id = t.id), '[]'::jsonb),
            'pairings', coalesce((select jsonb_agg(p.data order by p.round, p.table_number)
                from tournament_pairings p where p.tournament_id = t.id), '[]'::jsonb),
            'rooms', coalesce((select jsonb_agg(r.data order by r.round, r.table_number, r.attempt)
                from tournament_pairing_rooms r where r.tournament_id = t.id), '[]'::jsonb),
            'results', coalesce((select jsonb_agg(r.data order by r.round, r.table_number)
                from tournament_results r where r.tournament_id = t.id), '[]'::jsonb))
        from tournaments t
        """;

    public async ValueTask<TournamentState> CreateAsync(TournamentState state, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            insert into tournaments(id, organizer_handle, settings, created_at, status, version, seed, total_rounds, finished_at)
            values (@id, @organizer, @settings, @created, @status, @version, @seed, @rounds, @finished)
            """);
        SetStateParameters(command.Parameters, state);
        command.Parameters.AddWithValue("organizer", state.Organizer);
        command.Parameters.AddWithValue("created", state.CreatedAt);
        command.Parameters.Add("settings", NpgsqlDbType.Jsonb).Value = JsonSerializer.Serialize(state.Settings, Json);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await command.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
            if (state.Status == TournamentStatus.Registration) Interlocked.Increment(ref registeringCount);
            return state;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            throw new TournamentException(TournamentError.InvalidInput, "需要注册账号。");
        }
    }

    public async ValueTask<TournamentState?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(ReadSql + " where t.id = @id");
        command.Parameters.AddWithValue("id", id);
        return await ReadOneAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<IReadOnlyList<TournamentState>> ListAsync(TournamentStatus status, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(ReadSql + " where t.status = @status order by t.created_at desc, t.id");
        command.Parameters.AddWithValue("status", (int)status);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var states = new List<TournamentState>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            states.Add(Deserialize(reader.GetString(0)));
        return states;
    }

    public async ValueTask<IReadOnlyList<TournamentSummaryDto>> ListSummariesAsync(TournamentStatus[] statuses,
        Guid? cursor, int limit, CancellationToken cancellationToken)
    {
        // Page before counting entrants. Finished entries are inactive but still count unless withdrawn.
        await using var command = dataSource.CreateCommand("""
            select t.id, t.settings, t.organizer_handle, t.status, t.created_at, t.finished_at, t.version, t.total_rounds,
                (select count(*)::int from tournament_entries e where e.tournament_id = t.id and e.data->>'withdrawnAt' is null),
                coalesce((select max(number) from tournament_rounds where tournament_id = t.id), 0)
            from tournaments t
            left join tournaments c on c.id = @cursor and c.status = any(@statuses)
            where t.status = any(@statuses) and (@cursor is null or t.created_at < c.created_at
                or (t.created_at = c.created_at and t.id >= c.id))
            order by t.created_at desc, t.id limit @limit
            """);
        command.Parameters.AddWithValue("statuses", statuses.Select(status => (int)status).ToArray());
        command.Parameters.Add("cursor", NpgsqlDbType.Uuid).Value = (object?)cursor ?? DBNull.Value;
        command.Parameters.AddWithValue("limit", limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var summaries = new List<TournamentSummaryDto>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var settings = JsonSerializer.Deserialize<TournamentSettings>(reader.GetString(1), Json)!;
            summaries.Add(new(reader.GetGuid(0), settings.Title, reader.GetString(2), settings.Format.ToString(),
                settings.GameFormat.ToString(), ((TournamentStatus)reader.GetInt32(3)).ToString(), settings.Capacity,
                reader.GetInt32(8), reader.GetInt32(9), reader.GetInt32(7), reader.GetFieldValue<DateTimeOffset>(4),
                reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5), reader.GetInt64(6),
                settings.AllowSpectators ?? true));
        }
        return summaries;
    }

    public async ValueTask<IReadOnlySet<string>> FindPendingPlayersAsync(string[] handles, CancellationToken cancellationToken)
    {
        // Read both candidates and their current tables in one statement snapshot.
        await using var command = dataSource.CreateCommand("""
            select e.account_handle
            from tournament_entries e
            join tournaments t on t.id = e.tournament_id
            join tournament_pairings p on p.tournament_id = t.id
              and p.round = (select max(number) from tournament_rounds where tournament_id = t.id)
              and e.id in (p.first_entry_id, p.second_entry_id)
            where e.active and e.account_handle = any(@handles) and t.status = @running
              and p.first_entry_id is not null and p.second_entry_id is not null
              and not exists (select 1 from tournament_results r where r.tournament_id = p.tournament_id
                              and r.round = p.round and r.table_number = p.table_number)
            """);
        command.Parameters.AddWithValue("handles", handles.Select(PlayerIdentityService.NormalizeHandle).ToArray());
        command.Parameters.AddWithValue("running", (int)TournamentStatus.Running);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var pending = new HashSet<string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            pending.Add(reader.GetString(0));
        return pending;
    }

    public async ValueTask<Guid?> FindActiveTournamentAsync(string handle, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "select tournament_id from tournament_entries where account_handle = @handle and active");
        command.Parameters.AddWithValue("handle", PlayerIdentityService.NormalizeHandle(handle));
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is Guid id ? id : null;
    }

    public async ValueTask<TournamentState> UpdateAsync(Guid id, Func<TournamentState, TournamentState> transition,
        CancellationToken cancellationToken, string? registeringHandle = null)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (registeringHandle is not null)
        {
            // Use the same account-before-dependent-rows order as account rename.
            await using var account = new NpgsqlCommand(
                "select 1 from player_identity where handle = @handle and is_registered for update", connection, transaction);
            account.Parameters.AddWithValue("handle", registeringHandle);
            if (await account.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is null)
                throw new TournamentException(TournamentError.InvalidInput, "需要注册账号。");
        }

        await using (var tournament = new NpgsqlCommand("select 1 from tournaments where id = @id for update", connection, transaction))
        {
            tournament.Parameters.AddWithValue("id", id);
            if (await tournament.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is null)
                throw new TournamentException(TournamentError.NotFound, "找不到比赛。");
        }

        await using var read = new NpgsqlCommand(ReadSql + " where t.id = @id", connection, transaction);
        read.Parameters.AddWithValue("id", id);
        var original = (await ReadOneAsync(read, cancellationToken).ConfigureAwait(false))!;
        var next = transition(original);
        if (ReferenceEquals(original, next)) return original;
        next = next with { Version = original.Version + 1 };

        await using var batch = new NpgsqlBatch(connection, transaction);
        var stateUpdate = new NpgsqlBatchCommand("""
            update tournaments set status=@status, version=@version, seed=@seed, total_rounds=@rounds, finished_at=@finished where id=@id
            """);
        SetStateParameters(stateUpdate.Parameters, next);
        batch.BatchCommands.Add(stateUpdate);
        AddEntryWrites(batch, original, next);
        AddRoundWrites(batch, original, next);
        AddPairingWrites(batch, original, next);
        AddRoomWrites(batch, original, next);
        AddResultWrites(batch, original, next);
        try
        {
            // The lobby keeps a live count of tournaments open for registration.
            var closesRegistration = original.Status == TournamentStatus.Registration && next.Status != TournamentStatus.Registration;
            cancellationToken.ThrowIfCancellationRequested();
            if (closesRegistration) cancellationToken = CancellationToken.None;
            await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            if (closesRegistration)
                Interlocked.Decrement(ref registeringCount);
            return next;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation
            && ex.ConstraintName == "tournament_entries_active_account_idx")
        {
            throw new TournamentException(TournamentError.AlreadyEnrolled, "你已报名另一场未结束的比赛。");
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation
            && ex.ConstraintName == "tournament_pairing_rooms_room_id_key")
        {
            throw new TournamentException(TournamentError.RoomAlreadyReserved, "该房号已由另一场比赛预留。");
        }
    }

    private static void AddEntryWrites(NpgsqlBatch batch, TournamentState original, TournamentState next)
    {
        var existing = original.Entries.ToDictionary(entry => entry.Id);
        for (var index = 0; index < next.Entries.Length; index++)
        {
            var entry = next.Entries[index];
            var previous = existing.GetValueOrDefault(entry.Id);
            var active = entry.WithdrawnAt is null && next.IsActive;
            var wasActive = previous is { WithdrawnAt: null } && original.IsActive;
            if (entry == previous && active == wasActive) continue;

            var command = AddRow(batch, next.Id, entry, previous is null
                ? """
                    insert into tournament_entries(tournament_id, id, position, account_handle, active, data)
                    values (@tournament, @id, @position, @handle, @active, @data - 'handle')
                    """
                : """
                    update tournament_entries set active=@active, data=@data - 'handle' where tournament_id=@tournament and id=@id
                    """);
            command.Parameters.AddWithValue("id", entry.Id);
            command.Parameters.AddWithValue("active", active);
            if (previous is not null) continue;
            command.Parameters.AddWithValue("position", index);
            command.Parameters.AddWithValue("handle", entry.Handle);
        }
    }

    private static void AddRoundWrites(NpgsqlBatch batch, TournamentState original, TournamentState next)
    {
        foreach (var round in next.Rounds)
        {
            if (original.Rounds.Contains(round)) continue;
            var command = AddRow(batch, next.Id, round, """
                insert into tournament_rounds(tournament_id, number, data) values (@tournament, @number, @data)
                on conflict(tournament_id, number) do update set data=excluded.data
                """);
            command.Parameters.AddWithValue("number", round.Number);
        }
    }

    private static void AddPairingWrites(NpgsqlBatch batch, TournamentState original, TournamentState next)
    {
        foreach (var pairing in next.Pairings.Skip(original.Pairings.Length))
        {
            var command = AddRow(batch, next.Id, pairing, """
                insert into tournament_pairings(tournament_id, round, table_number, first_entry_id, second_entry_id, data)
                values (@tournament, @round, @table, @first, @second, @data)
                """, pairing.Id);
            command.Parameters.Add("first", NpgsqlDbType.Uuid).Value = (object?)pairing.FirstEntryId ?? DBNull.Value;
            command.Parameters.Add("second", NpgsqlDbType.Uuid).Value = (object?)pairing.SecondEntryId ?? DBNull.Value;
        }
    }

    private static void AddRoomWrites(NpgsqlBatch batch, TournamentState original, TournamentState next)
    {
        foreach (var room in next.Rooms)
        {
            if (original.Rooms.Contains(room)) continue;
            var command = AddRow(batch, next.Id, room, """
                insert into tournament_pairing_rooms(tournament_id, round, table_number, attempt, room_id, data)
                values (@tournament, @round, @table, @attempt, @room, @data)
                on conflict(tournament_id, round, table_number, attempt) do update set room_id=excluded.room_id, data=excluded.data
                """, room.PairingId);
            command.Parameters.AddWithValue("attempt", room.Attempt);
            command.Parameters.AddWithValue("room", room.RoomId);
        }
    }

    private static void AddResultWrites(NpgsqlBatch batch, TournamentState original, TournamentState next)
    {
        var existing = original.Results.Select(result => result.PairingId).ToHashSet();
        foreach (var result in next.Results.Where(result => !existing.Contains(result.PairingId)))
        {
            AddRow(batch, next.Id, result, """
                insert into tournament_results(tournament_id, round, table_number, data)
                values (@tournament, @round, @table, @data)
                """, result.PairingId);
        }
    }

    private static NpgsqlBatchCommand AddRow<T>(NpgsqlBatch batch, Guid tournamentId, T data, string sql,
        TournamentPairingId? pairingId = null)
    {
        var command = new NpgsqlBatchCommand(sql);
        command.Parameters.AddWithValue("tournament", tournamentId);
        command.Parameters.Add("data", NpgsqlDbType.Jsonb).Value = JsonSerializer.Serialize(data, Json);
        if (pairingId is { } id)
        {
            command.Parameters.AddWithValue("round", id.Round);
            command.Parameters.AddWithValue("table", id.Table);
        }
        batch.BatchCommands.Add(command);
        return command;
    }

    private static void SetStateParameters(NpgsqlParameterCollection parameters, TournamentState state)
    {
        parameters.AddWithValue("id", state.Id);
        parameters.AddWithValue("status", (int)state.Status);
        parameters.AddWithValue("version", state.Version);
        parameters.AddWithValue("rounds", state.TotalRounds);
        parameters.Add("seed", NpgsqlDbType.Bigint).Value = (object?)state.Seed ?? DBNull.Value;
        parameters.Add("finished", NpgsqlDbType.TimestampTz).Value = (object?)state.FinishedAt ?? DBNull.Value;
    }

    private static async ValueTask<TournamentState?> ReadOneAsync(NpgsqlCommand command, CancellationToken cancellationToken)
        => await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is string payload ? Deserialize(payload) : null;

    private static TournamentState Deserialize(string payload) => JsonSerializer.Deserialize<TournamentState>(payload, Json)
        ?? throw new InvalidDataException("Invalid tournament state from PostgreSQL.");
}
