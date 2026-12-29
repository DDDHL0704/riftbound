using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    // The resolved play receipt already captures the source's entry generation.
    // Reuse it without exposing a link to a later private-zone incarnation.
    internal static ObjectBinding? PlayInstructionSource(MatchState state, StackItemState item)
        => state.CardPlays.Resolved.FirstOrDefault(play => play.PlayId == item.StackItemId
            && play.CardNo == item.CardNo && play.PlayerId == item.ControllerId
            && play.Source.ObjectId == item.SourceObjectId)?.Source;

    // CN 383.2.a.1: the paid optional cost is part of the trigger condition.
    // Use the same declaration predicate for capture, resolution and recovery.
    internal static bool SourceOptionalReadyPowerCostWasPaid(CardBehaviorDefinition behavior, StackItemState item)
    {
        var requiredTrait = RuneTrait.Normalize(behavior.SourceReadyPowerModifierAdditionalPowerTrait);
        return behavior.SourceReadyPowerModifierAdditionalPowerCost > 0
            && behavior.SourceReadyPowerModifierAmount != 0 && !string.IsNullOrWhiteSpace(requiredTrait)
            && item.OptionalCosts.Any(cost => TryParseSpendPowerOptionalCost(cost, out var amount, out var trait)
                && amount == behavior.SourceReadyPowerModifierAdditionalPowerCost
                && RuneTrait.Normalize(trait) == requiredTrait);
    }

    // CN 108.7.c, 129.4: a hand and the face of a face-down card are private. An effect can outlive its source's stay
    // in public, so a row whose source this viewer cannot see no longer names it, whatever kind of effect it is.
    // Effect ids are built from the source's id. A row that loses it is told apart by its place in the list.
    internal static IReadOnlyList<ContinuousEffectState> PublicContinuousEffects(MatchState state, string viewer)
        => state.CurrentContinuousEffects().Select(effect => {
            if (effect.SourceObjectId is { } source)
                return ResolutionResult.VisibleObjectIdForViewer(state, source, viewer) != "HIDDEN" ? effect : effect with {
                    EffectId = $"HIDDEN:{effect.Sequence}", SourceObjectId = "HIDDEN",
                    SourceDependencyObjectIds = effect.SourceDependencyObjectIds?.Select(id => id == source ? "HIDDEN" : id).ToArray() };
            if (effect.Scope != "GLOBAL") return effect;
            // A turn-wide row has no source field. Its text can still name one.
            var text = ResolutionResult.VisibleMetadataIdForViewer(state, effect.EffectId, viewer)!;
            return text == effect.EffectId ? effect : effect with { EffectId = $"{text}:{effect.Sequence}" };
        }).ToArray();

    // CN 124: an old skill cannot affect a later entry of the same physical card.
    private static CardObjectState? CurrentPlaySource(MatchState state, StackItemState item,
        IReadOnlyDictionary<string, PlayerZones> zones, IReadOnlyDictionary<string, CardObjectState> cards)
        => item.SourceConfirmed && PlayInstructionSource(state, item) is { } source
            && cards.TryGetValue(source.ObjectId, out var card)
            && card.ObjectGeneration == source.Generation && IsFaceUpNonStandbyUnit(card)
            && IsObjectOnField(zones, source.ObjectId) ? card : null;

    private static void ResolvePermanentPlaySourceInstructions(MatchState state, StackItemState item,
        CardBehaviorDefinition behavior, Dictionary<string, PlayerZones> zones,
        Dictionary<string, CardObjectState> cards, List<GameEvent> events)
    {
        if (CurrentPlaySource(state, item, zones, cards) is not { } card) return;
        var source = new ObjectBinding(card.ObjectId, card.ObjectGeneration);
        if (behavior.AddsRegisteredLegendWhileSourceOnField)
            AddRegisteredLegend(state, item, source, zones, cards, events);
        if (behavior.GrantsSourceEphemeralIfOpponentTurn && state.TurnPlayerId != item.ControllerId)
        {
            cards[source.ObjectId] = card with {
                Tags = card.Tags.Append(CardObjectTags.Ephemeral).Distinct(StringComparer.Ordinal).ToArray(),
                GrantedTags = (card.GrantedTags ?? []).Append(CardObjectTags.Ephemeral).Distinct(StringComparer.Ordinal).ToArray() };
            events.Add(new("KEYWORD_GRANTED", "打出技能给予来源瞬息", new Dictionary<string, object?> {
                ["sourceObjectId"] = source.ObjectId, ["targetObjectId"] = source.ObjectId,
                ["keyword"] = CardObjectTags.Ephemeral }));
        }
        if (behavior.RecyclesSourceIfPlayedFromStandby && item.PlayedFromStandby is not null
            && TryMoveTargetToOwnerMainDeck(state, zones, cards, source.ObjectId, "BOTTOM", out var owner, out _))
            events.Add(CaptureRecycleObservers(new("CARDS_RECYCLED", "打出技能回收来源单位", new Dictionary<string, object?> {
                ["playerId"] = item.ControllerId, ["ownerPlayerId"] = owner,
                ["sourceObjectId"] = source.ObjectId, ["cardIds"] = new[] { source.ObjectId },
                ["count"] = 1, ["destinationZone"] = "MAIN_DECK" }), zones, cards));
    }
}
