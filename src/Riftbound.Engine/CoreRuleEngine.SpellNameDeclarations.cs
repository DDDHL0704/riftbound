using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed record SpellNameDeclaration(string Name, string CardNo, ObjectBinding Source, long Tick);

public sealed partial class CoreRuleEngine
{
    // A name is public rules input, independent of either player's deck contents.
    private static readonly Lazy<IReadOnlyDictionary<string, (OfficialCard Card, string Name)>> OfficialSpells = new(() =>
        OfficialCardCatalog.LoadDefaultAsync().GetAwaiter().GetResult().Cards.Concat(VendettaCardSources.GetOfficialCards())
            .Where(c => c.CardCategoryNameList.Any(n => n.Contains("法术", StringComparison.Ordinal)))
            .DistinctBy(c => c.CardNo).ToDictionary(c => c.CardNo, c => (c, OfficialCardSourceIdentityGroups.DisplayName(c)), StringComparer.Ordinal));

    internal static bool IsDeclaredSpellNameProhibited(MatchState state, string player, CardBehaviorDefinition spell)
        => OfficialSpells.Value.TryGetValue(spell.CardNo, out var printing) && state.CardObjects.Values.Any(source =>
            IsFaceUpNonStandbyUnit(source) && IsObjectOnField(state.PlayerZones, source.ObjectId)
            && source.DeclaredSpellName is { } declaration && declaration.Source == new ObjectBinding(source.ObjectId, source.ObjectGeneration)
            && declaration.Name == printing.Name && state.ObjectLocations.TryGetValue(source.ObjectId, out var at) && at.Zone == "BATTLEFIELD"
            && EffectiveFieldControllerId(state.PlayerZones, source.ObjectId, source) != player
            && StaticLimitsFor(state, source).Any(spec => spec.DeclaresSpellNameAndProhibitsItOnEnemyBattlefield));

    internal static bool ValidSpellNameDeclaration(MatchState state, CardObjectState card)
        => card.DeclaredSpellName is not { } declaration || declaration.Source == new ObjectBinding(card.ObjectId, card.ObjectGeneration)
            && declaration.Tick > 0 && declaration.Tick <= state.Tick && IsObjectOnField(state.PlayerZones, card.ObjectId)
            && OfficialSpells.Value.Values.Any(spell => spell.Name == declaration.Name)
            && CardBehaviorRegistry.TryGetByCardNo(declaration.CardNo, out var source)
            && source.SourceStaticLimits?.DeclaresSpellNameAndProhibitsItOnEnemyBattlefield == true;

    private static StackResolutionResult ResolveSpellNameDeclaration(MatchState state, StackItemState item)
    {
        var binding = item.PermanentPlaySource ?? throw new InvalidOperationException("Missing declaration source binding.");
        // CN 762：只在做出新宣告时按赛制筛选，历史宣告仍按原名核验。
        var format = state.SessionOptions?.DeckFormat ?? OfficialDeckFormat.CoreRules;
        var name = RuleChoices.Value!.Choose(item.ControllerId, "宣告一个法术名称。",
            OfficialSpells.Value.Values.Where(spell => ChinaStandardBanList.IsAllowed(spell.Card, format))
                .Select(spell => spell.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .Select(name => new RuleChoiceOption(name, name)).ToArray(), kind: "DECLARE_SPELL_NAME", preview: state);
        var cards = state.CardObjects.ToDictionary();
        if (cards.TryGetValue(binding.ObjectId, out var current) && current.ObjectGeneration == binding.Generation
            && IsObjectOnField(state.PlayerZones, current.ObjectId))
            cards[current.ObjectId] = current with { DeclaredSpellName = new(name, item.CardNo, binding,
                RuleChoices.Value.CompletionTick) };
        return NoopStackResolutionResult(state) with { CardObjects = cards, Events = [
            new("SPELL_NAME_DECLARED", "宣告法术名称", new Dictionary<string, object?> {
                ["playerId"] = item.ControllerId, ["sourceObjectId"] = item.SourceObjectId,
                ["sourceCardNo"] = item.CardNo, ["declaredSpellName"] = name })] };
    }
}
