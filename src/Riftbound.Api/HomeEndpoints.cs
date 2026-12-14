using Microsoft.AspNetCore.Mvc;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;

namespace Riftbound.Api;

public static class HomeEndpoints
{
    public static async Task<LobbySummaryDto> GetSummaryAsync(
        SocialLobby lobby, IMatchSessionRegistry sessions, CancellationToken cancellationToken)
    {
        // Read the registry count before taking the lobby lock. ActiveCount already excludes finished rooms.
        var activeMatches = sessions.ActiveCount;
        using var entry = await lobby.EnterAsync(cancellationToken);
        return new(lobby.OnlineCount, activeMatches);
    }

    public static async Task<IResult> GetLegendsAsync(
        string? season, ILegendStatsStore stats, TimeProvider clock, CancellationToken cancellationToken)
    {
        var window = LadderRules.GetSeasonWindow(season ?? LadderRules.SeasonAt(clock.GetUtcNow()).Id);
        if (window is null) return InvalidSeason();
        return Results.Ok(await stats.GetLegendStatsAsync(window, cancellationToken));
    }

    public static async Task<IResult> GetLegendMatchesAsync(
        string? season, [FromQuery(Name = "card")] string[] cards, string? limit, ILegendStatsStore stats,
        TimeProvider clock, CancellationToken cancellationToken)
    {
        var window = LadderRules.GetSeasonWindow(season ?? LadderRules.SeasonAt(clock.GetUtcNow()).Id);
        if (window is null) return InvalidSeason();
        if (cards.Length == 0 || Array.Exists(cards, card => string.IsNullOrWhiteSpace(card) || card.Contains('\0')))
            return Results.BadRequest(new ErrorDto(ErrorCodes.InvalidPayload, "请提供传奇卡号。"));

        var count = 20;
        if (limit is not null && (!int.TryParse(limit, out count) || count < 1))
            return Results.BadRequest(new ErrorDto(ErrorCodes.InvalidPayload, "limit 必须是正整数。"));

        return Results.Ok(await stats.ListLegendMatchesAsync(window, cards, Math.Min(count, 50), cancellationToken));
    }

    public static async Task<IReadOnlyList<AnnouncementDto>> GetAnnouncementsAsync(
        IAnnouncementStore announcements, TimeProvider clock, CancellationToken cancellationToken) =>
        await announcements.ListPublicAsync(clock.GetUtcNow(), cancellationToken);

    private static IResult InvalidSeason() =>
        Results.BadRequest(new ErrorDto(ErrorCodes.InvalidPayload, "赛季必须使用 yyyy-MM 格式。"));
}
