using Riftbound.Contracts;
using System.Text.Json.Serialization;

namespace Riftbound.Engine;

public sealed record TurnDeathLedger(int TurnNumber, IReadOnlyDictionary<string,int> Counts)
{
    public IReadOnlyList<string> PermanentControllers { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? StartPhaseUnitControllers { get; init; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal IReadOnlyList<PermanentDeath>? Permanents { get; init; }
}
// CardNo is the face it had: a 映像 goes by the card it copied, so only WasToken tells that it ceased to exist.
public sealed record DestroyedUnitFact(string ObjectId, string CardNo, string OwnerId, string ControllerId, long Generation, bool WasMinion,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool WasStunned = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool WasToken = false);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DeathObserverContext(string CardNo, string Kind, long SourceGeneration, DestroyedUnitFact Destroyed)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RuleTextInstanceId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RuleTextInstanceBinding? Origin { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObjectLocationState? SourceLocation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObjectLocationState? DestroyedLocation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? DestroyedHadBoon { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DestructionAttribution? Attribution { get; init; }
}
internal sealed record CapturedDeathObserver(string ObjectId, string ControllerId, DeathObserverContext Context);
internal sealed record CapturedUnitDeath(string Id, string ChoiceId, int Batch, int TurnNumber, DestroyedUnitFact Unit, IReadOnlyList<CapturedDeathObserver> Observers)
{
    internal bool InCleanup { get; init; }
    internal PermanentPlayPhase? PlayPhase { get; init; }
    internal string? InactiveBattlefieldDeathMarker { get; init; }
    public IReadOnlyList<LastBreathUnitCreationContext> UnitCreations { get; init; } = [];
    public IReadOnlyList<LastBreathRuneCallContext> RuneCalls { get; init; } = [];
    public IReadOnlyList<LastBreathDrawContext> Draws { get; init; } = [];
    public IReadOnlyList<UnitEventContext> LastBreathUnitEvents { get; init; } = [];
    public IReadOnlyList<LastBreathBattlefieldDamageContext> BattlefieldDamages { get; init; } = [];
    public IReadOnlyList<LastBreathMightContext> LastBreathMights { get; init; } = [];
    public IReadOnlyList<DravenBattleDeathScoreContext> DravenBattleDeathScores { get; init; } = [];
    public DestructionAttribution? Attribution { get; init; }
    public IReadOnlyList<CapturedGraveyardPlay> GraveyardPlays { get; init; } = [];
    public string? StartPhaseTurnPlayerId { get; init; }
    public IReadOnlyList<StartPhaseDeathUnitEvent> StartPhaseUnitEvents { get; init; } = [];
}

public sealed partial class CoreRuleEngine
{
    internal const string DeathObserverEffect = "FRIENDLY_UNIT_DEATH_OBSERVER";
    internal static bool IsDeathObserverKind(string kind) => kind is TriggerKinds.UnitFriendlyDestroyedPowerUntilEndOfTurn
        or TriggerKinds.UnitFriendlyDestroyedGainExperience or TriggerKinds.UnitFirstFriendlyDestroyedDrawOne
        or TriggerKinds.UnitDestroyedNonMinionCreateMinion
        or TriggerKinds.UnitEnemyDestroyedHereOncePerTurnCallRune or TriggerKinds.UnitStunnedEnemyDestroyedHereDraw
        or TriggerKinds.UnitFriendlyBatchDestroyedBoon or TriggerKinds.BattlefieldFirstNonTokenDestroyedCreateMinion
        or TriggerKinds.PlayerDestroysStunnedEnemyDraw or TriggerKinds.FriendlyBoonedUnitDestroyedBoonOther
        or TriggerKinds.SourceEnemyBatchDestroyedReady or TriggerKinds.SourceBattlefieldEnemyDestroyedOnceGold
        or TriggerKinds.FriendlyUnitDestroyedExhaustDrawHandToDeck;

    private static bool MatchingLocalDeath(DeathObserverContext c, string controller)
        => !string.IsNullOrWhiteSpace(c.Destroyed.ControllerId) && c.Destroyed.ControllerId != controller
            && c.SourceLocation is { } source && c.DestroyedLocation is { } target
            && !string.IsNullOrWhiteSpace(source.PlayerId) && !string.IsNullOrWhiteSpace(target.PlayerId)
            && source.Zone == target.Zone && (source.Zone == "BASE" ? source.PlayerId == target.PlayerId
                : source.Zone == "BATTLEFIELD" && !string.IsNullOrWhiteSpace(source.BattlefieldObjectId)
                    && source.BattlefieldObjectId == target.BattlefieldObjectId);

    private static string OncePerTurnDeathObserverMarker(CapturedDeathObserver observer)
        => $"DEATH_OBSERVER_ONCE:{observer.ObjectId}:{observer.Context.SourceGeneration}:{observer.Context.Kind}:{observer.Context.RuleTextInstanceId ?? "PRINTED"}"
            + (observer.Context.Kind == TriggerKinds.BattlefieldFirstNonTokenDestroyedCreateMinion ? ":" + observer.ControllerId : "");

    internal static string DeathObserverIdentity(string source, DeathObserverContext context)
        => MatchStateHasher.HashValue(new { ObjectId = source, context.SourceGeneration, context.RuleTextInstanceId });

    private static bool ValidLocalFriendlyDeath(DeathObserverContext c, string controller, string source)
        => c.Destroyed.ControllerId == controller && !c.Destroyed.WasToken
            && c.Origin is null && c.RuleTextInstanceId is null
            && c.SourceLocation is { Zone: "BATTLEFIELD" } location && location.BattlefieldObjectId == source
            && c.DestroyedLocation is { Zone: "BATTLEFIELD" } destroyed && destroyed.BattlefieldObjectId == source
            && !string.IsNullOrWhiteSpace(location.PlayerId) && !string.IsNullOrWhiteSpace(destroyed.PlayerId);

    internal static bool ValidDeathObserver(DeathObserverContext c, string effect, string controller, string source, string? cardNo=null)
        => effect == DeathObserverEffect && c.SourceGeneration >= 0 && (cardNo is null || cardNo == c.CardNo)
            && c.Destroyed is { Generation: >= 0 } d && !string.IsNullOrWhiteSpace(d.ObjectId) && d.ObjectId != source
            && !string.IsNullOrWhiteSpace(d.CardNo) && !string.IsNullOrWhiteSpace(d.OwnerId)
            && MatchingDeathObserverRelation(c, controller, source)
            && ValidAdditionalDeathObserverConditions(c, controller)
            && IsDeathObserverKind(c.Kind) && UnitDestroyedTriggerSpecRules.TryGetTrigger(c.CardNo,t=>t.Kind==c.Kind,out _)
            && (c.Kind != TriggerKinds.UnitDestroyedNonMinionCreateMinion || !d.WasMinion)
            && (c.Origin is null ? c.RuleTextInstanceId is null
                : c.Origin.Unit is { } unit && unit.ObjectId == source && unit.Generation == c.SourceGeneration
                    && c.Origin.CardNo == c.CardNo && c.Origin.Equipment is { Generation: >= 0 } equipment
                    && c.Origin.Revision > 0 && c.RuleTextInstanceId == $"ATTACHED:{equipment.ObjectId}:{equipment.Generation}:{c.Origin.Revision}");

    internal static bool ValidDeathObserver(MatchState state, DeathObserverContext c, string effect,
        string controller, string source, string? cardNo = null)
        => ValidDeathObserver(c, effect, controller, source, cardNo)
            && (c.Kind is not (TriggerKinds.UnitEnemyDestroyedHereOncePerTurnCallRune or TriggerKinds.UnitStunnedEnemyDestroyedHereDraw or TriggerKinds.PlayerDestroysStunnedEnemyDraw)
                    && !IsEnemySourceDeathKind(c.Kind)
                || state.Seats.ContainsKey(controller) && state.Seats.ContainsKey(c.Destroyed.ControllerId))
            && (c.Attribution is null || ValidDestructionAttribution(state, c.Attribution))
            && (!state.CardObjects.TryGetValue(source, out var currentSource) || c.SourceGeneration <= currentSource.ObjectGeneration)
            && (!IsEnemySourceDeathKind(c.Kind) || c.SourceLocation is null || state.Seats.ContainsKey(c.SourceLocation.PlayerId))
            && AttachedRuleTextRules.ValidCaptured(state, c.Origin, source, c.SourceGeneration, c.CardNo);

    // The public death fact is unchanged. Grant bindings belong to authority;
    // the equipment may since have moved into a private zone.
    internal static DeathObserverContext? PublicDeathObserver(DeathObserverContext? c)
        => c is null ? null : c with { RuleTextInstanceId = null, Origin = null, Attribution = null };

    internal static string DeathObserverLabel(DeathObserverContext c)
    {
        var source=CardBehaviorRegistry.TryGetByCardNo(c.CardNo,out var card) ? card.DisplayName : c.CardNo;
        var victim=CardBehaviorRegistry.TryGetByCardNo(c.Destroyed.CardNo,out var unit) ? unit.DisplayName : P6TokenFactoryCatalog.TryGetByCardNo(c.Destroyed.CardNo,out var token) ? token.CardName : c.Destroyed.CardNo;
        var effect=c.Kind switch { TriggerKinds.UnitDestroyedNonMinionCreateMinion or TriggerKinds.BattlefieldFirstNonTokenDestroyedCreateMinion=>"打出随从",TriggerKinds.UnitFriendlyDestroyedGainExperience=>"获得经验",TriggerKinds.UnitFirstFriendlyDestroyedDrawOne=>"本回合首次死亡：抽牌",TriggerKinds.UnitEnemyDestroyedHereOncePerTurnCallRune=>"召出休眠符文", TriggerKinds.UnitStunnedEnemyDestroyedHereDraw=>"眩晕敌方单位被摧毁：抽牌", TriggerKinds.PlayerDestroysStunnedEnemyDraw=>"摧毁被眩晕的敌方单位：横置并抽牌", TriggerKinds.FriendlyBoonedUnitDestroyedBoonOther=>"拥有增益的友方单位被摧毁：给予另一单位增益", TriggerKinds.UnitFriendlyBatchDestroyedBoon=>"友方单位被摧毁：给予增益", TriggerKinds.SourceEnemyBatchDestroyedReady=>"敌方单位被摧毁：变为活跃状态", TriggerKinds.SourceBattlefieldEnemyDestroyedOnceGold=>"本回合敌方单位被摧毁：打出休眠金币", _=>"本回合战力 +2" };
        return $"{source}：{effect}（{victim}被摧毁）";
    }

    private static bool NeedsDeathObserverTarget(StackItemState item)
        => item.DeathObserver?.Kind is TriggerKinds.UnitFriendlyBatchDestroyedBoon or TriggerKinds.FriendlyBoonedUnitDestroyedBoonOther;

    private static string[] DeathObserverTargets(MatchState state, StackItemState item)
        => state.CardObjects.Values.Where(c => IsFaceUpNonStandbyUnit(c) && IsObjectOnField(state.PlayerZones, c.ObjectId)
            && EffectiveFieldControllerId(state.PlayerZones, c.ObjectId, c) == item.ControllerId
            && (item.DeathObserver!.Kind != TriggerKinds.FriendlyBoonedUnitDestroyedBoonOther
                || c.ObjectId != item.DeathObserver.Destroyed.ObjectId || c.ObjectGeneration != item.DeathObserver.Destroyed.Generation)
            && TargetProtectionRules.IsLegalActivatedSkillTarget(state, item.ControllerId, c.ObjectId))
            .Select(c => c.ObjectId).Order(StringComparer.Ordinal).ToArray();

    private static PendingCardChoiceState DeathObserverChoice(MatchState state, StackItemState item)
    {
        var legal = DeathObserverTargets(state, item);
        return new("DEATH-OBSERVER:" + item.StackItemId, "TRIGGER_CONFIRMATION", item.ControllerId, 1, 1,
            legal, legal, "选择一名友方单位获得增益；确认后双方可以响应。", item.SourceObjectId, item.EffectKind)
            { ResolvingStackItemId = item.StackItemId };
    }

    private static ResolutionResult PrepareDeathObserverTarget(ResolutionResult result, StackItemState item)
    {
        var choice = DeathObserverChoice(result.State, item);
        if (choice.LegalObjectIds.Count == 0) return PrepareTriggerConfirmation(DiscardUnconfirmedTrigger(result, item));
        var state = result.State with { PendingCardChoice = choice, ActivePlayerId = item.ControllerId, PriorityPlayerId = null };
        return result with { State = state, Snapshots = ResolutionResult.BuildSnapshots(state), Prompts = BuildCorePrompts(state) };
    }

    internal static bool ValidDeathObserverTargets(StackItemState item)
        => item.TargetGenerations is null ? item.TargetObjectIds.Count == 0
            : NeedsDeathObserverTarget(item) && item.TargetObjectIds.Count == 1 && item.TargetGenerations.Count == 1
                && item.TargetGenerations.TryGetValue(item.TargetObjectIds[0], out var generation) && generation >= 0;

    internal static bool ValidDeathObserverChoice(MatchState state, PendingCardChoiceState choice)
    {
        var item = state.StackItems.FirstOrDefault(i => i.StackItemId == choice.ResolvingStackItemId);
        if (item?.DeathObserver is not { } c || !NeedsDeathObserverTarget(item) || item.TargetGenerations is not null
            || !ValidDeathObserver(state, c, item.EffectKind, item.ControllerId, item.SourceObjectId, item.CardNo)) return false;
        var expected = DeathObserverChoice(state, item);
        return choice.ChoiceId == expected.ChoiceId && choice.ChoiceWindow == expected.ChoiceWindow
            && choice.PlayerId == expected.PlayerId && choice.SourceObjectId == expected.SourceObjectId && choice.EffectKind == expected.EffectKind
            && choice.RequiredCount == 1 && choice.MaxCount == 1 && choice.ContextObjectIds.SequenceEqual(expected.ContextObjectIds)
            && choice.LegalObjectIds.SequenceEqual(expected.LegalObjectIds);
    }

    private static CapturedUnitDeath? CaptureUnitDeath(MatchState state, IReadOnlyDictionary<string,PlayerZones> zones,
        IReadOnlyDictionary<string,CardObjectState> cards, CardObjectState unit)
    {
        if (!unit.Tags.Contains(CardObjectTags.UnitCard) || unit.IsFaceDown) return null;
        var frame=RuleChoices.Value!;
        var controller=EffectiveFieldControllerId(zones,unit.ObjectId,unit);
        var fact=new DestroyedUnitFact(unit.ObjectId,unit.CardNo ?? "",unit.OwnerId ?? controller,controller,unit.ObjectGeneration,unit.Tags.Contains(CardObjectTags.MinionTokenFamily), IsStunnedForBattle(unit), TokenObjectRules.IsToken(unit));
        var observers=new List<CapturedDeathObserver>();
        var locations = frame.CurrentDestructionLocations ?? state.ObjectLocations;
        // CN 383.2.c.2: an observer leaving in the same action does not trigger.
        // A nested resource cost has its own destruction batch, before the outer death.
        foreach(var source in cards.Values.OrderBy(c=>c.ObjectId,StringComparer.Ordinal))
            if (source.ObjectId != unit.ObjectId && !frame.CurrentDestructions.Contains(source.ObjectId)
                && !source.IsFaceDown
                && ((source.Tags.Contains(CardObjectTags.UnitCard) || source.Tags.Contains(CardObjectTags.EquipmentCard))
                        && IsObjectOnField(zones,source.ObjectId)
                    || zones.Values.Any(zone => zone.LegendZone.Contains(source.ObjectId))))
                foreach (var instance in AttachedRuleTextRules.Instances(zones, cards, source))
                    if (!(instance.Origin is { } origin && frame.CurrentDestructions.Contains(origin.Equipment.ObjectId))
                        && UnitDestroyedTriggerSpecRules.TryGetTrigger(instance.CardNo, t => IsDeathObserverKind(t.Kind), out var spec)
                        && (spec.Kind != TriggerKinds.UnitDestroyedNonMinionCreateMinion || !fact.WasMinion))
                    {
                        var observerController = EffectivePublicStaticAuraSourceControllerId(zones, source.ObjectId, source);
                        var localEnemy = spec.Kind is TriggerKinds.UnitEnemyDestroyedHereOncePerTurnCallRune or TriggerKinds.UnitStunnedEnemyDestroyedHereDraw;
                        var globalEnemy = spec.Kind == TriggerKinds.PlayerDestroysStunnedEnemyDraw || IsEnemySourceDeathKind(spec.Kind);
                        if (spec.Kind is TriggerKinds.UnitStunnedEnemyDestroyedHereDraw or TriggerKinds.PlayerDestroysStunnedEnemyDraw
                            && !fact.WasStunned) continue;
                        if (spec.Kind == TriggerKinds.FriendlyBoonedUnitDestroyedBoonOther && BoonRules.Count(unit) == 0) continue;
                        if (localEnemy || globalEnemy ? observerController == controller || localEnemy && !IsSameFieldLocation(zones, locations, unit.ObjectId, source.ObjectId)
                            : observerController != controller) continue;
                        ObjectLocationState? observerLocation = null, destroyedLocation = null;
                        if (localEnemy || spec.RequiresSourceBattlefieldAtTrigger == true)
                        {
                            if (!TryGetPreciseFieldLocation(zones, locations, source.ObjectId, out var capturedSource)
                                || spec.RequiresSourceBattlefieldAtTrigger == true && capturedSource.Zone != "BATTLEFIELD") continue;
                            observerLocation = capturedSource;
                            if (localEnemy)
                            {
                                if (!TryGetPreciseFieldLocation(zones, locations, unit.ObjectId, out var capturedDestroyed)) continue;
                                destroyedLocation = capturedDestroyed;
                            }
                        }
                        observers.Add(new(source.ObjectId, observerController,
                            new(instance.CardNo, spec.Kind, source.ObjectGeneration, fact) {
                                RuleTextInstanceId = instance.Origin is null ? null : instance.Id, Origin = instance.Origin,
                                SourceLocation = observerLocation, DestroyedLocation = destroyedLocation,
                                DestroyedHadBoon = spec.Kind == TriggerKinds.FriendlyBoonedUnitDestroyedBoonOther ? true : null }));
                    }
        string? inactiveMarker = null;
        if (!fact.WasToken && TryGetPreciseFieldLocation(zones, locations, unit.ObjectId, out var battlefieldDeathLocation)
            && battlefieldDeathLocation.Zone == "BATTLEFIELD" && battlefieldDeathLocation.BattlefieldObjectId is { } battlefieldId
            && cards.TryGetValue(battlefieldId, out var battlefield) && !battlefield.IsFaceDown
            && battlefield.Tags.Contains(P6TokenFactoryCatalog.BattlefieldCardTag)
            && IsObjectOnField(zones, battlefieldId)
            && TryGetPreciseFieldLocation(zones, locations, battlefieldId, out var sourceLocation))
        {
            var replaced = ReplacedBattlefieldCard(zones, cards, battlefield);
            var face = replaced ?? battlefield;
            if (BattlefieldTriggerSpecRules.TryGetTrigger(face.CardNo,
                t => t.Kind == TriggerKinds.BattlefieldFirstNonTokenDestroyedCreateMinion, out _))
            {
                var observer = new CapturedDeathObserver(battlefieldId, controller,
                    new(face.CardNo!, TriggerKinds.BattlefieldFirstNonTokenDestroyedCreateMinion, battlefield.ObjectGeneration, fact) {
                        SourceLocation = sourceLocation, DestroyedLocation = battlefieldDeathLocation });
                // No simultaneous-death choice or trigger while the printed skill is absent.
                if (replaced is null) observers.Add(observer);
                else inactiveMarker = OncePerTurnDeathObserverMarker(observer);
            }
        }
        var (deathId, choiceId) = frame.NextDeath();
        return new(deathId, choiceId, frame.CurrentDestructionBatch ?? frame.DestructionBatchSequence++, state.TurnNumber, fact, observers) {
            InCleanup = frame.InCleanup, PlayPhase = frame.ObservationPhase, InactiveBattlefieldDeathMarker = inactiveMarker,
            StartPhaseUnitEvents = CaptureStartPhaseDeathUnitEvents(state, zones, cards, fact, deathId),
            StartPhaseTurnPlayerId = IsOwnBeginningPhase(state, controller)
                ? state.TurnPlayerId : null,
            UnitCreations = CaptureLastBreathUnitCreations(state, zones, cards, unit, deathId),
            RuneCalls = CaptureLastBreathRuneCalls(state, zones, cards, unit, deathId),
            Draws = CaptureLastBreathDraws(state, zones, cards, unit, deathId),
            LastBreathUnitEvents = CaptureLastBreathUnitEvents(state, zones, cards, unit, deathId, fact),
            BattlefieldDamages = CaptureLastBreathBattlefieldDamage(state, zones, cards, unit, deathId),
            DravenBattleDeathScores = CaptureDravenBattleDeathScores(state, zones, cards,
                frame.CurrentDestructionLocations ?? state.ObjectLocations, unit, deathId, state.Tick + 1),
            LastBreathMights = CaptureLastBreathMight(state, zones, cards, unit), GraveyardPlays = CaptureGraveyardPlays(zones, cards, unit) };
    }

    // 独立收集的绝念和装备技能沿用同一次摧毁的阶段。事件仍只序列化原来的技能列表。
    private sealed class DestructionObservations<T>(T[] skills, PermanentPlayPhase phase)
        : System.Collections.ObjectModel.ReadOnlyCollection<T>(skills)
    {
        public PermanentPlayPhase Phase { get; } = phase;
    }

    private static IReadOnlyList<T> ObserveDestruction<T>(T[] skills, PermanentPlayPhase? phase)
        => skills.Length > 0 && phase is { } observed ? new DestructionObservations<T>(skills, observed) : skills;

    private static void RecordDestructionPhase<T>(TriggerQueueItemState trigger, IReadOnlyList<T> skills)
    {
        if (skills is DestructionObservations<T> observed)
            RuleChoices.Value!.RecordPlayPhase(trigger.TriggerId, observed.Phase);
    }

    private static ResolutionResult RecordDeathObservers(MatchState before, ResolutionResult result)
    {
        if (!result.Accepted) return result;
        var frame = RuleChoices.Value!;
        result = QueueBombDestructionObservers(result);
        result = QueueEquipmentDestructionObservers(result);
        result = QueueEquipmentLastBreathDraws(result);
        var state=result.State;
        var ledger = RuleChoices.Value?.ResourceDeathLedger ?? before.DeathLedger;
        var counts=(ledger.TurnNumber==state.TurnNumber ? ledger.Counts : new Dictionary<string,int>())
            .ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal);
        var events=new List<GameEvent>(); var queue=state.TriggerQueue.ToList(); var seen=new HashSet<string>();
        var effects = state.UntilEndOfTurnEffects;
        var permanentControllers = (ledger.TurnNumber == state.TurnNumber ? ledger.PermanentControllers : [])
            .Concat(RuleChoices.Value?.DestroyedPermanentControllers.Where(entry => entry.TurnNumber == state.TurnNumber)
                .Select(entry => entry.ControllerId) ?? [])
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var deaths = result.Events.Select(e => e.Payload.GetValueOrDefault("capturedUnitDeath"))
            .OfType<CapturedUnitDeath>().DistinctBy(d => d.Id).Where(d => d.TurnNumber == state.TurnNumber).ToArray();
        var startPhaseUnitControllers = (ledger.TurnNumber == state.TurnNumber
                ? ledger.StartPhaseUnitControllers ?? [] : [])
            .Concat(deaths.Select(death => death.StartPhaseTurnPlayerId).OfType<string>())
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var firstChoices = new Dictionary<(int Batch, string Source, string? Instance, string Controller), string>();
        var visitedBatches = new HashSet<int>();
        var observedBatches = new HashSet<(int Batch, string Source, string? Instance)>();
        foreach(var ev in result.Events)
        {
            events.Add(ev.Payload.ContainsKey("capturedUnitDeath") ? ev with { Payload=ev.Payload.Where(p=>p.Key!="capturedUnitDeath").ToDictionary(p=>p.Key,p=>p.Value) } : ev);
            if (!ev.Payload.TryGetValue("capturedUnitDeath",out var raw) || raw is not CapturedUnitDeath death || !seen.Add(death.Id)) continue;
            if (death.TurnNumber != state.TurnNumber) continue;
            if (death.InactiveBattlefieldDeathMarker is { } inactiveMarker)
                effects = AddUntilEndOfTurnEffect(effects, inactiveMarker);
            if (death.StartPhaseTurnPlayerId is { } startPlayer)
                events[^1] = events[^1] with { Payload = new Dictionary<string, object?>(events[^1].Payload) {
                    ["startPhaseUnitDestroyedForPlayerId"] = startPlayer,
                    ["startPhaseUnitDestroyedTurnNumber"] = death.TurnNumber } };
            if (death.DravenBattleDeathScores.Count > 0)
                events[^1] = events[^1] with { Payload = new Dictionary<string, object?>(events[^1].Payload)
                    { ["destroyedUnitFact"] = death.Unit, ["deathId"] = death.Id, ["deathBatch"] = death.Batch } };
            if (visitedBatches.Add(death.Batch) && state.Status == MatchStatuses.InProgress)
            {
                // CN 383.1.b: choose the occurrence when the first event happens simultaneously.
                var candidates = deaths.Where(d => d.Batch == death.Batch)
                    .SelectMany(d => d.Observers.Where(o => o.Context.Kind is TriggerKinds.UnitFirstFriendlyDestroyedDrawOne
                            or TriggerKinds.BattlefieldFirstNonTokenDestroyedCreateMinion)
                        .Select(o => (Death: d, Observer: o)))
                    .GroupBy(x => (x.Observer.ObjectId, x.Observer.Context.RuleTextInstanceId, x.Observer.ControllerId));
                foreach (var group in candidates)
                {
                    var observer = group.First().Observer;
                    if (observer.Context.Kind == TriggerKinds.BattlefieldFirstNonTokenDestroyedCreateMinion
                        ? effects.Contains(OncePerTurnDeathObserverMarker(observer), StringComparer.Ordinal)
                        : counts.GetValueOrDefault(observer.ControllerId) > 0) continue;
                    var options = group.Select(x => new RuleChoiceOption(x.Death.ChoiceId,
                        DeathObserverLabel(x.Observer.Context), [x.Death.Unit.ObjectId, observer.ObjectId])).ToArray();
                    firstChoices[(death.Batch, group.Key.ObjectId, group.Key.RuleTextInstanceId, group.Key.ControllerId)] = options.Length == 1 ? options[0].Id
                        : RuleChoices.Value!.Choose(observer.ControllerId, "选择本次同时死亡中的一次，触发每回合首次死亡技能。", options, kind: "FIRST_DEATH_OCCURRENCE");
                }
            }
            var prior=counts.GetValueOrDefault(death.Unit.ControllerId);
            counts[death.Unit.ControllerId]=prior+1;
            if (state.Status!=MatchStatuses.InProgress) continue;
            var firstTrigger = queue.Count;
            QueueLastBreathUnitEvents(state, death, queue, events);
            QueueDamageInstructionReflexives(state, death, queue, events);
            foreach (var captured in death.UnitCreations)
            {
                var context = captured with { CreatedAtTick = RuleChoices.Value?.CompletionTick ?? state.Tick };
                var trigger = LastBreathUnitCreationTrigger(context);
                queue.Add(trigger); events.Add(BuildTriggerQueuedEvent(trigger));
            }
            foreach (var captured in death.RuneCalls)
            {
                var context = captured with { CreatedAtTick = RuleChoices.Value?.CompletionTick ?? state.Tick };
                var trigger = LastBreathRuneCallTrigger(context);
                queue.Add(trigger); events.Add(BuildTriggerQueuedEvent(trigger));
            }
            foreach (var captured in death.Draws)
            {
                var context = captured with { CreatedAtTick = RuleChoices.Value?.CompletionTick ?? state.Tick };
                var trigger = LastBreathDrawTrigger(context);
                queue.Add(trigger); events.Add(BuildTriggerQueuedEvent(trigger));
            }
            foreach (var captured in death.BattlefieldDamages)
            {
                var context = captured with { CreatedAtTick = RuleChoices.Value?.CompletionTick ?? state.Tick };
                var trigger = LastBreathBattlefieldDamageTrigger(context);
                queue.Add(trigger); events.Add(BuildTriggerQueuedEvent(trigger));
            }
            QueueGraveyardPlays(state, death, deaths, queue, events);
            foreach (var captured in death.DravenBattleDeathScores)
            {
                // An optional replacement may suspend the parent instruction; its
                // committed death belongs to this accepted completion tick.
                var dravenDeath = captured with { DeathTick = RuleChoices.Value?.CompletionTick ?? state.Tick };
                var trigger = BuildDravenBattleDeathScoreTrigger(dravenDeath);
                queue.Add(trigger);
                events.Add(BuildTriggerQueuedEvent(trigger) with { Payload = new Dictionary<string, object?>(BuildTriggerQueuedEvent(trigger).Payload)
                    { ["dravenBattleDeathScore"] = dravenDeath, ["deathId"] = death.Id, ["deathBatch"] = death.Batch,
                        ["enqueuedAtTick"] = dravenDeath.DeathTick } });
            }
            foreach (var captured in death.LastBreathMights.Where(c => UnitDestroyedTriggerSpecRules.TryGetTrigger(c.CardNo,
                UnitDestroyedTriggerSpecRules.IsLastBreathPowerfulDrawTrigger, out var spec)
                && c.Might >= spec.RequiredPowerThreshold.GetValueOrDefault(PowerfulUnitPowerThreshold)))
            {
                var trigger = new TriggerQueueItemState(
                    $"TRIGGER-{death.Id}{LastBreathMightTriggerSuffix(captured)}",
                    captured.ControllerId, death.Unit.ObjectId, TriggerKinds.UnitLastBreathPowerfulDraw, "UNIT_DESTROYED") {
                    SourceCardNo = captured.CardNo, LastBreathMight = captured };
                queue.Add(trigger); events.Add(BuildTriggerQueuedEvent(trigger));
            }
            foreach(var capturedObserver in death.Observers)
            {
                var observer = capturedObserver;
                if (observer.Context.Kind == TriggerKinds.PlayerDestroysStunnedEnemyDraw) {
                    // CN412.4 / 418.6.b.4 / 429.5.c: use the responsible
                    // player, including named units instructed by another player.
                    if (death.Attribution?.ResponsiblePlayerId != observer.ControllerId) continue;
                    observer = observer with { Context = observer.Context with { Attribution = death.Attribution } };
                }
                if (observer.Context.Kind is TriggerKinds.UnitFriendlyBatchDestroyedBoon or TriggerKinds.SourceEnemyBatchDestroyedReady
                    && !observedBatches.Add((death.Batch, observer.ObjectId, observer.Context.RuleTextInstanceId))) continue;
                if (observer.Context.Kind is TriggerKinds.UnitFirstFriendlyDestroyedDrawOne or TriggerKinds.BattlefieldFirstNonTokenDestroyedCreateMinion
                    && firstChoices.GetValueOrDefault((death.Batch, observer.ObjectId, observer.Context.RuleTextInstanceId, observer.ControllerId)) != death.ChoiceId) continue;
                if (observer.Context.Kind is TriggerKinds.UnitEnemyDestroyedHereOncePerTurnCallRune or TriggerKinds.BattlefieldFirstNonTokenDestroyedCreateMinion
                    or TriggerKinds.SourceBattlefieldEnemyDestroyedOnceGold)
                {
                    var marker = OncePerTurnDeathObserverMarker(observer);
                    if (effects.Contains(marker, StringComparer.Ordinal)) continue;
                    effects = AddUntilEndOfTurnEffect(effects, marker);
                }
                var instanceSuffix = observer.Context.RuleTextInstanceId is { } instance ? ":" + instance : "";
                // The source and its granting equipment may become private
                // while the earned skill is pending. Transport identifiers
                // must not retain either object's id after that transition.
                var identity = DeathObserverIdentity(observer.ObjectId, observer.Context);
                var trigger=new TriggerQueueItemState($"{(instanceSuffix.Length == 0 ? "" : "copied-")}{death.Id}-{identity}",observer.ControllerId,observer.ObjectId,
                    DeathObserverEffect,TriggerTimings.UnitDestroyed) { DeathObserver=observer.Context,SourceCardNo=observer.Context.CardNo };
                queue.Add(trigger); events.Add(BuildTriggerQueuedEvent(trigger));
            }
            // 绝念和旁观者都跟随这次死亡，不能拿旁观者自己的离场时刻代替。
            foreach (var trigger in queue.Skip(firstTrigger))
            {
                if (death.InCleanup) frame.CleanupTriggers.Add(trigger.TriggerId);
                frame.RecordPlayPhase(trigger.TriggerId, death.PlayPhase);
            }
        }
        QueueFirstStartPhaseDeathUnitEvents(before, state, ledger, deaths, queue, events);
        state=state with { DeathLedger=new(state.TurnNumber,counts) { PermanentControllers = permanentControllers,
            Permanents = ledger.TurnNumber == state.TurnNumber ? ledger.Permanents : null,
            StartPhaseUnitControllers = startPhaseUnitControllers.Length == 0 ? null : startPhaseUnitControllers },
            TriggerQueue=queue,UntilEndOfTurnEffects=effects };
        return result with { State=state,Events=events,Snapshots=ResolutionResult.BuildSnapshots(state),Prompts=BuildCorePrompts(state) };
    }

    private static StackResolutionResult ResolveDeathObserver(MatchState state, StackItemState item)
    {
        var c=item.DeathObserver!;
        if (!ValidDeathObserver(state,c,item.EffectKind,item.ControllerId,item.SourceObjectId,item.CardNo)
            || !UnitDestroyedTriggerSpecRules.TryGetTrigger(c.CardNo,t=>t.Kind==c.Kind,out var spec))
            throw new InvalidOperationException("Invalid captured death observer.");
        var resolved=BuildTriggerResolvedEvent(new TriggerQueueItemState(item.StackItemId,item.ControllerId,item.SourceObjectId,item.EffectKind,TriggerTimings.UnitDestroyed) { DeathObserver=c });
        if (IsEnemySourceDeathKind(c.Kind))
            return ResolveEnemySourceDeathObserver(state, item, c, spec, resolved);
        if (c.Kind == TriggerKinds.FriendlyUnitDestroyedExhaustDrawHandToDeck)
        {
            if (item.TriggerCost is null) throw new InvalidOperationException("Missing death-observer exhaust receipt.");
            var drawPut = ResolveDrawThenHandToDeck(state, item, spec.DrawCount.GetValueOrDefault(1));
            return drawPut with { Events = drawPut.Events.Select(e => e.Kind == "TRIGGER_RESOLVED" ? resolved : e).ToArray() };
        }
        if (c.Kind == TriggerKinds.UnitEnemyDestroyedHereOncePerTurnCallRune)
        {
            var zones = NormalizeZonesForSeats(state);
            var callCards = state.CardObjects.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            var called = CallRunes(zones, callCards, item.ControllerId, spec.RuneCallCount.GetValueOrDefault(1));
            var calledEvent = new GameEvent("RUNES_CALLED", "敌方单位被摧毁后召出休眠符文", new Dictionary<string, object?> {
                ["playerId"] = item.ControllerId, ["sourceObjectId"] = item.SourceObjectId,
                ["count"] = called.CalledRuneObjectIds.Count, ["runeObjectIds"] = called.CalledRuneObjectIds,
                ["reason"] = c.Kind });
            return NoopStackResolutionResult(state) with { PlayerZones = zones, CardObjects = callCards, Events = [resolved, calledEvent] };
        }
        if (c.Kind is TriggerKinds.UnitDestroyedNonMinionCreateMinion or TriggerKinds.BattlefieldFirstNonTokenDestroyedCreateMinion) {
            var batch=CreateUnitTokenBatch(state,item,P6TokenFactoryCatalog.ZaunMinionTokenCardNo,1+AdditionalUnitTokens(item),false,abilityId:c.Kind);
            return batch with { Events=new[] { resolved }.Concat(batch.Events).ToArray() };
        }
        if (c.Kind is TriggerKinds.UnitFirstFriendlyDestroyedDrawOne or TriggerKinds.UnitStunnedEnemyDestroyedHereDraw or TriggerKinds.PlayerDestroysStunnedEnemyDraw) {
            if (HasDeathObserverExhaustCost(item) && item.TriggerCost is null)
                throw new InvalidOperationException("Missing death-observer exhaust receipt.");
            var draw=ResolveLastBreathDrawStackItem(state,item,spec.DrawCount.GetValueOrDefault(1));
            return draw with { Events=draw.Events.Select(e=>e.Kind=="TRIGGER_RESOLVED" ? resolved : e).ToArray() };
        }
        var events=new List<GameEvent> { resolved };
        if (c.Kind is TriggerKinds.UnitFriendlyBatchDestroyedBoon or TriggerKinds.FriendlyBoonedUnitDestroyedBoonOther)
        {
            var boonCards = state.CardObjects.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            if (item.TargetObjectIds.SingleOrDefault() is { } target && DeathObserverTargets(state, item).Contains(target)
                && item.TargetGenerations?.GetValueOrDefault(target, -1) == boonCards[target].ObjectGeneration)
            {
                using var instruction = new MightInstructionScope(state, state.PlayerZones, boonCards, events);
                GrantLegendBoon(boonCards, target, item.ControllerId, item.SourceObjectId, item.EffectKind, events, state.PlayerZones);
            }
            return NoopStackResolutionResult(state) with { CardObjects = boonCards, Events = events };
        }
        if (c.Kind==TriggerKinds.UnitFriendlyDestroyedGainExperience)
            return NoopStackResolutionResult(state) with { PlayerExperience=GainExperience(NormalizeExperienceForSeats(state),item.ControllerId,
                spec.ExperienceCount.GetValueOrDefault(1),item,events,item.SourceObjectId,c.CardNo),Events=events };
        var cards=state.CardObjects.ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal);
        // The earned skill survives a control change, but cannot buff a new incarnation.
        if (cards.TryGetValue(item.SourceObjectId,out var source) && source.ObjectGeneration==c.SourceGeneration
            && IsObjectOnField(state.PlayerZones,source.ObjectId) && source.Tags.Contains(CardObjectTags.UnitCard))
        {
            var behavior=new CardBehaviorDefinition(c.CardNo,"幽魂半人马",0,c.Kind,0,0,PowerModifierAmount:spec.PowerDelta.GetValueOrDefault());
            cards[source.ObjectId]=ApplyPowerModifier(state, source,behavior,item,source.ObjectId,behavior.PowerModifierAmount,out var powerEvent);
            events.Add(powerEvent);
        }
        return NoopStackResolutionResult(state) with { CardObjects=cards,Events=events };
    }
}
