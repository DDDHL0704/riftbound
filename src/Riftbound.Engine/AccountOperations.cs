namespace Riftbound.Engine;

/// <summary>Tracks in-flight work by handle so a rename can move its records together.</summary>
public sealed class AccountOperations
{
    private readonly object gate = new();
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);

    public ValueTask<IDisposable> BeginAsync(CancellationToken cancellationToken, params string[] handles) =>
        BeginAsync(null, handles, cancellationToken);

    public ValueTask<IDisposable> BeginRenameAsync(string oldHandle, string newHandle, CancellationToken cancellationToken) =>
        BeginAsync(new object(), [oldHandle, newHandle], cancellationToken);

    // Queue workers skip a pair whose accounts are being renamed and retry on a later tick.
    public IDisposable? TryBegin(string first, string second) =>
        TryBegin(null, [first, second], out _);

    private async ValueTask<IDisposable> BeginAsync(object? renameOwner, string[] handles,
        CancellationToken cancellationToken)
    {
        var keys = handles.Select(PlayerIdentityService.NormalizeHandle).Distinct(StringComparer.Ordinal).ToArray();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var operation = TryBegin(renameOwner, keys, out var changed);
            if (operation is not null) return operation;
            try
            {
                await changed!.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                if (renameOwner is not null) CancelRename(keys, renameOwner);
                throw;
            }
        }
    }

    private IDisposable? TryBegin(object? renameOwner, string[] keys, out Task? changed)
    {
        lock (gate)
        {
            var existing = keys.Where(entries.ContainsKey).Select(handle => entries[handle]).ToArray();
            if (existing.Any(entry => entry.RenameOwner is not null && entry.RenameOwner != renameOwner))
            {
                changed = Task.WhenAll(existing.Where(entry => entry.RenameOwner is not null)
                    .Select(entry => entry.Changed.Task));
                return null;
            }

            var accounts = keys.Select(GetOrCreate).ToArray();
            if (renameOwner is not null && accounts.Any(entry => entry.Count > 0))
            {
                var draining = accounts.Where(entry => entry.Count > 0).ToArray();
                foreach (var entry in accounts)
                {
                    entry.RenameOwner = renameOwner;
                    entry.SignalChange();
                }
                changed = Task.WhenAll(draining.Select(entry => entry.Changed.Task));
                return null;
            }

            foreach (var entry in accounts)
            {
                entry.RenameOwner = renameOwner;
                entry.Count++;
            }
            changed = null;
            return new Operation(this, keys, renameOwner);
        }
    }

    private Entry GetOrCreate(string handle)
    {
        if (!entries.TryGetValue(handle, out var entry)) entries.Add(handle, entry = new Entry());
        return entry;
    }

    private void CancelRename(string[] handles, object renameOwner)
    {
        lock (gate)
        {
            foreach (var handle in handles)
            {
                if (!entries.TryGetValue(handle, out var entry) || entry.RenameOwner != renameOwner) continue;
                entry.RenameOwner = null;
                if (entry.Count == 0) entries.Remove(handle);
                entry.SignalChange();
            }
        }
    }

    private void End(string[] handles, object? renameOwner)
    {
        lock (gate)
        {
            foreach (var handle in handles)
            {
                var entry = entries[handle];
                entry.Count--;
                if (renameOwner is not null && entry.RenameOwner == renameOwner)
                    entry.RenameOwner = null;
                if (entry.Count == 0)
                {
                    if (entry.RenameOwner is null) entries.Remove(handle);
                    entry.SignalChange();
                }
                else if (renameOwner is not null)
                {
                    entry.SignalChange();
                }
            }
        }
    }

    // The monitor protects this bookkeeping only. Ordinary operations may share a
    // reservation, and only a rename waits for the affected handles to drain.
    private sealed class Entry
    {
        public int Count;
        public object? RenameOwner;
        public TaskCompletionSource Changed { get; private set; } = NewSignal();

        public void SignalChange()
        {
            var previous = Changed;
            Changed = NewSignal();
            previous.TrySetResult();
        }

        private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Operation(AccountOperations owner, string[] handles, object? renameOwner) : IDisposable
    {
        private bool disposed;

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            owner.End(handles, renameOwner);
        }
    }
}
