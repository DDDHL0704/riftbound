using System.Security.Cryptography;
using System.Collections.Immutable;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Riftbound.CardCatalog;

public sealed record OfficialCardCatalog(
    string Source,
    string Api,
    string FetchedAt,
    int Total,
    IReadOnlyList<OfficialCard> Cards)
{
    private static readonly Lazy<string> DefaultPath = new(ResolveDefaultCatalogPath, LazyThreadSafetyMode.PublicationOnly);
    private static readonly Snapshot DefaultSnapshot = new(LoadDefaultSnapshotAsync);
    private static readonly Snapshot RuntimeSnapshot = new(LoadRuntimeSnapshotAsync);

    private static async Task<OfficialCardCatalog> LoadDefaultSnapshotAsync()
    {
        var catalog=await OfficialCardCatalogLoader.LoadFromFileAsync(DefaultCatalogPath(), CancellationToken.None)
            .ConfigureAwait(false);
        return catalog with { Cards=catalog.Cards.Select(c=>c with {
            CardEffect=ReviewedCardErrata.EffectiveText(c.Id,c.CardNo,c.CardEffect),
            CardCategoryList=c.CardCategoryList.ToImmutableArray(),CardCategoryNameList=c.CardCategoryNameList.ToImmutableArray(),
            CardColorList=c.CardColorList.ToImmutableArray(),ProductCodeList=c.ProductCodeList.ToImmutableArray(),
            ProductNameList=c.ProductNameList.ToImmutableArray() }).ToImmutableArray() };
    }

    public static Task<OfficialCardCatalog> LoadDefaultAsync(CancellationToken cancellationToken = default)
        => DefaultSnapshot.WaitAsync(cancellationToken);

    private static async Task<OfficialCardCatalog> LoadRuntimeSnapshotAsync()
    {
        var original = await LoadDefaultAsync().ConfigureAwait(false);
        return original.WithReviewedRuntimeAdditions();
    }

    public OfficialCardCatalog WithReviewedRuntimeAdditions()
    {
        var reviewed = ReviewedRuneCardSources.GetAll();
        var admitted = new[] { (Id: 37690L, CardNo: "VEN·005"), (Id: 37691L, CardNo: "VEN·006") }
            .Select(identity => reviewed.Single(card => card.Id == identity.Id && card.CardNo == identity.CardNo))
            .Concat(VendettaCardSources.GetAdmittedCards())
            .Concat(RadiantCardSources.GetAdmittedCards())
            .Concat(TournamentChampionReprintSources.GetAdmittedCards())
            .Concat(ReviewedResourceLegendSources.GetPhysicalPrints())
            .ToArray();
        if (admitted.Any(card => Cards.Any(existing => existing.Id == card.Id || existing.CardNo == card.CardNo)))
            throw new InvalidDataException("The reviewed runtime card already exists in the original catalog.");
        var cards = Cards.Concat(admitted).ToImmutableArray();
        return this with {
            Source = Source + "; reviewed additions: " + ReviewedRuneCardSources.SnapshotPath
                + "; " + VendettaCardSources.SnapshotPath
                + "; " + ReviewedResourceLegendSources.SnapshotPath
                + "; " + ScopedOfficialCardSources.SnapshotPath
                + "; " + RadiantCardSources.TokenSnapshotPath,
            Total = cards.Length,
            Cards = cards
        };
    }

    public static Task<OfficialCardCatalog> LoadRuntimeAsync(CancellationToken cancellationToken = default)
        => RuntimeSnapshot.WaitAsync(cancellationToken);

    internal sealed class Snapshot(Func<Task<OfficialCardCatalog>> read)
    {
        private readonly object gate = new();
        private Task<OfficialCardCatalog>? current;

        internal async Task<OfficialCardCatalog> WaitAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Task<OfficialCardCatalog> load;
            lock (gate)
            {
                // Share the read, not a caller's cancellation. Only a failed read needs replacing.
                if (current is null or { IsFaulted: true } or { IsCanceled: true }) current = read();
                load = current;
            }
            if (load.IsCompleted) return await load.ConfigureAwait(false);

            try
            {
                return await load.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                // Lazy rule tables can wait synchronously under their own locks. Don't let
                // the first continuation block the loader from waking the other callers.
                await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            }
        }
    }

    public static string DefaultCatalogPath() => DefaultPath.Value;

    private static string ResolveDefaultCatalogPath()
    {
        var outputPath = Path.Combine(AppContext.BaseDirectory, "data", "official", "card-catalog.zh-CN.json");
        if (File.Exists(outputPath))
        {
            return outputPath;
        }

        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "data", "official", "card-catalog.zh-CN.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new FileNotFoundException("Official card catalog snapshot is missing.");
    }
}

public sealed record OfficialCard(
    long Id,
    string CardCategory,
    string CardCategoryName,
    string CardNo,
    string CardName,
    string SubTitle,
    string? ExtendType,
    string ExtendTypeName,
    IReadOnlyList<string> CardColorList,
    string Hero,
    string Region,
    string Tag,
    string Artist,
    string CardEffect,
    string FlavorText,
    int? Energy,
    int? ReturnEnergy,
    int? Power,
    IReadOnlyList<string> ProductCodeList,
    IReadOnlyList<string> ProductNameList,
    string Rarity,
    string RarityName,
    string ExtendRarity,
    string ExtendRarityName,
    string FrontImage,
    string BackImage,
    int? ListSort,
    int? Status,
    int? CardGroupLimit)
{
    public IReadOnlyList<string> CardCategoryList { get; init; } = [CardCategory];
    public IReadOnlyList<string> CardCategoryNameList { get; init; } = [CardCategoryName];
}

public sealed record FunctionalUnit(
    string Id,
    string Signature,
    string RepresentativeNo,
    string Name,
    string Category,
    IReadOnlyList<OfficialCard> Cards)
{
    public int Size => Cards.Count;
}

public sealed record FunctionalUnitSummary(
    int OfficialEntries,
    int FunctionalUnits,
    int DuplicateGroups,
    int DuplicateEntries,
    int SavedLogicImplementations);

public static class OfficialCardCatalogLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    public static async Task<OfficialCardCatalog> LoadFromFileAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(path);
        return await LoadFromStreamAsync(stream, path, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<OfficialCardCatalog> LoadFromStreamAsync(
        Stream stream,
        string sourceName,
        CancellationToken cancellationToken = default)
    {
        var raw = await JsonSerializer.DeserializeAsync<RawCatalog>(stream, JsonOptions, cancellationToken)
            .ConfigureAwait(false);
        if (raw is null)
        {
            throw new InvalidOperationException($"Failed to load official card catalog from {sourceName}.");
        }

        var cards = raw.Cards
            .Select(Normalize)
            .OrderByDescending(card => card.ListSort ?? int.MinValue)
            .ThenBy(card => card.Id)
            .ToArray();

        return new OfficialCardCatalog(
            raw.Source ?? string.Empty,
            raw.Api ?? string.Empty,
            raw.FetchedAt ?? string.Empty,
            raw.Total,
            cards);
    }

    private static OfficialCard Normalize(RawCard raw)
    {
        return new OfficialCard(
            raw.Id,
            raw.CardCategoryList is { Count: > 0 } ? string.Join(" / ", raw.CardCategoryList) : Value(raw.CardCategory),
            raw.CardCategoryNameList is { Count: > 0 } ? string.Join(" / ", raw.CardCategoryNameList) : Value(raw.CardCategoryName),
            Value(raw.CardNo),
            Value(raw.CardName),
            Value(raw.SubTitle),
            raw.ExtendType,
            Value(raw.ExtendTypeName),
            raw.CardColorList ?? [],
            Value(raw.Hero),
            Value(raw.Region),
            Value(raw.Tag) switch
            {
                "约德尔人机械" => "约德尔人|机械",
                "精锐鸟类" => "精锐|鸟类",
                var tag => tag
            },
            Value(raw.Artist),
            Value(raw.CardEffect),
            Value(raw.FlavorText),
            raw.Energy,
            raw.ReturnEnergy,
            raw.Power,
            raw.ProductCodeList ?? [],
            raw.ProductNameList ?? [],
            Value(raw.Rarity),
            Value(raw.RarityName),
            Value(raw.ExtendRarity),
            Value(raw.ExtendRarityName),
            Value(raw.FrontImage),
            Value(raw.BackImage),
            raw.ListSort,
            raw.Status,
            raw.CardGroupLimit)
        {
            CardCategoryList = raw.CardCategoryList ?? [Value(raw.CardCategory)],
            CardCategoryNameList = raw.CardCategoryNameList ?? [Value(raw.CardCategoryName)]
        };
    }

    private static string Value(string? raw)
    {
        return raw ?? string.Empty;
    }

    private sealed record RawCatalog(
        string? Source,
        string? Api,
        string? FetchedAt,
        int Total,
        IReadOnlyList<RawCard> Cards);

    private sealed record RawCard(
        long Id,
        string? CardCategory,
        string? CardCategoryName,
        string? CardNo,
        string? CardName,
        string? SubTitle,
        string? ExtendType,
        string? ExtendTypeName,
        IReadOnlyList<string>? CardColorList,
        string? Hero,
        string? Region,
        string? Tag,
        string? Artist,
        string? CardEffect,
        string? FlavorText,
        int? Energy,
        int? ReturnEnergy,
        int? Power,
        IReadOnlyList<string>? ProductCodeList,
        IReadOnlyList<string>? ProductNameList,
        string? Rarity,
        string? RarityName,
        string? ExtendRarity,
        string? ExtendRarityName,
        string? FrontImage,
        string? BackImage,
        int? ListSort,
        int? Status,
        int? CardGroupLimit,
        IReadOnlyList<string>? CardCategoryList,
        IReadOnlyList<string>? CardCategoryNameList);
}

public static partial class FunctionalUnitBuilder
{
    private static readonly JsonSerializerOptions SignatureJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    public static IReadOnlyList<FunctionalUnit> Build(IReadOnlyList<OfficialCard> cards)
    {
        var groupsBySignature = new Dictionary<string, List<OfficialCard>>(StringComparer.Ordinal);
        foreach (var card in cards)
        {
            var signature = FunctionalSignature(card);
            if (!groupsBySignature.TryGetValue(signature, out var group))
            {
                group = [];
                groupsBySignature.Add(signature, group);
            }

            group.Add(card);
        }

        return groupsBySignature
            .Select(entry =>
            {
                var groupCards = entry.Value
                    .OrderBy(card => card.CardNo, StringComparer.Ordinal)
                    .ToArray();
                var representative = groupCards[0];
                return new FunctionalUnit(
                    $"FU-{Sha1(entry.Key)[..10]}",
                    entry.Key,
                    representative.CardNo,
                    representative.CardName,
                    !string.IsNullOrWhiteSpace(representative.CardCategoryName)
                        ? representative.CardCategoryName
                        : representative.CardCategory,
                    groupCards);
            })
            .OrderByDescending(unit => unit.Size)
            .ThenBy(unit => unit.Name, StringComparer.Ordinal)
            .ThenBy(unit => unit.RepresentativeNo, StringComparer.Ordinal)
            .ToArray();
    }

    public static FunctionalUnitSummary Summarize(IReadOnlyList<FunctionalUnit> units)
    {
        var officialEntries = units.Sum(unit => unit.Size);
        var duplicateGroups = units.Count(unit => unit.Size > 1);
        var duplicateEntries = units.Where(unit => unit.Size > 1).Sum(unit => unit.Size);
        return new FunctionalUnitSummary(
            officialEntries,
            units.Count,
            duplicateGroups,
            duplicateEntries,
            officialEntries - units.Count);
    }

    private static string FunctionalSignature(OfficialCard card)
    {
        var signature = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["cardCategory"] = NormalizeSignatureValue(card.CardCategory),
            ["cardCategoryName"] = NormalizeSignatureValue(card.CardCategoryName),
            ["cardName"] = NormalizeSignatureValue(card.CardName),
            ["subTitle"] = NormalizeSignatureValue(card.SubTitle),
            ["extendType"] = NormalizeSignatureValue(card.ExtendType),
            ["extendTypeName"] = NormalizeSignatureValue(card.ExtendTypeName),
            ["cardColorList"] = NormalizeSignatureArray(card.CardColorList),
            ["hero"] = NormalizeSignatureValue(card.Hero),
            ["region"] = NormalizeSignatureValue(card.Region),
            ["tag"] = NormalizeSignatureValue(card.Tag),
            ["cardEffect"] = NormalizeRulesText(card.CardEffect),
            ["energy"] = NormalizeSignatureValue(card.Energy),
            ["returnEnergy"] = NormalizeSignatureValue(card.ReturnEnergy),
            ["power"] = NormalizeSignatureValue(card.Power),
            ["cardGroupLimit"] = NormalizeSignatureValue(card.CardGroupLimit)
        };
        return JsonSerializer.Serialize(signature, SignatureJsonOptions);
    }

    private static IReadOnlyList<string> NormalizeSignatureArray(IReadOnlyList<string> values)
    {
        return values
            .Select(NormalizeSignatureValue)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
    }

    private static string NormalizeRulesText(string? value)
    {
        return NormalizeSignatureValue(value)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\n ", "\n", StringComparison.Ordinal)
            .Replace(" \n", "\n", StringComparison.Ordinal)
            .Trim();
    }

    private static string NormalizeSignatureValue(object? value)
    {
        var normalized = (Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty)
            .Normalize(NormalizationForm.FormKC)
            .Trim();
        return WhitespaceRegex()
            .Replace(normalized, " ")
            .Trim();
    }

    private static string Sha1(string value)
    {
        var bytes = SHA1.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
