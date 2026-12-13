using System.Data;
using Npgsql;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public sealed partial class PostgresMatchResultStore
{
    public async ValueTask<LadderStanding> GetStandingAsync(string season, string playerId, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await FindStandingAsync(connection, null, season, playerId, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<LadderDto> GetLadderAsync(LadderSeasonDto season, int limit, string? playerId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            select s.player_id, s.rating, s.wins, s.losses, a.card_no
            from ladder_standings s
            left join player_avatars a using (player_id)
            where s.season_id = @season
            order by s.rating desc, s.reached_order
            limit @limit;
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        // The page and the caller's rank must reflect the same set of committed results.
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("season", season.Id);
        command.Parameters.AddWithValue("limit", limit);
        var entries = new List<LadderEntryDto>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var rank = entries.Count + 1;
                var rating = reader.GetInt32(1);
                entries.Add(new(rank, reader.GetString(0), rating, LadderRules.Tier(rating, rank),
                    reader.GetInt32(2), reader.GetInt32(3), NullableText(reader, 4)));
            }
        }
        var me = entries.FirstOrDefault(entry => entry.PlayerId == playerId);
        if (me is null && playerId is not null)
        {
            var standing = await FindStandingAsync(connection, transaction, season.Id, playerId, cancellationToken)
                .ConfigureAwait(false);
            if (standing.Rank is not null) me = standing.ToEntry();
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new(season, entries, me);
    }

    public async ValueTask SetAvatarAsync(string playerId, string? cardNo, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await WriteAvatarAsync(connection, null, playerId, cardNo, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> TrySetAccountAvatarAsync(string playerId, string? cardNo, string accountKey,
        PlayerIdentityService identity, CancellationToken cancellationToken)
    {
        if (!PlayerIdentityService.HasValidKey(accountKey)) return false;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        // Read the current credential under the row lock. Rename and credential changes must wait for the write.
        await using (var owner = new NpgsqlCommand("""
            select key_hash from player_identity
            where handle=@player and is_registered is true and not banned
            for share
            """, connection, transaction))
        {
            owner.Parameters.AddWithValue("player", playerId);
            var currentKeyHash = await owner.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
            if (currentKeyHash != PlayerKeyHasher.Hash(accountKey.Trim())) return false;
        }
        await WriteAvatarAsync(connection, transaction, playerId, cardNo, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static async Task WriteAvatarAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction,
        string playerId, string? cardNo, CancellationToken cancellationToken)
    {
        const string upsert = """
            insert into player_avatars (player_id, card_no) values (@player, @card)
            on conflict (player_id) do update set card_no = excluded.card_no;
            """;
        await using var command = new NpgsqlCommand(cardNo is null ?
            "delete from player_avatars where player_id = @player" : upsert, connection, transaction);
        command.Parameters.AddWithValue("player", playerId);
        if (cardNo is not null) command.Parameters.AddWithValue("card", cardNo);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<LadderStanding> FindStandingAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction,
        string season, string playerId, CancellationToken cancellationToken) =>
        (await FindStandingsAsync(connection, transaction, season, [playerId], cancellationToken).ConfigureAwait(false))[playerId];

    public async ValueTask<IReadOnlyDictionary<string, LadderStanding>> GetStandingsAsync(
        string season, IReadOnlyList<string> playerIds, CancellationToken cancellationToken)
    {
        if (playerIds.Count == 0) return new Dictionary<string, LadderStanding>();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await FindStandingsAsync(connection, null, season, playerIds.ToArray(), cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyDictionary<string, LadderStanding>> FindStandingsAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction,
        string season, string[] playerIds, CancellationToken cancellationToken)
    {
        const string sql = """
            select s.season_id, s.rating, s.games, s.wins, s.losses, s.reached_order, a.card_no,
                   case when s.season_id = @season then 1 +
                       (select count(*)::int from ladder_standings r where r.season_id = @season and r.rating > s.rating) +
                       (select count(*)::int from ladder_standings r where r.season_id = @season
                            and r.rating = s.rating and r.reached_order < s.reached_order) end, p.player_id
            from unnest(@players) as p(player_id)
            left join lateral (
                select season_id, rating, games, wins, losses, reached_order
                from ladder_standings
                where player_id = p.player_id and season_id <= @season
                order by season_id desc limit 1
            ) s on true
            left join player_avatars a using (player_id);
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("season", season);
        command.Parameters.AddWithValue("players", playerIds);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var standings = new Dictionary<string, LadderStanding>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var playerId = reader.GetString(8);
            var rowSeason = NullableText(reader, 0);
            var avatar = NullableText(reader, 6);
            if (rowSeason == season)
            {
                standings[playerId] = new(season, playerId, reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3),
                    reader.GetInt32(4), reader.GetInt64(5), reader.GetInt32(7), avatar);
            }
            else
            {
                var rating = rowSeason is null ? LadderRules.StartingRating :
                    LadderRules.StartingRatingFor(season, rowSeason, reader.GetInt32(1));
                standings[playerId] = new(season, playerId, rating, AvatarCardNo: avatar);
            }
        }
        return standings;
    }

    private static async Task<MatchResultRecord> SettleRankedAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        MatchResultRecord result, CancellationToken cancellationToken)
    {
        MatchResultRecords.RequireRankedPlayers(result);
        // Both players and the leaderboard rank must be evaluated against one ordering of
        // settlements, including when two API processes finish different rooms at once.
        await using (var gate = new NpgsqlCommand("select pg_advisory_xact_lock(146800651, 1)", connection, transaction))
            await gate.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        var season = LadderRules.SeasonAt(result.FinishedAtUtc).Id;
        var players = result.Players.OrderBy(player => player.PlayerId, StringComparer.Ordinal).ToArray();
        var first = await FindStandingAsync(connection, transaction, season, players[0].PlayerId, cancellationToken).ConfigureAwait(false);
        var second = await FindStandingAsync(connection, transaction, season, players[1].PlayerId, cancellationToken).ConfigureAwait(false);
        var won = result.WinnerPlayerId is null ? (bool?)null : result.WinnerPlayerId == first.PlayerId;
        var delta = LadderRules.EloDelta(first.Rating, second.Rating, won is null ? 0.5 : won.Value ? 1 : 0);
        await SaveStandingAsync(connection, transaction, first.Apply(delta, won, 0), cancellationToken).ConfigureAwait(false);
        await SaveStandingAsync(connection, transaction, second.Apply(-delta, !won, 0), cancellationToken).ConfigureAwait(false);

        for (var i = 0; i < players.Length; i++)
        {
            var before = i == 0 ? first : second;
            var after = await FindStandingAsync(connection, transaction, season, before.PlayerId, cancellationToken).ConfigureAwait(false);
            players[i] = players[i] with { RatingChange = LadderRules.Change(result, before, after) };
        }
        return result with { Players = players };
    }

    private static async Task SaveStandingAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        LadderStanding standing, CancellationToken cancellationToken)
    {
        const string sql = """
            insert into ladder_standings (season_id, player_id, rating, games, wins, losses, reached_order)
            values (@season, @player, @rating, @games, @wins, @losses, nextval('ladder_reached_order'))
            on conflict (season_id, player_id) do update
            set rating = excluded.rating, games = excluded.games, wins = excluded.wins, losses = excluded.losses,
                reached_order = case when ladder_standings.rating = excluded.rating
                    then ladder_standings.reached_order else excluded.reached_order end;
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("season", standing.Season);
        command.Parameters.AddWithValue("player", standing.PlayerId);
        command.Parameters.AddWithValue("rating", standing.Rating);
        command.Parameters.AddWithValue("games", standing.Games);
        command.Parameters.AddWithValue("wins", standing.Wins);
        command.Parameters.AddWithValue("losses", standing.Losses);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
