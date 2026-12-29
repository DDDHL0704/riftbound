using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed record RecastTriggerContext(string CardNo, string Kind, long SourceGeneration, string BattlefieldId)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public NamedConquestActivationOrigin? Activation { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RuleTextInstanceBinding? Origin { get; init; }
}
public sealed record AfterPlayRecycleInstruction(string SourceObjectId, string CardNo, string TriggerKind, long SourceGeneration);

public sealed partial class CoreRuleEngine
{
    internal const string RecastTriggerEffect = "EFFECT_PLAY_TRIGGER";

    private static TriggerSpec? RecastSpec(string cardNo, string kind)
    {
        if (kind is TriggerKinds.UnitConquestPlayLowCostGraveyardSpellRecycle or TriggerKinds.UnitConquestRecycleFriendlyPlayGraveyardMechanicalUnit
            && UnitConquestTriggerSpecRules.TryGetTrigger(cardNo, t => t.Kind == kind && UnitConquestTriggerSpecRules.IsSupportedUnitConquestTrigger(t), out var conquest)) return conquest;
        return kind != TriggerKinds.SourceUnitPlayedPlayLowCostGraveyardSpellRecycle ? null : SourceUnitPlayedTriggerSpecRules.TriggersForCard(cardNo).FirstOrDefault(t => t.Kind == kind
            && SourceUnitPlayedTriggerSpecRules.IsSupportedSourceUnitPlayedTrigger(t));
    }

    private static TriggerSpec? RecastSpec(StackItemState parent)
        => parent.RecastContext is { } context ? RecastSpec(context.CardNo, context.Kind)
            : parent.SourceConfirmed && CardBehaviorRegistry.TryGetByEffectKind(parent.EffectKind, out var unit)
                && unit.PlaysSourceToBaseAsUnit && unit.CardNo == parent.CardNo
                    ? RecastSpec(parent.CardNo, TriggerKinds.SourceUnitPlayedPlayLowCostGraveyardSpellRecycle) : null;

    internal static bool ValidRecastContext(RecastTriggerContext context, string effect, string? cardNo = null)
        => effect == RecastTriggerEffect && context.SourceGeneration >= 0 && !string.IsNullOrWhiteSpace(context.BattlefieldId) && (cardNo is null || context.CardNo == cardNo)
            && (context.Kind is TriggerKinds.UnitConquestPlayLowCostGraveyardSpellRecycle or TriggerKinds.UnitConquestRecycleFriendlyPlayGraveyardMechanicalUnit) && RecastSpec(context.CardNo, context.Kind) is not null;

    internal static bool EffectPlayAllowsBehavior(MatchState state, string player, CardBehaviorDefinition behavior)
        => state.PendingEffectPlay is { } p && p.PlayerId == player
            && (!IsStandbyHandPlayHere(p.Parent) || StandbyRules.HasPrintedKeyword(behavior.CardNo))
            && (TryGetEffectPlayDefinition(p.Parent, out var definition) && definition.EffectPlayAllowsAnyCard
                ? behavior.PlaysSourceToBaseAsUnit || behavior.PlaysSourceToBaseAsEquipment || IsSpellPlayBehavior(behavior)
                : definition is { EffectPlaySourceZone: "BANISHED" }
                    or { DeckPlayKind: "SINGLE_PRIVATE_UNIT_OR_GEAR_PLAY" or OwnedUnitReplayKind }
                ? behavior.PlaysSourceToBaseAsUnit || behavior.PlaysSourceToBaseAsEquipment
                : p.DestinationPolicy == "STACK" ? IsSpellPlayBehavior(behavior) : behavior.PlaysSourceToBaseAsUnit);

    private static bool RecastSourceAllowed(MatchState state, string player, CardObjectState card, TriggerSpec spec)
        => spec.Kind == TriggerKinds.UnitConquestRecycleFriendlyPlayGraveyardMechanicalUnit
            ? card.ControllerId == player && card.Tags.Contains(CardObjectTags.UnitCard) && card.Tags.Contains("机械")
                && CardBehaviorRegistry.TryGetByCardNo(card.CardNo ?? "", out var unit) && unit.PlaysSourceToBaseAsUnit
            : card.ControllerId == player && card.Tags.Contains(CardObjectTags.SpellCard)
            && CardBehaviorRegistry.TryGetByCardNo(card.CardNo ?? "", out var spell) && IsSpellPlayBehavior(spell)
            && (spec.MaximumPlayedCardManaCost is not { } max || EffectiveCardManaCost(card, spell) <= max)
            && (spec.RequiresPlayedCardManaCostLessThanCurrentScore != true || EffectiveCardManaCost(card, spell) < state.PlayerScores.GetValueOrDefault(player));

    private static IReadOnlyList<TriggerQueueItemState> CaptureConquestRecasts(MatchState state, string player,
        string battlefield, IReadOnlyList<string> units, long tick, NamedConquestActivationOrigin? activation = null,
        string? observedEventKind = null)
    {
        var eventKind = observedEventKind ?? ConquestCaptureReason(activation);
        var queue = new List<TriggerQueueItemState>();
        foreach (var id in units.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (!state.CardObjects.TryGetValue(id, out var source) || source.IsFaceDown
                || !source.Tags.Contains(CardObjectTags.UnitCard) || source.ControllerId != player
                || BattlefieldLocalRules.AtUnit(state, id)?.ObjectId != battlefield) continue;
            foreach (var instance in AttachedRuleTextRules.Instances(state, source))
            {
                var spec = RecastSpec(instance.CardNo, TriggerKinds.UnitConquestPlayLowCostGraveyardSpellRecycle)
                    ?? RecastSpec(instance.CardNo, TriggerKinds.UnitConquestRecycleFriendlyPlayGraveyardMechanicalUnit);
                if (spec is null) continue;
                var repeats = ResolveUnitConquestEffectRepeatCount(state.PlayerZones, state.CardObjects, state.ObjectLocations, player, battlefield, eventKind);
                for (var i = 0; i < repeats; i++) queue.Add(new(StackObjectRules.TriggerId(
                    "recast", tick, new { battlefield, source = id, repeat = i, instance = instance.Id }), player, id,
                    RecastTriggerEffect, eventKind, TimingStates.NeutralOpen) {
                    RecastContext = new(instance.CardNo, spec.Kind, source.ObjectGeneration, battlefield) {
                        Activation = activation, Origin = instance.Origin } });
            }
        }
        return queue;
    }

    // CN 383.3.a and 355.10.a: whether to use the skill, and which public graveyard card it plays, are both
    // decided at confirmation, so that both players respond to a known choice. A played unit's own skill
    // uses the shared permanent-target confirmation instead.
    private static bool NeedsRecastTarget(StackItemState item)
        => item.RecastContext is not null && item.TargetGenerations is null;

    private static PendingCardChoiceState RecastTargetChoice(MatchState state, StackItemState item)
    {
        var spec = RecastSpec(item)!;
        var legal = state.PlayerZones[item.ControllerId].Graveyard
            .Where(id => state.CardObjects.TryGetValue(id, out var card) && RecastSourceAllowed(state, item.ControllerId, card, spec))
            .Order(StringComparer.Ordinal).ToArray();
        return new("RECAST-TARGET:" + item.StackItemId, "TRIGGER_CONFIRMATION", item.ControllerId, 0, 1, legal, legal,
            HasRecycleOtherUnitCost(item)
                ? "选择你废牌堆中的一名机械单位，或不选以放弃；接着选择回收哪名友方单位作为费用。"
                : "选择你废牌堆中的一个法术，或不选以放弃；双方响应后打出它，符能费用仍需支付。",
            item.SourceObjectId, item.EffectKind) { ResolvingStackItemId = item.StackItemId };
    }

    private static ResolutionResult PrepareRecastTarget(ResolutionResult result, StackItemState item)
    {
        var choice = RecastTargetChoice(result.State, item);
        // CN 403.4, 383.3.b.1: without a card to play, or a unit to recycle for it, the skill cannot be confirmed.
        if (choice.LegalObjectIds.Count == 0
            || HasRecycleOtherUnitCost(item) && RecyclingChoices(result.State, item).Length == 0)
            return PrepareTriggerConfirmation(DiscardUnconfirmedTrigger(result, item));
        var state = result.State with { PendingCardChoice = choice, PriorityPlayerId = null, ActivePlayerId = item.ControllerId };
        return result with { State = state, Snapshots = ResolutionResult.BuildSnapshots(state), Prompts = BuildCorePrompts(state) };
    }

    private static bool ValidRecastTargetChoice(MatchState state, PendingCardChoiceState choice)
    {
        var item = state.StackItems.FirstOrDefault(i => i.StackItemId == choice.ResolvingStackItemId);
        if (item is null || !NeedsRecastTarget(item)
            || !ValidRecastContext(item.RecastContext!, item.EffectKind, item.CardNo)) return false;
        var expected = RecastTargetChoice(state, item);
        return choice.ChoiceId == expected.ChoiceId && choice.ChoiceWindow == expected.ChoiceWindow
            && choice.PlayerId == expected.PlayerId && choice.SourceObjectId == expected.SourceObjectId
            && choice.EffectKind == expected.EffectKind && choice.RequiredCount == 0 && choice.MaxCount == 1
            && choice.LegalObjectIds.SequenceEqual(expected.LegalObjectIds)
            && choice.ContextObjectIds.SequenceEqual(expected.ContextObjectIds);
    }

    // An unconfirmed skill cannot be waiting for responses; a confirmed one names exactly one card.
    internal static bool ValidRecastTarget(MatchState state, StackItemState item)
        => item.TargetGenerations is not { } generations ? item.TargetObjectIds.Count == 0 && state.PriorityPlayerId is null
            : item.TargetObjectIds.Count == 1 && generations.Count == 1
                && generations.GetValueOrDefault(item.TargetObjectIds[0], -1) >= 0;

    private static StackResolutionResult BeginRecastPlay(MatchState state, StackItemState parent)
    {
        var spec = RecastSpec(parent)!;
        // CN 359.3.e.2: the confirmed card is not played if it left the graveyard, returned as a new object,
        // or no longer meets the skill's cost condition.
        if (parent.TargetObjectIds.SingleOrDefault() is not { Length: > 0 } target
            || !StackObjectRules.ReferencesCurrentObject(state, parent, target)
            || !state.PlayerZones[parent.ControllerId].Graveyard.Contains(target)
            || !RecastSourceAllowed(state, parent.ControllerId, state.CardObjects[target], spec))
            return ResolveStackItemEffect(state, parent with { EffectPlayCompleted = true });
        var mechanical = HasRecycleOtherUnitCost(parent);
        var pending = new PendingEffectPlayState($"EFFECT-PLAY:{state.Tick + 1}:{parent.StackItemId}", parent.ControllerId, parent,
            "GRAVEYARD", new Dictionary<string, long> { [target] = state.CardObjects[target].ObjectGeneration },
            !mechanical, false, parent.RecycledUnit?.Power ?? 0, mechanical ? "ANY" : "STACK", Optional: false);
        return NoopStackResolutionResult(state) with { PendingEffectPlay = pending };
    }

    // 禁忌秘术 RAD·010, errata: “然后将此牌放逐” is about the spell on the chain (CN 391.3.a), so countering it banishes it, too.
    private static bool BanishesAfterPlay(StackItemState item)
        => item.AfterPlayRecycle?.TriggerKind == TriggerKinds.ControllerHighCostGraveyardPlaySource;

    private static AfterPlayRecycleInstruction? RecycleInstructionFor(MatchState state)
    {
        if (state.PendingEffectPlay?.Parent is { HighCostPlayObserver: { } highCost } trigger
            && HighCostGraveyardPlayBehavior(highCost.CardNo).HighCostGraveyardPlayBanishSource)
            return new(trigger.SourceObjectId, highCost.CardNo, TriggerKinds.ControllerHighCostGraveyardPlaySource, highCost.Source.Generation);
        if (state.PendingEffectPlay is not { } pending || RecastSpec(pending.Parent) is not { } spec
            || spec.Kind == TriggerKinds.UnitConquestRecycleFriendlyPlayGraveyardMechanicalUnit) return null;
        return new(pending.Parent.SourceObjectId, pending.Parent.CardNo, spec.Kind,
            pending.Parent.RecastContext?.SourceGeneration ?? state.CardObjects.GetValueOrDefault(pending.Parent.SourceObjectId)?.ObjectGeneration ?? 0);
    }

    // Resolve and counter paths both leave the chain. Apply the originating instruction
    // before completed-play observers (Jhin), with one owner-correct zone transition.
    private static StackResolutionResult FinishRecycledPlays(MatchState before, StackItemState item,
        StackResolutionResult result, bool deferred)
    {
        var exited = before.StackItems.Where(s => result.CounteredStackItemIds.Contains(s.StackItemId)).ToList();
        if (!deferred && result.CompletedCardPlayIds?.Contains(item.StackItemId) != true && item.PlayCost is not null
            && result.PendingCardChoice is null && result.PendingEffectPlay is null && result.PendingPayment is null && result.PendingHandChoice is null)
            exited.Add(item);
        var marked = exited.DistinctBy(s => s.StackItemId).Where(s => s.AfterPlayRecycle is not null && !BanishesAfterPlay(s)).ToArray();
        if (marked.Length == 0) return result;
        var zones = result.PlayerZones.ToDictionary(x => x.Key, x => x.Value);
        var cards = result.CardObjects.ToDictionary(x => x.Key, x => x.Value);
        var events = result.Events.ToList();
        foreach (var played in marked)
        {
            var instruction = played.AfterPlayRecycle!;
            if (!cards.TryGetValue(played.SourceObjectId, out var card)) continue;
            var owner = NonFieldDestinationOwner(zones, card, played.ControllerId);
            var own = zones[owner];
            if (!own.Graveyard.Contains(card.ObjectId) && !own.Banished.Contains(card.ObjectId) && !own.Hand.Contains(card.ObjectId)) continue;
            zones[owner] = own with { Graveyard = RemoveFromZone(own.Graveyard, card.ObjectId),
                Banished = RemoveFromZone(own.Banished, card.ObjectId), Hand = RemoveFromZone(own.Hand, card.ObjectId),
                MainDeck = own.MainDeck.Append(card.ObjectId).Distinct(StringComparer.Ordinal).ToArray() };
            ResetCardOutsidePlay(zones, cards, card.ObjectId, card, owner);
            events.Add(CaptureRecycleObservers(new("CARDS_RECYCLED", "按再次打出效果回收法术", new Dictionary<string, object?>
                { ["playerId"] = played.ControllerId, ["ownerPlayerId"] = owner, ["sourceObjectId"] = instruction.SourceObjectId,
                    ["cardIds"] = new[] { card.ObjectId }, ["count"] = 1, ["reason"] = instruction.TriggerKind,
                    ["destinationZone"] = "MAIN_DECK" }), zones, cards));
        }
        return result with { PlayerZones = zones, CardObjects = cards, Events = events,
            ObjectLocations = ReconcileObjectLocations(result.ObjectLocations ?? before.ObjectLocations, zones) };
    }

    private static IReadOnlyList<GameEvent> RecastPlayedEvents(MatchState state, PendingEffectPlayState pending, PlayCardCommand command)
    {
        if (RecastSpec(pending.Parent) is not { } spec) return [];
        if (pending.Parent.RecycledUnit is not null) return [];
        var sourcePlay = spec.Kind == TriggerKinds.SourceUnitPlayedPlayLowCostGraveyardSpellRecycle;
        var card = state.CardObjects[command.SourceObjectId];
        var payload = new Dictionary<string, object?> { ["playerId"] = pending.PlayerId,
            ["sourceObjectId"] = pending.Parent.SourceObjectId, ["sourceCardNo"] = pending.Parent.CardNo,
            ["unitCardNo"] = pending.Parent.CardNo, ["effectId"] = spec.Kind, ["targetObjectId"] = command.SourceObjectId,
            ["reason"] = sourcePlay ? TriggerTimings.SourceUnitPlayed : "BATTLEFIELD_CONQUERED" };
        if (pending.Parent.RecastContext is { } context) payload["battlefieldObjectId"] = context.BattlefieldId;
        var play = new Dictionary<string, object?>(payload) { ["playedObjectId"] = command.SourceObjectId,
            ["playedCardNo"] = command.CardNo, ["playedCardManaCost"] = card.ManaCost,
            ["sourceZone"] = "GRAVEYARD", ["destinationZone"] = "STACK", ["ignorePlayManaCost"] = true, ["payPlayPowerCosts"] = true };
        if (command.TargetObjectIds.Count > 0) play["targetObjectIds"] = command.TargetObjectIds.ToArray();
        return [new(sourcePlay ? "SOURCE_UNIT_PLAYED_EFFECT_ACTIVATED" : "UNIT_CONQUEST_EFFECT_ACTIVATED", "已选择再次打出的法术", payload),
            new("CARD_PLAYED_FROM_GRAVEYARD", "从废牌堆正式打出法术，等待响应", play)];
    }

    internal static bool ValidRecastPending(MatchState state, PendingEffectPlayState pending)
        => IsUnitEventSelfGraveSpellPlay(pending.Parent) ? ValidSelfGraveSpellPlay(state, pending)
            : RecastSpec(pending.Parent) is not null && pending.PlayerId == pending.Parent.ControllerId
            && state.Seats.ContainsKey(pending.PlayerId) && state.PlayerZones.TryGetValue(pending.PlayerId, out var zones)
            && (pending.Parent.RecastContext is not { } context || ValidRecastContext(context, pending.Parent.EffectKind, pending.Parent.CardNo))
            && (pending.Parent.RecastContext?.Kind == TriggerKinds.UnitConquestRecycleFriendlyPlayGraveyardMechanicalUnit) == (pending.Parent.RecycledUnit is not null)
            && pending.SourceZone == "GRAVEYARD" && !pending.IgnoreBasePower && !pending.Optional
            && (pending.Parent.RecycledUnit is { } recycled
                ? ValidRecycledUnit(pending.Parent) && pending.DestinationPolicy == "ANY" && !pending.IgnoreBaseMana
                    && pending.ManaReduction == recycled.Power
                : pending.DestinationPolicy == "STACK" && pending.IgnoreBaseMana && pending.ManaReduction == 0)
            && pending.ViewedCardIds is null && !pending.Parent.EffectPlayCompleted
            && pending.Sources.Count == 1 && pending.Parent.TargetObjectIds.SequenceEqual(pending.Sources.Keys)
            && pending.Sources.All(s => pending.Parent.TargetGenerations?.GetValueOrDefault(s.Key, -1) == s.Value
                && zones.Graveyard.Contains(s.Key)
                && state.CardObjects.TryGetValue(s.Key, out var card) && card.ObjectGeneration == s.Value);

    internal static bool ValidRecycleInstruction(AfterPlayRecycleInstruction instruction)
        => !string.IsNullOrWhiteSpace(instruction.SourceObjectId) && instruction.SourceGeneration >= 0
            && instruction.TriggerKind != TriggerKinds.UnitConquestRecycleFriendlyPlayGraveyardMechanicalUnit
            && (instruction.TriggerKind == TriggerKinds.ControllerHighCostGraveyardPlaySource
                ? HighCostPlaysSourceFromGraveyard(instruction.CardNo) && HighCostGraveyardPlayBehavior(instruction.CardNo).HighCostGraveyardPlayBanishSource
                : RecastSpec(instruction.CardNo, instruction.TriggerKind) is not null);
}
