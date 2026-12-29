using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    private static StackResolutionResult ResolveLastBreathDeckTopPlay(MatchState state, StackItemState item)
    {
        if (!ValidLastBreathBattlefieldDamageStack(state, item))
            throw new InvalidOperationException("Invalid captured last-breath deck play.");
        if (item.EffectPlayCompleted) return NoopStackResolutionResult(state);
        var player = item.ControllerId;
        var events = new List<GameEvent>();
        var result = BanishDeckTop(state, player, events, out var id);
        if (id is null) return result;
        var cards = result.CardObjects;
        var parent = item with { LastBreathBattlefieldDamage = item.LastBreathBattlefieldDamage! with { BanishedDeckTop = new(id, cards[id].ObjectGeneration) } };
        events.Add(CaptureOwnedBanishObservers(new("CARD_BANISHED", "绝念放逐主牌堆顶部的一张牌", new Dictionary<string, object?> {
            ["sourceObjectId"] = ResolutionResult.VisibleObjectIdForViewer(state, item.SourceObjectId, ProjectionViewers.Spectator),
            ["targetObjectId"] = id, ["cardNo"] = cards[id].CardNo, ["playerId"] = player, ["destinationZone"] = "BANISHED" }),
            result.PlayerZones, cards, player, [id]));
        // CN 354.3–4 / 323.1: finish the banishment, then let cleanup award victory before another play.
        if (WinningPlayerId(result.PlayerScores, EffectiveWinningScore(result.PlayerZones, cards)) is not null)
            return result;
        TryGetEffectPlayDefinition(parent, out var definition);
        var pending = EffectPlaySourceMatches(cards[id], definition)
            ? new PendingEffectPlayState($"EFFECT-PLAY:{state.Tick + 1}:{item.StackItemId}", player, parent, "BANISHED",
                new Dictionary<string, long> { [id] = cards[id].ObjectGeneration }, true, false, 0, "ANY", true) : null;
        return result with { PendingEffectPlay = pending };
    }

    // CN 432.1.b–c: direct banishment moves a card even from an exhausted deck.
    // Only a prior look or reveal limits the instruction to cards already there.
    private static StackResolutionResult BanishDeckTop(MatchState state, string player, List<GameEvent> events, out string? id)
    {
        var zones = NormalizeZonesForSeats(state);
        var own = zones[player];
        var cards = state.CardObjects.ToDictionary();
        var top = TakeTopCardWithBurnout(state, player, own, 0, cards);
        for (var i = 0; i < top.Burnouts.Count; i++)
            AddBurnoutEvents(events, state, player, top.Burnouts[i], i + 1);
        if (top.WinnerPlayerId is { } winner)
            events.Add(BuildScoreVictoryEvent(winner, EffectiveWinningScore(state)));

        own = own with { MainDeck = top.MainDeck, Graveyard = top.Graveyard };
        id = top.DrawnCards.FirstOrDefault();
        if (id is not null)
        {
            var card = cards[id];
            var restored = PrintedCardFactory.TryRestoreOutsidePlay(card, player, out var printed) ? printed : card;
            cards[id] = restored with { ObjectGeneration = card.ObjectGeneration, IsFaceDown = false };
            own = own with { Banished = [..own.Banished, id] };
        }
        zones[player] = own;
        return NoopStackResolutionResult(state) with {
            PlayerZones = zones, CardObjects = cards, Events = events, RngCursor = top.RngCursor,
            PlayerScores = top.Burnouts.Count == 0 ? state.PlayerScores : top.PlayerScores,
            WinnerPlayerId = top.WinnerPlayerId, ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, zones) };
    }

    internal static bool ValidLastBreathDeckTopPlay(MatchState state, PendingEffectPlayState p)
        => p.Parent.LastBreathBattlefieldDamage is { Kind: TriggerKinds.UnitLastBreathBanishDeckTopPlay, BanishedDeckTop: { } top }
            && ValidLastBreathBattlefieldDamageStack(state, p.Parent) && !p.Parent.EffectPlayCompleted
            && p.SourceZone == "BANISHED" && p.PlayerId == p.Parent.ControllerId && p.SourcePlayerId is null
            && p.IgnoreBaseMana && !p.IgnoreBasePower && !p.IgnoreAllCosts && p.ManaReduction == 0
            && p.Optional && p.DestinationPolicy == "ANY" && p.OriginalLocation is null && p.OriginalBattlefield is null
            && p.ViewedCardIds is null && p.RevealedHand is null && p.SourceReplay is null
            && p.Sources.Count == 1 && p.Sources.GetValueOrDefault(top.ObjectId, -1) == top.Generation
            && state.PlayerZones[p.PlayerId].Banished.Contains(top.ObjectId)
            && state.CardObjects.TryGetValue(top.ObjectId, out var card) && card.ObjectGeneration == top.Generation
            && card.OwnerId == p.PlayerId && card.ControllerId == p.PlayerId
            && state.ObjectLocations.GetValueOrDefault(top.ObjectId) is { Zone: "BANISHED" } place && place.PlayerId == p.PlayerId
            && TryGetEffectPlayDefinition(p.Parent, out var definition) && EffectPlaySourceMatches(card, definition);
}
