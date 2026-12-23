namespace Riftbound.Engine;

internal static class TextLists
{
    // Trimmed, without blanks and duplicates, by ordinal value. An array that already is comes back as it is.
    internal static IReadOnlyList<string> InOrder(IReadOnlyList<string>? values)
    {
        if (values is string[] array && IsInOrder(array)) return array;
        return (values ?? []).Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim())
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }

    private static bool IsInOrder(string[] values)
    {
        for (var i = 0; i < values.Length; i++)
            if (string.IsNullOrWhiteSpace(values[i]) || char.IsWhiteSpace(values[i][0]) || char.IsWhiteSpace(values[i][^1])
                || i > 0 && string.CompareOrdinal(values[i - 1], values[i]) >= 0) return false;
        return true;
    }
}
