using System.Text.Json.Serialization;
using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DeckObservationInstruction(StackItemState Parent, string PlayerId, string Kind, int ExecutionIndex,
    IReadOnlyList<ObjectBinding> Seen)
{
    public bool SelectionReveal {get;init;}
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BeforeDeckRevealLookContext? BeforeReveal { get; init; }
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ObservedDeckPlayContext(string Id, DeckObservationInstruction Instruction, ObjectBinding Card,
    string CardNo, int PowerCost, long CapturedTick);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ObservedDeckPlayPermission(ObservedDeckPlayContext Context,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PendingEffectPlayState? Suspended = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DeckObservationView(string PlayerId, bool Public, IReadOnlyDictionary<string,long> Cards)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DeckZone { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DeckOwnerId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BeforeDeckRevealLookContext? BeforeReveal { get; init; }
}

public sealed partial class CoreRuleEngine
{
    private static bool IsMovementRevealObservation(StackItemState parent)
        => parent.MovementObserver is { } movement
            && UnitMovedTriggerSpecRules.TryGetTrigger(movement.CardNo,
                spec => spec.Kind == movement.Kind && UnitMovedTriggerSpecRules.IsMovementRevealTrigger(spec), out _);
    internal const string ObservedDeckPlayEffect="OBSERVED_DECK_UNIT_PLAY_PERMISSION";
    private static readonly Lazy<IReadOnlyDictionary<string,int>> ObservationPlayCosts=new(()=>
        RuntimeCardBehaviorSpecs.DefaultEntries.Select(c=>new {
            c.CardNo,Spec=c.StaticAbilities.FirstOrDefault(s=>s.Kind==StaticAbilityKinds.DeckObservationBanishPlay) })
            .Where(c=>c.Spec is not null).ToDictionary(c=>c.CardNo,c=>c.Spec!.Amount));

    private static string[] ObserveDeckCards(MatchState state, Dictionary<string,PlayerZones> zones,
        Dictionary<string,CardObjectState> cards, StackItemState parent, string player, IReadOnlyList<string> seen,
        string kind, int execution, List<GameEvent> events, bool selectionReveal=false,
        IReadOnlyDictionary<string,long>? simultaneousReveals=null, BeforeDeckRevealLookContext? beforeReveal=null, string? actingPlayer=null,
        Dictionary<string, RunePool>? pools=null)
    {
        if (kind == "REVEAL")
        {
            if (pools is null) throw new InvalidOperationException("A deck reveal requires its current resource pools.");
            ApplyDeckRevealResources(state, zones, cards, pools, parent, player, seen, execution, selectionReveal,
                simultaneousReveals, events);
            state = state with { RunePools = pools.ToDictionary() };
        }
        if(RuleChoices.Value is not { } frame)return seen.ToArray();
        // A private deck card grants its owner's "you observe me" permission
        // only when that owner actually performs the look/reveal action.
        if (actingPlayer is not null && actingPlayer != player) return seen.ToArray();
        var instruction=new DeckObservationInstruction(parent,player,kind,execution,
            seen.Select(id=>new ObjectBinding(id,cards.TryGetValue(id,out var known)?known.ObjectGeneration:0)).ToArray()) {
                SelectionReveal=selectionReveal, BeforeReveal=beforeReveal };
        foreach(var id in seen)
        {
            if(!cards.TryGetValue(id,out var card))continue;
            if(!ObservationPlayCosts.Value.TryGetValue(card.CardNo??"",out var cost)
                || card.OwnerId!=player || card.ControllerId!=player || !zones[player].MainDeck.Contains(id))continue;
            var visible=kind=="REVEAL" && simultaneousReveals is not null
                ? simultaneousReveals.Where(pair=>cards.TryGetValue(pair.Key,out var revealed)
                    && revealed.ObjectGeneration==pair.Value && zones.Values.Any(zone=>zone.MainDeck.Contains(pair.Key)))
                    .ToDictionary(pair=>pair.Key,pair=>pair.Value,StringComparer.Ordinal)
                : seen.Where(x=>zones[player].MainDeck.Contains(x)).Where(cards.ContainsKey)
                    .ToDictionary(x=>x,x=>cards[x].ObjectGeneration,StringComparer.Ordinal);
            var preview=state with {PlayerZones=zones.ToDictionary(),CardObjects=cards.ToDictionary(),
                ObjectLocations=ReconcileObjectLocations(state.ObjectLocations,zones),
                DeckObservationView=new(player,kind=="REVEAL",visible) { BeforeReveal=beforeReveal }};
            var observedVerb = kind == "REVEAL" ? "展示" : "查看";
            // Only Nocturne asks this, so after a private look the text everyone sees may not say what was found.
            var decision=frame.Choose(player,kind=="REVEAL"?"所展示的卡牌提供可选放逐出牌权限。":"处理所查看的卡牌。",[new("KEEP","保留给原效果处理"),new("BANISH","放逐，原效果完成后可支付符能打出")],
                kind:"DECK_OBSERVATION_BANISH",preview:preview,privateReason:$"所{observedVerb}的《{DeckCardNames.Value.GetValueOrDefault(card.CardNo!,card.CardNo!)}》可选择放逐，原效果完成后可支付一个任意符能打出。");
            if(decision!="BANISH")continue;
            var restored=PrintedCardFactory.TryRestoreOutsidePlay(card,player,out var printed)?printed:card;
            cards[id]=restored with {ControllerId=player,ObjectGeneration=checked(card.ObjectGeneration+1)};
            zones[player]=zones[player] with {MainDeck=RemoveFromZone(zones[player].MainDeck,id),Banished=zones[player].Banished.Append(id).ToArray()};
            var captured = new ObservedDeckPlayContext(ObservedDeckPlayId(state.Tick, instruction, id), instruction,
                new(id,cards[id].ObjectGeneration),card.CardNo!,cost,state.Tick);
            frame.ObservedPlays.Add(captured);
            events.Add(CaptureOwnedBanishObservers(new("CARD_BANISHED",$"所{observedVerb}的卡牌以静态能力放逐，开始待确认出牌",new Dictionary<string,object?> {
                ["playerId"]=player,["sourceObjectId"]=id,["targetObjectId"]=id,["cardNo"]=card.CardNo,["destinationZone"]="BANISHED",
                ["observationHash"] = ObservedDeckCaptureHash(captured) }), zones, cards, player, [id]));
        }
        return seen.Where(id=>zones[player].MainDeck.Contains(id)).ToArray();
    }

    internal static string ObservedDeckPlayId(long tick, DeckObservationInstruction instruction, string card)
        => StackObjectRules.TriggerId("OBSERVED", tick, new { instruction.Parent.StackItemId, instruction.ExecutionIndex, card });

    internal static string ObservedDeckCaptureHash(ObservedDeckPlayContext context)
    {
        var instruction = context.Instruction; var before = instruction.BeforeReveal;
        // Bind the public capture facts. Other privately looked cards and the
        // parent's private continuation do not belong in a public digest.
        var capture = MatchStateHasher.HashValue(new {
            ParentStackItemId = instruction.Parent?.StackItemId, ParentCardNo = instruction.Parent?.CardNo,
            ParentControllerId = instruction.Parent?.ControllerId, ParentEffectKind = instruction.Parent?.EffectKind,
            instruction.PlayerId, instruction.Kind, instruction.ExecutionIndex, instruction.SelectionReveal,
            context.CardNo, context.PowerCost, context.CapturedTick, CardObjectId = context.Card.ObjectId,
            BanishedOriginal = instruction.Seen?.FirstOrDefault(b => b is not null && b.ObjectId == context.Card.ObjectId),
            BeforeReveal = before is null ? null : new {
                before.PlayerId, before.DeckOwnerId, before.DeckZone, before.Source, before.SourceCardNo,
                before.SourceFaceRevision, before.CapturedTick, before.Card, before.CardNo,
                before.ExecutionIndex, before.InstanceIndex, before.Origin, before.SourceTokenFactoryCardNo,
                before.SelectionReveal }
        });
        // Preserve existing spell, insight and shared unit-look digests. The
        // new reveal/boon family also binds its original captured parent.
        return instruction.Parent?.UnitEvent is { } unitEvent
            && UnitEventSpecForContext(unitEvent)?.DeckSelection is not null
            ? MatchStateHasher.HashValue(new { capture, ParentUnitEventCapture = ObservedUnitEventCaptureHash(
                unitEvent, instruction.Parent.SourceObjectId, instruction.Parent.ControllerId) }) : capture;
    }

    private static ResolutionResult CollectObservedDeckPlays(ResolutionResult result)
    {
        if(!result.Accepted || RuleChoices.Value is not {ObservedPlays.Count:>0} frame)return result;
        var zones=NormalizeZonesForSeats(result.State);var cards=result.State.CardObjects.ToDictionary();
        var stack=result.State.StackItems.ToList();var contexts=(result.State.ObservedDeckPlays??[]).ToList();
        var originalIds=frame.Origin.StackItems.Select(s=>s.StackItemId).ToHashSet(StringComparer.Ordinal);
        var detachedInsertIndex=stack.FindLastIndex(s=>originalIds.Contains(s.StackItemId))+1;
        foreach(var observed in frame.ObservedPlays)
        {
            var id=observed.Card.ObjectId;var card=cards[id];
            card=card with {ObjectGeneration=checked(card.ObjectGeneration+1)};cards[id]=card;
            zones[observed.Instruction.PlayerId]=zones[observed.Instruction.PlayerId] with {Banished=RemoveFromZone(zones[observed.Instruction.PlayerId].Banished,id)};
            var c=observed with {Card=new(id,card.ObjectGeneration)};contexts.Add(c);
            CardBehaviorRegistry.TryGetByCardNo(c.CardNo,out var definition);
            var slot=new StackItemState(c.Id,c.Instruction.PlayerId,id,definition.EffectKind,c.CardNo) {ObservedDeckPlay=c};
            var parentIndex=stack.FindIndex(s=>s.StackItemId==observed.Instruction.Parent.StackItemId);
            var parentId = observed.Instruction.Parent.StackItemId;
            var pendingParent = result.State.PendingEffectPlay?.Parent.ObservedPlayPermission?.Suspended?.Parent
                ?? result.State.PendingEffectPlay?.Parent;
            var sequence = pendingParent?.StackItemId == parentId ? pendingParent.DeckPlaySequence
                : stack.FirstOrDefault(s => s.StackItemId == parentId)?.DeckPlaySequence;
            if (sequence is not null)
            {
                // Observation precedes the original play instructions in the same
                // execution, but cannot overtake an earlier execution's cards.
                var nextOriginal = stack.FindIndex(s => s.DeckPlayPendingCard is { } pending
                    && pending.ParentStackItemId == parentId && pending.OrderIndex < sequence.Queue.Count
                    && sequence.Queue[pending.OrderIndex].ExecutionIndex >= c.Instruction.ExecutionIndex);
                var previous = stack.FindLastIndex(s => s.StackItemId == parentId
                    || s.DeckPlayPendingCard?.ParentStackItemId == parentId
                    || s.DeckPlayReflexive?.ParentStackItemId == parentId
                    || s.ObservedDeckPlay?.Instruction.Parent.StackItemId == parentId);
                stack.Insert(nextOriginal >= 0 ? nextOriginal : previous >= 0 ? previous + 1 : detachedInsertIndex++, slot);
            }
            else stack.Insert(parentIndex<0?detachedInsertIndex++:parentIndex,slot);
        }
        // Collection also runs between turn-start instructions. Consume each
        // newly observed permission once before that sequence can continue.
        frame.ObservedPlays.Clear();
        var next=result.State with {PlayerZones=zones,CardObjects=cards,StackItems=stack,ObservedDeckPlays=contexts,
            ObjectLocations=ReconcileObjectLocations(result.State.ObjectLocations,zones)};
        foreach(var c in contexts)if(next.StackItems.Any(s=>s.ObservedDeckPlay?.Id==c.Id))
            next=next with {ObjectLocations=new Dictionary<string,ObjectLocationState>(next.ObjectLocations){[c.Card.ObjectId]=new(c.Instruction.PlayerId,"STACK")}};
        return result with {State=next,Snapshots=ResolutionResult.BuildSnapshots(next),Prompts=BuildCorePrompts(next)};
    }

    private static ResolutionResult AdvanceObservedDeckPlays(ResolutionResult result)
    {
        var state=result.State;
        if(!result.Accepted || state.Status!=MatchStatuses.InProgress || state.PendingRuleChoice is not null || state.PendingCardChoice is not null
            || state.PendingHandChoice is not null || state.PendingPayment is not null
            || state.TriggerQueue.Any(t => t.BeforeDeckSlotId is not null)
            || state.PendingEffectPlay?.Parent.ObservedPlayPermission is not null)return result;
        var context=NextObservedDeckPlay(state,state.PendingEffectPlay);
        if(context is null)return result;
        var permission=new ObservedDeckPlayPermission(context,state.PendingEffectPlay);
        var parent=new StackItemState("OBSERVED-PERMISSION:"+context.Id,context.Instruction.PlayerId,context.Card.ObjectId,ObservedDeckPlayEffect,context.CardNo)
            {ObservedPlayPermission=permission};
        var pending=new PendingEffectPlayState("OBSERVED-PLAY:"+context.Id,context.Instruction.PlayerId,parent,"STACK",
            new Dictionary<string,long>{{context.Card.ObjectId,context.Card.Generation}},true,true,0,"",true);
        var next=state with {PendingEffectPlay=pending,PriorityPlayerId=null,PassedPriorityPlayerIds=[],ActivePlayerId=pending.PlayerId};
        return result with {State=next,Snapshots=ResolutionResult.BuildSnapshots(next),Prompts=BuildCorePrompts(next)};
    }

    private static ObservedDeckPlayContext? NextObservedDeckPlay(MatchState state,PendingEffectPlayState? suspended)
        => (state.ObservedDeckPlays??[]).FirstOrDefault(c=>CompleteObservationShape(c) && !state.StackItems.Any(s=>s.StackItemId==c.Instruction.Parent.StackItemId)
            && !state.StackItems.TakeWhile(s => s.ObservedDeckPlay?.Id != c.Id).Any(s =>
                s.DeckPlayReflexive is { Confirmed: false } || s.DeckPlayConfirmationParent is not null || NeedsTriggerConfirmation(s))
            && (suspended is null || suspended.Parent.StackItemId==c.Instruction.Parent.StackItemId)
            && !(suspended?.Parent.DeckPlaySequence is { } sequence && sequence.PlayIndex < sequence.Queue.Count
                && sequence.Queue[sequence.PlayIndex].ExecutionIndex < c.Instruction.ExecutionIndex));

    private static bool CompleteObservationShape(ObservedDeckPlayContext? c)
        => c?.Card is not null && c.Instruction?.Parent is not null && c.Instruction.Seen is not null
            && c.Instruction.Seen.All(b=>b is not null);

    private static ResolutionResult FinishObservedDeckPlay(MatchState state, PendingEffectPlayState pending, IReadOnlyList<GameEvent> events)
    {
        var p=pending.Parent.ObservedPlayPermission!;var c=p.Context;var id=c.Card.ObjectId;
        if(state.StackItems.Any(s=>s.ObservedDeckPlay?.Id==c.Id))
        {
            var zones=NormalizeZonesForSeats(state);zones[c.Instruction.PlayerId]=zones[c.Instruction.PlayerId] with {Banished=zones[c.Instruction.PlayerId].Banished.Append(id).ToArray()};
            state=state with {PlayerZones=zones,StackItems=state.StackItems.Where(s=>s.ObservedDeckPlay?.Id!=c.Id).ToArray(),
                ObjectLocations=ReconcileObjectLocations(state.ObjectLocations,zones)};
            events=events.Append(new GameEvent("EFFECT_PLAY_DECLINED","静态许可未完成出牌，卡牌留在放逐区",new Dictionary<string,object?> {
                ["playerId"]=c.Instruction.PlayerId,["sourceObjectId"]=id,["destinationZone"]="BANISHED"})).ToArray();
        }
        var remaining=(state.ObservedDeckPlays??[]).Where(x=>x.Id!=c.Id).ToArray();
        var next=state with {PendingEffectPlay=p.Suspended,ObservedDeckPlays=remaining.Length==0?null:remaining,
            PriorityPlayerId=p.Suspended is null?state.StackItems.LastOrDefault()?.ControllerId:null,ActivePlayerId=p.Suspended?.PlayerId??state.TurnPlayerId};
        if(p.Suspended is null && remaining.Length==0)
            next=RestoreAfterTriggerConfirmation(next,c.Instruction.Parent);
        return new(true,null,next,events,ResolutionResult.BuildSnapshots(next),BuildCorePrompts(next));
    }

    // The pending list shrinks after each answer. Earlier cards from this look either
    // stayed banished or completed their play. Recovery also checks their original capture hashes.
    internal static IEnumerable<ObservedDeckPlayContext> CompletedObservationsBefore(MatchState state, ObservedDeckPlayContext first)
    {
        if (!CompleteObservationShape(first) || first.Instruction.BeforeReveal is not null
            || string.IsNullOrWhiteSpace(first.Instruction.PlayerId)
            || !state.PlayerZones.TryGetValue(first.Instruction.PlayerId, out var zones)) yield break;
        foreach (var seen in first.Instruction.Seen.TakeWhile(b => b.ObjectId != first.Card.ObjectId))
        {
            if (string.IsNullOrWhiteSpace(seen.ObjectId) || !state.CardObjects.TryGetValue(seen.ObjectId, out var card) || card.CardNo is not { } no
                || !ObservationPlayCosts.Value.TryGetValue(no, out var cost) || card.ObjectGeneration - seen.Generation < 2) continue;
            if (zones.Banished.Contains(seen.ObjectId) || state.CardPlays.Finalized.Any(p => p.Source.ObjectId == seen.ObjectId
                && p.Tick > first.CapturedTick && p.Source.Generation > seen.Generation))
                yield return first with { Card = seen, CardNo = no, PowerCost = cost };
        }
    }

    internal static string[]? ObservedRemainingDeckCards(MatchState state, StackItemState parent, string player,int execution)
    {
        var observed=(state.ObservedDeckPlays??[]).Where(c=>CompleteObservationShape(c) && c.Instruction.Parent.StackItemId==parent.StackItemId
            && c.Instruction.PlayerId==player && c.Instruction.ExecutionIndex==execution && c.Instruction.BeforeReveal is null).ToArray();
        if(observed.Length==0)return null;
        var removed=observed.Select(c=>c.Card.ObjectId).ToHashSet(StringComparer.Ordinal);
        if (parent.DeckPlaySequence is { ParentCompleted: true })
            removed.UnionWith(CompletedObservationsBefore(state, observed[0]).Select(c => c.Card.ObjectId));
        return observed[0].Instruction.Seen.Where(b=>!removed.Contains(b.ObjectId)).Select(b=>b.ObjectId).ToArray();
    }

    internal static bool CanViewObservedDeckCard(MatchState state,string id,string viewer)
        => state.DeckObservationView is { } v && (v.Public || v.PlayerId==viewer)
            && v.Cards.TryGetValue(id,out var generation) && state.CardObjects.TryGetValue(id,out var card)
            && card.ObjectGeneration==generation && (v.DeckZone == "RUNE_DECK"
                ? state.PlayerZones[v.DeckOwnerId ?? v.PlayerId].RuneDeck.Contains(id) : v.Public
                ? state.PlayerZones.Values.Any(zone=>zone.MainDeck.Contains(id))
                : state.PlayerZones[v.DeckOwnerId ?? v.PlayerId].MainDeck.Contains(id));

    internal static bool ValidObservedDeckPlay(MatchState state, ObservedDeckPlayContext c)
    {
        try
        {
            var i=c.Instruction;var parent=i.Parent;
            var count=i.BeforeReveal is not null || parent.EffectKind == OpeningInsightWindow ? 1 : TryGetEffectPlayDefinition(parent,out var play)&&play.DeckPlayKind.Length>0?DeckPlayLookCount(play)
                : TryGetDeckChoiceBehavior(state,parent,out var choice)?choice.MainDeckLookCount
                : parent.InsightContext is { } insight?insight.Count
                : parent.BeginningDraw?.Kind == "LOWEST_DECK_TOP_MANA" ? 1
                : IsGuessedDeckTopObservation(parent) ? 1
                : IsMovementRevealObservation(parent)?1
                : CardBehaviorRegistry.TryGetByCardNo(parent.CardNo??"",out var printed)
                    ? printed.PerformsInsight?printed.InsightCount:Math.Max(printed.DefendTriggerMainDeckLookCount,printed.StandbyReactionMainDeckLookCount)
                    : BattlefieldTriggerSpecRules.TryGetTrigger(parent.CardNo,
                        s=>s.Kind==parent.EffectKind && s.Kind is TriggerKinds.BattlefieldConquerRevealRecycle or TriggerKinds.BattlefieldDefendRevealTopDrawSpellOrRecycle,
                        out var battlefield)?battlefield.RevealCount??0:0;
            var revealUntilUnit=parent.EndAbility?.Kind==TriggerKinds.TurnEndRevealUntilUnit;
            if(c.Card is null || i is null || parent is null || parent.ObservedDeckPlay is not null || parent.ObservedPlayPermission is not null
                || c.CapturedTick<0 || c.CapturedTick>state.Tick || !state.Seats.ContainsKey(i.PlayerId)
                || i.Kind is not ("LOOK" or "REVEAL") || i.ExecutionIndex<0 || i.ExecutionIndex>=DeckLookLimit(parent)
                || (i.BeforeReveal is { } before ? i.Kind!="LOOK" || i.SelectionReveal || i.Seen.Count!=1
                    || before.DeckZone!="MAIN_DECK" || before.PlayerId!=i.PlayerId || before.DeckOwnerId!=i.PlayerId
                    || before.ExecutionIndex!=i.ExecutionIndex || before.Card!=i.Seen[0]
                    || MatchStateHasher.HashValue(before.Parent)!=MatchStateHasher.HashValue(parent)
                    || !ValidBeforeDeckRevealLook(state,before)
                    : i.SelectionReveal ? i.Kind!="REVEAL" || i.Seen.Count!=1
                    || !TryGetDeckChoiceBehavior(state,parent,out var selectedBehavior) || selectedBehavior.MainDeckTargetRequiredTag!=CardObjectTags.UnitCard
                    : i.Kind!=ExpectedObservationKind(parent))
                || !ObservationPlayCosts.Value.TryGetValue(c.CardNo,out var cost) || cost!=c.PowerCost || cost!=1
                || i.Seen is not {Count:>0} || i.Seen.Any(b=>b is null || b.Generation<0)
                || i.Seen.Select(b=>b.ObjectId).Distinct().Count()!=i.Seen.Count
                || !i.Seen.Any(b=>b.ObjectId==c.Card.ObjectId && c.Card.Generation==b.Generation+2)
                || !ValidObservationParent(state,parent) || !revealUntilUnit && (count<=0 || i.Seen.Count>count)
                || !state.CardObjects.TryGetValue(c.Card.ObjectId,out var card) || card.CardNo!=c.CardNo
                || card.ObjectGeneration!=c.Card.Generation || card.OwnerId!=i.PlayerId || card.ControllerId!=i.PlayerId
                || !card.Tags.Contains(CardObjectTags.UnitCard)
                || c.Id!=ObservedDeckPlayId(c.CapturedTick, i, c.Card.ObjectId))return false;
            if (i.BeforeReveal is null && TryGetEffectPlayDefinition(parent, out var actorDefinition)
                && actorDefinition.DeckPlayKind.Length > 0 && DeckRevealPlayer(parent, i.PlayerId) != i.PlayerId) return false;
            return i.Seen.All(b=>state.CardObjects.TryGetValue(b.ObjectId,out var seen)&&seen.ObjectGeneration>=b.Generation)
                && (!revealUntilUnit || i.Kind=="REVEAL" && i.Seen.Last().ObjectId==c.Card.ObjectId
                    && i.Seen.Take(i.Seen.Count-1).All(b=>!state.CardObjects[b.ObjectId].Tags.Contains(CardObjectTags.UnitCard)));
        }
        catch(Exception e) when(e is NullReferenceException or ArgumentException or InvalidOperationException or KeyNotFoundException or OverflowException){return false;}
    }

    private static bool ValidObservationParent(MatchState state,StackItemState parent)
        => parent.EffectKind == OpeningInsightWindow ? ValidCityObservationParent(state, parent)
            : parent.BeginningDraw is { Kind: "LOWEST_DECK_TOP_MANA" } beginning
                ? ValidBeginningDraw(state, beginning, parent.EffectKind, parent.ControllerId, parent.SourceObjectId, parent.CardNo)
            : IsGuessedDeckTopObservation(parent) ? parent.BorrowedExhaust is not null
                ? BorrowedExhaustRules.Valid(state, parent) : ValidSimpleActivation(state,parent)
            : parent.EndAbility is not null ? ValidEndAbility(state,parent)
            : parent.DestroyDeckPlay is not null ? ValidDestroyDeckPlayContext(state,parent)
            : IsMovementRevealObservation(parent)
                ? ValidMovementObserver(state,parent.MovementObserver!,parent.EffectKind,parent.ControllerId,parent.SourceObjectId,parent.CardNo)
            // 防守展示记的是具体指令，来源仍须通过入链时的战场触发校验。
            : parent.FieldContext is { Kind: BattleLimitedMarkers.RevealSpellDefend } defense
                ? parent.EffectKind == defense.Kind && parent.CardNo == defense.CardNo
                    && ValidFieldContextState(state, defense, parent.SourceObjectId, parent.ControllerId, FieldTriggerEffect, parent.CardNo)
            : parent.FieldContext is { } field ? ValidFieldContextState(state,field,parent.SourceObjectId,parent.ControllerId,parent.EffectKind,parent.CardNo)
            : parent.UnitEvent is { } unitEvent ? TryGetDeckChoiceBehavior(state, parent, out _)
                && ValidUnitEvent(state, unitEvent, parent.EffectKind, parent.SourceObjectId, parent.CardNo, parent.ControllerId)
            : parent.InsightContext is { } insight ? ValidInsightTrigger(insight,parent.EffectKind,parent.ControllerId,parent.CardNo)
                && ValidConquestLookSource(state,insight,parent.SourceObjectId)
                && ValidPredictEntryBindings(state,insight,parent.SourceObjectId)
            : parent.HeldContext is { } held ? HeldDefinition(held.CardNo) is {Kind:"LOOK_EQUIPMENT"} heldDefinition
                && heldDefinition.Amount==held.Amount && parent.CardNo==held.CardNo && parent.EffectKind=="HOLD_"+held.Kind
            : parent.LegendConquest is { } conquest ? ValidLegendConquest(conquest,parent.EffectKind,parent.CardNo)
                && parent.TriggerCost is not null && ValidTriggerCostReceipt(state,parent)
            : BattlefieldTriggerSpecRules.TryGetTrigger(parent.CardNo,
                s=>s.Kind==parent.EffectKind && s.Kind is TriggerKinds.BattlefieldConquerRevealRecycle or TriggerKinds.BattlefieldDefendRevealTopDrawSpellOrRecycle,out _)
                ? state.CardObjects.TryGetValue(parent.SourceObjectId,out var battlefield)&&battlefield.CardNo==parent.CardNo
            : CardBehaviorRegistry.ForCardNo(parent.CardNo??"").Any(definition=>definition.EffectKind==parent.EffectKind)
                && state.CardObjects.TryGetValue(parent.SourceObjectId,out var source)&&source.CardNo==parent.CardNo;

    private static string ExpectedObservationKind(StackItemState parent)
        => parent.BeginningDraw?.Kind == "LOWEST_DECK_TOP_MANA" ? "REVEAL"
            : IsGuessedDeckTopObservation(parent) ? "REVEAL"
            : parent.InsightContext is { } insight ? insight.Kind=="DUEL" && parent.InsightCompleted?"REVEAL":"LOOK"
            : IsMovementRevealObservation(parent)?"REVEAL"
            : TryGetEffectPlayDefinition(parent,out var play)&&play.DeckPlayKind.Length>0
                ? DeckPlaySequenceReveals(parent)?"REVEAL":"LOOK"
            : parent.FieldContext is {Kind:"STANDBY_DEFEND"}?"REVEAL"
            : parent.EffectKind is TriggerKinds.BattlefieldConquerRevealRecycle or TriggerKinds.BattlefieldDefendRevealTopDrawSpellOrRecycle?"REVEAL"
            : CardBehaviorRegistry.TryGetByCardNo(parent.CardNo??"",out var definition)
                && (definition.DefendTriggerMainDeckLookCount>0 || definition.StandbyReactionMainDeckLookCount>0)?"REVEAL":"LOOK";

    internal static bool HasObservedConfirmationBeforeTriggers(MatchState state)
        => !state.TriggerQueue.Any(t => t.BeforeDeckSlotId is not null)
            && NextObservedDeckPlay(state, null) is not null;

    internal static bool ValidObservedDeckSlot(MatchState state, StackItemState item)
        => item.ObservedPlayPermission is null && (item.ObservedDeckPlay is not { } c || ValidObservedDeckPlay(state,c)
            && (state.ObservedDeckPlays??[]).Any(x=>MatchStateHasher.HashValue(x)==MatchStateHasher.HashValue(c))
            && item.StackItemId==c.Id && item.SourceObjectId==c.Card.ObjectId && item.CardNo==c.CardNo
            && item.ControllerId==c.Instruction.PlayerId && !item.SourceConfirmed && item.TargetObjectIds.Count==0
            && item.DamageAmount==0 && item.OptionalCosts.Count==0 && item.EffectRepeatCount==1
            && CardBehaviorRegistry.TryGetByCardNo(c.CardNo,out var definition)&&item.EffectKind==definition.EffectKind
            && state.ObjectLocations.GetValueOrDefault(c.Card.ObjectId)?.Zone=="STACK");

    internal static bool ValidObservedDeckOrder(MatchState state)
    {
        var captured=state.ObservedDeckPlays??[];
        if(captured.Any(c=>!CompleteObservationShape(c)))return false;
        if(!state.StackItems.Where(s=>s.ObservedDeckPlay is not null).Select(s=>s.ObservedDeckPlay!.Id)
            .SequenceEqual(captured.Select(c=>c.Id)))return false;
        if(!captured.Select(c=>c.CapturedTick).SequenceEqual(captured.Select(c=>c.CapturedTick).Order()))return false;
        // Each look before a reveal sees the top card that the one before it left there.
        foreach(var group in captured.GroupBy(c=>(c.CapturedTick,c.Instruction.Parent.StackItemId,c.Instruction.PlayerId,
            c.Instruction.Kind,c.Instruction.ExecutionIndex,c.Instruction.SelectionReveal,c.Instruction.BeforeReveal?.InstanceIndex)))
        {
            var seen=group.First().Instruction.Seen;
            if(group.Any(c=>!seen.SequenceEqual(c.Instruction.Seen)))return false;
            var positions=group.Select(c=>seen.Select(b=>b.ObjectId).ToList().IndexOf(c.Card.ObjectId)).ToArray();
            if(!positions.SequenceEqual(positions.Order()))return false;
        }
        return true;
    }

    internal static bool ValidObservedPlayPermission(MatchState state, PendingEffectPlayState pending)
    {
        if(pending.Parent.ObservedPlayPermission is not { } p)return pending.Parent.EffectKind!=ObservedDeckPlayEffect;
        var c=p.Context;
        if(c is null || !ValidObservedDeckPlay(state,c) || !(state.ObservedDeckPlays??[]).Any(x=>MatchStateHasher.HashValue(x)==MatchStateHasher.HashValue(c)))return false;
        // Validate the suspended permission before inspecting its ordered queue.
        // Recovery must reject malformed indices and entries without dereferencing them.
        if(p.Suspended is { } suspended && (suspended.Parent is null
            || suspended.Parent.StackItemId!=c.Instruction.Parent.StackItemId
            || !ValidDeckPlayPending(state with {PendingEffectPlay=suspended},suspended)))return false;
        if(NextObservedDeckPlay(state,p.Suspended)?.Id!=c.Id
            || pending.PlayerId!=c.Instruction.PlayerId || pending.ChoiceId!="OBSERVED-PLAY:"+c.Id
            || pending.Parent.StackItemId!="OBSERVED-PERMISSION:"+c.Id || pending.Parent.SourceObjectId!=c.Card.ObjectId
            || pending.Parent.ControllerId!=pending.PlayerId || pending.Parent.CardNo!=c.CardNo || pending.Parent.EffectKind!=ObservedDeckPlayEffect
            || pending.SourceZone!="STACK" || pending.Sources.Count!=1 || pending.Sources.GetValueOrDefault(c.Card.ObjectId,-1)!=c.Card.Generation
            || !pending.IgnoreBaseMana || !pending.IgnoreBasePower || pending.IgnoreAllCosts || pending.ManaReduction!=0
            || !pending.Optional || pending.DestinationPolicy!="" || pending.RevealedHand is not null || pending.ViewedCardIds is not null
            || !state.StackItems.Any(s=>s.ObservedDeckPlay?.Id==c.Id && ValidObservedDeckSlot(state,s)))return false;
        return true;
    }
}
