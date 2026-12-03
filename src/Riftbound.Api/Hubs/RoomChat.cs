using System.Globalization;
using Riftbound.Contracts;

namespace Riftbound.Api.Hubs;

public sealed class RoomChat(TimeProvider timeProvider)
{
    private const int MaxMessagesPerWindow = 5;
    private const int MaxReceiptsPerPlayerRoom = 512;
    private static readonly TimeSpan SendWindow = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RetryWindow = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(1);

    private readonly object gate = new();
    private readonly Dictionary<(string RoomId, string PlayerId), Sender> senders = new();
    private long lastSweep = timeProvider.GetTimestamp();

    internal (ChatReceiptDto Receipt, ChatMessageDto? Message, int Length) Prepare(
        string roomId, string playerId, string clientMessageId, string text)
    {
        if (string.IsNullOrWhiteSpace(clientMessageId))
            return (Reject(ErrorCodes.InvalidPayload, "缺少消息编号。"), null, 0);

        // De-duplicate and reserve the send slot together, even across different connections.
        lock (gate)
        {
            var now = timeProvider.GetTimestamp();
            if (timeProvider.GetElapsedTime(lastSweep, now) >= SweepInterval)
            {
                foreach (var entry in senders)
                {
                    if (timeProvider.GetElapsedTime(entry.Value.LastActivity, now) >= RetryWindow)
                        senders.Remove(entry.Key);
                }
                lastSweep = now;
            }

            var key = (roomId, playerId);
            if (!senders.TryGetValue(key, out var sender))
                senders.Add(key, sender = new Sender());
            sender.LastActivity = now;

            // Keep retry receipts briefly, including rejections, without retaining any text.
            while (sender.ReceiptOrder.TryPeek(out var oldest)
                   && timeProvider.GetElapsedTime(oldest.Timestamp, now) >= RetryWindow)
                sender.Receipts.Remove(sender.ReceiptOrder.Dequeue().Id);
            if (sender.Receipts.TryGetValue(clientMessageId, out var previous))
                return (previous, null, 0);

            while (sender.Sends.TryPeek(out var sent) && timeProvider.GetElapsedTime(sent, now) >= SendWindow)
                sender.Sends.Dequeue();

            var cleaned = text is null ? string.Empty : string.Concat(text.Where(character => !char.IsControl(character))).Trim();
            var length = new StringInfo(cleaned).LengthInTextElements;
            ChatReceiptDto receipt;
            ChatMessageDto? message = null;
            if (length is < 1 or > 40)
                receipt = Reject(ErrorCodes.InvalidPayload, "消息须为 1 到 40 个字。");
            else if (sender.Sends.Count >= MaxMessagesPerWindow)
                receipt = Reject(ErrorCodes.ChatRateLimited, "发得太快了，请稍后再试。");
            else
            {
                message = new ChatMessageDto(Guid.NewGuid().ToString("N"), playerId, cleaned, timeProvider.GetUtcNow());
                receipt = new ChatReceiptDto(true, message.MessageId, null, null);
                sender.Sends.Enqueue(now);
            }

            if (sender.Receipts.Count >= MaxReceiptsPerPlayerRoom)
                sender.Receipts.Remove(sender.ReceiptOrder.Dequeue().Id);
            sender.Receipts.Add(clientMessageId, receipt);
            sender.ReceiptOrder.Enqueue((clientMessageId, now));
            return (receipt, message, length);
        }
    }

    private static ChatReceiptDto Reject(string code, string message) => new(false, null, code, message);

    private sealed class Sender
    {
        public long LastActivity { get; set; }
        public Queue<long> Sends { get; } = new();
        public Dictionary<string, ChatReceiptDto> Receipts { get; } = new(StringComparer.Ordinal);
        public Queue<(string Id, long Timestamp)> ReceiptOrder { get; } = new();
    }
}
