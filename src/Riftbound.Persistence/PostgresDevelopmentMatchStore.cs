using System.Globalization;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public interface IDevelopmentMatchStore
{
    ValueTask<IReadOnlyList<DevelopmentMatchCandidate>> ListUnfinishedForPlayerAsync(string playerId,
        CancellationToken cancellationToken);
    ValueTask<DevelopmentMatchCandidate?> FindUnfinishedAsync(string roomId, CancellationToken cancellationToken);
    ValueTask<DevelopmentMatchCandidate?> FindRoomAsync(string roomId, CancellationToken cancellationToken);
    ValueTask CreateResumeBaselineAsync(MatchState state, CancellationToken cancellationToken);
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

    public async ValueTask<DevelopmentMatchCandidate?> FindRoomAsync(string roomId,
        CancellationToken cancellationToken)
        => (await LoadAsync(null, roomId, unfinishedOnly: false, cancellationToken).ConfigureAwait(false)).SingleOrDefault();

    private async ValueTask<IReadOnlyList<DevelopmentMatchCandidate>> LoadAsync(
        string? playerId, string? roomId, bool unfinishedOnly, CancellationToken cancellationToken)
    {
        const string sql = """
            select m.match_id, m.status, m.updated_at, s.payload::text,
                   coalesce((select jsonb_agg(jsonb_build_object('playerId', p.player_id, 'seat', p.seat)
                     order by p.seat) from match_players p where p.match_id = m.match_id), '[]'::jsonb)::text,
                   (m.ruleset_version = @ruleset_version and m.faq_version = @faq_version)
            from matches m
            left join match_players mine on mine.match_id = m.match_id and mine.player_id = @player_id
            left join lateral (
                select payload from state_snapshots where match_id = m.match_id
                order by state_tick desc, last_event_sequence desc, id desc limit 1
            ) s on true
            where (not @unfinished_only or m.status <> 'FINISHED')
              and (@player_id::text is null or mine.player_id is not null)
              and (@room_id::text is null or upper(m.match_id) = upper(@room_id))
            order by m.updated_at desc, m.match_id;
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("player_id", NpgsqlDbType.Text, (object?)playerId ?? DBNull.Value);
        command.Parameters.AddWithValue("room_id", NpgsqlDbType.Text, (object?)roomId ?? DBNull.Value);
        command.Parameters.AddWithValue("unfinished_only", unfinishedOnly);
        command.Parameters.AddWithValue("ruleset_version", RuleInputIdentity.Current.IdentitySha256);
        command.Parameters.AddWithValue("faq_version", RuleInputIdentity.Current.AuthoritySha256);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var matches = new List<DevelopmentMatchCandidate>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            matches.Add(ReadCandidate(reader, validateForResume: unfinishedOnly));
        return matches;
    }

    private static DevelopmentMatchCandidate ReadCandidate(NpgsqlDataReader reader, bool validateForResume)
    {
        MatchState? state = null;
        string? error = null;
        if (reader.IsDBNull(3)) error = "SNAPSHOT_MISSING";
        else
        {
            try
            {
                state = JsonSerializer.Deserialize<MatchState>(reader.GetString(3), JsonOptions);
                if (validateForResume && state is not null && !CanImportState(state)) error = "SNAPSHOT_INCOMPATIBLE";
            }
            catch (JsonException) { error = "SNAPSHOT_INCOMPATIBLE"; }
            if (state is null) error ??= "SNAPSHOT_INCOMPATIBLE";
        }
        var seats = JsonSerializer.Deserialize<IReadOnlyList<DevelopmentMatchPlayer>>(reader.GetString(4), JsonOptions) ?? [];
        return new DevelopmentMatchCandidate(reader.GetString(0), reader.GetString(1),
            reader.GetFieldValue<DateTimeOffset>(2), state, seats, error)
        {
            UsesCurrentRuleInputs = reader.GetBoolean(5) && state is not null && RuleInputIdentity.IsCurrentState(state)
        };
    }

    private static bool CanImportState(MatchState state)
    {
        try
        {
            var currentState = state with { RuleInputs = RuleInputIdentity.Current };
            var snapshots = ResolutionResult.BuildSnapshots(currentState);
            var prompts = ResolutionResult.BuildPrompts(currentState);
            var views = currentState.Seats.Keys.ToDictionary(player => player, player => new RecoveredPlayerView(
                player, currentState.Tick, 0, snapshots[player], currentState.Tick, 0, prompts[player]), StringComparer.Ordinal);
            var spectator = MatchReplayRedactor.BuildSpectatorFrame(currentState.RoomId, currentState.Tick, 0, [], currentState);
            return MatchRecoveryValidator.Validate(currentState.RoomId, 0, [], [], views, currentState,
                currentState.Tick, spectator).Count == 0;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or JsonException)
        {
            return false;
        }
    }

    public async ValueTask CreateResumeBaselineAsync(MatchState state, CancellationToken cancellationToken)
    {
        var identity = RuleInputIdentity.Current;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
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
                command.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(playerSnapshots[player], JsonOptions));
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
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}

public sealed record DevelopmentMatchCandidate(string RoomId, string Status, DateTimeOffset UpdatedAt,
    MatchState? State, IReadOnlyList<DevelopmentMatchPlayer> Players, string? ResumeError)
{
    public bool UsesCurrentRuleInputs { get; init; }

    public bool HasParticipant(string playerId) => Players.Any(player => player.PlayerId == playerId);

    public string? ResumeErrorFor(string playerId)
    {
        if (ResumeError is not null) return ResumeError;
        if (State is null) return "SNAPSHOT_MISSING";
        if (!HasParticipant(playerId)) return "NOT_A_PARTICIPANT";
        if (!State.Seats.ContainsKey(playerId)) return "PLAYER_NOT_IN_SNAPSHOT";
        if (State.Status == MatchStatuses.Finished) return "MATCH_FINISHED";
        return null;
    }

    public bool CanResume(string playerId) => ResumeErrorFor(playerId) is null;
}

public sealed record DevelopmentMatchPlayer(string PlayerId, string Seat);
