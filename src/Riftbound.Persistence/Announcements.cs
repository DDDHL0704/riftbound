using Riftbound.Contracts;

namespace Riftbound.Persistence;

public interface IAnnouncementStore
{
    ValueTask<AnnouncementDto?> FindPostAsync(string clientId, CancellationToken cancellationToken);
    ValueTask<AnnouncementDto> PostAsync(string clientId, string text, DateTimeOffset createdAtUtc,
        DateTimeOffset? expiresAtUtc, CancellationToken cancellationToken);
    ValueTask<IReadOnlyList<AnnouncementDto>> ListAllAsync(CancellationToken cancellationToken);
    ValueTask<IReadOnlyList<AnnouncementDto>> ListPublicAsync(DateTimeOffset now, CancellationToken cancellationToken);
    ValueTask DeleteAsync(long id, CancellationToken cancellationToken);
}

public sealed class InMemoryAnnouncementStore : IAnnouncementStore
{
    private readonly object gate = new();
    private readonly Dictionary<string, AnnouncementDto> posts = new(StringComparer.Ordinal);
    private readonly Dictionary<long, AnnouncementDto> announcements = new();
    private readonly SortedSet<AnnouncementDto> publicAnnouncements = new(AnnouncementOrder.Instance);
    private readonly PriorityQueue<long, long> expirations = new();
    private long nextId;

    public ValueTask<AnnouncementDto?> FindPostAsync(string clientId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate) return ValueTask.FromResult(posts.GetValueOrDefault(clientId));
    }

    public ValueTask<AnnouncementDto> PostAsync(string clientId, string text, DateTimeOffset createdAtUtc,
        DateTimeOffset? expiresAtUtc, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (posts.TryGetValue(clientId, out var existing)) return ValueTask.FromResult(existing);
            var announcement = new AnnouncementDto(++nextId, text, ToUnixMilliseconds(createdAtUtc), expiresAtUtc is null ? null : ToUnixMilliseconds(expiresAtUtc.Value));
            posts.Add(clientId, announcement);
            announcements.Add(announcement.Id, announcement);
            publicAnnouncements.Add(announcement);
            if (announcement.ExpiresAtUtc is { } expiration)
                expirations.Enqueue(announcement.Id, expiration);
            return ValueTask.FromResult(announcement);
        }
    }

    public ValueTask<IReadOnlyList<AnnouncementDto>> ListAllAsync(CancellationToken cancellationToken) =>
        ListAsync(null, cancellationToken);

    public ValueTask<IReadOnlyList<AnnouncementDto>> ListPublicAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var nowUnixMilliseconds = ToUnixMilliseconds(now);
            while (expirations.TryPeek(out var id, out var expiresAt) && expiresAt <= nowUnixMilliseconds)
            {
                expirations.Dequeue();
                if (announcements.TryGetValue(id, out var expired))
                    publicAnnouncements.Remove(expired);
            }

            return ValueTask.FromResult<IReadOnlyList<AnnouncementDto>>(publicAnnouncements.Take(3).ToArray());
        }
    }

    private ValueTask<IReadOnlyList<AnnouncementDto>> ListAsync(DateTimeOffset? now, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var ordered = announcements.Values
                .OrderByDescending(item => item.CreatedAtUtc).ThenByDescending(item => item.Id);
            return ValueTask.FromResult<IReadOnlyList<AnnouncementDto>>((now is null ? ordered : ordered.Take(3)).ToArray());
        }
    }

    private static long ToUnixMilliseconds(DateTimeOffset value) => value.ToUniversalTime().ToUnixTimeMilliseconds();

    public ValueTask DeleteAsync(long id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Retain the original post receipt so a retry after deletion cannot publish it again.
        lock (gate)
        {
            if (announcements.Remove(id, out var announcement))
                publicAnnouncements.Remove(announcement);
        }
        return ValueTask.CompletedTask;
    }

    private sealed class AnnouncementOrder : IComparer<AnnouncementDto>
    {
        internal static readonly AnnouncementOrder Instance = new();

        public int Compare(AnnouncementDto? first, AnnouncementDto? second)
        {
            if (ReferenceEquals(first, second)) return 0;
            if (first is null) return -1;
            if (second is null) return 1;
            var created = second.CreatedAtUtc.CompareTo(first.CreatedAtUtc);
            return created != 0 ? created : second.Id.CompareTo(first.Id);
        }
    }
}
