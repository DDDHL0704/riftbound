using Npgsql;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public sealed class PostgresAdminAuditStore(NpgsqlDataSource dataSource) : IAdminAuditStore
{
    public async ValueTask RecordAsync(string action, string actor, string target, string reason,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await RecordAsync(connection, null, action, actor, target, reason, cancellationToken).ConfigureAwait(false);
    }

    internal static async ValueTask RecordAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction,
        string action, string actor, string target, string reason, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            insert into anti_cheat_admin_audit (action, actor, target, reason)
            values (@action, @actor, @target, @reason);
            """, connection, transaction);
        command.Parameters.AddWithValue("action", action);
        command.Parameters.AddWithValue("actor", actor);
        command.Parameters.AddWithValue("target", target);
        command.Parameters.AddWithValue("reason", reason);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<IReadOnlyList<AdminAuditEntry>> ListAsync(int limit, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            select id, action, actor, target, reason, created_at
            from anti_cheat_admin_audit order by id desc limit @limit;
            """);
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 500));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var entries = new List<AdminAuditEntry>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            entries.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetString(4), reader.GetFieldValue<DateTimeOffset>(5)));
        return entries;
    }
}
