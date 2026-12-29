using Riftbound.Contracts;
namespace Riftbound.Engine;

public sealed record EquipContext(string CardNo, long SourceGeneration);

public sealed partial class CoreRuleEngine
{
    internal const string EquipEffect = "ASSEMBLE_EQUIPMENT";

    internal static bool ValidEquipContext(StackItemState item)
        => item.Equip is null ? item.EffectKind != EquipEffect
            : item.EffectKind == EquipEffect && item.Equip.CardNo == item.CardNo
                && AssembleEquipmentProfileCatalog.TryGet(item.CardNo, out _)
                && item.Equip.SourceGeneration >= 0 && !item.SourceConfirmed
                && item.TargetObjectIds.Count == 1 && item.TargetObjectIds[0] != item.SourceObjectId
                && item.TargetGenerations is { Count: 1 }
                && item.TargetGenerations.TryGetValue(item.TargetObjectIds[0], out var generation) && generation >= 0;

    internal static bool CanPayAssemblyDestruction(MatchState state, string player, string source, string target, string cost)
    {
        if (source == cost || !CanDestroyFriendlyUnitAsAdditionalCost(state, player, cost)) return false;

        // CN 357.2.a/357.3, 358.1: replay the actual destruction in isolation before opening any replacement window.
        var outer = RuleChoices.Value;
        var item = new StackItemState($"ASSEMBLE_EQUIPMENT:{source}:{state.Tick + 1}", player, source,
            EquipEffect, state.CardObjects[source].CardNo!, [target]);
        try { return Survives([]); }
        finally { RuleChoices.Value = outer; }

        bool Survives(IReadOnlyList<RuleChoiceAnswer> answers)
        {
            RuleChoices.Value = new(state, answers) { CommandType = CommandTypes.AssembleEquipment };
            var zones = NormalizeZonesForSeats(state);
            var cards = new Dictionary<string, CardObjectState>(state.CardObjects);
            try
            {
                var removal = ResolveFieldDestructions(state, zones, cards, item, new HashSet<string>(),
                    state.DestroyedUnitOwnerIdsThisTurn.ToHashSet(), state.RunePools, objectLocations: state.ObjectLocations,
                    explicitDestroyObjectIds: new HashSet<string> { cost }, explicitDestroyReason: "ADDITIONAL_COST");
                return removal.Events.Count > 0 && AssemblyTargetRemains(state, zones, cards, target);
            }
            catch (RuleChoiceRequired choice)
            {
                // Declining a paid recall must be safe too. Only sacrifices can destroy another unit in its place.
                var options = choice.Request.Options;
                if (options.Any(o => o.Id == "DECLINE"))
                    options = options.Where(o => o.Id == "DECLINE" || o.Id.StartsWith(SourceSacrificeRecallKind + ":", StringComparison.Ordinal)).ToArray();
                return options.All(o => Survives([.. answers, AnswerTo(choice.Request, o.Id)]));
            }
        }
    }

    private static bool AssemblyTargetRemains(MatchState state, IReadOnlyDictionary<string, PlayerZones> zones,
        IReadOnlyDictionary<string, CardObjectState> cards, string target)
        => IsObjectOnField(zones, target) && cards[target].ObjectGeneration == state.CardObjects[target].ObjectGeneration
            && FieldObjectTypeRules.IsVisibleUnit(cards[target]);

    private static StackResolutionResult ResolveEquip(MatchState state, StackItemState item)
    {
        if (!ValidEquipContext(item)) return NoopStackResolutionResult(state);
        var targetId = item.TargetObjectIds[0];
        if (!state.CardObjects.TryGetValue(item.SourceObjectId, out var gear)
            || gear.ObjectGeneration != item.Equip!.SourceGeneration || gear.IsFaceDown
            || !gear.Tags.Contains(CardObjectTags.EquipmentCard) || !IsObjectOnField(state.PlayerZones, gear.ObjectId)
            || !state.CardObjects.TryGetValue(targetId, out var target)
            || target.ObjectGeneration != item.TargetGenerations![targetId] || target.IsFaceDown
            || !target.Tags.Contains(CardObjectTags.UnitCard) || !IsObjectOnField(state.PlayerZones, targetId)
            || EffectiveFieldControllerId(state.PlayerZones, targetId, target) != item.ControllerId
            || !IsFieldObjectControlledByZonePlayer(state.PlayerZones, state.CardObjects, targetId))
            return NoopStackResolutionResult(state);
        if (gear.AttachedToObjectId == targetId) return NoopStackResolutionResult(state);
        var zones = NormalizeZonesForSeats(state);
        var cards = state.CardObjects.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var events = new List<GameEvent>();
        TryAttachEquipment(state, zones, cards, state.ObjectLocations, item.ControllerId, gear.ObjectId, gear.ObjectId,
            targetId, EquipEffect, events, out var locations, new Dictionary<string, object?> {
                ["targetPower"] = ResolveCurrentFieldUnitPower(state, target),
                ["optionalCosts"] = item.OptionalCosts.Select(cost => TryParseExhaustFriendlyUnitOptionalCost(cost, out var costId)
                    ? ExhaustFriendlyUnitOptionalCostPrefix + ResolutionResult.VisibleObjectIdForViewer(state, costId, string.Empty) : cost).ToArray(),
                ["paymentResourceActions"] = item.OptionalCosts.Where(c => c.StartsWith("RECYCLE_RUNE:", StringComparison.Ordinal)).ToArray() });
        return NoopStackResolutionResult(state) with { PlayerZones = zones, CardObjects = cards,
            ObjectLocations = locations, Events = events };
    }
}
