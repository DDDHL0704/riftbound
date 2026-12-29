using System.Runtime.CompilerServices;

namespace Riftbound.Api.Hubs;

// Reserve delivery order while holding the state lock. Dispose the batch after releasing it.
internal sealed class PushBatch(object owner) : IAsyncDisposable
{
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(4);
    private const int MaxPending = 32;
    private sealed class Queue
    {
        public Task Tail = Task.CompletedTask;
        public int Pending;
    }

    private static readonly ConditionalWeakTable<object, Dictionary<string, Queue>> Queues = new();
    private readonly Dictionary<string, Queue> queues = Queues.GetOrCreateValue(owner);
    private readonly List<Func<Task>> deliveries = [];

    internal void Add(string key, Func<Task> send, Action? abort = null) => Add([key], _ => send(), abort);
    internal void Add(string[] keys, Func<Task> send) => Add(keys, _ => send(), null);
    internal void Add(string key, Func<CancellationToken, Task> send, Action? abort = null) => Add([key], send, abort);

    // A full queue of ordinary updates must still admit a terminal view or a room closure.
    internal void AddFinal(string[] keys, Func<CancellationToken, Task> send) => Add(keys, send, null, MaxPending + 1);

    private void Add(string[] keys, Func<CancellationToken, Task> send, Action? abort, int limit = MaxPending)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task previous;
        lock (queues)
        {
            if (keys.Any(key => queues.GetValueOrDefault(key)?.Pending >= limit))
            {
                // Never run a connection callback under the state lock.
                deliveries.Add(() => { abort?.Invoke(); return Task.CompletedTask; });
                return;
            }
            previous = Task.WhenAll(keys.Select(key => queues.GetValueOrDefault(key)?.Tail ?? Task.CompletedTask));
            foreach (var key in keys)
            {
                if (!queues.TryGetValue(key, out var queue)) queues[key] = queue = new();
                queue.Pending++;
                queue.Tail = done.Task;
            }
        }
        deliveries.Add(async () =>
        {
            using var deadline = new CancellationTokenSource(SendTimeout + TimeSpan.FromSeconds(1));
            try
            {
                await previous.WaitAsync(deadline.Token);
                deadline.Token.ThrowIfCancellationRequested();
                deadline.CancelAfter(SendTimeout);
                await send(deadline.Token).WaitAsync(deadline.Token);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested) { abort?.Invoke(); }
            finally
            {
                lock (queues)
                    foreach (var key in keys)
                        if (--queues[key].Pending == 0) queues.Remove(key);
                done.TrySetResult();
            }
        });
    }

    public ValueTask DisposeAsync() => new(Task.WhenAll(deliveries.Select(deliver => deliver())));
}
