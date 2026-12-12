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
        where TMessage : class
    {
        var (receipt, message, _) = Reserve(roomId, playerId, clientId, prepare, rememberAccepted: true);
        return (receipt, message);
    }

    internal (TReceipt Receipt, TMessage? Message, Action? Release) Reserve<TMessage>(
        string roomId, string playerId, string clientId, Func<bool, (TReceipt Receipt, TMessage? Message)> prepare,
        bool rememberAccepted)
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

            var key = (roomId, playerId);
            if (!senders.TryGetValue(key, out var sender))
                senders.Add(key, sender = new Sender());
            sender.LastActivity = now;

            // Keep retry receipts briefly, including rejections, without retaining payloads.
            while (sender.ReceiptOrder.TryPeek(out var oldest)
                   && timeProvider.GetElapsedTime(oldest.Timestamp, now) >= RetryWindow)
                sender.Receipts.Remove(sender.ReceiptOrder.Dequeue().Id);
            if (sender.Receipts.TryGetValue(clientId, out var previous))
                return (previous, null, null);

            while (sender.Sends.First is { } sent && timeProvider.GetElapsedTime(sent.Value, now) >= SendWindow)
                sender.Sends.RemoveFirst();

            var (receipt, message) = prepare(sender.Sends.Count >= MaxSendsPerWindow);
            if (message is not null)
            {
                var slot = sender.Sends.AddLast(now);
                // The store records the successful DM receipt when its write commits.
                // Release the rate-limit slot if that write fails.
                if (!rememberAccepted) return (receipt, message, () => Release(sender, slot));
            }

            if (sender.Receipts.Count >= MaxReceiptsPerPlayerRoom)
                sender.Receipts.Remove(sender.ReceiptOrder.Dequeue().Id);
            sender.Receipts.Add(clientId, receipt);
            sender.ReceiptOrder.Enqueue((clientId, now));
            return (receipt, message, null);
        }
    }

    private void Release(Sender sender, LinkedListNode<long> slot)
    {
        lock (gate)
        {
            if (slot.List is not null) sender.Sends.Remove(slot);
        }
    }

    private sealed class Sender
    {
        public long LastActivity { get; set; }
        public LinkedList<long> Sends { get; } = new();
        public Dictionary<string, TReceipt> Receipts { get; } = new(StringComparer.Ordinal);
        public Queue<(string Id, long Timestamp)> ReceiptOrder { get; } = new();
    }
}
