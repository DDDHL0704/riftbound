namespace Riftbound.Engine;

internal static class TextLists
{
    // By ordinal value. A list that already is comes back as it is, and a damaged one keeps what the validator reports.
    internal static IReadOnlyList<string> Sorted(IReadOnlyList<string> values)
    {
        for (var i = 1; i < (values?.Count ?? 0); i++)
            if (string.CompareOrdinal(values![i - 1], values[i]) > 0) return values.Order(StringComparer.Ordinal).ToArray();
        return values!;
    }
}
