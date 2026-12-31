namespace Riftbound.Engine;

public sealed partial class MatchSession
{
    public long? TickForPublicPingTarget(string targetId)
    {
        if (string.IsNullOrWhiteSpace(targetId))
            return null;

        // Use the same displayed state as the snapshot during rewind and rule choices.
        var frame = Volatile.Read(ref rewindFrame);
        var current = CoreRuleEngine.VisibleRuleChoiceState(frame?.State ?? Volatile.Read(ref state), null);
        return ResolutionResult.IsPublicPingTarget(current, targetId) ? frame?.Tick ?? current.Tick : null;
    }
}

public sealed partial record ResolutionResult
{
    internal static bool IsPublicPingTarget(MatchState state, string targetId)
    {
        // A public chain item has its own ID even when its source card is private.
        if (state.StackItems.Any(item => item.StackItemId == targetId
            && !SkillSourceForViewer(state, item, ProjectionViewers.Spectator).HideFace))
            return true;

        if (!state.CardObjects.TryGetValue(targetId, out var card) || card.IsFaceDown)
            return false;

        // Allow only public table zones. Temporary permission to inspect a card
        // in a hand, deck or standby slot does not make it a table ping target.
        foreach (var zones in state.PlayerZones.Values)
        {
            if (zones.LegendZone.Contains(targetId, StringComparer.Ordinal)
                || zones.ChampionZone.Contains(targetId, StringComparer.Ordinal)
                || zones.Graveyard.Contains(targetId, StringComparer.Ordinal)
                || zones.Banished.Contains(targetId, StringComparer.Ordinal))
                return true;

            if (zones.Battlefields.Contains(targetId, StringComparer.Ordinal)
                && card.Tags.Contains(P6TokenFactoryCatalog.BattlefieldCardTag, StringComparer.Ordinal))
                return true;

            if ((zones.Base.Contains(targetId, StringComparer.Ordinal)
                    || zones.Battlefields.Contains(targetId, StringComparer.Ordinal))
                && (card.Tags.Contains(CardObjectTags.UnitCard, StringComparer.Ordinal)
                    || card.Tags.Contains(CardObjectTags.EquipmentCard, StringComparer.Ordinal)
                    || card.Tags.Contains(CardObjectTags.RuneCard, StringComparer.Ordinal)))
                return true;
        }
        return false;
    }
}
