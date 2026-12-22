using Riftbound.Contracts;

namespace Riftbound.Engine;

// Last-known information survives the cost's zone transition, including token removal.
public sealed record RecycledUnitReceipt(string ObjectId, long Generation, int Power);

public sealed partial class CoreRuleEngine
{
    private static bool HasRecycleOtherUnitCost(StackItemState item)
        => item.RecastContext?.Kind == TriggerKinds.UnitConquestRecycleFriendlyPlayGraveyardMechanicalUnit;

    private static string[] RecyclingChoices(MatchState state, StackItemState parent)
        => state.CardObjects.Values.Where(card => card.ObjectId != parent.SourceObjectId
            && card.ControllerId == parent.ControllerId && IsFaceUpNonStandbyUnit(card)
            && IsObjectOnField(state.PlayerZones, card.ObjectId))
            .Select(card => card.ObjectId).Order(StringComparer.Ordinal).ToArray();

    internal static bool ValidRecycledUnit(StackItemState parent)
        => parent.RecastContext is { Kind: TriggerKinds.UnitConquestRecycleFriendlyPlayGraveyardMechanicalUnit } context
            && ValidRecastContext(context, parent.EffectKind, parent.CardNo)
            && parent.RecycledUnit is { Power: >= 0, Generation: >= 0 } receipt
            && !string.IsNullOrWhiteSpace(receipt.ObjectId) && receipt.ObjectId != parent.SourceObjectId;

    // CN 383.3.b: "回收另一名友方单位，以此…" is the skill's cost and is paid while confirming it.
    private static ResolutionResult PayRecycleOtherUnitCost(MatchState state, StackItemState item, string id)
    {
        var zones = NormalizeZonesForSeats(state);
        var cards = state.CardObjects.ToDictionary(x => x.Key, x => x.Value);
        var card = cards[id];
        var power = Math.Max(0, ResolutionResult.SnapshotEffectivePower(state, card, state.ObjectLocations.GetValueOrDefault(id)));
        if (!TryMoveTargetToOwnerMainDeck(state, zones, cards, id, "BOTTOM", out var owner, out _))
            return RejectWithCorePrompts(state, "无法支付回收单位费用。", ErrorCodes.InvalidTarget);
        var recycled = CaptureRecycleObservers(new("CARDS_RECYCLED", "已回收所选单位，按离场前战力减少再次打出的法力费用", new Dictionary<string, object?>
        {
            ["playerId"] = item.ControllerId, ["ownerPlayerId"] = owner,
            ["sourceObjectId"] = ResolutionResult.VisibleObjectIdForViewer(state, item.SourceObjectId, ProjectionViewers.Spectator), ["cardIds"] = new[] { id },
            ["count"] = 1, ["recycledUnitPower"] = power, ["destinationZone"] = "MAIN_DECK",
            ["reason"] = item.RecastContext!.Kind
        }), zones, cards);
        return CompleteTriggerCostAfterCleanup(state, zones, cards,
            item with { RecycledUnit = new(id, card.ObjectGeneration, power) },
            new(new(item.SourceObjectId, TriggerCostSourceGeneration(item))), [recycled]);
    }
}
