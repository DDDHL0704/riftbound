using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Api.Hubs;

public sealed partial class GameHub
{
    private bool IsSpectating => spectators?.IsWatching(Context.ConnectionId) == true;

    // Keep these internal until the first frame and live updates can be sent together.
    internal Task<SpectatorWatch> SubscribeSpectatorAsync(string roomId, string? password = null) =>
        spectators!.JoinAsync(Context.ConnectionId, RequireViewer(), roomId, password, Context.ConnectionAborted);

    internal Task<SpectatorWatch> RecheckSpectatorAsync(string watchId) =>
        spectators!.SyncAsync(Context.ConnectionId, RequireViewer(), watchId, Context.ConnectionAborted);

    internal void UnsubscribeSpectator(string watchId) => spectators?.Leave(Context.ConnectionId, watchId);

    private string RequireViewer()
    {
        if (AccountHandle is not { } handle)
            throw new MatchSessionException(ErrorCodes.AccountRequired, "需要注册账号。");
        if (Context.Items.ContainsKey(JoinedRoomItemKey))
            throw new MatchSessionException(ErrorCodes.PlayerInMatch, "请先离开当前席位。");
        return handle;
    }

    private async Task SendSpectatorCountAsync(IMatchSession room)
    {
        if (spectators is null) return;
        try { await Clients.Caller.SpectatorCountChanged(spectators.Count(room)); }
        catch (Exception ex)
        {
            logger?.LogWarning("Could not send spectator count in room {RoomId} ({ErrorType})",
                room.RoomId, ex.GetType().Name);
        }
    }
}
