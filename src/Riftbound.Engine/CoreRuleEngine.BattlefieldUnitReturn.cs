using System.Text.Json.Serialization;
using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BattlefieldUnitReturnOrigin(
    [property: JsonRequired] string UnitObjectId,
    [property: JsonRequired] string HandPlayerId);

public sealed partial class CoreRuleEngine
{
    internal const string BattlefieldUnitReturnKind = TriggerKinds.BattlefieldUnitReturnedPayCallRune;

    private static TriggerSpec? BattlefieldUnitReturnSpec(string? cardNo) =>
        BattlefieldTriggerSpecRules.TryGetTrigger(cardNo,
            BattlefieldTriggerSpecRules.IsBattlefieldUnitReturnedPayCallRuneTrigger, out var spec) ? spec : null;

    private static void CaptureBattlefieldUnitReturn(
        IReadOnlyDictionary<string, PlayerZones> zones,
        IReadOnlyDictionary<string, CardObjectState> cards,
        IReadOnlyDictionary<string, ObjectLocationState> locations,
        CardObjectState unit, string recipient)
    {
        // The unit is still at its original battlefield. The player receiving it
        // controls the trigger under 190.6.c, regardless of battlefield control.
        if (RuleChoices.Value is not { } frame || !IsFaceUpNonStandbyUnit(unit)
            || !locations.TryGetValue(unit.ObjectId, out var location) || location.Zone != "BATTLEFIELD"
            || !TryGetBattlefieldCardObject(zones, cards, location.BattlefieldObjectId, out var fieldId, out var field)
            || BattlefieldUnitReturnSpec(field.CardNo) is null)
            return;

        frame.BattlefieldUnitReturns.Add((new(field.CardNo!, BattlefieldUnitReturnKind, field.ObjectGeneration, fieldId)
        {
            BattlefieldUnitReturn = new(unit.ObjectId, recipient)
        }, frame.ObservationPhase));
    }

    private static ResolutionResult QueueBattlefieldUnitReturns(MatchState before, ResolutionResult result)
    {
        if (!result.Accepted || RuleChoices.Value is not { BattlefieldUnitReturns.Count: > 0 } frame) return result;
        var queue = result.State.TriggerQueue.ToList();
        var events = result.Events.ToList();
        for (var index = 0; index < frame.BattlefieldUnitReturns.Count; index++)
        {
            var (context, phase) = frame.BattlefieldUnitReturns[index];
            var trigger = new TriggerQueueItemState($"battlefield-unit-return-{result.State.Tick}-{index}",
                context.BattlefieldUnitReturn!.HandPlayerId, context.BattlefieldId!, FieldTriggerEffect,
                "UNIT_RETURNED_TO_HAND", before.SpellDuelState.IsActive ? TimingStates.SpellDuelOpen : null)
            {
                FieldContext = context,
                SourceCardNo = context.CardNo
            };
            frame.RecordPlayPhase(trigger.TriggerId, phase);
            queue.Add(trigger);
            events.Add(BuildTriggerQueuedEvent(trigger));
        }
        frame.BattlefieldUnitReturns.Clear();
        return result with { State = result.State with { TriggerQueue = queue }, Events = events };
    }

    private static bool ValidBattlefieldUnitReturnShape(FieldTriggerContext context, string effect, string? cardNo) =>
        effect == FieldTriggerEffect && (cardNo is null || cardNo == context.CardNo)
        && context.SourceGeneration >= 0 && !string.IsNullOrWhiteSpace(context.BattlefieldId)
        && context.BattlefieldUnitReturn is { } returned
        && !string.IsNullOrWhiteSpace(returned.UnitObjectId) && !string.IsNullOrWhiteSpace(returned.HandPlayerId)
        && BattlefieldUnitReturnSpec(context.CardNo) is not null;

    private static bool ValidBattlefieldUnitReturnSource(MatchState state, FieldTriggerContext context,
        string source, string controller) =>
        context.BattlefieldId == source && context.BattlefieldUnitReturn?.HandPlayerId == controller
        && state.Seats.ContainsKey(controller)
        && BattlefieldLocalRules.Battlefield(state, source) is { } field
        && field.ObjectGeneration >= context.SourceGeneration;

    internal static bool ValidBattlefieldUnitReturnStack(StackItemState item, FieldTriggerContext context) =>
        ValidBattlefieldUnitReturnShape(context, item.EffectKind, item.CardNo)
        && item.SourceObjectId == context.BattlefieldId && item.ControllerId == context.BattlefieldUnitReturn!.HandPlayerId
        && item.TargetObjectIds.Count == 0 && item.TargetGenerations is null && item.OptionalCosts.Count == 0
        && item.DamageAmount == 0 && item.EffectRepeatCount == 1 && item.Destination.Length == 0;

    private static StackResolutionResult ResolveBattlefieldUnitReturn(MatchState state, StackItemState item)
    {
        var context = item.FieldContext!;
        var unchanged = NoopStackResolutionResult(state);
        if (!ValidBattlefieldUnitReturnStack(item, context)
            || !ValidBattlefieldUnitReturnSource(state, context, item.SourceObjectId, item.ControllerId)
            || item.TriggerCost is null || !ValidTriggerCostReceipt(state, item))
            return unchanged;

        var zones = NormalizeZonesForSeats(state);
        var cards = state.CardObjects.ToDictionary();
        var player = item.ControllerId;
        var runes = CallRunes(zones, cards, player, BattlefieldUnitReturnSpec(item.CardNo)!.RuneCallCount!.Value);
        var returned = context.BattlefieldUnitReturn!.UnitObjectId;
        var effect = new GameEvent("BATTLEFIELD_TRIGGER_RESOLVED", "战场的回手技能结算",
            new Dictionary<string, object?>
            {
                ["playerId"] = player, ["sourceObjectId"] = item.SourceObjectId,
                ["battlefieldObjectId"] = item.SourceObjectId, ["battlefieldCardNo"] = context.CardNo,
                ["trigger"] = context.Kind, ["returnedObjectId"] = returned
            });
        var called = new GameEvent("RUNES_CALLED", $"召出 {runes.CalledRuneObjectIds.Count} 枚休眠符文",
            new Dictionary<string, object?>
            {
                ["playerId"] = player, ["sourceObjectId"] = item.SourceObjectId, ["reason"] = context.Kind,
                ["count"] = runes.CalledRuneObjectIds.Count, ["runeObjectIds"] = runes.CalledRuneObjectIds.ToArray(),
                ["returnedObjectId"] = returned
            });
        return unchanged with
        {
            PlayerZones = zones, CardObjects = cards,
            ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, zones),
            Events = runes.CalledRuneObjectIds.Count > 0 ? [effect, called] : [effect]
        };
    }
}
