using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class InMemoryMatchResultStore
{
    private readonly object ladderGate = new();
    private readonly Dictionary<(string Season, string PlayerId), LadderStanding> standings = new();
    private readonly Dictionary<string, string> avatars = new(StringComparer.Ordinal);
    private long reachedOrder;

    public ValueTask<LadderStanding> GetStandingAsync(string season, string playerId, CancellationToken cancellationToken)
    {
        lock (ladderGate)
            return ValueTask.FromResult(FindStanding(season, playerId));
    }

    public ValueTask<PlayerProfileDataRecord> GetPlayerProfileDataAsync(string season, string playerId,
        IMatchResultStore matchResults, CancellationToken cancellationToken)
    {
        lock (ladderGate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var window = LadderRules.GetSeasonWindow(season)!;
            var games = PlayerResults(playerId).Where(result => !result.Voided)
                .OrderByDescending(result => result.FinishedAtUtc).ThenBy(result => result.RoomId, StringComparer.Ordinal)
                .Select(result => (Result: result, Me: result.Players.Single(p => p.PlayerId == playerId))).ToArray();
            var modes = games.GroupBy(game => game.Result.Mode ?? "", StringComparer.Ordinal)
                .Select(group => new PlayerModeStatsDto(group.Key, group.Count(), group.Count(game => game.Me.Won))).ToArray();
            PlayerStreakDto? streak = null;
            if (games.Length > 0 && games[0].Result.WinnerPlayerId is not null)
            {
                var won = games[0].Me.Won;
                streak = new(won, games.TakeWhile(game => game.Result.WinnerPlayerId is not null && game.Me.Won == won).Count());
            }
            var ranked = games.Reverse().Where(game => game.Result.Mode == MatchModes.Ranked
                    && game.Me.RatingChange?.Season == season)
                .Select(game => (game.Result.FinishedAtUtc, game.Me.RatingChange!.After, game.Me.RatingChange.Delta)).ToArray();
            return ValueTask.FromResult(PlayerProfileDataRecord.From(FindStanding(season, playerId), window, modes, streak, ranked));
        }
    }

    public ValueTask<IReadOnlyDictionary<string, LadderStanding>> GetStandingsAsync(
        string season, IReadOnlyList<string> playerIds, CancellationToken cancellationToken)
    {
        lock (ladderGate)
        {
            var ranked = RankedStandings(season).ToDictionary(standing => standing.PlayerId, StringComparer.Ordinal);
            return ValueTask.FromResult<IReadOnlyDictionary<string, LadderStanding>>(
                playerIds.ToDictionary(player => player,
                    player => ranked.GetValueOrDefault(player) ?? FindStanding(season, player), StringComparer.Ordinal));
        }
    }

    public ValueTask<LadderDto> GetLadderAsync(
        LadderSeasonDto season, int limit, string? playerId, CancellationToken cancellationToken)
    {
        lock (ladderGate)
        {
            var entries = RankedStandings(season.Id).Take(limit).Select(standing => standing.ToEntry()).ToArray();
            var me = playerId is null ? null : FindStanding(season.Id, playerId);
            return ValueTask.FromResult(new LadderDto(season, entries, me?.Rank is null ? null : me.ToEntry()));
        }
    }

    public ValueTask SetAvatarAsync(string playerId, string? cardNo, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (ladderGate)
        {
            if (cardNo is null) avatars.Remove(playerId);
            else avatars[playerId] = cardNo;
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<string?> GetLatestRankedOpponentAsync(string playerId, CancellationToken cancellationToken)
    {
        var result = resultsByRoom.Values.Where(result => result.Mode == MatchModes.Ranked && !result.Voided
                && result.Players.Any(player => player.PlayerId == playerId))
            .OrderByDescending(result => result.FinishedAtUtc).ThenByDescending(result => result.RoomId, StringComparer.Ordinal)
            .FirstOrDefault();
        return ValueTask.FromResult(result?.Players.FirstOrDefault(player => player.PlayerId != playerId)?.PlayerId);
    }

    private IEnumerable<LadderStanding> RankedStandings(string season) =>
        LadderRules.OrderStandings(standings.Values.Where(standing =>
                standing.Season == season && standing.Games > 0))
            .Select((standing, index) => standing with
            {
                Rank = index + 1,
                AvatarCardNo = avatars.GetValueOrDefault(standing.PlayerId)
            });

    private LadderStanding FindStanding(string season, string playerId)
    {
        if (standings.ContainsKey((season, playerId)))
            return RankedStandings(season).FirstOrDefault(standing => standing.PlayerId == playerId)
                ?? standings[(season, playerId)] with { Rank = null, AvatarCardNo = avatars.GetValueOrDefault(playerId) };

        var previous = standings.Values.Where(standing =>
                standing.PlayerId == playerId && string.CompareOrdinal(standing.Season, season) < 0)
            .MaxBy(standing => standing.Season, StringComparer.Ordinal);
        var rating = previous is null ? LadderRules.StartingRating :
            LadderRules.StartingRatingFor(season, previous.Season, previous.Rating);
        return new(season, playerId, rating, AvatarCardNo: avatars.GetValueOrDefault(playerId));
    }

    private MatchResultRecord SettleRanked(MatchResultRecord result)
    {
        MatchResultRecords.RequireRankedPlayers(result);
        var season = LadderRules.SeasonAt(result.FinishedAtUtc).Id;
        var players = result.Players.OrderBy(player => player.PlayerId, StringComparer.Ordinal).ToArray();
        var first = FindStanding(season, players[0].PlayerId);
        var second = FindStanding(season, players[1].PlayerId);
        var won = result.WinnerPlayerId is null ? (bool?)null : result.WinnerPlayerId == first.PlayerId;
        var sameDayMatches = resultsByRoom.Values.Count(existing =>
            existing.Mode == MatchModes.Ranked && !existing.Voided
            && existing.FinishedAtUtc.ToOffset(TimeSpan.FromHours(8)).Date == result.FinishedAtUtc.ToOffset(TimeSpan.FromHours(8)).Date
            && existing.Players.Any(player => player.PlayerId == first.PlayerId)
            && existing.Players.Any(player => player.PlayerId == second.PlayerId));
        var suppressed = sameDayMatches >= 3;
        var delta = suppressed ? 0 : LadderRules.EloDelta(first.Rating, second.Rating, won is null ? 0.5 : won.Value ? 1 : 0);
        standings[(season, first.PlayerId)] = first.Apply(delta, won, ++reachedOrder);
        standings[(season, second.PlayerId)] = second.Apply(-delta, !won, ++reachedOrder);
        return result with
        {
            RatingSuppressedReason = suppressed ? "DAILY_OPPONENT_LIMIT" : null,
            Players = result.Players.Select(player =>
            {
                var before = player.PlayerId == first.PlayerId ? first : second;
                var change = LadderRules.Change(result, before, FindStanding(season, player.PlayerId));
                return player with { RatingChange = suppressed ? change with { Delta = 0, SuppressedReason = "DAILY_OPPONENT_LIMIT" } : change };
            }).ToArray()
        };
    }
}
