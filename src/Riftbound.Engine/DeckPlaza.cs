using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public interface IDeckPlazaStore
{
    ValueTask<PublishedDeckReceiptDto?> FindPublicationAsync(string author, string clientId, CancellationToken cancellationToken);
    ValueTask<PublishDeckResultDto> PublishAsync(DeckPublication publication, CancellationToken cancellationToken);
    ValueTask<DeckWithdrawal> WithdrawAsync(long id, string actor, bool isAdmin, CancellationToken cancellationToken);
    ValueTask<IReadOnlyList<DeckPlazaRow>> ListPlazaAsync(DeckPlazaQuery query, CancellationToken cancellationToken);
    ValueTask<PublishedDeckDetailDto?> FindPublishedDeckAsync(long id, CancellationToken cancellationToken);
}

public sealed record DeckPublication(string Author, string ClientId, string Title, string Description,
    MatchmakingDeckDto Deck, string Fingerprint, string[] MainColors, DateTimeOffset PublishedAtUtc);

public enum DeckWithdrawal { Missing, Forbidden, Withdrawn }

public enum DeckPlazaSort { New, Used, WinRate }

public sealed record DeckPlazaQuery(DeckPlazaSort Sort, string[] Legends, int Limit, DeckPlazaCursor? After, string? Author = null);

public readonly record struct DeckPlazaCursor(decimal Score, DateTimeOffset PublishedAtUtc, long Id)
    : IComparable<DeckPlazaCursor>
{
    public int CompareTo(DeckPlazaCursor other)
    {
        var score = Score.CompareTo(other.Score);
        if (score != 0) return score;
        var time = PublishedAtUtc.CompareTo(other.PublishedAtUtc);
        return time != 0 ? time : Id.CompareTo(other.Id);
    }

    public string Encode(DeckPlazaSort sort) => FormattableString.Invariant(
        $"{(int)sort}:{Score}:{PublishedAtUtc.ToUnixTimeMilliseconds()}:{Id}");

    public static bool TryDecode(string cursor, DeckPlazaSort sort, out DeckPlazaCursor value)
    {
        value = default;
        if (cursor.Length > 100 || cursor.Split(':') is not [var mode, var score, var time, var id]
            || mode != ((int)sort).ToString(CultureInfo.InvariantCulture)
            || !decimal.TryParse(score, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out var scoreValue)
            || scoreValue is < -1 or > int.MaxValue
            || !long.TryParse(time, CultureInfo.InvariantCulture, out var unixMs)
            || unixMs < DateTimeOffset.MinValue.ToUnixTimeMilliseconds()
            || unixMs > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()
            || !DeckPlazaRules.TryReadId(id, out var numericId))
            return false;
        value = new(scoreValue, DateTimeOffset.FromUnixTimeMilliseconds(unixMs), numericId);
        return true;
    }
}

public sealed record DeckPlazaRow(PublishedDeckSummaryDto Summary, DeckPlazaCursor Cursor);

public static class DeckPlazaRules
{
    public const int HourlyPublicationLimit = 10;
    public const int MinimumWinRateMatches = 10;
    public const int WinRateSortPrecision = 18;

    private static readonly ConditionalWeakTable<OfficialCardCatalog, IReadOnlyDictionary<string, string[]>> CardIdentities = new();

    public static string Id(long id) => id.ToString(CultureInfo.InvariantCulture);

    public static bool TryReadId(string? value, out long id) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;

    public static PublishedDeckSummaryDto Summary(long id, string title, string author, string legendCardNo,
        IReadOnlyList<string> mainColors, int matches, int wins, DateTimeOffset publishedAtUtc) =>
        new(Id(id), title, author, legendCardNo, mainColors, matches, wins,
            matches >= MinimumWinRateMatches ? (double)wins / matches : null, publishedAtUtc);

    public static decimal SortScore(DeckPlazaSort sort, int matches, int wins) => sort switch
    {
        DeckPlazaSort.Used => matches,
        DeckPlazaSort.WinRate when matches >= MinimumWinRateMatches =>
            decimal.Round((decimal)wins / matches, WinRateSortPrecision, MidpointRounding.AwayFromZero),
        DeckPlazaSort.WinRate => -1,
        _ => 0
    };

    public static string Fingerprint(MatchmakingDeckDto deck, OfficialCardCatalog catalog)
    {
        var identities = CardIdentities.GetValue(catalog, static cards => cards.Cards
            .GroupBy(card => card.CardNo, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group =>
            {
                var card = group.First();
                return new[] { card.CardName.Trim(), card.SubTitle.Trim() };
            }, StringComparer.Ordinal));

        // Each zone is a multiset. Printing, input order and the author's metadata do not affect identity.
        string Identity(string cardNo) => JsonSerializer.Serialize(
            identities.GetValueOrDefault(cardNo) ?? [cardNo]);
        string[] Zone(IReadOnlyList<string>? cards) => (cards ?? []).Select(Identity).Order(StringComparer.Ordinal).ToArray();

        string[][] contents =
        [
            [Identity(deck.LegendCardNo)], [Identity(deck.ChampionCardNo)],
            Zone(deck.Battlefields), Zone(deck.RuneDeck), Zone(deck.MainDeck), Zone(deck.Sideboard), Zone(deck.AdditionalLegendCardNos)
        ];
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(contents)));
    }

    public static async ValueTask<IReadOnlyList<DeckUsage>> CountedDecksAsync(MatchResultRecord result,
        CancellationToken cancellationToken)
    {
        if (result.DecksBySeat is not { Count: > 0 } decks || result.Mode is not (MatchModes.Quick or MatchModes.Ranked))
            return [];

        var catalog = await OfficialCardCatalog.LoadRuntimeAsync(cancellationToken).ConfigureAwait(false);
        // Count one appearance per seat. A mirror contributes two appearances and at most one win.
        return result.Players.Where(player => decks.ContainsKey(player.Seat))
            .GroupBy(player => Fingerprint(decks[player.Seat], catalog), StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new DeckUsage(group.Key, group.Count(), group.Count(player => player.Won)))
            .ToArray();
    }

    public static PublishDeckResultDto RateLimited() =>
        new(false, ErrorCode: ErrorCodes.RateLimited, Message: "每小时最多发布 10 套卡组。");
}

public sealed record DeckUsage(string Fingerprint, int Matches, int Wins);
