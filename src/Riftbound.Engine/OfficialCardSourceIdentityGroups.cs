using Riftbound.CardCatalog;

namespace Riftbound.Engine;

internal static class OfficialCardSourceIdentityGroups
{
    private static readonly Lazy<IReadOnlyDictionary<string, string>> Names = new(() =>
        OfficialCardCatalog.LoadRuntimeAsync().GetAwaiter().GetResult().Cards.ToDictionary(
            card => NormalizeCardNo(card.CardNo),
            DisplayName,
            StringComparer.Ordinal));

    public static string DisplayName(string cardNo) => Names.Value.GetValueOrDefault(NormalizeCardNo(cardNo), cardNo);

    // CN 132.4 uses the full name for both deck construction and card effects.
    internal static string DisplayName(OfficialCard card)
        => string.IsNullOrWhiteSpace(card.SubTitle) ? card.CardName : $"{card.CardName} - {card.SubTitle}";

    public static string? KnownDisplayName(string? cardNo)
        => Names.Value.GetValueOrDefault(NormalizeCardNo(cardNo));

    public static bool SameKnownName(string? firstCardNo, string? secondCardNo)
        => Names.Value.TryGetValue(NormalizeCardNo(firstCardNo), out var first)
            && Names.Value.TryGetValue(NormalizeCardNo(secondCardNo), out var second)
            && !string.IsNullOrWhiteSpace(first) && !string.IsNullOrWhiteSpace(second)
            && string.Equals(first, second, StringComparison.Ordinal);

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> BuildByRepresentativeCardNo(
        IEnumerable<string?> representativeCardNos)
    {
        var catalog = OfficialCardCatalog.LoadRuntimeAsync().GetAwaiter().GetResult();
        var representatives = representativeCardNos
            .Select(NormalizeCardNo)
            .Where(cardNo => !string.IsNullOrWhiteSpace(cardNo))
            .Distinct(StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);
        var sourceCardNosByRepresentative = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        foreach (var group in catalog.Cards.GroupBy(SourceCardIdentitySignature, StringComparer.Ordinal))
        {
            var groupCardNos = group
                .Select(card => NormalizeCardNo(card.CardNo))
                .Where(cardNo => !string.IsNullOrWhiteSpace(cardNo))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var groupRepresentatives = groupCardNos
                .Where(representatives.Contains)
                .ToArray();

            if (groupRepresentatives.Length == 1)
            {
                sourceCardNosByRepresentative[groupRepresentatives[0]] = groupCardNos;
            }
            else
            {
                foreach (var representative in groupRepresentatives)
                {
                    sourceCardNosByRepresentative[representative] = [representative];
                }
            }
        }

        return sourceCardNosByRepresentative;
    }

    // Asked for many times per prompt, always about the same printed numbers.
    private static readonly Lazy<IReadOnlyDictionary<string, string>> NormalizedCardNos = new(() =>
        OfficialCardCatalog.LoadRuntimeAsync().GetAwaiter().GetResult().Cards.Select(card => card.CardNo)
            .Distinct(StringComparer.Ordinal).ToDictionary(cardNo => cardNo, NormalizeSourceIdentityValue, StringComparer.Ordinal));

    public static string NormalizeCardNo(string? value)
        => value is not null && NormalizedCardNos.Value.TryGetValue(value, out var known) ? known : NormalizeSourceIdentityValue(value);

    private static string SourceCardIdentitySignature(OfficialCard card)
    {
        return string.Join(
            "\u001F",
            NormalizeSourceIdentityValue(card.CardCategoryName),
            NormalizeSourceIdentityValue(card.CardName),
            NormalizeSourceIdentityValue(card.SubTitle),
            string.Join(",", card.CardColorList.Select(NormalizeSourceIdentityValue).Order(StringComparer.Ordinal)),
            NormalizeSourceIdentityValue(card.Hero),
            NormalizeSourceIdentityValue(card.Tag),
            NormalizeSourceRulesText(card.CardEffect),
            NormalizeSourceIdentityValue(card.Energy),
            NormalizeSourceIdentityValue(card.ReturnEnergy),
            NormalizeSourceIdentityValue(card.Power),
            NormalizeSourceIdentityValue(card.CardGroupLimit));
    }

    private static string NormalizeSourceRulesText(string? value)
    {
        var normalized = NormalizeSourceIdentityValue(value)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\n ", "\n", StringComparison.Ordinal)
            .Replace(" \n", "\n", StringComparison.Ordinal);
        normalized = System.Text.RegularExpressions.Regex.Replace(
            normalized,
            "[（(][^）)]*[）)]",
            string.Empty,
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        normalized = normalized
            .Replace(" — ", "—", StringComparison.Ordinal)
            .Replace(" —", "—", StringComparison.Ordinal)
            .Replace("— ", "—", StringComparison.Ordinal);
        return System.Text.RegularExpressions.Regex.Replace(
                normalized,
                @"\s+",
                " ",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant)
            .Trim();
    }

    private static string NormalizeSourceIdentityValue(object? value)
    {
        return System.Text.RegularExpressions.Regex.Replace(
                (Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty)
                    .Normalize(System.Text.NormalizationForm.FormKC)
                    .Trim(),
                @"\s+",
                " ",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant)
            .Trim();
    }
}
