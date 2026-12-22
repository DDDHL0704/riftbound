using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    private static IReadOnlyList<string> ChoosePrivateHandDiscards(MatchState state, string player, int discardCount, string reason)
    {
        var hand = state.PlayerZones[player].Hand.Order(StringComparer.Ordinal).ToList();
        var chosen = new List<string>();
        for (var i = 0; i < Math.Min(discardCount, state.PlayerZones[player].Hand.Count); i++)
        {
            var selected = RuleChoices.Value!.Choose(player, reason, hand.Select((id, index) =>
                new RuleChoiceOption("HAND:" + index, state.CardObjects[id].CardNo is { } no
                    ? OfficialCardSourceIdentityGroups.DisplayName(no) : "手牌", [id])).ToArray(),
                kind: "PRIVATE_HAND_DISCARD", preview: state);
            var id = hand[int.Parse(selected["HAND:".Length..], System.Globalization.CultureInfo.InvariantCulture)];
            chosen.Add(id); hand.Remove(id);
        }
        return chosen;
    }

    // Discard is an instruction, not a cost: an empty hand does not prevent
    // the subsequent draw. Collect private decisions before publishing cards.
    private static StackResolutionResult ResolvePrivateDiscardDraw(MatchState state, StackItemState item,
        int discardCount, int drawCount, string? discardingPlayer = null)
    {
        var player = discardingPlayer ?? item.ControllerId;
        var zones = NormalizeZonesForSeats(state);
        var cards = state.CardObjects.ToDictionary();
        var chosen = ChoosePrivateHandDiscards(state, player, discardCount,
            drawCount > 0 ? "选择弃置的手牌，然后抽牌。" : "选择弃置的手牌。");
        var events = new List<GameEvent>();
        var pools = state.RunePools.ToDictionary();
        var discarded = ResolveHandDiscards(state, zones, cards, pools, player, chosen, events).Discarded;
        foreach (var id in discarded)
        {
            var description = discardingPlayer is null ? "技能弃置手牌"
                : $"{player} 弃置了{(cards[id].CardNo is { } no ? OfficialCardSourceIdentityGroups.DisplayName(no) : id)}";
            events.Add(new("CARD_DISCARDED", description, new Dictionary<string, object?> {
                ["playerId"] = player, ["sourceObjectId"] = item.SourceObjectId,
                ["targetObjectId"] = id, ["destinationZone"] = "GRAVEYARD" }));
        }
        ResolveHandCardsDiscardedReadyPowerTriggers(zones, cards, player, "CARD_DISCARDED", item.SourceObjectId, discarded, events);
        var effects = MarkPlayerDiscardedHandCardsThisTurn(state.UntilEndOfTurnEffects, player, discarded, zones);
        var current = state with { PlayerZones = zones, CardObjects = cards, UntilEndOfTurnEffects = effects };
        var draw = ApplyDrawToPlayer(current, zones, cards, state.PlayerScores, player, drawCount,
            state.RngCursor, events, deferNormalVictory: true);
        var visibleSource = ResolutionResult.VisibleObjectIdForViewer(current, item.SourceObjectId, ProjectionViewers.Spectator);
        for (var i = 0; i < events.Count; i++)
            if (Equals(events[i].Payload.GetValueOrDefault("sourceObjectId"), item.SourceObjectId))
                events[i] = events[i] with { Payload = new Dictionary<string, object?>(events[i].Payload) {
                    ["sourceObjectId"] = visibleSource } };
        return NoopStackResolutionResult(state) with { PlayerZones = zones, CardObjects = cards, RunePools = pools,
            UntilEndOfTurnEffects = effects, PlayerScores = draw.PlayerScores, WinnerPlayerId = draw.WinnerPlayerId,
            RngCursor = draw.RngCursor, Events = events, ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, zones) };
    }
}
