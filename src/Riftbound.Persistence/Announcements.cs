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
            var announcement = new AnnouncementDto(++nextId, text, createdAtUtc, expiresAtUtc);
            posts.Add(clientId, announcement);
            announcements.Add(announcement.Id, announcement);
            return ValueTask.FromResult(announcement);
        }
    }

    public ValueTask<IReadOnlyList<AnnouncementDto>> ListAllAsync(CancellationToken cancellationToken) =>
        ListAsync(null, cancellationToken);

    public ValueTask<IReadOnlyList<AnnouncementDto>> ListPublicAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        ListAsync(now, cancellationToken);

    private ValueTask<IReadOnlyList<AnnouncementDto>> ListAsync(DateTimeOffset? now, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var ordered = announcements.Values
                .Where(item => now is null || item.ExpiresAtUtc is null || item.ExpiresAtUtc > now)
                .OrderByDescending(item => item.CreatedAtUtc).ThenByDescending(item => item.Id);
            return ValueTask.FromResult<IReadOnlyList<AnnouncementDto>>((now is null ? ordered : ordered.Take(3)).ToArray());
        }
    }

    public ValueTask DeleteAsync(long id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Retain the original post receipt so a retry after deletion cannot publish it again.
        lock (gate) announcements.Remove(id);
        return ValueTask.CompletedTask;
    }
}
