using System.Globalization;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Api.Hubs;

public sealed class DirectMessageChat(TimeProvider clock)
{
    private readonly RoomMessageWindow<DirectMessageReceiptDto> window = new(clock);

    internal async Task<(DirectMessageReceiptDto Receipt, DirectMessageDto? Message)> SendAsync(
        ISocialStore store, string from, string to, string clientMessageId, string text, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(clientMessageId))
            return (new(false, null, ErrorCodes.InvalidPayload, "缺少消息编号。"), null);

        DirectMessageReceiptDto? rejection = null;
        Action? release = null;
        DirectMessageWriteResult result;
        try
        {
            result = await store.SendDirectMessageAsync(from, to, clientMessageId, PrepareText, clock.GetUtcNow(), cancellationToken);
        }
        catch
        {
            release?.Invoke();
            throw;
        }

        if (result.MessageId is { } messageId) return (new(true, messageId, null, null), result.Message);
        if (result.NotFriends) return (new(false, null, ErrorCodes.NotFriends, "只能给好友发送私聊。"), null);
        return (rejection!, null);

        string? PrepareText()
        {
            var (receipt, cleaned, undo) = window.Reserve<string>(to, from, clientMessageId, limited =>
            {
                var message = RoomChat.Clean(text);
                if (new StringInfo(message).LengthInTextElements is < 1 or > 40)
                    return (new(false, null, ErrorCodes.InvalidPayload, "消息须为 1 到 40 个字。"), null);
                if (limited)
                    return (new(false, null, ErrorCodes.ChatRateLimited, "发得太快了，请稍后再试。"), null);
                return (new(true, null, null, null), message);
            }, rememberAccepted: false);
            rejection = receipt.Accepted ? null : receipt;
            release = undo;
            return cleaned;
        }
    }
}
