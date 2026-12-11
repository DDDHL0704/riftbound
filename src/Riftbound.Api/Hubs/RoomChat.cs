using System.Globalization;
using Riftbound.Contracts;

namespace Riftbound.Api.Hubs;

public sealed class RoomChat(TimeProvider timeProvider)
{
    private readonly RoomMessageWindow<ChatReceiptDto> window = new(timeProvider);

    internal (ChatReceiptDto Receipt, ChatMessageDto? Message, int Length) Prepare(
        string roomId, string playerId, string clientMessageId, string text)
    {
        if (string.IsNullOrWhiteSpace(clientMessageId))
            return (Reject(ErrorCodes.InvalidPayload, "缺少消息编号。"), null, 0);

        var length = 0;
        var (receipt, message) = window.Prepare<ChatMessageDto>(roomId, playerId, clientMessageId, rateLimited =>
        {
            var cleaned = Clean(text);
            length = new StringInfo(cleaned).LengthInTextElements;
            if (length is < 1 or > 40)
                return (Reject(ErrorCodes.InvalidPayload, "消息须为 1 到 40 个字。"), null);
            if (rateLimited)
                return (Reject(ErrorCodes.ChatRateLimited, "发得太快了，请稍后再试。"), null);

            var chat = new ChatMessageDto(Guid.NewGuid().ToString("N"), playerId, cleaned, timeProvider.GetUtcNow());
            return (new ChatReceiptDto(true, chat.MessageId, null, null), chat);
        });
        return (receipt, message, length);
    }

    internal static string Clean(string? text) =>
        text is null ? string.Empty : string.Concat(text.Where(character => !char.IsControl(character))).Trim();

    private static ChatReceiptDto Reject(string code, string message) => new(false, null, code, message);
}
