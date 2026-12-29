using System.Runtime.CompilerServices;

namespace Riftbound.Api.Hubs;

// Reserve delivery order while holding the state lock. Dispose the batch after releasing it.
internal sealed class PushBatch(object owner) : IAsyncDisposable
{
    private static readonly ConditionalWeakTable<object, Dictionary<string, Task>> Queues = new();
    private readonly Dictionary<string, Task> tails = Queues.GetOrCreateValue(owner);
    private readonly List<Func<Task>> deliveries = [];

    internal void Add(string key, Func<Task> send) => Add([key], send);

    internal void Add(string[] keys, Func<Task> send)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task previous;
        lock (tails)
        {
            previous = Task.WhenAll(keys.Select(key => tails.GetValueOrDefault(key, Task.CompletedTask)));
            foreach (var key in keys) tails[key] = done.Task;
        }
        deliveries.Add(async () =>
        {
            await previous;
            try { await send(); }
            finally
            {
                // One disconnected caller cannot poison the rest of the queue.
                lock (tails)
                    foreach (var key in keys)
                        if (tails[key] == done.Task) tails.Remove(key);
                done.TrySetResult();
            }
        });
    }

    public ValueTask DisposeAsync() => new(Task.WhenAll(deliveries.Select(deliver => deliver())));
}
