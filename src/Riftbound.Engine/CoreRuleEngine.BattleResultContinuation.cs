using System.Text.Json.Serialization;
using Riftbound.Contracts;

namespace Riftbound.Engine;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LegendBattleWinDrawContext(ObjectBinding Source, string CardNo, string ControllerId,
    string BattlefieldId, long ResultTick, string Role);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BattleResultContinuation(string BattlefieldId, string AttackingPlayerId,
    string? DefendingPlayerId, string? WinnerPlayerId, long ResultTick,
    IReadOnlyList<string> AttackerObjectIds, IReadOnlyList<string> DefenderObjectIds,
    IReadOnlyList<string> SurvivingAttackerObjectIds, IReadOnlyList<string> SurvivingDefenderObjectIds,
    IReadOnlyList<string> DestroyedObjectIds, IReadOnlyList<string> RelatedEventKinds,
    IReadOnlyList<ObjectBinding> PublicObjectBindings, int AssignedOverkillDamage, string Stage)
{
    [JsonRequired]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public bool AttackerRecalledByBattleCleanup { get; init; }
}

public sealed partial record MatchState
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ObjectBinding>? BattleWinnersThisTurn { get; init; }
}

public sealed partial class CoreRuleEngine
{
    internal const string CleanupRecallNoResultReason = "BATTLE_CLEANUP_ATTACKER_RECALL";

    private static ResolutionResult CollectActionEffects(MatchState state, ResolutionResult result, int roleEventOffset = 0)
    {
        var collected = CollectResolutionEffects(state, result, roleEventOffset);
        var pending = ConfirmCollectedTriggers(state, collected);
        var ended = AdvanceEndStep(state, pending, roleEventOffset);
        var advanced = AdvanceTurnStartSequence(state, ended, roleEventOffset);
        return FinishResolutionEffects(state, collected, advanced);
    }

    private static ResolutionResult CollectResolutionEffects(MatchState state, ResolutionResult result, int roleEventOffset = 0)
    {
            result = ReconcileBoundLegends(result);
            result = RecordBattlefieldScoringActions(result);
            result = RecordEquipmentAbilityPlays(state, result);
            result = QueueHighCostSkillObservers(state, result, roleEventOffset);
            result = RecordEquipmentSkillCompletions(state, result, roleEventOffset);
            result = QueueSelfActionObservers(state, result);
            result = RecordHandDiscardObservers(result);
            result = QueueStunObservers(state, result);
            result = QueueEmpoweredBanish(result);
            result = QueueEmpowerOtherObservers(result);
            result = QueueOwnedBanishObservers(result);
            result = QueueEmpowerInteractions(state, result);
            result = CaptureDuelChainFocus(state, result);
            result = CollectObservedDeckPlays(result);
            result = EndDetachedUnitCopies(state, result);
            result = RefreshRuleDerivedKeywordLayers(result);
            result = ExpireClosedBattleLimitedEffects(result);
            result = QueueGrantedPredict(state, result);
            result = QueuePrintedPredict(state, result);
            result = QueueUnitEvents(state, result);
            result = QueueSourcePlayDraw(state, result);
            result = QueuePaidUnitPlayTriggers(state, result);
            result = QueueReadyOtherObjects(state, result);
            result = QueueSourceReadied(result);
            result = QueueSourceUnitTokens(state, result);
            result = QueueUnitPlayMight(state, result);
            result = QueueSivirRuneRecycles(result);
            result = QueueRecycledCardBoons(result);
            result = QueueReflexiveDuels(RecordDeathObservers(state, RecordDelayedDestruction(state, RecordDamageDestruction(state, RecordAttachmentObservers(state, RecordMovementObservers(ApplyNestedDestructionContinuations(result)))))));
            result = QueueInsightEventTriggers(FinalizeTokenDepartures(state, result), roleEventOffset);
            var collected = QueueTempered(state, RecordDrawTriggers(state, ResolveImmediateResourceTriggers(state, ApplyFriendlyEquipmentStaticPowerRecompute(
                QueueUnitEntryTriggers(state, QueueCreatedTokenReady(QueueReflexiveCopies(QueueBattlefieldReturnTriggers(QueueDeathRevealTriggers(result)))))))));
            // New field objects need their current incarnation before role and
            // Mighty observers capture bindings. The final pass is idempotent
            // and also binds stack items created by those observers.
            collected = ReconcileBoundLegends(ApplyObjectContinuity(state, collected));
            collected = TimedBanishPlayRules.Prune(collected);
            collected = RecordTargetedPowerSourceStatus(state, collected);
            collected = RecordBorrowedSourceStatus(state, collected);
            collected = RecordDepartedTokenTargets(state, collected);
            collected = RecordDeckPlayReflexiveCard(state, collected);
            collected = AdvanceDeckPlayReflexives(collected);
            collected = QueueTurnUnitPlayBoons(state, collected);
            collected = QueueBattlefieldUnitPlays(state, collected);
            collected = QueueBattlefieldUnitReturns(state, collected);
            collected = DeferCompanionPermanentPlayOrdering(state, collected);
            collected = QueueStandbyPlayedObservers(collected);
            collected = ResolveBattlefieldStartResourceTriggers(state, RecordBattleDuelRoles(state, collected, roleEventOffset));
            collected = RecordMightyTransitions(state, collected);
            collected = ResumeDuelChainFocus(collected);
            // A physical play has completed before its earned skills confirm,
            // including a checked target intent supplied in the same command.
            collected = RecordCardPlayHistory(state, collected);
            // 420.4.a：待命、费用和出牌次数的观察技能到这里才收齐。
            if (collected.State.TriggerQueue.Count > state.TriggerQueue.Count
                && !collected.Events.Any(e => e.Kind is "UNIT_TOKEN_CREATED" or "EQUIPMENT_TOKEN_CREATED"))
            {
                collected = OrderPermanentPlayMoments(state, collected);
                // 付款中独立结算的资源技能已按回答步入队，不参与本步进场的配对。
                var batch = collected.State.TriggerQueue.Where(t => t.PlayMoment is null
                    && (t.EnqueuedAtTick is null || t.EnqueuedAtTick == collected.State.Tick)
                    && !state.TriggerQueue.Any(old => old.TriggerId == t.TriggerId)).ToArray();
                if (PermanentPlayPositions(collected.State, batch, collected.State.Tick) is { } positions)
                    collected = DeferCompanionPermanentPlayOrdering(state, collected, positions);
            }
            collected = StampNewTriggerQueueTimes(state, collected);
            collected = BindDeckConfirmationOrder(state, collected);
            collected = BindEarlierTriggersBeforePlay(state, collected);
            // CN 317.2.f: retire the resolved skill before expiry clears its grant and consumption.
            collected = RecordUnitEventTurnPlayHistory(state, collected);
            return collected;
    }

    private static ResolutionResult ConfirmCollectedTriggers(MatchState state, ResolutionResult collected)
        => AdvanceObservedDeckPlays(PrepareTriggerConfirmation(PublishPendingTriggers(PrepareTriggerHandoff(state,
            RecordCombatMightSourceLocations(state, RecordDistributionSourceLocations(state, collected))))));

    private static ResolutionResult FinishResolutionEffects(MatchState state, ResolutionResult collected, ResolutionResult advanced)
    {
        var completed = RecordCardPlayHistory(state, RefreshRuleDerivedKeywordLayers(ApplyObjectContinuity(state,
            PrepareTriggerConfirmation(advanced))));
        // Checked target intents may become confirmed while earned skills
        // are published. Observe those selections before opening responses.
        completed = QueueSelfActionObservers(collected.State, completed);
        return RecordArmamentAttachmentTurnHistory(state, NormalizeTurnEffectMarkers(StampNewTriggerQueueTimes(state,
            RecordUnitEventSourceFacts(state, RecordEnemyUnitTargets(state, RecordBattlefieldScoringActions(PrepareTriggerConfirmation(PublishPendingTriggers(completed))))))));
    }

    // MatchState uses a sorted set of turn markers when deserializing. Publish
    // the same order after every instruction so recovery preserves state hashes.
    private static ResolutionResult NormalizeTurnEffectMarkers(ResolutionResult result)
    {
        if (!result.Accepted) return result;
        var effects = result.State.UntilEndOfTurnEffects.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (effects.SequenceEqual(result.State.UntilEndOfTurnEffects)) return result;
        var next = result.State with { UntilEndOfTurnEffects = effects };
        return result with { State = next, Snapshots = ResolutionResult.BuildSnapshots(next), Prompts = BuildCorePrompts(next) };
    }

    internal const string LegendBattleWinDrawEffect = "CAPTURED_LEGEND_BATTLE_WIN_DRAW";

    // CN468.1-468.2: finish battle cleanup and its earned FEPR before deciding
    // an outcome. Empty queues advance in Complete without a response window.
    private static bool TryBeginBattleResultContinuation(MatchState resultState,
        string battlefield, string attacker, string? defender,
        IReadOnlyList<string> attackers, IReadOnlyList<string> defenders,
        int overkill, List<GameEvent> events, out MatchState pending,
        IReadOnlyList<ObjectBinding>? combatBindings = null, int? completedCleanupStart = null)
    {
        resultState = resultState with { Tick = RuleChoices.Value?.CompletionTick ?? resultState.Tick };
        pending = resultState;
        if (defender is null || attackers.Count == 0 || defenders.Count == 0) return false;
        var zones = NormalizeZonesForSeats(resultState);
        var cards = resultState.CardObjects.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        var locations = resultState.ObjectLocations;
        (attackers, defenders) = CurrentBattleSides(zones, cards, locations, battlefield, attacker, attackers, defenders);
        var cleanupStart = completedCleanupStart ?? events.Count;
        if (completedCleanupStart is null)
            ApplyBattleCleanup(zones, cards, locations, battlefield, attackers, defenders, events,
                beforeAttackerRecall: () => CaptureAttackingBattleDraw(resultState with { PlayerZones = zones, CardObjects = cards },
                    battlefield, attacker, defender, events));
        // A response can remove an earlier role unit before the actual damage participants are declared.
        var bindings = TryReadBattleResponseDeclarationContext(resultState, battlefield, out var declaration)
            ? declaration.PublicObjectBindings?.Where(b => attackers.Contains(b.ObjectId) || defenders.Contains(b.ObjectId)).ToArray()
            : CaptureBattlePublicBindings(resultState, attackers.Concat(defenders));
        // Combat cleanup can cease a token before this continuation is built.
        // Keep its public incarnation captured before damage, even when no
        // battle-response declaration remains after a replacement choice.
        bindings = LatestBattleBindings((bindings ?? []).Concat(combatBindings ?? []));
        var continuation = new BattleResultContinuation(battlefield, attacker, defender, null, resultState.Tick,
            attackers.ToArray(), defenders.ToArray(), SurvivingBattleUnitObjectIds(zones, cards, locations, battlefield, attackers),
            SurvivingBattleUnitObjectIds(zones, cards, locations, battlefield, defenders),
            events.Where(e => e.Kind == "UNIT_DESTROYED").Select(e => EventPayloadString(e, "targetObjectId")!)
                .Where(id => attackers.Concat(defenders).Contains(id)).Distinct(StringComparer.Ordinal).ToArray(),
            events.Where(e => e.Kind is "DAMAGE_APPLIED" or "UNIT_DESTROYED" or "DAMAGE_REMOVED" or "UNIT_RECALLED_TO_BASE" or BattleDrawEvent)
                .Select(e => e.Kind).Distinct(StringComparer.Ordinal).ToArray(), bindings ?? [], overkill, "CLEANUP_TRIGGERS")
        {
            AttackerRecalledByBattleCleanup = events.Skip(cleanupStart).Any(e => e.Kind == "UNIT_RECALLED_TO_BASE"
                && EventPayloadString(e, "reason") == "BATTLE_CLEANUP_ATTACKER_RECALL")
        };
        events.Add(new("BATTLE_CLEANUP_COMPLETED", "先处理战斗伤害与清理触发，再判定结果",
            new Dictionary<string, object?> { ["continuation"] = continuation }));
        pending = resultState with { PlayerZones = zones, CardObjects = cards,
            ObjectLocations = ReconcileObjectLocations(resultState.ObjectLocations, zones), PendingBattleResult = continuation,
            TimingState = TimingStates.NeutralClosed, FocusPlayerId = null, PriorityPlayerId = null,
            PassedFocusPlayerIds = [], PassedPriorityPlayerIds = [] };
        return true;
    }

    // CN 323.2.b: a unit that changed hands during the battle fights for its new controller.
    // One that has already left keeps the role it had.
    private static (IReadOnlyList<string> Attackers, IReadOnlyList<string> Defenders) CurrentBattleSides(
        IReadOnlyDictionary<string, PlayerZones> zones, IReadOnlyDictionary<string, CardObjectState> cards,
        IReadOnlyDictionary<string, ObjectLocationState> locations, string battlefield, string attacker,
        IReadOnlyList<string> attackers, IReadOnlyList<string> defenders)
    {
        var attacks = SurvivingBattleUnitObjectIds(zones, cards, locations, battlefield, attackers.Concat(defenders).ToArray())
            .ToDictionary(id => id, id => EffectiveFieldControllerId(zones, id, cards[id]) == attacker, StringComparer.Ordinal);
        bool Attacks(string id, bool before) => attacks.GetValueOrDefault(id, before);
        return (attackers.Where(id => Attacks(id, true)).Concat(defenders.Where(id => Attacks(id, false))).ToArray(),
            defenders.Where(id => !Attacks(id, false)).Concat(attackers.Where(id => !Attacks(id, true))).ToArray());
    }

    // A unit that left and came back is a new object: only its latest one took part in the battle's end.
    private static ObjectBinding[] LatestBattleBindings(IEnumerable<ObjectBinding> bindings)
        => bindings.GroupBy(b => b.ObjectId, StringComparer.Ordinal).Select(g => g.MaxBy(b => b.Generation)!).ToArray();

    private static MatchState DetermineBattleResultAfterCleanup(MatchState resultState,
        BattleResultContinuation cleanup, List<GameEvent> events)
    {
        resultState = resultState with { Tick = RuleChoices.Value?.CompletionTick ?? resultState.Tick };
        var battlefield = cleanup.BattlefieldId;
        var attacker = cleanup.AttackingPlayerId;
        var defender = cleanup.DefendingPlayerId!;
        var liveAttackers = LiveParty(attacker);
        var liveDefenders = LiveParty(defender);
        var attackers = cleanup.AttackerObjectIds.Where(id => !liveDefenders.Contains(id))
            .Concat(liveAttackers).Distinct(StringComparer.Ordinal).ToArray();
        var defenders = cleanup.DefenderObjectIds.Where(id => !liveAttackers.Contains(id))
            .Concat(liveDefenders).Distinct(StringComparer.Ordinal).ToArray();
        var winner = !cleanup.AttackerRecalledByBattleCleanup && TryResolveBattleWinnerPlayerId(
            resultState.PlayerZones, resultState.CardObjects, resultState.ObjectLocations, battlefield,
            liveAttackers, liveDefenders, defender, attacker, out var determined)
                ? determined : null;
        var role = winner == attacker ? "ATTACKER" : "DEFENDER";
        var queued = new List<TriggerQueueItemState>();
        if (winner is not null) queued.AddRange(CaptureUnitBattleWinDrawObservations(resultState, battlefield, winner,
            attackers, defenders, resultState.Tick).Select(x => x.Trigger with { UnitBattleWinDraw = x.Context }));
        if (winner is not null) queued.AddRange(CaptureBattlefieldWinDrawObservations(resultState, battlefield, winner,
            role, resultState.Tick).Select(x => x.Trigger with { UnitBattleWinDraw = x.Context }));
        if (winner is not null) queued.AddRange(CaptureKhazixBattleWinObservations(resultState, battlefield, winner,
            role, resultState.Tick).Select(x => x.Trigger with { KhazixBattleWin = x.Context }));
        if (winner is not null && resultState.PlayerZones.TryGetValue(winner, out var winnerZones))
            foreach (var id in winnerZones.LegendZone)
                if (resultState.CardObjects.TryGetValue(id, out var card) && !card.IsFaceDown
                    && card.ControllerId == winner && LegendCardHasIdentity(card.CardNo, DravenLegendIdentityId))
                {
                    var context = new LegendBattleWinDrawContext(new(id, card.ObjectGeneration), card.CardNo!,
                        winner, battlefield, resultState.Tick, role);
                    queued.Add(new($"legend-battle-win-{resultState.Tick}-{battlefield}-{id}", winner, id,
                        LegendBattleWinDrawEffect, "BATTLE_RESULT_DETERMINED")
                    { LegendBattleWinDraw = context, SourceCardNo = card.CardNo, EnqueuedAtTick = resultState.Tick });
                }
        var scoreObservations = winner is null ? Array.Empty<CapturedDravenBattleWinScore>()
            : CaptureDravenBattleWinScoreObservations(resultState, battlefield, winner,
                attackers, defenders, resultState.Tick);
        queued.AddRange(scoreObservations.Select(x => x.Trigger with { DravenBattleWinScore = x.Context }));
        var zones = NormalizeZonesForSeats(resultState);
        var cards = resultState.CardObjects.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        var bindings = LatestBattleBindings(cleanup.PublicObjectBindings.Concat(
            CaptureBattlePublicBindings(resultState, liveAttackers.Concat(liveDefenders))));
        var continuation = new BattleResultContinuation(battlefield, attacker, defender, winner, resultState.Tick,
            attackers, defenders, liveAttackers, liveDefenders,
            // A last breath can have played one of the destroyed units back here: that one fights on as a new object.
            cleanup.DestroyedObjectIds.Where(id => !liveAttackers.Contains(id) && !liveDefenders.Contains(id)).ToArray(),
            cleanup.RelatedEventKinds.Concat(events.Where(e => e.Kind is "DAMAGE_APPLIED"
                or "UNIT_DESTROYED" or "DAMAGE_REMOVED" or "UNIT_RECALLED_TO_BASE" or "BATTLE_NO_RESULT")
                .Select(e => e.Kind)).Concat(winner is null ? ["BATTLE_NO_RESULT"] : [])
                .Distinct(StringComparer.Ordinal).ToArray(), bindings, cleanup.AssignedOverkillDamage, "RESULT_TRIGGERS")
        { AttackerRecalledByBattleCleanup = cleanup.AttackerRecalledByBattleCleanup };
        if (winner is null) events.Add(BuildBattleNoResultEvent(continuation));
        events.Add(new("BATTLE_RESULT_DETERMINED", "判定战斗结果，先处理结果触发技能",
            new Dictionary<string, object?> { ["continuation"] = continuation }));
        events.AddRange(queued.Select(trigger =>
        {
            var ev = BuildTriggerQueuedEvent(trigger);
            if (trigger.UnitBattleWinDraw?.TurnReward is not null)
                return ev with { Payload = new Dictionary<string, object?>(ev.Payload) {
                    ["sourceObjectId"] = ResolutionResult.VisibleObjectIdForViewer(resultState, trigger.SourceObjectId, ProjectionViewers.Spectator),
                    ["battleWinContextHash"] = MatchStateHasher.HashValue(trigger.UnitBattleWinDraw) } };
            return ev with { Payload = new Dictionary<string, object?>(ev.Payload)
            { ["battleWinContext"] = (object?)trigger.UnitBattleWinDraw ?? (object?)trigger.LegendBattleWinDraw ?? (object?)trigger.KhazixBattleWin ?? trigger.DravenBattleWinScore } };
        }));
        return resultState with
        {
            PlayerZones = zones, CardObjects = cards, ObjectLocations = ReconcileObjectLocations(resultState.ObjectLocations, zones),
            PendingBattleResult = continuation, TriggerQueue = resultState.TriggerQueue.Concat(queued).ToArray(),
            // CN 468.3.c, 124, 446.1. Each survivor inherits the win, even before
            // gaining a first-win ability. Capture all current skills before recording it.
            BattleWinnersThisTurn = winner is null ? resultState.BattleWinnersThisTurn
                : (resultState.BattleWinnersThisTurn ?? []).Union((winner == attacker ? liveAttackers : liveDefenders)
                    .Select(id => new ObjectBinding(id, resultState.CardObjects[id].ObjectGeneration))).ToArray(),
            UntilEndOfTurnEffects = scoreObservations.Aggregate(resultState.UntilEndOfTurnEffects,
                (effects, captured) => AddUntilEndOfTurnEffect(effects, captured.UsedMarker)),
            TimingState = TimingStates.NeutralClosed, FocusPlayerId = null, PriorityPlayerId = null,
            PassedFocusPlayerIds = [], PassedPriorityPlayerIds = []
        };

        string[] LiveParty(string player) => resultState.ObjectLocations.Where(entry => entry.Value.Zone == "BATTLEFIELD"
            && entry.Value.BattlefieldObjectId == battlefield
            && resultState.CardObjects.TryGetValue(entry.Key, out var card) && IsFaceUpNonStandbyUnit(card)
            && resultState.PlayerZones.TryGetValue(entry.Value.PlayerId, out var ownerZones)
            && ownerZones.Battlefields.Contains(entry.Key)
            && EffectiveFieldControllerId(resultState.PlayerZones, entry.Key, card) == player)
            .Select(entry => entry.Key).Order(StringComparer.Ordinal).ToArray();
    }

    private static string BattleResultReason(BattleResultContinuation c) => c.WinnerPlayerId is not null ? "BATTLE_CLOSED"
        : c.AttackerRecalledByBattleCleanup ? CleanupRecallNoResultReason
        : c.SurvivingAttackerObjectIds.Count == 0 && c.SurvivingDefenderObjectIds.Count == 0
            ? "ALL_PARTICIPANTS_DESTROYED" : "BOTH_SIDES_RETAIN_UNITS";

    private static GameEvent BuildBattleNoResultEvent(BattleResultContinuation c)
        => new("BATTLE_NO_RESULT", "战斗没有胜者", new Dictionary<string, object?> {
            ["battlefieldId"] = c.BattlefieldId, ["attackingPlayerId"] = c.AttackingPlayerId,
            ["defendingPlayerId"] = c.DefendingPlayerId, ["attackerObjectIds"] = c.AttackerObjectIds.ToArray(),
            ["defenderObjectIds"] = c.DefenderObjectIds.ToArray(),
            ["survivingAttackerObjectIds"] = c.SurvivingAttackerObjectIds.ToArray(),
            ["survivingDefenderObjectIds"] = c.SurvivingDefenderObjectIds.ToArray(), ["reason"] = BattleResultReason(c) });

    private static ResolutionResult AdvanceBattleResultContinuation(ResolutionResult result)
    {
        var state = result.State;
        if (!result.Accepted || state.PendingBattleResult is not { } continuation) return result;
        if (state.Status != MatchStatuses.InProgress) return result;
        if (IsChainUnfinished(state)) return result;
        var events = result.Events.ToList();
        if (continuation.Stage == "CLEANUP_TRIGGERS")
            return Rebuild(DetermineBattleResultAfterCleanup(state, continuation, events), events);
        if (continuation.Stage == "RESULT_TRIGGERS")
        {
            state = state with { PendingBattleResult = continuation with { Stage = "CONTROL_TRIGGERS" },
                TimingState = TimingStates.NeutralOpen, PriorityPlayerId = null, PassedPriorityPlayerIds = [] };
            var control = ResolveNonBattlefieldControlAfterSpellDuelClosed(state, continuation.BattlefieldId,
                concludingBattle: true, battleWinnerPlayerId: continuation.WinnerPlayerId,
                assignedOverkillDamage: continuation.AssignedOverkillDamage);
            state = control.State;
            events.AddRange(control.Events);
            // Collect control-generated observers before deciding whether the
            // battle can close, even if the direct resolver queued no skills.
            return Rebuild(state, events);
        }

        var zones = NormalizeZonesForSeats(state);
        var cards = state.CardObjects.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        CloseResolvedBattle(zones, cards, state.ObjectLocations, continuation.BattlefieldId, continuation.AttackerObjectIds,
            continuation.DefenderObjectIds, events, forceClosureEvent: true, participants: continuation.PublicObjectBindings
                .Concat(BattleLimitedMarkers.Fighters(state, continuation.BattlefieldId)).ToArray());
        var resultKind = continuation.WinnerPlayerId is null ? "NO_RESULT" : "CLOSED";
        var resultReason = BattleResultReason(continuation);
        var history = new BattleResolutionState(
            $"battle-result:{state.Tick}:{resultKind}:{continuation.BattlefieldId}:{continuation.AttackerObjectIds.FirstOrDefault() ?? continuation.AttackingPlayerId}",
            state.Tick, resultKind, resultReason, continuation.BattlefieldId, continuation.AttackingPlayerId,
            continuation.DefendingPlayerId, continuation.WinnerPlayerId, continuation.AttackerObjectIds,
            continuation.DefenderObjectIds, continuation.SurvivingAttackerObjectIds, continuation.SurvivingDefenderObjectIds,
            continuation.DestroyedObjectIds, continuation.RelatedEventKinds.Append("BATTLE_CLOSED").Distinct().ToArray())
        { PublicObjectBindings = continuation.PublicObjectBindings };
        state = state with
        {
            PendingBattleResult = null, CardObjects = cards, PlayerZones = zones,
            BattleResolutions = new[] { history }.Concat(state.BattleResolutions).Take(12).ToArray(),
            UntilEndOfTurnEffects = AddUntilEndOfTurnEffect(ClearBattleDamageAssignmentLedgerMarkers(
                ClearBattleResponseDeclarationContextMarkers(state.UntilEndOfTurnEffects)),
                BattlefieldTaskMarkers.BattleSkipped(continuation.BattlefieldId)),
            ActivePlayerId = state.TurnPlayerId, TimingState = TimingStates.NeutralOpen,
            PriorityPlayerId = null, FocusPlayerId = null, PassedFocusPlayerIds = [], PassedPriorityPlayerIds = []
        };
        // CN 323.7, 463: a battlefield that is contested after the battle, by a unit that came while its result was settled, gets a
        // new duel, whether or not both players have units there. The completed battle's markers must not suppress it.
        if (state.BattlefieldStates.TryGetValue(continuation.BattlefieldId, out var battlefield) && battlefield.Contested)
            state = state with { UntilEndOfTurnEffects = state.UntilEndOfTurnEffects
                .Where(effect => effect != BattlefieldTaskMarkers.BattleSkipped(continuation.BattlefieldId)
                    && effect != BattlefieldTaskMarkers.SpellDuelCompleted(continuation.BattlefieldId)).ToArray() };
        // CN 468.7.c, 323.4/9: collect expiry deaths and their triggers before checking the next battle.
        return Rebuild(state, events);

        ResolutionResult Rebuild(MatchState next, IReadOnlyList<GameEvent> allEvents)
            => result with { State = next, Events = allEvents, Snapshots = ResolutionResult.BuildSnapshots(next), Prompts = BuildCorePrompts(next) };
    }

    private static StackResolutionResult ResolveLegendBattleWinDraw(MatchState state, StackItemState item,
        LegendBattleWinDrawContext context)
    {
        var zones = NormalizeZonesForSeats(state);
        var events = new List<GameEvent> { new("LEGEND_TRIGGER_RESOLVED", "荣耀行刑官赢得战斗，抽一张牌",
            new Dictionary<string, object?> { ["playerId"] = context.ControllerId, ["legendCardNo"] = context.CardNo,
                ["sourceObjectId"] = context.Source.ObjectId, ["battlefieldId"] = context.BattlefieldId,
                ["trigger"] = "BATTLE_WON_DRAW_ONE" }) };
        var cards = state.CardObjects.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        var draw = ApplyDrawToPlayer(state, zones, cards, state.PlayerScores, context.ControllerId, 1,
            state.RngCursor, events, deferNormalVictory: true);
        return NoopStackResolutionResult(state) with { PlayerZones = zones, CardObjects = cards, PlayerScores = draw.PlayerScores,
            WinnerPlayerId = draw.WinnerPlayerId, RngCursor = draw.RngCursor, Events = events,
            ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, zones) };
    }
}
