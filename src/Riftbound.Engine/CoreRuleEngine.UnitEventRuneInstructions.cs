using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    internal const string RunesPerConsumedBoonEffect = "CALL_RUNES_PER_CONSUMED_BOON";
    internal const string ConsumeAnyNumberOfBoonsKind = "CONSUME_ANY_NUMBER_OF_BOONS";

    private static bool IsOptionalBoonConsumption(UnitEventContext context)
        => SelectedUnitEventSpec(context) is { Optional: true, Effect: RunesPerConsumedBoonEffect };

    // The text only counts the boons consumed; it is not "do X to do Y" (CN 204.3), so they are no cost:
    // the skill is confirmed first and the boons are picked while it resolves.
    private static StackResolutionResult ResolveRunesPerConsumedBoon(MatchState state, StackItemState item,
        UnitEventAbilitySpec spec)
    {
        if (item.TriggerCost is null || !ValidTriggerCostReceipt(state, item))
            throw new InvalidOperationException("Unconfirmed boon consumption.");
        var chosen = new List<string>();
        var picked = state;
        while (ConsumableBoonObjects(picked, item.ControllerId, unitsOnly: true) is { Length: > 0 } units)
        {
            var id = RuleChoices.Value!.Choose(item.ControllerId, "选择要消耗的增益，每消耗一个便召出一枚休眠符文。",
                units.Select(unit => new RuleChoiceOption(unit, DeckChoiceLabel(picked, unit), [unit]))
                    .Append(new("DONE", "不再消耗")).ToArray(), kind: ConsumeAnyNumberOfBoonsKind, preview: picked);
            if (id == "DONE") break;
            chosen.Add(id);
            picked = picked with { CardObjects = new Dictionary<string, CardObjectState>(picked.CardObjects) {
                [id] = BoonRules.Consume(picked.CardObjects[id]) } };
        }
        if (chosen.Count == 0) return NoopStackResolutionResult(state);
        var zones = NormalizeZonesForSeats(state);
        var cards = state.CardObjects.ToDictionary();
        var events = new List<GameEvent>();
        var source = ResolutionResult.VisibleObjectIdForViewer(state, item.SourceObjectId, ProjectionViewers.Spectator);
        using (new MightInstructionScope(state, zones, cards, events))
            foreach (var id in chosen)
            {
                var unit = cards[id];
                cards[id] = BoonRules.Consume(unit);
                events.Add(CaptureBoonConsumption(new("BOON_CONSUMED", "消耗所选单位的增益", new Dictionary<string, object?> {
                    ["playerId"] = item.ControllerId, ["sourceObjectId"] = source, ["targetObjectId"] = id,
                    ["previousPower"] = unit.Power, ["power"] = unit.Power - 1 }), zones, cards));
            }
        var called = CallRunes(zones, cards, item.ControllerId, chosen.Count * spec.Amount);
        events.Add(new("RUNES_CALLED", "按已消耗的增益数量召出休眠符文", new Dictionary<string, object?> {
            ["playerId"] = item.ControllerId, ["sourceObjectId"] = source,
            ["count"] = called.CalledRuneObjectIds.Count, ["runeObjectIds"] = called.CalledRuneObjectIds }));
        return NoopStackResolutionResult(state) with { PlayerZones = zones, CardObjects = cards, Events = events };
    }
}
