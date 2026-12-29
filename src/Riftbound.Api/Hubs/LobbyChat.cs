using System.Globalization;
using Riftbound.Contracts;

namespace Riftbound.Api.Hubs;

public sealed class LobbyChat(TimeProvider clock) : IAsyncDisposable
{
    private readonly RoomMessageWindow<ChatReceiptDto> window = new(clock);
    private readonly Queue<LobbyChatMessageDto> messages = new();
    private readonly object gate = new();
    private readonly HashSet<Task> deliveries = [];

    // All writes have already started. Only shutdown waits for outstanding deliveries.
    internal async Task DeliverAsync(Func<Task> send, ILogger? logger)
    {
        var delivery = ClientSends.ObserveAsync(send, logger);
        if (delivery.IsCompletedSuccessfully) return;
        lock (gate) deliveries.Add(delivery);
        await delivery;
        lock (gate) deliveries.Remove(delivery);
    }

    public ValueTask DisposeAsync()
    {
        lock (gate) return new(Task.WhenAll(deliveries));
    }

    public (ChatReceiptDto Receipt, LobbyChatMessageDto? Message) Prepare(string playerId, string clientMessageId, string text)
    {
        if (string.IsNullOrWhiteSpace(clientMessageId))
            return (new(false, null, ErrorCodes.InvalidPayload, "缺少消息编号。"), null);

        return window.Prepare<LobbyChatMessageDto>("lobby", playerId, clientMessageId, limited =>
        {
            var cleaned = RoomChat.Clean(text);
            if (new StringInfo(cleaned).LengthInTextElements is < 1 or > 40)
                return (new(false, null, ErrorCodes.InvalidPayload, "消息须为 1 到 40 个字。"), null);
            if (limited)
                return (new(false, null, ErrorCodes.ChatRateLimited, "发得太快了，请稍后再试。"), null);

            var message = new LobbyChatMessageDto(Guid.NewGuid().ToString("N"), playerId, cleaned, clock.GetUtcNow());
            lock (gate)
            {
                messages.Enqueue(message);
                if (messages.Count > 50) messages.Dequeue();
            }
            return (new(true, message.MessageId, null, null), message);
        });
    }

    public IReadOnlyList<LobbyChatMessageDto> Recent()
    {
        lock (gate) return messages.ToArray();
    }
}
