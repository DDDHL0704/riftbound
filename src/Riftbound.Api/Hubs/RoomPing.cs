using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Api.Hubs;

public sealed class RoomPing(TimeProvider timeProvider)
{
    private readonly RoomMessageWindow<PingReceiptDto> window = new(timeProvider);

    internal (PingReceiptDto Receipt, WsServerMessage? Message) Prepare(
        string roomId, string playerId, string clientPingId, string targetId, IMatchSession session)
    {
        if (string.IsNullOrWhiteSpace(clientPingId))
            return (new PingReceiptDto(false, null, ErrorCodes.InvalidPayload, "缺少标记编号。"), null);

        return window.Prepare<WsServerMessage>(roomId, playerId, clientPingId, rateLimited =>
        {
            if (rateLimited)
                return (new PingReceiptDto(false, null, ErrorCodes.PingRateLimited, "标记太快了，请稍后再试。"), null);
            if (session.TickForPublicPingTarget(targetId) is not { } tick)
                return (new PingReceiptDto(false, null, ErrorCodes.InvalidTarget, "无法标记该目标。"), null);

            var ping = new PingMessageDto(Guid.NewGuid().ToString("N"), playerId, targetId, timeProvider.GetUtcNow());
            var receipt = new PingReceiptDto(true, ping.PingId, null, null);
            return (receipt, new WsServerMessage(MessageType.TABLE_PING, roomId, playerId, tick, ping));
        });
    }
}
