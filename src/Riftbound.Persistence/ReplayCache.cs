namespace Riftbound.Persistence;

internal sealed record ReplayIndexData(string Format, int BestOf, IReadOnlyList<ReplayGameIndex> Games);

// Access is serialized by the reader slot. Both index and masked frames
// are private to the current account and original seat, under one budget.
internal sealed class ReplayCache(TimeProvider clock, int capacity = ReplayCache.DefaultCapacity)
{
    internal const int DefaultCapacity = 4 * 1024 * 1024;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private readonly record struct CacheKey(ReplayOwner Owner, int Game = 0, int Frame = 0);
    private sealed record CacheEntry(CacheKey Key, object Value, long Size, long LastUse);
    private readonly LinkedList<CacheEntry> lru = new();
    private readonly Dictionary<CacheKey, LinkedListNode<CacheEntry>> items = [];

    internal long UsedBytes { get; private set; }
    internal int Count => items.Count;

    internal ReplayIndexData? Index(ReplayOwner owner) => (ReplayIndexData?)Get(new(owner));

    internal void StoreIndex(ReplayOwner owner, ReplayIndexData index)
    {
        // Completed indices own tight arrays of 32-byte ReplayFramePosition
        // structs. Reserve extra space for records, arrays and winner strings.
        long size = 128;
        foreach (var game in index.Games)
            size += 192 + 2L * (game.WinnerPlayerId?.Length ?? 0) + 40L * game.Frames.Count;
        Put(new(owner), index, size);
    }

    internal byte[]? Frame(ReplayOwner owner, int game, int frame) => (byte[]?)Get(new(owner, game, frame));

    internal void StoreFrame(ReplayOwner owner, int game, int frame, byte[] json) =>
        Put(new(owner, game, frame), json, json.Length);

    private object? Get(CacheKey key)
    {
        if (!items.TryGetValue(key, out var node)) return null;
        var now = clock.GetTimestamp();
        if (clock.GetElapsedTime(node.Value.LastUse, now) >= Lifetime)
        {
            Remove(node);
            return null;
        }
        lru.Remove(node);
        node.Value = node.Value with { LastUse = now };
        lru.AddLast(node);
        return node.Value.Value;
    }

    private void Put(CacheKey key, object value, long size)
    {
        // Charge the key, dictionary storage and list node even for tiny frames.
        var owner = key.Owner;
        size += 640 + 2L * (owner.ReplayId.Length + owner.Account.Length + owner.PlayerId.Length + owner.Seat.Length);
        if (items.TryGetValue(key, out var existing)) Remove(existing);
        if (size > capacity) return;
        while (UsedBytes + size > capacity) Remove(lru.First!);
        items.Add(key, lru.AddLast(new CacheEntry(key, value, size, clock.GetTimestamp())));
        UsedBytes += size;
    }

    private void Remove(LinkedListNode<CacheEntry> node)
    {
        items.Remove(node.Value.Key);
        lru.Remove(node);
        UsedBytes -= node.Value.Size;
    }
}

internal sealed class ReplayRateLimit(TimeProvider clock)
{
    internal const int RequestsPerMinute = 90;
    private readonly Dictionary<string, int> counts = new(StringComparer.Ordinal);
    private long minute;

    // The account is normalized and verified upstream. All rooms, pages and
    // cache hits share the same quota. Drop inactive accounts at each boundary.
    internal int RetryAfterSeconds(string account)
    {
        lock (counts)
        {
            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            if (minute != now / 60)
            {
                minute = now / 60;
                counts.Clear();
            }
            var count = counts.GetValueOrDefault(account);
            if (count >= RequestsPerMinute || count == 0 && counts.Count >= 4096)
                return 60 - (int)(now % 60);
            counts[account] = count + 1;
            return 0;
        }
    }
}
