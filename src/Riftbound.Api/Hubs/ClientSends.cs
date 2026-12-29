namespace Riftbound.Api.Hubs;

// Start each SignalR write immediately in state order. Declare this scope before the locks so only
// the wait happens after release, including on early returns. No work is shared between calls.
internal sealed class ClientSends(ILogger? logger) : IAsyncDisposable
{
    private readonly List<Task> writes = [];

    internal void Start(Func<Task> send) => writes.Add(ObserveAsync(send, logger));

    internal static async Task ObserveAsync(Func<Task> send, ILogger? logger)
    {
        try { await send(); }
        catch (Exception exception) { logger?.LogWarning(exception, "Could not deliver a client notification"); }
    }

    public ValueTask DisposeAsync() => new(Task.WhenAll(writes));
}
