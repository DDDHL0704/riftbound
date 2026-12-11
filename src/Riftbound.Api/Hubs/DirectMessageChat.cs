using System.Globalization;
using Riftbound.Contracts;

namespace Riftbound.Api.Hubs;

public sealed class DirectMessageChat(TimeProvider clock)
{
    private readonly RoomMessageWindow<ChatReceiptDto> window = new(clock);

    internal (ChatReceiptDto Receipt, bool IsRetry) Prepare(string from, string to, string clientMessageId, string text)
    {
        if (string.IsNullOrWhiteSpace(clientMessageId))
            return (new(false, null, ErrorCodes.InvalidPayload, "缺少消息编号。"), false);

        var (receipt, message) = window.Prepare<LobbyChatMessageDto>("direct", from, to, clientMessageId, limited =>
        {
            var cleaned = RoomChat.Clean(text);
            if (new StringInfo(cleaned).LengthInTextElements is < 1 or > 40)
                return (new(false, null, ErrorCodes.InvalidPayload, "消息须为 1 到 40 个字。"), null);
            if (limited)
                return (new(false, null, ErrorCodes.ChatRateLimited, "发得太快了，请稍后再试。"), null);
            return (new(true, clientMessageId, null, null), new LobbyChatMessageDto(clientMessageId, from, cleaned, clock.GetUtcNow()));
        });
        return (receipt, message is null && receipt.Accepted);
    }
}
