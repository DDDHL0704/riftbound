namespace Riftbound.Engine;

public sealed record AdminAuditEntry(long Id, string Action, string Actor, string Target, string Reason,
    DateTimeOffset CreatedAtUtc);

public interface IAdminAuditStore
{
    ValueTask RecordAsync(string action, string actor, string target, string reason, CancellationToken cancellationToken);
    ValueTask<IReadOnlyList<AdminAuditEntry>> ListAsync(int limit, CancellationToken cancellationToken);
}

public sealed class InMemoryAdminAuditStore(TimeProvider? timeProvider = null) : IAdminAuditStore
{
    private readonly object gate = new();
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private readonly List<AdminAuditEntry> entries = [];
    private long nextId;

    public ValueTask RecordAsync(string action, string actor, string target, string reason, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate) entries.Add(new(++nextId, action, actor, target, reason, clock.GetUtcNow()));
        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<AdminAuditEntry>> ListAsync(int limit, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate) return ValueTask.FromResult<IReadOnlyList<AdminAuditEntry>>(entries.TakeLast(Math.Clamp(limit, 1, 500)).Reverse().ToArray());
    }
}
