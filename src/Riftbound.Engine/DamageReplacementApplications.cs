using System.Globalization;

namespace Riftbound.Engine;

// One flag is the first application; later ordinals retain independent
// applications through the existing normalized temporary-effect set.
internal static class DamageReplacementApplications
{
    internal const string DoubleId = "DAMAGE_RECEIVED_DOUBLED_THIS_TURN";
    internal const string NextPreventionId = "PREVENT_NEXT_DAMAGE_THIS_TURN";

    private static IEnumerable<string> Applications(CardObjectState card, string definition)
    {
        if (card.UntilEndOfTurnEffects.Count == 0) return [];
        var prefix = definition + ":";
        return card.UntilEndOfTurnEffects.Where(e => e == definition || e?.StartsWith(prefix, StringComparison.Ordinal) == true);
    }

    internal static int Doublers(CardObjectState card) => Applications(card, DoubleId).Count();

    private static string ApplicationId(string definition, int ordinal)
        => ordinal == 1 ? definition : definition + ":" + ordinal.ToString(CultureInfo.InvariantCulture);

    internal static string NextEffectId(CardObjectState card, string definition)
    {
        if (definition is not (DoubleId or NextPreventionId)) return definition;
        var count = Applications(card, definition).Count();
        if (count == int.MaxValue) throw new DamageNumericLimitException("伤害替换次数");
        return ApplicationId(definition, count + 1);
    }

    // CN 438.2.a / 438.4：首次全抵后已无伤害，保留其余份数和原有的首份标记。
    internal static string[] SpendNextPrevention(CardObjectState card)
    {
        var last = ApplicationId(NextPreventionId, Applications(card, NextPreventionId).Count());
        return card.UntilEndOfTurnEffects.Where(e => e != last).ToArray();
    }

    internal static int AddMarkedDamage(int marked, int damage)
    {
        if (damage > 0 && marked > int.MaxValue - damage) throw new DamageNumericLimitException("累计伤害标记");
        return marked + damage;
    }

    internal static bool IsValid(CardObjectState card, string definition)
    {
        var entries = Applications(card, definition).ToArray();
        return entries.Length == 0 || entries.SequenceEqual(Enumerable.Range(1, entries.Length)
            .Select(n => ApplicationId(definition, n)).Order(StringComparer.Ordinal));
    }
}

internal sealed class DamageNumericLimitException(string operation) : Exception(operation);
