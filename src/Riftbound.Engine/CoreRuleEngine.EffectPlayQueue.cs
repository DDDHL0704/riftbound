using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    internal const string EffectPermanentQueue = "EFFECT_PERMANENTS";

    internal static bool IsQueuedEffectPlay(PendingEffectPlayState? play)
        => play?.Parent.DeckPlaySequence is { Kind: EffectPermanentQueue, ParentCompleted: true };

    private static bool SelectingEffectCard(PendingEffectPlayState play)
        => play.Parent.DeckPlaySequence is { Kind: EffectPermanentQueue, ParentCompleted: false };

    // A single own-hand instruction takes its final choices in the same command. Still finish the parent before entry.
    private static bool CombinedHandPlay(PendingEffectPlayState p)
        => p is { SourceZone: "HAND", RevealedHand: null, Parent.RepeatExecutions: null }
            && SelectingEffectCard(p);

    private static string QueueActor(StackItemState parent, DeckPlaySequenceContext c, string owner)
        => c.Kind == "OPPONENT_REVEAL_PLAY" || PlaysAllLinkedArmamentUnits(parent) ? c.ControllerId : owner;

    private static DeckPlaySequenceContext NewEffectQueue(MatchState state, StackItemState item)
        => new(EffectPermanentQueue, new(item.SourceObjectId, state.CardObjects.GetValueOrDefault(item.SourceObjectId)?.ObjectGeneration ?? 0),
            item.CardNo, item.ControllerId, [], new Dictionary<string, IReadOnlyList<ObjectBinding>>(),
            new Dictionary<string, ObjectBinding>(), 0, 0);

    // CN 354.3: a declaration moves only the card. The current board determines all choices at confirmation.
    private static (MatchState State, StackItemState Parent) QueueEffectCards(MatchState state, PendingEffectPlayState p,
        IEnumerable<string> ids, List<GameEvent> events)
    {
        var parent = p.Parent;
        var c = (parent.DeckPlaySequence ?? NewEffectQueue(state, parent)) with { ExecutionIndex = parent.CompletedRepeatExecutions };
        var zones = NormalizeZonesForSeats(state);
        var cards = state.CardObjects.ToDictionary();
        var stack = state.StackItems.ToList();
        var queue = c.Queue.ToList();
        foreach (var id in ids)
        {
            var owner = p.SourceOwners?.GetValueOrDefault(id) ?? p.SourcePlayerId ?? p.RevealedHand?.OwnerId ?? p.PlayerId;
            queue.Add(AddDeckPlayPendingCard(parent, c, owner, new(id, p.Sources[id]), queue.Count,
                zones, cards, stack, events, p.SourceZone) with {
                    OriginalLocation = p.OriginalLocation, OriginalBattlefield = p.RevealedHand is { } hand
                        ? new(hand.BattlefieldId, hand.BattlefieldGeneration) : p.OriginalBattlefield });
        }
        return (state with { PlayerZones = zones, CardObjects = cards, StackItems = stack,
            ObjectLocations = DeckPlayLocations(state, zones, stack) }, parent with { DeckPlaySequence = c with { Queue = queue } });
    }

    private static StackResolutionResult QueueEffectPermanents(MatchState state, StackItemState item, StackResolutionResult result)
    {
        var sequence = item.DeckPlaySequence;
        if (sequence is not null && sequence.Kind != EffectPermanentQueue) return result;
        var parent = item;
        while (result.PendingEffectPlay is { } play)
        {
            var linked = PlaysAllLinkedArmamentUnits(play.Parent);
            if (!linked && (!StackObjectRules.IsSpell(play.Parent)
                || !CardBehaviorRegistry.TryGetByEffectKind(play.Parent.EffectKind, out var spell)
                || spell.EffectPlaySourceZone != (play.RevealedHand is null ? play.SourceZone : "OPPONENT_HAND")
                || play.SourceZone is not ("BANISHED" or "GRAVEYARD" or "HAND"))) return result;
            parent = play.Parent;
            sequence ??= NewEffectQueue(state, parent);
            parent = parent with { DeckPlaySequence = sequence };
            play = play with { Parent = parent };
            if (play.SourceZone == "HAND" || linked && play.Sources.Count > 1)
                return result with { PendingEffectPlay = play };

            var events = result.Events.ToList();
            var current = state with { PlayerZones = result.PlayerZones, CardObjects = result.CardObjects,
                ObjectLocations = result.ObjectLocations ?? state.ObjectLocations, StackItems = result.StackItems ?? state.StackItems };
            var ids = linked ? play.Sources.Keys : ActiveRepeatExecution(parent).TargetObjectIds.Where(play.Sources.ContainsKey);
            (current, parent) = QueueEffectCards(current, play, ids, events);
            sequence = parent.DeckPlaySequence!;
            state = current;
            var resumed = ResolveStackItemEffect(state, parent with { EffectPlayCompleted = true });
            result = resumed with { Events = [.. events, .. resumed.Events],
                TriggerQueue = [.. result.TriggerQueue, .. resumed.TriggerQueue],
                DestroyedUnitOwnerIds = [.. result.DestroyedUnitOwnerIds, .. resumed.DestroyedUnitOwnerIds] };
        }
        if (sequence is not { Queue.Count: > 0 }) return result;
        sequence = sequence with { ParentCompleted = true };
        parent = parent with { EffectPlayCompleted = true, DeckPlaySequence = sequence };
        var stack = (result.StackItems ?? state.StackItems).Where(i => i.StackItemId != parent.StackItemId).ToArray();
        return result with { StackItems = stack, PendingEffectPlay = DeckPlayPending(parent, sequence),
            ObjectLocations = DeckPlayLocations(state with { ObjectLocations = result.ObjectLocations ?? state.ObjectLocations }, result.PlayerZones, stack) };
    }

    private static IReadOnlyDictionary<string, ActionPromptDto> EffectSelectionPrompts(MatchState state, PendingEffectPlayState p)
    {
        var empty = p.Sources.Count == 0;
        var choice = new PendingCardChoiceState(p.ChoiceId, "EFFECT_PLAY", p.PlayerId, p.Optional ? 0 : 1, empty ? 0 : 1,
            p.Sources.Keys.Order(StringComparer.Ordinal).ToArray(), [],
            empty ? "没有符合条件的手牌，请选择不打出。" : "选择下一张要打出的牌。原效果结束后依次确认。",
            p.Parent.SourceObjectId, p.Parent.EffectKind);
        var own = ActionPromptBuilder.Build(state with { PendingCardChoice = choice }, p.PlayerId, true, choice.Reason,
            [CommandTypes.ChooseCards, CommandTypes.Surrender], includePlayReasons: !empty);
        if (empty)
            own = own with { Candidates = own.Candidates!.Select(c => c.Action == CommandTypes.ChooseCards
                ? c with { Label = "不打出" } : c).ToArray() };
        var waiting = p.SourceZone == "HAND" ? WaitingForEffectPlay : "等待对手选择要打出的牌";
        return state.Seats.Keys.ToDictionary(id => id, id => id == p.PlayerId ? own
            : ActionPromptBuilder.Build(state, id, false, waiting, ["WAIT", CommandTypes.Surrender]));
    }

    private static ResolutionResult SelectEffectCard(MatchState state, PlayerIntent intent, GameCommand command, PendingEffectPlayState p)
    {
        if (command is not ChooseCardsCommand choice || choice.ChoiceId != p.ChoiceId || choice.ChoiceWindow != "EFFECT_PLAY"
            || choice.ChosenObjectIds is not { } ids || ids.Count > 1 || ids.Count == 0 && !p.Optional
            || ids.Any(id => !EffectPlaySources(state, p.PlayerId).Contains(id)))
            return RejectWithCorePrompts(state, "请先选择本次打出的牌。", ErrorCodes.InvalidTarget);
        return ResumeEffectSelection(state, intent, p, ids, []);
    }

    private static ResolutionResult ResumeEffectSelection(MatchState state, PlayerIntent intent, PendingEffectPlayState p,
        IReadOnlyList<string> ids, List<GameEvent> events)
    {
        var (next, parent) = QueueEffectCards(state, p, ids, events);
        if (PlaysAllLinkedArmamentUnits(parent) && p.Sources.Count > 1)
        {
            var rest = ResolveAllLinkedArmamentUnits(next, parent).PendingEffectPlay!;
            next = next with { Tick = state.Tick + 1, PendingEffectPlay = rest };
            return new(true, null, next, events, ResolutionResult.BuildSnapshots(next), BuildCorePrompts(next));
        }
        var resumed = ResolvePassPriority(next with { PendingEffectPlay = null,
            StackItems = [.. next.StackItems, parent with { EffectPlayCompleted = true }] }, intent, forceResolve: true);
        return resumed with { Events = [.. events, .. resumed.Events] };
    }

    private static ResolutionResult SkipUnplayableQueueHeads(ResolutionResult result, PlayerIntent intent)
    {
        while (result.Accepted && result.State.PendingEffectPlay is { } play && IsQueuedEffectPlay(play))
        {
            var state = result.State;
            if (ActionPromptBuilder.PlayCardChoices(state, play.PlayerId).Any(option =>
                    EffectPlayDestinations(state, play.PlayerId, option.Behavior).Any(destination =>
                        !IsDeployedEquipment(option.Behavior) || DeployedEquipmentDestinationAllowed(state, option.Behavior, destination)))) break;
            result = FinishDeckPlaySequence(state, intent, play, result.Events);
        }
        return result;
    }

    private static bool ValidEffectSelection(MatchState state, PendingEffectPlayState p)
    {
        if (PlaysAllLinkedArmamentUnits(p.Parent)) return ValidAllLinkedArmamentUnitPlay(state, p);
        if (p.RevealedHand is { Choosing: true })
            return ValidRevealedHandPlay(state, p with { Parent = ActiveRepeatExecution(p.Parent) });
        if (!TryGetEffectPlayDefinition(p.Parent, out var b) || b.EffectPlaySourceZone != "HAND"
            || p.PlayerId != p.Parent.ControllerId || p.SourceZone != "HAND"
            || p.IgnoreBaseMana != b.EffectPlayIgnoreBaseMana
            || p.IgnoreBasePower != b.EffectPlayIgnoreBasePower || p.ManaReduction != b.EffectPlayManaReduction
            || p.DestinationPolicy != b.EffectPlayDestination || p.IgnoreAllCosts != b.EffectPlayIgnoreAllCosts
            || p.SourceOwners is not null || p.SourcePlayerId is not null || p.RevealedHand is not null) return false;
        return ValidPrivateHandSources(state, p, state.PlayerZones[p.PlayerId], b);
    }

    private static bool ValidEffectQueue(MatchState state, StackItemState parent, DeckPlaySequenceContext c)
    {
        var linked = PlaysAllLinkedArmamentUnits(parent);
        if (!TryGetEffectPlayDefinition(parent, out var b) || b.CardNo != parent.CardNo || c.CardNo != parent.CardNo
            || c.ControllerId != parent.ControllerId || !state.Seats.ContainsKey(c.ControllerId)
            || c.Source?.ObjectId != parent.SourceObjectId || c.Source.Generation < 0
            || !state.CardObjects.TryGetValue(c.Source.ObjectId, out var source) || source.ObjectGeneration < c.Source.Generation
            || b.EffectPlaySourceZone is not ("GRAVEYARD" or "BANISHED" or "HAND" or "OPPONENT_HAND")
            || (linked ? !ValidSimpleActivation(state, parent) : !StackObjectRules.IsSpell(parent))
            || c.ParentCompleted != parent.EffectPlayCompleted || c.Queue is null || c.PlayIndex < 0
            || (c.ParentCompleted ? c.PlayIndex >= c.Queue.Count : c.PlayIndex != 0)
            || c.Queue.Any(q => q?.Card is null) || c.Players is not { Count: 0 } || c.SelectionIndex != 0
            || c.ExecutionIndex < 0 || c.ExecutionIndex >= parent.EffectRepeatCount
            || c.Queue.Select(q => q.Card.ObjectId).Distinct().Count() != c.Queue.Count) return false;

        var slots = state.StackItems.Where(i => i.DeckPlayPendingCard?.ParentStackItemId == parent.StackItemId);
        if (!slots.Select(i => i.DeckPlayPendingCard!.Card).SequenceEqual(c.Queue.Skip(c.PlayIndex).Select(q => q.Card))) return false;
        var lastExecution = -1;
        for (var i = 0; i < c.Queue.Count; i++)
        {
            var q = c.Queue[i];
            var revealed = b.EffectPlaySourceZone == "OPPONENT_HAND";
            if (q.OriginZone != (revealed ? "HAND" : b.EffectPlaySourceZone) || q.BeforeBanishGeneration < 0
                || q.Card.Generation != q.BeforeBanishGeneration + (q.OriginZone == "BANISHED" ? 2 : 1) || q.ExecutionIndex < lastExecution
                || q.ExecutionIndex < 0 || q.ExecutionIndex >= parent.EffectRepeatCount
                || !state.CardObjects.TryGetValue(q.Card.ObjectId, out var card) || card.OwnerId != q.OwnerId
                || !state.Seats.ContainsKey(q.OwnerId)
                || i >= c.PlayIndex && (card.CardNo != q.CardNo || card.IsFaceDown || !EffectPlaySourceMatches(card, b))
                || (i < c.PlayIndex ? card.ObjectGeneration < q.Card.Generation - 1 : card.ObjectGeneration != q.Card.Generation)) return false;
            if (!revealed && b.EffectPlayDestination != "ORIGINAL_LOCATION" && (q.OriginalLocation is not null || q.OriginalBattlefield is not null))
                return false;
            lastExecution = q.ExecutionIndex;
            if (linked)
            {
                if (ActivatedArmamentExileGroup(state, parent)?.Objects.GetValueOrDefault(q.Card.ObjectId, -1) != q.Card.Generation - 1)
                    return false;
                continue;
            }
            var execution = ActiveRepeatExecution(parent with { CompletedRepeatExecutions = q.ExecutionIndex });
            if (revealed)
            {
                if (q.OwnerId == parent.ControllerId || q.OriginalLocation is not null || q.OriginalBattlefield is not { } field
                    || !execution.TargetObjectIds.SequenceEqual([field.ObjectId])
                    || execution.TargetGenerations?.GetValueOrDefault(field.ObjectId) != field.Generation) return false;
            }
            else if (q.OriginZone == "BANISHED")
            {
                if (execution.TargetObjectIds.FirstOrDefault() != q.Card.ObjectId
                    || execution.TargetGenerations?.GetValueOrDefault(q.Card.ObjectId) != q.BeforeBanishGeneration) return false;
            }
            else if (q.OwnerId != parent.ControllerId || q.OriginZone == "GRAVEYARD"
                && !execution.TargetObjectIds.Contains(q.Card.ObjectId)) return false;
        }
        return true;
    }
}
