using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    private static StackResolutionResult ResolveBattlefieldDefenseSkill(MatchState state, StackItemState item)
    {
        var context = item.FieldContext!;
        var result = NoopStackResolutionResult(state);
        if (!ValidBattleLimitedContextState(state, context, item.SourceObjectId, item.ControllerId, item.EffectKind, item.CardNo))
            return result;

        var zones = NormalizeZonesForSeats(state);
        var cards = state.CardObjects.ToDictionary();
        var locations = state.ObjectLocations.ToDictionary();
        var pools = state.RunePools.ToDictionary();
        var events = new List<GameEvent>();
        if (context.Kind == BattleLimitedMarkers.RevealSpellDefend)
        {
            BattlefieldTriggerSpecRules.TryGetTrigger(context.CardNo,
                BattlefieldTriggerSpecRules.IsBattlefieldDefendRevealTopDrawSpellOrRecycleTrigger, out var spec);
            var observer = item with { EffectKind = spec.Kind };
            ResolveBattlefieldDefenseReveal(state, zones, cards, pools, observer, spec, item.SourceObjectId, events);
        }
        else
        {
            var target = item.TargetObjectIds.SingleOrDefault();
            // A response can move the target or replace it with a new object.
            if (target is not null && FieldTriggerTargets(state, item).Contains(target)
                && item.TargetGenerations?.GetValueOrDefault(target, -1) == cards[target].ObjectGeneration
                && MoveFieldUnitsToChosenLocation(state, zones, cards, locations, pools, item,
                    [target], "BASE:" + item.ControllerId, events).Length > 0)
            {
                events.Add(new("BATTLEFIELD_TRIGGER_RESOLVED", $"{item.ControllerId} 防守战场并将单位移动到基地",
                    new Dictionary<string, object?>
                    {
                        ["playerId"] = item.ControllerId,
                        ["battlefieldId"] = context.BattlefieldId,
                        ["battlefieldObjectId"] = item.SourceObjectId,
                        ["battlefieldCardNo"] = context.CardNo,
                        ["sourceObjectId"] = item.SourceObjectId,
                        ["trigger"] = context.Kind,
                        ["targetObjectId"] = target,
                        ["stackItemId"] = item.StackItemId
                    }));
            }
        }

        events.Add(new("TRIGGER_RESOLVED", "触发技能结算完成", new Dictionary<string, object?>
            { ["sourceObjectId"] = item.SourceObjectId, ["stackItemId"] = item.StackItemId }));
        return result with { PlayerZones = zones, CardObjects = cards,
            ObjectLocations = ReconcileObjectLocations(locations, zones), RunePools = pools, Events = events };
    }
}
