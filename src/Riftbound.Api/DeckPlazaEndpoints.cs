using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Api;

public static class DeckPlazaEndpoints
{
    public static async Task<IResult> ListAsync(string? sort, [FromQuery(Name = "legend")] string[] legend,
        string? limit, string? cursor, IDeckPlazaStore plaza, CancellationToken cancellationToken)
    {
        var order = sort switch
        {
            null or "new" => DeckPlazaSort.New,
            "used" => DeckPlazaSort.Used,
            "winrate" => DeckPlazaSort.WinRate,
            _ => (DeckPlazaSort?)null
        };
        if (order is null) return Invalid("sort 须为 new、used 或 winrate。");

        var count = 20;
        if (limit is not null && (!int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count < 1))
            return Invalid("limit 必须是正整数。");
        count = Math.Min(count, 50);

        DeckPlazaCursor? after = null;
        if (cursor is not null)
        {
            if (!DeckPlazaCursor.TryDecode(cursor, order.Value, out var decoded)) return Invalid("分页游标无效。");
            after = decoded;
        }

        if (Array.Exists(legend, card => string.IsNullOrWhiteSpace(card) || card.Contains('\0')))
            return Invalid("传奇卡号无效。");
        var cards = legend.Select(card => card.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        var rows = await plaza.ListPlazaAsync(new(order.Value, cards, count + 1, after), cancellationToken);
        return Results.Ok(new DeckPlazaPageDto(rows.Take(count).Select(row => row.Summary).ToArray(),
            rows.Count > count ? rows[count - 1].Cursor.Encode(order.Value) : null));
    }

    public static async Task<IResult> GetAsync(string id, IDeckPlazaStore plaza, CancellationToken cancellationToken)
    {
        if (!DeckPlazaRules.TryReadId(id, out var number)) return Invalid("发布编号无效。");
        var detail = await plaza.FindPublishedDeckAsync(number, cancellationToken);
        return detail is null
            ? Results.NotFound(new ErrorDto(ErrorCodes.DeckNotFound, "找不到这套已发布卡组。"))
            : Results.Ok(detail);
    }

    private static IResult Invalid(string message) => Results.BadRequest(new ErrorDto(ErrorCodes.InvalidPayload, message));
}
