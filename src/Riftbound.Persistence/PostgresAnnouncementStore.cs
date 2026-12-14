using Npgsql;
using NpgsqlTypes;
using Riftbound.Contracts;

namespace Riftbound.Persistence;

public sealed class PostgresAnnouncementStore(NpgsqlDataSource dataSource) : IAnnouncementStore
{
    public async ValueTask<AnnouncementDto?> FindPostAsync(string clientId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "select id, text, created_at, expires_at from announcements where client_id = @client_id;");
        command.Parameters.AddWithValue("client_id", clientId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadAnnouncement(reader) : null;
    }

    public async ValueTask<AnnouncementDto> PostAsync(string clientId, string text, DateTimeOffset createdAtUtc,
        DateTimeOffset? expiresAtUtc, CancellationToken cancellationToken)
    {
        // The conflict handler returns the original post even when concurrent retries race with its insert.
        const string sql = """
            insert into announcements (client_id, text, created_at, expires_at)
            values (@client_id, @text, @created_at, @expires_at)
            on conflict (client_id) do update set client_id = excluded.client_id
            returning id, text, created_at, expires_at;
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("client_id", clientId);
        command.Parameters.AddWithValue("text", text);
        command.Parameters.AddWithValue("created_at", createdAtUtc);
        command.Parameters.AddWithValue("expires_at", NpgsqlDbType.TimestampTz, (object?)expiresAtUtc ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return ReadAnnouncement(reader);
    }

    public async ValueTask<IReadOnlyList<AnnouncementDto>> ListAllAsync(CancellationToken cancellationToken)
    {
        const string sql = """
            select id, text, created_at, expires_at from announcements
            where not deleted order by created_at desc, id desc;
            """;
        await using var command = dataSource.CreateCommand(sql);
        return await ListAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<IReadOnlyList<AnnouncementDto>> ListPublicAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        const string sql = """
            select id, text, created_at, expires_at from announcements
            where not deleted and (expires_at is null or expires_at > @now)
            order by created_at desc, id desc limit 3;
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("now", now);
        return await ListAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DeleteAsync(long id, CancellationToken cancellationToken)
    {
        // Keep the post receipt so a delayed retry cannot bring back a deleted announcement.
        await using var command = dataSource.CreateCommand(
            "update announcements set deleted = true where id = @id and not deleted;");
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<AnnouncementDto>> ListAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var results = new List<AnnouncementDto>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            results.Add(ReadAnnouncement(reader));
        return results;
    }

    private static AnnouncementDto ReadAnnouncement(NpgsqlDataReader reader) =>
        new(reader.GetInt64(0), reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2).ToUnixTimeMilliseconds(),
            reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3).ToUnixTimeMilliseconds());
}
