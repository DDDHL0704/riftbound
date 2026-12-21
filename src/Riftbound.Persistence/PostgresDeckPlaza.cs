using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public sealed partial class PostgresMatchResultStore : IDeckPlazaStore
{
    private const string PlazaColumns = """
        p.id, p.title, p.account_handle, p.legend_card_no, p.main_colors,
        coalesce(u.matches, 0) as matches, coalesce(u.wins, 0) as wins, p.published_at
        """;

    public async ValueTask<PublishedDeckReceiptDto?> FindPublicationAsync(string author, string clientId,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await FindPublicationAsync(connection, null, author, clientId, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<PublishDeckResultDto> PublishAsync(DeckPublication publication, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        // Serialize the receipt and rate check across API processes as well as during a rename.
        await using (var owner = new NpgsqlCommand("""
            select handle from player_identity where handle = @author and is_registered for no key update
            """, connection, transaction))
        {
            owner.Parameters.AddWithValue("author", publication.Author);
            if (await owner.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is null)
                return new(false, ErrorCode: ErrorCodes.AccountRequired, Message: "需要注册账号。");
        }

        var existing = await FindPublicationAsync(connection, transaction, publication.Author, publication.ClientId,
            cancellationToken).ConfigureAwait(false);
        if (existing is not null) return new(true, existing);

        await using (var rate = new NpgsqlCommand("""
            select count(*) from published_decks where account_handle = @author and published_at > @window_start
            """, connection, transaction))
        {
            rate.Parameters.AddWithValue("author", publication.Author);
            rate.Parameters.AddWithValue("window_start", publication.PublishedAtUtc.AddHours(-1));
            if ((long)(await rate.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))! >= DeckPlazaRules.HourlyPublicationLimit)
                return DeckPlazaRules.RateLimited();
        }

        await using var insert = new NpgsqlCommand("""
            insert into published_decks (account_handle, client_id, title, description, legend_card_no, main_colors,
                fingerprint, deck, published_at)
            values (@author, @client, @title, @description, @legend, @colors, @fingerprint, @deck, @published_at)
            returning id
            """, connection, transaction);
        insert.Parameters.AddWithValue("author", publication.Author);
        insert.Parameters.AddWithValue("client", publication.ClientId);
        insert.Parameters.AddWithValue("title", publication.Title);
        insert.Parameters.AddWithValue("description", publication.Description);
        insert.Parameters.AddWithValue("legend", publication.Deck.LegendCardNo);
        insert.Parameters.AddWithValue("colors", publication.MainColors);
        insert.Parameters.AddWithValue("fingerprint", publication.Fingerprint);
        insert.Parameters.Add("deck", NpgsqlDbType.Jsonb).Value = JsonSerializer.Serialize(publication.Deck, RatingJson);
        insert.Parameters.AddWithValue("published_at", publication.PublishedAtUtc);
        var id = (long)(await insert.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new(true, new(DeckPlazaRules.Id(id), publication.PublishedAtUtc));
    }

    private static async Task<PublishedDeckReceiptDto?> FindPublicationAsync(NpgsqlConnection connection,
        NpgsqlTransaction? transaction, string author, string clientId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            select id, published_at from published_decks where account_handle = @author and client_id = @client
            """, connection, transaction);
        command.Parameters.AddWithValue("author", author);
        command.Parameters.AddWithValue("client", clientId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new(DeckPlazaRules.Id(reader.GetInt64(0)), reader.GetFieldValue<DateTimeOffset>(1)) : null;
    }

    public async ValueTask<DeckWithdrawal> WithdrawAsync(long id, string actor, bool isAdmin, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            with withdrawn as (
                update published_decks set withdrawn = true
                where id = @id and not withdrawn and (account_handle = @actor or @admin)
                returning id
            )
            select case when exists (select 1 from withdrawn) then 1
                when exists (select 1 from published_decks where id = @id and not withdrawn and account_handle <> @actor)
                    and not @admin then 2 else 0 end
            """);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("actor", actor);
        command.Parameters.AddWithValue("admin", isAdmin);
        return (int)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))! switch
        {
            1 => DeckWithdrawal.Withdrawn,
            2 => DeckWithdrawal.Forbidden,
            _ => DeckWithdrawal.Missing
        };
    }

    public async ValueTask<IReadOnlyList<DeckPlazaRow>> ListPlazaAsync(DeckPlazaQuery query, CancellationToken cancellationToken)
    {
        var score = query.Sort switch
        {
            DeckPlazaSort.Used => "coalesce(u.matches, 0)::numeric",
            DeckPlazaSort.WinRate => $"""
                case when u.matches >= {DeckPlazaRules.MinimumWinRateMatches}
                    then div(2 * u.wins::numeric * 1000000000000000000 + u.matches, 2 * u.matches::numeric)
                        * 0.000000000000000001::numeric
                    else -1::numeric end
                """,
            _ => "0::numeric"
        };
        var authorFilter = query.Author is null ? "" : "and p.account_handle = @author";
        var legendFilter = query.Legends.Length == 0 ? "" : "and p.legend_card_no = any(@legends)";
        var after = query.After is null ? "" : query.Sort == DeckPlazaSort.New
            ? "where (published_at, id) < (@after_time, @after_id)"
            : "where (score, published_at, id) < (@after_score, @after_time, @after_id)";
        var order = query.Sort == DeckPlazaSort.New ? "published_at desc, id desc" : "score desc, published_at desc, id desc";
        await using var command = dataSource.CreateCommand($"""
            select * from (
                select {PlazaColumns}, {score} as score
                from published_decks p left join deck_usage u using (fingerprint)
                where not p.withdrawn {authorFilter} {legendFilter}
            ) plaza
            {after}
            order by {order}
            limit @limit
            """);
        command.Parameters.AddWithValue("limit", query.Limit);
        if (query.Author is not null) command.Parameters.AddWithValue("author", query.Author);
        if (query.Legends.Length != 0) command.Parameters.AddWithValue("legends", query.Legends);
        if (query.After is { } cursor)
        {
            command.Parameters.AddWithValue("after_time", cursor.PublishedAtUtc);
            command.Parameters.AddWithValue("after_id", cursor.Id);
            if (query.Sort != DeckPlazaSort.New) command.Parameters.AddWithValue("after_score", cursor.Score);
        }

        var rows = new List<DeckPlazaRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var summary = ReadPlazaSummary(reader);
            rows.Add(new(summary, new(reader.GetDecimal(8), summary.PublishedAtUtc, reader.GetInt64(0))));
        }
        return rows;
    }

    public async ValueTask<PublishedDeckDetailDto?> FindPublishedDeckAsync(long id, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand($"""
            select {PlazaColumns}, p.description, p.deck
            from published_decks p left join deck_usage u using (fingerprint)
            where p.id = @id and not p.withdrawn
            """);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new(ReadPlazaSummary(reader), reader.GetString(8),
                JsonSerializer.Deserialize<MatchmakingDeckDto>(reader.GetString(9), RatingJson)!) : null;
    }

    private static PublishedDeckSummaryDto ReadPlazaSummary(NpgsqlDataReader reader) =>
        DeckPlazaRules.Summary(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
            reader.GetFieldValue<string[]>(4), reader.GetInt32(5), reader.GetInt32(6), reader.GetFieldValue<DateTimeOffset>(7));

    private static async Task AddDeckUsageAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        MatchResultRecord result, CancellationToken cancellationToken)
    {
        foreach (var deck in await DeckPlazaRules.CountedDecksAsync(result, cancellationToken).ConfigureAwait(false))
        {
            await using var command = new NpgsqlCommand("""
                insert into deck_usage (fingerprint, matches, wins) values (@fingerprint, @matches, @wins)
                on conflict (fingerprint) do update
                    set matches = deck_usage.matches + excluded.matches, wins = deck_usage.wins + excluded.wins
                """, connection, transaction);
            command.Parameters.AddWithValue("fingerprint", deck.Fingerprint);
            command.Parameters.AddWithValue("matches", deck.Matches);
            command.Parameters.AddWithValue("wins", deck.Wins);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
