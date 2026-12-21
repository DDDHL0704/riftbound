using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class InMemoryMatchResultStore : IDeckPlazaStore
{
    private sealed record Publication(long Id, DeckPublication Snapshot, bool Withdrawn = false)
    {
        internal PublishedDeckReceiptDto Receipt => new(DeckPlazaRules.Id(Id), Snapshot.PublishedAtUtc);
    }

    private long lastPublicationId;
    private readonly Dictionary<long, Publication> publications = new();
    private readonly Dictionary<(string Author, string ClientId), long> publicationIds = new();
    private readonly Dictionary<string, (int Matches, int Wins)> deckUsage = new(StringComparer.Ordinal);

    public ValueTask<PublishedDeckReceiptDto?> FindPublicationAsync(string author, string clientId,
        CancellationToken cancellationToken)
    {
        lock (ladderGate)
            return ValueTask.FromResult(publicationIds.TryGetValue((author, clientId), out var id)
                ? publications[id].Receipt : null);
    }

    public ValueTask<PublishDeckResultDto> PublishAsync(DeckPublication publication, CancellationToken cancellationToken)
    {
        lock (ladderGate)
        {
            var key = (publication.Author, publication.ClientId);
            if (publicationIds.TryGetValue(key, out var existing))
                return ValueTask.FromResult(new PublishDeckResultDto(true, publications[existing].Receipt));
            var windowStart = publication.PublishedAtUtc.AddHours(-1);
            if (publications.Values.Count(row => row.Snapshot.Author == publication.Author
                    && row.Snapshot.PublishedAtUtc > windowStart) >= DeckPlazaRules.HourlyPublicationLimit)
                return ValueTask.FromResult(DeckPlazaRules.RateLimited());

            var created = new Publication(++lastPublicationId, publication);
            publications.Add(created.Id, created);
            publicationIds.Add(key, created.Id);
            return ValueTask.FromResult(new PublishDeckResultDto(true, created.Receipt));
        }
    }

    public ValueTask<DeckWithdrawal> WithdrawAsync(long id, string actor, bool isAdmin, CancellationToken cancellationToken)
    {
        lock (ladderGate)
        {
            if (!publications.TryGetValue(id, out var publication) || publication.Withdrawn)
                return ValueTask.FromResult(DeckWithdrawal.Missing);
            if (!isAdmin && publication.Snapshot.Author != actor)
                return ValueTask.FromResult(DeckWithdrawal.Forbidden);
            publications[id] = publication with { Withdrawn = true };
            return ValueTask.FromResult(DeckWithdrawal.Withdrawn);
        }
    }

    public ValueTask<IReadOnlyList<DeckPlazaRow>> ListPlazaAsync(DeckPlazaQuery query, CancellationToken cancellationToken)
    {
        lock (ladderGate)
        {
            var legends = query.Legends.ToHashSet(StringComparer.Ordinal);
            var rows = publications.Values
                .Where(row => !row.Withdrawn && (query.Author is null || row.Snapshot.Author == query.Author)
                    && (legends.Count == 0 || legends.Contains(row.Snapshot.Deck.LegendCardNo)))
                .Select(row =>
                {
                    var summary = PlazaSummary(row);
                    return new DeckPlazaRow(summary, new(DeckPlazaRules.SortScore(query.Sort, summary.Matches, summary.Wins),
                        summary.PublishedAtUtc, row.Id));
                })
                .Where(row => query.After is not { } after || row.Cursor.CompareTo(after) < 0)
                .OrderByDescending(row => row.Cursor)
                .Take(query.Limit).ToArray();
            return ValueTask.FromResult<IReadOnlyList<DeckPlazaRow>>(rows);
        }
    }

    public ValueTask<PublishedDeckDetailDto?> FindPublishedDeckAsync(long id, CancellationToken cancellationToken)
    {
        lock (ladderGate)
            return ValueTask.FromResult(publications.TryGetValue(id, out var row) && !row.Withdrawn
                ? new PublishedDeckDetailDto(PlazaSummary(row), row.Snapshot.Description, row.Snapshot.Deck) : null);
    }

    private PublishedDeckSummaryDto PlazaSummary(Publication row)
    {
        var snapshot = row.Snapshot;
        var (matches, wins) = deckUsage.GetValueOrDefault(snapshot.Fingerprint);
        return DeckPlazaRules.Summary(row.Id, snapshot.Title, snapshot.Author, snapshot.Deck.LegendCardNo,
            snapshot.MainColors, matches, wins, snapshot.PublishedAtUtc);
    }

    // These writes share the result lock so only the first terminal receipt contributes.
    private void AddDeckUsage(IReadOnlyList<DeckUsage> usage)
    {
        foreach (var deck in usage)
        {
            var (matches, wins) = deckUsage.GetValueOrDefault(deck.Fingerprint);
            deckUsage[deck.Fingerprint] = (matches + deck.Matches, wins + deck.Wins);
        }
    }

    private void RenamePublications(string oldHandle, string newHandle)
    {
        foreach (var key in publicationIds.Keys.Where(key => key.Author == oldHandle).ToArray())
        {
            var id = publicationIds[key];
            publicationIds.Remove(key);
            publicationIds[(newHandle, key.ClientId)] = id;
            var publication = publications[id];
            publications[id] = publication with { Snapshot = publication.Snapshot with { Author = newHandle } };
        }
    }
}
