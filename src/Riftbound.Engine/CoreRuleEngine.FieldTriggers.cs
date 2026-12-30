using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed record TurnDrawLedger(int TurnNumber, IReadOnlyDictionary<string, int> Counts);
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record DisarmContribution(ObjectBinding Source, string CardNo, long FaceRevision,
    string? TokenFactoryCardNo, RuleTextInstanceBinding? Origin, bool FriendlyGrant, int Value)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CeasedSelfAbilitySource? CeasedSource { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SnapshotKeywordGrant { get; init; }
}
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record DisarmOrigin(long CapturedTick, long FaceRevision, IReadOnlyList<DisarmContribution> Contributions);
public sealed record FieldTriggerContext(string CardNo, string Kind, long SourceGeneration, string? BattlefieldId = null, string? ReturnFocusPlayerId = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public BombDestructionOrigin? BombDestruction { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public EquipmentDestructionOrigin? EquipmentDestruction { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PaidUnitTriggerOrigin? PaidUnitTrigger { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DisarmOrigin? Disarm { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public StunObserverOrigin? StunObserver { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SelfActionOrigin? SelfAction { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AttackMightDamageOrigin? AttackMightDamage { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RecycledCardBoonOrigin? RecycledBoon { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public EmpoweredTransitionContext? EmpoweredTransition { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ObjectLocationState? SourceLocation { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RuleTextInstanceBinding? Origin { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceTokenFactoryCardNo { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool SourceCeasedToExist { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ObjectBinding? AffectedUnit { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AffectedUnitCeasedToExist { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public BattlefieldUnitPlayOrigin? BattlefieldUnitPlay { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public BattlefieldUnitReturnOrigin? BattlefieldUnitReturn { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LastKnownMightFrame? AttackConditionFrame { get; init; }
}
internal sealed record CapturedDrawSource(string SourceId, string ControllerId, FieldTriggerContext Context);

public sealed partial class CoreRuleEngine
{
    internal const string FieldTriggerEffect = "FIELD_TARGETED_TRIGGER";
    private static readonly Lazy<IReadOnlyDictionary<string, IReadOnlyList<string>>> FieldTriggerFamilies = new(() =>
        OfficialCardSourceIdentityGroups.BuildByRepresentativeCardNo(["UNL-074/219", "SFD·128/221"]));
    private static bool HasFieldTrigger(string? cardNo, string kind) => FieldTriggerFamilies.Value[kind == "SECOND_DRAW" ? "UNL-074/219" : "SFD·128/221"]
        .Contains(OfficialCardSourceIdentityGroups.NormalizeCardNo(cardNo), StringComparer.Ordinal);
    internal static bool ValidFieldContext(FieldTriggerContext context, string effect, string? cardNo = null)
    {
        if (context.Kind == BattlefieldUnitReturnKind) return ValidBattlefieldUnitReturnShape(context, effect, cardNo);
        if (context.BattlefieldUnitReturn is not null) return false;
        if (IsBattlefieldUnitPlayKind(context.Kind)) return ValidBattlefieldUnitPlayShape(context, effect, cardNo);
        if (context.BattlefieldUnitPlay is not null) return false;
        if (context.Kind == BombDestructionKind) return ValidBombDestructionShape(context, effect, cardNo);
        if (context.Kind == EquipmentDeathReturnKind) return ValidEquipmentDeathShape(context, effect, cardNo);
        if (context.EquipmentDestruction is not null) return false;
        if (context.Kind == DisarmKind) return ValidDisarmShape(context, effect, cardNo);
        if (context.Disarm is not null) return false;
        if (context.Kind == AttackMightDamageKind) return context.PaidUnitTrigger is null && context.StunObserver is null && context.SelfAction is null && ValidAttackMightDamageShape(context, effect, cardNo);
        if (context.AttackMightDamage is not null) return false;
        if (IsPaidUnitTriggerKind(context.Kind)) return context.SelfAction is null && context.StunObserver is null && ValidPaidUnitStunShape(context, effect, cardNo);
        if (IsStunObserverKind(context.Kind)) return context.SelfAction is null && context.PaidUnitTrigger is null && ValidStunObserverShape(context, effect, cardNo);
        if (context.Kind == SelfActionPowerKind) return context.PaidUnitTrigger is null && context.StunObserver is null && ValidSelfActionShape(context, effect, cardNo);
        if (context.PaidUnitTrigger is not null || context.StunObserver is not null || context.SelfAction is not null) return false;
        if (context.Kind == EmpoweredBanishKind) return ValidEmpoweredBanishShape(context, effect, cardNo);
        if (context.Kind == EmpoweredAttackDestroyKind) return ValidEmpoweredAttackDestroyShape(context, effect, cardNo);
        if (context.Kind == AttackWeaponDamageKind) return ValidAttackWeaponDamageShape(context, effect, cardNo);
        if (context.Kind == AttackRallyKind) return ValidAttackRallyShape(context, effect, cardNo);
        if (context.EmpoweredTransition is not null) return false;
        if (context.Kind != AttackAreaDamageKind && context.AttackConditionFrame is not null) return false;
        return IsBattleLimitedContextShape(context, effect, cardNo) || effect == FieldTriggerEffect && context.SourceGeneration >= 0
            && (context.Kind is "COMBAT_MIGHT" or CombatMightDamageKind or CombatKeywordDoubleKind or "STANDBY_DEFEND" or "ATTACK_DECK_PLAY" or AttackGraveyardBanishKind or "RECYCLE_BOON" or AttackAreaDamageKind
                ? (!context.SourceCeasedToExist || context.SourceTokenFactoryCardNo is not null)
                    && (context.SourceTokenFactoryCardNo is null
                        || P6TokenFactoryCatalog.IsTokenFactory(context.SourceTokenFactoryCardNo))
                : context.SourceTokenFactoryCardNo is null && !context.SourceCeasedToExist)
            && (cardNo is null || cardNo == context.CardNo)
            && (context.Kind == "RECYCLE_BOON" ? HasRecycledCardBoon(context.CardNo) && context.RecycledBoon is { CardCount: > 0, CapturedTick: >= 0, FaceRevision: >= 0 }
                && context.BattlefieldId is null && context.SourceLocation is null && context.AffectedUnit is null
                && !context.AffectedUnitCeasedToExist
                : context.RecycledBoon is null && (context.Kind == "ENEMY_ATTACK_MIGHT" ? EnemyAttackMightSpec(context.CardNo) is not null
                && context.AffectedUnit is { Generation: >= 0 } && context.SourceLocation is null && context.Origin is null
                && !string.IsNullOrWhiteSpace(context.BattlefieldId)
                : context.AffectedUnit is null && !context.AffectedUnitCeasedToExist && (context.Kind == "ATTACK_DECK_PLAY" ? AttackDeckPlaySpec(context.CardNo) is not null && context.SourceLocation is not null && !string.IsNullOrWhiteSpace(context.BattlefieldId)
                : context.Kind == AttackGraveyardBanishKind ? AttackBanishAssaultAmount(context.CardNo) > 0 && context.SourceLocation is not null && !string.IsNullOrWhiteSpace(context.BattlefieldId)
                : context.Kind is "STANDBY_DEFEND" ? StandbyDefendDefinition(context.CardNo) is not null && context.SourceLocation is not null && !string.IsNullOrWhiteSpace(context.BattlefieldId)
                : context.Kind is "COMBAT_MIGHT" or CombatMightDamageKind or CombatKeywordDoubleKind ? CombatMightSpec(context.CardNo, context.Kind) is not null && context.SourceLocation is not null
                : context.Kind == AttackAreaDamageKind ? AttackAreaDamageSpec(context.CardNo) is not null && context.SourceLocation is not null && !string.IsNullOrWhiteSpace(context.BattlefieldId)
                : context.Kind is "SECOND_DRAW" or "DEFEND" && HasFieldTrigger(context.CardNo, context.Kind)
                    && context.SourceLocation is null
                    && (context.Kind == "SECOND_DRAW" ? context.BattlefieldId is null : !string.IsNullOrWhiteSpace(context.BattlefieldId)))));

    }

    // 479.3.c、718.5.g：贴附授予的每一份文字都属于穿戴者，保留原技能的触发编号。
    private static IEnumerable<FieldTriggerContext> FieldTriggerInstances(MatchState state, CardObjectState source, string kind)
    {
        if (HasFieldTrigger(source.CardNo, kind))
            yield return new(source.CardNo!, kind, source.ObjectGeneration);
        foreach (var copy in AttachedRuleTextRules.Copies(state, source))
            if (HasFieldTrigger(copy.CardNo, kind))
                yield return new(copy.CardNo, kind, source.ObjectGeneration) { Origin = copy.Origin };
    }

    private static string FieldInstanceId(string kind, long tick, object occurrence, FieldTriggerContext context)
        => StackObjectRules.TriggerId(kind, tick, context.Origin is null ? occurrence : new { occurrence, context.Origin });

    private static IEnumerable<TriggerQueueItemState> CaptureDefenseTriggers(MatchState state, IEnumerable<string> defenders,
        string battlefield, long tick, string reason, string timing, string? focus = null, string? controller = null)
    {
        foreach (var id in defenders)
        {
            if (!state.CardObjects.TryGetValue(id, out var card) || card.IsFaceDown) continue;
            foreach (var context in FieldTriggerInstances(state, card, "DEFEND"))
                yield return new(FieldInstanceId("defend", tick, id, context), controller ?? card.ControllerId!, id,
                    FieldTriggerEffect, reason, timing) {
                    FieldContext = context with { BattlefieldId = battlefield, ReturnFocusPlayerId = focus } };
        }
    }

    private static CapturedDrawSource[] CaptureDrawTriggerSources(MatchState state, string player) => state.CardObjects.Values
        .Where(c => c.ControllerId == player && !c.IsFaceDown && IsObjectOnField(state.PlayerZones, c.ObjectId))
        .OrderBy(c => c.ObjectId, StringComparer.Ordinal)
        .SelectMany(c => FieldTriggerInstances(state, c, "SECOND_DRAW")
            .Select(context => new CapturedDrawSource(c.ObjectId, player, context))).ToArray();

    private static ResolutionResult RecordDrawTriggers(MatchState before, ResolutionResult result)
    {
        if (!result.Accepted) return result;
        // Capture data must never survive into public events, even outside phases
        // where the per-turn draw ledger applies.
        var events = result.Events.Select(e => e.Payload.ContainsKey(DrawInstructionCaptureKey)
            ? e with { Payload = e.Payload.Where(p => p.Key != DrawInstructionCaptureKey).ToDictionary(p => p.Key, p => p.Value) } : e).ToList();
        if (result.State.Phase is not (MatchPhases.Main or MatchPhases.TurnStart or MatchPhases.TurnEnd))
            return result with { Events = events };
        var state = result.State;
        var counts = (state.DrawLedger.TurnNumber == state.TurnNumber ? state.DrawLedger.Counts : new Dictionary<string, int>())
            .ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        var queue = state.TriggerQueue.ToList();
        Dictionary<string, (int Index, int Step)>? drawPositions = null;
        var burnout = -1;
        for (var index = 0; index < result.Events.Count; index++)
        {
            var ev = result.Events[index];
            if (ev.Kind == "BURNOUT_APPLIED") burnout = index;
            if (ev.Kind != "CARD_DRAWN" || !ev.Payload.TryGetValue("playerId", out var p) || p is not string player
                || !ev.Payload.TryGetValue("count", out var n) || n is not int amount || amount <= 0) continue;
            // A later repeat may already have offered an observed card by the time we publish this draw.
            string? FollowingPlay() => state.StackItems.Any(IsDeckInstructionSlot)
                ? result.Events.Skip(index + 1).Select(e => DeckSlotAtInstruction(e, state.StackItems)).FirstOrDefault(id => id is not null)
                : null;
            var instruction = CapturedDraw(ev, player, amount);
            // CN 432.2.a–d：抽牌事件合计整次指令，第二张可能在燃尽回收之前或之后抽到。
            var prior = counts.GetValueOrDefault(player);
            counts[player] = checked(prior + amount);
            var split = instruction?.DrawnBeforeBurnout;
            var drawEnd = split.HasValue ? (burnout, 1) : (index, 0);
            if (instruction is { ThresholdSources.Count: > 0 } && state.Status == MatchStatuses.InProgress)
            {
                var drawId = $"{state.Tick}-{index}";
                events[index] = events[index] with { Payload = new Dictionary<string, object?>(events[index].Payload)
                    { ["drawInstructionId"] = drawId } };
                foreach (var captured in instruction.ThresholdSources)
                {
                    var context = captured with { CapturedTick = state.Tick, DrawId = drawId };
                    var threshold = new TriggerQueueItemState(DrawHandThresholdTriggerId(context), context.ControllerId,
                        context.Source.ObjectId, DrawHandThresholdEffect, "CARD_DRAWN")
                        { DrawHandThreshold = context, SourceCardNo = context.CardNo, EnqueuedAtTick = state.Tick, BeforeDeckSlotId = FollowingPlay() };
                    (drawPositions ??= new(StringComparer.Ordinal))[threshold.TriggerId] = drawEnd;
                    queue.Add(threshold); events.Add(BuildTriggerQueuedEvent(threshold));
                }
            }
            if (prior >= 2 || counts[player] < 2 || state.Status != MatchStatuses.InProgress) continue;
            var secondDraw = split is { } drawn && prior + drawn >= 2 ? (burnout, -1) : drawEnd;
            var sources = instruction?.Sources ?? CaptureDrawTriggerSources(before, player);
            foreach (var source in sources)
            {
                var trigger = new TriggerQueueItemState(FieldInstanceId("draw", state.Tick, new { state.TurnNumber, index, source.SourceId }, source.Context), source.ControllerId,
                    source.SourceId, FieldTriggerEffect, "SECOND_CARD_DRAWN",
                    before.SpellDuelState.IsActive ? TimingStates.SpellDuelOpen : before.BattleState.IsActive ? TimingStates.NeutralClosed : null)
                    { FieldContext = source.Context with { ReturnFocusPlayerId = state.FocusPlayerId }, BeforeDeckSlotId = FollowingPlay() };
                (drawPositions ??= new(StringComparer.Ordinal))[trigger.TriggerId] = secondDraw;
                queue.Add(trigger); events.Add(BuildTriggerQueuedEvent(trigger));
            }
        }
        OrderDeckInstructions(before, result.Events, queue, drawPositions);
        state = state with { DrawLedger = new(state.TurnNumber, counts), TriggerQueue = queue };
        return result with { State = state, Events = events, Snapshots = ResolutionResult.BuildSnapshots(state), Prompts = BuildCorePrompts(state) };
    }

    private static string[] FieldTriggerTargets(MatchState state, StackItemState item)
        => item.FieldContext?.Kind == BattlefieldFirstEntryMoveKind ? BattlefieldUnitPlayTargets(state, item)
        : item.FieldContext?.Kind is BattlefieldEntryBoonKind or BattlefieldUnitReturnKind ? []
        : item.FieldContext?.Kind == PaidUnitDestroyKind ? DiscardDestroyTargets(state, item)
        : item.FieldContext?.Kind == AttackGraveyardBanishKind ? AttackGraveyardBanishTargets(state, item.ControllerId)
        : state.CardObjects.Values
        .Where(c => c.Tags.Contains(CardObjectTags.UnitCard) && !c.IsFaceDown
            && IsObjectOnField(state.PlayerZones, c.ObjectId) && TargetProtectionRules.IsLegalActivatedSkillTarget(state, item.ControllerId, c.ObjectId)
            && (item.FieldContext!.Kind == PaidUnitStunKind ? IsPaidUnitStunTarget(state, item, c)
                : item.FieldContext.Kind == StunBoonKind ? EffectiveFieldControllerId(state.PlayerZones, c.ObjectId, c) == item.ControllerId
                : item.FieldContext.Kind == EmpoweredBanishKind ? IsEmpoweredBanishTarget(state, item, c)
                : item.FieldContext.Kind == EmpoweredAttackDestroyKind ? IsEmpoweredAttackDestroyTarget(state, item, c)
                : item.FieldContext.Kind == AttackRallyKind ? IsAttackRallyTarget(state, item, c)
                : item.FieldContext.Kind is AttackWeaponDamageKind or DisarmKind ? IsAttackWeaponDamageTarget(state, item, c)
                : item.FieldContext.Kind == BattleLimitedMarkers.SteadfastDefend ? true
                : item.FieldContext.Kind == CombatKeywordDoubleKind ? EffectiveFieldControllerId(state.PlayerZones, c.ObjectId, c) == item.ControllerId
                    && IsCombatMightTargetHere(state, item, c.ObjectId)
                : item.FieldContext.Kind is BattleLimitedMarkers.BulwarkDefend or BattleLimitedMarkers.MoveToBaseDefend
                    ? EffectiveFieldControllerId(state.PlayerZones, c.ObjectId, c) == item.ControllerId
                        && IsObjectLocatedAtBattlefield(state.PlayerZones, state.ObjectLocations, c.ObjectId, item.FieldContext.BattlefieldId!)
                : item.FieldContext.Kind is "COMBAT_MIGHT" or CombatMightDamageKind or "STANDBY_DEFEND" or AttackMightDamageKind ? c.ControllerId != item.ControllerId
                && IsCombatMightTargetHere(state, item, c.ObjectId)
                : item.FieldContext.Kind is "SECOND_DRAW" or "RECYCLE_BOON" ? c.ControllerId == item.ControllerId
                : item.FieldContext.Kind == BombDestructionKind
                    ? EffectiveFieldControllerId(state.PlayerZones, c.ObjectId, c) != item.ControllerId
                        && state.ObjectLocations.TryGetValue(c.ObjectId, out var bombLocation)
                        && bombLocation.Zone == "BATTLEFIELD"
                        && bombLocation.BattlefieldObjectId == item.FieldContext.BattlefieldId
                    : c.ControllerId != item.ControllerId && state.BattleState.AttackerObjectIds.Contains(c.ObjectId)
                    && state.ObjectLocations.TryGetValue(c.ObjectId, out var location) && location.BattlefieldObjectId == item.FieldContext.BattlefieldId))
        .Select(c => c.ObjectId).Order(StringComparer.Ordinal).ToArray();

    private static bool NeedsTriggerConfirmation(StackItemState i)
        => i.EffectKind == StandbyPlayedEnemyDamageEffect && i.StandbyObserver?.Unit is not null && i.TargetGenerations is null ||
            NeedsLastBreathHereTarget(i) && i.TargetGenerations is null || NeedsDeathObserverTarget(i) && i.TargetGenerations is null || HasTargetedMovementSkill(i) && i.TargetGenerations is null ||
            NeedsUnitEventMode(i) || NeedsUnitEventTarget(i) && i.TargetGenerations is null || NeedsUnitEventOpponent(i) || NeedsRecastTarget(i) ||
            NeedsUnitEventPlayer(i) ||
            i.DravenBattleDeathScore is { OpponentId: null } || i.DrawHandThreshold is { OpponentId: null } ||
            i.EffectKind == EndAbilityEffect && i.EndAbility is { Kind: TriggerKinds.TurnEndReadyRunes or "DELAYED_READY_RUNES" } && i.TargetGenerations is null || i.BombRebuild is not null && i.TargetGenerations is null || i.MightySkill is { Confirmed: false } || NeedsAttachmentModeConfirmation(i) || i.Tempered is { Equipment: null } || i.DamageDistribution is not null && i.TargetGenerations is null || i.LocationDamage is not null && i.TargetGenerations is null || i.ReflexiveDuel is not null && i.TargetGenerations is null || NeedsTriggerCostConfirmation(i) || NeedsHeldTargetConfirmation(i) || i.UnitConquest is not null && i.TargetGenerations is null || i.ConquestFlow is not null && i.TargetGenerations is null
            || NeedsEmpowerInteractionChoice(i)
            || i.ReadyObjectTrigger is not null && i.TargetGenerations is null || i.SourceReadied is { Mode: null }
            || i.PermanentPlayTargetsPending || i.UnitPlayMight is not null && i.TargetGenerations is null || i.ReflexiveCopy is { TargetConfirmed: false }
            || i.CreatedTokenReady is not null && !CreatedTokenReadyHasPayment(i) && i.TargetGenerations is null
            || i.HighCostPlayObserver is not null && !HighCostReadiesSource(i.CardNo) && i.TargetGenerations is null
            || i.SpellContext is { } spell && NeedsSpellTriggerChoice(spell) && i.TargetGenerations is null
            || i.FieldContext is not null and not { Kind: BattlefieldEntryBoonKind or BattlefieldUnitReturnKind or "ENEMY_ATTACK_MIGHT" or "ATTACK_DECK_PLAY" or AttackAreaDamageKind or StunReadyPowerKind or StunMoveSourceKind or SelfActionPowerKind or BattleLimitedMarkers.DoubleAttack or BattleLimitedMarkers.DoubleDefend or BattleLimitedMarkers.RevealSpellDefend or EquipmentDeathReturnKind } && i.TargetGenerations is null
            || i.InsightContext is { Kind: "DUEL", PaymentAccepted: false } || NeedsMovementDiscardRuneConfirmation(i)
            || NeedsBattlefieldConquestReadyEquipmentConfirmation(i)
            || NeedsMovementInstructionConfirmation(i);

    private static ResolutionResult PrepareTriggerConfirmation(ResolutionResult result)
    {
        if (!result.Accepted || result.State.Status != MatchStatuses.InProgress) return result;
        var state = result.State;
        if (state.PendingCardChoice is not null || state.PendingPayment is not null || state.PendingHandChoice is not null
            || state.PendingEffectPlay is not null || state.TriggerQueue.Any(IsImmediateTrigger)) return result;
        // Confirm pending items in insertion order, regardless of which rule family
        // supplies their choices or costs (CN 337.1.b).
        var item = state.StackItems.FirstOrDefault(NeedsTriggerConfirmation);
        var play = state.StackItems.TakeWhile(s => s.StackItemId != item?.StackItemId)
            .FirstOrDefault(s => s.DeckPlayConfirmationParent is not null || s.ObservedDeckPlay is not null);
        if (play?.ObservedDeckPlay is not null) return AdvanceObservedDeckPlays(result);
        if (play?.DeckPlayConfirmationParent is { DeckPlaySequence: { } sequence } parent)
        {
            var pending = DeckPlayPending(parent, sequence);
            state = state with {
                StackItems = state.StackItems.Select(s => s.StackItemId == play.StackItemId ? s with { DeckPlayConfirmationParent = null } : s).ToArray(),
                PendingEffectPlay = pending, ActivePlayerId = pending.PlayerId, PriorityPlayerId = null, PassedPriorityPlayerIds = []
            };
            return result with { State = state, Snapshots = ResolutionResult.BuildSnapshots(state), Prompts = BuildCorePrompts(state) };
        }
        if (item is null) return result;
        if (item.FieldContext?.Kind == BattlefieldFirstEntryMoveKind && item.TargetGenerations is null)
            return PrepareBattlefieldUnitPlayTarget(result, item);
        if (NeedsUnitEventOpponent(item)) return PrepareCapturedOpponentChoice(result, item,
            UnitEventOpponentWindow, "UNIT-OPPONENT:", "选择一名对手；确认后双方可以响应。");
        if (item.EffectKind == StandbyPlayedEnemyDamageEffect && item.StandbyObserver?.Unit is not null)
            return PrepareStandbyUnitDamage(result, item);
        if (NeedsLastBreathHereTarget(item)) return PrepareLastBreathHereTarget(result, item);
        if (NeedsDeathObserverTarget(item)) return PrepareDeathObserverTarget(result, item);
        if (NeedsMovementInstructionConfirmation(item)) return PrepareMovementInstruction(result, item);
        if (HasTargetedMovementSkill(item)) return PrepareTargetedMovement(result, item);
        if (item.DravenBattleDeathScore is not null) return PrepareDravenDeathOpponent(result, item);
        if (item.DrawHandThreshold is not null) return PrepareCapturedOpponentChoice(result, item,
            DrawHandThresholdOpponentWindow, "DRAW-HAND:", "选择一名对手；双方响应后弃置手牌、摧毁来源并令该对手得分。");
        if (item.HighCostPlayObserver is not null) return PrepareHighCostRuneChoice(result, item);
        if (NeedsBattlefieldConquestReadyEquipmentConfirmation(item)) return PrepareBattlefieldConquestReadyEquipmentConfirmation(result, item);
        if (NeedsMovementDiscardRuneConfirmation(item)) return PrepareMovementDiscardRunes(result, item);
        if (item.EndAbility is not null) return PrepareEndRuneTargets(result, item);
        if (item.BombRebuild is not null) return PrepareBombRebuildTarget(result, item);
        if (item.EmpowerInteraction is not null) return PrepareEmpowerInteraction(result, item);
        if (item.PermanentPlayTargetsPending) return PreparePermanentPlayTargets(result, item);
        if (NeedsUnitEventMode(item)) return PrepareUnitEventMode(result, item);
        if (NeedsUnitEventPlayer(item)) return PrepareCapturedPlayerChoice(result, item, UnitEventPlayerWindow,
            "UNIT-PLAYER:", "选择一名玩家，结算时由其弃置手牌。确认后双方可以响应。", SeatPlayerIds(state));
        if (NeedsUnitEventTarget(item) && item.TargetGenerations is null) return PrepareUnitEventTarget(result, item);
        if (item.ReadyObjectTrigger is not null) return PrepareReadyOtherObject(result, item);
        if (item.SourceReadied is not null) return PrepareReadiedMode(result, item);
        if (item.UnitPlayMight is not null) return PrepareUnitPlayMight(result, item);
        if (item.MightySkill is { Confirmed: false }) return PrepareMightySkill(result, item);
        if (NeedsAttachmentModeConfirmation(item)) return PrepareAttachmentMode(result, item);
        if (item.Tempered is not null) return PrepareTempered(result, item);
        if (item.DamageDistribution is not null) return PrepareDistributionTargets(result, item);
        if (item.LocationDamage is not null) return PrepareLocationDamage(result, item);
        if (item.ReflexiveDuel is not null) return PrepareReflexiveDuelTarget(result, item);
        if (item.ConquestFlow is not null) return PrepareConquestFlowTarget(result, item);
        if (item.UnitConquest is not null) return PrepareConquestTarget(result, item);
        if (HasLegendConquestTarget(item)) return PrepareLegendConquestTarget(result, item);
        if (NeedsHeldTargetConfirmation(item)) return PrepareHeldTargetConfirmation(result, item);
        if (NeedsRecastTarget(item)) return PrepareRecastTarget(result, item);
        if (NeedsTriggerCostConfirmation(item)) return PrepareTriggerCostConfirmation(result, item);
        if (item.ReflexiveCopy is { TargetConfirmed: false }) return PrepareReflexiveCopyConfirmation(result);
        if (item.CreatedTokenReady is not null) return PrepareCreatedTokenReady(result, item);
        if (item.SpellContext is not null) return PrepareSpellTriggerConfirmation(result);
        PendingCardChoiceState? choice = null; PendingPaymentState? payment = null;
        if (item.InsightContext is not null)
            payment = new("INSIGHT-PAY:" + item.StackItemId, "INSIGHT_EFFECT", item.ControllerId,
                manaCost: 1, legalPaymentChoiceIds: ["PAY", "DECLINE"], reason: "黛安娜：支付 1 法力确认技能，随后对手可以响应")
                { ResolvingStackItemId = item.StackItemId };
        else
        {
            var legal = FieldTriggerTargets(state, item);
            if (legal.Length == 0 || item.FieldContext!.Kind == "DEFEND"
                && (!state.CardObjects.TryGetValue(item.SourceObjectId, out var source) || source.ObjectGeneration != item.FieldContext.SourceGeneration
                    || source.ControllerId != item.ControllerId || !IsObjectOnField(state.PlayerZones, item.SourceObjectId)))
                return PrepareTriggerConfirmation(DiscardUnconfirmedTrigger(result, item));
            choice = new("TRIGGER-TARGET:" + item.StackItemId, "TRIGGER_CONFIRMATION", item.ControllerId,
                FieldTriggerMinimumTargets(item.FieldContext), 1, legal, legal,
                item.FieldContext.Kind == AttackMightDamageKind ? "可选择此处一名敌方单位，然后支付经验和法盾费用；双方响应后，按来源当前战力造成伤害。"
                    : item.FieldContext.Kind == PaidUnitDestroyKind ? "选择一个单位或装备，或不选以放弃；随后选择弃牌费用并确认法盾费用。"
                    : item.FieldContext.Kind == PaidUnitStunKind ? PaidUnitStunSpec(item.FieldContext.CardNo)!.Optional == true
                        ? "选择一名单位，或不选以放弃；然后确认支付基础费用和法盾费用。"
                        : "选择此处一名敌方单位；确认目标和法盾费用后，双方可以响应眩晕技能。"
                    : item.FieldContext.Kind == "DEFEND" ? "选择一名进攻单位并摧毁狂热粉丝，或不选以放弃；确认后开放响应"
                    : item.FieldContext.Kind == AttackGraveyardBanishKind ? "可选择自己废牌堆中的一名单位，或不选以放弃；双方响应后，实际放逐才使来源本回合获得强攻"
                    : item.FieldContext.Kind == "STANDBY_DEFEND" ? "选择此处一名敌方单位；确认目标和法盾费用后开放响应，结算时展示并按待命关键词造成伤害、回收"
                    : item.FieldContext.Kind is "COMBAT_MIGHT" or DisarmKind ? "选择此处一名敌方单位，本回合降低战力；确认目标和法盾费用后开放响应"
                    : item.FieldContext.Kind == CombatMightDamageKind ? CombatDamageChoiceReason(item.FieldContext.CardNo)
                    : item.FieldContext.Kind == CombatKeywordDoubleKind ? "选择此处你控制的一名单位，使其本回合坚守数值翻倍；确认后双方可以响应。"
                    : item.FieldContext.Kind == EmpoweredBanishKind ? "选择一名符合战力上限的敌方战场单位放逐；确认目标和法盾费用后双方可以响应"
                    : item.FieldContext.Kind == EmpoweredAttackDestroyKind ? "选择此处一名战力低于来源的敌方单位；确认目标和法盾费用后双方可以响应。"
                    : item.FieldContext.Kind == AttackRallyKind ? "选择你控制的一名单位移动到来源所在的战场，或不选以放弃；确认后双方可以响应。"
                    : item.FieldContext.Kind == AttackWeaponDamageKind ? "选择此处一名敌方单位；确认目标和法盾费用后双方可以响应。"
                    : item.FieldContext.Kind == BombDestructionKind ? "选择该处一名敌方单位受到2点伤害；确认后双方可以响应"
                    : item.FieldContext.Kind == StunBoonKind ? "选择一名友方单位获得增益；确认后双方可以响应"
                    : item.FieldContext.Kind == "RECYCLE_BOON" ? "选择一名友方单位获得增益；确认后双方可以响应"
                    : item.FieldContext.Kind == BattleLimitedMarkers.MoveToBaseDefend ? "选择此处一名友方单位移动到基地，或不选以放弃。"
                    : item.FieldContext.Kind == BattleLimitedMarkers.SteadfastDefend ? "选择一名单位，在本次战斗期间获得坚守2；确认目标和法盾费用后开放响应"
                    : item.FieldContext.Kind == BattleLimitedMarkers.BulwarkDefend ? "选择一名此处友方单位，在本次战斗期间获得壁垒；确认目标和法盾费用后开放响应"
                    : "选择一名友方单位获得本回合 +2 战力；确认后开放响应",
                item.SourceObjectId, item.EffectKind) { ResolvingStackItemId = item.StackItemId };
        }
        state = state with { PendingCardChoice = choice, PendingPayment = payment, ActivePlayerId = item.ControllerId, PriorityPlayerId = null };
        return result with { State = state, Snapshots = ResolutionResult.BuildSnapshots(state), Prompts = BuildCorePrompts(state) };
    }

    private static MatchState RestoreAfterTriggerConfirmation(MatchState state, StackItemState removed)
    {
        if (state.StackItems.Count > 0) return state with { ActivePlayerId = state.StackItems[^1].ControllerId,
            PriorityPlayerId = state.StackItems[^1].ControllerId, PassedPriorityPlayerIds = [] };
        if (removed.InsightContext is { Kind: "DUEL" } insight)
            return state with { TimingState = TimingStates.SpellDuelOpen, ActivePlayerId = insight.ReturnFocusPlayerId!,
                FocusPlayerId = insight.ReturnFocusPlayerId, PriorityPlayerId = null, PassedPriorityPlayerIds = [], PassedFocusPlayerIds = [] };
        if (removed.TimingContext == TimingStates.SpellDuelOpen)
        {
            var focus = removed.DamageDistribution?.ReturnFocusPlayerId ?? removed.FieldContext?.ReturnFocusPlayerId ?? state.FocusPlayerId ?? NextPlayerIdAfter(state, removed.ControllerId);
            return state with { TimingState = TimingStates.SpellDuelOpen, ActivePlayerId = focus,
                FocusPlayerId = focus, PriorityPlayerId = null, PassedPriorityPlayerIds = [], PassedFocusPlayerIds = [] };
        }
        if (state.BattleState.IsActive) return state with { TimingState = TimingStates.NeutralClosed,
            PriorityPlayerId = BattleResponsePriorityPlayerId(state, removed.ControllerId), PassedPriorityPlayerIds = [] };
        return state with { TimingState = TimingStates.NeutralOpen, ActivePlayerId = state.TurnPlayerId, PriorityPlayerId = null };
    }

    private static ResolutionResult DiscardUnconfirmedTrigger(ResolutionResult result, StackItemState item)
    {
        var state = RestoreAfterTriggerConfirmation(result.State with { StackItems = result.State.StackItems.Where(i => i.StackItemId != item.StackItemId).ToArray() }, item);
        var payload = new Dictionary<string, object?> { ["sourceObjectId"] = ResolutionResult.VisibleObjectIdForViewer(state, item.SourceObjectId, ProjectionViewers.Spectator) };
        if (IsBattlefieldUnitPlayKind(item.FieldContext?.Kind))
            payload["discardedBattlefieldUnitPlayHash"] = MatchStateHasher.HashValue(item.StackItemId);
        if (RequiresArmamentDamageHistory(item.DamageDistribution))
            payload[DiscardedArmamentDamageHashKey] = MatchStateHasher.HashValue(item.StackItemId);
        if (RequiresObservedUnitEventHistory(item.UnitEvent))
            payload["discardedObservedUnitEventHash"] = MatchStateHasher.HashValue(item.StackItemId);
        var discarded = result with { State = state, Events = result.Events.Append(new GameEvent("TRIGGER_NOT_CONFIRMED", "未确认触发技能", payload)).ToArray(),
            Snapshots = ResolutionResult.BuildSnapshots(state), Prompts = BuildCorePrompts(state) };
        return ResumeDuelChainFocus(discarded);
    }

    private static int FieldTriggerMinimumTargets(FieldTriggerContext context)
        => context.Kind is BattlefieldFirstEntryMoveKind or BattleLimitedMarkers.MoveToBaseDefend or "DEFEND" or AttackMightDamageKind or AttackGraveyardBanishKind or PaidUnitDestroyKind or AttackRallyKind
            || context.Kind == PaidUnitStunKind && PaidUnitStunSpec(context.CardNo)!.Optional == true ? 0 : 1;

    internal static bool ValidTriggerChoice(MatchState state, PendingCardChoiceState choice)
        => state.StackItems.FirstOrDefault(i => i.StackItemId == choice.ResolvingStackItemId) is { FieldContext: { } context } item
            && (context.Kind is BombDestructionKind or EmpoweredBanishKind or AttackMightDamageKind or CombatMightDamageKind or CombatKeywordDoubleKind or EmpoweredAttackDestroyKind or AttackWeaponDamageKind or AttackRallyKind or DisarmKind or PaidUnitStunKind or PaidUnitDestroyKind || IsStunObserverKind(context.Kind) || IsBattlefieldUnitPlayKind(context.Kind)
                ? ValidFieldContextState(state, context, item.SourceObjectId, item.ControllerId, item.EffectKind, item.CardNo)
                : ValidFieldContext(context, item.EffectKind, item.CardNo)) && item.TargetGenerations is null
            && (!IsPaidUnitTriggerKind(context.Kind) || context.PaidUnitTrigger is { CostPaid: false, DiscardCost: null })
            && context.Kind is not ("ENEMY_ATTACK_MIGHT" or BattlefieldEntryBoonKind)
            && item.ControllerId == choice.PlayerId && item.SourceObjectId == choice.SourceObjectId
            && choice.ChoiceId == "TRIGGER-TARGET:" + item.StackItemId && choice.EffectKind == item.EffectKind
            && choice.RequiredCount == FieldTriggerMinimumTargets(context) && choice.MaxCount == 1
            && choice.LegalObjectIds.SequenceEqual(FieldTriggerTargets(state, item))
            || ValidStandbyUnitDamageChoice(state, choice) || ValidRecastTargetChoice(state, choice) || ValidBombRebuildChoice(state, choice) || ValidLastBreathHereChoice(state, choice) || ValidDeathObserverChoice(state, choice) || ValidUnitEventChoice(state, choice) || ValidEmpowerInteractionChoice(state, choice) || ValidReadyObjectChoice(state, choice) || ValidTargetedMovementChoice(state, choice) || ValidHighCostRuneChoice(state, choice) || ValidUnitPlayMightChoice(state, choice) || ValidCreatedTokenReadyChoice(state, choice) || ValidPermanentPlayTargetChoice(state, choice) || ValidDistributionTargetChoice(state, choice) || ValidLocationDamageChoice(state, choice) || ValidReflexiveDuelChoice(state, choice) || ValidReflexiveCopyChoice(state, choice) || ValidHeldTargetChoice(state, choice) || ValidLegendConquestChoice(state, choice) || ValidConquestTargetChoice(state, choice) || ValidConquestFlowChoice(state, choice) || ValidBattlefieldConquestReadyEquipmentTargetChoice(state, choice);

    private static ResolutionResult ResolveTriggerTargetConfirmation(MatchState state, PendingCardChoiceState choice, IReadOnlyList<string> selected, bool advanceTick = true)
    {
        if (!ValidTriggerChoice(state, choice)) return RejectWithCorePrompts(state, "触发技能确认上下文已失效。", ErrorCodes.InvalidTarget);
        var item = state.StackItems.Single(i => i.StackItemId == choice.ResolvingStackItemId);
        if (item.LocationDamage is not null && selected.Select(id => LocationDamageKey(state.ObjectLocations[id])).Distinct(StringComparer.Ordinal).Count() != selected.Count)
            return RejectWithCorePrompts(state, "每个位置至多选择一名敌方单位。", ErrorCodes.InvalidTarget);
        if (item.PermanentPlayTargetsPending && !ValidPermanentPlayTargetSelection(state, item, selected))
            return RejectWithCorePrompts(state, "所选目标组合不满足技能条件。", ErrorCodes.InvalidTarget);
        var next = state with { Tick = state.Tick + (advanceTick ? 1 : 0), PendingCardChoice = null };
        if (selected.Count == 0 && item.CreatedTokenReady is null && item.HighCostPlayObserver is null
            && !PermanentPlayCanConfirmWithoutTargets(item)
            && !(item.UnitEvent is { } unitEvent && UnitEventSpecForContext(unitEvent)!.Effect == PlayedUnitReadyRunes)) return DiscardUnconfirmedTrigger(new(true, null, next, [], ResolutionResult.BuildSnapshots(next), BuildCorePrompts(next)), item);
        var tax = ResolveSpellshieldTargetTaxPower(state, item.ControllerId, selected, out _);
        var bound = item with { TargetObjectIds = selected.ToArray(), TargetGenerations = selected.ToDictionary(id => id, id => state.CardObjects[id].ObjectGeneration) };
        if (item.BattlefieldConquestReadyEquipment is { } equipmentContext)
        {
            var target = state.CardObjects[selected.Single()];
            bound = bound with { BattlefieldConquestReadyEquipment = equipmentContext with {
                TargetTokenFactoryCardNo = TokenObjectRules.IsToken(target) ? target.TokenFactoryCardNo ?? target.CardNo : null } };
        }
        if (item.UnitPlayMight is { } unitPlay)
        {
            var target = state.CardObjects[selected.Single()];
            bound = bound with { UnitPlayMight = unitPlay with {
                TargetTokenFactoryCardNo = TokenObjectRules.IsToken(target) ? target.TokenFactoryCardNo ?? target.CardNo : null } };
        }
        if (HasTargetedMovementSkill(item))
        {
            var target = state.CardObjects[selected.Single()];
            bound = bound with { MovementObserver = item.MovementObserver! with {
                TargetTokenFactoryCardNo = TokenObjectRules.IsToken(target) ? target.TokenFactoryCardNo ?? target.CardNo : null } };
        }
        if (item.LocationDamage is { } locationDamage)
            bound = bound with { LocationDamage = locationDamage with { TargetLocations = selected.ToDictionary(id => id, id => state.ObjectLocations[id]) } };
        if (item.FieldContext?.Kind == PaidUnitDestroyKind) return PrepareTriggerHandDiscard(next, bound);
        if (StagesTargetsForCost(bound))
        {
            var staged = next with { StackItems = next.StackItems.Select(i => i.StackItemId == item.StackItemId ? bound : i).ToArray() };
            return PrepareTriggerCostConfirmation(new(true, null, staged, [], ResolutionResult.BuildSnapshots(staged), BuildCorePrompts(staged)), bound);
        }
        var mana = item.FieldContext?.Kind == PaidUnitStunKind ? PaidUnitStunSpec(item.FieldContext.CardNo)!.ManaCost!.Value : 0;
        var experience = item.FieldContext?.Kind == AttackMightDamageKind
            ? AttackMightDamageSpec(item.FieldContext.CardNo)!.ExperienceCost!.Value : 0;
        if (tax > 0 || mana > 0 || experience > 0 || item.HighCostPlayObserver is not null)
        {
            // CN 355.10.c.1 / 405.2: choose targets before paying all costs;
            // a player may decline a triggered skill that has any cost.
            var payment = new PendingPaymentState("TRIGGER-WARD:" + item.StackItemId, TriggerTargetCostWindow, item.ControllerId,
                manaCost: mana, powerCost: tax, legalPaymentChoiceIds: ["PAY", "DECLINE"], reason: item.HighCostPlayObserver is not null
                    ? HighCostPlaysSourceFromGraveyard(item.HighCostPlayObserver.CardNo)
                        ? GraveyardPlayConfirmation(item.HighCostPlayObserver.CardNo)
                        : HighCostSetsSourceBasePower(item.HighCostPlayObserver.CardNo)
                            ? "确认让来源本回合基础战力变为所打出卡牌的法力费用，或放弃。"
                            : $"横置来源并支付 {tax} 任意符能，或放弃此触发技能。"
                    : experience > 0 ? $"已锁定 {DeckChoiceLabel(state, selected[0])}：支付 {experience} 经验和 {tax} 任意符能，或放弃此触发技能。"
                    : $"已锁定 {DeckChoiceLabel(state, selected[0])}：支付 {mana} 法力和 {tax} 任意符能，或放弃此触发技能。")
                { ResolvingStackItemId = item.StackItemId, ExperienceCost = experience };
            next = next with { PendingPayment = payment, StackItems = next.StackItems.Select(i => i.StackItemId == item.StackItemId ? bound : i).ToArray() };
            var opened = new GameEvent("PAYMENT_WINDOW_OPENED", "已锁定触发目标，等待支付费用或放弃技能", new Dictionary<string, object?> {
                ["playerId"] = item.ControllerId, ["sourceObjectId"] = item.StandbyObserver?.Unit is not null || item.UnitEvent is not null || item.ReadyObjectTrigger is not null || NeedsLastBreathHereTarget(item) || HasTargetedMovementSkill(item) || item.HighCostPlayObserver is not null || item.FieldContext?.Kind is PaidUnitStunKind or PaidUnitDestroyKind or EmpoweredAttackDestroyKind or AttackWeaponDamageKind or AttackRallyKind or DisarmKind
                    ? ResolutionResult.VisibleObjectIdForViewer(state, item.SourceObjectId, ProjectionViewers.Spectator) : item.SourceObjectId,
                ["stackItemId"] = item.StackItemId, ["paymentId"] = payment.PaymentId,
                ["paymentWindow"] = payment.PaymentWindow, ["manaCost"] = mana, ["powerCost"] = tax,
                ["targetObjectIds"] = selected.ToArray() });
            if (experience > 0) opened = opened with { Payload = new Dictionary<string, object?>(opened.Payload) {
                ["experienceCost"] = experience } };
            if (item.StandbyObserver?.Unit is not null || item.UnitEvent is not null || IsAgilePermanentPlaySkill(item)
            || item.FieldContext?.Kind == BattlefieldFirstEntryMoveKind)
                opened = opened with { Payload = new Dictionary<string, object?>(opened.Payload) {
                    ["targetGenerations"] = bound.TargetGenerations } };
            return new(true, null, next, [opened], ResolutionResult.BuildSnapshots(next), BuildCorePrompts(next));
        }
        var completed = CompleteTriggerTargetConfirmation(next, bound, []);
        return completed.Accepted ? completed : RejectWithCorePrompts(state, completed.ErrorMessage!, ErrorCodes.InvalidTarget);
    }

    private static ResolutionResult CompleteTriggerTargetConfirmation(MatchState next, StackItemState item, List<GameEvent> events)
    {
        if (item.EmpowerInteraction is { EmpowerRemovalPending: true, RemovedEmpower: { } donor } transfer)
        {
            if (!EmpowerRemovalChoices(next, item).Contains(donor.ObjectId)
                || next.CardObjects[donor.ObjectId].ObjectGeneration != donor.Generation)
                return RejectWithCorePrompts(next, "所选物体已无法支付解除强化费用。", ErrorCodes.InvalidTarget);
            var changed = ApplyEmpowerStatusAction(next, donor, false, item.ControllerId);
            next = next with { CardObjects = changed.CardObjects };
            events.AddRange(changed.Events);
            item = item with { EmpowerInteraction = transfer with { EmpowerRemovalPending = false } };
        }
        if (item.FieldContext?.Kind == PaidUnitDestroyKind
            && !TryPayTriggerHandDiscard(next, item, events, out next, out item))
            return RejectWithCorePrompts(next, "无法支付触发技能的弃牌费用。", ErrorCodes.InvalidTarget);
        if (item.FieldContext is { Kind: PaidUnitStunKind, PaidUnitTrigger: { } stun } stunContext)
            item = item with { FieldContext = stunContext with { PaidUnitTrigger = stun with { CostPaid = true } } };
        if (item.FieldContext is { Kind: AttackMightDamageKind, AttackMightDamage: { } attack } context)
            item = item with { FieldContext = context with { AttackMightDamage = attack with { CostPaid = true } } };
        if (!ConfirmUnitEventMovementDestination(next, ref item, events))
            return RejectWithCorePrompts(next, "已无合法的单位移动目的地。", ErrorCodes.InvalidTarget);
        var state = next;
        var selected = item.TargetObjectIds;
        if (item.HighCostPlayObserver is { } highCost)
        {
            if (!CanPayHighCostExhaustion(state, item))
                return RejectWithCorePrompts(state, HighCostPlaysSourceFromGraveyard(highCost.CardNo)
                    ? "此牌已不在废牌堆中。" : "来源已无法支付横置费用。", ErrorCodes.InvalidTarget);
            var source = state.CardObjects[item.SourceObjectId];
            if (!HighCostSetsSourceBasePower(highCost.CardNo) && !HighCostPlaysSourceFromGraveyard(highCost.CardNo))
                next = next with { CardObjects = new Dictionary<string, CardObjectState>(next.CardObjects) {
                    [source.ObjectId] = ExhaustForInstruction(next.PlayerZones, next.CardObjects, source) } };
            if (!highCost.PlayConfirmed) item = item with { HighCostPlayObserver = highCost with { Paid = true } };
            if (!HighCostSetsSourceBasePower(highCost.CardNo) && !HighCostPlaysSourceFromGraveyard(highCost.CardNo))
                events.Add(new("SOURCE_EXHAUSTED", "支付触发技能横置费用", new Dictionary<string, object?> {
                    ["playerId"] = item.ControllerId,
                    ["sourceObjectId"] = ResolutionResult.VisibleObjectIdForViewer(state, source.ObjectId, ProjectionViewers.Spectator) }));
        }
        if (HasLegendConquestTarget(item))
        {
            if (!CanPayLegendConquestExhaustion(state, item))
                return RejectWithCorePrompts(state, "传奇已无法支付横置费用。", ErrorCodes.InvalidTarget);
            var source = state.CardObjects[item.SourceObjectId];
            next = next with { CardObjects = new Dictionary<string, CardObjectState>(next.CardObjects) {
                [source.ObjectId] = ExhaustForInstruction(next.PlayerZones, next.CardObjects, source) } };
            item = item with { TriggerCost = new(new(source.ObjectId, source.ObjectGeneration)) };
            events.Add(new("LEGEND_EXHAUSTED", "支付征服技能横置费用", new Dictionary<string, object?> {
                ["playerId"] = item.ControllerId, ["sourceObjectId"] = source.ObjectId }));
        }
        if (item.FieldContext?.Kind == "DEFEND")
        {
            var zones = NormalizeZonesForSeats(state); var cards = state.CardObjects.ToDictionary(e => e.Key, e => e.Value);
            if (!cards.TryGetValue(item.SourceObjectId, out var source) || source.ObjectGeneration != item.FieldContext.SourceGeneration
                || source.ControllerId != item.ControllerId || !IsObjectOnField(zones, item.SourceObjectId))
                return RejectWithCorePrompts(state, "狂热粉丝已无法支付摧毁费用。", ErrorCodes.InvalidTarget);
            var removal = ResolveFieldDestructions(state, zones, cards, item, state.DestroyedUnitOwnerIdsThisTurn.ToHashSet(),
                next.RunePools, objectLocations: state.ObjectLocations, explicitDestroyObjectIds: new HashSet<string> { item.SourceObjectId });
            if (removal.Events.Count == 0) return RejectWithCorePrompts(state, "无法支付摧毁费用。", ErrorCodes.InvalidTarget);
            next = next with { PlayerZones = zones, CardObjects = cards, ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, zones),
                RunePools = removal.RunePools, TriggerQueue = state.TriggerQueue.Concat(removal.TriggerQueue).ToArray(),
                DestroyedUnitOwnerIdsThisTurn = MergeDestroyedUnitOwnerIds(state.DestroyedUnitOwnerIdsThisTurn, removal.DestroyedUnitOwnerIds) };
            events.AddRange(removal.Events);
        }
        var confirmed = item with { PermanentPlayTargetsPending = false, TargetObjectIds = selected.ToArray(), TargetGenerations = selected.ToDictionary(id => id, id => state.CardObjects[id].ObjectGeneration) };
        // The target list can be staged before Ward or another trigger cost is paid.
        // Count it only when the unit skill's declaration is confirmed.
        if (selected.Count > 0 && state.CardObjects.TryGetValue(item.SourceObjectId, out var skillSource)
            && skillSource.Tags.Contains(CardObjectTags.UnitCard, StringComparer.Ordinal))
            next = next with { UntilEndOfTurnEffects = AddEzrealEnemyTargetChoices(
                state, next.UntilEndOfTurnEffects, item.ControllerId, selected) };
        if (item.ReflexiveCopy is { } copy)
            confirmed = confirmed with { ReflexiveCopy = copy with {
                CopySource = new(selected[0], state.CardObjects[selected[0]].ObjectGeneration), TargetConfirmed = true } };
        next = RestoreAfterTriggerConfirmation(next with { StackItems = next.StackItems.Select(i => i.StackItemId == item.StackItemId ? confirmed : i).ToArray() }, item);
        var confirmationPayload = new Dictionary<string, object?> {
            ["sourceObjectId"] = item.StandbyObserver?.Unit is not null || item.UnitEvent is not null || item.RecastContext is not null || item.ReadyObjectTrigger is not null || NeedsLastBreathHereTarget(item) || HasTargetedMovementSkill(item) || item.HighCostPlayObserver is not null || item.FieldContext is { } field && (field.Kind is PaidUnitStunKind or PaidUnitDestroyKind or EmpoweredAttackDestroyKind or AttackWeaponDamageKind or AttackRallyKind or DisarmKind || IsStunObserverKind(field.Kind))
                ? ResolutionResult.VisibleObjectIdForViewer(state, item.SourceObjectId, ProjectionViewers.Spectator) : item.SourceObjectId, ["targetObjectIds"] = selected.ToArray() };
        if (item.StandbyObserver?.Unit is not null || item.UnitEvent is not null || IsAgilePermanentPlaySkill(item)
            || item.FieldContext?.Kind == BattlefieldFirstEntryMoveKind)
        {
            confirmationPayload["stackItemId"] = item.StackItemId;
            confirmationPayload["targetGenerations"] = confirmed.TargetGenerations;
        }
        if (item.FieldContext?.Kind == BattlefieldFirstEntryMoveKind)
            confirmationPayload[BattlefieldUnitPlayTargetsHashKey] = BattlefieldUnitPlayTargetHash(confirmed);
        if (item.BattlefieldConquestReadyEquipment is { } equipment)
        {
            confirmationPayload["stackItemId"] = item.StackItemId;
            confirmationPayload["targetGeneration"] = item.TargetGenerations![selected.Single()];
            if (equipment.TargetTokenFactoryCardNo is not null)
                confirmationPayload["targetTokenFactoryCardNo"] = equipment.TargetTokenFactoryCardNo;
        }
        if (RequiresUnitEventTargetHistory(confirmed))
        {
            confirmationPayload["stackItemId"] = confirmed.StackItemId;
            confirmationPayload["unitEventTargetsHash"] = UnitEventPlayTargetsHash(confirmed);
        }
        // Rumble has only named the card so far; recycling a unit for it confirms the skill.
        events.Add(HasRecycleOtherUnitCost(item)
            ? new("CARD_CHOICE_RESOLVED", "已选定要从废牌堆打出的单位，等待选择回收哪名友方单位", new Dictionary<string, object?>(confirmationPayload) {
                ["playerId"] = item.ControllerId, ["chosenCount"] = selected.Count })
            : new("TRIGGER_CONFIRMED", "已确认触发技能目标与费用，等待响应", confirmationPayload));
        return new(true, null, next, events, ResolutionResult.BuildSnapshots(next), BuildCorePrompts(next));
    }

    private static StackResolutionResult ResolveFieldTrigger(MatchState state, StackItemState item)
    {
        if (item.FieldContext?.Kind == BattlefieldUnitReturnKind) return ResolveBattlefieldUnitReturn(state, item);
        if (IsBattlefieldUnitPlayKind(item.FieldContext?.Kind)) return ResolveBattlefieldUnitPlay(state, item);
        if (item.FieldContext?.Kind == BombDestructionKind) return ResolveBombDestruction(state, item);
        if (item.FieldContext?.Kind == EquipmentDeathReturnKind) return ResolveEquipmentDeathReturn(state, item);
        if (item.FieldContext?.Kind == SelfActionPowerKind) return ResolveSelfActionObserver(state, item);
        if (item.FieldContext is { Kind: AttackMightDamageKind }) return ResolveAttackMightDamage(state, item);
        if (item.FieldContext is { Kind: CombatKeywordDoubleKind }) return ResolveCombatKeywordDouble(state, item);
        if (item.FieldContext is { Kind: CombatMightDamageKind } context)
        {
            if (!ValidFieldContextState(state, context, item.SourceObjectId, item.ControllerId, item.EffectKind, item.CardNo))
                throw new InvalidOperationException("Invalid combat Might damage context.");
            return ResolveSourceMightDamage(state, item);
        }
        if (item.FieldContext?.Kind is BattleLimitedMarkers.MoveToBaseDefend or BattleLimitedMarkers.RevealSpellDefend)
            return ResolveBattlefieldDefenseSkill(state, item);
        if (item.FieldContext is { } battleLimited && BattleLimitedMarkers.Kind(battleLimited.Kind))
            return ResolveBattleLimitedRoleSkill(state, item);
        if (item.FieldContext is { } observer && IsStunObserverKind(observer.Kind)) return ResolveStunObserver(state, item);
        if (item.FieldContext is { Kind: EmpoweredBanishKind }) return ResolveEmpoweredBanish(state, item);
        if (item.FieldContext is { Kind: EmpoweredAttackDestroyKind }) return ResolveEmpoweredAttackDestroy(state, item);
        if (item.FieldContext is { Kind: AttackWeaponDamageKind }) return ResolveAttackWeaponDamage(state, item);
        if (item.FieldContext is { Kind: DisarmKind }) return ResolveDisarm(state, item);
        if (item.FieldContext is { Kind: AttackRallyKind }) return ResolveAttackRally(state, item);
        if (item.FieldContext is { Kind: PaidUnitDestroyKind }) return ResolveDiscardDestroy(state, item);
        if (item.FieldContext is { Kind: PaidUnitStunKind }) return ResolvePaidUnitStun(state, item);
        if (item.FieldContext is { Kind: "ENEMY_ATTACK_MIGHT" }) return ResolveEnemyAttackMight(state, item);
        if (item.FieldContext is { Kind: "ATTACK_DECK_PLAY" }) return ResolveAttackDeckPlay(state, item);
        if (item.FieldContext is { Kind: AttackGraveyardBanishKind }) return ResolveAttackGraveyardBanish(state, item);
        if (item.FieldContext is { Kind: AttackAreaDamageKind }) return ResolveAttackAreaDamage(state, item);
        if (item.FieldContext is { Kind: "STANDBY_DEFEND" }) return ResolveStandbyDefendTrigger(state, item);
        var zones = NormalizeZonesForSeats(state); var cards = state.CardObjects.ToDictionary(e => e.Key, e => e.Value);
        var events = new List<GameEvent>(); var triggers = new List<TriggerQueueItemState>();
        var target = item.TargetObjectIds.SingleOrDefault();
        if (target is not null && item.TargetGenerations?.GetValueOrDefault(target, -1) == cards.GetValueOrDefault(target)?.ObjectGeneration
            && FieldTriggerTargets(state, item).Contains(target))
        {
            var card = cards[target];
            if (item.FieldContext!.Kind == "COMBAT_MIGHT")
            {
                var spec = CombatMightSpec(item.FieldContext.CardNo)!;
                var behavior = new CardBehaviorDefinition(item.CardNo, "战斗身份触发", 0, item.EffectKind, 0, 1,
                    TargetScope: CardTargetScopes.EnemyUnit, PowerModifierAmount: spec.PowerDelta!.Value,
                    MinimumPowerAfterModifier: spec.MinimumPowerAfterModifier!.Value);
                cards[target] = ApplyPowerModifier(state, card, behavior, item, target, spec.PowerDelta.Value, out var modified);
                events.Add(modified);
            }
            else if (item.FieldContext.Kind == "RECYCLE_BOON")
            {
                using var instruction = new MightInstructionScope(state, zones, cards, events);
                GrantLegendBoon(cards, target, item.ControllerId, item.SourceObjectId, item.EffectKind, events, zones);
            }
            else if (item.FieldContext.Kind == "SECOND_DRAW")
            {
                cards[target] = ApplyDirectUntilEndPowerModifier(card, target, item.SourceObjectId, item.CardNo,
                    item.EffectKind, "SECOND_CARD_DRAWN", 2, card.Power + 2);
                events.Add(new("UNIT_POWER_CHANGED", "冰封宝石：本回合战力 +2", new Dictionary<string, object?> {
                    ["sourceObjectId"] = item.SourceObjectId, ["targetObjectId"] = target, ["powerDelta"] = 2 }));
            }
            else
            {
                var controller = card.ControllerId!; var equipment = AttachedEquipmentObjectIds(cards, target).ToArray();
                if (TryMoveTargetToOwnerBase(state, zones, cards, item.ControllerId, target, out _))
                {
                    cards[target] = card with { IsAttacking = false, IsDefending = false };
                    events.Add(new("UNIT_MOVED_TO_BASE", "狂热粉丝将进攻单位移动到其基地", new Dictionary<string, object?> {
                        ["playerId"] = controller, ["sourceObjectId"] = target, ["targetObjectId"] = target,
                        ["effectSourceObjectId"] = item.SourceObjectId, ["originZone"] = "BATTLEFIELD", ["destinationZone"] = "BASE",
                        ["origin"] = "BATTLEFIELD:" + item.FieldContext.BattlefieldId, ["destination"] = "BASE" }));
                    events.AddRange(MoveAttachedEquipmentWithHost(zones, equipment, controller, target, "BASE"));
                    events.Add(CaptureMovementObservers(state, cards, target, item.ControllerId, "BASE"));
                }
            }
        }
        events.Add(new("TRIGGER_RESOLVED", "触发技能结算完成", new Dictionary<string, object?> { ["sourceObjectId"] = item.SourceObjectId }));
        return NoopStackResolutionResult(state) with { PlayerZones = zones, CardObjects = cards, Events = events, TriggerQueue = triggers,
            ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, zones) };
    }
}
