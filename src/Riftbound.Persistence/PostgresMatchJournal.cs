using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public sealed class PostgresMatchJournal(NpgsqlDataSource dataSource) : IMatchRoomSeatJournal
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    // All journal entry points validate the same immutable rule identity before writing any rows.
    private static readonly Lazy<byte[]> RuleInputsJson = new(() =>
        JsonSerializer.SerializeToUtf8Bytes(RuleInputIdentity.Current, JsonOptions));
    private static readonly byte[] EmptyEvidenceJson = "[]"u8.ToArray();

    public async ValueTask RecordAsync(MatchJournalEntry entry, CancellationToken cancellationToken)
    {
        entry.ValidateRuleInputs();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        // Once writing starts, a disconnect must not hide a successful COMMIT from the live session.
        cancellationToken.ThrowIfCancellationRequested();
        await using var transaction = await connection.BeginTransactionAsync().ConfigureAwait(false);

        // A setting shares the existing game tick. Never overwrite that tick's checkpoint or views.
        if (entry.CommandType == CommandTypes.SetStopAtEveryWindow)
            await InsertCommandAsync(connection, transaction, entry, CancellationToken.None).ConfigureAwait(false);
        else
            await RecordInTransactionAsync(connection, transaction, entry, CancellationToken.None).ConfigureAwait(false);
        if (entry.Accepted && MatchResultRecords.IsMatchFinish(entry.AuthoritativeState, entry.Events))
        {
            // A restart after the terminal command cannot leave the result or deck usage behind.
            var result = MatchResultRecords.FromFinishedState(entry.AuthoritativeState, entry.RecordedAt, entry.Events);
            await PostgresMatchResultStore.RecordInTransactionAsync(connection, transaction, result,
                firstOnly: true, CancellationToken.None).ConfigureAwait(false);
        }

        await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
    }

    public ValueTask RecordRoomSeatAsync(MatchJournalEntry entry, string reconnectTokenHash,
        CancellationToken cancellationToken) => RecordRoomSeatsAsync([new(entry, reconnectTokenHash)], cancellationToken);

    public ValueTask RecordRoomSeatsAsync(IReadOnlyList<RoomSeatWrite> seats, CancellationToken cancellationToken) =>
        RecordRoomSeatsAsync(seats, cancellationToken, null);

    internal async ValueTask RecordRoomSeatsAsync(IReadOnlyList<RoomSeatWrite> seats, CancellationToken cancellationToken,
        RoomPassword? password)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var write in seats)
        {
            var entry = write.Entry;
            entry.ValidateRuleInputs();
            if (entry.CommandType != MatchSession.RoomSeatCommandType || !entry.Accepted || entry.ErrorMessage is not null
                || !entry.AuthoritativeState.Seats.TryGetValue(entry.PlayerId, out var seat) || seat is not ("P1" or "P2"))
                throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, "invalid original room seat commit");
        }
        await PostgresMatchPlayerStore.LockRegisteredIdentitiesInOrderAsync(connection, transaction,
            seats.Select(write => write.Entry.PlayerId), cancellationToken).ConfigureAwait(false);
        foreach (var write in seats)
            await RecordSeatInTransactionAsync(connection, transaction, write, cancellationToken, identityLockAlreadyHeld: true)
                .ConfigureAwait(false);
        if (password is not null)
        {
            var host = seats.Single().Entry;
            if (host.AuthoritativeState.Seats.Count != 1 || host.AuthoritativeState.Seats[host.PlayerId] != "P1")
                throw new InvalidOperationException("Only the first seat can set a room password.");
            await using var command = new NpgsqlCommand(
                "update matches set room_password_hash = @hash where match_id = @room and room_password_hash is null",
                connection, transaction);
            command.Parameters.AddWithValue("room", host.RoomId);
            command.Parameters.AddWithValue("hash", password.EncodeForStorage());
            if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new InvalidOperationException("Could not set the room password.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private static async Task RecordSeatInTransactionAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        RoomSeatWrite write, CancellationToken cancellationToken, bool identityLockAlreadyHeld = false)
    {
        var (entry, reconnectTokenHash) = write;
        entry.ValidateRuleInputs();
        if (entry.CommandType != MatchSession.RoomSeatCommandType || !entry.Accepted || entry.ErrorMessage is not null
            || !entry.AuthoritativeState.Seats.TryGetValue(entry.PlayerId, out var seat) || seat is not ("P1" or "P2"))
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, "invalid original room seat commit");
        await PostgresMatchPlayerStore.SavePlayerSessionInTransactionAsync(connection, transaction,
            entry.RoomId, entry.PlayerId, seat, reconnectTokenHash, cancellationToken, entry.OpeningSeed,
            identityLockAlreadyHeld, entry.RecordedAt).ConfigureAwait(false);
        await RecordInTransactionAsync(connection, transaction, entry, cancellationToken).ConfigureAwait(false);
    }

    private static async Task RecordInTransactionAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        MatchJournalEntry entry, CancellationToken cancellationToken)
    {
        await UpsertMatchAsync(connection, transaction, entry, cancellationToken).ConfigureAwait(false);
        await InsertCommandAsync(connection, transaction, entry, cancellationToken).ConfigureAwait(false);
        await InsertEventsAsync(connection, transaction, entry, cancellationToken).ConfigureAwait(false);
        await UpsertStateSnapshotAsync(connection, transaction, entry, cancellationToken).ConfigureAwait(false);
        await UpsertSnapshotsAsync(connection, transaction, entry, cancellationToken).ConfigureAwait(false);
        await UpsertPromptsAsync(connection, transaction, entry, cancellationToken).ConfigureAwait(false);
    }

    private static async Task UpsertMatchAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        MatchJournalEntry entry,
        CancellationToken cancellationToken)
    {
        const string sql = """
            insert into matches (
                match_id, status, current_tick, last_event_sequence, ruleset_version, faq_version, rule_inputs,
                rules_audit_status, rules_evidence, seed, updated_at
            )
            values (
                @match_id, @status, @current_tick, @last_event_sequence, @ruleset_version, @faq_version, @rule_inputs,
                @rules_audit_status, @rules_evidence, @seed, now()
            )
            on conflict (match_id) do update
            set status = excluded.status,
                current_tick = greatest(matches.current_tick, excluded.current_tick),
                last_event_sequence = greatest(matches.last_event_sequence, excluded.last_event_sequence),
                rules_audit_status = excluded.rules_audit_status,
                rules_evidence = excluded.rules_evidence,
                updated_at = case when @accepted then excluded.updated_at else matches.updated_at end
            where matches.rule_inputs = excluded.rule_inputs
              and matches.ruleset_version = excluded.ruleset_version
              and matches.faq_version = excluded.faq_version
              and matches.seed = excluded.seed;
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("match_id", entry.RoomId);
        command.Parameters.AddWithValue("seed", entry.OpeningSeed.ToString(CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("accepted", entry.Accepted);
        command.Parameters.AddWithValue("status", entry.AuthoritativeState.Status);
        command.Parameters.AddWithValue("current_tick", entry.CompletedTick);
        command.Parameters.AddWithValue("last_event_sequence", entry.CompletedEventSequence);
        AddRulesetParameters(command, entry);
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent,
                "stored match rule input identity or opening seed differs from journal inputs");
    }

    private static async Task InsertCommandAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        MatchJournalEntry entry,
        CancellationToken cancellationToken)
    {
        const string sql = """
            insert into command_log (
                match_id, player_id, client_intent_id, command_type,
                started_tick, completed_tick, accepted, error_message,
                started_event_sequence, completed_event_sequence,
                ruleset_version, faq_version, rule_inputs, rules_audit_status, rules_evidence, payload
            )
            values (
                @match_id, @player_id, @client_intent_id, @command_type,
                @started_tick, @completed_tick, @accepted, @error_message,
                @started_event_sequence, @completed_event_sequence,
                @ruleset_version, @faq_version, @rule_inputs, @rules_audit_status, @rules_evidence, @payload
            )
            on conflict (match_id, player_id, client_intent_id) do nothing;
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        AddCommandLogParameters(command, entry);
        var inserted = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (inserted > 0)
        {
            return;
        }

        var duplicateMatches = await DuplicateCommandMatchesAsync(connection, transaction, entry, cancellationToken)
            .ConfigureAwait(false);
        if (duplicateMatches)
        {
            return;
        }

        throw new InvalidOperationException(
            "Postgres command journal rejected duplicate client intent with conflicting command payload.");
    }

    private static async Task<bool> DuplicateCommandMatchesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        MatchJournalEntry entry,
        CancellationToken cancellationToken)
    {
        const string sql = """
            select exists (
                select 1
                from command_log
                where match_id = @match_id
                  and player_id = @player_id
                  and client_intent_id = @client_intent_id
                  and command_type = @command_type
                  and payload = @payload
                  and rule_inputs = @rule_inputs
                  and ruleset_version = @ruleset_version
                  and faq_version = @faq_version
            );
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("match_id", entry.RoomId);
        command.Parameters.AddWithValue("player_id", entry.PlayerId);
        command.Parameters.AddWithValue("client_intent_id", entry.ClientIntentId);
        command.Parameters.AddWithValue("command_type", entry.CommandType);
        AddCommandPayload(command, entry);
        AddRulesetParameters(command, entry);

        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is true;
    }

    private static void AddCommandLogParameters(NpgsqlCommand command, MatchJournalEntry entry)
    {
        command.Parameters.AddWithValue("match_id", entry.RoomId);
        command.Parameters.AddWithValue("player_id", entry.PlayerId);
        command.Parameters.AddWithValue("client_intent_id", entry.ClientIntentId);
        command.Parameters.AddWithValue("command_type", entry.CommandType);
        command.Parameters.AddWithValue("started_tick", entry.StartedTick);
        command.Parameters.AddWithValue("completed_tick", entry.CompletedTick);
        command.Parameters.AddWithValue("started_event_sequence", entry.StartedEventSequence);
        command.Parameters.AddWithValue("completed_event_sequence", entry.CompletedEventSequence);
        command.Parameters.AddWithValue("accepted", entry.Accepted);
        command.Parameters.AddWithValue("error_message", (object?)entry.ErrorMessage ?? DBNull.Value);
        AddRulesetParameters(command, entry);
        AddCommandPayload(command, entry);
    }

    private static void AddCommandPayload(NpgsqlCommand command, MatchJournalEntry entry)
    {
        AddJson(command, "payload", new
        {
            entry.RoomId,
            entry.PlayerId,
            entry.ClientIntentId,
            entry.CommandType,
            entry.RawCommand,
            entry.TypedCommand,
            entry.StartedTick,
            entry.CompletedTick,
            entry.StartedEventSequence,
            entry.CompletedEventSequence,
            entry.Accepted,
            entry.ErrorMessage,
            entry.ErrorCode,
            entry.RulesetVersion,
            entry.FaqVersion,
            entry.RuleInputs,
            entry.RulesAuditStatus,
            entry.Clock,
            entry.RankedPlayerElapsedTicks
        });
    }

    private static async Task InsertEventsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        MatchJournalEntry entry,
        CancellationToken cancellationToken)
    {
        const string sql = """
            insert into game_events (
                match_id, event_sequence, event_tick, event_order, event_type,
                ruleset_version, faq_version, rule_inputs, rules_audit_status, rules_evidence, payload
            )
            values (
                @match_id, @event_sequence, @event_tick, @event_order, @event_type,
                @ruleset_version, @faq_version, @rule_inputs, @rules_audit_status, @rules_evidence, @payload
            )
            on conflict (match_id, event_sequence) do nothing;
            """;

        for (var i = 0; i < entry.Events.Count; i++)
        {
            var gameEvent = entry.Events[i];
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("match_id", entry.RoomId);
            command.Parameters.AddWithValue("event_sequence", entry.StartedEventSequence + i + 1);
            command.Parameters.AddWithValue("event_tick", entry.CompletedTick);
            command.Parameters.AddWithValue("event_order", i);
            command.Parameters.AddWithValue("event_type", gameEvent.Kind);
            AddRulesetParameters(command, entry);
            AddJson(command, "payload", gameEvent);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task UpsertSnapshotsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        MatchJournalEntry entry,
        CancellationToken cancellationToken)
    {
        const string sql = """
            insert into snapshots (
                match_id, player_id, replay_player_id, snapshot_tick, last_event_sequence,
                ruleset_version, faq_version, rule_inputs, rules_audit_status, rules_evidence, payload
            )
            -- Keep a renamed seat under its current name: its old one may be the other seat's name by now.
            select @match_id, coalesce(renamed.player_id, @player_id), renamed.replay_player_id, @snapshot_tick, @last_event_sequence,
                @ruleset_version, @faq_version, @rule_inputs, @rules_audit_status, @rules_evidence, @payload
            from (select 1) step
            left join match_players renamed on renamed.match_id = @match_id and renamed.replay_player_id = @player_id
            on conflict (match_id, player_id, snapshot_tick) do update
            set last_event_sequence = excluded.last_event_sequence,
                ruleset_version = excluded.ruleset_version,
                faq_version = excluded.faq_version,
                rules_audit_status = excluded.rules_audit_status,
                rules_evidence = excluded.rules_evidence,
                payload = excluded.payload,
                created_at = now();
            """;

        await DeleteEarlierViewsAsync("snapshots", "snapshot_tick", entry.Snapshots.Keys, connection, transaction, entry, cancellationToken)
            .ConfigureAwait(false);
        foreach (var (playerId, snapshot) in entry.Snapshots)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("match_id", entry.RoomId);
            command.Parameters.AddWithValue("player_id", playerId);
            command.Parameters.AddWithValue("snapshot_tick", snapshot.Tick);
            command.Parameters.AddWithValue("last_event_sequence", entry.CompletedEventSequence);
            AddRulesetParameters(command, entry);
            AddJson(command, "payload", snapshot);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    // Recovery reads only each seat's last row, so a new step replaces what these seats had.
    // A renamed player's rows are found by the name the match was played under.
    private static async Task DeleteEarlierViewsAsync(string table, string tickColumn, IEnumerable<string> playerIds,
        NpgsqlConnection connection, NpgsqlTransaction transaction, MatchJournalEntry entry, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand($"""
            delete from {table}
            where match_id = @match_id and coalesce(replay_player_id, player_id) = any(@player_ids)
              and (last_event_sequence, {tickColumn}) <= (@last_event_sequence, @tick);
            """, connection, transaction);
        command.Parameters.AddWithValue("match_id", entry.RoomId);
        command.Parameters.AddWithValue("player_ids", playerIds.ToArray());
        command.Parameters.AddWithValue("last_event_sequence", entry.CompletedEventSequence);
        command.Parameters.AddWithValue("tick", entry.CompletedTick);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task UpsertStateSnapshotAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        MatchJournalEntry entry,
        CancellationToken cancellationToken)
    {
        const string sql = """
            insert into state_snapshots (
                match_id, state_tick, last_event_sequence,
                ruleset_version, faq_version, rule_inputs, rules_audit_status, rules_evidence, payload
            )
            values (
                @match_id, @state_tick, @last_event_sequence,
                @ruleset_version, @faq_version, @rule_inputs, @rules_audit_status, @rules_evidence, @payload
            )
            on conflict (match_id, state_tick, last_event_sequence) do update
            set ruleset_version = excluded.ruleset_version,
                faq_version = excluded.faq_version,
                rules_audit_status = excluded.rules_audit_status,
                rules_evidence = excluded.rules_evidence,
                payload = excluded.payload,
                created_at = now();
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("match_id", entry.RoomId);
        command.Parameters.AddWithValue("state_tick", entry.CompletedTick);
        command.Parameters.AddWithValue("last_event_sequence", entry.CompletedEventSequence);
        AddRulesetParameters(command, entry);
        AddJson(command, "payload", entry.AuthoritativeState);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task UpsertPromptsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        MatchJournalEntry entry,
        CancellationToken cancellationToken)
    {
        const string sql = """
            insert into action_prompts (
                match_id, player_id, replay_player_id, prompt_tick, last_event_sequence,
                ruleset_version, faq_version, rule_inputs, rules_audit_status, rules_evidence, payload
            )
            -- Keep a renamed seat under its current name: its old one may be the other seat's name by now.
            select @match_id, coalesce(renamed.player_id, @player_id), renamed.replay_player_id, @prompt_tick, @last_event_sequence,
                @ruleset_version, @faq_version, @rule_inputs, @rules_audit_status, @rules_evidence, @payload
            from (select 1) step
            left join match_players renamed on renamed.match_id = @match_id and renamed.replay_player_id = @player_id
            on conflict (match_id, player_id, prompt_tick) do update
            set last_event_sequence = excluded.last_event_sequence,
                ruleset_version = excluded.ruleset_version,
                faq_version = excluded.faq_version,
                rules_audit_status = excluded.rules_audit_status,
                rules_evidence = excluded.rules_evidence,
                payload = excluded.payload,
                created_at = now();
            """;

        await DeleteEarlierViewsAsync("action_prompts", "prompt_tick", entry.Prompts.Keys, connection, transaction, entry, cancellationToken)
            .ConfigureAwait(false);
        foreach (var (playerId, prompt) in entry.Prompts)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("match_id", entry.RoomId);
            command.Parameters.AddWithValue("player_id", playerId);
            command.Parameters.AddWithValue("prompt_tick", entry.CompletedTick);
            command.Parameters.AddWithValue("last_event_sequence", entry.CompletedEventSequence);
            AddRulesetParameters(command, entry);
            // Keep the original payment candidates and timeline fields as independent
            // recovery evidence. The five display projections need no journal copy.
            if (prompt.Inspection is null)
                AddJson(command, "payload", prompt);
            else
                AddJson(command, "payload", new
                {
                    rebuildDisplay = true,
                    prompt.PlayerId, prompt.Actionable, prompt.Reason, prompt.Actions,
                    prompt.PromptId, prompt.SnapshotTick, prompt.Candidates,
                    prompt.RewindCandidates, prompt.StopAtEveryWindow
                });
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static void AddRulesetParameters(NpgsqlCommand command, MatchJournalEntry entry)
    {
        command.Parameters.AddWithValue("rule_inputs", NpgsqlDbType.Jsonb, RuleInputsJson.Value);
        command.Parameters.AddWithValue("ruleset_version", entry.RulesetVersion);
        command.Parameters.AddWithValue("faq_version", entry.FaqVersion);
        command.Parameters.AddWithValue("rules_audit_status", entry.RulesAuditStatus);
        if (entry.RulesEvidence is { Count: > 0 } evidence)
            AddJson(command, "rules_evidence", evidence);
        else
            command.Parameters.AddWithValue("rules_evidence", NpgsqlDbType.Jsonb, EmptyEvidenceJson);
    }

    private static void AddJson<T>(NpgsqlCommand command, string name, T value)
    {
        // Npgsql accepts UTF-8 JSON directly. Avoid a large UTF-16 string per player view.
        command.Parameters.AddWithValue(name, NpgsqlDbType.Jsonb, JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions));
    }
}
