namespace Riftbound.Engine;

public sealed record PlayerHistoryCursor(DateTimeOffset FinishedAtUtc, string RoomId);
public sealed record PlayerHistoryQuery(string PlayerId, int Limit, PlayerHistoryCursor? Before,
    string? Mode, bool? Won, bool IncludeReplay)
{
    public const string Draft = "draft";
}

public sealed record PlayerHistoryRow(MatchResultRecord Result, bool ReplayAvailable);
public sealed record PlayerHistoryPage(IReadOnlyList<PlayerHistoryRow> Items, long Total, PlayerHistoryCursor? Next)
{
    // The extra row only indicates whether there is a next page. Seek after the last returned row.
    public static PlayerHistoryPage FromRows(List<PlayerHistoryRow> rows, long total, int limit)
    {
        if (rows.Count <= limit) return new(rows, total, null);
        rows.RemoveAt(limit);
        var last = rows[^1].Result;
        return new(rows, total, new(last.FinishedAtUtc, last.RoomId));
    }
}

public interface IPlayerHistoryStore
{
    ValueTask<PlayerHistoryPage> ReadHistoryAsync(PlayerHistoryQuery query, CancellationToken cancellationToken);
}

public sealed partial class InMemoryMatchResultStore : IPlayerHistoryStore
{
    public ValueTask<PlayerHistoryPage> ReadHistoryAsync(PlayerHistoryQuery query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var matches = PlayerResults(query.PlayerId)
            .Where(r => query.Mode is null || r.HistoryMode == query.Mode)
            .Where(r => query.Won is null || !r.Voided && r.Players.Any(p =>
                p.PlayerId == query.PlayerId && p.Won == query.Won));
        var total = matches.Count();
        if (query.Before is { } before)
            matches = matches.Where(r => r.FinishedAtUtc < before.FinishedAtUtc
                || r.FinishedAtUtc == before.FinishedAtUtc && string.CompareOrdinal(r.RoomId, before.RoomId) < 0);
        // The in-memory journal retains no authoritative replay checkpoints.
        var rows = matches.OrderByDescending(r => r.FinishedAtUtc).ThenByDescending(r => r.RoomId, StringComparer.Ordinal)
            .Take(query.Limit + 1).Select(r => new PlayerHistoryRow(r with { Mode = r.HistoryMode }, false)).ToList();
        return ValueTask.FromResult(PlayerHistoryPage.FromRows(rows, total, query.Limit));
    }
}
