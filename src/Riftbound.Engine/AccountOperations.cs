namespace Riftbound.Engine;

/// <summary>Serializes work by key. Operations taking several keys acquire them in ordinal order.</summary>
public class KeyedOperations(Func<string, string> normalize)
{
    private readonly object gate = new();
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);

    public async ValueTask<IDisposable> BeginAsync(CancellationToken cancellationToken, params string[] keys)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var lease = Reserve(keys);
        var acquired = false;
        try
        {
            foreach (var entry in lease.Entries)
            {
                await entry.Semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
                lease.Acquired++;
            }
            acquired = true;
            return lease;
        }
        finally
        {
            if (!acquired) lease.Dispose();
        }
    }

    public IDisposable? TryBegin(params string[] keys)
    {
        var lease = Reserve(keys);
        var acquired = false;
        try
        {
            foreach (var entry in lease.Entries)
            {
                if (!entry.Semaphore.Wait(0)) return null;
                lease.Acquired++;
            }
            acquired = true;
            return lease;
        }
        finally
        {
            if (!acquired) lease.Dispose();
        }
    }

    private Lease Reserve(string[] keys)
    {
        var ordered = keys.Select(normalize).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var reserved = new Entry[ordered.Length];
        // This monitor protects only entry lifetimes. No I/O or semaphore wait runs here.
        lock (gate)
        {
            for (var index = 0; index < ordered.Length; index++)
            {
                var key = ordered[index];
                if (!entries.TryGetValue(key, out var entry)) entries.Add(key, entry = new Entry(key));
                entry.References++;
                reserved[index] = entry;
            }
        }
        return new Lease(this, reserved);
    }

    private void Release(Entry[] reserved, int acquired)
    {
        for (var index = acquired - 1; index >= 0; index--) reserved[index].Semaphore.Release();
        lock (gate)
        {
            foreach (var entry in reserved)
            {
                if (--entry.References != 0) continue;
                entries.Remove(entry.Key);
                entry.Semaphore.Dispose();
            }
        }
    }

    private sealed class Entry(string key)
    {
        public string Key { get; } = key;
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int References { get; set; }
    }

    private sealed class Lease(KeyedOperations owner, Entry[] entries) : IDisposable
    {
        private bool disposed;
        public Entry[] Entries { get; } = entries;
        public int Acquired { get; set; }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            owner.Release(Entries, Acquired);
        }
    }
}

public sealed class AccountOperations() : KeyedOperations(PlayerIdentityService.NormalizeHandle)
{
    // History and live commands can run together. Only a rename must wait for
    // both, taking the history reservation first so it never stalls a live seat.
    private readonly KeyedOperations history = new(PlayerIdentityService.NormalizeHandle);

    public IDisposable? TryBeginHistory(string handle) => history.TryBegin(handle);

    public async ValueTask<IDisposable> BeginRenameAsync(string oldHandle, string newHandle, CancellationToken cancellationToken)
    {
        var reads = await history.BeginAsync(cancellationToken, oldHandle, newHandle).ConfigureAwait(false);
        try
        {
            var accounts = await BeginAsync(cancellationToken, oldHandle, newHandle).ConfigureAwait(false);
            return new RenameLease(accounts, reads);
        }
        catch
        {
            reads.Dispose();
            throw;
        }
    }

    private sealed class RenameLease(IDisposable accounts, IDisposable reads) : IDisposable
    {
        public void Dispose()
        {
            accounts.Dispose();
            reads.Dispose();
        }
    }
}

public sealed class RoomOperations() : KeyedOperations(value => (value ?? string.Empty).Trim().ToUpperInvariant());
