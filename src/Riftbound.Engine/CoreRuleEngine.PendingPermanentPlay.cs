using System.Text.Json.Serialization;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed record PendingPermanentPlay(string ParentStackItemId, long Generation, PlayCardCommand Declaration,
    ObjectLocationState? OriginalLocation, ObjectBinding? OriginalBattlefield);

public sealed partial record StackItemState
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PendingPermanentPlay? PendingPermanent { get; init; }
}

public sealed partial class CoreRuleEngine
{
    // CN 354.2–3: the spell can still have other instructions or executions. Only reserve the card now.
    private static ResolutionResult StagePermanentPlay(MatchState state, PlayerIntent intent,
        PendingEffectPlayState pending, PlayCardCommand play)
    {
        if (!TryBuildPlayCardPlan(state, intent, play, out var plan, out var rejection)) return rejection;
        var id = play.SourceObjectId;
        var parentId = pending.Parent.StackItemId;
        // CN 124: bind the new chain object, even if this command also completes the parent.
        var cards = new Dictionary<string, CardObjectState>(state.CardObjects);
        AdvanceNonFieldObjectIdentity(cards, id);
        var slot = new StackItemState($"PENDING-{parentId}-{id}", intent.PlayerId, id,
            plan.Behavior.EffectKind, play.CardNo, [])
        {
            PendingPermanent = new(parentId, cards[id].ObjectGeneration, play, pending.OriginalLocation, pending.OriginalBattlefield)
        };
        var staged = state with { Tick = state.Tick + 1, CardObjects = cards, StackItems = [.. state.StackItems, slot],
            PlayerZones = RemoveSourceCardFromHand(state, intent.PlayerId, state.PlayerZones[intent.PlayerId], id),
            ObjectLocations = new Dictionary<string, ObjectLocationState>(state.ObjectLocations) { [id] = new(intent.PlayerId, "STACK") } };
        var added = new GameEvent("STACK_ITEM_PENDING", "效果打出的常驻牌等待确认", new Dictionary<string, object?> {
            ["stackItemId"] = slot.StackItemId, ["sourceObjectId"] = id, ["cardNo"] = play.CardNo,
            ["controllerId"] = intent.PlayerId, ["parentStackItemId"] = parentId });
        return FinishEffectPlay(staged, intent, pending, [added], id);
    }

    private static ResolutionResult ConfirmEffectPermanents(ResolutionResult result, PlayerIntent intent, PendingEffectPlayState pending)
    {
        if (!result.Accepted || result.State.PendingEffectPlay is not null) return result;
        foreach (var slot in result.State.StackItems.Where(s => s.PendingPermanent?.ParentStackItemId == pending.Parent.StackItemId))
        {
            var receipt = slot.PendingPermanent!;
            var id = slot.SourceObjectId;
            var player = slot.ControllerId;
            var state = result.State with { StackItems = result.State.StackItems.Where(s => s.StackItemId != slot.StackItemId).ToArray() };
            // The original zone still determines the spell's destination permission (CN 355.2.b).
            var permission = pending with { PlayerId = player,
                Sources = new Dictionary<string, long> { [id] = receipt.Generation },
                Parent = pending.Parent with { EffectPlayCompleted = true },
                OriginalLocation = receipt.OriginalLocation, OriginalBattlefield = receipt.OriginalBattlefield };
            // Requote against the completed spell and earlier confirmations. No payment was reserved on the chain.
            var confirmation = ResolvePlayCard(state with { Tick = state.Tick - 1, PendingEffectPlay = permission },
                intent with { PlayerId = player }, receipt.Declaration);
            if (confirmation.Accepted)
            {
                result = confirmation with { Events = [.. result.Events, .. confirmation.Events] };
                continue;
            }

            // CN 358.5: an invalidated declaration only undoes this play.
            var zones = NormalizeZonesForSeats(state);
            var owner = zones[player];
            zones[player] = pending.SourceZone == "GRAVEYARD" ? owner with { Graveyard = [.. owner.Graveyard, id] }
                : owner with { Banished = [.. owner.Banished, id] };
            state = state with { PlayerZones = zones, ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, zones) };
            result = result with { State = state, Snapshots = ResolutionResult.BuildSnapshots(state), Prompts = BuildCorePrompts(state),
                Events = [.. result.Events, new("EFFECT_PLAY_CANCELLED", "确认时已无法合法打出", new Dictionary<string, object?> {
                    ["sourceObjectId"] = id, ["parentStackItemId"] = receipt.ParentStackItemId })] };
        }
        return result;
    }

    internal static bool ValidPendingPermanent(MatchState state, StackItemState slot)
        => slot.PendingPermanent is not { } receipt
            || state.PendingEffectPlay is { SourceZone: "GRAVEYARD" or "BANISHED" } pending
                && pending.Parent.StackItemId == receipt.ParentStackItemId && StackObjectRules.IsSpell(pending.Parent)
                && !slot.SourceConfirmed && receipt.Declaration.SourceObjectId == slot.SourceObjectId
                && receipt.Declaration.CardNo == slot.CardNo
                && state.ObjectLocations.GetValueOrDefault(slot.SourceObjectId) is { Zone: "STACK" } location
                && location.PlayerId == slot.ControllerId
                && state.CardObjects.TryGetValue(slot.SourceObjectId, out var card)
                && card.CardNo == slot.CardNo && card.ObjectGeneration == receipt.Generation
                && CardBehaviorRegistry.TryGetByCardNo(slot.CardNo, out var behavior)
                && (behavior.PlaysSourceToBaseAsUnit || behavior.PlaysSourceToBaseAsEquipment);
}
