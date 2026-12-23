namespace Riftbound.Engine;

// Each application is a distinct grant: repeated Shield grants add (CN 814.2).
// The ordinary turn cleanup and outside-play reconstruction remove these effects.
internal static class TemporaryCombatKeywordRules
{
    internal const string Prefix = "COMBAT_KEYWORD:";
    internal const string AssaultEqualToSteadfast = "强攻等同于坚守";
    internal static string AppliedEffectId(CardObjectState card, string definition)
    {
        if (!definition.StartsWith(Prefix, StringComparison.Ordinal)) return definition;
        // Grants for one battle go when it is over, so the next number follows the highest one still there and not their count.
        var highest = card.UntilEndOfTurnEffects.Where(e => e.StartsWith(definition + ":", StringComparison.Ordinal))
            .Select(e => int.TryParse(e.AsSpan(definition.Length + 1), out var number) ? number : 0).DefaultIfEmpty().Max();
        return $"{definition}:{highest + 1}";
    }
    private static IEnumerable<string> Keywords(CardObjectState card)
        => card.UntilEndOfTurnEffects.Where(e => e.StartsWith(Prefix, StringComparison.Ordinal) && IsValid(e))
            .Select(e => e[Prefix.Length..e.LastIndexOf(':')]);
    internal static int Amount(CardObjectState card, string keyword)
        => Keywords(card).Sum(tag => CardCombatKeywordRules.KeywordAmount([tag], keyword));
    internal static bool Has(CardObjectState card, string keyword)
        => Keywords(card).Contains(keyword, StringComparer.Ordinal);
    internal static int AssaultEqualToSteadfastGrants(CardObjectState card)
        => Keywords(card).Count(keyword => keyword == AssaultEqualToSteadfast);
    internal static bool IsValid(string effect)
    {
        if (!effect.StartsWith(Prefix, StringComparison.Ordinal)) return true;
        var separator = effect.LastIndexOf(':');
        if (separator <= Prefix.Length || !int.TryParse(effect[(separator + 1)..], out var instance) || instance <= 0) return false;
        var keyword = effect[Prefix.Length..separator];
        // 乱殴 gives an assault equal to the unit's might, and that can be 0.
        return keyword is CardCombatKeywordNames.Bulwark or CardCombatKeywordNames.BackRow or AssaultEqualToSteadfast
                or CardCombatKeywordNames.Assault + "0"
            || CardCombatKeywordRules.KeywordAmount([keyword], CardCombatKeywordNames.Steadfast) > 0
            || CardCombatKeywordRules.KeywordAmount([keyword], CardCombatKeywordNames.Assault) > 0
            || CardResourceKeywordRules.SpellshieldTaxFromTags([keyword]) > 0;
    }
}
