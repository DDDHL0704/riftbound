namespace Riftbound.Api.Hubs;

internal sealed class RoomMessageWindow<TReceipt>(TimeProvider timeProvider)
{
    private const int MaxSendsPerWindow = 5;
    private const int MaxReceiptsPerPlayerRoom = 512;
    private static readonly TimeSpan SendWindow = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RetryWindow = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(1);

    private readonly object gate = new();
    private readonly Dictionary<(string RoomId, string PlayerId), Sender> senders = new();
    private long lastSweep = timeProvider.GetTimestamp();

    internal (TReceipt Receipt, TMessage? Message) Prepare<TMessage>(
        string roomId, string playerId, string clientId, Func<bool, (TReceipt Receipt, TMessage? Message)> prepare)
        where TMessage : class => Prepare(roomId, playerId, string.Empty, clientId, prepare);

    internal (TReceipt Receipt, TMessage? Message) Prepare<TMessage>(
        string roomId, string playerId, string deduplicationId, string clientId,
        Func<bool, (TReceipt Receipt, TMessage? Message)> prepare)
        where TMessage : class
    {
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

            var key = (deduplicationId.Length == 0 ? roomId : $"{roomId}:{deduplicationId}", playerId);
            if (!senders.TryGetValue(key, out var sender))
                senders.Add(key, sender = new Sender());
            sender.LastActivity = now;

            // Keep retry receipts briefly, including rejections, without retaining payloads.
            while (sender.ReceiptOrder.TryPeek(out var oldest)
                   && timeProvider.GetElapsedTime(oldest.Timestamp, now) >= RetryWindow)
                sender.Receipts.Remove(sender.ReceiptOrder.Dequeue().Id);
            if (sender.Receipts.TryGetValue(clientId, out var previous))
                return (previous, null);

            while (sender.Sends.TryPeek(out var sent) && timeProvider.GetElapsedTime(sent, now) >= SendWindow)
                sender.Sends.Dequeue();

            var (receipt, message) = prepare(sender.Sends.Count >= MaxSendsPerWindow);
            if (message is not null)
                sender.Sends.Enqueue(now);

            if (sender.Receipts.Count >= MaxReceiptsPerPlayerRoom)
                sender.Receipts.Remove(sender.ReceiptOrder.Dequeue().Id);
            sender.Receipts.Add(clientId, receipt);
            sender.ReceiptOrder.Enqueue((clientId, now));
            return (receipt, message);
        }
    }

    private sealed class Sender
    {
        public long LastActivity { get; set; }
        public Queue<long> Sends { get; } = new();
        public Dictionary<string, TReceipt> Receipts { get; } = new(StringComparer.Ordinal);
        public Queue<(string Id, long Timestamp)> ReceiptOrder { get; } = new();
    }
}
