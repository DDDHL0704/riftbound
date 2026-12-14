using Npgsql;
using NpgsqlTypes;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public sealed class PostgresAccountDeckStore(NpgsqlDataSource dataSource) : IAccountDeckStore
{
    public async ValueTask<DeckDto?> FindAsync(string accountHandle, string deckId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            select deck_id, name, legend_card_no, champion_card_no, battlefields, rune_deck,
                   main_deck, sideboard, additional_legend_card_nos, updated_at
            from account_decks where account_handle=@account and deck_id=@id;
            """);
        command.Parameters.AddWithValue("account", Normalize(accountHandle));
        command.Parameters.AddWithValue("id", deckId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadDeck(reader) : null;
    }

    public async ValueTask<IReadOnlyList<DeckDto>> ListAsync(string accountHandle, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand("""
            select deck_id, name, legend_card_no, champion_card_no, battlefields, rune_deck,
                   main_deck, sideboard, additional_legend_card_nos, updated_at
            from account_decks where account_handle=@account
            order by updated_at desc, deck_id;
            """, connection);
        command.Parameters.AddWithValue("account", Normalize(accountHandle));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var result = new List<DeckDto>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) result.Add(ReadDeck(reader));
        return result;
    }

    public async ValueTask<SaveDecksResultDto> SaveAsync(string accountHandle, IReadOnlyList<DeckDto> incoming,
        DateTimeOffset updatedAtUtc, CancellationToken cancellationToken)
    {
        if (incoming.Count > DeckLimits.MaximumBatchSize)
            return new(false, [], ErrorCodes.DeckBatchLimit, "一次最多保存 100 套卡组。");
        var account = Normalize(accountHandle);
        var unique = incoming.GroupBy(deck => deck.Id, StringComparer.Ordinal).Select(group => group.Last()).ToArray();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (var lockCommand = new NpgsqlCommand("select pg_advisory_xact_lock(hashtextextended(@account, 0))", connection, transaction))
        {
            lockCommand.Parameters.AddWithValue("account", account);
            await lockCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await using (var countCommand = new NpgsqlCommand("""
            select count(*)::int from account_decks where account_handle=@account
            and deck_id <> all(@incoming);
            """, connection, transaction))
        {
            countCommand.Parameters.AddWithValue("account", account);
            countCommand.Parameters.Add("incoming", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = unique.Select(deck => deck.Id).ToArray();
            var existingOtherCount = (int)(await countCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? 0);
            if (existingOtherCount + unique.Length > DeckLimits.MaximumDecksPerAccount)
                return new(false, [], ErrorCodes.DeckLimit, "卡组数量已达到上限。");
        }
        var rows = unique.Select(deck => deck with
        {
            UpdatedAtUtc = deck.UpdatedAtUtc == default ? updatedAtUtc : deck.UpdatedAtUtc
        }).ToArray();
        await using (var saveCommand = new NpgsqlCommand("""
            with incoming as (
                select * from jsonb_to_recordset(@decks) as row_data(
                    "Id" text, "Name" text, "LegendCardNo" text, "ChampionCardNo" text,
                    "Battlefields" text[], "RuneDeck" text[], "MainDeck" text[], "Sideboard" text[],
                    "AdditionalLegendCardNos" text[], "UpdatedAtUtc" timestamptz)
            )
            insert into account_decks(account_handle, deck_id, name, legend_card_no, champion_card_no,
                battlefields, rune_deck, main_deck, sideboard, additional_legend_card_nos, updated_at)
            select @account, "Id", "Name", "LegendCardNo", "ChampionCardNo", "Battlefields", "RuneDeck",
                "MainDeck", "Sideboard", "AdditionalLegendCardNos", "UpdatedAtUtc"
            from incoming
            on conflict(account_handle,deck_id) do update set name=excluded.name,
                legend_card_no=excluded.legend_card_no, champion_card_no=excluded.champion_card_no,
                battlefields=excluded.battlefields, rune_deck=excluded.rune_deck,
                main_deck=excluded.main_deck, sideboard=excluded.sideboard,
                additional_legend_card_nos=excluded.additional_legend_card_nos, updated_at=excluded.updated_at
            where account_decks.name is distinct from excluded.name
               or account_decks.legend_card_no is distinct from excluded.legend_card_no
               or account_decks.champion_card_no is distinct from excluded.champion_card_no
               or account_decks.battlefields is distinct from excluded.battlefields
               or account_decks.rune_deck is distinct from excluded.rune_deck
               or account_decks.main_deck is distinct from excluded.main_deck
               or account_decks.sideboard is distinct from excluded.sideboard
               or account_decks.additional_legend_card_nos is distinct from excluded.additional_legend_card_nos;
            """, connection, transaction))
        {
            saveCommand.Parameters.AddWithValue("account", account);
            saveCommand.Parameters.Add("decks", NpgsqlDbType.Jsonb).Value = System.Text.Json.JsonSerializer.Serialize(rows);
            await saveCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        var result = await ListAsync(connection, transaction, account, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new(true, result);
    }

    public async ValueTask<DeleteDeckResultDto> DeleteAsync(string accountHandle, string deckId, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand("delete from account_decks where account_handle=@account and deck_id=@id", connection);
        command.Parameters.AddWithValue("account", Normalize(accountHandle));
        var id = deckId?.Trim() ?? string.Empty;
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return new(true, id);
    }

    private static DeckDto ReadDeck(NpgsqlDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
        reader.GetFieldValue<string[]>(4), reader.GetFieldValue<string[]>(5), reader.GetFieldValue<string[]>(6),
        reader.GetFieldValue<string[]>(7), reader.IsDBNull(8) ? null : reader.GetFieldValue<string[]>(8),
        reader.GetFieldValue<DateTimeOffset>(9));

    private static async Task<IReadOnlyList<DeckDto>> ListAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string account, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            select deck_id, name, legend_card_no, champion_card_no, battlefields, rune_deck,
                   main_deck, sideboard, additional_legend_card_nos, updated_at
            from account_decks where account_handle=@account
            order by updated_at desc, deck_id;
            """, connection, transaction);
        command.Parameters.AddWithValue("account", account);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var result = new List<DeckDto>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) result.Add(ReadDeck(reader));
        return result;
    }

    private static string Normalize(string handle) => PlayerIdentityService.NormalizeHandle(handle);
}
