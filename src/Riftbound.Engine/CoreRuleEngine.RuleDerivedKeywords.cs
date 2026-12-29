using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    private static IReadOnlyList<string> NonRuleDerivedTags(CardObjectState card)
    {
        if (card.RuleDerivedTags is not { Count: > 0 } derived) return card.Tags;
        var printed = PrintedObjectKeywords(card);
        return card.Tags.Where(t => !derived.Contains(t) || printed.Contains(t) || card.GrantedTags?.Contains(t) == true).ToArray();
    }

    internal static MatchState RecomputeRuleDerivedKeywords(MatchState state)
        => ActionPromptBuilder.OncePerPrompt(state,
            static state => RecomputeDisarmKeywords(RecomputeConditionalRuleDerivedKeywords(state)));

    private static string[] PrintedObjectKeywords(CardObjectState card)
        => AttachedRuleTextRules.PrintedKeywords(AttachedRuleTextRules.Face(card) ?? "")
            .Concat(PrintedCardFactory.PrintedTags(AttachedRuleTextRules.Face(card)))
            .Concat(CardBehaviorRegistry.TryGetByCardNo(AttachedRuleTextRules.Face(card) ?? "", out var printed)
                ? ParseDelimitedValues(printed.SourceEquipmentTags) : []).Distinct(StringComparer.Ordinal).ToArray();

    private static MatchState RecomputeConditionalRuleDerivedKeywords(MatchState state)
    {
        var everywhereKeywords = AllPlacesEquipmentKeywords(state);
        var armamentKeywords = AttachedArmamentKeywordGrants(state)
            .Concat(AttachedArmamentTraitAndHereGrants(state)).Concat(everywhereKeywords)
            .GroupBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.SelectMany(pair => pair.Value).ToArray(), StringComparer.Ordinal);
        var field = state.PlayerZones.Values.SelectMany(z => z.Base.Concat(z.Battlefields)).Distinct(StringComparer.Ordinal);
        var sandSoldiers = field.Where(id => state.CardObjects.TryGetValue(id, out var card)
            && card.Tags.Contains(CardObjectTags.SandSoldier)).ToHashSet(StringComparer.Ordinal);
        var azirKeywords = sandSoldiers.Where(id => ControllerHasAzirLegend(state.PlayerZones, state.CardObjects,
                EffectiveFieldControllerId(state.PlayerZones, id, state.CardObjects[id])))
            .ToDictionary(id => id, _ => new[] { CardEquipmentKeywordNames.Tempered }, StringComparer.Ordinal);
        var candidates = field.Where(id => state.CardObjects.TryGetValue(id, out var card)
            && (CardStaticAbilitySpecRules.TryGetStaticAbility(AttachedRuleTextRules.Face(card), CardStaticAbilitySpecRules.IsUnitConditionalSelfKeywordsAbility, out _)
                || HasConditionalSourceUnitKeywords(state, card) || SnapshotKeywordGrantRules.HasGrants(card)))
            .Concat(armamentKeywords.Keys)
            .Concat(sandSoldiers)
            .Concat(state.CardObjects.Values.Where(c => c.RuleDerivedTags is not null).Select(c => c.ObjectId))
            .Concat(state.CardObjects.Values.Where(c => c.IsEmpowered && c.Tags.Contains(CardObjectTags.UnitCard)).Select(c => c.ObjectId))
            .Concat(state.CardObjects.Values.Where(c => c.AttachedRuleText is { } copy
                && CardStaticAbilitySpecRules.TryGetStaticAbility(copy.CardNo, CardStaticAbilitySpecRules.IsUnitConditionalSelfKeywordsAbility, out _)
                && AttachedRuleTextRules.Bound(state, c)).Select(c => c.AttachedToObjectId!)).Distinct(StringComparer.Ordinal).ToArray();
        if (candidates.Length == 0) return state;
        var grants = new Dictionary<string, (RuleTextInstance Instance, StaticAbilitySpec Spec)[]>();
        var cards = new Dictionary<string, CardObjectState>(state.CardObjects, StringComparer.Ordinal);
        foreach (var id in candidates) {
            if (!state.CardObjects.TryGetValue(id, out var card)) continue;
            var specs = AttachedRuleTextRules.Instances(state, card).Select(instance =>
                CardStaticAbilitySpecRules.TryGetStaticAbility(instance.CardNo, CardStaticAbilitySpecRules.IsUnitConditionalSelfKeywordsAbility, out var spec)
                    ? (instance, spec) : ((RuleTextInstance, StaticAbilitySpec)?)null).Where(s => s.HasValue).Select(s => s!.Value).ToArray();
            if (specs.Length == 0 && card.RuleDerivedTags is null && EmpowerRules.Keywords(state, card).Length == 0
                && !armamentKeywords.ContainsKey(id) && !sandSoldiers.Contains(id)
                && !HasConditionalSourceUnitKeywords(state, card) && !SnapshotKeywordGrantRules.HasGrants(card)) continue;
            // Independent printed/granted tags survive removal of this layer.
            var removable = (card.RuleDerivedTags ?? []).Concat(specs.SelectMany(s => s.Item2.GrantedKeywords ?? [])).ToHashSet(StringComparer.Ordinal);
            if (sandSoldiers.Contains(id)) removable.Add(CardEquipmentKeywordNames.Tempered);
            var printed = PrintedObjectKeywords(card);
            var basis = card.Tags.Where(t => !removable.Contains(t) || printed.Contains(t) || card.GrantedTags?.Contains(t) == true)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            cards[card.ObjectId] = card with { Tags = basis, RuleDerivedTags = null };
            // CN Radiance FAQ / 137.3.b: losing the unit type leaves the
            // attachment's text active, while unit-only conditions still end.
            var isUnit = IsFaceUpNonStandbyUnit(card);
            if (everywhereKeywords.ContainsKey(id) || IsObjectOnField(state.PlayerZones, card.ObjectId)
                && (isUnit && (specs.Length > 0 || EmpowerRules.Keywords(state, card).Length > 0
                        || azirKeywords.ContainsKey(id) || HasConditionalSourceUnitKeywords(state, card))
                    || SnapshotKeywordGrantRules.HasGrants(card) || armamentKeywords.ContainsKey(id)))
                grants[card.ObjectId] = isUnit ? specs : [];
        }
        if (grants.Count == 0 && cards.All(e => e.Value == state.CardObjects[e.Key])) return state;
        var current = state with { CardObjects = cards };
        // Known Powerful-self grants only add keywords. Begin without this layer
        // so a conditional Shield cannot bootstrap its own enabling threshold.
        for (var pass = 0; pass <= grants.Sum(e => e.Value.Length); pass++) {
            var changed = false; var next = new Dictionary<string, CardObjectState>(current.CardObjects, StringComparer.Ordinal);
            foreach (var (id, specs) in grants) {
                var card = current.CardObjects[id]; var might = ResolveCurrentFieldUnitPowerFromEvaluatedKeywords(current, card);
                var keywords = specs.Where(s => ConditionalSelfKeywordsApply(current, card, s.Spec, might))
                    .SelectMany(s => ConditionalSelfKeywordValues(current, card, s.Spec))
                    .Concat(EmpowerRules.Keywords(current, card))
                    .Concat(ConditionalSourceUnitContributions(current, card).SelectMany(s => s.Keywords))
                    .Concat(SnapshotKeywordGrantRules.MaterializedKeywords(card))
                    .Concat(azirKeywords.GetValueOrDefault(id) ?? [])
                    .Concat(armamentKeywords.GetValueOrDefault(id) ?? []).ToArray();
                var countedKeywords = new[] { CardCombatKeywordNames.Assault, CardCombatKeywordNames.Steadfast,
                    CardObjectTags.Spellshield, CardResourceKeywordNames.Hunt };
                var tags = keywords.Where(k => !countedKeywords.Any(name => k == name
                    || k.StartsWith(name, StringComparison.Ordinal) && int.TryParse(k[name.Length..], out _)))
                    .Distinct(StringComparer.Ordinal).ToList();
                foreach (var counted in countedKeywords) {
                    var amount = keywords.Sum(k => CombatKeywordAmount([k], counted));
                    // 807.3：其他效果可以检查关键词是否存在，即使它的合计为零。
                    if (amount > 0 || keywords.Contains(counted + "0", StringComparer.Ordinal))
                        tags.Add(counted + (amount == 1 ? "" : amount));
                }
                var derived = tags.Order(StringComparer.Ordinal).ToArray();
                if ((card.RuleDerivedTags ?? []).SequenceEqual(derived)) continue;
                next[id] = card with { RuleDerivedTags = derived.Length == 0 ? null : derived,
                    Tags = cards[id].Tags.Concat(derived).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray() };
                changed = true;
            }
            if (!changed) break;
            current = current with { CardObjects = next };
        }
        return current.CardObjects.All(e => e.Value.Tags.SequenceEqual(state.CardObjects[e.Key].Tags)
            && (e.Value.RuleDerivedTags ?? []).SequenceEqual(state.CardObjects[e.Key].RuleDerivedTags ?? [])) ? state : current;
    }

    private static bool ConditionalSelfKeywordsApply(MatchState state, CardObjectState source, StaticAbilitySpec spec, int might)
    {
        if (CardStaticAbilitySpecRules.IsUnitPowerfulSelfKeywordsAbility(spec)) return might >= spec.RequiredPowerThreshold;
        if (spec.Kind is StaticAbilityKinds.UnitEquipmentCountSelfKeywords or StaticAbilityKinds.UnitEnemyCountHereSelfKeywords) return true;
        return spec.Kind == StaticAbilityKinds.UnitExactOtherFriendlyBattlefieldKeywords
            && HasExactOtherFriendlyBattlefieldUnitCount(state, source, spec.RequiredExactOtherFriendlyBattlefieldUnits);
    }

    private static IEnumerable<string> ConditionalSelfKeywordValues(MatchState state, CardObjectState source, StaticAbilitySpec spec)
        => spec.Kind switch {
            StaticAbilityKinds.UnitEquipmentCountSelfKeywords => Enumerable.Repeat(CardCombatKeywordNames.Assault,
                CountControlledPublicFieldEquipmentObjects(state.PlayerZones, state.CardObjects,
                    EffectiveFieldControllerId(state.PlayerZones, source.ObjectId, source))),
            StaticAbilityKinds.UnitEnemyCountHereSelfKeywords => Enumerable.Repeat(CardCombatKeywordNames.Assault,
                CountEnemyUnitsHere(state, source)),
            _ => spec.GrantedKeywords ?? [] };

    private static int CountEnemyUnitsHere(MatchState state, CardObjectState source)
    {
        if (!IsObjectOnField(state.PlayerZones, source.ObjectId)
            || !state.ObjectLocations.TryGetValue(source.ObjectId, out var here)
            || here.Zone is not ("BASE" or "BATTLEFIELD")) return 0;
        var controller = EffectiveFieldControllerId(state.PlayerZones, source.ObjectId, source);
        return state.CardObjects.Values.Count(card => card.ObjectId != source.ObjectId && IsFaceUpNonStandbyUnit(card)
            && IsObjectOnField(state.PlayerZones, card.ObjectId)
            && EffectiveFieldControllerId(state.PlayerZones, card.ObjectId, card) != controller
            && state.ObjectLocations.TryGetValue(card.ObjectId, out var at) && at.Zone == here.Zone
            && (here.Zone == "BASE" ? at.PlayerId == here.PlayerId : at.BattlefieldObjectId == here.BattlefieldObjectId));
    }

    private static bool HasExactOtherFriendlyBattlefieldUnitCount(MatchState state, CardObjectState source, int? required)
    {
        if (required is null || !IsFaceUpNonStandbyUnit(source) || !IsObjectOnField(state.PlayerZones, source.ObjectId)
            || !state.ObjectLocations.TryGetValue(source.ObjectId, out var sourceAt) || sourceAt.Zone != "BATTLEFIELD"
            || sourceAt.BattlefieldObjectId is null || BattlefieldLocalRules.Battlefield(state, sourceAt.BattlefieldObjectId) is null) return false;
        var controller = EffectiveFieldControllerId(state.PlayerZones, source.ObjectId, source);
        var count = state.CardObjects.Values.Count(card => card.ObjectId != source.ObjectId && !card.IsFaceDown && card.Tags.Contains(CardObjectTags.UnitCard)
            && CardControlRules.IsControlledByPlayerOrLegacyOwned(card, controller)
            && IsObjectOnField(state.PlayerZones, card.ObjectId)
            && state.ObjectLocations.TryGetValue(card.ObjectId, out var at) && at.Zone == "BATTLEFIELD"
            && at.BattlefieldObjectId == sourceAt.BattlefieldObjectId);
        return count == required;
    }

    private static bool HasFriendlyEquipmentHere(MatchState state, CardObjectState source)
    {
        if (!IsObjectOnField(state.PlayerZones, source.ObjectId)
            || !state.ObjectLocations.TryGetValue(source.ObjectId, out var here) || here.Zone is not ("BASE" or "BATTLEFIELD")) return false;
        var controller = EffectiveFieldControllerId(state.PlayerZones, source.ObjectId, source);
        return state.CardObjects.Values.Any(card => !card.IsFaceDown && card.Tags.Contains(CardObjectTags.EquipmentCard)
            && CardControlRules.IsControlledByPlayerOrLegacyOwned(card, controller)
            && IsObjectOnField(state.PlayerZones, card.ObjectId)
            && state.ObjectLocations.TryGetValue(card.ObjectId, out var at) && at.Zone == here.Zone
            && (here.Zone == "BASE" ? at.PlayerId == here.PlayerId : at.BattlefieldObjectId == here.BattlefieldObjectId));
    }

    private static bool CanDealCombatDamage(MatchState state, CardObjectState source)
        => !IsCombatDamagePreventedByHigherMightEnemyHere(state, source)
            && !AttachedRuleTextRules.Instances(state, source).Any(instance =>
            CardStaticAbilitySpecRules.TryGetStaticAbility(instance.CardNo,
                ability => ability.Kind is StaticAbilityKinds.UnitCannotDealCombatDamage
                    or StaticAbilityKinds.UnitExactOtherFriendlyBattlefieldCombatDamage
                    or StaticAbilityKinds.UnitFriendlyEquipmentHereCombatDamage, out var spec)
            && (spec.Kind == StaticAbilityKinds.UnitCannotDealCombatDamage
                || (spec.Kind == StaticAbilityKinds.UnitFriendlyEquipmentHereCombatDamage
                    ? !HasFriendlyEquipmentHere(state, source)
                    : !HasExactOtherFriendlyBattlefieldUnitCount(state, source, spec.RequiredExactOtherFriendlyBattlefieldUnits))));

    private static ResolutionResult RefreshRuleDerivedKeywordLayers(ResolutionResult result)
    {
        if (!result.Accepted) return result;
        var state = RecomputeRuleDerivedKeywords(result.State);
        return ReferenceEquals(state, result.State) ? result : result with { State = state,
            Snapshots = ResolutionResult.BuildSnapshots(state), Prompts = BuildCorePrompts(state) };
    }
}
