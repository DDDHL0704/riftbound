using System.Data.Common;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;

namespace Riftbound.Api;

public sealed class MatchHistoryEndpoints(PlayerIdentityService identity, AccountOperations accounts,
    IPlayerHistoryStore history, MatchReplayReader replays, ILogger<MatchHistoryEndpoints> logger)
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/players/{handle}/history", HistoryAsync);
        app.MapGet("/matches/{roomId}/replay", DirectoryAsync);
        app.MapGet("/matches/{roomId}/replay/games/{gameNumber}/frames", FramesAsync);
    }

    private Task<IResult> HistoryAsync(string handle, string? limit, string? cursor, string? mode, string? result,
        HttpContext context, CancellationToken cancellationToken) =>
        WithViewerAsync(context, cancellationToken, async viewer =>
        {
            var player = PlayerIdentityService.NormalizeHandle(handle);
            if (player.Length == 0 || player.Contains('\0')) return Invalid("玩家登录名无效。");
            if (!Number(limit, 20, 1, 50, out var count)) return Invalid("limit 须为 1～50。");
            if (mode is not (null or "" or MatchModes.Ranked or MatchModes.Quick or MatchModes.Friend
                or MatchModes.Sealed or MatchModes.Practice or MatchModes.Tournament or PlayerHistoryQuery.Draft))
                return Invalid("对局模式无效。");
            if (result is not (null or "" or "win" or "loss")) return Invalid("胜负筛选无效。");
            PlayerHistoryCursor? before = null;
            if (!string.IsNullOrEmpty(cursor) && (before = Decode(cursor)) is null)
                return Invalid("分页游标无效。");

            var own = viewer == player;
            var query = new PlayerHistoryQuery(player, count, before, string.IsNullOrEmpty(mode) ? null : mode,
                string.IsNullOrEmpty(result) ? null : result == "win", own);
            var page = await history.ReadHistoryAsync(query, cancellationToken);
            var items = page.Items.Select(row => PlayerProfileEndpoints.ToDto(row.Result, player) with
            {
                ReplayAvailable = own && row.ReplayAvailable,
                Settings = own ? row.Result.Settings : null
            }).ToArray();
            return Results.Ok(new PlayerHistoryDto(items, page.Next is null ? null : Encode(page.Next), page.Total));
        });

    private Task<IResult> DirectoryAsync(string roomId, HttpContext context, CancellationToken cancellationToken) =>
        WithViewerAsync(context, cancellationToken, async viewer =>
        {
            if (context.Request.Query.Count != 0) return Invalid("回放目录不接受查询参数。");
            return Reply(context, await replays.DirectoryAsync(roomId, viewer, cancellationToken));
        });

    private Task<IResult> FramesAsync(string roomId, string gameNumber, string? replayId, string? from, string? limit,
        HttpContext context, CancellationToken cancellationToken) =>
        WithViewerAsync(context, cancellationToken, async viewer =>
        {
            if (context.Request.Query.Keys.Any(key => key is not ("replayId" or "from" or "limit"))
                || string.IsNullOrWhiteSpace(replayId) || !Number(gameNumber, 0, 1, int.MaxValue, out var game)
                || !Number(from, 0, 0, int.MaxValue, out var start) || !Number(limit, 4, 1, 8, out var count))
                return Invalid("请提供有效的回放编号、局号和帧范围。");
            return Reply(context, await replays.PageAsync(roomId, viewer, replayId, game, start, count, cancellationToken));
        });

    private async Task<IResult> WithViewerAsync(HttpContext context, CancellationToken cancellationToken,
        Func<string, Task<IResult>> read)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        var headers = context.Request.Headers;
        if (!headers.TryGetValue("X-Player-Handle", out var encoded) || encoded.Count != 1
            || !AuthenticationHeaderValue.TryParse(headers.Authorization, out var auth)
            || !auth.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase)
            || !PlayerIdentityService.HasValidKey(auth.Parameter))
            return SignInRequired();

        // Profile paths name the subject, never the viewer. Keep a rename or handle
        // reassignment from crossing the interval between verification and seat lookup.
        var viewer = PlayerIdentityService.NormalizeHandle(Uri.UnescapeDataString(encoded[0]!));
        if (viewer.Length == 0 || viewer.Contains('\0')) return SignInRequired();
        try
        {
            using var lease = accounts.TryBeginHistory(viewer);
            if (lease is null) return Busy(context);
            if (!await identity.VerifyAsync(viewer, auth.Parameter, cancellationToken)) return SignInRequired();
            return await read(viewer);
        }
        catch (Exception error) when (error is DbException or TimeoutException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            logger.LogWarning("Match history storage unavailable for {Endpoint}", context.GetEndpoint()?.DisplayName);
            return Busy(context);
        }
    }

    private static IResult Reply<T>(HttpContext context, ReplayReadResult<T> result) where T : class
    {
        if (result.Value is not null) return Results.Ok(result.Value);
        var status = result.ErrorCode switch
        {
            ErrorCodes.InvalidPayload => 400,
            ErrorCodes.AuthenticationRequired => 401,
            "REPLAY_VIEW_FORBIDDEN" => 403,
            ErrorCodes.MatchNotFound => 404,
            "REPLAY_EXPIRED" => 410,
            ErrorCodes.RateLimited => 429,
            ErrorCodes.ServerBusy => 503,
            _ => 409
        };
        if (result.RetryAfterSeconds is { } retry)
            context.Response.Headers.RetryAfter = retry.ToString(CultureInfo.InvariantCulture);
        return Results.Json(new
        {
            code = result.ErrorCode, result.Message, result.GameNumber, result.FrameIndex, result.RetryAfterSeconds
        }, statusCode: status);
    }

    private static IResult Busy(HttpContext context) => Reply(context,
        new ReplayReadResult<ReplayPage>(null, ErrorCodes.ServerBusy, "服务器繁忙，请稍后重试。", 2));

    private static IResult Invalid(string message) => Results.BadRequest(new ErrorDto(ErrorCodes.InvalidPayload, message));
    private static IResult SignInRequired() => Results.Json(new ErrorDto(ErrorCodes.AuthenticationRequired, "请先登录。"),
        statusCode: StatusCodes.Status401Unauthorized);

    private static bool Number(string? text, int fallback, int min, int max, out int value)
    {
        value = fallback;
        return (text is null || int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value))
            && value >= min && value <= max;
    }

    private static string Encode(PlayerHistoryCursor cursor) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(
        FormattableString.Invariant($"{cursor.FinishedAtUtc.UtcTicks}|{cursor.RoomId}")));

    private static PlayerHistoryCursor? Decode(string cursor)
    {
        if (cursor.Length > 1024) return null;
        string value;
        try { value = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(cursor)); }
        catch (FormatException) { return null; }
        var split = value.IndexOf('|');
        if (split <= 0 || split == value.Length - 1 || value.Contains('\0')
            || !long.TryParse(value.AsSpan(0, split), NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks > DateTimeOffset.MaxValue.Ticks) return null;
        return new(new DateTimeOffset(ticks, TimeSpan.Zero), value[(split + 1)..]);
    }
}
