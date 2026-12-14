using System.Globalization;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public static class MatchModes
{
    public const string Ranked = "ranked";
    public const string Quick = "quick";
    public const string Friend = "friend";
    public const string Sealed = "sealed";
}

public static class LadderRules
{
    public const int StartingRating = 1000;
    public const string StandingOrderSql = "s.rating desc, s.reached_order, s.player_id collate \"C\"";
    public const string StandingTiePrecedesSql =
        "(r.reached_order < s.reached_order or (r.reached_order = s.reached_order and r.player_id collate \"C\" < s.player_id collate \"C\"))";
    private static readonly TimeSpan BeijingOffset = TimeSpan.FromHours(8);

    public static IOrderedEnumerable<LadderStanding> OrderStandings(IEnumerable<LadderStanding> standings) =>
        standings.OrderByDescending(standing => standing.Rating)
            .ThenBy(standing => standing.ReachedOrder)
            .ThenBy(standing => standing.PlayerId, StringComparer.Ordinal);

    public static LadderSeasonDto SeasonAt(DateTimeOffset instant)
    {
        var local = instant.ToOffset(BeijingOffset);
        var start = new DateTimeOffset(local.Year, local.Month, 1, 0, 0, 0, BeijingOffset);
        return new(start.ToString("yyyy-MM", CultureInfo.InvariantCulture), start.AddMonths(1).ToUniversalTime());
    }

    public static LadderSeasonWindow? GetSeasonWindow(string season)
    {
        if (!DateOnly.TryParseExact(season + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var month) || month == DateOnly.MinValue || month == new DateOnly(9999, 12, 1))
            return null;

        // Beijing midnight is 16:00 UTC on the previous day. The end belongs to the next season.
        var start = new DateTimeOffset(month.Year, month.Month, 1, 0, 0, 0, BeijingOffset);
        return new(season, start.ToUniversalTime(), start.AddMonths(1).ToUniversalTime());
    }

    public static int StartingRatingFor(string season, string previousSeason, int previousRating)
    {
        var month = DateOnly.ParseExact(previousSeason + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var target = DateOnly.ParseExact(season + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
        // Every missed month applies the same reset, without materializing empty seasons.
        for (; month < target && previousRating != StartingRating; month = month.AddMonths(1))
            previousRating = (int)(((long)StartingRating + previousRating) / 2);
        return previousRating;
    }

    public static int EloDelta(int rating, int opponentRating, double score)
    {
        var expected = 1 / (1 + Math.Pow(10, ((double)opponentRating - rating) / 400));
        return (int)Math.Round(32 * (score - expected), MidpointRounding.AwayFromZero);
    }

    public static string Tier(int rating, int? rank) => rating switch
    {
        >= 1450 when rank is >= 1 and <= 3 => "王者",
        >= 1450 => "大师",
        >= 1300 => "钻石",
        >= 1200 => "铂金",
        >= 1100 => "黄金",
        >= 1000 => "白银",
        >= 900 => "青铜",
        _ => "黑铁"
    };

    public static RatingChangeDto Change(MatchResultRecord result, LadderStanding before, LadderStanding after) =>
        new(result.RoomId, after.PlayerId, before.Rating, after.Rating, after.Rating - before.Rating,
            Tier(before.Rating, before.Rank), Tier(after.Rating, after.Rank), after.Season);
}

public sealed record LadderSeasonWindow(string Id, DateTimeOffset StartUtc, DateTimeOffset EndUtc);

public sealed record LadderStanding(string Season, string PlayerId, int Rating, int Games = 0, int Wins = 0,
    int Losses = 0, long ReachedOrder = 0, int? Rank = null, string? AvatarCardNo = null)
{
    public LadderStanding Apply(int delta, bool? won, long order) => this with
    {
        Rating = Rating + delta,
        Games = Games + 1,
        Wins = Wins + (won == true ? 1 : 0),
        Losses = Losses + (won == false ? 1 : 0),
        ReachedOrder = Games == 0 || delta != 0 ? order : ReachedOrder
    };

    public LadderEntryDto ToEntry() =>
        new(Rank!.Value, PlayerId, Rating, LadderRules.Tier(Rating, Rank), Wins, Losses, AvatarCardNo);
}

public interface ILadderStore
{
    // Closed season standings remain queryable by season, including their final rank and tier.
    ValueTask<LadderStanding> GetStandingAsync(string season, string playerId, CancellationToken cancellationToken);
    ValueTask<IReadOnlyDictionary<string, LadderStanding>> GetStandingsAsync(
        string season, IReadOnlyList<string> playerIds, CancellationToken cancellationToken);
    ValueTask<LadderDto> GetLadderAsync(LadderSeasonDto season, int limit, string? playerId, CancellationToken cancellationToken);
    ValueTask SetAvatarAsync(string playerId, string? cardNo, CancellationToken cancellationToken);
    ValueTask<string?> GetLatestRankedOpponentAsync(string playerId, CancellationToken cancellationToken) =>
        ValueTask.FromResult<string?>(null);

    async ValueTask<bool> TrySetAccountAvatarAsync(string playerId, string? cardNo, string accountKey,
        PlayerIdentityService identity, CancellationToken cancellationToken)
    {
        if (!await identity.IsRegisteredAsync(playerId, cancellationToken).ConfigureAwait(false)
            || !await identity.VerifyAsync(playerId, accountKey, cancellationToken).ConfigureAwait(false))
            return false;
        await SetAvatarAsync(playerId, cardNo, cancellationToken).ConfigureAwait(false);
        return true;
    }
    ValueTask RenamePlayerAsync(string oldPlayerId, string newPlayerId, CancellationToken cancellationToken) => ValueTask.CompletedTask;
}
