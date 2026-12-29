using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    private static TriggerSpec? AttackDeckPlaySpec(string? cardNo) => SourceUnitPlayedTriggerSpecRules.TriggersForCard(cardNo)
        .FirstOrDefault(t => t.Kind == TriggerKinds.UnitAttackRevealBanishPlay && t.Timing == TriggerTimings.UnitAttack
            && t.RevealSourceZone == TriggerZones.MainDeck && t.RevealCount is > 0 && t.BanishCount == 1 && t.PlayCount == 1
            && t.PlayDestinationZone == TriggerZones.Stack && t.RecycleDestinationZone == TriggerZones.MainDeck
            && t.Optional == true && t.PayPlayPowerCosts == true && t.PlayUnitAtSourceLocation == true);

    private static TriggerQueueItemState[] CaptureAttackDeckPlayTriggers(MatchState state, IEnumerable<string> attackers,
        string battlefield, string timing, string? returnFocusPlayer = null)
    {
        var queue = new List<TriggerQueueItemState>();
        foreach (var id in attackers.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (!state.CardObjects.TryGetValue(id, out var source) || !IsFaceUpNonStandbyUnit(source)) continue;
            foreach (var instance in AttachedRuleTextRules.Instances(state, source))
            {
                if (AttackDeckPlaySpec(instance.CardNo) is null) continue;
                queue.Add(new(StackObjectRules.TriggerId("attack-deck", state.Tick + 1, new { source = id, abilityInstance = instance.Id }), source.ControllerId!, id,
                    FieldTriggerEffect, "BATTLE_ROLES_ESTABLISHED", timing) {
                    FieldContext = new(instance.CardNo, "ATTACK_DECK_PLAY", source.ObjectGeneration, battlefield, returnFocusPlayer) {
                        SourceLocation = new(source.ControllerId!, "BATTLEFIELD", battlefield), Origin = instance.Origin,
                        SourceTokenFactoryCardNo = IsTokenObject(source) ? source.TokenFactoryCardNo ?? source.CardNo : null } });
            }
        }
        return queue.ToArray();
    }

    private static bool IsOptionalDeckReveal(StackItemState item) => item.FieldContext?.Kind == "ATTACK_DECK_PLAY";

    private static StackResolutionResult ResolveAttackDeckPlay(MatchState state, StackItemState item)
    {
        if (item.EffectPlayCompleted) return NoopStackResolutionResult(state);
        // CN 383.3.a: whether to reveal was decided when the skill was confirmed. The card's second
        // "你可以选择" (banish one and play it) is still decided here (383.3.a.3).
        TryGetEffectPlayDefinition(item, out var definition);
        return BeginDeckPlaySequence(state, item, definition);
    }

    private static string? AttackDeckPlayHere(MatchState state, PendingEffectPlayState pending)
        => pending.Parent.FieldContext is { Kind: "ATTACK_DECK_PLAY" } field
            && pending.Sources.Keys.SingleOrDefault() is { } chosen && state.CardObjects.TryGetValue(chosen, out var card)
            && card.Tags.Contains(CardObjectTags.UnitCard)
            && (pending.OriginalLocation ?? (field.SourceCeasedToExist ? null
                : CombatMightSourceLocation(state, pending.Parent.SourceObjectId, field.SourceGeneration))) is { Zone: "BATTLEFIELD" } location
            ? "BATTLEFIELD:" + location.BattlefieldObjectId : null;

    private static bool IsAttackDeckPlayDestination(MatchState state, string player, string destination)
        => state.PendingEffectPlay is { Parent.FieldContext.Kind: "ATTACK_DECK_PLAY" } pending
            && pending.PlayerId == player && destination == AttackDeckPlayHere(state, pending);
}
