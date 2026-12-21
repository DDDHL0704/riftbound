using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Api.Hubs;

public sealed partial class GameHub
{
    private bool IsSpectating => spectators?.IsWatching(Context.ConnectionId) == true;

    private bool HasPlayerSeat => Context.Items.ContainsKey(JoinedRoomItemKey);

    private SpectatorSubscriptions? SpectatorEntries(string viewer) =>
        AccountHandle == viewer && !HasPlayerSeat && playerConnections?.IsLobbyConnection(Context.ConnectionId, viewer) == true
            ? spectators : null;

    // SignalR binds two arguments even for an unlocked room. The same write-only password
    // input as JoinRoomWithOptions keeps the secret out of both wire responses and logs.
    public Task<SpectatorResultDto<SpectatorFrameDto>> JoinSpectator(string roomId, JoinRoomOptionsDto? options) =>
        SpectatorFrameAsync((service, viewer) =>
            service.JoinAsync(Context.ConnectionId, viewer, roomId, options?.ReadPassword(), Context.ConnectionAborted));

    public Task<SpectatorResultDto<SpectatorFrameDto>> SyncSpectator(string watchId) =>
        SpectatorFrameAsync((service, viewer) =>
            service.SyncAsync(Context.ConnectionId, viewer, watchId, Context.ConnectionAborted));

    public SpectatorResultDto<SpectatorLeftDto> LeaveSpectator(string watchId)
    {
        if (AccountHandle is null) return new(null, new(ErrorCodes.AccountRequired, "需要注册账号。"));
        if (string.IsNullOrWhiteSpace(watchId)) return new(null, new(ErrorCodes.InvalidPayload, "请提供订阅号。"));
        spectators?.Leave(Context.ConnectionId, watchId);
        return new(new(watchId, true), null);
    }

    private async Task<SpectatorResultDto<SpectatorFrameDto>> SpectatorFrameAsync(
        Func<SpectatorSubscriptions, string, Task<SpectatorFrameDto>> read)
    {
        try
        {
            var viewer = RequireViewer();
            if (spectators is null) return new(null, new(ErrorCodes.SpectatingUnsupported, "暂不支持观战。"));
            return new(await read(spectators, viewer), null);
        }
        catch (MatchSessionException ex) { return new(null, new(ex.Code, ex.Message)); }
        catch (ArgumentException) { return new(null, new(ErrorCodes.InvalidPayload, "无效的观战请求。")); }
    }

    private string RequireViewer()
    {
        if (AccountHandle is not { } handle)
            throw new MatchSessionException(ErrorCodes.AccountRequired, "需要注册账号。");
        if (HasPlayerSeat)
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
