using System.Data.Common;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.SignalR;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Api;

// Live subscriptions recheck both players after a committed change, outside the account and lobby locks.
public delegate Task RecheckFriendSpectators(string handle);

public sealed class PlayerPrivacyEndpoints(PlayerIdentityService identity, AccountOperations operations,
    SocialLobby lobby, IHubContext<GameHub, IGameClient> hub, IEnumerable<RecheckFriendSpectators> spectators,
    ILogger<PlayerPrivacyEndpoints> logger)
{
    public Task<IResult> GetAsync(string handle, HttpRequest request, CancellationToken cancellationToken) =>
        ExecuteAsync(handle, request, null, cancellationToken);

    public Task<IResult> PutAsync(string handle, PlayerPrivacyUpdateDto update, HttpRequest request, CancellationToken cancellationToken) =>
        ExecuteAsync(handle, request, update, cancellationToken);

    private async Task<IResult> ExecuteAsync(string handle, HttpRequest request, PlayerPrivacyUpdateDto? update,
        CancellationToken cancellationToken)
    {
        request.HttpContext.Response.Headers.CacheControl = "no-store";
        handle = PlayerIdentityService.NormalizeHandle(handle);
        if (handle.Length == 0 || !AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var auth)
            || !string.Equals(auth.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            || !PlayerIdentityService.HasValidKey(auth.Parameter))
            return AccountRequired();

        PlayerPrivacyDto? saved;
        using (var operation = await operations.BeginAsync(cancellationToken, handle))
        {
            try
            {
                if (!await identity.VerifyAsync(handle, auth.Parameter, cancellationToken)) return AccountRequired();
                if (update is null)
                {
                    var current = await identity.GetPrivacyAsync(handle, cancellationToken);
                    return current is null ? AccountRequired() : Results.Ok(current);
                }
                if (update is { FriendsMaySpectate: null, InvitesFrom: null, ShowInOnlineList: null }
                    || update.InvitesFrom is not (null or InvitePolicies.All or InvitePolicies.Friends))
                    return Results.BadRequest(new ErrorDto(ErrorCodes.InvalidPayload, "请提供有效的隐私设置。"));

                // Once a write starts, a closed tab must not leave a committed change out of the lobby.
                saved = await identity.UpdatePrivacyAsync(handle, update, CancellationToken.None);
                if (saved is null) return AccountRequired();
            }
            catch (Exception exception) when (exception is DbException or TimeoutException)
            {
                logger.LogWarning("Privacy storage unavailable for {PlayerId}", handle);
                return Results.Json(new ErrorDto(ErrorCodes.ServerBusy, "隐私设置暂时不可用，请稍后重试。"),
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            try
            {
                await using var pushes = new PushBatch(lobby);
                try
                {
                    await lobby.ApplyPrivacyAsync(handle, saved, hub.Clients, pushes);
                    var group = SocialLobby.AccountGroup(handle);
                    pushes.Add(group, () => hub.Clients.Group(group).PrivacyChanged(saved));
                }
                finally { operation.Dispose(); }
            }
            catch (Exception exception)
            {
                // A failed client notification must not skip the server-side permission recheck.
                logger.LogWarning(exception, "Could not publish saved privacy settings for {PlayerId}", handle);
            }
        }

        if (update.FriendsMaySpectate.HasValue)
            foreach (var recheck in spectators) await recheck(handle);
        return Results.Ok(saved);
    }

    private static IResult AccountRequired() => Results.Json(new ErrorDto(ErrorCodes.AccountRequired, "请登录本人注册账号。"),
        statusCode: StatusCodes.Status401Unauthorized);
}
