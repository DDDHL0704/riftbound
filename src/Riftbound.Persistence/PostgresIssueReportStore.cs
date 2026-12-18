using Npgsql;
using NpgsqlTypes;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public sealed class PostgresIssueReportStore(NpgsqlDataSource dataSource) : IIssueReportStore
{
    private const string ReportColumns = "id, room_id, reporter, event_sequence, prompt_json::text, text, "
        + "client_version, created_at, resolved, resolved_by, resolution";
    private const string ReportSummaryColumns = "id, room_id, reporter, event_sequence, text, "
        + "client_version, created_at, resolved, resolved_by, resolution";

    public async ValueTask<IssueReportSubmission> AddAsync(
        string? roomId,
        string reporter,
        long? eventSequence,
        string? promptJson,
        string text,
        string clientVersion,
        string clientReportId,
        DateTimeOffset rateLimitSince,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // Room removal takes this same lock before deciding whether to keep its journal.
        if (roomId is not null)
        {
            await using var roomGuard = new NpgsqlCommand(
                "select pg_advisory_xact_lock(hashtextextended(@room, 1))", connection, transaction);
            roomGuard.Parameters.AddWithValue("room", roomId);
            await roomGuard.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Serialize a reporter's duplicate and hourly-limit checks with their insert.
        await using (var guard = new NpgsqlCommand(
            "select pg_advisory_xact_lock(hashtextextended(@reporter, 0))", connection, transaction))
        {
            guard.Parameters.AddWithValue("reporter", reporter);
            await guard.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        var existing = await FindByClientIdAsync(connection, transaction, reporter, clientReportId, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new(existing, false);
        }

        if (roomId is not null)
        {
            await using var roomStatus = new NpgsqlCommand("""
                select exists (
                    select 1 from matches m
                    where m.match_id = @room and m.status <> 'FINISHED'
                      and not exists (select 1 from development_removed_rooms removed where removed.room_id = m.match_id)
                      and not exists (select 1 from match_results result where result.match_id = m.match_id)
                )
                """, connection, transaction);
            roomStatus.Parameters.AddWithValue("room", roomId);
            if (await roomStatus.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not true)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new(null, false);
            }
        }

        await using (var count = new NpgsqlCommand(
            "select count(*) from issue_reports where reporter=@reporter and created_at>=@since", connection, transaction))
        {
            count.Parameters.AddWithValue("reporter", reporter);
            count.Parameters.AddWithValue("since", rateLimitSince);
            if (Convert.ToInt32(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) >= 10)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new(null, true);
            }
        }

        const string sql = "insert into issue_reports(room_id,reporter,event_sequence,prompt_json,text,client_version,client_report_id) "
            + "values(@room,@reporter,@sequence,@prompt,@text,@version,@client) "
            + "returning id,created_at,resolved,resolved_by,resolution";
        await using var insert = new NpgsqlCommand(sql, connection, transaction);
        insert.Parameters.AddWithValue("room", NpgsqlDbType.Text, (object?)roomId ?? DBNull.Value);
        insert.Parameters.AddWithValue("reporter", reporter);
        insert.Parameters.AddWithValue("sequence", NpgsqlDbType.Bigint, (object?)eventSequence ?? DBNull.Value);
        insert.Parameters.AddWithValue("prompt", NpgsqlDbType.Jsonb, (object?)promptJson ?? DBNull.Value);
        insert.Parameters.AddWithValue("text", text);
        insert.Parameters.AddWithValue("version", clientVersion);
        insert.Parameters.AddWithValue("client", clientReportId);
        await using var reader = await insert.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var report = new IssueReportRecord(
            reader.GetInt64(0), roomId, reporter, eventSequence, promptJson, text, clientVersion,
            reader.GetFieldValue<DateTimeOffset>(1), reader.GetBoolean(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4));
        await reader.DisposeAsync().ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new(report, false);
    }

    public async ValueTask<IReadOnlyList<IssueReportRecord>> ListAsync(bool onlyOpen, int page, int pageSize, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var safePageSize = Math.Clamp(pageSize, 1, 100);
        var filter = onlyOpen ? "where not resolved" : "";
        var sql = $"""
            select {ReportSummaryColumns} from issue_reports {filter}
            order by created_at desc, id desc limit @limit offset @offset
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("limit", safePageSize);
        command.Parameters.AddWithValue("offset", (long)Math.Max(0, page) * safePageSize);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var reports = new List<IssueReportRecord>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) reports.Add(ReadSummary(reader));
        return reports;
    }

    public async ValueTask<IssueReportRecord?> GetAsync(long id, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var sql = $"select {ReportColumns} from issue_reports where id=@id";
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Read(reader) : null;
    }

    public async ValueTask<IssueReportRecord?> FindByClientIdAsync(
        string reporter, string clientReportId, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var sql = $"select {ReportColumns} from issue_reports where reporter=@reporter and client_report_id=@client";
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("reporter", reporter);
        command.Parameters.AddWithValue("client", clientReportId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Read(reader) : null;
    }

    public async ValueTask<bool> ResolveAsync(long id, string resolvedBy, string resolution,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "update issue_reports set resolved=true,resolved_by=@by,resolution=@resolution where id=@id", connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("by", resolvedBy);
        command.Parameters.AddWithValue("resolution", resolution);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    public async ValueTask<int> CountRecentAsync(string reporter, DateTimeOffset since, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "select count(*) from issue_reports where reporter=@reporter and created_at>=@since", connection);
        command.Parameters.AddWithValue("reporter", reporter);
        command.Parameters.AddWithValue("since", since);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    private static async ValueTask<IssueReportRecord?> FindByClientIdAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string reporter,
        string clientReportId,
        CancellationToken cancellationToken)
    {
        var sql = $"select {ReportColumns} from issue_reports where reporter=@reporter and client_report_id=@client";
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("reporter", reporter);
        command.Parameters.AddWithValue("client", clientReportId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Read(reader) : null;
    }

    private static IssueReportRecord ReadSummary(NpgsqlDataReader reader) => new(
        reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetInt64(3), null,
        reader.GetString(4), reader.GetString(5), reader.GetFieldValue<DateTimeOffset>(6), reader.GetBoolean(7),
        reader.IsDBNull(8) ? null : reader.GetString(8), reader.IsDBNull(9) ? null : reader.GetString(9));

    private static IssueReportRecord Read(NpgsqlDataReader reader) => new(
        reader.GetInt64(0),
        reader.IsDBNull(1) ? null : reader.GetString(1),
        reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetInt64(3),
        reader.IsDBNull(4) ? null : reader.GetString(4),
        reader.GetString(5),
        reader.GetString(6),
        reader.GetFieldValue<DateTimeOffset>(7),
        reader.GetBoolean(8),
        reader.IsDBNull(9) ? null : reader.GetString(9),
        reader.IsDBNull(10) ? null : reader.GetString(10));
}
