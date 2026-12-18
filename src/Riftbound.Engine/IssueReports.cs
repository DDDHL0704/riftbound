namespace Riftbound.Engine;

public sealed record IssueReportRecord(
    long Id,
    string? RoomId,
    string Reporter,
    long? EventSequence,
    string? PromptJson,
    string Text,
    string ClientVersion,
    DateTimeOffset CreatedAtUtc,
    bool Resolved,
    string? ResolvedBy,
    string? Resolution);

public sealed record IssueReportSubmission(IssueReportRecord? Report, bool RateLimited);

public interface IIssueReportStore
{
    ValueTask<IssueReportSubmission> AddAsync(
        string? roomId,
        string reporter,
        long? eventSequence,
        string? promptJson,
        string text,
        string clientVersion,
        string clientReportId,
        DateTimeOffset rateLimitSince,
        CancellationToken cancellationToken);

    ValueTask<IReadOnlyList<IssueReportRecord>> ListAsync(bool onlyOpen, int page, int pageSize, CancellationToken cancellationToken);

    ValueTask<IssueReportRecord?> GetAsync(long id, CancellationToken cancellationToken);

    ValueTask<IssueReportRecord?> FindByClientIdAsync(string reporter, string clientReportId, CancellationToken cancellationToken);

    ValueTask<bool> ResolveAsync(long id, string resolvedBy, string resolution, CancellationToken cancellationToken);

    ValueTask<int> CountRecentAsync(string reporter, DateTimeOffset since, CancellationToken cancellationToken);

    ValueTask RenameReporterAsync(string oldReporter, string newReporter, CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;
}

public sealed class InMemoryIssueReportStore : IIssueReportStore
{
    private readonly object gate = new();
    private readonly List<IssueReportRecord> records = [];
    private readonly Dictionary<(string Reporter, string ClientReportId), IssueReportRecord> reportsByClientId = [];
    private long nextId;

    public ValueTask<IssueReportSubmission> AddAsync(
        string? roomId,
        string reporter,
        long? eventSequence,
        string? promptJson,
        string text,
        string clientVersion,
        string clientReportId,
        DateTimeOffset rateLimitSince,
        CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (reportsByClientId.TryGetValue((reporter, clientReportId), out var existing))
                return ValueTask.FromResult(new IssueReportSubmission(existing, false));

            if (records.Count(report => report.Reporter == reporter && report.CreatedAtUtc >= rateLimitSince) >= 10)
                return ValueTask.FromResult(new IssueReportSubmission(null, true));

            var report = new IssueReportRecord(
                ++nextId,
                roomId,
                reporter,
                eventSequence,
                promptJson,
                text,
                clientVersion,
                DateTimeOffset.UtcNow,
                false,
                null,
                null);
            records.Add(report);
            reportsByClientId.Add((reporter, clientReportId), report);
            return ValueTask.FromResult(new IssueReportSubmission(report, false));
        }
    }

    public ValueTask<IReadOnlyList<IssueReportRecord>> ListAsync(bool onlyOpen, int page, int pageSize, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            var safePageSize = Math.Clamp(pageSize, 1, 100);
            var offset = (long)Math.Max(0, page) * safePageSize;
            if (offset >= records.Count) return ValueTask.FromResult<IReadOnlyList<IssueReportRecord>>([]);
            IReadOnlyList<IssueReportRecord> reports = records
                .Where(report => !onlyOpen || !report.Resolved)
                .OrderByDescending(report => report.CreatedAtUtc)
                .ThenByDescending(report => report.Id)
                .Skip((int)offset)
                .Take(safePageSize)
                .Select(report => report with { PromptJson = null })
                .ToArray();
            return ValueTask.FromResult(reports);
        }
    }

    public ValueTask<IssueReportRecord?> GetAsync(long id, CancellationToken cancellationToken)
    {
        lock (gate)
            return ValueTask.FromResult(records.FirstOrDefault(report => report.Id == id));
    }

    public ValueTask<IssueReportRecord?> FindByClientIdAsync(
        string reporter, string clientReportId, CancellationToken cancellationToken)
    {
        lock (gate)
            return ValueTask.FromResult(reportsByClientId.GetValueOrDefault((reporter, clientReportId)));
    }

    public ValueTask<bool> ResolveAsync(long id, string resolvedBy, string resolution, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            var index = records.FindIndex(report => report.Id == id);
            if (index < 0) return ValueTask.FromResult(false);
            records[index] = records[index] with { Resolved = true, ResolvedBy = resolvedBy, Resolution = resolution };
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<int> CountRecentAsync(string reporter, DateTimeOffset since, CancellationToken cancellationToken)
    {
        lock (gate)
            return ValueTask.FromResult(records.Count(report => report.Reporter == reporter && report.CreatedAtUtc >= since));
    }

    public ValueTask RenameReporterAsync(string oldReporter, string newReporter, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            for (var index = 0; index < records.Count; index++)
            {
                var report = records[index];
                if (report.Reporter == oldReporter) report = report with { Reporter = newReporter };
                if (report.ResolvedBy == oldReporter) report = report with { ResolvedBy = newReporter };
                records[index] = report;
            }

            foreach (var key in reportsByClientId.Keys.Where(key => key.Reporter == oldReporter).ToArray())
            {
                var renamedReport = reportsByClientId[key] with { Reporter = newReporter };
                reportsByClientId.Remove(key);
                reportsByClientId[(newReporter, key.ClientReportId)] = renamedReport;
            }
        }

        return ValueTask.CompletedTask;
    }
}
