using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed record LegendEquipmentUnitState(ObjectBinding SourceLegend, string SourceCardNo,
    long SourceFaceRevision, long CapturedTick, long TargetGeneration, long AppliedTick)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<LegendEquipmentUnitState>? EarlierEffects { get; init; }
}

public sealed record CardObjectState
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SpellNameDeclaration? DeclaredSpellName { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<LinkedAttributeDeclaration>? LinkedAttributes { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StandbyPlacement? StandbyPlacement { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StandbyPlacement? LastStandbyPlay { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int EmpowermentCount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int BoonCount { get; init; }
    [JsonIgnore]
    public bool IsEmpowered
    {
        get => EmpowermentCount > 0;
        init => EmpowermentCount = value ? Math.Max(1, EmpowermentCount) : 0;
    }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<BanishReplacementOrigin>? BanishReplacementOrigins { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AttachmentUnitCopyLedger? AttachmentUnitCopies { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LegendEquipmentUnitState? LegendEquipmentUnit { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EquipmentControlLease? EquipmentControl { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UnitControlLease? UnitControl { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CopyFaceTransition>? CopyFaceTransitions { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AttachedRuleTextState? AttachedRuleText { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long AttachmentRevision { get; init; }
    // The live battlefield object retains its identity; this links the replaced
    // physical card kept in exile under a separate inventory id (CN 438).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObjectBinding? ReplacedBattlefieldCard { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReplacedAtBattlefieldId { get; init; }

    // Intrinsic token identity survives copying and changes to tags/card face (CN 185.1).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TokenFactoryCardNo { get; init; }

    [JsonConstructor]
    public CardObjectState(
        string? objectId = null,
        int damage = 0,
        IReadOnlyList<string>? untilEndOfTurnEffects = null,
        bool isFaceDown = false,
        bool isAttacking = false,
        bool isDefending = false,
        int power = 0,
        int untilEndOfTurnPowerModifier = 0,
        bool isExhausted = false,
        IReadOnlyList<string>? tags = null,
        int manaCost = 0,
        string? attachedToObjectId = null,
        string? cardNo = null,
        string? ownerId = null,
        string? controllerId = null,
        IReadOnlyList<PowerModifierLedgerEntry>? untilEndOfTurnPowerModifiers = null,
        long objectGeneration = 0)
    {
        ObjectId = string.IsNullOrWhiteSpace(objectId) ? string.Empty : objectId.Trim();
        Damage = Math.Max(0, damage);
        UntilEndOfTurnEffects = NormalizeEffects(untilEndOfTurnEffects);
        IsFaceDown = isFaceDown;
        IsAttacking = isAttacking;
        IsDefending = isDefending;
        Power = power;
        UntilEndOfTurnPowerModifier = untilEndOfTurnPowerModifier;
        IsExhausted = isExhausted;
        Tags = NormalizeTags(tags);
        ManaCost = Math.Max(0, manaCost);
        AttachedToObjectId = NormalizeOptionalText(attachedToObjectId);
        CardNo = NormalizeOptionalText(cardNo);
        OwnerId = NormalizeOptionalText(ownerId);
        ControllerId = NormalizeOptionalText(controllerId);
        UntilEndOfTurnPowerModifiers = NormalizePowerModifierLedger(untilEndOfTurnPowerModifiers);
        ObjectGeneration = Math.Max(0, objectGeneration);
    }

    public string ObjectId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long ObjectGeneration { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int MovementCountThisTurn { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? DamageMarkedByPlayerIds { get; init; }
    // Granted rule text stays active on attached permanents (CN 135.4 / 718.2).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? GrantedTags { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? RuleDerivedTags { get; init; }

    public int Damage { get; init; }

    // Rules add to these two lists in any order. They always stand in the order a save is read back in, because after a restart
    // the replayed state is compared with the save by its hash, which sees the order too.
    public IReadOnlyList<string> UntilEndOfTurnEffects { get; init => field = TextLists.Sorted(value); }

    public bool IsFaceDown { get; init; }

    public bool IsAttacking { get; init; }

    public bool IsDefending { get; init; }

    public int Power { get; init; }

    public int UntilEndOfTurnPowerModifier { get; init; }

    public bool IsExhausted { get; init; }

    public IReadOnlyList<string> Tags { get; init => field = TextLists.Sorted(value); }

    public int ManaCost { get; init; }

    public string? AttachedToObjectId { get; init; }

    public string? CardNo { get; init; }

    public string? OwnerId { get; init; }

    public string? ControllerId { get; init; }

    public IReadOnlyList<PowerModifierLedgerEntry> UntilEndOfTurnPowerModifiers { get; init; }

    private static IReadOnlyList<string> NormalizeEffects(IReadOnlyList<string>? effectIds)
    {
        return (effectIds ?? [])
            .Where(effectId => !string.IsNullOrWhiteSpace(effectId))
            .Select(effectId => effectId.Trim())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(effectId => effectId, StringComparer.Ordinal)
            .ToArray();
    }

    private static IReadOnlyList<string> NormalizeTags(IReadOnlyList<string>? tags)
    {
        return (tags ?? [])
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Select(tag => tag.Trim())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(tag => tag, StringComparer.Ordinal)
            .ToArray();
    }

    private static IReadOnlyList<PowerModifierLedgerEntry> NormalizePowerModifierLedger(
        IReadOnlyList<PowerModifierLedgerEntry>? entries)
    {
        var normalized = (entries ?? [])
            .Where(entry => !string.IsNullOrWhiteSpace(entry.EffectId)
                && entry.PowerDelta != 0)
            .ToArray();

        if (normalized.Any(entry => entry.AppliedOrder.HasValue))
        {
            return normalized
                .Select((entry, index) => new { Entry = entry, Index = index })
                .OrderBy(item => item.Entry.AppliedOrder ?? item.Index + 1)
                .ThenBy(item => item.Index)
                .Select(item => item.Entry)
                .ToArray();
        }

        return normalized
            .OrderBy(entry => entry.EffectId, StringComparer.Ordinal)
            .ToArray();
    }

    private static string? NormalizeOptionalText(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}

public sealed partial record StackItemState
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<DeclaredSpellMode>? ModeExecutions { get; init; }
    public int CompletedModeExecutions { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FlowPlayReceipt? FlowPlay { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ShowcaseReceipt? Showcase { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObservedDeckPlayContext? ObservedDeckPlay {get;init;}
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObservedDeckPlayPermission? ObservedPlayPermission {get;init;}
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EndAbilityContext? EndAbility { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BombRebuildContext? BombRebuild { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DestroyDeckPlayContext? DestroyDeckPlay { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TurnUnitPlayBoonContext? TurnUnitPlayBoon { get; init; }
    public NextUnitPlayGrant? NextUnitPlayGrant { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TurnUnitPlayBoonContext? TurnUnitPlayDraw { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DeckPlaySequenceContext? DeckPlaySequence { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DeckPlayPendingCardContext? DeckPlayPendingCard { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StackItemState? DeckPlayConfirmationParent { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DeckPlayReflexiveContext? DeckPlayReflexive { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ResolutionDamageChoiceContext? ResolutionDamageChoice { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MovementFollowUpContext? MovementFollowUp { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SourceReplayProgress? SourceReplay { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SourceReplayDecisionCompleted { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StandbyPlayedObserverContext? StandbyObserver { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StandbyPlacement? PlayedFromStandby { get; init; }
    [JsonRequired]
    public bool PlayedFromHand { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LastBreathMightContext? LastBreathMight { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LastBreathUnitCreationContext? LastBreathUnitCreation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LastBreathRuneCallContext? LastBreathRuneCall { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LastBreathDrawContext? LastBreathDraw { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LastBreathBattlefieldDamageContext? LastBreathBattlefieldDamage { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DelayedEmpowerContext? DelayedEmpower { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DelayedControlLossContext? DelayedControlLoss { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EmpowerOtherObserverContext? EmpowerOtherObserver { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OutsideHandPlayObserverContext? OutsideHandPlayObserver { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HighCostPlayObserverContext? HighCostPlayObserver { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DelayedDestructionContext? DelayedDestruction { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DamageDestructionContext? DamageDestruction { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GraveyardPlayContext? GraveyardPlay { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MightySkillContext? MightySkill { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BattlefieldConquestMightContext? BattlefieldConquestMight { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BattlefieldConquestMillContext? BattlefieldConquestMill { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BattlefieldConquestContext? BattlefieldConquest { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UnitConquestReturnContext? UnitConquestReturn { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BattlefieldConquestConsumeBoonContext? BattlefieldConquestConsumeBoon { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BattlefieldConquestDiscardDrawContext? BattlefieldConquestDiscardDraw { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BattlefieldConquestReadyEquipmentContext? BattlefieldConquestReadyEquipment { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TargetedPowerAbilityContext? TargetedPowerAbility { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SimpleActivationContext? SimpleActivation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NativeUnitActivationContext? NativeUnitActivation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? SelfMoveSourceGeneration { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SourceBoonMightContext? SourceBoonMight { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EmpowerActivationContext? EmpowerActivation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TemporaryActivationContext? TemporaryActivation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BorrowedExhaustContext? BorrowedExhaust { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SelfMovementContext? SelfMovement { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SelfMightActivationContext? SelfMightActivation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RecycleMightActivationContext? RecycleMightActivation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DamageDistributionContext? DamageDistribution { get; init; }
    public AttachmentObserverContext? AttachmentObserver { get; init; }
    public TemperedContext? Tempered { get; init; }
    public LegendAttachmentContext? LegendAttachment { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LegendDuelMovementContext? LegendDuelMovement { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LegendFieldEffectContext? LegendFieldEffect { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LegendUnitKeywordContext? LegendUnitKeyword { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LegendUnitEffectContext? LegendUnitEffect { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LegendEquipmentReadyContext? LegendEquipmentReady { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LegendDiscardDrawContext? LegendDiscardDraw { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NamedUnitSwapContext? NamedUnitSwap { get; init; }
    public AzirMovementContext? AzirMovement { get; init; }
    public EquipContext? Equip { get; init; }
    public IReadOnlyList<string>? MovementDestinations { get; init; }
    public TriggerCostReceipt? TriggerCost { get; init; }
    public TokenEntryPlan? TokenEntryPlan { get; init; }
    public int CompletedRepeatExecutions { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CreatedTokenReadyContext? CreatedTokenReady { get; init; }
    public ReflexiveCopyContext? ReflexiveCopy { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObjectBinding? SelfCopySource { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObjectBinding? PermanentPlaySource { get; init; }
    public UnitEntryTriggerContext? UnitEntryContext { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UnitPlayMightContext? UnitPlayMight { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SourcePlayDrawContext? SourcePlayDraw { get; init; }
    public EmpowerInteractionContext? EmpowerInteraction { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReadyObjectTriggerContext? ReadyObjectTrigger { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SourceReadiedContext? SourceReadied { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UnitEventContext? UnitEvent { get; init; }
    public SourceUnitTokenContext? SourceUnitTokens { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UnitBattleWinDrawContext? UnitBattleWinDraw { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LegendBattleWinDrawContext? LegendBattleWinDraw { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public KhazixBattleWinContext? KhazixBattleWin { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DravenBattleWinScoreContext? DravenBattleWinScore { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DravenBattleDeathScoreContext? DravenBattleDeathScore { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DrawHandThresholdContext? DrawHandThreshold { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SivirRuneRecycleContext? SivirRuneRecycle { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ConquestTokenContext? ConquestToken { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ConquestSourceContext? ConquestSource { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ConquestFlowContext? ConquestFlow { get; init; }

    public AfterPlayRecycleInstruction? AfterPlayRecycle { get; init; }
    public RecycledUnitReceipt? RecycledUnit { get; init; }
    public CardPlayCostReceipt? PlayCost { get; init; }
    public RecastTriggerContext? RecastContext { get; init; }
    public SpellTriggerContext? SpellContext { get; init; }
    [JsonConstructor]
    public StackItemState(
        string? stackItemId = null,
        string? controllerId = null,
        string? sourceObjectId = null,
        string? effectKind = null,
        string? cardNo = null,
        IReadOnlyList<string>? targetObjectIds = null,
        int damageAmount = 0,
        int effectRepeatCount = 1,
        IReadOnlyList<string>? optionalCosts = null,
        bool playedAfterAnotherCardThisTurn = false,
        string? destination = null,
        string? timingContext = null,
        IReadOnlyDictionary<string, long>? targetGenerations = null,
        bool sourceConfirmed = false,
        bool effectPlayCompleted = false)
    {
        StackItemId = Normalize(stackItemId);
        ControllerId = Normalize(controllerId);
        SourceObjectId = Normalize(sourceObjectId);
        EffectKind = Normalize(effectKind);
        CardNo = Normalize(cardNo);
        // A target that became illegal leaves its place empty, because instructions go by the position (CN 355.11).
        TargetObjectIds = (targetObjectIds ?? []).Select(id => id?.Trim() ?? string.Empty).ToArray();
        DamageAmount = Math.Max(0, damageAmount);
        EffectRepeatCount = Math.Max(1, effectRepeatCount);
        OptionalCosts = NormalizeList(optionalCosts);
        PlayedAfterAnotherCardThisTurn = playedAfterAnotherCardThisTurn;
        Destination = Normalize(destination);
        TimingContext = Normalize(timingContext);
        TargetGenerations = targetGenerations;
        SourceConfirmed = sourceConfirmed;
        EffectPlayCompleted = effectPlayCompleted;
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<SpellExecutionState>? RepeatExecutions { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string>? TargetStackSources { get; init; }
    public int CompletedHandExecutions { get; init; }
    public int CompletedDeckExecutions { get; init; }
    public bool DeckChoiceCompleted { get; init; }
    public bool InsightCompleted { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ReturnedEquipmentManaCost { get; init; }
    // What the unit destroyed for this play cost at that moment: a token is gone afterwards, a copy is itself again.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UnitCosts? DestroyedUnitCosts { get; init; }

    public string StackItemId { get; init; }

    public string ControllerId { get; init; }

    public string SourceObjectId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HeldTriggerContext? HeldContext { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InsightTriggerContext? InsightContext { get; init; }
    public DeathRevealContext? DeathRevealContext { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public HandDiscardObserverContext? HandDiscardObserver { get; init; }
    public DeathObserverContext? DeathObserver { get; init; }
    public MovementObserverContext? MovementObserver { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FieldTriggerContext? FieldContext { get; init; }
    public LegendConquestContext? LegendConquest { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReflexiveDuelContext? ReflexiveDuel { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BattlefieldStartContext? BattlefieldStart { get; init; }
    public EphemeralStartContext? EphemeralStart { get; init; }
    public BeginningRecycleContext? BeginningRecycle { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BeginningRuneContext? BeginningRune { get; init; }
    public BeginningDrawContext? BeginningDraw { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LocationDamageContext? LocationDamage { get; init; }

    public UnitConquestContext? UnitConquest { get; init; }


    public string EffectKind { get; init; }

    public string CardNo { get; init; }

    public IReadOnlyList<string> TargetObjectIds { get; init; }

    public int DamageAmount { get; init; }

    public int EffectRepeatCount { get; init; }

    public IReadOnlyList<string> OptionalCosts { get; init; }

    public bool PlayedAfterAnotherCardThisTurn { get; init; }

    public string Destination { get; init; }

    public string TimingContext { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, long>? TargetGenerations { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<DepartedTokenTarget>? DepartedTokenTargets { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SourceConfirmed { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PermanentPlayTargetsPending { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool EffectPlayCompleted { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int EffectPlayCount { get; init; }

    private static string Normalize(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
    }

    private static IReadOnlyList<string> NormalizeList(IReadOnlyList<string>? values)
    {
        return (values ?? [])
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .ToArray();
    }
}

public sealed partial record TriggerQueueItemState
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ControllerOrderConfirmed { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? EnqueuedAtTick { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BeforeDeckSlotId { get; init; }
    // 同一步中先执行的指令依次排在 0 之前。旧存档未编号的触发以及已打出、清理时刻（1、2）保持原义。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? InstructionOrder { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PermanentPlayStackItemId { get; init; }
    // 仅排序队列需要知道这次打出了谁。已有专用记录的技能直接读原记录。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObjectBinding? ObservedPermanent { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EndAbilityContext? EndAbility { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BombRebuildContext? BombRebuild { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TurnUnitPlayBoonContext? TurnUnitPlayBoon { get; init; }
    public NextUnitPlayGrant? NextUnitPlayGrant { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TurnUnitPlayBoonContext? TurnUnitPlayDraw { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StandbyPlayedObserverContext? StandbyObserver { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LastBreathMightContext? LastBreathMight { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LastBreathUnitCreationContext? LastBreathUnitCreation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LastBreathRuneCallContext? LastBreathRuneCall { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LastBreathDrawContext? LastBreathDraw { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LastBreathBattlefieldDamageContext? LastBreathBattlefieldDamage { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DelayedEmpowerContext? DelayedEmpower { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DelayedControlLossContext? DelayedControlLoss { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EmpowerOtherObserverContext? EmpowerOtherObserver { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OutsideHandPlayObserverContext? OutsideHandPlayObserver { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HighCostPlayObserverContext? HighCostPlayObserver { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DelayedDestructionContext? DelayedDestruction { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DamageDestructionContext? DamageDestruction { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GraveyardPlayContext? GraveyardPlay { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MightySkillContext? MightySkill { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BattlefieldConquestMightContext? BattlefieldConquestMight { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BattlefieldConquestMillContext? BattlefieldConquestMill { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BattlefieldConquestContext? BattlefieldConquest { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UnitConquestReturnContext? UnitConquestReturn { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BattlefieldConquestConsumeBoonContext? BattlefieldConquestConsumeBoon { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BattlefieldConquestDiscardDrawContext? BattlefieldConquestDiscardDraw { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BattlefieldConquestReadyEquipmentContext? BattlefieldConquestReadyEquipment { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DamageDistributionContext? DamageDistribution { get; init; }
    public AttachmentObserverContext? AttachmentObserver { get; init; }
    public TemperedContext? Tempered { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CreatedTokenReadyContext? CreatedTokenReady { get; init; }
    public ReflexiveCopyContext? ReflexiveCopy { get; init; }
    public UnitEntryTriggerContext? UnitEntryContext { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UnitPlayMightContext? UnitPlayMight { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SourcePlayDrawContext? SourcePlayDraw { get; init; }
    public EmpowerInteractionContext? EmpowerInteraction { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReadyObjectTriggerContext? ReadyObjectTrigger { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SourceReadiedContext? SourceReadied { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UnitEventContext? UnitEvent { get; init; }
    public SourceUnitTokenContext? SourceUnitTokens { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UnitBattleWinDrawContext? UnitBattleWinDraw { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LegendBattleWinDrawContext? LegendBattleWinDraw { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public KhazixBattleWinContext? KhazixBattleWin { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DravenBattleWinScoreContext? DravenBattleWinScore { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DravenBattleDeathScoreContext? DravenBattleDeathScore { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DrawHandThresholdContext? DrawHandThreshold { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SivirRuneRecycleContext? SivirRuneRecycle { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ConquestTokenContext? ConquestToken { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ConquestSourceContext? ConquestSource { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ConquestFlowContext? ConquestFlow { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceCardNo { get; init; }

    public RecastTriggerContext? RecastContext { get; init; }
    public SpellTriggerContext? SpellContext { get; init; }
    [JsonConstructor]
    public TriggerQueueItemState(
        string? triggerId = null,
        string? controllerId = null,
        string? sourceObjectId = null,
        string? effectKind = null,
        string? triggeredByEventKind = null,
        string? timingContext = null)
    {
        TriggerId = Normalize(triggerId);
        ControllerId = Normalize(controllerId);
        SourceObjectId = Normalize(sourceObjectId);
        EffectKind = Normalize(effectKind);
        TriggeredByEventKind = Normalize(triggeredByEventKind);
        TimingContext = Normalize(timingContext);
    }

    public string TriggerId { get; init; }

    public string ControllerId { get; init; }

    public string SourceObjectId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HeldTriggerContext? HeldContext { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InsightTriggerContext? InsightContext { get; init; }
    public DeathRevealContext? DeathRevealContext { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public HandDiscardObserverContext? HandDiscardObserver { get; init; }
    public DeathObserverContext? DeathObserver { get; init; }
    public MovementObserverContext? MovementObserver { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FieldTriggerContext? FieldContext { get; init; }
    public LegendConquestContext? LegendConquest { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReflexiveDuelContext? ReflexiveDuel { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BattlefieldStartContext? BattlefieldStart { get; init; }
    public EphemeralStartContext? EphemeralStart { get; init; }
    public BeginningRecycleContext? BeginningRecycle { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BeginningRuneContext? BeginningRune { get; init; }
    public BeginningDrawContext? BeginningDraw { get; init; }

    public UnitConquestContext? UnitConquest { get; init; }


    public string EffectKind { get; init; }

    public string TriggeredByEventKind { get; init; }

    public string TimingContext { get; init; }

    private static string Normalize(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
    }
}

public sealed record PendingHandChoiceState
{
    [JsonConstructor]
    public PendingHandChoiceState(
        string? choiceId = null,
        string? choiceWindow = null,
        string? playerId = null,
        int requiredCount = 0,
        int maxCount = 0,
        IReadOnlyList<string>? legalObjectIds = null,
        string? reason = null,
        string? sourceObjectId = null,
        string? effectKind = null,
        int drawCount = 2)
    {
        ChoiceId = Normalize(choiceId);
        ChoiceWindow = Normalize(choiceWindow);
        PlayerId = Normalize(playerId);
        RequiredCount = Math.Max(0, requiredCount);
        MaxCount = Math.Max(RequiredCount, maxCount);
        LegalObjectIds = NormalizeList(legalObjectIds);
        Reason = Normalize(reason);
        SourceObjectId = Normalize(sourceObjectId);
        EffectKind = Normalize(effectKind);
        DrawCount = Math.Max(0, drawCount);
    }

    public string ChoiceId { get; init; }

    public string ChoiceWindow { get; init; }

    public string PlayerId { get; init; }

    public int RequiredCount { get; init; }

    public int MaxCount { get; init; }

    public IReadOnlyList<string> LegalObjectIds { get; init; }

    public string Reason { get; init; }

    public string SourceObjectId { get; init; }

    public string EffectKind { get; init; }

    public int DrawCount { get; init; }

    public MovementObserverContext? MovementObserver { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LastBreathDrawContext? LastBreathDraw { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LegendDiscardDrawContext? LegendDiscardDraw { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StandbyPlayedObserverContext? StandbyObserver { get; init; }
    public BattlefieldConquestDiscardDrawContinuation? BattlefieldConquestDiscardDraw { get; init; }

    private static string Normalize(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
    }

    private static IReadOnlyList<string> NormalizeList(IReadOnlyList<string>? values)
    {
        return (values ?? [])
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed partial record MatchState
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public TurnBattlefieldConquests? BattlefieldConquests { get; init; }

    [JsonRequired]
    public RuleInputIdentity? RuleInputs { get; init; } = RuleInputIdentity.Current;

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RuleChoiceContinuation? PendingRuleChoice { get; init; }
    public IReadOnlyList<FaceDownLookPermission> FaceDownLookPermissions { get; init; } = [];
    public IReadOnlyList<LinkedExileGroup> LinkedExiles { get; init; } = [];
    public TurnDeathLedger DeathLedger { get; init; } = new(0, new Dictionary<string,int>());

    public TurnDrawLedger DrawLedger { get; init; } = new(0, new Dictionary<string, int>());

    [JsonRequired]
    public TurnCardPlayHistory CardPlays { get; init; } = new(0, [], []);

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RuleTextModeUseLedger? RuleTextModeUses { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<TurnEquipmentPlayGrant>? EquipmentPlayGrants { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<TimedBanishPlayGrant>? TimedBanishPlayGrants { get; init; }

    private const string BattleResponseDeclarationContextPrefix = "BATTLE_RESPONSE_DECLARATION_CONTEXT:";
    private const string BattleDamageAssignmentLedgerPrefix = "BATTLE_DAMAGE_ASSIGNMENT_LEDGER:";

    public MatchState(
        string roomId,
        long tick,
        int turnNumber,
        string activePlayerId,
        IReadOnlyDictionary<string, string> seats)
        : this(roomId, tick, turnNumber, activePlayerId, seats, status: null)
    {
    }

    [JsonConstructor]
    public MatchState(
        string roomId,
        long tick,
        int turnNumber,
        string activePlayerId,
        IReadOnlyDictionary<string, string>? seats,
        string? status = null,
        IReadOnlyList<string>? readyPlayerIds = null,
        string? turnPlayerId = null,
        string? phase = null,
        string? timingState = null,
        IReadOnlyDictionary<string, RunePool>? runePools = null,
        IReadOnlyDictionary<string, PlayerZones>? playerZones = null,
        IReadOnlyDictionary<string, int>? playerScores = null,
        IReadOnlyDictionary<string, CardObjectState>? cardObjects = null,
        string? priorityPlayerId = null,
        IReadOnlyList<string>? passedPriorityPlayerIds = null,
        IReadOnlyList<StackItemState>? stackItems = null,
        string? focusPlayerId = null,
        IReadOnlyList<string>? passedFocusPlayerIds = null,
        string? winnerPlayerId = null,
        IReadOnlyList<string>? destroyedUnitOwnerIdsThisTurn = null,
        long seed = 0,
        long rngCursor = 0,
        IReadOnlyList<string>? untilEndOfTurnEffects = null,
        string? extraTurnPlayerId = null,
        IReadOnlyDictionary<string, int>? playerExperience = null,
        IReadOnlyDictionary<string, int>? playerCardsPlayedThisTurn = null,
        IReadOnlyList<TriggerQueueItemState>? triggerQueue = null,
        IReadOnlyDictionary<string, OfficialDecklist>? playerDecklists = null,
        IReadOnlyList<string>? mulliganCompletedPlayerIds = null,
        string? openingSecondActionPlayerId = null,
        IReadOnlyDictionary<string, ObjectLocationState>? objectLocations = null,
        IReadOnlyList<BattlefieldResolutionState>? battlefieldResolutions = null,
        IReadOnlyList<BattleResolutionState>? battleResolutions = null,
        PendingPaymentState? pendingPayment = null,
        PendingHandChoiceState? pendingHandChoice = null,
        PendingCardChoiceState? pendingCardChoice = null,
        PendingEffectPlayState? pendingEffectPlay = null)
    {
        RoomId = roomId;
        Tick = tick;
        TurnNumber = turnNumber;
        ActivePlayerId = activePlayerId;
        Seats = seats is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(seats, StringComparer.Ordinal);
        Status = string.IsNullOrWhiteSpace(status)
            ? InferStatus(Seats)
            : status.Trim();
        ReadyPlayerIds = NormalizeReadyPlayers(readyPlayerIds);
        TurnPlayerId = string.IsNullOrWhiteSpace(turnPlayerId)
            ? activePlayerId
            : turnPlayerId.Trim();
        Phase = string.IsNullOrWhiteSpace(phase)
            ? InferPhase(Status)
            : phase.Trim();
        TimingState = string.IsNullOrWhiteSpace(timingState)
            ? InferTimingState(Status)
            : timingState.Trim();
        RunePools = NormalizeRunePools(runePools);
        PlayerZones = NormalizePlayerZones(playerZones);
        ObjectLocations = NormalizeObjectLocations(objectLocations);
        PlayerScores = NormalizePlayerScores(playerScores);
        PlayerExperience = NormalizePlayerExperience(playerExperience);
        PlayerCardsPlayedThisTurn = NormalizePlayerCardsPlayedThisTurn(playerCardsPlayedThisTurn);
        PlayerDecklists = NormalizeOfficialDecklists(playerDecklists);
        MulliganCompletedPlayerIds = NormalizeTextList(mulliganCompletedPlayerIds);
        OpeningSecondActionPlayerId = NormalizeOptionalText(openingSecondActionPlayerId);
        CardObjects = NormalizeCardObjects(cardObjects);
        BattlefieldResolutions = NormalizeBattlefieldResolutions(battlefieldResolutions);
        BattleResolutions = NormalizeBattleResolutions(battleResolutions);
        PendingPayment = NormalizePendingPayment(pendingPayment);
        PendingHandChoice = NormalizePendingHandChoice(pendingHandChoice);
        PendingCardChoice = NormalizePendingCardChoice(pendingCardChoice);
        PendingEffectPlay = pendingEffectPlay;
        PriorityPlayerId = NormalizeOptionalText(priorityPlayerId);
        PassedPriorityPlayerIds = NormalizeTextList(passedPriorityPlayerIds);
        StackItems = NormalizeStackItems(stackItems);
        TriggerQueue = NormalizeTriggerQueue(triggerQueue);
        FocusPlayerId = NormalizeOptionalText(focusPlayerId);
        PassedFocusPlayerIds = NormalizeTextList(passedFocusPlayerIds);
        WinnerPlayerId = NormalizeOptionalText(winnerPlayerId);
        DestroyedUnitOwnerIdsThisTurn = NormalizeTextList(destroyedUnitOwnerIdsThisTurn);
        Seed = seed;
        RngCursor = Math.Max(0, rngCursor);
        UntilEndOfTurnEffects = NormalizeTextList(untilEndOfTurnEffects);
        ExtraTurnPlayerId = NormalizeOptionalText(extraTurnPlayerId);
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TurnStartStep { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EndStepContinuation? EndStep { get; init; }

    public IReadOnlyList<DelayedResourceGain> DelayedResourceGains { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ScheduledUnitEvent>? ScheduledUnitEvents { get; init; }

    public string RoomId { get; init; }

    public long Tick { get; init; }

    public int TurnNumber { get; init; }

    public string ActivePlayerId { get; init; }

    public IReadOnlyDictionary<string, string> Seats { get; init; }

    public string Status { get; init; }

    public IReadOnlyList<string> ReadyPlayerIds { get; init; }

    public string TurnPlayerId { get; init; }

    public string Phase { get; init; }

    public string TimingState { get; init; }

    public TurnWindowState TurnWindow => BuildTurnWindowState(this);

    public SpellDuelState SpellDuelState => BuildSpellDuelState(this);

    public BattleState BattleState => ActionPromptBuilder.OncePerPrompt(this, BuildBattleState);

    public IReadOnlyDictionary<string, RunePool> RunePools { get; init; }

    public IReadOnlyDictionary<string, PlayerZones> PlayerZones { get; init; }

    public IReadOnlyDictionary<string, ObjectLocationState> ObjectLocations { get; init; }

    public IReadOnlyDictionary<string, BattlefieldState> BattlefieldStates
        => ActionPromptBuilder.OncePerPrompt(this, BuildBattlefieldStates);

    public IReadOnlyList<CleanupTaskState> PendingCleanupTasks
        => ActionPromptBuilder.OncePerPrompt(this, BuildPendingCleanupTasks);

    public IReadOnlyList<BattlefieldTaskState> BattlefieldTasks => BuildBattlefieldTaskStates(this);

    public IReadOnlyList<BattlefieldResolutionState> BattlefieldResolutions { get; init; }

    public IReadOnlyList<BattleResolutionState> BattleResolutions { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BattleResultContinuation? PendingBattleResult { get; init; }

    public PendingTaskQueueState PendingTaskQueue
        => ActionPromptBuilder.OncePerPrompt(this, BuildPendingTaskQueue);

    public IReadOnlyList<ContinuousEffectState> ContinuousEffects => BuildContinuousEffectStates(this);

    public PendingPaymentState? PendingPayment { get; init; }

    public PendingHandChoiceState? PendingHandChoice { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DuelChainFocusState? DuelChainFocus { get; init; }

    public PendingCardChoiceState? PendingCardChoice { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DeckObservationView? DeckObservationView {get;init;}
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ObservedDeckPlayContext>? ObservedDeckPlays {get;init;}
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PendingEffectPlayState? PendingEffectPlay { get; init; }

    public IReadOnlyDictionary<string, int> PlayerScores { get; init; }

    public IReadOnlyDictionary<string, int> PlayerExperience { get; init; }

    public IReadOnlyDictionary<string, int> PlayerCardsPlayedThisTurn { get; init; }

    public IReadOnlyDictionary<string, OfficialDecklist> PlayerDecklists { get; init; }

    public IReadOnlyList<string> MulliganCompletedPlayerIds { get; init => field = TextLists.Sorted(value); }

    public string? OpeningSecondActionPlayerId { get; init; }

    public IReadOnlyDictionary<string, CardObjectState> CardObjects { get; init; }

    public string? PriorityPlayerId { get; init; }

    public IReadOnlyList<string> PassedPriorityPlayerIds { get; init => field = TextLists.Sorted(value); }

    public IReadOnlyList<StackItemState> StackItems { get; init; }

    public IReadOnlyList<TriggerQueueItemState> TriggerQueue { get; init; }

    public string? FocusPlayerId { get; init; }

    public IReadOnlyList<string> PassedFocusPlayerIds { get; init => field = TextLists.Sorted(value); }

    public string? WinnerPlayerId { get; init; }

    public IReadOnlyList<string> DestroyedUnitOwnerIdsThisTurn { get; init => field = TextLists.Sorted(value); }

    public long Seed { get; init; }

    public long RngCursor { get; init; }

    // In the order a save is read back in, like the lists of a card.
    public IReadOnlyList<string> UntilEndOfTurnEffects { get; init => field = TextLists.Sorted(value); }

    // Keep the first slot and omit unused fields so single-turn saves retain their original hash.
    public string? ExtraTurnPlayerId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, int>? PlayerTurnsStarted { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? ExtraTurnTail { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ResumeTurnPlayerId { get; init; }

    private static IReadOnlyList<ContinuousEffectState> BuildContinuousEffectStates(MatchState state)
    {
        var effects = new List<ContinuousEffectState>();
        foreach (var effectId in state.UntilEndOfTurnEffects
            .Where(effectId => !IsInternalUntilEndOfTurnMarker(effectId))
            .OrderBy(effectId => effectId, StringComparer.Ordinal))
        {
            effects.Add(new ContinuousEffectState(
                $"GLOBAL:{CoreRuleEngine.PublicEffectText(effectId)}",
                "GLOBAL",
                ContinuousEffectLayers.RuleText,
                "UNTIL_END_OF_TURN"));
        }

        foreach (var entry in state.CardObjects.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            var objectId = entry.Key;
            var cardObject = entry.Value;
            foreach (var copy in CoreRuleEngine.CopiedRuleTextPowerContributions(state, cardObject))
            {
                effects.Add(new ContinuousEffectState($"COPIED_RULE_POWER:{copy.Instance.Id}:{copy.Index}", "OBJECT",
                    ContinuousEffectLayers.StaticAura, "WHILE_ARMAMENT_ATTACHED", objectId, objectId,
                    copy.Delta, cardObject.Power, cardObject.Power + copy.Delta, "ATTACHED_RULE_TEXT_POWER",
                    copy.Instance.CardNo, "CoreRuleEngine.CopiedRuleTextPowerContributions", true, LayerEngineFoundationResiduals(),
                    Condition: copy.Kind, Lifecycle: "RECOMPUTED_FROM_CURRENT_COPIED_PRINTED_INSTANCE",
                    ParticipantObjectIds: [objectId], SourceDependencyObjectIds: [objectId, copy.Instance.Origin!.Equipment.ObjectId],
                    TargetDependencyObjectIds: [objectId], ParticipantDependencyObjectIds: [objectId]));
            }
            foreach (var copy in AttachedRuleTextRules.Copies(state, cardObject))
                foreach (var keyword in new[] { CardResourceKeywordNames.Spellshield, CardCombatKeywordNames.Assault, CardCombatKeywordNames.Steadfast })
                {
                    var amount = CoreRuleEngine.CopiedRuleTextKeywordAmount(state, cardObject, copy, keyword);
                    if (amount == 0) continue;
                    // This static projection describes the active attached
                    // grant. The copied text instance itself is persisted on
                    // the armament, independently of this diagnostic aura.
                    effects.Add(new ContinuousEffectState($"COPIED_RULE_KEYWORD:{copy.Id}:{keyword}", "OBJECT",
                        ContinuousEffectLayers.StaticAura, "WHILE_ARMAMENT_ATTACHED", objectId, objectId,
                        0, cardObject.Power, cardObject.Power, "ATTACHED_RULE_TEXT_KEYWORD", copy.CardNo,
                        "CoreRuleEngine.CopiedRuleTextKeywordAmount", true, LayerEngineFoundationResiduals(),
                        Condition: $"{keyword}:{amount}", Lifecycle: "CURRENT_COPIED_PRINTED_KEYWORD_INSTANCE",
                        ParticipantObjectIds: [objectId], SourceDependencyObjectIds: [objectId, copy.Origin!.Equipment.ObjectId],
                        TargetDependencyObjectIds: [objectId], ParticipantDependencyObjectIds: [objectId]));
                }
            foreach (var sourceObjectKeywordEffect in BuildSourceObjectKeywordStaticAuraEffects(state, objectId, cardObject))
            {
                effects.Add(sourceObjectKeywordEffect);
            }

            foreach (var bonus in CoreRuleEngine.ArmamentMightContributions(state, state.PlayerZones, cardObject))
            {
                effects.Add(new ContinuousEffectState($"ARMAMENT_MIGHT:{bonus.SourceId}:{objectId}", "OBJECT",
                    ContinuousEffectLayers.StaticAura, "WHILE_ARMAMENT_ATTACHED", objectId, bonus.SourceId,
                    bonus.Delta, cardObject.Power, cardObject.Power + bonus.Delta, "ATTACHED_ARMAMENT_BASE_MIGHT",
                    bonus.SourceCardNo, "CoreRuleEngine.ArmamentMightContributions", true, LayerEngineFoundationResiduals(),
                    Condition: "PUBLIC_ARMAMENT_ATTACHED_TO_PUBLIC_UNIT", Lifecycle: "RECOMPUTED_FROM_CURRENT_ATTACHMENT_AND_HOST",
                    ParticipantObjectIds: [objectId], SourceDependencyObjectIds: [bonus.SourceId],
                    TargetDependencyObjectIds: [objectId], ParticipantDependencyObjectIds: [objectId]));
            }
            foreach (var grant in CoreRuleEngine.BoonAmplifiersFor(state, state.PlayerZones, cardObject))
                effects.Add(new ContinuousEffectState($"BOON_MIGHT:{grant.Marker}:{objectId}", "OBJECT",
                    ContinuousEffectLayers.StaticAura, "UNTIL_END_OF_TURN", objectId, grant.Source.ObjectId,
                    grant.Amount * BoonRules.Count(cardObject), cardObject.Power,
                    cardObject.Power + grant.Amount * BoonRules.Count(cardObject), CoreRuleEngine.BoonAmplifierEffect,
                    grant.CardNo, "CoreRuleEngine.BoonAmplifiersFor", true, LayerEngineFoundationResiduals(),
                    Condition: "CURRENT_FRIENDLY_UNIT_HAS_BOON", Lifecycle: "CAPTURED_SOURCE_CURRENT_CONTROLLER_AND_BOON",
                    ParticipantObjectIds: [objectId], SourceDependencyObjectIds: [grant.Source.ObjectId],
                    TargetDependencyObjectIds: [objectId], ParticipantDependencyObjectIds: [objectId],
                    SourceOrder: (int)Math.Min(int.MaxValue, long.Parse(grant.StackItemId[6..^(grant.Source.ObjectId.Length + 1)]))));
            var empoweredAuras = CoreRuleEngine.EmpoweredUnitAuraContributions(state, cardObject);
            if (empoweredAuras.Count > 0) {
                var before = CoreRuleEngine.CurrentPowerBeforeConditionalAuras(state, cardObject) - empoweredAuras.Sum(aura => aura.Delta);
                foreach (var aura in empoweredAuras) {
                    var dependencies = aura.Instance.Origin is { } copied ? new[] { aura.SourceId, copied.Equipment.ObjectId } : new[] { aura.SourceId };
                    effects.Add(new ContinuousEffectState($"EMPOWERED_UNIT_AURA:{aura.SourceId}:{aura.Instance.Id}:{aura.Index}:{objectId}",
                        "OBJECT", ContinuousEffectLayers.StaticAura, "WHILE_SOURCE_AND_TARGET_ON_PUBLIC_FIELD", objectId, aura.SourceId,
                        aura.Delta, before, before + aura.Delta, CoreRuleEngine.EmpoweredUnitAuraEffect, aura.Instance.CardNo,
                        "CoreRuleEngine.EmpoweredUnitAuraContributions", true, LayerEngineFoundationResiduals(),
                        Condition: "SOURCE_AND_FRIENDLY_TARGET_EMPOWERED", Lifecycle: "RECOMPUTED_FROM_CURRENT_EMPOWERED_TEXT_AND_CONTROLLER",
                        ParticipantObjectIds: [objectId], SourceDependencyObjectIds: dependencies,
                        TargetDependencyObjectIds: [objectId], ParticipantDependencyObjectIds: [objectId]));
                    before += aura.Delta;
                }
            }
            var sourceConditions = CoreRuleEngine.ConditionalSourceUnitContributions(state, cardObject)
                .Where(contribution => contribution.PowerDelta != 0).ToArray();
            if (sourceConditions.Length > 0)
            {
                var beforeSourceConditions = CoreRuleEngine.CurrentPowerBeforeConditionalAuras(state, cardObject)
                    - sourceConditions.Sum(contribution => contribution.PowerDelta);
                foreach (var contribution in sourceConditions)
                {
                    var dependencies = contribution.Instance.Origin is { } copied
                        ? new[] { objectId, copied.Equipment.ObjectId } : new[] { objectId };
                    effects.Add(new ContinuousEffectState($"CONDITIONAL_SOURCE_UNIT:{objectId}:{contribution.Instance.Id}:{objectId}",
                        "OBJECT", ContinuousEffectLayers.StaticAura, "WHILE_SOURCE_ON_PUBLIC_FIELD", objectId, objectId,
                        contribution.PowerDelta, beforeSourceConditions, beforeSourceConditions + contribution.PowerDelta,
                        CoreRuleEngine.ConditionalSourceUnitEffect, contribution.Instance.CardNo,
                        "CoreRuleEngine.ConditionalSourceUnitContributions", true, LayerEngineFoundationResiduals(),
                        Condition: contribution.Condition, Lifecycle: "RECOMPUTED_FROM_CURRENT_CONTROLLER_TURN_HISTORY",
                        ParticipantObjectIds: [objectId], SourceDependencyObjectIds: dependencies,
                        TargetDependencyObjectIds: [objectId], ParticipantDependencyObjectIds: [objectId]));
                    beforeSourceConditions += contribution.PowerDelta;
                }
            }
            foreach (var aura in CoreRuleEngine.ConditionalPowerAuraContributions(state, cardObject))
            {
                var dependencies = aura.Instance.Origin is { } copied
                    ? new[] { aura.SourceId, copied.Equipment.ObjectId } : new[] { aura.SourceId };
                effects.Add(new ContinuousEffectState($"CONDITIONAL_POWER_AURA:{aura.SourceId}:{aura.Instance.Id}:{aura.Index}:{objectId}",
                    "OBJECT", ContinuousEffectLayers.StaticAura, aura.Spec.Duration, objectId, aura.SourceId,
                    aura.Delta, aura.Before, aura.After, aura.Spec.Kind, aura.Instance.CardNo,
                    "CoreRuleEngine.ConditionalPowerAuraContributions", true, LayerEngineFoundationResiduals(),
                    Condition: $"STUNNED_ENEMY_AT_SOURCE_LOCATION_MINIMUM:{aura.Spec.MinimumPowerAfterModifier}",
                    Lifecycle: "RECOMPUTED_FROM_CURRENT_CONDITION_LOCATION_AND_MIGHT",
                    ParticipantObjectIds: [objectId], SourceDependencyObjectIds: dependencies,
                    TargetDependencyObjectIds: [objectId], ParticipantDependencyObjectIds: [objectId]));
            }
            foreach (var sourceObjectPowerEffect in BuildSourceObjectPowerStaticAuraEffects(state, objectId, cardObject))
            {
                effects.Add(sourceObjectPowerEffect);
            }

            foreach (var sourceParticipantCountPowerEffect in BuildSourceParticipantCountPowerStaticAuraEffects(
                state,
                objectId,
                cardObject))
            {
                effects.Add(sourceParticipantCountPowerEffect);
            }

            foreach (var sourceBattleStatePowerEffect in BuildSourceBattleStatePowerStaticAuraEffects(
                state,
                objectId,
                cardObject))
            {
                effects.Add(sourceBattleStatePowerEffect);
            }

            if (cardObject.UntilEndOfTurnPowerModifier != 0 || cardObject.UntilEndOfTurnPowerModifiers.Count > 0)
            {
                if (cardObject.UntilEndOfTurnPowerModifiers.Count > 0)
                {
                    effects.AddRange(cardObject.UntilEndOfTurnPowerModifiers.Select(modifier =>
                        new ContinuousEffectState(
                            modifier.EffectId,
                            "OBJECT",
                            ContinuousEffectLayers.PowerModifier,
                            modifier.Duration,
                            objectId,
                            // Preserve the source captured by this public effect.
                            // Its current zone cannot rewrite historical provenance.
                            modifier.SourceObjectId,
                            modifier.PowerDelta,
                            modifier.BasePower,
                            modifier.EffectivePower,
                            modifier.EffectKind,
                            modifier.SourceCardNo,
                            modifier.SourcePath,
                            true,
                            LayerEngineFoundationResiduals(),
                            modifier.RequestedPowerDelta,
                            modifier.PowerDelta,
                            modifier.MinimumPower,
                            modifier.ResultingPower,
                            modifier.AppliedOrder,
                            SnapshotMight: modifier.SnapshotMight)));
                    var trackedPowerDelta = cardObject.UntilEndOfTurnPowerModifiers.Sum(modifier => modifier.PowerDelta);
                    var untrackedPowerDelta = cardObject.UntilEndOfTurnPowerModifier - trackedPowerDelta;
                    if (untrackedPowerDelta != 0)
                    {
                        effects.Add(new ContinuousEffectState(
                            $"POWER:{objectId}:UNTRACKED:{untrackedPowerDelta}",
                            "OBJECT",
                            ContinuousEffectLayers.PowerModifier,
                            "UNTIL_END_OF_TURN",
                            objectId,
                            null,
                            untrackedPowerDelta,
                            ResolveBasePower(cardObject),
                            cardObject.Power,
                            "LEGACY_UNTRACKED_POWER_MODIFIER",
                            null,
                            "MatchState.ContinuousEffects.LegacyRemainder",
                            true,
                            LayerEngineFoundationResiduals()));
                    }
                }
                else
                {
                    effects.Add(new ContinuousEffectState(
                        $"POWER:{objectId}:{cardObject.UntilEndOfTurnPowerModifier}",
                        "OBJECT",
                        ContinuousEffectLayers.PowerModifier,
                        "UNTIL_END_OF_TURN",
                        objectId,
                        null,
                        cardObject.UntilEndOfTurnPowerModifier,
                        // A base-Might replacement is stored separately from
                        // ordinary temporary deltas. The legacy scalar still
                        // carries the replacement's difference from printed
                        // Might so turn-end cleanup can restore the card; the
                        // projection base for this scalar is therefore the
                        // printed/current pre-replacement value.
                        cardObject.Power - cardObject.UntilEndOfTurnPowerModifier,
                        cardObject.Power));
                }
            }

            foreach (var rawEffectId in cardObject.UntilEndOfTurnEffects.OrderBy(effectId => effectId, StringComparer.Ordinal))
            {
                var effectId = CoreRuleEngine.PublicEffectText(rawEffectId);
                if (BattleLimitedMarkers.PrivateMarker(effectId)) continue;
                var battleGrant = cardObject.UntilEndOfTurnEffects.Select(text =>
                    BattleLimitedMarkers.TryGrant(text, out var grant) ? grant : null)
                    .SingleOrDefault(grant => grant?.KeywordEffectId == effectId);
                effects.Add(new ContinuousEffectState(
                    $"OBJECT:{objectId}:{effectId}",
                    "OBJECT",
                    ContinuousEffectLayers.RuleText,
                    battleGrant is null ? "UNTIL_END_OF_TURN" : BattleLimitedMarkers.Duration,
                    objectId,
                    battleGrant?.SourceObjectId,
                    0,
                    ResolveBasePower(cardObject),
                    cardObject.Power,
                    battleGrant?.Context.Kind ?? "",
                    battleGrant?.Context.CardNo,
                    battleGrant is null ? "" : BattleLimitedMarkers.SourcePath));
            }
        }

        effects.AddRange(BuildBattlefieldPowerStaticAuraEffects(state));
        effects.AddRange(BuildBattlefieldKeywordAuraEffects(state));
        effects.AddRange(BuildBattlefieldIsolatedDefenderKeywordModifierAuraEffects(state));
        effects.AddRange(BuildSameBattlefieldOtherFriendlyUnitsKeywordAuraEffects(state));
        effects.AddRange(BuildSameBattlefieldFriendlyKeywordAuraEffects(state));
        effects.AddRange(BuildSameBattlefieldOtherFriendlyPowerStaticAuraEffects(state));
        effects.AddRange(BuildPublicFieldFriendlyPowerStaticAuraEffects(state));
        effects.AddRange(BuildOtherFriendlyUnitsKeywordAuraEffects(state));
        effects.AddRange(BuildFriendlyFilteredUnitsKeywordAuraEffects(state));
        effects.AddRange(BuildEquipmentKeywordAuraEffects(state));
        var publicFieldSourceOrders = PublicFieldSourceOrders(state);

        return effects
            .Select(effect => ApplySourceOrder(effect, publicFieldSourceOrders))
            .OrderBy(effect => effect.Scope, StringComparer.Ordinal)
            .ThenBy(effect => effect.TargetObjectId, StringComparer.Ordinal)
            .ThenBy(effect => effect.Layer, StringComparer.Ordinal)
            .ThenBy(effect => effect.AppliedOrder ?? int.MaxValue)
            .ThenBy(effect => effect.SourceOrder ?? int.MaxValue)
            .ThenBy(effect => effect.EffectId, StringComparer.Ordinal)
            .Select((effect, index) => effect with { Sequence = index + 1 })
            .ToArray();
    }

    internal static bool IsInternalUntilEndOfTurnMarker(string effectId)
    {
        return BattleLimitedMarkers.PrivateMarker(effectId)
            || effectId.StartsWith(CoreRuleEngine.OptionalPlayCostReductionUsePrefix, StringComparison.Ordinal)
            || effectId.StartsWith(CoreRuleEngine.SimpleActivationUsePrefix, StringComparison.Ordinal)
            || effectId.StartsWith(CoreRuleEngine.DelayedEmpowerPrefix, StringComparison.Ordinal)
            || effectId.StartsWith(CoreRuleEngine.DelayedControlLossPrefix, StringComparison.Ordinal)
            || effectId.StartsWith(CoreRuleEngine.TurnUnitPlayGrantPrefix, StringComparison.Ordinal)
            || effectId.StartsWith(CoreRuleEngine.ActivatedPlayGrantPrefix, StringComparison.Ordinal)
            || effectId.StartsWith(CoreRuleEngine.ActivatedPaidRecallGrantPrefix, StringComparison.Ordinal)
            || effectId.StartsWith(CoreRuleEngine.ActivatedSpellDamageGrantPrefix, StringComparison.Ordinal)
            || effectId.StartsWith(CoreRuleEngine.TimeAssassinNextUnitReductionPrefix, StringComparison.Ordinal)
            || effectId.StartsWith(CoreRuleEngine.TimeAssassinDestructionPrefix, StringComparison.Ordinal)
                && CoreRuleEngine.ReadTimeAssassinDestructionMarker(effectId)?.BorrowedGrant is not null
            || effectId.StartsWith(CoreRuleEngine.StandbyDrawUsePrefix, StringComparison.Ordinal)
            || effectId.StartsWith(CoreRuleEngine.TurnUnitPlayGrantUsePrefix, StringComparison.Ordinal)
            || effectId.StartsWith(CoreRuleEngine.TurnFlowGrantPrefix, StringComparison.Ordinal)
            || effectId.StartsWith(CoreRuleEngine.BoonAmplifierPrefix, StringComparison.Ordinal)
            // 妮蔻让探险家入场前就开始计数，公开会泄露登记了哪张传奇。
            || effectId.StartsWith(CoreRuleEngine.EzrealEnemyTargetsThisTurnPrefix, StringComparison.Ordinal)
            || effectId.StartsWith(BattleResponseDeclarationContextPrefix, StringComparison.Ordinal)
            || effectId.StartsWith(BattleDamageAssignmentLedgerPrefix, StringComparison.Ordinal)
            || effectId.StartsWith(CoreRuleEngine.CombatDamageOrderPrefix, StringComparison.Ordinal)
            || effectId.StartsWith(BattlefieldTaskMarkers.BattleSkippedPrefix, StringComparison.Ordinal)
            || effectId.StartsWith(BattlefieldContestRules.InitiatorPrefix, StringComparison.Ordinal);
    }

    private static IReadOnlyList<ContinuousEffectState> BuildSourceParticipantCountPowerStaticAuraEffects(
        MatchState state,
        string objectId,
        CardObjectState cardObject)
    {
        var effects = new List<ContinuousEffectState>();
        if (string.IsNullOrWhiteSpace(cardObject.CardNo)
            || cardObject.IsFaceDown
            || !cardObject.Tags.Contains(CardObjectTags.UnitCard, StringComparer.Ordinal)
            || !TryFindFieldObjectLocation(state.PlayerZones, objectId, out var fieldLocation)
            || !IsPublicFieldObjectLocationCompatible(state, objectId, fieldLocation.Zone))
        {
            return effects;
        }

        var controllerId = EffectiveFieldControllerId(state, objectId, cardObject);
        if (string.IsNullOrWhiteSpace(controllerId))
        {
            return effects;
        }

        foreach (var aura in StaticAuraSpecRules.GetStaticAuras(cardObject.CardNo)
            .Where(StaticAuraSpecRules.IsSourceParticipantCountPowerStaticAura))
        {
            var participantObjectIds = SourceParticipantCountPowerStaticAuraParticipantObjectIds(
                state,
                objectId,
                fieldLocation,
                controllerId,
                aura);
            var powerDelta = SourceParticipantCountPowerDelta(aura, participantObjectIds.Count);
            if (powerDelta == 0
                && !string.Equals(
                    aura.ParticipantScope,
                    StaticAuraParticipantScopes.FriendlyPublicFieldEquipment,
                    StringComparison.Ordinal))
            {
                continue;
            }

            var sourceDependencyObjectIds = PublicFieldDependencyObjectIds(state, [objectId]);
            var targetDependencyObjectIds = PublicFieldDependencyObjectIds(state, [objectId]);
            var participantDependencyObjectIds = PublicFieldDependencyObjectIds(state, participantObjectIds);
            var metadata = SourceParticipantCountPowerStaticAuraProjectionMetadata(aura);
            effects.Add(new ContinuousEffectState(
                $"{metadata.EffectIdPrefix}:{objectId}",
                "OBJECT",
                ContinuousEffectLayers.StaticAura,
                aura.Duration,
                objectId,
                objectId,
                powerDelta,
                SourceParticipantCountPowerStaticAuraBasePower(cardObject, aura, powerDelta),
                cardObject.Power + SourceParticipantCountPowerStaticAuraProjectedPowerAdjustment(aura, powerDelta),
                aura.Kind,
                cardObject.CardNo,
                metadata.SourcePath,
                true,
                LayerEngineFoundationResiduals(),
                Condition: metadata.Condition,
                Lifecycle: metadata.Lifecycle,
                ParticipantObjectIds: participantObjectIds,
                SourceDependencyObjectIds: sourceDependencyObjectIds,
                TargetDependencyObjectIds: targetDependencyObjectIds,
                ParticipantDependencyObjectIds: participantDependencyObjectIds));
        }

        return effects;
    }

    private static IReadOnlyList<string> SourceParticipantCountPowerStaticAuraParticipantObjectIds(
        MatchState state,
        string objectId,
        (string PlayerId, string Zone) fieldLocation,
        string controllerId,
        StaticAuraSpec aura)
    {
        if (aura.ParticipantScope == StaticAuraParticipantScopes.SameBattlefieldOtherFriendlyPublicUnitsOrEquipment)
            return CoreRuleEngine.BattlefieldOtherFriendlyObjectParticipants(state, state.PlayerZones, objectId, controllerId);
        if (aura.ParticipantScope == StaticAuraParticipantScopes.SameBattlefieldFriendlyFilteredEquipment)
            return CoreRuleEngine.SameBattlefieldFriendlyEquipmentParticipants(state, objectId, controllerId, aura);
        if (aura.ParticipantScope == StaticAuraParticipantScopes.SameLocationOtherFriendlySameNameUnits)
            return CoreRuleEngine.SameLocationOtherFriendlySameNameUnitIds(state, objectId);
        if (aura.ParticipantScope == StaticAuraParticipantScopes.FriendlyFilteredPublicUnits)
            return state.PlayerZones.Values.SelectMany(z => z.Base.Concat(z.Battlefields)).Distinct(StringComparer.Ordinal)
                .Where(id => state.CardObjects.TryGetValue(id, out var unit) && !unit.IsFaceDown
                    && unit.Tags.Contains(CardObjectTags.UnitCard) && EffectiveFieldControllerId(state, id, unit) == controllerId
                    && StaticAuraSpecRules.TargetMatchesFilter(aura, unit)).Order(StringComparer.Ordinal).ToArray();
        if (string.Equals(
            aura.ParticipantScope,
            StaticAuraParticipantScopes.FriendlyPublicFieldEquipment,
            StringComparison.Ordinal))
        {
            return ControlledPublicFieldEquipmentObjectIds(state, controllerId);
        }

        if (string.Equals(
            aura.ParticipantScope,
            StaticAuraParticipantScopes.SameBattlefieldFriendlyFilteredPublicUnits,
            StringComparison.Ordinal))
        {
            if (!state.ObjectLocations.TryGetValue(objectId, out var sourceLocation)
                || !string.Equals(sourceLocation.Zone, "BATTLEFIELD", StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(sourceLocation.BattlefieldObjectId))
            {
                return [];
            }

            return SameBattlefieldFriendlyFilteredUnitObjectIds(
                state,
                sourceLocation.BattlefieldObjectId,
                controllerId,
                aura);
        }

        if (aura.ParticipantScope == StaticAuraParticipantScopes.SameBattlefieldFriendlyFilteredEquipment
            || aura.ParticipantScope == StaticAuraParticipantScopes.SameLocationEnemyFilteredPublicUnits)
            return CoreRuleEngine.SameLocationFilteredEnemyUnitIds(state, objectId, controllerId, aura);

        if (string.Equals(
            aura.ParticipantScope,
            StaticAuraParticipantScopes.SameLocationOtherFriendlyPublicUnits,
            StringComparison.Ordinal))
        {
            return SameLocationOtherFriendlyUnitObjectIds(
                state,
                objectId,
                fieldLocation,
                controllerId);
        }

        return [];
    }

    private static int SourceParticipantCountPowerDelta(StaticAuraSpec aura, int participantCount)
    {
        if (aura.ParticipantScope == StaticAuraParticipantScopes.SameBattlefieldOtherFriendlyPublicUnitsOrEquipment)
            return participantCount >= aura.RequiredParticipantCount.GetValueOrDefault(1) ? aura.PowerDeltaPerParticipant : 0;
        if (aura.ParticipantScope == StaticAuraParticipantScopes.SameBattlefieldFriendlyFilteredEquipment
            || aura.ParticipantScope == StaticAuraParticipantScopes.SameLocationEnemyFilteredPublicUnits)
            return participantCount >= aura.RequiredParticipantCount.GetValueOrDefault(1) ? aura.PowerDeltaPerParticipant : 0;

        if (string.Equals(
            aura.ParticipantScope,
            StaticAuraParticipantScopes.SameLocationOtherFriendlyPublicUnits,
            StringComparison.Ordinal))
        {
            return participantCount >= aura.RequiredParticipantCount.GetValueOrDefault(1)
                ? aura.PowerDeltaPerParticipant
                : 0;
        }

        return participantCount * aura.PowerDeltaPerParticipant;
    }

    private static int SourceParticipantCountPowerStaticAuraBasePower(
        CardObjectState cardObject,
        StaticAuraSpec aura,
        int powerDelta)
    {
        if (string.Equals(
            aura.ParticipantScope,
            StaticAuraParticipantScopes.FriendlyPublicFieldEquipment,
            StringComparison.Ordinal))
        {
            var printedPower = !string.IsNullOrWhiteSpace(cardObject.CardNo)
                && CardBehaviorRegistry.TryGetByCardNo(cardObject.CardNo, out var behavior)
                ? behavior.SourceUnitPower
                : 0;
            return printedPower > 0
                ? printedPower
                : cardObject.Power - cardObject.UntilEndOfTurnPowerModifier - powerDelta;
        }

        return cardObject.Power;
    }

    private static (
        string EffectIdPrefix,
        string SourcePath,
        string Condition,
        string Lifecycle) SourceObjectPowerStaticAuraProjectionMetadata(StaticAuraSpec aura)
    {
        if (aura.Kind == StaticAuraKinds.SourceControllerScorePower)
            return ("STATIC_AURA:SOURCE_SCORE_POWER", "StaticAuraSpecRules.SourceObjectPowerDelta",
                "SOURCE_PUBLIC_FIELD_UNIT", "RECOMPUTED_FROM_CURRENT_CONTROLLER_SCORE");
        if (aura.PowerMultiplierZone == "GRAVEYARD")
            return ("STATIC_AURA:SOURCE_GRAVEYARD_POWER", "StaticAuraSpecRules.SourceObjectPowerDelta",
                "SOURCE_PUBLIC_FIELD_UNIT", "RECOMPUTED_FROM_CURRENT_CONTROLLER_GRAVEYARD");
        if (string.Equals(aura.Kind, StaticAuraKinds.SourceObjectFilteredPower, StringComparison.Ordinal))
        {
            return (
                "STATIC_AURA:SOURCE_OBJECT_FILTERED_POWER",
                "CoreRuleEngine.ResolveSourceObjectFilteredPowerBonus",
                "SOURCE_PUBLIC_FIELD_UNIT_MATCHES_FILTER",
                "RECOMPUTED_FROM_CURRENT_SOURCE_OBJECT_TAGS");
        }

        if (string.Equals(aura.Kind, StaticAuraKinds.SourceObjectPower, StringComparison.Ordinal))
        {
            return (
                "STATIC_AURA:SOURCE_OBJECT_POWER",
                "CoreRuleEngine.ResolveSourceObjectPowerBonus",
                aura.RequiredControllerRuneCount.HasValue ? "SOURCE_PUBLIC_FIELD_UNIT_AND_CONTROLLER_RUNE_COUNT"
                    : "SOURCE_PUBLIC_FIELD_UNIT_AND_CONTROLLER_EXPERIENCE",
                aura.RequiredControllerRuneCount.HasValue ? "RECOMPUTED_FROM_CURRENT_CONTROLLER_RUNES"
                    : "RECOMPUTED_FROM_CURRENT_CONTROLLER_EXPERIENCE");
        }

        return (
            $"STATIC_AURA:{aura.Kind}",
            "CoreRuleEngine.ResolveSourceObjectPowerStaticAuraBonus",
            "SOURCE_PUBLIC_FIELD_UNIT_MATCHES_SOURCE_OBJECT_SCOPE",
            "RECOMPUTED_FROM_CURRENT_SOURCE_OBJECT_STATE");
    }

    private static IReadOnlyDictionary<string, CardObjectState> NormalizeCardObjects(
        IReadOnlyDictionary<string, CardObjectState>? cardObjects)
    {
        return (cardObjects ?? new Dictionary<string, CardObjectState>(StringComparer.Ordinal))
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Key))
            .ToDictionary(
                entry => entry.Key.Trim(),
                entry => NormalizeCardObject(entry.Key, entry.Value),
                StringComparer.Ordinal);
    }

    private static CardObjectState NormalizeCardObject(string objectId, CardObjectState state)
    {
        // Old saves wrote level keywords and Might together. A boon can give the same Might on its own.
        if (state.CardNo is { } no && state.Tags.Contains(CardObjectTags.UnitCard)
            && CardBehaviorRegistry.TryGetByCardNo(no, out var behavior) && behavior.LevelSourceUnitTags.Length > 0)
        {
            var baked = behavior.LevelSourceUnitTags.Split('|');
            if (baked.All(tag => state.Tags.Contains(tag) && state.GrantedTags?.Contains(tag) != true
                && state.RuleDerivedTags?.Contains(tag) != true))
                state = state with { Power = state.Power - behavior.LevelSourceUnitPowerBonus,
                    Tags = state.Tags.Except(baked).ToArray() };
        }
        var normalizedObjectId = string.IsNullOrWhiteSpace(state.ObjectId)
            ? objectId.Trim()
            : state.ObjectId.Trim();
        return new CardObjectState(
            normalizedObjectId,
            state.Damage,
            state.UntilEndOfTurnEffects,
            state.IsFaceDown,
            state.IsAttacking,
            state.IsDefending,
            state.Power,
            state.UntilEndOfTurnPowerModifier,
            state.IsExhausted,
            state.Tags,
            state.ManaCost,
            state.AttachedToObjectId,
            state.CardNo,
            state.OwnerId,
            state.ControllerId,
            state.UntilEndOfTurnPowerModifiers,
            state.ObjectGeneration) { StandbyPlacement = state.StandbyPlacement, LastStandbyPlay = state.LastStandbyPlay, EmpowermentCount = state.EmpowermentCount, BoonCount = state.BoonCount, BanishReplacementOrigins = state.BanishReplacementOrigins?.ToArray(), AttachmentUnitCopies = state.AttachmentUnitCopies, LegendEquipmentUnit = state.LegendEquipmentUnit, EquipmentControl = state.EquipmentControl, UnitControl = state.UnitControl, CopyFaceTransitions = state.CopyFaceTransitions?.ToArray(), AttachedRuleText = state.AttachedRuleText, AttachmentRevision = state.AttachmentRevision, GrantedTags = state.GrantedTags?.ToArray(), RuleDerivedTags = state.RuleDerivedTags?.ToArray(), DamageMarkedByPlayerIds = state.DamageMarkedByPlayerIds?.ToArray(), MovementCountThisTurn = state.MovementCountThisTurn, TokenFactoryCardNo = state.TokenFactoryCardNo, ReplacedBattlefieldCard = state.ReplacedBattlefieldCard, ReplacedAtBattlefieldId = state.ReplacedAtBattlefieldId, DeclaredSpellName = state.DeclaredSpellName, LinkedAttributes = state.LinkedAttributes?.ToArray() };
    }

    private static IReadOnlyList<StackItemState> NormalizeStackItems(IReadOnlyList<StackItemState>? stackItems)
    {
        return (stackItems ?? [])
            .Where(item => !string.IsNullOrWhiteSpace(item.StackItemId))
            .Select(item => new StackItemState(
                item.StackItemId,
                item.ControllerId,
                item.SourceObjectId,
                item.EffectKind,
                item.CardNo,
                item.TargetObjectIds,
                item.DamageAmount,
                item.EffectRepeatCount,
                item.OptionalCosts,
                item.PlayedAfterAnotherCardThisTurn,
                item.Destination,
                item.TimingContext,
                item.TargetGenerations,
                item.SourceConfirmed,
                item.EffectPlayCompleted) { EffectPlayCount = item.EffectPlayCount, Showcase=item.Showcase, ReturnedEquipmentManaCost=item.ReturnedEquipmentManaCost, DestroyedUnitCosts=item.DestroyedUnitCosts, FlowPlay=item.FlowPlay, ObservedDeckPlay=item.ObservedDeckPlay, ObservedPlayPermission=item.ObservedPlayPermission, EndAbility = item.EndAbility, BombRebuild = item.BombRebuild, DestroyDeckPlay = item.DestroyDeckPlay, DeckPlayPendingCard = item.DeckPlayPendingCard, DeckPlayConfirmationParent = item.DeckPlayConfirmationParent, DeckPlayReflexive = item.DeckPlayReflexive, DeckPlaySequence = item.DeckPlaySequence, NextUnitPlayGrant = item.NextUnitPlayGrant, TurnUnitPlayBoon = item.TurnUnitPlayBoon, TurnUnitPlayDraw = item.TurnUnitPlayDraw, ResolutionDamageChoice = item.ResolutionDamageChoice, StandbyObserver = item.StandbyObserver, PlayedFromStandby = item.PlayedFromStandby, PlayedFromHand = item.PlayedFromHand, MovementFollowUp = item.MovementFollowUp, SourceReplay = item.SourceReplay, SourceReplayDecisionCompleted = item.SourceReplayDecisionCompleted, PermanentPlayTargetsPending = item.PermanentPlayTargetsPending, EmpowerActivation = item.EmpowerActivation, TemporaryActivation = item.TemporaryActivation, BorrowedExhaust = item.BorrowedExhaust, SelfMovement = item.SelfMovement, TargetedPowerAbility = item.TargetedPowerAbility, DamageDistribution = item.DamageDistribution, AttachmentObserver = item.AttachmentObserver, Tempered = item.Tempered, LegendAttachment = item.LegendAttachment, LegendDuelMovement = item.LegendDuelMovement, LegendFieldEffect = item.LegendFieldEffect, LegendUnitKeyword = item.LegendUnitKeyword, LegendUnitEffect = item.LegendUnitEffect, LegendEquipmentReady = item.LegendEquipmentReady, LegendDiscardDraw = item.LegendDiscardDraw, AzirMovement = item.AzirMovement, NamedUnitSwap = item.NamedUnitSwap, Equip = item.Equip, TriggerCost = item.TriggerCost, TokenEntryPlan = item.TokenEntryPlan, CompletedRepeatExecutions = item.CompletedRepeatExecutions, ReflexiveCopy = item.ReflexiveCopy, CreatedTokenReady = item.CreatedTokenReady, SelfCopySource = item.SelfCopySource, PermanentPlaySource = item.PermanentPlaySource, UnitEntryContext = item.UnitEntryContext, UnitPlayMight = item.UnitPlayMight, SourcePlayDraw = item.SourcePlayDraw, SourceUnitTokens = item.SourceUnitTokens, ReadyObjectTrigger = item.ReadyObjectTrigger, SourceReadied = item.SourceReadied, UnitBattleWinDraw = item.UnitBattleWinDraw, LegendBattleWinDraw = item.LegendBattleWinDraw, KhazixBattleWin = item.KhazixBattleWin, DravenBattleWinScore = item.DravenBattleWinScore, DravenBattleDeathScore = item.DravenBattleDeathScore, DrawHandThreshold = item.DrawHandThreshold, ModeExecutions = item.ModeExecutions, CompletedModeExecutions = item.CompletedModeExecutions, HeldContext = item.HeldContext, RepeatExecutions = item.RepeatExecutions, MovementDestinations = item.MovementDestinations, TargetStackSources = item.TargetStackSources, CompletedHandExecutions = item.CompletedHandExecutions, CompletedDeckExecutions = item.CompletedDeckExecutions, DeckChoiceCompleted = item.DeckChoiceCompleted, InsightCompleted = item.InsightCompleted, InsightContext = item.InsightContext, SivirRuneRecycle = item.SivirRuneRecycle, ConquestToken = item.ConquestToken, ConquestFlow = item.ConquestFlow, ConquestSource = item.ConquestSource, SourceBoonMight = item.SourceBoonMight, DeathRevealContext = item.DeathRevealContext, HandDiscardObserver = item.HandDiscardObserver, DeathObserver = item.DeathObserver, MovementObserver = item.MovementObserver, FieldContext = item.FieldContext, LastBreathMight = item.LastBreathMight, LastBreathUnitCreation = item.LastBreathUnitCreation, LastBreathRuneCall = item.LastBreathRuneCall, LastBreathDraw = item.LastBreathDraw, LastBreathBattlefieldDamage = item.LastBreathBattlefieldDamage, DelayedEmpower = item.DelayedEmpower, DelayedControlLoss = item.DelayedControlLoss, EmpowerOtherObserver = item.EmpowerOtherObserver, OutsideHandPlayObserver = item.OutsideHandPlayObserver, HighCostPlayObserver = item.HighCostPlayObserver, DelayedDestruction = item.DelayedDestruction, DamageDestruction = item.DamageDestruction, GraveyardPlay = item.GraveyardPlay, MightySkill = item.MightySkill, BattlefieldConquestMight = item.BattlefieldConquestMight, BattlefieldConquestMill = item.BattlefieldConquestMill, BattlefieldConquest = item.BattlefieldConquest, UnitConquestReturn = item.UnitConquestReturn, BattlefieldConquestConsumeBoon = item.BattlefieldConquestConsumeBoon, BattlefieldConquestDiscardDraw = item.BattlefieldConquestDiscardDraw, BattlefieldConquestReadyEquipment = item.BattlefieldConquestReadyEquipment, LegendConquest = item.LegendConquest, UnitConquest = item.UnitConquest, ReflexiveDuel = item.ReflexiveDuel, BeginningRecycle = item.BeginningRecycle, BeginningRune = item.BeginningRune, BeginningDraw = item.BeginningDraw, EphemeralStart = item.EphemeralStart, BattlefieldStart = item.BattlefieldStart, LocationDamage = item.LocationDamage, SpellContext = item.SpellContext, RecastContext = item.RecastContext, AfterPlayRecycle = item.AfterPlayRecycle, RecycledUnit = item.RecycledUnit, PlayCost = item.PlayCost, DepartedTokenTargets = item.DepartedTokenTargets, EmpowerInteraction = item.EmpowerInteraction, RecycleMightActivation = item.RecycleMightActivation, SelfMightActivation = item.SelfMightActivation, LegendPlayCost = item.LegendPlayCost, UnitEventMovementBattlefield = item.UnitEventMovementBattlefield, TimingAlias = item.TimingAlias, UnitEvent = item.UnitEvent, SimpleActivation = item.SimpleActivation, NativeUnitActivation = item.NativeUnitActivation, SelfMoveSourceGeneration = item.SelfMoveSourceGeneration })

            .ToArray();
    }

    private static IReadOnlyList<TriggerQueueItemState> NormalizeTriggerQueue(IReadOnlyList<TriggerQueueItemState>? triggerQueue)
    {
        return (triggerQueue ?? [])
            .Where(item => !string.IsNullOrWhiteSpace(item.TriggerId))
            .Select(item => new TriggerQueueItemState(
                item.TriggerId,
                item.ControllerId,
                item.SourceObjectId,
                item.EffectKind,
                item.TriggeredByEventKind,
                item.TimingContext) { ControllerOrderConfirmed = item.ControllerOrderConfirmed, EnqueuedAtTick = item.EnqueuedAtTick, BeforeDeckSlotId = item.BeforeDeckSlotId, InstructionOrder = item.InstructionOrder, PermanentPlayStackItemId = item.PermanentPlayStackItemId, ObservedPermanent = item.ObservedPermanent, EndAbility = item.EndAbility, BombRebuild = item.BombRebuild, NextUnitPlayGrant = item.NextUnitPlayGrant, TurnUnitPlayBoon = item.TurnUnitPlayBoon, TurnUnitPlayDraw = item.TurnUnitPlayDraw, StandbyObserver = item.StandbyObserver, DamageDistribution = item.DamageDistribution, AttachmentObserver = item.AttachmentObserver, Tempered = item.Tempered, ReflexiveCopy = item.ReflexiveCopy, CreatedTokenReady = item.CreatedTokenReady, UnitEntryContext = item.UnitEntryContext, UnitPlayMight = item.UnitPlayMight, SourcePlayDraw = item.SourcePlayDraw, SourceUnitTokens = item.SourceUnitTokens, ReadyObjectTrigger = item.ReadyObjectTrigger, SourceReadied = item.SourceReadied, UnitBattleWinDraw = item.UnitBattleWinDraw, LegendBattleWinDraw = item.LegendBattleWinDraw, KhazixBattleWin = item.KhazixBattleWin, DravenBattleWinScore = item.DravenBattleWinScore, DravenBattleDeathScore = item.DravenBattleDeathScore, DrawHandThreshold = item.DrawHandThreshold, SourceCardNo = item.SourceCardNo, HeldContext = item.HeldContext, InsightContext = item.InsightContext, SivirRuneRecycle = item.SivirRuneRecycle, ConquestToken = item.ConquestToken, ConquestFlow = item.ConquestFlow, ConquestSource = item.ConquestSource, DeathRevealContext = item.DeathRevealContext, HandDiscardObserver = item.HandDiscardObserver, DeathObserver = item.DeathObserver, MovementObserver = item.MovementObserver, FieldContext = item.FieldContext, LastBreathMight = item.LastBreathMight, LastBreathUnitCreation = item.LastBreathUnitCreation, LastBreathRuneCall = item.LastBreathRuneCall, LastBreathDraw = item.LastBreathDraw, LastBreathBattlefieldDamage = item.LastBreathBattlefieldDamage, DelayedEmpower = item.DelayedEmpower, DelayedControlLoss = item.DelayedControlLoss, EmpowerOtherObserver = item.EmpowerOtherObserver, OutsideHandPlayObserver = item.OutsideHandPlayObserver, HighCostPlayObserver = item.HighCostPlayObserver, DelayedDestruction = item.DelayedDestruction, DamageDestruction = item.DamageDestruction, GraveyardPlay = item.GraveyardPlay, MightySkill = item.MightySkill, BattlefieldConquestMight = item.BattlefieldConquestMight, BattlefieldConquestMill = item.BattlefieldConquestMill, BattlefieldConquest = item.BattlefieldConquest, UnitConquestReturn = item.UnitConquestReturn, BattlefieldConquestConsumeBoon = item.BattlefieldConquestConsumeBoon, BattlefieldConquestDiscardDraw = item.BattlefieldConquestDiscardDraw, BattlefieldConquestReadyEquipment = item.BattlefieldConquestReadyEquipment, LegendConquest = item.LegendConquest, UnitConquest = item.UnitConquest, ReflexiveDuel = item.ReflexiveDuel, BeginningRecycle = item.BeginningRecycle, BeginningRune = item.BeginningRune, BeginningDraw = item.BeginningDraw, EphemeralStart = item.EphemeralStart, BattlefieldStart = item.BattlefieldStart, SpellContext = item.SpellContext, RecastContext = item.RecastContext, EmpowerInteraction = item.EmpowerInteraction, TimingAlias = item.TimingAlias, UnitEvent = item.UnitEvent })
            .ToArray();
    }

    private static PendingPaymentState? NormalizePendingPayment(PendingPaymentState? pendingPayment)
    {
        if (pendingPayment is null
            || string.IsNullOrWhiteSpace(pendingPayment.PaymentId)
            || string.IsNullOrWhiteSpace(pendingPayment.PaymentWindow)
            || string.IsNullOrWhiteSpace(pendingPayment.PlayerId))
        {
            return null;
        }

        return new PendingPaymentState(
            pendingPayment.PaymentId,
            pendingPayment.PaymentWindow,
            pendingPayment.PlayerId,
            pendingPayment.ManaCost,
            pendingPayment.PowerCost,
            pendingPayment.PowerCostByTrait,
            pendingPayment.LegalPaymentChoiceIds,
            pendingPayment.Reason,
            pendingPayment.PaymentResourceActionIds) { ResolvingStackItemId = pendingPayment.ResolvingStackItemId, ExperienceCost = pendingPayment.ExperienceCost };
    }

    private static PendingHandChoiceState? NormalizePendingHandChoice(PendingHandChoiceState? pendingHandChoice)
    {
        if (pendingHandChoice is null
            || string.IsNullOrWhiteSpace(pendingHandChoice.ChoiceId)
            || string.IsNullOrWhiteSpace(pendingHandChoice.ChoiceWindow)
            || string.IsNullOrWhiteSpace(pendingHandChoice.PlayerId)
            || pendingHandChoice.RequiredCount <= 0
            || pendingHandChoice.MaxCount < pendingHandChoice.RequiredCount
            || pendingHandChoice.LegalObjectIds.Count < pendingHandChoice.RequiredCount)
        {
            return null;
        }

        return new PendingHandChoiceState(
            pendingHandChoice.ChoiceId,
            pendingHandChoice.ChoiceWindow,
            pendingHandChoice.PlayerId,
            pendingHandChoice.RequiredCount,
            pendingHandChoice.MaxCount,
            pendingHandChoice.LegalObjectIds,
            pendingHandChoice.Reason,
            pendingHandChoice.SourceObjectId,
            pendingHandChoice.EffectKind,
            pendingHandChoice.DrawCount) { MovementObserver = pendingHandChoice.MovementObserver, LastBreathDraw = pendingHandChoice.LastBreathDraw, LegendDiscardDraw = pendingHandChoice.LegendDiscardDraw, StandbyObserver = pendingHandChoice.StandbyObserver, BattlefieldConquestDiscardDraw = pendingHandChoice.BattlefieldConquestDiscardDraw };
    }

    private static PendingCardChoiceState? NormalizePendingCardChoice(PendingCardChoiceState? pendingCardChoice)
    {
        if (pendingCardChoice is null
            || string.IsNullOrWhiteSpace(pendingCardChoice.ChoiceId)
            || string.IsNullOrWhiteSpace(pendingCardChoice.ChoiceWindow)
            || string.IsNullOrWhiteSpace(pendingCardChoice.PlayerId)
            || pendingCardChoice.RequiredCount < 0
            || pendingCardChoice.MaxCount < pendingCardChoice.RequiredCount
            || pendingCardChoice.LegalObjectIds.Count < pendingCardChoice.RequiredCount
            || pendingCardChoice.ContextObjectIds.Count == 0 && !CoreRuleEngine.IsEmptyRevealedHandChoice(pendingCardChoice))
        {
            return null;
        }

        return new PendingCardChoiceState(
            pendingCardChoice.ChoiceId,
            pendingCardChoice.ChoiceWindow,
            pendingCardChoice.PlayerId,
            pendingCardChoice.RequiredCount,
            pendingCardChoice.MaxCount,
            pendingCardChoice.LegalObjectIds,
            pendingCardChoice.ContextObjectIds,
            pendingCardChoice.Reason,
            pendingCardChoice.SourceObjectId,
            pendingCardChoice.EffectKind) { DeckContext = pendingCardChoice.DeckContext, HandContext = pendingCardChoice.HandContext, ResolvingStackItemId = pendingCardChoice.ResolvingStackItemId };
    }

    private static IReadOnlyList<BattlefieldResolutionState> NormalizeBattlefieldResolutions(
        IReadOnlyList<BattlefieldResolutionState>? battlefieldResolutions)
    {
        return (battlefieldResolutions ?? [])
            .Where(resolution => resolution is not null && !string.IsNullOrWhiteSpace(resolution.ResolutionId))
            .Select(resolution => new BattlefieldResolutionState(
                resolution.ResolutionId.Trim(),
                Math.Max(0, resolution.Tick),
                string.IsNullOrWhiteSpace(resolution.Kind) ? "UNKNOWN" : resolution.Kind.Trim(),
                string.IsNullOrWhiteSpace(resolution.Reason) ? "UNKNOWN" : resolution.Reason.Trim(),
                string.IsNullOrWhiteSpace(resolution.BattlefieldObjectId) ? string.Empty : resolution.BattlefieldObjectId.Trim(),
                NormalizeOptionalText(resolution.PlayerId),
                NormalizeOptionalText(resolution.PreviousControllerId),
                NormalizeOptionalText(resolution.ControllerId),
                NormalizeOptionalText(resolution.SourceObjectId),
                NormalizeOrderedTextList(resolution.ParticipantObjectIds),
                NormalizeOrderedTextList(resolution.RelatedEventKinds)) { PublicObjectBindings = resolution.PublicObjectBindings })
            .Where(resolution => !string.IsNullOrWhiteSpace(resolution.BattlefieldObjectId))
            .Take(12)
            .ToArray();
    }
}

public sealed partial record ResolutionResult(
    bool Accepted,
    string? ErrorMessage,
    MatchState State,
    IReadOnlyList<GameEvent> Events,
    IReadOnlyDictionary<string, SnapshotDto> Snapshots,
    IReadOnlyDictionary<string, ActionPromptDto> Prompts,
    string? ErrorCode = null)
{
    internal long? TimelineTick { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public ReceiptSummary? RestoredReceipt { get; init; }
    public sealed record ReceiptSummary(int SnapshotCount, int PromptCount, long? Step, string[] EventKinds);
    public long ServerTick => TimelineTick ?? State.Tick;
    public bool IsDuplicate { get; init; }
    public bool SuppressDuplicateReplay { get; init; }

    // Only this player may notice the command: they kept a card found by a private look, which nobody else knows of.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? OnlyFor { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<WsServerMessage> EventMessages { get; init; } = [];

    [System.Text.Json.Serialization.JsonIgnore]
    public RankedClockSample? CommittedRankedClock { get; init; }

    private const int BaseWinningScore = 8;
    private const string BattleDamageAssignmentLedgerPrefix = "BATTLE_DAMAGE_ASSIGNMENT_LEDGER:";

    internal static IReadOnlyList<IReadOnlyDictionary<string, object?>> OrderTriggerControllerBlockOrder(MatchState state)
        => CoreRuleEngine.TriggerInsertionControllerBlocks(state);

    internal static string OrderTriggerSummary(
        MatchState state,
        TriggerQueueItemState trigger,
        string viewerPlayerId)
    {
        if (TargetSelectionSummary(state, trigger.UnitEvent, viewerPlayerId) is { } targeted) return targeted;
        if (CoreRuleEngine.IsParsedUnitHeldContext(trigger.HeldContext)) return CoreRuleEngine.UnitHeldLabel(trigger.HeldContext!);
        if (trigger.UnitBattleWinDraw is { ExperienceCount: > 0 } experience) return $"赢得战斗：获得 {experience.ExperienceCount} 经验；双方响应后结算。";
        if (trigger.UnitBattleWinDraw is { GoldCount: > 0 } gold) return $"赢得战斗：打出 {gold.GoldCount} 个休眠的金币装备指示物；双方响应后结算。";
        if (trigger.HandDiscardObserver is not null || trigger.UnitBattleWinDraw is not null || trigger.LegendBattleWinDraw is not null) return "赢得战斗：抽一张牌；双方响应后结算。";
        if (trigger.KhazixBattleWin is not null) return "赢得战斗：获得1经验；双方响应后结算。";
        if (trigger.DrawHandThreshold is not null) return "抽牌且满足手牌阈值：弃置手牌、摧毁来源并令选定对手得分；双方响应后结算。";
        if (trigger.DravenBattleDeathScore is not null) return "战斗中被摧毁：选择一名对手获得1分；双方响应后结算。";
        if (trigger.DravenBattleWinScore is not null) return "本回合首次赢得战斗：获得1分；双方响应后结算。";
        if (IsHiddenTriggerSourceForViewer(state, trigger, viewerPlayerId))
        {
            return "隐藏来源触发";
        }

        if (trigger.SourceUnitTokens is { Timing: "HOLD" }) return "打出随从";
        if (trigger.HeldContext is { Kind: "EXPERIENCE", Amount: > 0 } heldExperience)
            return $"获得 {heldExperience.Amount} 经验";

        if (trigger.UnitConquestReturn is not null) return trigger.UnitConquestReturn.OriginZone == "GRAVEYARD"
            ? "征服：弃置手牌后取回废牌堆卡牌" : "征服：支付费用后返回手牌";
        if (trigger.ReflexiveDuel is not null) return "移动终点：选择另一名敌方单位互斗";
        if (trigger.ConquestFlow is not null) return "征服：本回合给予废牌堆法术流转";
        if (trigger.UnitConquest is not null) return "征服未受控制战场：战力伤害";
        if (trigger.BombRebuild is not null) return "回合结束：选择战场并重建炸弹";
        if (trigger.EndAbility is not null) return "结束步骤技能；双方响应后结算。";
        if (trigger.HandDiscardObserver is { } discard) return CoreRuleEngine.HandDiscardObserverLabel(discard);
        if (trigger.MovementObserver is { } movement) return CoreRuleEngine.MovementObserverLabel(movement);
        if (trigger.DamageDestruction is not null) return "受伤后摧毁原单位";
        if (trigger.GraveyardPlay is not null) return "支付费用，从废牌堆打出原卡牌";
        if (trigger.DelayedEmpower is { } delayedEmpower) return CoreRuleEngine.DelayedEmpowerLabel(delayedEmpower);
        if (trigger.DelayedControlLoss is not null) return "回合结束：失去控制权，然后召回";
        if (trigger.EmpowerOtherObserver is not null) return trigger.EffectKind == CoreRuleEngine.OwnedBanishEmpowerEffect
            ? "放逐自己的卡牌：强化来源" : "其他物体被强化：强化来源";
        if (trigger.OutsideHandPlayObserver is not null) return trigger.EffectKind == CoreRuleEngine.OpponentTurnPlayTokenEffect
            ? "对手回合打出卡牌：打出随从" : trigger.EffectKind == CoreRuleEngine.CardPlayDrawEffect
                ? "打出卡牌：抽牌" : "从手牌以外打出卡牌：强化来源";
        if (trigger.StandbyObserver?.Draw is not null) return "从背面打出卡牌：抽一张牌，对手回合再弃置一张手牌";
        if (trigger.StandbyObserver?.Unit is not null) return trigger.EffectKind == CoreRuleEngine.StandbyHiddenReadyEffect
            ? "背面放置卡牌：让来源单位活跃" : trigger.EffectKind == CoreRuleEngine.StandbyPlayedEquipmentTokenEffect
                ? "从背面打出卡牌：打出休眠装备指示物" : "从背面打出卡牌：对敌方单位造成伤害";
        if (trigger.HighCostPlayObserver is { } highCost) return CoreRuleEngine.HighCostPlayLabel(highCost.CardNo).Name;
        if (trigger.ConquestSource is not null) return "征服效果：获得分数";
        if (trigger.FieldContext?.Kind == CoreRuleEngine.StunReadyPowerKind) return "眩晕敌方单位：活跃来源并获得战力";
        if (trigger.FieldContext?.Kind == CoreRuleEngine.StunBoonKind) return "眩晕敌方单位：给予友方单位增益";
        if (trigger.FieldContext?.Kind == CoreRuleEngine.StunMoveSourceKind) return "眩晕战场敌方单位：可移动来源到该处";
        if (trigger.DelayedDestruction is { } delayed) return "延迟摧毁：" + CoreRuleEngine.DelayedDestructionRewardLabel(delayed);
        if (trigger.SourceReadied is not null) return "活跃后选择本回合关键词。";
        if (trigger.ReadyObjectTrigger is not null) return "活跃除来源之外的一个休眠物体。";
        if (trigger.DeathObserver is { } death) return CoreRuleEngine.DeathObserverLabel(death);
        var sourceCardNo = trigger.SourceCardNo ?? trigger.HeldContext?.CardNo
            ?? (state.CardObjects.TryGetValue(trigger.SourceObjectId, out var source) ? source.CardNo : null);
        return OfficialCardSourceIdentityGroups.KnownDisplayName(sourceCardNo) ?? "未知卡牌";
    }

    internal static string OrderTriggerVisibleText(
        MatchState state,
        TriggerQueueItemState trigger,
        string viewerPlayerId)
    {
        if (TargetSelectionSummary(state, trigger.UnitEvent, viewerPlayerId) is { } targeted)
            return $"可横置来源并支付所示符能；双方响应后，{targeted}。";
        if (trigger.StandbyObserver?.Unit is not null) return trigger.EffectKind == CoreRuleEngine.StandbyHiddenReadyEffect
            ? "背面放置行动已完成；双方响应后，让原来源单位活跃。"
            : trigger.EffectKind == CoreRuleEngine.StandbyPlayedEquipmentTokenEffect
                ? "背面打出行动已完成；双方响应后，打出休眠装备指示物。"
                : "选择敌方单位并支付适用的法盾费用；双方响应后造成伤害。";
        if (trigger.StandbyObserver is { Draw: null }) return trigger.EffectKind == CoreRuleEngine.StandbyHiddenTokenEffect
            ? "藏匿卡牌后创建指示物；双方响应后结算。"
            : "从背面打出卡牌后，活跃原来源并给予战力；双方响应后结算。";
        if (CoreRuleEngine.IsParsedUnitHeldContext(trigger.HeldContext)) return CoreRuleEngine.UnitHeldLabel(trigger.HeldContext!);
        if (trigger.UnitBattleWinDraw is { ExperienceCount: > 0 } experience) return $"赢得战斗：获得 {experience.ExperienceCount} 经验；双方响应后结算。";
        if (trigger.UnitBattleWinDraw is { GoldCount: > 0 } gold) return $"赢得战斗：打出 {gold.GoldCount} 个休眠的金币装备指示物；双方响应后结算。";
        if (trigger.HandDiscardObserver is not null || trigger.UnitBattleWinDraw is not null || trigger.LegendBattleWinDraw is not null) return "赢得战斗：抽一张牌；双方响应后结算。";
        if (trigger.KhazixBattleWin is not null) return "赢得战斗：获得1经验；双方响应后结算。";
        if (trigger.DrawHandThreshold is not null) return "抽牌且满足手牌阈值：弃置手牌、摧毁来源并令选定对手得分；双方响应后结算。";
        if (trigger.DravenBattleDeathScore is not null) return "战斗中被摧毁：选择一名对手获得1分；双方响应后结算。";
        if (trigger.DravenBattleWinScore is not null) return "本回合首次赢得战斗：获得1分；双方响应后结算。";
        if (IsHiddenTriggerSourceForViewer(state, trigger, viewerPlayerId))
        {
            return "对手隐藏来源的触发能力";
        }

        if (trigger.UnitConquestReturn is not null) return trigger.UnitConquestReturn.OriginZone == "GRAVEYARD"
            ? "征服后可弃置一张手牌；双方响应后，将原废牌堆卡牌返回手牌。"
            : "征服后可支付费用；双方响应后返回手牌。";
        if (trigger.BombRebuild is not null) return "回合结束选择一处公开战场；双方响应后在那里重建炸弹。";
        if (trigger.EndAbility is not null) return "结束步骤技能；双方响应后结算。";
        if (trigger.HandDiscardObserver is { } discard) return CoreRuleEngine.HandDiscardObserverLabel(discard) + "；双方响应后结算。";
        if (trigger.MovementObserver is { } movement) return CoreRuleEngine.MovementObserverLabel(movement) + "；双方响应后结算。";
        if (trigger.DamageDestruction is not null) return "原单位已受到伤害；双方可以响应，结算时摧毁其原实例。";
        if (trigger.GraveyardPlay is not null) return "使用法术摧毁单位后，可选择支付基础费用确认；双方响应后，从废牌堆打出原卡牌。";
        if (trigger.DelayedEmpower is not null) return "双方响应后，对此前绑定的同一代单位执行强化状态操作。";
        if (trigger.DelayedControlLoss is not null) return "双方响应后，结束本次取得控制权的效果，再将该单位召回当前控制者的基地。";
        if (trigger.EmpowerOtherObserver is not null) return trigger.EffectKind == CoreRuleEngine.OwnedBanishEmpowerEffect
            ? "你放逐了属于自己的卡牌；双方响应后强化来源。" : "其他物体被你强化；双方响应后强化来源。";
        if (trigger.OutsideHandPlayObserver is not null) return trigger.EffectKind == CoreRuleEngine.OpponentTurnPlayTokenEffect
            ? "对手回合打出卡牌；双方响应后打出随从。" : trigger.EffectKind == CoreRuleEngine.CardPlayDrawEffect
                ? "你成功打出卡牌；双方响应后抽牌。" : "从手牌以外打出卡牌；双方响应后强化来源。";
        if (trigger.StandbyObserver?.Draw is not null) return "双方响应后抽一张牌；如果不是你的回合，则再弃置一张手牌。";
        if (trigger.HighCostPlayObserver is { } highCost) return CoreRuleEngine.HighCostPlayLabel(highCost.CardNo).Detail;
        if (trigger.ConquestSource is not null) return "双方响应后获得分数。";
        if (trigger.FieldContext?.Kind == CoreRuleEngine.StunReadyPowerKind) return "眩晕敌方单位；双方响应后活跃来源并给予战力。";
        if (trigger.FieldContext?.Kind == CoreRuleEngine.StunBoonKind) return "眩晕敌方单位；选择友方单位，双方响应后给予增益。";
        if (trigger.FieldContext?.Kind == CoreRuleEngine.StunMoveSourceKind) return "确认是否移动来源；双方响应后，移动到本次眩晕发生的战场。";
        if (trigger.FieldContext?.Kind == "RECYCLE_BOON") return "回收卡牌后选择友方单位，双方响应后给予增益。";
        if (trigger.DelayedDestruction is { } delayed) return "目标在本回合被摧毁；双方响应后" + CoreRuleEngine.DelayedDestructionRewardLabel(delayed) + "。";
        if (trigger.SourceReadied is not null) return "活跃后选择本回合关键词。";
        if (trigger.ReadyObjectTrigger is not null) return "活跃除来源之外的一个休眠物体。";
        if (trigger.DeathObserver is { } death) return CoreRuleEngine.DeathObserverLabel(death) + "；记录死亡时的控制者，双方响应后结算。";
        if (trigger.SourceUnitTokens is not null) return "打出单位指示物，双方响应后结算。";
        if (trigger.UnitEvent is not null) return "已捕获的单位事件技能；双方响应后结算。";
        var source = OrderTriggerSourceObjectIdForViewer(state, trigger, viewerPlayerId);
        if (source == "HIDDEN" || string.IsNullOrWhiteSpace(source)) source = "未知来源";
        var eventKind = string.IsNullOrWhiteSpace(trigger.TriggeredByEventKind)
            ? "触发事件"
            : trigger.TriggeredByEventKind;
        return $"{source} 的触发能力，来源事件：{eventKind}";
    }

    private static string OrderTriggerSourceObjectIdForViewer(
        MatchState state,
        TriggerQueueItemState trigger,
        string viewerPlayerId)
    {
        if (trigger.DamageDestruction is not null || trigger.GraveyardPlay is not null
            || trigger.DelayedDestruction is not null || trigger.TurnUnitPlayBoon is not null || trigger.TurnUnitPlayDraw is not null
            || trigger.ReflexiveCopy is not null || trigger.CreatedTokenReady is not null
            || CoreRuleEngine.IsPredictEntry(trigger.InsightContext)
            || trigger.UnitEntryContext is not null || trigger.LastBreathMight is not null || trigger.PermanentPlayStackItemId is not null
            || trigger.UnitConquestReturn is not null || trigger.FieldContext is not null)
            return VisiblePublicSkillSourceObjectIdForViewer(state, trigger.SourceObjectId, viewerPlayerId);
        if (trigger.TimingAlias is not null || trigger.UnitEvent is not null || trigger.HeldContext?.Kind == CoreRuleEngine.LinkedExileHeldKind
            || trigger.StandbyObserver is not null || CoreRuleEngine.IsParsedUnitHeldContext(trigger.HeldContext)
            || trigger.HeldContext?.Kind == CoreRuleEngine.DeploymentHeldKind)
            return VisibleObjectIdForViewer(state, trigger.SourceObjectId, viewerPlayerId);
        if (trigger.BombRebuild is not null || trigger.EndAbility is not null || trigger.InsightContext is { Kind: "EXHAUSTED" } || trigger.UnitConquestReturn is not null || trigger.ConquestToken is not null || trigger.SourceUnitTokens is not null || trigger.ReadyObjectTrigger is not null || trigger.SourceReadied is not null || trigger.BeginningRune is not null || trigger.LastBreathUnitCreation is not null || trigger.LastBreathRuneCall is not null || trigger.LastBreathDraw is not null || trigger.LastBreathBattlefieldDamage is not null || trigger.DelayedControlLoss is not null || trigger.DelayedEmpower is not null || trigger.EmpowerOtherObserver is not null || trigger.OutsideHandPlayObserver is not null || trigger.HighCostPlayObserver is not null || trigger.ConquestSource is not null || trigger.DeathObserver is not null || trigger.MovementObserver is not null || trigger.Tempered is not null || trigger.HandDiscardObserver is not null || trigger.UnitBattleWinDraw is not null || trigger.LegendBattleWinDraw is not null || trigger.KhazixBattleWin is not null || trigger.DravenBattleWinScore is not null || trigger.DravenBattleDeathScore is not null || trigger.DrawHandThreshold is not null)
            return VisibleObjectIdForViewer(state, trigger.SourceObjectId, viewerPlayerId);
        return IsHiddenTriggerSourceForViewer(state, trigger, viewerPlayerId)
            ? "HIDDEN"
            : trigger.SourceObjectId;
    }

    private static string OrderTriggerEffectKindForViewer(
        MatchState state,
        TriggerQueueItemState trigger,
        string viewerPlayerId)
    {
        return IsHiddenTriggerSourceForViewer(state, trigger, viewerPlayerId)
            ? "HIDDEN"
            : trigger.EffectKind;
    }

    private static bool IsHiddenTriggerSourceForViewer(
        MatchState state,
        TriggerQueueItemState trigger,
        string viewerPlayerId)
    {
        if (trigger.TimingAlias is not null || trigger.StandbyObserver is not null) return false;
        if (trigger.TurnUnitPlayBoon is not null || trigger.TurnUnitPlayDraw is not null) return false;
        if (CoreRuleEngine.IsPredictEntry(trigger.InsightContext)) return false;
        if (trigger.UnitEntryContext is not null || trigger.LastBreathMight is not null || trigger.PermanentPlayStackItemId is not null) return false;
        if (trigger.HeldContext?.Kind == CoreRuleEngine.DeploymentHeldKind) return false;
        return !CoreRuleEngine.IsParsedUnitHeldContext(trigger.HeldContext) && trigger.EndAbility is null && trigger.BombRebuild is null && trigger.UnitEvent is null && trigger.UnitConquestReturn is null && trigger.ConquestToken is null && trigger.EmpowerInteraction is null && trigger.DamageDestruction is null && trigger.GraveyardPlay is null && trigger.LastBreathUnitCreation is null && trigger.LastBreathRuneCall is null && trigger.LastBreathDraw is null && trigger.LastBreathBattlefieldDamage is null && trigger.DelayedControlLoss is null && trigger.DelayedEmpower is null && trigger.EmpowerOtherObserver is null && trigger.OutsideHandPlayObserver is null && trigger.HighCostPlayObserver is null && trigger.ConquestSource is null && trigger.DelayedDestruction is null && trigger.ReflexiveDuel is null && trigger.UnitConquest is null && trigger.HandDiscardObserver is null && trigger.MovementObserver is null && trigger.DeathObserver is null && !string.IsNullOrWhiteSpace(trigger.SourceObjectId)
            && IsHiddenBattlefieldStandbyForViewer(state, trigger.SourceObjectId, viewerPlayerId);
    }

    internal static bool HasOpenBattleDamageAssignmentWindow(MatchState state)
        => HasPendingBattleDamageAssignment(state)
            && !CoreRuleEngine.IsChainUnfinished(state)
            && !HasOpenOrderTriggersWindow(state);

    // Saved snapshots retain the allocation details while a higher-priority question owns the prompt.
    internal static bool HasPendingBattleDamageAssignment(MatchState state)
    {
        var battle = state.BattleState;
        return string.Equals(state.Status, MatchStatuses.InProgress, StringComparison.Ordinal)
            && state.PendingBattleResult is null
            && !CoreRuleEngine.IsBattleAwaitingCombatStart(state)
            && CoreRuleEngine.IsBattlefieldTaskPhase(state)
            && string.Equals(state.TimingState, TimingStates.NeutralOpen, StringComparison.Ordinal)
            && state.PendingPayment is null
            && state.PendingHandChoice is null
            && state.PendingCardChoice is null
            && state.StackItems.Count == 0
            && battle.IsActive
            && !string.IsNullOrWhiteSpace(battle.BattleId)
            && !string.IsNullOrWhiteSpace(battle.BattlefieldObjectId)
            && battle.AttackerObjectIds.Count > 0
            && battle.DefenderObjectIds.Count > 0
            && !string.IsNullOrWhiteSpace(BattleDamageAssigningPlayerId(state));
    }

    private static IReadOnlyList<string> OrderedBattleDamageTargetObjectIds(
        MatchState state,
        IReadOnlyList<string> objectIds)
    {
        return objectIds
            .Select((objectId, index) => new
            {
                ObjectId = objectId,
                Index = index,
                Priority = CoreRuleEngine.CombatDamageTargetPriorityFor(state, objectId)
            })
            .OrderBy(item => state.CardObjects.TryGetValue(item.ObjectId, out var card) && DamageImmunityRules.CannotTakeDamage(state, card) ? 0 : 1)
            .ThenBy(item => item.Priority)
            .ThenBy(item => item.Index)
            .Select(item => item.ObjectId)
            .ToArray();
    }

    private static bool SourceObjectControlledByPlayerOrLegacyOwned(CardObjectState cardObject, string playerId)
    {
        return CardControlRules.IsControlledByPlayerOrLegacyOwned(cardObject, playerId);
    }

    internal static Dictionary<string, object?> BuildStackItemSnapshotView(
        MatchState state,
        StackItemState item,
        string viewerPlayerId)
    {
        var hiddenSource = IsHiddenStackSourceForViewer(state, item, viewerPlayerId);
        // 场上触发的原技能和复制技能都保留牌面，但来源换区后的编号按当前视角显示（128.2）。
        var sourceId = item.AzirMovement is not null || item.DamageDestruction is not null || item.GraveyardPlay is not null
            || item.DelayedDestruction is not null || item.TurnUnitPlayBoon is not null || item.TurnUnitPlayDraw is not null
            || item.ReflexiveCopy is not null || item.CreatedTokenReady is not null
            || CoreRuleEngine.IsPredictEntry(item.InsightContext)
            || item.UnitEntryContext is not null || item.LastBreathMight is not null
            || item.UnitConquestReturn is not null || item.FieldContext is not null
            ? VisiblePublicSkillSourceObjectIdForViewer(state, item.SourceObjectId, viewerPlayerId)
            : hiddenSource ? "HIDDEN" : item.SimpleActivation is not null || item.TimingAlias is not null || item.UnitEvent is not null || item.StandbyObserver is not null || CoreRuleEngine.IsParsedUnitHeldContext(item.HeldContext) || item.TargetedPowerAbility is not null || item.NativeUnitActivation is not null || item.BombRebuild is not null || item.EndAbility is not null || item.InsightContext is { Kind: "EXHAUSTED" } || item.UnitConquestReturn is not null || item.UnitBattleWinDraw is not null || item.LegendBattleWinDraw is not null || item.KhazixBattleWin is not null || item.DravenBattleWinScore is not null || item.DravenBattleDeathScore is not null || item.DrawHandThreshold is not null || item.Tempered is not null
            || item.ConquestToken is not null || item.RecastContext is not null || item.SourceUnitTokens is not null || item.NamedUnitSwap is not null || item.ReadyObjectTrigger is not null || item.SourceReadied is not null || item.BeginningRune is not null || item.LastBreathUnitCreation is not null || item.LastBreathRuneCall is not null || item.LastBreathDraw is not null || item.LastBreathBattlefieldDamage is not null || item.DelayedControlLoss is not null || item.DelayedEmpower is not null || item.EmpowerOtherObserver is not null || item.OutsideHandPlayObserver is not null || item.HighCostPlayObserver is not null || item.SourceBoonMight is not null || item.ConquestSource is not null || item.TemporaryActivation is not null || item.BorrowedExhaust is not null || item.SelfMovement is not null || item.EmpowerActivation is not null || item.SelfMightActivation is not null || item.RecycleMightActivation is not null || item.MightySkill is not null || item.HandDiscardObserver is not null || item.DeathObserver is not null || item.MovementObserver is not null
            || item.SourceConfirmed && !CoreRuleEngine.HasHistoricalPublicDamageSource(state, item)
            ? VisibleObjectIdForViewer(state, item.SourceObjectId, viewerPlayerId) : item.SourceObjectId;
        var view = new Dictionary<string, object?>
        {
            ["stackItemId"] = item.StackItemId,
            ["controllerId"] = item.ControllerId,
            ["sourceObjectId"] = sourceId,
            ["sourceVisibility"] = sourceId == "HIDDEN" ? "HIDDEN" : "VISIBLE",
            ["effectKind"] = hiddenSource ? "HIDDEN" : item.EffectKind,
            ["cardNo"] = hiddenSource ? "HIDDEN" : item.CardNo,
            ["targetObjectIds"] = VisibleObjectIdsForViewer(state, item.TargetObjectIds, viewerPlayerId),
            ["targetValidity"] = CurrentTargetValidityForViewer(state, item, viewerPlayerId),
            ["damageAmount"] = item.DamageAmount
        };
        if (item.HeldContext?.Kind == CoreRuleEngine.LinkedExileHeldKind) {
            view["sourceObjectId"] = VisibleObjectIdForViewer(state, item.SourceObjectId, viewerPlayerId);
            view["sourceVisibility"] = Equals(view["sourceObjectId"], "HIDDEN") ? "HIDDEN" : "VISIBLE";
            view["abilityLabel"] = "据守：摧毁来源，打出关联放逐卡牌";
        }
        if (item.HeldContext?.Kind == CoreRuleEngine.DeploymentHeldKind)
        {
            view["sourceObjectId"] = VisibleObjectIdForViewer(state, item.SourceObjectId, viewerPlayerId);
            view["sourceVisibility"] = Equals(view["sourceObjectId"], "HIDDEN") ? "HIDDEN" : "VISIBLE";
            view["abilityLabel"] = "部署：对手据守时摧毁此牌";
        }
        if (item.ModeExecutions is { } modes && !hiddenSource)
        {
            view["completedModeExecutions"] = item.CompletedModeExecutions;
            view["modeExecutions"] = modes.Select((mode, index) => new Dictionary<string, object?> {
                ["index"] = index, ["mode"] = mode.Mode, ["effectKind"] = mode.Execution.EffectKind,
                ["targetObjectIds"] = VisibleObjectIdsForViewer(state, mode.Execution.TargetObjectIds, viewerPlayerId),
                ["targetValidity"] = CurrentTargetValidityForViewer(state, item with
                {
                    EffectKind = mode.Execution.EffectKind,
                    TargetObjectIds = mode.Execution.TargetObjectIds,
                    TargetGenerations = mode.Execution.TargetGenerations,
                    ModeExecutions = null,
                    RepeatExecutions = null
                }, viewerPlayerId)
            }).ToArray();
        }
        if (item.RepeatExecutions is { } executions && !hiddenSource)
            view["repeatExecutions"] = executions.Select((execution, index) =>
            {
                var row = new Dictionary<string, object?> {
                    ["index"] = index, ["effectKind"] = execution.EffectKind,
                    ["targetObjectIds"] = VisibleObjectIdsForViewer(state, execution.TargetObjectIds, viewerPlayerId),
                    ["targetValidity"] = CurrentTargetValidityForViewer(state, item with
                    {
                        EffectKind = execution.EffectKind,
                        TargetObjectIds = execution.TargetObjectIds,
                        TargetGenerations = execution.TargetGenerations,
                        ModeExecutions = null,
                        RepeatExecutions = null
                    }, viewerPlayerId),
                    ["movementDestinations"] = execution.MovementDestinations, ["destination"] = execution.Destination };
                if (execution.MovementDeclarationPlayerId is not null)
                    row["movementDeclarationPlayerId"] = execution.MovementDeclarationPlayerId;
                return row;
            }).ToArray();
        if (item.UnitBattleWinDraw is { ExperienceCount: > 0 } experience)
            view["abilityLabel"] = $"赢得战斗：获得 {experience.ExperienceCount} 经验；双方响应后结算。";
        if (!hiddenSource && item.HandDiscardObserver is { } discard) {
            view["handDiscardObserver"] = CoreRuleEngine.PublicHandDiscardObserver(discard);
            view["abilityLabel"] = CoreRuleEngine.HandDiscardObserverLabel(discard);
        }
        if (item.LastBreathMight is not null) view["lastBreathMight"] = item.LastBreathMight.Might;
        if (!hiddenSource && item.InsightContext is { Kind: "LAST_BREATH" } lastBreathInsight) view["lastBreathInsight"] = CoreRuleEngine.PublicInsightContext(lastBreathInsight);
        if (!hiddenSource && item.InsightContext is { Kind: "DUEL" } duelInsight) view["duelInsight"] = duelInsight;
        if (!hiddenSource && item.InsightContext is { Kind: "EMPOWERED" } empoweredInsight) view["empoweredInsight"] = empoweredInsight;
        if (!hiddenSource && item.InsightContext is { Kind: "HELD" } heldInsight) view["heldInsight"] = heldInsight;
        if (!hiddenSource && item.InsightContext is { Kind: "EXHAUSTED" } exhaustedInsight) view["exhaustedInsight"] = exhaustedInsight;
        if (TargetSelectionSubjectObjects(state, item.UnitEvent, viewerPlayerId) is { } subjects)
        {
            view["referencedObjectIds"] = subjects;
            view["abilityLabel"] = TargetSelectionSummary(state, item.UnitEvent, viewerPlayerId);
        }
        if (item.TemporaryActivation is { } temporary) {
            view["grantedAbilityId"] = CoreRuleEngine.TemporaryActivationId(temporary.Grant);
            view["abilityLabel"] = "本回合获得的活跃技能";
        }
        if (!hiddenSource && item.DelayedDestruction is not null) view["delayedDestruction"] = PublicDelayedDestruction(state, item.DelayedDestruction, viewerPlayerId);
        if (!hiddenSource && item.DamageDestruction is not null) view["damageDestruction"] = PublicDamageDestruction(state, item.DamageDestruction, viewerPlayerId);
        if (!hiddenSource && item.GraveyardPlay is not null) view["graveyardPlay"] = PublicGraveyardPlay(state, item.GraveyardPlay, viewerPlayerId);
        if (!hiddenSource && item.SourceReplay is not null) view["sourceReplay"] = item.SourceReplay;
        if (!hiddenSource && item.ResolutionDamageChoice is not null) view["resolutionDamageChoice"] = item.ResolutionDamageChoice;
        if (!hiddenSource && item.NextUnitPlayGrant is not null) view["nextUnitPlayGrant"] = item.NextUnitPlayGrant;
        if (!hiddenSource && item.TurnUnitPlayBoon is not null)
            view["turnUnitPlayBoon"] = PublicTurnUnitPlayBoonContext(state, item.TurnUnitPlayBoon, viewerPlayerId);
        if (!hiddenSource && item.TurnUnitPlayDraw is not null)
            view["turnUnitPlayDraw"] = PublicTurnUnitPlayBoonContext(state, item.TurnUnitPlayDraw, viewerPlayerId);
        if (!hiddenSource && item.FlowPlay is not null) view["playedWithFlow"] = true;
        if (!hiddenSource && item.DeckPlayPendingCard is not null) view["deckPlayPendingCard"] = item.DeckPlayPendingCard;
        if (item.DeckPlayReflexive is { } deckReflexive) {
            // The captured card may since have entered a private zone. Keep the
            // binding in authoritative state, never in the public stack view.
            view["deckPlayReflexive"] = new DeckPlayReflexiveView(deckReflexive.ExecutionIndex, deckReflexive.Confirmed);
            view["abilityLabel"] = "内嵌强化";
        }
        if (!hiddenSource && item.BattlefieldConquestMight is not null)
            view["battlefieldConquestMight"] = CoreRuleEngine.PublicBattlefieldConquestMight(item.BattlefieldConquestMight);
        if (!hiddenSource && item.BattlefieldConquest is not null)
            view["abilityLabel"] = item.EffectKind switch
            {
                TriggerKinds.BattlefieldConquerRecycleRune => "征服：回收一枚你的符文",
                TriggerKinds.BattlefieldConquerPayReadyLegend => "征服时支付法力，让你的传奇变为活跃",
                _ => "征服：按控制的其他战场抽牌"
            };
        if (!hiddenSource && item.BattlefieldConquestMill is not null) view["battlefieldConquestMill"] = CoreRuleEngine.PublicBattlefieldConquestMill(item.BattlefieldConquestMill);
        if (!hiddenSource && item.BattlefieldConquestDiscardDraw is not null) view["battlefieldConquestDiscardDraw"] = CoreRuleEngine.PublicBattlefieldConquestDiscardDraw(item.BattlefieldConquestDiscardDraw);
        if (!hiddenSource && item.BattlefieldConquestReadyEquipment is not null) view["battlefieldConquestReadyEquipment"] = CoreRuleEngine.PublicBattlefieldConquestReadyEquipment(item.BattlefieldConquestReadyEquipment);
        if (!hiddenSource && item.BattlefieldConquestConsumeBoon is not null) view["battlefieldConquestConsumeBoon"] = CoreRuleEngine.PublicBattlefieldConquestConsumeBoon(item.BattlefieldConquestConsumeBoon);
        if (!hiddenSource && item.MightySkill is not null) view["mightySkill"] = CoreRuleEngine.PublicMightySkill(item.MightySkill);
        if (!hiddenSource && item.MovementDestinations is { } moves)
            view["movementDestinations"] = moves.ToArray();
        if (!hiddenSource && item.HeldContext is { } held && (held.Kind switch {
            "LEBLANC_DISCARD" => "映像创建", "VEX" => "据守抽牌", "RENATA" => "据守创建金币",
            "PAY_POWER_SCORE" => "据守额外得分", "BOON" => "据守增益", "MOVE_BASE" => "据守移回基地", "RETURN_PERMANENT" => "据守返回手牌", "RETURN_HERO" => "据守返回选定英雄", "CHANNEL_OPTIONAL" => "据守召出符文", "IVERN" => "替换为草丛", "BRUSH_RETURN" => "换回原战场", _ => null }) is { } heldLabel) view["abilityLabel"] = heldLabel;
        if (!hiddenSource && item.ReflexiveDuel is not null) view["abilityLabel"] = "移动終点的单位互斗";
        if (!hiddenSource && item.ConquestFlow is not null) view["abilityLabel"] = "征服：本回合给予废牌堆法术流转";
        if (!hiddenSource && item.UnitConquest is not null) view["abilityLabel"] = "征服未受控制战场：战力伤害";
        if (!hiddenSource && item.UnitConquestReturn is not null) view["abilityLabel"] = item.UnitConquestReturn.OriginZone == "GRAVEYARD"
            ? "征服：弃置手牌后取回废牌堆卡牌" : "征服：支付费用后返回手牌";
        if (!hiddenSource && item.BattlefieldConquestDiscardDraw is not null)
            view["abilityLabel"] = item.EffectKind == TriggerKinds.BattlefieldConquerDiscardCallRune
                ? "征服：弃一张手牌，召出一枚休眠符文"
                : "征服：弃一张牌，然后抽一张牌";
        if (!hiddenSource && item.BattlefieldConquestReadyEquipment is not null) view["abilityLabel"] = "征服：活跃友方装备";
        if (!hiddenSource && item.BattlefieldConquestConsumeBoon is not null) view["abilityLabel"] = "征服：消耗增益后抽牌";
        if (!hiddenSource && item.LegendConquest is { } conquest) view["abilityLabel"] = conquest.Kind == "EXHAUST_DECK_PLAY" ? "征服展示并打出" : conquest.Kind == "EXHAUST_READY_UNIT" ? "征服活跃单位" : conquest.Kind == CoreRuleEngine.LegendConquestDrawKind ? "征服条件抽牌" : "征服活跃传奇";
        if (!hiddenSource && item.MovementObserver is { } movement) view["abilityLabel"] = CoreRuleEngine.MovementObserverLabel(movement);
        if (!hiddenSource && item.DelayedDestruction is { } delayed) view["abilityLabel"] = "延迟摧毁：" + CoreRuleEngine.DelayedDestructionRewardLabel(delayed);
        if (!hiddenSource && item.DamageDestruction is not null) view["abilityLabel"] = "受伤后摧毁原单位";
        if (!hiddenSource && item.GraveyardPlay is not null) view["abilityLabel"] = "支付费用，从废牌堆打出原卡牌";
        if (!hiddenSource && item.DeathObserver is { } death) view["abilityLabel"] = CoreRuleEngine.DeathObserverLabel(death);
        if (!hiddenSource && item.CreatedTokenReady is not null) view["abilityLabel"] = "内嵌活跃";
        if (!hiddenSource && item.ReflexiveCopy is not null) view["abilityLabel"] = "内嵌复制";
        if (!hiddenSource && item.UnitEntryContext is not null) view["abilityLabel"] = "进场眩晕与移动限制";
        if (!hiddenSource && item.UnitPlayMight is not null) view["abilityLabel"] = "打出单位：本回合战力 +1";
        if (!hiddenSource && state.TriggerQueue.Any(t => t.PermanentPlayStackItemId == item.StackItemId)) view["awaitingTriggerOrder"] = true;
        if (!hiddenSource && item.UnitEvent is not null) view["abilityLabel"] = "单位事件触发技能";
        if (!hiddenSource && item.ReadyObjectTrigger is not null) view["abilityLabel"] = "活跃其他物体";
        if (!hiddenSource && item.SourceReadied is { } readied) { view["abilityLabel"] = "活跃后获得关键词"; if (readied.Mode is { } mode) view["mode"] = mode; }
        if (!hiddenSource && item.SourcePlayDraw is not null) view["abilityLabel"] = "其他装备条件抽牌";
        if (!hiddenSource && item.SourceUnitTokens is not null) view["abilityLabel"] = "打出单位指示物";
        if (!hiddenSource && CoreRuleEngine.LegendUnitTokenLabel(item.EffectKind) is { } legendLabel) view["abilityLabel"] = legendLabel;
        if (!hiddenSource && item.DamageDistribution is not null) {
            view["damageDistribution"] = item.DamageDistribution;
            view["abilityLabel"] = "进攻分摊伤害";
        }
        if (!hiddenSource && item.LocationDamage is not null) {
            view["locationDamage"] = item.LocationDamage;
            view["abilityLabel"] = "每个位置至多一名敌方单位受到伤害";
        }
        if (!hiddenSource && item.AttachmentObserver is { } attachment) {
            view["abilityLabel"] = CoreRuleEngine.AttachmentObserverLabel(attachment);
            if (attachment.Mode is not null) view["mode"] = attachment.Mode;
        }
        if (!hiddenSource && item.Tempered is not null) view["abilityLabel"] = "百炼：双方响应后支付装配费用并贴附武装";
        if (!hiddenSource && item.LegendAttachment is not null) view["abilityLabel"] = "传奇技能：双方响应后贴附武装";
        if (!hiddenSource && item.LegendFieldEffect is not null)
            view["abilityLabel"] = CoreRuleEngine.LegendFieldEffectLabel(item.EffectKind);
        if (!hiddenSource && item.LegendDuelMovement is not null) view["abilityLabel"] = "传奇技能：如果是你的回合，将法术对决中的友方单位移至基地；如果已强化，使其活跃";
        if (!hiddenSource && item.LegendUnitKeyword is not null) view["abilityLabel"] = "传奇技能：双方响应后给予单位关键词";
        if (!hiddenSource && item.LegendUnitEffect is not null) view["abilityLabel"] = "传奇技能：双方响应后处理单位";
        if (!hiddenSource && item.LegendEquipmentReady is not null) view["abilityLabel"] = "传奇技能：双方响应后使装备活跃";
        if (!hiddenSource && item.LegendDiscardDraw is not null) view["abilityLabel"] = item.EffectKind == "DRAW_ONE"
            ? "传奇技能：双方响应后抽一张牌" : "传奇技能：双方响应后弃一张牌，再抽一张牌";
        if (!hiddenSource && item.EmpowerOtherObserver is not null) view["abilityLabel"] = item.EffectKind == CoreRuleEngine.OwnedBanishEmpowerEffect
            ? "放逐自己的卡牌：双方响应后强化来源" : "其他物体被强化：双方响应后强化来源";
        if (!hiddenSource && item.OutsideHandPlayObserver is not null) view["abilityLabel"] = item.EffectKind == CoreRuleEngine.OpponentTurnPlayTokenEffect
            ? "对手回合打出卡牌：双方响应后打出随从" : "从手牌以外打出卡牌：双方响应后强化来源";
        if (!hiddenSource && item.HighCostPlayObserver is { } highCost) view["abilityLabel"] = CoreRuleEngine.HighCostPlayLabel(highCost.CardNo).Name;
        if (!hiddenSource && item.SourceBoonMight is not null || item.ConquestSource is not null) view["abilityLabel"] = "征服效果：双方响应后获得分数";
        if (!hiddenSource && item.FieldContext?.Kind == CoreRuleEngine.StunReadyPowerKind) view["abilityLabel"] = "眩晕敌方单位：活跃来源并给予战力";
        if (!hiddenSource && item.FieldContext?.Kind == CoreRuleEngine.StunBoonKind) view["abilityLabel"] = "眩晕敌方单位：给予友方单位增益";
        if (!hiddenSource && item.FieldContext?.Kind == CoreRuleEngine.StunMoveSourceKind) view["abilityLabel"] = "眩晕战场敌方单位：移动来源到该处";
        if (!hiddenSource && item.SelfMightActivation is not null) view["abilityLabel"] = "给予来源本回合战力";
        if (!hiddenSource && item.RecycleMightActivation is not null) view["abilityLabel"] = "回收费用技能：双方响应后给予来源战力";
        if (!hiddenSource && item.Equip is not null) view["abilityLabel"] = "装配：结算时贴附至目标单位";
        if (item.BeginningRune is not null) {
            view["beginningRune"] = CoreRuleEngine.PublicBeginningRune(item.BeginningRune);
            view["abilityLabel"] = "开始阶段：符文较少时获得战力";
        }
        if (item.BeginningRecycle is not null) {
            view["beginningRecycle"] = item.BeginningRecycle;
            view["abilityLabel"] = "开始阶段：从废牌堆回收三张牌";
        }
        if (item.BeginningDraw is not null) {
            view["beginningDraw"] = item.BeginningDraw;
            view["abilityLabel"] = item.BeginningDraw.Kind switch {
                "HAND_BELOW_TWO" => "开始阶段：手牌少于两张时抽一张",
                "LOWEST_DECK_TOP_MANA" => "开始阶段：展示牌顶并比较法力费用",
                _ => "开始阶段：抽一张牌"
            };
        }
        if (item.EphemeralStart is not null) {
            view["ephemeralStart"] = item.EphemeralStart;
            view["abilityLabel"] = "瞬息：摧毁此物体";
        }
        if (item.BattlefieldStart is not null) {
            view["battlefieldStart"] = item.BattlefieldStart;
            view["abilityLabel"] = item.BattlefieldStart.DrawCount > 0 ? "开始阶段：摧毁费用后抽牌" : "开始阶段：对该战场所有单位造成伤害";
            if (item.BattlefieldStart.DrawCount > 0) view["triggerCost"] = item.TriggerCost;
        }
        if (!hiddenSource && item.DelayedEmpower is { } delayedEmpower)
            view["abilityLabel"] = CoreRuleEngine.DelayedEmpowerLabel(delayedEmpower);
        if (item.DelayedControlLoss is not null)
            view["abilityLabel"] = "回合结束：失去控制权，然后召回";
        if (!hiddenSource && item.BombRebuild is { } bombRebuild)
        {
            view["bombRebuild"] = PublicBombRebuildView(bombRebuild);
            view["abilityLabel"] = "回合结束：选择公开战场并重建炸弹";
        }
        if (item.SourceConfirmed) view["playAbility"] = true;
        if (!string.IsNullOrWhiteSpace(item.Destination))
        {
            view["destination"] = item.Destination;
        }

        return view;
    }

    private static IReadOnlyList<bool?> CurrentTargetValidityForViewer(
        MatchState state,
        StackItemState item,
        string viewerPlayerId)
    {
        var validity = CoreRuleEngine.CurrentTargetValidity(state, item);
        return item.TargetObjectIds.Select((objectId, index) =>
            VisibleObjectIdForViewer(state, objectId, viewerPlayerId) == "HIDDEN"
                ? null
                : (bool?)validity[index]).ToArray();
    }

    private static Dictionary<string, object?> PublicBombRebuildView(BombRebuildContext context)
        => new(StringComparer.Ordinal)
        {
            ["bombCount"] = context.BombCount,
            ["choiceWindow"] = CoreRuleEngine.BombRebuildChoiceWindow
        };

    private static bool IsHiddenStackSourceForViewer(
        MatchState state,
        StackItemState item,
        string viewerPlayerId)
    {
        if (item.AzirMovement is not null || item.SimpleActivation is not null || item.TimingAlias is not null || item.StandbyObserver is not null) return false;
        if (item.TurnUnitPlayBoon is not null || item.TurnUnitPlayDraw is not null) return false;
        if (CoreRuleEngine.IsPredictEntry(item.InsightContext)) return false;
        if (item.UnitEntryContext is not null || item.LastBreathMight is not null || item.SourceConfirmed && item.DamageDistribution is null) return false;
        if (item.HeldContext?.Kind == CoreRuleEngine.DeploymentHeldKind) return false;
        return !CoreRuleEngine.IsParsedUnitHeldContext(item.HeldContext) && item.TargetedPowerAbility is null && item.NativeUnitActivation is null && item.EndAbility is null && item.BombRebuild is null && item.UnitEvent is null && item.UnitConquestReturn is null && item.ConquestToken is null && item.NamedUnitSwap is null && item.EmpowerInteraction is null && item.DamageDestruction is null && item.GraveyardPlay is null && item.LastBreathUnitCreation is null && item.LastBreathRuneCall is null && item.LastBreathDraw is null && item.LastBreathBattlefieldDamage is null && item.DelayedControlLoss is null && item.DelayedEmpower is null && item.EmpowerOtherObserver is null && item.OutsideHandPlayObserver is null && item.HighCostPlayObserver is null && item.ConquestSource is null && item.DelayedDestruction is null && item.DamageDistribution is null && item.LocationDamage is null && item.ReflexiveDuel is null && item.UnitConquest is null && item.HandDiscardObserver is null && item.MovementObserver is null && item.DeathObserver is null && !string.IsNullOrWhiteSpace(item.SourceObjectId)
            && IsHiddenBattlefieldStandbyForViewer(state, item.SourceObjectId, viewerPlayerId);
    }

    private static IReadOnlyList<Dictionary<string, object?>> BuildRuleQueueCoverageSnapshotView(MatchState state)
    {
        var pendingBattleTaskCount = state.PendingTaskQueue.Tasks.Count(task => IsRuleQueueBattleTaskKind(task.Kind));
        var pendingPaymentTaskCount = state.PendingTaskQueue.Tasks.Count(task => IsRuleQueuePaymentTaskKind(task.Kind));
        var liveBattleCount =
            (state.BattleState.IsActive ? 1 : 0)
            + state.BattlefieldTasks.Count
            + pendingBattleTaskCount
            + state.BattlefieldResolutions.Count
            + state.BattleResolutions.Count;
        var livePaymentCount = (state.PendingPayment is null ? 0 : 1) + pendingPaymentTaskCount;
        var liveWindowCount = string.IsNullOrWhiteSpace(state.TurnWindow.State) ? 0 : 1;

        return
        [
            BuildRuleQueueCoverageSnapshotRow(
                "stack",
                state.StackItems.Count,
                RuleQueueCoverageEvidenceKeys(("stack", state.StackItems.Count))),
            BuildRuleQueueCoverageSnapshotRow(
                "trigger",
                state.TriggerQueue.Count,
                RuleQueueCoverageEvidenceKeys(("triggerQueue", state.TriggerQueue.Count))),
            BuildRuleQueueCoverageSnapshotRow(
                "battle",
                liveBattleCount,
                RuleQueueCoverageEvidenceKeys(
                    ("battle", state.BattleState.IsActive ? 1 : 0),
                    ("battlefieldTasks", state.BattlefieldTasks.Count),
                    ("pendingTaskQueue", pendingBattleTaskCount),
                    ("battlefieldResolutions", state.BattlefieldResolutions.Count),
                    ("battleResolutions", state.BattleResolutions.Count))),
            BuildRuleQueueCoverageSnapshotRow(
                "window",
                liveWindowCount,
                RuleQueueCoverageEvidenceKeys(("turnWindow", liveWindowCount))),
            BuildRuleQueueCoverageSnapshotRow(
                "payment",
                livePaymentCount,
                RuleQueueCoverageEvidenceKeys(
                    ("pendingPayment", state.PendingPayment is null ? 0 : 1),
                    ("pendingTaskQueue", pendingPaymentTaskCount)))
        ];
    }

    internal static Dictionary<string, object?> BuildTriggerQueueItemSnapshotView(
        MatchState state,
        TriggerQueueItemState item,
        string viewerPlayerId)
    {
        var hiddenSource = IsHiddenTriggerSourceForViewer(state, item, viewerPlayerId);
        var sourceId = OrderTriggerSourceObjectIdForViewer(state, item, viewerPlayerId);
        var view = new Dictionary<string, object?>
        {
            ["triggerId"] = item.TriggerId,
            ["controllerId"] = item.ControllerId,
            ["sourceObjectId"] = sourceId,
            ["sourceVisibility"] = sourceId == "HIDDEN" ? "HIDDEN" : "VISIBLE",
            ["effectKind"] = hiddenSource ? "HIDDEN" : item.EffectKind,
            ["deathObserver"] = CoreRuleEngine.PublicDeathObserver(item.DeathObserver),
            ["movementObserver"] = CoreRuleEngine.PublicMovementObserver(item.MovementObserver),
            ["unitConquest"] = item.UnitConquest is { } conquest ? conquest with { Origin = null } : null,
            ["reflexiveDuel"] = item.ReflexiveDuel,
            ["beginningRecycle"] = item.BeginningRecycle,
            ["beginningDraw"] = item.BeginningDraw,
            ["ephemeralStart"] = item.EphemeralStart,
            ["battlefieldStart"] = item.BattlefieldStart,
            ["triggeredByEventKind"] = item.TriggeredByEventKind
        };
        if (TargetSelectionSubjectObjects(state, item.UnitEvent, viewerPlayerId) is { } subjects)
        {
            view["referencedObjectIds"] = subjects;
            view["abilityLabel"] = TargetSelectionSummary(state, item.UnitEvent, viewerPlayerId);
        }
        if (item.BeginningRune is not null) view["beginningRune"] = CoreRuleEngine.PublicBeginningRune(item.BeginningRune);
        if (!hiddenSource && item.NextUnitPlayGrant is not null) view["nextUnitPlayGrant"] = item.NextUnitPlayGrant;
        if (!hiddenSource && item.TurnUnitPlayBoon is not null)
            view["turnUnitPlayBoon"] = PublicTurnUnitPlayBoonContext(state, item.TurnUnitPlayBoon, viewerPlayerId);
        if (!hiddenSource && item.TurnUnitPlayDraw is not null)
            view["turnUnitPlayDraw"] = PublicTurnUnitPlayBoonContext(state, item.TurnUnitPlayDraw, viewerPlayerId);
        if (!hiddenSource && item.HandDiscardObserver is { } discard) {
            view["handDiscardObserver"] = CoreRuleEngine.PublicHandDiscardObserver(discard);
            view["abilityLabel"] = CoreRuleEngine.HandDiscardObserverLabel(discard);
        }
        if (item.LastBreathMight is not null) view["lastBreathMight"] = item.LastBreathMight.Might;
        if (!hiddenSource && item.InsightContext is { Kind: "LAST_BREATH" } lastBreathInsight) view["lastBreathInsight"] = CoreRuleEngine.PublicInsightContext(lastBreathInsight);
        if (!hiddenSource && item.InsightContext is { Kind: "DUEL" } duelInsight) view["duelInsight"] = duelInsight;
        if (!hiddenSource && item.InsightContext is { Kind: "EMPOWERED" } empoweredInsight) view["empoweredInsight"] = empoweredInsight;
        if (!hiddenSource && item.InsightContext is { Kind: "HELD" } heldInsight) view["heldInsight"] = heldInsight;
        if (!hiddenSource && item.InsightContext is { Kind: "EXHAUSTED" } exhaustedInsight) view["exhaustedInsight"] = exhaustedInsight;
        if (!hiddenSource && item.DelayedDestruction is not null) view["delayedDestruction"] = PublicDelayedDestruction(state, item.DelayedDestruction, viewerPlayerId);
        if (!hiddenSource && item.DamageDestruction is not null) view["damageDestruction"] = PublicDamageDestruction(state, item.DamageDestruction, viewerPlayerId);
        if (!hiddenSource && item.GraveyardPlay is not null) view["graveyardPlay"] = PublicGraveyardPlay(state, item.GraveyardPlay, viewerPlayerId);
        if (!hiddenSource && item.BattlefieldConquestMight is not null)
            view["battlefieldConquestMight"] = CoreRuleEngine.PublicBattlefieldConquestMight(item.BattlefieldConquestMight);
        if (!hiddenSource && item.BattlefieldConquest is not null)
            view["abilityLabel"] = item.EffectKind switch
            {
                TriggerKinds.BattlefieldConquerRecycleRune => "征服：回收一枚你的符文",
                TriggerKinds.BattlefieldConquerPayReadyLegend => "征服时支付法力，让你的传奇变为活跃",
                _ => "征服：按控制的其他战场抽牌"
            };
        if (!hiddenSource && item.BattlefieldConquestMill is not null) view["battlefieldConquestMill"] = CoreRuleEngine.PublicBattlefieldConquestMill(item.BattlefieldConquestMill);
        if (!hiddenSource && item.BattlefieldConquestDiscardDraw is not null) view["battlefieldConquestDiscardDraw"] = CoreRuleEngine.PublicBattlefieldConquestDiscardDraw(item.BattlefieldConquestDiscardDraw);
        if (!hiddenSource && item.BattlefieldConquestReadyEquipment is not null) view["battlefieldConquestReadyEquipment"] = CoreRuleEngine.PublicBattlefieldConquestReadyEquipment(item.BattlefieldConquestReadyEquipment);
        if (!hiddenSource && item.BattlefieldConquestConsumeBoon is not null) view["battlefieldConquestConsumeBoon"] = CoreRuleEngine.PublicBattlefieldConquestConsumeBoon(item.BattlefieldConquestConsumeBoon);
        if (!hiddenSource && item.MightySkill is not null) view["mightySkill"] = CoreRuleEngine.PublicMightySkill(item.MightySkill);
        if (!hiddenSource && item.BombRebuild is { } bombRebuild)
        {
            view["bombRebuild"] = PublicBombRebuildView(bombRebuild);
            view["abilityLabel"] = "回合结束：选择公开战场并重建炸弹";
        }
        return view;
    }

    private static Dictionary<string, object?>? BuildPendingPaymentSnapshotView(
        MatchState state,
        PendingPaymentState? payment,
        string viewerPlayerId)
    {
        if (payment is null)
        {
            return null;
        }

        // Resolution options can identify private registered cards or observed deck cards.
        var privateChoice = state.PendingRuleChoice is not null && payment.PlayerId != viewerPlayerId;
        var view = new Dictionary<string, object?>
        {
            ["paymentId"] = payment.PaymentId,
            // A question with a private reason can name the hidden card it is about by its kind alone.
            ["choiceKind"] = privateChoice && state.PendingRuleChoice!.Request.PrivateReason is not null
                ? null : state.PendingRuleChoice?.Request.Kind,
            ["paymentWindow"] = payment.PaymentWindow,
            ["playerId"] = payment.PlayerId,
            ["cost"] = BuildPaymentCostView(payment),
            ["paymentChoices"] = privateChoice ? Array.Empty<string>() : payment.LegalPaymentChoiceIds,
            ["paymentResourceActions"] = privateChoice ? Array.Empty<string>() : CoreRuleEngine.PendingPaymentResourceActionIds(state, payment)
        };
        // Only a public reveal may tell everyone what is asked about. A private look that pauses has seen a certain card.
        if (state.PendingRuleChoice?.Request.Kind is "DECK_OBSERVATION_BANISH" or CoreRuleEngine.BeforeDeckRevealChoiceKind
            && state.DeckObservationView is { } observation && (observation.Public || !privateChoice))
            view["deckObservationKind"] = observation.Public ? "REVEAL" : "LOOK";
        return view;
    }

    private static Dictionary<string, object?>? BuildPendingHandChoiceSnapshotView(
        MatchState state,
        PendingHandChoiceState? choice,
        string viewerPlayerId)
    {
        if (choice is null)
        {
            return null;
        }

        var ownChoice = string.Equals(choice.PlayerId, viewerPlayerId, StringComparison.Ordinal);
        var view = new Dictionary<string, object?>
        {
            ["choiceId"] = choice.ChoiceId,
            ["choiceWindow"] = choice.ChoiceWindow,
            ["playerId"] = choice.PlayerId,
            ["requiredCount"] = choice.RequiredCount,
            ["maxCount"] = choice.MaxCount,
            ["reason"] = choice.Reason,
            ["sourceObjectId"] = VisiblePublicSkillSourceObjectIdForViewer(state, choice.SourceObjectId, viewerPlayerId),
            ["effectKind"] = choice.EffectKind,
            ["choiceState"] = ownChoice ? "PENDING_CHOICE" : "WAITING_FOR_CHOICE"
        };
        if (ownChoice)
        {
            view["legalObjectIds"] = choice.LegalObjectIds;
        }

        return view;
    }

    private static Dictionary<string, object?>? BuildPendingCardChoiceSnapshotView(
        MatchState state,
        string viewerPlayerId)
    {
        var choice = state.PendingCardChoice;
        if (choice is null)
        {
            return null;
        }

        var ownChoice = string.Equals(choice.PlayerId, viewerPlayerId, StringComparison.Ordinal);
        var view = new Dictionary<string, object?>
        {
            ["choiceId"] = choice.ChoiceId,
            ["choiceWindow"] = choice.ChoiceWindow,
            ["playerId"] = choice.PlayerId,
            ["requiredCount"] = choice.RequiredCount,
            ["maxCount"] = choice.MaxCount,
            ["reason"] = choice.Reason,
            ["sourceObjectId"] = VisibleObjectIdForViewer(state, choice.SourceObjectId, viewerPlayerId),
            ["effectKind"] = choice.EffectKind,
            ["choiceState"] = ownChoice ? "PENDING_CHOICE" : "WAITING_FOR_CHOICE",
            ["legalCount"] = choice.LegalObjectIds.Count,
            ["contextCount"] = choice.ContextObjectIds.Count
        };
        if (ownChoice)
        {
            view["legalObjectIds"] = choice.LegalObjectIds;
        }

        HidePrivateDeckCounts(view, choice, ownChoice);
        return view;
    }

    internal static void HidePrivateDeckCounts(Dictionary<string, object?> view, PendingCardChoiceState choice, bool ownChoice)
    {
        // CN 108.4.e, 128.3, 425.1: even the selection bounds can reveal whether a private look found a matching card.
        if (ownChoice || choice.DeckContext is null) return;
        view.Remove("legalCount");
        view.Remove("requiredCount");
        view.Remove("maxCount");
    }

    private static Dictionary<string, object?> BuildCardObjectSnapshotView(
        MatchState state,
        BattleState battle,
        string objectId,
        string viewerPlayerId)
    {
        var cardObject = state.CardObjects[objectId];
        var location = ResolveObjectLocation(state, objectId);
        if (cardObject.IsFaceDown && !CoreRuleEngine.CanInspectFaceDown(state, objectId, viewerPlayerId))
        {
            var redacted = new Dictionary<string, object?>
            {
                ["objectId"] = cardObject.ObjectId,
                ["isFaceDown"] = true
            };
            if (location is not null)
            {
                redacted["location"] = BuildObjectLocationSnapshotView(location, cardObject, includeObjectClassHints: false);
            }

            return redacted;
        }

        var view = new Dictionary<string, object?>
        {
            ["objectId"] = cardObject.ObjectId,
            ["damage"] = cardObject.Damage,
            ["power"] = cardObject.Power,
            ["basePower"] = ResolveBasePower(cardObject),
            ["effectivePower"] = SnapshotEffectivePower(state, cardObject, location),
            ["untilEndOfTurnPowerModifier"] = cardObject.UntilEndOfTurnPowerModifier,
            ["isExhausted"] = cardObject.IsExhausted,
            ["isFaceDown"] = cardObject.IsFaceDown,
            ["isAttacking"] = cardObject.IsAttacking,
            ["isDefending"] = cardObject.IsDefending,
            ["tags"] = cardObject.Tags,
            ["untilEndOfTurnEffects"] = cardObject.UntilEndOfTurnEffects.Where(effect => !BattleLimitedMarkers.PrivateMarker(effect))
                .Select(CoreRuleEngine.PublicEffectText).ToArray(),
            ["manaCost"] = cardObject.ManaCost,
            ["attachedToObjectId"] = cardObject.AttachedToObjectId,
            ["cardNo"] = cardObject.CardNo,
            ["ownerId"] = cardObject.OwnerId,
            ["controllerId"] = cardObject.ControllerId
        };
        if (SnapshotCombatDamage(state, battle, cardObject) is int damage) view["combatDamage"] = damage;
        if (cardObject.GrantedTags is { Count: > 0 } grantedTags) view["grantedTags"] = grantedTags.ToArray();
        if (FieldObjectTypeRules.HasUnitType(cardObject)) view["boonCount"] = BoonRules.Count(cardObject);
        if (cardObject.IsEmpowered) {
            view["isEmpowered"] = true;
            view["empowermentCount"] = cardObject.EmpowermentCount;
        }
        if (cardObject.DeclaredSpellName is { } declaration) view["declaredSpellName"] = declaration.Name;
        if (cardObject.LinkedAttributes is { } attributes) view["declaredAttributes"] = attributes.Select(d => d.Attribute).ToArray();
        if (cardObject.DamageMarkedByPlayerIds is { Count: > 0 } damageMarkers)
            view["damageMarkedByPlayerIds"] = damageMarkers.ToArray();
        if (cardObject.MovementCountThisTurn > 0)
            view["movementCountThisTurn"] = cardObject.MovementCountThisTurn;
        var cannotTakeDamage = DamageImmunityRules.CannotTakeDamage(state, cardObject);
        if (cardObject.MovementCountThisTurn > 0 || cannotTakeDamage)
            view["cannotTakeDamage"] = cannotTakeDamage;
        if (cardObject.IsFaceDown && CoreRuleEngine.CanInspectFaceDown(state, objectId, viewerPlayerId))
        {
            view["canInspectFaceDown"] = true;
            view["inspectionViewerId"] = viewerPlayerId;
        }
        if (location is not null)
        {
            view["location"] = BuildObjectLocationSnapshotView(location, cardObject, includeObjectClassHints: true);
        }

        return view;
    }
}

internal static partial class ActionPromptBuilder
{
    private const string RecycleRunePaymentOptionalCostPrefix = "RECYCLE_RUNE:";
    private const string TapRunePaymentOptionalCostPrefix = "TAP_RUNE:";
    private const int BasicRuneTapManaGain = 1;
    private const string DestroyFriendlyUnitAdditionalCostPrefix = "DESTROY_FRIENDLY_UNIT:";
    private const string RecycleGraveyardCardAdditionalCostPrefix = "RECYCLE_GRAVEYARD_CARD:";
    private const int BasicRuneRecyclePowerGain = 1;
    private const string StandbyHideDestination = "STANDBY";
    private const string StandbyHideOptionalCost = "STANDBY_A";
    private const string StandbyHideFreeOptionalCost = "STANDBY_FREE";
    private const string StandbyHideTeemoOptionalCost = "STANDBY_TEEMO_MANA";
    private const int StandbyHideManaCost = 1;
    private const string FreeStandbyHideEffectPrefix = "FREE_STANDBY_HIDE:";
    private const string StandbyRevealMode = "STANDBY_REVEAL";
    private const string StandbyRevealModeLabel = "翻开待命";
    private const string StandbyRevealDestination = "BASE";
    private const string StandbyRevealOptionalCost = "STANDBY_REVEAL_0";
    private const string StandbyReactionMode = "STANDBY_REACTION";
    private const string StandbyReactionModeLabel = "作为反应打出";
    private const string StandbyReactionDestination = "STACK";
    private const int BaseWinningScore = 8;

    private const string MoveUnitBattlefieldZone = "BATTLEFIELD";
    private const string MoveUnitBaseZone = "BASE";
    private const string MoveUnitRoamOptionalCost = "ROAM";
    private const string MoveUnitRoamKeyword = "游走";
    private const string BaronNestMoveStaticPermission = "BARON_NEST_MOVE_STATIC";

    private sealed record MoveUnitPromptRequirement(
        string SourceObjectId,
        string Origin,
        string OriginLabel,
        string Mode,
        string ModeLabel,
        IReadOnlyList<ActionPromptChoiceDto> DestinationChoices,
        IReadOnlyList<ActionPromptChoiceDto> OptionalCostChoices,
        IReadOnlyList<string> RequiredOptionalCosts,
        bool Composable,
        string? UnsupportedReason);


    private sealed record HideCardPromptRequirement(
        string SourceObjectId,
        string CardNo,
        string DisplayName,
        IReadOnlyList<ActionPromptChoiceDto> DestinationChoices,
        IReadOnlyList<ActionPromptChoiceDto> OptionalCostChoices,
        int ManaCost,
        bool Composable,
        string? UnsupportedReason)
    {
        public IReadOnlyList<ActionPromptChoiceDto> PaymentResourceChoices { get; init; } = [];
        public IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> PaymentResourcePowerByChoice { get; init; }
            = new Dictionary<string, IReadOnlyDictionary<string, object?>>();
    }

    private sealed record RevealCardPromptRequirement(
        string SourceObjectId,
        string CardNo,
        string DisplayName,
        string Mode,
        string ModeLabel,
        IReadOnlyList<ActionPromptChoiceDto> DestinationChoices,
        IReadOnlyList<ActionPromptChoiceDto> OptionalCostChoices,
        IReadOnlyDictionary<string, IReadOnlyList<ActionPromptChoiceDto>> TargetChoicesByIndex,
        int MinTargetCount,
        int MaxTargetCount,
        string TargetScope,
        IReadOnlyList<string> RequiredOptionalCosts,
        bool Composable,
        string? UnsupportedReason)
    {
        public IReadOnlyList<IReadOnlyList<string>> LegalTargetSelections { get; init; } = [];
        public IReadOnlyDictionary<string, IReadOnlyList<ActionPromptChoiceDto>>? SharedBattlefieldChoicesByTargetObjectId { get; init; }
    }

    private sealed record AssembleEquipmentPromptRequirement(
        string SourceObjectId,
        string EquipmentCardNo,
        string DisplayName,
        IReadOnlyList<ActionPromptChoiceDto> TargetChoices,
        IReadOnlyList<ActionPromptChoiceDto> OptionalCostChoices,
        IReadOnlyList<ActionPromptChoiceDto> AdditionalCostChoices,
        int RequiredAdditionalCostChoiceCount,
        IReadOnlyList<ActionPromptChoiceDto> PaymentResourceChoices,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> PaymentResourcePowerByChoice,
        IReadOnlyDictionary<string, int> AvailablePowerByTrait,
        IReadOnlyDictionary<string, int> AvailablePowerByTraitWithPaymentResources,
        IReadOnlyList<string> RequiredOptionalCosts,
        int ManaCost,
        int BaseManaCost,
        IReadOnlyDictionary<string, int> ManaCostByTargetObjectId,
        IReadOnlyDictionary<string, int> TargetPowerManaReductionByTargetObjectId,
        int PowerCost,
        int ExperienceCost,
        bool Composable,
        string? UnsupportedReason)
    {
        internal RunePaymentReachability? PowerReachability { get; init; }
        internal IReadOnlyDictionary<string, string[]>? AdditionalCostChoiceIdsByTargetObjectId { get; init; }
        internal bool HasAlternativeCost { get; init; }
        internal IReadOnlyDictionary<string, int>? AvailableManaBySource { get; init; }
        internal int AvailableMana { get; init; }
        internal int AvailableManaWithPaymentResources { get; init; }
        internal int AvailablePower { get; init; }
        internal int AvailableRainbowPower { get; init; }
        internal IReadOnlyDictionary<string, int> PowerCostByTrait { get; init; } = new Dictionary<string, int>();
    }

    private sealed record ActivateAbilityPromptRequirement(
        string SourceObjectId,
        string CardNo,
        string AbilityId,
        string DisplayName,
        string AbilityLabel,
        int ManaCost,
        int PowerCost,
        int ExperienceCost,
        IReadOnlyDictionary<string, int> PowerCostByTrait,
        int MinTargetCount,
        int MaxTargetCount,
        string TargetScopeLabel,
        IReadOnlyDictionary<string, IReadOnlyList<ActionPromptChoiceDto>> TargetChoicesByIndex,
        IReadOnlyList<ActionPromptChoiceDto> OptionalCostChoices,
        IReadOnlyList<ActionPromptChoiceDto> PaymentResourceChoices,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> PaymentResourcePowerByChoice,
        int AvailablePower,
        IReadOnlyDictionary<string, int> AvailablePowerByTrait,
        int AvailablePowerWithPaymentResources,
        IReadOnlyDictionary<string, int> AvailablePowerByTraitWithPaymentResources,
        IReadOnlyList<string> RequiredOptionalCosts,
        bool ExhaustsSource,
        bool ResolvesImmediately,
        bool Composable,
        string? UnsupportedReason,
        IReadOnlyDictionary<string, int>? SpellshieldTaxPowerByTargetObjectId = null,
        bool RenataGoldExtraManaAvailable = false,
        int BonusMana = 0,
        IReadOnlyDictionary<string, IReadOnlyList<ActionPromptChoiceDto>>? AzirArmamentReattachChoicesByTargetObjectId = null,
        string? AbilityInstanceId = null, string? CopyEquipmentObjectId = null,
        IReadOnlyList<ActionPromptChoiceDto>? AdditionalCostChoices = null, int RequiredAdditionalCostChoiceCount = 0,
        int AvailableMana = 0, int AvailableManaWithPaymentResources = 0,
        bool MovesToExhaustedCostUnit = false,
        (bool ManaToPower, int Maximum, int WithPaymentResources)? Conversion = null);

    private sealed record LegendActionPromptRequirement(
        string SourceObjectId,
        string CardNo,
        string AbilityId,
        string DisplayName,
        string AbilityLabel,
        int ManaCost,
        int ExperienceCost,
        int MinTargetCount,
        int MaxTargetCount,
        string TargetScopeLabel,
        IReadOnlyDictionary<string, IReadOnlyList<ActionPromptChoiceDto>> TargetChoicesByIndex,
        IReadOnlyList<ActionPromptChoiceDto> OptionalCostChoices,
        IReadOnlyList<string> RequiredOptionalCosts,
        string TimingLabel,
        bool ExhaustsSource,
        bool Composable,
        string? UnsupportedReason,
        int PowerCost = 0,
        IReadOnlyDictionary<string, int>? SpellshieldTaxPowerByTargetObjectId = null,
        int RequiredAdditionalCostChoiceCount = 0,
        IReadOnlyList<ActionPromptChoiceDto>? PaymentResourceChoices = null,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>? PaymentResourcePowerByChoice = null,
        int AvailablePower = 0, int AvailablePowerWithPaymentResources = 0,
        int AvailableMana = 0, int AvailableManaWithPaymentResources = 0);

    private sealed record DeclareBattlePromptRequirement(
        string SourceObjectId,
        string CardNo,
        string DisplayName,
        int MinAttackerCount,
        int MaxAttackerCount,
        string AttackerCountLabel,
        IReadOnlyDictionary<string, IReadOnlyList<ActionPromptChoiceDto>> AttackerChoicesByIndex,
        int MinDefenderCount,
        int MaxDefenderCount,
        string DefenderCountLabel,
        IReadOnlyDictionary<string, IReadOnlyList<ActionPromptChoiceDto>> TargetChoicesByIndex,
        IReadOnlyList<ActionPromptChoiceDto> BattlefieldChoices,
        IReadOnlyList<ActionPromptChoiceDto> OptionalCostChoices,
        IReadOnlyList<string> RequiredOptionalCosts,
        bool Composable,
        string? UnsupportedReason);

    private sealed record LegendActionAbilityDefinition(
        string AbilityId,
        IReadOnlyList<string> SourceCardNos,
        string DisplayName,
        int ManaCost,
        int ExperienceCost,
        string RequiredCostToken,
        int RequiredTargetCount,
        bool RequiresFriendlyUnitTarget,
        string EffectKind,
        bool RequiresBattlefieldTarget = false,
        bool RequiresExhaustedTarget = false,
        bool RequiresArmamentSecondTarget = false,
        bool RequiresUnattachedArmamentSecondTarget = false,
        bool RequiresAttachedArmamentSecondTarget = false,
        bool RequiresPlayedAnotherCardThisTurn = false,
        bool RequiresPlayedArmamentThisTurn = false,
        bool RequiresOwnedTeemoUnitTarget = false,
        string ManaCostReductionKind = "",
        int ManaGainAmount = 0,
        int PowerGainAmount = 0,
        string TimingKind = LegendActionTimingKinds.MainOpen,
        bool RequiresEzrealEnemyTargetsThisTurn = false,
        string RequiredControlledBattlefieldStaticAbilityKind = "",
        PowerPaymentPurpose GrantedPowerPurpose = PowerPaymentPurpose.Other,
        int PowerCost = 0,
        bool RequiresAnyUnitTarget = false,
        bool RequiresEmpoweredSource = false,
        bool RequiresAnyEquipmentTarget = false,
        bool BanishesGraveyardPermanentAsCost = false,
        string CreatedBattlefieldEquipmentTokenCardNo = "");
    private const string BattlefieldHeldUnitCostIncreaseEffectPrefix = "BATTLEFIELD_HELD_NON_TOKEN_UNIT_COST_INCREASE:";
    private const string BattlefieldGrantedLegendAttachArmamentAbilityId = "LEGEND_EXHAUST_ATTACH_CONTROLLED_ARMAMENT_FROM_BATTLEFIELD";
    private const string YasuoLegendAbilityId = LegendActionAbilityCatalog.YasuoLegendAbilityId;
    private const string LeeSinLegendAbilityId = LegendActionAbilityCatalog.LeeSinLegendAbilityId;
    private const string PoppyLegendAbilityId = LegendActionAbilityCatalog.PoppyLegendAbilityId;
    private const string ViktorLegendAbilityId = LegendActionAbilityCatalog.ViktorLegendAbilityId;
    private const string MissFortuneLegendAbilityId = LegendActionAbilityCatalog.MissFortuneLegendAbilityId;
    private const string KhazixLegendBoonAbilityId = LegendActionAbilityCatalog.KhazixLegendBoonAbilityId;
    private const string KhazixLegendMoveAbilityId = LegendActionAbilityCatalog.KhazixLegendMoveAbilityId;
    private const string PykeLegendAbilityId = LegendActionAbilityCatalog.PykeLegendAbilityId;
    private const string JaxLegendAttachAbilityId = LegendActionAbilityCatalog.JaxLegendAttachAbilityId;
    private const string JaxLegendReattachAbilityId = LegendActionAbilityCatalog.JaxLegendReattachAbilityId;
    private const string DariusLegendAbilityId = LegendActionAbilityCatalog.DariusLegendAbilityId;
    private const string DianaLegendAbilityId = LegendActionAbilityCatalog.DianaLegendAbilityId;
    private const string KaisaLegendAbilityId = LegendActionAbilityCatalog.KaisaLegendAbilityId;
    private const string OrnnLegendAbilityId = LegendActionAbilityCatalog.OrnnLegendAbilityId;
    private const string RenektonLegendAbilityId = LegendActionAbilityCatalog.RenektonLegendAbilityId;
    private const string EzrealLegendAbilityId = LegendActionAbilityCatalog.EzrealLegendAbilityId;
    private const string TeemoLegendAbilityId = LegendActionAbilityCatalog.TeemoLegendAbilityId;
    private const string LilliaLegendAbilityId = LegendActionAbilityCatalog.LilliaLegendAbilityId;
    private const string PlayedArmamentThisTurnEffectPrefix = "PLAYED_ARMAMENT_THIS_TURN:";
    private const string PlayedEquipmentThisTurnEffectPrefix = "PLAYED_EQUIPMENT_THIS_TURN:";
    private const string PlayedSpellThisTurnEffectPrefix = "PLAYED_SPELL_THIS_TURN:";
    private const string EzrealEnemyTargetsThisTurnPrefix = "EZREAL_ENEMY_TARGETS_THIS_TURN:";
    private const int EzrealEnemyTargetThreshold = 2;
    private const int LilliaLegendBaseManaCost = 4;

    private static class LegendActionTimingKinds
    {
        public const string MainOpen = "MAIN_OPEN";
        public const string QuickOpen = "QUICK_OPEN";
        public const string PriorityWindow = "PRIORITY_WINDOW";
        public const string ReactionWindow = "REACTION_WINDOW";
        public const string ResourceAction = "RESOURCE_ACTION";
        public const string SpellDuelFocus = "SPELL_DUEL_FOCUS";
    }

    private static class LegendActionManaCostReductionKinds
    {
        public const string FriendlyEphemeralFieldObjects = "FRIENDLY_EPHEMERAL_FIELD_OBJECTS";
    }

    // CN 403–405: choosing targets precedes payment. Keep the action names in the window ID for saved commands.
    internal static bool IsPrematureTriggerResource(MatchState state, string action) =>
        state.PendingCardChoice?.ChoiceWindow == "TRIGGER_CONFIRMATION"
        && action is CommandTypes.TapRune or CommandTypes.RecycleRune or CommandTypes.ActivateAbility or CommandTypes.LegendAct;

    internal static ActionPromptCandidateDto BuildCandidate(
        MatchState state,
        string playerId,
        string action,
        bool promptActionable,
        string promptReason)
    {
        IReadOnlyList<ActionPromptChoiceDto>? sources;
        IReadOnlyList<ActionPromptChoiceDto>? destinations;
        IReadOnlyList<ActionPromptChoiceDto>? optionalCosts;
        IReadOnlyDictionary<string, object?>? metadata;
        if (action == CommandTypes.MoveUnit)
        {
            // Roam reads live auras (CN365.1, CN359.3.f.2).
            // One evaluation supplies all four movement prompt fields.
            var requirements = MoveUnitSourceRequirements(state, playerId);
            sources = requirements.Select(requirement => requirement.SourceObjectId)
                .Distinct(StringComparer.Ordinal)
                .Select(objectId => ObjectChoice(state, objectId, "face-up controlled non-combat unit with implemented move route"))
                .ToArray();
            var destinationChoices = requirements.SelectMany(requirement => requirement.DestinationChoices)
                .DistinctBy(choice => choice.Id, StringComparer.Ordinal).ToArray();
            destinations = destinationChoices.Length > 0 ? destinationChoices : null;
            var costChoices = requirements.SelectMany(requirement => requirement.OptionalCostChoices)
                .DistinctBy(choice => choice.Id, StringComparer.Ordinal).ToArray();
            optionalCosts = costChoices.Length > 0 ? costChoices : null;
            metadata = MoveUnitMetadataFor(state, playerId, requirements);
        }
        else
        {
            // Each hide source shares the same destinations and fee options for this player.
            var hideRequirements = action == CommandTypes.HideCard ? HideCardSourceRequirements(state, playerId) : null;
            var firstHideRequirement = hideRequirements?.FirstOrDefault();
            sources = hideRequirements is null
                ? SourcesFor(state, playerId, action)
                : hideRequirements.Select(r => ObjectChoice(state, r.SourceObjectId, "implemented standby source")).ToArray();
            destinations = hideRequirements is null
                ? DestinationsFor(state, playerId, action)
                : firstHideRequirement?.DestinationChoices ?? [];
            optionalCosts = hideRequirements is null
                ? OptionalCostsFor(state, playerId, action)
                : firstHideRequirement?.OptionalCostChoices.Concat(firstHideRequirement.PaymentResourceChoices).ToArray();
            metadata = hideRequirements is null ? MetadataFor(state, playerId, action) : HideCardMetadataFor(hideRequirements);
        }
        sources = AnnotatePromptChoiceObjectIds(sources);
        destinations = AnnotatePromptChoiceObjectIds(destinations);
        optionalCosts = AnnotatePromptChoiceObjectIds(optionalCosts);
        var targets = AnnotatePromptChoiceObjectIds(TargetsFor(state, playerId, action));
        var modes = AnnotatePromptChoiceObjectIds(ModesFor(state, playerId, action));
        var requiresSourceChoices = string.Equals(action, "PLAY_CARD", StringComparison.Ordinal)
            || string.Equals(action, "MOVE_UNIT", StringComparison.Ordinal)
            || string.Equals(action, "ASSEMBLE_EQUIPMENT", StringComparison.Ordinal)
            || string.Equals(action, "LEGEND_ACT", StringComparison.Ordinal)
            || string.Equals(action, "ACTIVATE_ABILITY", StringComparison.Ordinal)
            || string.Equals(action, "HIDE_CARD", StringComparison.Ordinal)
            || string.Equals(action, "REVEAL_CARD", StringComparison.Ordinal)
            || string.Equals(action, "TAP_RUNE", StringComparison.Ordinal)
            || string.Equals(action, "RECYCLE_RUNE", StringComparison.Ordinal)
            || string.Equals(action, "DECLARE_BATTLE", StringComparison.Ordinal)
            || action == CommandTypes.ChooseSeriesBattlefield;
        var requiresTargetChoices = string.Equals(action, "ASSEMBLE_EQUIPMENT", StringComparison.Ordinal)
            || string.Equals(action, "DECLARE_BATTLE", StringComparison.Ordinal);
        var hasRequiredChoices = !requiresSourceChoices
            || sources?.Count > 0;
        hasRequiredChoices = hasRequiredChoices
            && (!requiresTargetChoices || targets?.Count > 0);
        var isSurrender = string.Equals(action, "SURRENDER", StringComparison.Ordinal);
        var enabled = (promptActionable
                || (isSurrender
                    && string.Equals(state.Status, MatchStatuses.InProgress, StringComparison.Ordinal)
                    && state.Seats.ContainsKey(playerId)))
            && !string.Equals(action, "WAIT", StringComparison.Ordinal)
            && !IsPrematureTriggerResource(state, action)
            && hasRequiredChoices;
        var commandTemplate = CommandTemplateFor(action);
        if (action == CommandTypes.ActivateAbility && commandTemplate is not null
            && ActivateAbilitySourceRequirements(state, playerId).Any(r => r.AbilityInstanceId is not null))
            commandTemplate = commandTemplate with { Bindings = commandTemplate.Bindings
                .Append(RequirementMetadataBinding("abilityInstanceId", required: false, "abilityInstanceId")).ToArray() };
        var selectionSteps = SelectionStepsFor(
            requiresSourceChoices,
            requiresTargetChoices,
            sources,
            targets,
            destinations,
            modes,
            optionalCosts,
            commandTemplate);
        if (action == CommandTypes.ChooseHandCards && state.PendingHandChoice is { } handChoice
            && handChoice.PlayerId == playerId)
        {
            if (commandTemplate is not null)
                commandTemplate = commandTemplate with { Bindings = commandTemplate.Bindings
                    .Select(binding => binding.Field == "chosenObjectIds"
                        ? binding with { Required = handChoice.RequiredCount > 0 } : binding).ToArray() };
            var handChoices = AnnotatePromptChoiceObjectIds(PendingHandChoiceDtos(state, handChoice));
            var steps = new List<ActionPromptSelectionStepDto>();
            for (var index = 0; index < handChoice.MaxCount; index++)
                AddSelectionStep(steps, "target", index < handChoice.RequiredCount
                    ? $"第 {index + 1} 张弃牌" : "选择弃置的手牌；不选则放弃", index < handChoice.RequiredCount, handChoices);
            selectionSteps = steps;
        }
        if (action == CommandTypes.ChooseCards && state.PendingCardChoice is { } cardChoice
            && cardChoice.PlayerId == playerId)
        {
            var cards = AnnotatePromptChoiceObjectIds(PendingCardChoiceDtos(state, cardChoice));
            var steps = new List<ActionPromptSelectionStepDto>();
            var triggerConfirmation = cardChoice.ChoiceWindow == "TRIGGER_CONFIRMATION";
            var targetBehavior = triggerConfirmation
                && CardBehaviorRegistry.TryGetByEffectKind(cardChoice.EffectKind, out var declaration) ? declaration : null;
            if (triggerConfirmation && CoreRuleEngine.PermanentPlayTargetSteps(state, cardChoice) is { } targetSteps)
            {
                foreach (var (label, legal) in targetSteps)
                    AddSelectionStep(steps, "target", label, steps.Count < cardChoice.RequiredCount,
                        cards?.Where(card => legal.Contains(card.Id)).ToArray());
                // The two picks arrive in one command, so publish each battlefield's legal continuation up front.
                if (steps.Count == 2 && targetBehavior?.SelectedBattlefieldEffect is { BattlefieldTargetIndex: 0, PrimaryEnemyTargetIndex: 1 })
                    steps[1] = steps[1] with { ChoiceIdsByPreviousChoiceId = steps[0].Choices.ToDictionary(field => field.Id,
                        field => steps[1].Choices.Where(unit => CoreRuleEngine.IsSelectedBattlefieldTargetRelationAllowed(
                            state, targetBehavior, [field.Id, unit.Id], 1)).Select(unit => unit.Id).ToArray()) };
            }
            else for (var index = 0; index < cardChoice.MaxCount; index++)
            {
                AddSelectionStep(steps, "target", cardChoice.ChoiceWindow == CoreRuleEngine.AzirAttachmentWindow ? "选择已确认的武装；不选则跳过改贴" : cardChoice.ChoiceWindow == CoreRuleEngine.TemperedConfirmationWindow ? "选择你的武装；不选则放弃百炼" : cardChoice.ChoiceWindow == CoreRuleEngine.TemperedCostWindow ? "选择支付装配费用的卡牌" : cardChoice.ChoiceWindow == CoreRuleEngine.TriggerHandDiscardWindow ? "选择弃置一张手牌作为费用；不选则放弃技能" : cardChoice.ChoiceWindow == CoreRuleEngine.TokenReplacementWindow ? "选择替换来源；不选则保留次数" : cardChoice.ChoiceWindow == "INSIGHT" ? $"第 {index + 1} 张回收牌；不选则保留" : cardChoice.ChoiceWindow == "INSIGHT_ORDER" ? $"牌库顶第 {index + 1} 张" : cardChoice.ChoiceWindow == CoreRuleEngine.TriggerCostWindow ? cardChoice.EffectKind == TriggerKinds.BattlefieldConquerConsumeBoonDraw ? "选择消耗你控制的单位或装备上的增益；不选则放弃" : cardChoice.EffectKind == CoreRuleEngine.BattlefieldStartDrawEffect ? "选择支付摧毁费用的单位；不选则放弃" : cardChoice.EffectKind == TriggerKinds.ConquestDiscardReturnSelfFromGraveyard ? "弃置一张手牌；不选则放弃" : cardChoice.EffectKind == "HOLD_LEBLANC_DISCARD" ? "弃置所选手牌并横置传奇；不选则放弃" : cardChoice.EffectKind is "HOLD_VEX" or "HOLD_RENATA" or "HOLD_IVERN" or CoreRuleEngine.LegendConquestEffect ? "横置所选传奇；不选则放弃" : cardChoice.Reason : cardChoice.ChoiceWindow == CoreRuleEngine.OptionalTriggerWindow ? cardChoice.EffectKind == "HOLD_CHANNEL_OPTIONAL" ? "确认召出符文；不选则放弃" : cardChoice.EffectKind == "HOLD_BRUSH_RETURN" ? "选择换回原战场；不选则保留草丛" : cardChoice.Reason : cardChoice.EffectKind == CoreRuleEngine.ReflexiveCopyEffect ? "选择此战场的复制对象" : cardChoice.EffectKind == CoreRuleEngine.CreatedTokenReadyEffect ? "选择本次打出的至多两名士兵" : triggerConfirmation ? targetBehavior?.KeepPlayAbilityWithNoTargets == true ? "可选择目标或直接继续结算" : cardChoice.RequiredCount == 0 ? "选择目标；不选则放弃技能" : "选择技能目标" : $"第 {index + 1} 张卡牌", index < cardChoice.RequiredCount, cards);
            }
            selectionSteps = steps;
        }
        if (action == CommandTypes.PayCost && state.PendingPayment is { } payment && payment.PlayerId == playerId
            && (payment.PaymentWindow is CoreRuleEngine.RuleChoiceWindow or CoreRuleEngine.TemperedPaymentWindow or CoreRuleEngine.MightyCostWindow or "TRIGGER_PAYMENT" || payment.LegalPaymentChoiceIds.Any(id => id.StartsWith(CoreRuleEngine.ReturnLocalUnitPaymentPrefix, StringComparison.Ordinal)) || payment.LegalPaymentChoiceIds.SequenceEqual(["PAY", "DECLINE"])))
        {
            var steps = new List<ActionPromptSelectionStepDto>();
            var returnUnit = payment.LegalPaymentChoiceIds.Any(id => id.StartsWith(CoreRuleEngine.ReturnLocalUnitPaymentPrefix, StringComparison.Ordinal));
            AddSelectionStep(steps, "target", returnUnit ? "选择返手单位并支付，或放弃技能" : payment.PaymentWindow == CoreRuleEngine.RuleChoiceWindow ? state.PendingRuleChoice?.Request.Kind == CoreRuleEngine.RuneRecycleSelectionKind ? "选择一枚符文回收" : state.PendingRuleChoice?.Request.Kind == CoreRuleEngine.HandToDeckCardChoiceKind ? "选择一张手牌放入主牌堆" : state.PendingRuleChoice?.Request.Kind == CoreRuleEngine.HandToDeckPositionChoiceKind ? "选择主牌堆顶部或底部" : state.PendingRuleChoice?.Request.Kind == CoreRuleEngine.RegisteredLegendChoiceKind ? "选择加入传奇区域的传奇" : state.PendingRuleChoice?.Request.Kind == CoreRuleEngine.ControlledLegendChoiceKind ? "选择你控制的一名传奇，使其变为活跃状态" : state.PendingRuleChoice?.Request.Kind == "TOKEN_HASTE_PAYMENT" ? "为即将打出的单位支付急速费用，或不支付" : state.PendingRuleChoice?.Request.Kind == CoreRuleEngine.ResourceConversionAmountKind ? "选择本次资源转换的数量，确认前不横置或支付" : state.PendingRuleChoice?.Request.Kind == CoreRuleEngine.ImposedMovementPaymentKind ? "支付此次移动的施加费用；可先获得资源或放弃此次移动" : state.PendingRuleChoice?.Request.Kind == CoreRuleEngine.ModeInstructionPaymentKind ? payment.Reason : state.PendingRuleChoice?.Request.Kind == CoreRuleEngine.InstructionPowerPaymentKind ? "结算时选择符能数量；可先获得资源或支付 0" : state.PendingRuleChoice?.Request.Kind == "OPTIONAL_SPELL_CONTROL_PAYMENT" ? "结算中支付符能或尝试无效化" : state.PendingRuleChoice?.Request.Kind == "COUNTER_TARGET_MANA_PAYMENT" ? "支付法力保留法术，或不支付" : state.PendingRuleChoice?.Request.Kind == "SPELL_CHOICE_REMAKE" ? "修改目标或模式，再确认全部合法；可保留全部原选择" : state.PendingRuleChoice?.Request.Kind == "DECK_OBSERVATION_BANISH" ? state.DeckObservationView?.Public == true ? "选择是否放逐当前展示的牌" : "选择是否放逐当前查看的牌" : state.PendingRuleChoice?.Request.Kind == "MOVEMENT_SELECTION" ? "选择要移动的单位" : state.PendingRuleChoice?.Request.Kind == "MOVEMENT_DESTINATION" ? "选择要移动到的战场" : state.PendingRuleChoice?.Request.Kind == "DECK_REFLEXIVE_CREATE" ? "创建强化技能，或跳过": state.PendingRuleChoice?.Request.Kind == "ATTACHMENT_COPY_SELECTION" ? "选择复制单位" : state.PendingRuleChoice?.Request.Kind == "PRIVATE_HAND_DISCARD" ? "选择弃置的手牌" : state.PendingRuleChoice?.Request.Kind is "DESTRUCTION_REPLACEMENT" or "DESTRUCTION_REPLACEMENT_POWER_PAYMENT" ? "选择替换对象与支付方式，或不替换" : "做出选择" : payment.PaymentWindow == CoreRuleEngine.TemperedPaymentWindow ? "支付装配费用，或确认无法支付" : "支付或放弃此效果", true,
                returnUnit || CoreRuleEngine.GraveyardPlayConfirmationCard(state, payment) is not null
                    || payment.PaymentWindow is CoreRuleEngine.RuleChoiceWindow or CoreRuleEngine.TemperedPaymentWindow or CoreRuleEngine.MightyCostWindow or "TRIGGER_PAYMENT" ? PendingPaymentChoiceDtos(state, payment) : [new("PAY", payment is { ManaCost: > 0, PowerCost: > 0 } ? $"支付 {payment.ManaCost} 法力 + {payment.PowerCost} 符能"
                    : payment.ManaCost > 0 ? $"支付 {payment.ManaCost} 法力" : $"支付 {payment.PowerCost} 符能"), new("DECLINE", "放弃此效果")]);
            if (payment.PaymentWindow == CoreRuleEngine.MightyCostWindow) {
                var resources = PendingPaymentResourceChoiceDtos(state, payment);
                for (var index = 0; index < resources.Count; index++)
                    AddSelectionStep(steps, "target", "可选回收符文以支付符能；放弃时不选", false, resources);
            }
            // One step for each power the pool is short of, as far as there are runes to recycle.
            if (CoreRuleEngine.RecyclesRunesBeforePaying(payment)) {
                var runes = PendingPaymentResourceChoiceDtos(state, payment)
                    .Where(choice => TryParseRecycleRunePaymentActionId(choice.Id, out _)).ToArray();
                for (var missing = Math.Min(CoreRuleEngine.PendingPaymentShortfall(state, payment).Power, runes.Length); missing > 0; missing--)
                    AddSelectionStep(steps, "target", "可选回收符文以支付符能；放弃时不选", false, runes);
            }
            selectionSteps = steps;
            commandTemplate = CommandTemplate(CommandTypes.PayCost,
                CandidateMetadataBinding("paymentId", required: true, metadataKeys: ["paymentId"]),
                CandidateMetadataBinding("paymentWindow", required: true, metadataKeys: ["paymentWindow"]),
                SelectedTargetsBinding("paymentChoiceIds", required: true));
        }
        return new ActionPromptCandidateDto(
            action,
            action == CommandTypes.ChooseCards && state.PendingCardChoice?.ChoiceWindow == CoreRuleEngine.UnitEventPlayerWindow ? "选择一名玩家弃置手牌" :
            action == CommandTypes.ChooseCards && state.PendingCardChoice?.ChoiceWindow == CoreRuleEngine.AzirAttachmentWindow ? "决定是否改贴武装" : action == CommandTypes.ChooseCards && state.PendingCardChoice?.ChoiceWindow == CoreRuleEngine.AttachmentModeWindow ? "确认技能模式" : action == CommandTypes.ChooseCards && state.PendingCardChoice?.ChoiceWindow == CoreRuleEngine.AttachmentModeTargetWindow ? "确认技能目标" : action == CommandTypes.PayCost && state.PendingRuleChoice is not null ? (state.PendingRuleChoice.Request.Kind switch { CoreRuleEngine.RuneRecycleSelectionKind => "选择一枚符文回收", CoreRuleEngine.HandToDeckCardChoiceKind => "选择放入主牌堆的手牌", CoreRuleEngine.HandToDeckPositionChoiceKind => "选择放入主牌堆的位置", CoreRuleEngine.ControlledLegendChoiceKind => "选择变为活跃的传奇", CoreRuleEngine.RegisteredLegendChoiceKind => "选择登记的传奇", "DECK_REFLEXIVE_CREATE" => "决定是否创建强化技能", "DECK_OBSERVATION_BANISH" => "选择是否放逐", "ATTACHMENT_COPY_SELECTION" => "选择复制单位", "MOVEMENT_SELECTION" => "选择移动单位", "MOVEMENT_DESTINATION" => "选择移动目的地", "TARGET_GROUP" => "重选合法目标", "FIRST_DEATH_OCCURRENCE" => "选择首次死亡事件", "TOKEN_HASTE_PAYMENT" => "指示物急速支付", "FLAME_CHOMPERS_DISCARD_REPLACEMENT" when state.PendingRuleChoice.Request.PlayerId == playerId => "支付红色符能打出嚼火者手雷", "HAND_DISCARD_REPLACEMENT_ORDER" => "选择弃置替换顺序", CoreRuleEngine.UnitTokenDestinationChoiceKind => "选择指示物打出位置", CoreRuleEngine.StandbyCapacityChoiceKind => "选择超出容量的待命牌", "COUNTER_TARGET_MANA_PAYMENT" => "决定是否支付法力", "OPTIONAL_SPELL_CONTROL_PAYMENT" => "支付符能或无效化", CoreRuleEngine.ResourceConversionAmountKind => "选择资源转换数量", CoreRuleEngine.ImposedMovementPaymentKind => "支付此次移动费用", CoreRuleEngine.InstructionPowerPaymentKind or CoreRuleEngine.ModeInstructionPaymentKind => "支付结算指令费用", "SPELL_CHOICE_REMAKE" => "为法术做出新的选择", "PRIVATE_HAND_DISCARD" => "选择弃置的手牌", "DESTRUCTION_REPLACEMENT" or "DESTRUCTION_REPLACEMENT_POWER_PAYMENT" => "选择摧毁替换", _ => "做出选择" }) : action == CommandTypes.ChooseCards && state.PendingCardChoice?.ChoiceWindow == CoreRuleEngine.TokenReplacementWindow ? "确认指示物替换" : action == CommandTypes.ChooseCards && state.PendingCardChoice?.ChoiceWindow == CoreRuleEngine.TriggerHandDiscardWindow ? "确认触发技能的弃牌费用" : action == CommandTypes.ChooseCards && state.PendingCardChoice?.ChoiceWindow == CoreRuleEngine.TriggerCostWindow ? "确认触发费用" : action == CommandTypes.ChooseCards && state.PendingCardChoice?.ChoiceWindow is "INSIGHT" or "INSIGHT_ORDER" ? "完成洞察" : action == CommandTypes.ChooseCards && state.PendingCardChoice?.ChoiceWindow is "TRIGGER_CONFIRMATION" or CoreRuleEngine.OptionalTriggerWindow or CoreRuleEngine.TemperedConfirmationWindow ? "确认触发技能" : LabelFor(action),
            enabled,
            enabled ? promptReason : DisabledReasonFor(action, promptReason, hasRequiredChoices),
            sources,
            targets,
            destinations,
            modes,
            optionalCosts,
            metadata,
            selectionSteps,
            commandTemplate,
            ComposerFor(selectionSteps, commandTemplate),
            PresentationFor(action));
    }

    private static IReadOnlyList<ActionPromptChoiceDto>? SourcesFor(
        MatchState state,
        string playerId,
        string action)
    {
        if (!state.PlayerZones.TryGetValue(playerId, out var zones))
        {
            return null;
        }

        return action switch
        {
            CommandTypes.ChooseSeriesBattlefield => ConstructedSeriesDecks.Choices(state, playerId)
                .Select(cardNo => new ActionPromptChoiceDto(cardNo, OfficialCardSourceIdentityGroups.KnownDisplayName(cardNo) ?? cardNo))
                .ToArray(),
            "MULLIGAN" => zones.Hand
                .Where(objectId => IsPromptHandCardControlledByPlayerOrLegacyOwned(state, playerId, objectId))
                .Select(objectId => ObjectChoice(state, objectId, "起手调整候选"))
                .ToArray(),
            "PLAY_CARD" => PlayCardChoices(state, playerId)
                .Select(choice => choice.SourceObjectId)
                .Distinct(StringComparer.Ordinal)
                .Select(objectId => ObjectChoice(state, objectId, "implemented payable PLAY_CARD source"))
                .ToArray(),
            "REVEAL_CARD" => RevealCardSourceRequirements(state, playerId)
                .Select(requirement => requirement.SourceObjectId)
                .Distinct(StringComparer.Ordinal)
                .Select(objectId => ObjectChoice(state, objectId, "face-down standby source"))
                .ToArray(),
            "TAP_RUNE" => zones.Base
                .Where(objectId => IsTapRuneSource(state, playerId, objectId))
                .Select(objectId => ObjectChoice(state, objectId, "ready controlled base rune"))
                .ToArray(),
            "RECYCLE_RUNE" => zones.Base
                .Where(objectId => IsRecycleRuneSource(state, playerId, objectId))
                .Select(objectId => ObjectChoice(state, objectId, "controlled trait base rune"))
                .ToArray(),
            "ACTIVATE_ABILITY" => ActivateAbilitySourceRequirements(state, playerId)
                .Select(requirement => requirement.SourceObjectId)
                .Distinct(StringComparer.Ordinal)
                .Select(objectId => ObjectChoice(state, objectId, "implemented activated ability source"))
                .ToArray(),
            "ASSEMBLE_EQUIPMENT" => AssembleEquipmentSourceRequirements(state, playerId)
                .Select(requirement => requirement.SourceObjectId)
                .Distinct(StringComparer.Ordinal)
                .Select(objectId => ObjectChoice(state, objectId, "implemented assemble equipment source"))
                .ToArray(),
            "DECLARE_BATTLE" => DeclareBattleSourceRequirements(state, playerId)
                .Select(requirement => requirement.SourceObjectId)
                .Distinct(StringComparer.Ordinal)
                .Select(objectId => ObjectChoice(state, objectId, "implemented declare battle attacker source"))
                .ToArray(),
            "LEGEND_ACT" => LegendActionSourceRequirements(state, playerId)
                .Select(requirement => requirement.SourceObjectId)
                .Distinct(StringComparer.Ordinal)
                .Select(objectId => ObjectChoice(state, objectId, "implemented legend action source"))
                .ToArray(),
            _ => null
        };
    }

    private static IReadOnlyList<HideCardPromptRequirement> HideCardSourceRequirements(
        MatchState state,
        string playerId)
    {
        var sources = CoreRuleEngine.StandbyHideSources(state, playerId);
        if (sources.Count == 0) return [];
        var destinationChoices = HideCardDestinationChoicesForState(state, playerId);
        if (destinationChoices.Length == 0) return [];

        var pool = state.RunePools.GetValueOrDefault(playerId, RunePool.Empty);
        var recycles = RecycleRunePaymentResourceChoices(state, playerId, "回收符文获得符能并支付待命布置费用");
        var availableMana = PaymentCostRules.AvailableMana(pool, ManaPaymentPurpose.Other, state);
        var hasTeemo = HasTeemoStandbyHidePermission(state, playerId);
        var taps = hasTeemo && availableMana == 0
            ? AbilityTapRunePaymentChoices(state, playerId, "获得 1 点法力并支付待命布置费用") : [];
        var costChoices = HideCardOptionalCostChoicesForState(state, playerId,
            pool.TotalPower >= 1 || recycles.Count > 0, hasTeemo && (availableMana >= 1 || taps.Count > 0));
        if (costChoices.Length == 0) return [];

        var resources = recycles.Concat(taps).ToArray();
        var byChoice = ActivateAbilityPaymentResourcePowerByChoice(state, recycles);
        var requirements = new List<HideCardPromptRequirement>(sources.Count);
        foreach (var objectId in sources)
        {
            if (!state.CardObjects.TryGetValue(objectId, out var cardObject)
                || string.IsNullOrWhiteSpace(cardObject.CardNo)
                || !CardBehaviorRegistry.TryGetByCardNo(cardObject.CardNo, out var behavior))
            {
                continue;
            }

            requirements.Add(new HideCardPromptRequirement(
                objectId,
                behavior.CardNo,
                behavior.DisplayName,
                destinationChoices,
                costChoices,
                0,
                true,
                null) { PaymentResourceChoices = resources, PaymentResourcePowerByChoice = byChoice });
        }

        return requirements;
    }

    // This shortcut out of standby pays nothing and is submitted without a quote, so it lists only the plays that need
    // neither. PLAY_CARD offers the same cards with their price, their payment and every other choice.
    private static IReadOnlyList<RevealCardPromptRequirement> RevealCardSourceRequirements(MatchState state, string playerId)
    {
        var cache = BuildCacheFor(state)?.RevealCardSources;
        if (cache is not null && cache.TryGetValue(playerId, out var cached)) return cached;
        var result = new List<RevealCardPromptRequirement>();
        foreach (var source in CoreRuleEngine.StandbyPlaySources(state, playerId))
        foreach (var behavior in PlayCardPromptBehaviorsForSource(state, playerId, source))
        {
            var condition = PromptTargetCountConditionApplies(state, playerId, behavior, source);
            var count = PromptMaxTargetCount(state, playerId, behavior, condition, source);
            var destination = behavior.PlaysSourceToBaseAsUnit || behavior.PlaysSourceToBaseAsEquipment
                ? "BATTLEFIELD:" + behavior.StandbyPlayFrom!.Battlefield.ObjectId : StandbyReactionDestination;
            // 811.1.d.1：快捷入口只提交原战场，额外许可给出的其他落点须在完整出牌中选。
            if (destination != StandbyReactionDestination
                && PlayCardDestinationChoicesForBehavior(state, playerId, behavior, source)?.Any(d => d.Id == destination) != true)
                continue;
            var mode = string.IsNullOrEmpty(behavior.Mode) ? StandbyReactionMode : behavior.Mode;
            var targets = BuildPlayCardTargets(state, playerId, behavior, source, null, firstOnly: false,
                freeReveal: (chosen, ward) => CoreRuleEngine.CostsNothingToPlay(state, playerId, behavior, source, chosen, ward));
            // Without a list of combinations no target changes the price, so one look at it is enough.
            if (!targets.HasSelection || targets.Selections.Count == 0
                && !CoreRuleEngine.CostsNothingToPlay(state, playerId, behavior, source, [], 0)) continue;
            var targetChoices = Enumerable.Range(0, count).ToDictionary(i => i.ToString(), i => targets.Choices[i]);
            var unsupported = CoreRuleEngine.UsesDeclaredMovementDestination(behavior) ? "请使用完整出牌面板选择移动计划"
                : behavior.AnyNumberOfTargets ? "请使用完整出牌面板选择任意数量的目标" : null;
            result.Add(new(source, behavior.CardNo, behavior.DisplayName, mode, "从待命打出",
                [new(destination, destination == StandbyReactionDestination ? "结算链" : "待命原战场")],
                [new(StandbyRevealOptionalCost, "免基础费用；额外费用请使用完整出牌面板")],
                targetChoices,
                PromptMinTargetCount(state, playerId, behavior, condition), count,
                PromptTargetScopeForBehavior(behavior), [StandbyRevealOptionalCost], unsupported is null, unsupported)
            {
                LegalTargetSelections = targets.Selections,
                SharedBattlefieldChoicesByTargetObjectId = behavior.TargetsShareBattlefield
                    ? PromptSharedBattlefieldChoices(state, targetChoices.Values.SelectMany(choices => choices))
                    : null
            });
        }
        cache?.Add(playerId, result);
        return result;
    }

    private static ActionPromptChoiceDto[] HideCardOptionalCostChoicesForState(
        MatchState state, string playerId, bool canPayPower, bool canPayTeemoMana)
    {
        var choices = new List<ActionPromptChoiceDto>();
        if (canPayPower) choices.Add(new(StandbyHideOptionalCost, "支付 1 点任意特性符能布置待命"));
        if (canPayTeemoMana) choices.Add(new(StandbyHideTeemoOptionalCost, "支付 1 法力：提莫替换待命布置费用"));
        if (HasFreeStandbyHidePermission(state, playerId)) choices.Add(new(StandbyHideFreeOptionalCost, "免费布置待命", "本回合的结算效果许可"));
        return choices.ToArray();
    }

    private static ActionPromptChoiceDto[] HideCardDestinationChoicesForState(MatchState state, string playerId)
        => CoreRuleEngine.StandbyHideBattlefields(state, playerId).Select(id =>
            new ActionPromptChoiceDto("BATTLEFIELD:" + id, BattlefieldLocationLabel(state, id),
                $"待命容量 {StandbyCapacityRules.Capacity(state, playerId, id)}，剩余 {StandbyCapacityRules.Capacity(state, playerId, id) - StandbyCapacityRules.Occupants(state, id).Length} 个空位")).ToArray();

    private static IReadOnlyList<ActivateAbilityPromptRequirement> ActivateAbilityRequirementsForSource(
        MatchState state,
        string playerId,
        string sourceObjectId)
    {
        if (!state.PlayerZones.TryGetValue(playerId, out var zones)
            || !state.CardObjects.TryGetValue(sourceObjectId, out var cardObject)
            || (!SourceObjectControlledByPlayerOrLegacyOwned(cardObject, playerId)
                && !P4ActivatedAbilityCatalog.GetAll().Any(ability => ability.UsableByAnyPlayerOnOwnTurn
                    && CoreRuleEngine.IsSimpleAbilitySource(state, playerId, sourceObjectId, ability)))
            || cardObject.IsFaceDown)
        {
            return [];
        }

        var requirements = new List<ActivateAbilityPromptRequirement>();
        requirements.AddRange(BorrowedExhaustRequirements(state, playerId, cardObject));
        if (SourceBoonMightRules.CanActivate(state, playerId, cardObject))
        {
            var pool = state.RunePools.GetValueOrDefault(playerId, RunePool.Empty);
            foreach (var ability in SourceBoonMightRules.Abilities(state, cardObject))
                requirements.Add(new(sourceObjectId, ability.Instance.CardNo, ability.Id, "消耗增益",
                    $"消耗我的增益：本回合战力 +{ability.Spec.PowerModifierAmount}", 0, 0, 0,
                    new Dictionary<string, int>(), 0, 0, "无目标",
                    new Dictionary<string, IReadOnlyList<ActionPromptChoiceDto>>(), [], [],
                    new Dictionary<string, IReadOnlyDictionary<string, object?>>(), pool.TotalPower,
                    PlayCardAvailablePowerByTrait(pool, new Dictionary<string, int>()), pool.TotalPower,
                    PlayCardAvailablePowerByTrait(pool, new Dictionary<string, int>()), [], false, false, true, null,
                    AbilityInstanceId: ability.InstanceId, CopyEquipmentObjectId: ability.Instance.Origin?.Equipment.ObjectId));
        }
        if (NamedUnitSwapRules.CanActivate(state, playerId, cardObject))
        {
            var pool = state.RunePools.GetValueOrDefault(playerId, RunePool.Empty);
            foreach (var ability in NamedUnitSwapRules.Abilities(state, cardObject))
            {
                var targets = zones.Base.Concat(zones.Battlefields).Distinct(StringComparer.Ordinal)
                    .Where(id => NamedUnitSwapRules.IsTarget(state, playerId, sourceObjectId, id, ability.Spec))
                    .Order(StringComparer.Ordinal).Select(id => ObjectChoice(state, id, "交换位置")).ToArray();
                if (targets.Length == 0) continue;
                var choices = RecycleRunePaymentResourceChoices(state, playerId, "支付迅捷技能费用");
                var byTrait = ActivateAbilityPaymentResourcePowerByTrait(state, playerId, choices);
                var byChoice = ActivateAbilityPaymentResourcePowerByChoice(state, choices);
                var typed = new Dictionary<string, int> { [ability.Spec.PowerCostTrait!] = ability.Spec.PowerCost!.Value };
                requirements.Add(new(sourceObjectId, ability.Instance.CardNo, ability.Id, "迅捷移动",
                    $"支付 {ability.Spec.ManaCost} 法力与 {ability.Spec.PowerCost} {RuneTraitLabel(ability.Spec.PowerCostTrait!)}符能：与受控的{ability.Spec.TargetUnitName}交换位置",
                    ability.Spec.ManaCost!.Value, 0, 0, typed, 1, 1, ability.Spec.TargetUnitName!,
                    new Dictionary<string, IReadOnlyList<ActionPromptChoiceDto>> { ["0"] = targets }, [], choices, byChoice,
                    pool.TotalPower, PlayCardAvailablePowerByTrait(pool, new Dictionary<string, int>()),
                    new RunePaymentReachability(pool, byTrait).MaximumTotal, PlayCardAvailablePowerByTrait(pool, byTrait), [],
                    false, false, true, null, AbilityInstanceId: ability.InstanceId,
                    CopyEquipmentObjectId: ability.Instance.Origin?.Equipment.ObjectId));
            }
        }
        if (EmpowerRules.CanActivate(state, playerId, cardObject))
        {
            var pool = PaymentCostRules.PowerPoolForPurpose(state.RunePools.GetValueOrDefault(playerId, RunePool.Empty),
                CoreRuleEngine.PowerPurposeForActivatedAbility(cardObject));
            var runes = EmpowerRules.ControlledRunes(state, playerId);
            foreach (var ability in EmpowerRules.Abilities(state, cardObject))
            {
                if (ability.Cost.Exhaust && cardObject.IsExhausted) continue;
                var cost = ability.Cost;
                var requiredDiscard = EmpowerRules.RequiresHandDiscard(cost);
                var requiredDestruction = EmpowerRules.RequiresFriendlyUnitDestruction(cost);
                var requiresAdditional = requiredDiscard || requiredDestruction;
                var additionalCosts = requiredDiscard ? CoreRuleEngine.EmpowerHandDiscardCostChoices(state, playerId, sourceObjectId, cost)
                    .Select(id => new ActionPromptChoiceDto("DISCARD_HAND_CARD:" + id, $"弃置 {PromptHandCardLabel(state, id)}：支付强化费用", ObjectIds: [id])).ToArray()
                    : requiredDestruction ? CoreRuleEngine.EmpowerFriendlyUnitDestructionCostChoices(state, playerId, cost)
                        .Select(id => new ActionPromptChoiceDto(DestroyFriendlyUnitAdditionalCostPrefix + id,
                            $"摧毁 {ObjectChoice(state, id, "friendly unit cost").Label}：支付强化费用", ObjectIds: [id])).ToArray() : [];
                if (requiresAdditional && additionalCosts.Length == 0) continue;
                var mana = Math.Max(0, EmpowerRules.Mana(ability.Spec, cost, runes)
                    - CoreRuleEngine.EquipmentAbilityManaReduction(state, playerId, sourceObjectId));
                var costLabels = new List<string>();
                if (mana > 0) costLabels.Add($"{mana}法力");
                if (cost.Power > 0) costLabels.Add($"{cost.Power}任意符能");
                costLabels.AddRange(cost.TypedPower.Select(p => $"{p.Value}{RuneTraitLabel(p.Key)}符能"));
                if (cost.Exhaust) costLabels.Add("横置");
                if (requiresAdditional) costLabels.Add(cost.AdditionalCost);
                var label = $"强化（{(costLabels.Count == 0 ? "0" : string.Join("＋", costLabels))}）";
                var choices = RecycleRunePaymentResourceChoices(state, playerId, "payment resource action: recycle rune for empower");
                var byTrait = ActivateAbilityPaymentResourcePowerByTrait(state, playerId, choices);
                var byChoice = ActivateAbilityPaymentResourcePowerByChoice(state, choices);
                requirements.Add(new(sourceObjectId, ability.Instance.CardNo, ability.Id, "强化", label,
                    mana, cost.Power, 0, cost.TypedPower, 0, 0, "无目标",
                    new Dictionary<string, IReadOnlyList<ActionPromptChoiceDto>>(), additionalCosts, choices, byChoice,
                    pool.TotalPower, PlayCardAvailablePowerByTrait(pool, new Dictionary<string, int>()),
                    new RunePaymentReachability(pool, byTrait).MaximumTotal, PlayCardAvailablePowerByTrait(pool, byTrait), [],
                    cost.Exhaust, false, true, null, AbilityInstanceId: ability.InstanceId,
                    CopyEquipmentObjectId: ability.Instance.Origin?.Equipment.ObjectId,
                    AdditionalCostChoices: requiresAdditional ? additionalCosts : null, RequiredAdditionalCostChoiceCount: requiresAdditional ? 1 : 0));
            }
        }
        if (CoreRuleEngine.CanActivateOrdinaryPowerAbility(state, playerId))
        {
            var pool = PaymentCostRules.PowerPoolForPurpose(state.RunePools.GetValueOrDefault(playerId, RunePool.Empty),
                CoreRuleEngine.PowerPurposeForActivatedAbility(cardObject));
            foreach (var grant in CoreRuleEngine.TemporaryActivations(state, playerId, cardObject))
            {
                var definition = CoreRuleEngine.TemporaryActivationDefinition(grant)!;
                var choices = RecycleRunePaymentResourceChoices(state, playerId, "支付本回合获得的技能");
                var byTrait = ActivateAbilityPaymentResourcePowerByTrait(state, playerId, choices);
                requirements.Add(new(sourceObjectId, AttachedRuleTextRules.Face(cardObject)!,
                    CoreRuleEngine.TemporaryActivationId(grant), "本回合获得的技能", $"{definition.GenericPowerCost}任意符能：让我变为活跃状态",
                    0, definition.GenericPowerCost, 0, new Dictionary<string, int>(), 0, 0, "无目标",
                    new Dictionary<string, IReadOnlyList<ActionPromptChoiceDto>>(), [], choices,
                    ActivateAbilityPaymentResourcePowerByChoice(state, choices),
                    pool.TotalPower, PlayCardAvailablePowerByTrait(pool, new Dictionary<string, int>()),
                    new RunePaymentReachability(pool, byTrait).MaximumTotal, PlayCardAvailablePowerByTrait(pool, byTrait),
                    [], false, false, true, null));
            }
        }
        if (SelfMightRules.CanActivate(state, playerId, cardObject))
        {
            var pool = state.RunePools.GetValueOrDefault(playerId, RunePool.Empty);
            foreach (var ability in SelfMightRules.Abilities(state, cardObject))
            {
                var choices = RecycleRunePaymentResourceChoices(state, playerId, "支付技能费用");
                var byTrait = ActivateAbilityPaymentResourcePowerByTrait(state, playerId, choices);
                var byChoice = ActivateAbilityPaymentResourcePowerByChoice(state, choices);
                requirements.Add(new(sourceObjectId, ability.Instance.CardNo, ability.Id, "战力",
                    $"支付 {ability.Spec.ManaCost} 法力：本回合战力 +{ability.Spec.PowerModifierAmount}",
                    ability.Spec.ManaCost!.Value, 0, 0, new Dictionary<string, int>(), 0, 0, "无目标",
                    new Dictionary<string, IReadOnlyList<ActionPromptChoiceDto>>(), [], choices, byChoice,
                    pool.TotalPower, PlayCardAvailablePowerByTrait(pool, new Dictionary<string, int>()),
                    new RunePaymentReachability(pool, byTrait).MaximumTotal, PlayCardAvailablePowerByTrait(pool, byTrait), [],
                    false, false, true, null, AbilityInstanceId: ability.InstanceId,
                    CopyEquipmentObjectId: ability.Instance.Origin?.Equipment.ObjectId));
            }
        }
        if (RecycleMightRules.CanActivate(state, playerId, cardObject))
        {
            var choices = CoreRuleEngine.RecycleMightCostChoices(state, playerId)
                .Select(id => new ActionPromptChoiceDto("RECYCLE_GRAVEYARD_CARD:" + id,
                    $"回收 {ObjectChoice(state, id, "graveyard card cost").Label}：支付技能费用", ObjectIds: [id])).ToArray();
            if (choices.Length > 0)
            {
                var pool = state.RunePools.GetValueOrDefault(playerId, RunePool.Empty);
                foreach (var ability in RecycleMightRules.Abilities(state, cardObject))
                    requirements.Add(new(sourceObjectId, ability.Instance.CardNo, ability.Id, "回收废牌",
                        $"回收一张废牌：来源本回合战力 +{ability.Spec.PowerModifierAmount}", 0, 0, 0,
                        new Dictionary<string, int>(), 0, 0, "无目标",
                        new Dictionary<string, IReadOnlyList<ActionPromptChoiceDto>>(), choices, [],
                        new Dictionary<string, IReadOnlyDictionary<string, object?>>(), pool.TotalPower,
                        PlayCardAvailablePowerByTrait(pool, new Dictionary<string, int>()), pool.TotalPower,
                        PlayCardAvailablePowerByTrait(pool, new Dictionary<string, int>()), [], false, false, true, null,
                        AbilityInstanceId: ability.InstanceId, CopyEquipmentObjectId: ability.Instance.Origin?.Equipment.ObjectId,
                        AdditionalCostChoices: choices, RequiredAdditionalCostChoiceCount: 1));
            }
        }
        foreach (var ability in P4ActivatedAbilityCatalog.GetAll().Select(printed =>
            CoreRuleEngine.BattlefieldAdjustedAbility(state, playerId, sourceObjectId, printed)))
        {
            if (!AttachedRuleTextRules.ActivatedInstances(state, cardObject, ability).Any()
                || !ActivateAbilitySourceMatches(ability, zones, sourceObjectId, cardObject)
                || (ability.RequiresBattlefieldSource && !ability.UsableByAnyPlayerOnOwnTurn
                    && !zones.Battlefields.Contains(sourceObjectId, StringComparer.Ordinal))
                || (ability.ExhaustsSourceAsCost && cardObject.IsExhausted)
                || P4ActivatedAbilityCatalog.IsBlueSentinelResourceAbility(ability.AbilityId)
                || ability.Kind == "TRIGGERED_RESOURCE"
                || (string.Equals(ability.AbilityId, P4ActivatedAbilityCatalog.EzrealBlueSwiftMoveAbilityId, StringComparison.Ordinal)
                    && !IsPromptEzrealBlueSwiftMoveSource(state, playerId, sourceObjectId, cardObject)))
            {
                continue;
            }

            if (ability.IsResourceSkill && ability.AbilityId != P4ActivatedAbilityCatalog.MalzaharResourceAbilityId
                && ResourceQuantityRules.ConversionPrefix(ability.AbilityId) is null
                && !CoreRuleEngine.ResourceAbilityAmountsSupported(state, playerId, ability, [], sourceObjectId)) continue;
            if (!CanPromptActivateAbilityInCurrentWindow(state, playerId, ability))
            {
                continue;
            }
            if (P4ActivatedAbilityCatalog.IsOrdinaryTargetedExhaustAbility(ability)
                && !CoreRuleEngine.IsPowerAbilitySource(state, playerId, sourceObjectId, ability)) continue;
            if (ability.SimpleEffect is not null
                && !CoreRuleEngine.IsSimpleAbilitySource(state, playerId, sourceObjectId, ability)) continue;

            var targetChoicesByIndex = ActivateAbilityTargetChoicesByIndex(state, playerId, sourceObjectId, ability);
            if (ability.RequiredTargetCount > 0
                && Enumerable.Range(0, ability.RequiredTargetCount)
                    .Any(index => !targetChoicesByIndex.TryGetValue(index.ToString(System.Globalization.CultureInfo.InvariantCulture), out var choices)
                        || choices.Count == 0))
            {
                continue;
            }

            var runePool = state.RunePools.TryGetValue(playerId, out var currentPool)
                ? currentPool
                : RunePool.Empty;
            var paymentResourceChoices = ActivateAbilityPaymentResourceChoices(state, playerId, ability);
            var paymentResourcePowerByTrait = ActivateAbilityPaymentResourcePowerByTrait(state, playerId, paymentResourceChoices);
            var paymentResourcePowerByChoice = ActivateAbilityPaymentResourcePowerByChoice(state, paymentResourceChoices);
            var isResourceConversionAbility = P4ActivatedAbilityCatalog.IsResourceConversionEquipmentAbility(ability.AbilityId);
            var honeyfruitLevelSixChoices = ActivateAbilityHoneyfruitLevelSixChoices(state, playerId, sourceObjectId, ability);
            (bool ManaToPower, int Maximum, int WithPaymentResources)? conversion = null;
            IReadOnlyList<ActionPromptChoiceDto> conversionOptionalCostChoices = [];
            if (ResourceQuantityRules.ConversionPrefix(ability.AbilityId) is { } prefix)
            {
                if (!ResourceQuantityRules.TryConversionMaximum(runePool, ability.AbilityId, out var maximum, state)) continue;
                var manaToPower = ability.AbilityId == P4ActivatedAbilityCatalog.AncientSteleResourceAbilityId;
                conversion = (manaToPower, maximum, maximum);
                conversionOptionalCostChoices = ResourceConversionChoices(prefix, maximum,
                    manaToPower ? "转换法力为费用符能" : "转换任意特性符能为法力");
                if (!manaToPower && ResourceQuantityRules.CanChooseTraits(runePool, maximum))
                    conversionOptionalCostChoices = [.. conversionOptionalCostChoices,
                        new(prefix + ResourceQuantityRules.ByTrait, ResourceQuantityRules.ByTraitLabel)];
            }

            var powerCostByTrait = P4ActivatedAbilityCatalog.PowerCostByTraitForAbility(ability);
            var spellshieldTaxPowerByTargetObjectId = ActivateAbilitySpellshieldTaxPowerByTargetObjectId(state, playerId, ability, targetChoicesByIndex);
            var renataGoldExtraManaAvailable = P4ActivatedAbilityCatalog.IsGoldTokenResourceAbility(ability.AbilityId)
                && CoreRuleEngine.RenataGoldBonusActive(state, playerId);
            var azirArmamentReattachChoicesByTargetObjectId = string.Equals(
                    ability.AbilityId,
                    P4ActivatedAbilityCatalog.AzirSwiftSwapAbilityId,
                    StringComparison.Ordinal)
                ? AzirArmamentReattachChoicesByTargetObjectId(state, playerId, targetChoicesByIndex)
                : new Dictionary<string, IReadOnlyList<ActionPromptChoiceDto>>(StringComparer.Ordinal);
            var powerPool = conversion is not null ? runePool
                : PaymentCostRules.PowerPoolForPurpose(runePool, CoreRuleEngine.PowerPurposeForActivatedAbility(ability));
            var availablePowerByTrait = PlayCardAvailablePowerByTrait(
                powerPool,
                new Dictionary<string, int>(StringComparer.Ordinal));
            var availablePowerByTraitWithPaymentResources = PlayCardAvailablePowerByTrait(
                powerPool,
                paymentResourcePowerByTrait);

            var requirement = new ActivateAbilityPromptRequirement(
                sourceObjectId,
                cardObject.CardNo ?? ability.SourceCardNo,
                ability.AbilityId,
                ActivateAbilityDisplayName(ability),
                ActivateAbilityLabel(ability),
                ability.ManaCost,
                ability.PowerCost,
                ability.ExperienceCost,
                powerCostByTrait,
                ability.RequiredTargetCount,
                azirArmamentReattachChoicesByTargetObjectId.Values.Any(choices => choices.Count > 0) ? 2 : ability.MaximumTargetCount ?? ability.RequiredTargetCount,
                ActivateAbilityTargetScopeLabel(ability),
                targetChoicesByIndex,
                isResourceConversionAbility
                    ? conversionOptionalCostChoices
                    : honeyfruitLevelSixChoices.Count > 0
                            ? honeyfruitLevelSixChoices
                            : paymentResourceChoices,
                isResourceConversionAbility ? [] : paymentResourceChoices,
                isResourceConversionAbility
                    ? new Dictionary<string, IReadOnlyDictionary<string, object?>>(StringComparer.Ordinal)
                    : paymentResourcePowerByChoice,
                powerPool.TotalPower,
                availablePowerByTrait,
                new RunePaymentReachability(powerPool, paymentResourcePowerByTrait).MaximumTotal,
                availablePowerByTraitWithPaymentResources,
                [],
                ability.ExhaustsSourceAsCost,
                ability.IsResourceSkill,
                true,
                null,
                spellshieldTaxPowerByTargetObjectId,
                renataGoldExtraManaAvailable,
                renataGoldExtraManaAvailable ? P4ActivatedAbilityCatalog.GoldTokenRenataBonusMana : 0,
                azirArmamentReattachChoicesByTargetObjectId,
                AdditionalCostChoices: CoreRuleEngine.SimpleActivationHasAdditionalCost(ability)
                    ? CoreRuleEngine.SimpleActivationAdditionalCostChoices(state, playerId, sourceObjectId, ability).Select(id =>
                        id.StartsWith("DISCARD_HAND_CARD:", StringComparison.Ordinal)
                            ? new ActionPromptChoiceDto(id, "弃置" + ObjectChoice(state, id["DISCARD_HAND_CARD:".Length..], "费用").Label,
                                ability.SimpleEffect?.DiscardsHandCardAsCost == true ? "弃置手牌以支付技能费用" : "弃置装备以支付技能费用")
                            : id.StartsWith(CoreRuleEngine.ExhaustFriendlyUnitOptionalCostPrefix, StringComparison.Ordinal)
                                ? new ActionPromptChoiceDto(id, "让" + ObjectChoice(state, id[CoreRuleEngine.ExhaustFriendlyUnitOptionalCostPrefix.Length..], "费用").Label + "变为休眠状态",
                                "让友方单位变为休眠状态以支付技能费用", [id[CoreRuleEngine.ExhaustFriendlyUnitOptionalCostPrefix.Length..]])
                            : new ActionPromptChoiceDto(id, "摧毁" + ObjectChoice(state, id[CoreRuleEngine.DestroyFriendlyPermanentAdditionalCostPrefix.Length..], "费用").Label,
                                "摧毁友方物体以支付技能费用", [id[CoreRuleEngine.DestroyFriendlyPermanentAdditionalCostPrefix.Length..]])).ToArray() : null,
                RequiredAdditionalCostChoiceCount: CoreRuleEngine.SimpleActivationHasAdditionalCost(ability) ? 1 : 0,
                MovesToExhaustedCostUnit: ability.SimpleEffect?.MovesToExhaustedCostUnit == true,
                Conversion: conversion);
            foreach (var instance in AttachedRuleTextRules.ActivatedInstances(state, cardObject, ability))
            {
                var copyId = instance.Origin is null ? null : instance.Id;
                if (ability.SimpleEffect is not null
                    && !CoreRuleEngine.SimpleActivationInstanceAvailable(state, cardObject, ability, playerId, instance)) continue;
                if (ability.AbilityId == P4ActivatedAbilityCatalog.AzirSwiftSwapAbilityId
                    && state.UntilEndOfTurnEffects.Contains(P4ActivatedAbilityCatalog.AzirSwiftSwapUsedThisTurnEffectId(
                        playerId, sourceObjectId, cardObject.ObjectGeneration, copyId), StringComparer.Ordinal)) continue;
                requirements.Add(requirement with { CardNo = instance.CardNo, AbilityInstanceId = copyId, CopyEquipmentObjectId = instance.Origin?.Equipment.ObjectId,
                    AbilityLabel = copyId is null ? requirement.AbilityLabel
                        : $"{requirement.AbilityLabel}（{ObjectChoice(state, instance.Origin!.Equipment.ObjectId, "copied printed rules text").Label}复制技能）" });
            }
        }

        return requirements
            .Select(requirement => WithAbilityRunePaymentResources(state, playerId, requirement))
            .OfType<ActivateAbilityPromptRequirement>()
            .ToArray();
    }

    private static IReadOnlyList<LegendActionPromptRequirement> LegendActionSourceRequirements(
        MatchState state,
        string playerId)
    {
        if (!state.PlayerZones.TryGetValue(playerId, out var zones))
        {
            return [];
        }

        return zones.LegendZone
            .Where(objectId => state.CardObjects.TryGetValue(objectId, out var legendObject)
                && !legendObject.IsExhausted
                && SourceObjectControlledByPlayerOrLegacyOwned(legendObject, playerId))
            .SelectMany(objectId => LegendActionRequirementsForSource(state, playerId, objectId))
            .ToArray();
    }

    private static IReadOnlyList<LegendActionPromptRequirement> LegendActionRequirementsForSource(
        MatchState state,
        string playerId,
        string sourceObjectId)
    {
        if (!state.CardObjects.TryGetValue(sourceObjectId, out var sourceState)
            || string.IsNullOrWhiteSpace(sourceState.CardNo))
        {
            return [];
        }

        var requirements = new List<LegendActionPromptRequirement>();
        foreach (var ability in ImplementedLegendActionAbilities())
        {
            if (!LegendActionSourceHasAbility(state, playerId, sourceState.CardNo, ability)
                || !LegendActionTimingAllowed(state, playerId, ability)
                || !LegendActionPrerequisitesMet(state, playerId, ability)
                || ability.RequiresEmpoweredSource && !sourceState.IsEmpowered)
            {
                continue;
            }

            var targetChoicesByIndex = LegendActionTargetChoicesByIndex(state, playerId, ability);
            var requiredTargetCount = ability.RequiredTargetCount;
            if (ability.RequiresAnyEquipmentTarget
                && (!targetChoicesByIndex.TryGetValue("0", out var equipmentChoices) || equipmentChoices.Count < requiredTargetCount))
                continue;
            if (requiredTargetCount > 0
                && Enumerable.Range(0, requiredTargetCount)
                    .Any(targetIndex => !targetChoicesByIndex.TryGetValue(targetIndex.ToString(System.Globalization.CultureInfo.InvariantCulture), out var choices)
                        || choices.Count == 0))
            {
                continue;
            }

            var manaCost = ResolveLegendActionManaCost(state, playerId, ability);
            var requiredCosts = LegendActionRequiredCostTokens(manaCost, ability);
            var optionalCostChoices = ability.BanishesGraveyardPermanentAsCost
                ? LegendGraveyardBanishCostRules.Choices(state, playerId).Select(cost => new ActionPromptChoiceDto(
                    cost, "放逐废牌堆中的单位或装备", cost[LegendGraveyardBanishCostRules.Prefix.Length..])).ToArray()
                : requiredCosts.Select(cost => new ActionPromptChoiceDto(cost, LegendActionCostLabel(cost))).ToArray();
            if (ability.BanishesGraveyardPermanentAsCost && optionalCostChoices.Length == 0) continue;
            var spellshieldByTarget = ability.RequiresAnyUnitTarget || ability.RequiresAnyEquipmentTarget || ability.RequiresOwnedTeemoUnitTarget
                ? targetChoicesByIndex["0"].ToDictionary(choice => choice.Id,
                    choice => SpellshieldTaxPowerForTarget(state, playerId, choice.Id), StringComparer.Ordinal)
                : null;
            var requirement = new LegendActionPromptRequirement(
                sourceObjectId,
                sourceState.CardNo ?? string.Empty,
                ability.AbilityId,
                ability.DisplayName,
                LegendActionAbilityLabel(ability),
                manaCost,
                ability.ExperienceCost,
                ability.RequiredTargetCount,
                ability.RequiredTargetCount,
                LegendActionTargetScopeLabel(ability),
                targetChoicesByIndex,
                optionalCostChoices,
                requiredCosts,
                LegendActionTimingLabel(ability.TimingKind),
                true,
                true,
                null,
                ability.PowerCost,
                spellshieldByTarget, ability.BanishesGraveyardPermanentAsCost ? 1 : 0);

            requirement = WithLegendRunePaymentResources(state, playerId, requirement);
            if (CanPayLegendActionRequirement(state, playerId, requirement))
            {
                requirements.Add(requirement);
            }
        }

        return requirements;
    }

    private static IReadOnlyList<LegendActionAbilityDefinition> ImplementedLegendActionAbilities()
    {
        return [
            new(LegendActionAbilityCatalog.ZedLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(LegendActionAbilityCatalog.ZedLegendAbilityId),
                "影流之主传奇弃牌抽牌技能", 0, 0, string.Empty, 0, false, "LEGEND_DISCARD_DRAW",
                TimingKind: LegendActionTimingKinds.QuickOpen, RequiresEmpoweredSource: true),
            new(LegendActionAbilityCatalog.KennenLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(LegendActionAbilityCatalog.KennenLegendAbilityId),
                "狂暴之心传奇强攻技能", 0, 0, string.Empty, 1, false, "LEGEND_GRANT_UNIT_KEYWORD",
                TimingKind: LegendActionTimingKinds.QuickOpen, RequiresAnyUnitTarget: true, RequiresEmpoweredSource: true),
            new(LegendActionAbilityCatalog.JayceLegendReadyOneAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(LegendActionAbilityCatalog.JayceLegendReadyOneAbilityId),
                "未来守护者传奇装备活跃技能", 1, 0, "SPEND_MANA:1", 1, false, "LEGEND_READY_EQUIPMENT",
                RequiresAnyEquipmentTarget: true),
            new(LegendActionAbilityCatalog.JayceLegendReadyTwoAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(LegendActionAbilityCatalog.JayceLegendReadyTwoAbilityId),
                "未来守护者传奇双装备活跃技能", 1, 0, "SPEND_MANA:1", 2, false, "LEGEND_READY_EQUIPMENT",
                RequiresEmpoweredSource: true, RequiresAnyEquipmentTarget: true),
            new(LegendActionAbilityCatalog.MelLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(LegendActionAbilityCatalog.MelLegendAbilityId),
                "流光镜影传奇减战力技能", 0, 0, string.Empty, 1, false, "LEGEND_UNIT_POWER_MODIFIER",
                RequiresBattlefieldTarget: true, RequiresAnyUnitTarget: true, RequiresEmpoweredSource: true),
            new(LegendActionAbilityCatalog.TimeAssassinLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(LegendActionAbilityCatalog.TimeAssassinLegendAbilityId),
                "时间刺客传奇下一名单位减费技能", 0, 0, string.Empty, 0, false,
                "LEGEND_TIME_ASSASSIN_NEXT_UNIT_REDUCTION", RequiresEmpoweredSource: true),
            new(LegendActionAbilityCatalog.KsanteLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(LegendActionAbilityCatalog.KsanteLegendAbilityId),
                "纳祖芒荣耀传奇动态强攻技能", 1, 0, "SPEND_MANA:1", 1, true, "LEGEND_GRANT_UNIT_KEYWORD"),
            new(LegendActionAbilityCatalog.ZiggsLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(LegendActionAbilityCatalog.ZiggsLegendAbilityId),
                "爆破鬼才传奇炸弹技能", 1, 0, "SPEND_MANA:1", 1, false,
                "LEGEND_CREATE_BATTLEFIELD_EQUIPMENT_TOKEN", PowerCost: 1,
                CreatedBattlefieldEquipmentTokenCardNo: P6TokenFactoryCatalog.BombTokenCardNo),
            new(LegendActionAbilityCatalog.AmbessaLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(LegendActionAbilityCatalog.AmbessaLegendAbilityId),
                "铁血狼母传奇活跃单位技能", 0, 0, string.Empty, 1, false, "LEGEND_READY_UNIT",
                PowerCost: 1, RequiresAnyUnitTarget: true, RequiresEmpoweredSource: true),
            new(LegendActionAbilityCatalog.AkaliLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(LegendActionAbilityCatalog.AkaliLegendAbilityId),
                "离群之刺传奇迅捷移动技能", 0, 0, string.Empty, 1, true, "LEGEND_MOVE_DUEL_UNIT",
                RequiresBattlefieldTarget: true, TimingKind: LegendActionTimingKinds.QuickOpen),
            new(LegendActionAbilityCatalog.ShenLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(LegendActionAbilityCatalog.ShenLegendAbilityId),
                "暮光之眼传奇壁垒技能", 0, 0, string.Empty, 1, true, "LEGEND_GRANT_UNIT_KEYWORD",
                TimingKind: LegendActionTimingKinds.QuickOpen),
            new(
                YasuoLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(YasuoLegendAbilityId),
                "亚索传奇移动技能",
                2,
                0,
                "SPEND_MANA:2",
                1,
                true,
                "MOVE_FRIENDLY_UNIT"),
            new(
                LeeSinLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(LeeSinLegendAbilityId),
                "李青传奇增益技能",
                1,
                0,
                "SPEND_MANA:1",
                1,
                true,
                "GRANT_BOON"),
            new(
                PoppyLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(PoppyLegendAbilityId),
                "波比传奇抽牌技能",
                0,
                3,
                "SPEND_EXPERIENCE:3",
                0,
                false,
                "DRAW_ONE"),
            new(
                ViktorLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(ViktorLegendAbilityId),
                "维克托传奇随从技能",
                1,
                0,
                "SPEND_MANA:1",
                0,
                false,
                "CREATE_MINION"),
            new(
                MissFortuneLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(MissFortuneLegendAbilityId),
                "赏金猎人传奇游走技能",
                0,
                0,
                string.Empty,
                1,
                false,
                "GRANT_ROAM", RequiresAnyUnitTarget: true),
            new(
                KhazixLegendBoonAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(KhazixLegendBoonAbilityId),
                "卡兹克传奇增益技能",
                0,
                1,
                "SPEND_EXPERIENCE:1",
                1,
                false,
                "GRANT_BOON", RequiresAnyUnitTarget: true),
            new(
                KhazixLegendMoveAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(KhazixLegendMoveAbilityId),
                "卡兹克传奇休眠单位移动技能",
                0,
                2,
                "SPEND_EXPERIENCE:2",
                1,
                true,
                "MOVE_FRIENDLY_UNIT",
                RequiresBattlefieldTarget: true,
                RequiresExhaustedTarget: true),
            new(
                PykeLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(PykeLegendAbilityId),
                "派克传奇召回金币技能",
                1,
                0,
                "SPEND_MANA:1",
                1,
                true,
                "RETURN_BATTLEFIELD_UNIT_AND_CREATE_COIN",
                RequiresBattlefieldTarget: true),
            new(
                JaxLegendAttachAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(JaxLegendAttachAbilityId),
                "武器大师传奇贴附技能",
                1,
                0,
                "SPEND_MANA:1",
                2,
                true,
                "ATTACH_ARMAMENT",
                RequiresArmamentSecondTarget: true,
                RequiresUnattachedArmamentSecondTarget: true),
            new(
                JaxLegendReattachAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(JaxLegendReattachAbilityId),
                "武器大师传奇重贴附技能",
                0,
                0,
                string.Empty,
                2,
                true,
                "REATTACH_ARMAMENT",
                RequiresArmamentSecondTarget: true,
                RequiresAttachedArmamentSecondTarget: true),
            new(
                BattlefieldGrantedLegendAttachArmamentAbilityId,
                [],
                "魄罗熔炉传奇贴附技能",
                0,
                0,
                string.Empty,
                2,
                true,
                "ATTACH_ARMAMENT",
                RequiresArmamentSecondTarget: true,
                RequiredControlledBattlefieldStaticAbilityKind: StaticAbilityKinds.BattlefieldGrantLegendAttachArmament),
            new(
                DariusLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(DariusLegendAbilityId),
                "诺克萨斯之手传奇鼓舞技能",
                0,
                0,
                string.Empty,
                0,
                false,
                "GAIN_MANA",
                RequiresPlayedAnotherCardThisTurn: true,
                ManaGainAmount: 1,
                TimingKind: LegendActionTimingKinds.ResourceAction),
            new(
                DianaLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(DianaLegendAbilityId),
                "皎月女神传奇法术对决法力技能",
                0,
                0,
                string.Empty,
                0,
                false,
                "GAIN_DUEL_MANA",
                ManaGainAmount: 1,
                TimingKind: LegendActionTimingKinds.ResourceAction),
            new(
                KaisaLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(KaisaLegendAbilityId),
                "虚空之女传奇法术反应符能技能",
                0,
                0,
                string.Empty,
                0,
                false,
                "GAIN_POWER",
                PowerGainAmount: 1,
                TimingKind: LegendActionTimingKinds.ResourceAction,
                GrantedPowerPurpose: PowerPaymentPurpose.PlaySpell),
            new(
                OrnnLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(OrnnLegendAbilityId),
                "山隐之焰传奇装备反应符能技能",
                0,
                0,
                string.Empty,
                0,
                false,
                "GAIN_POWER",
                PowerGainAmount: 1,
                TimingKind: LegendActionTimingKinds.ResourceAction,
                GrantedPowerPurpose: PowerPaymentPurpose.Equipment),
            new(LegendActionAbilityCatalog.MordekaiserLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(LegendActionAbilityCatalog.MordekaiserLegendAbilityId),
                "铁铠冥魂传奇反应符能技能", 0, 0, string.Empty, 0, false, "GAIN_POWER",
                PowerGainAmount: 1, TimingKind: LegendActionTimingKinds.ResourceAction,
                BanishesGraveyardPermanentAsCost: true),
            new(
                RenektonLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(RenektonLegendAbilityId),
                "荒漠屠夫传奇单位法力技能",
                0, 0, string.Empty, 0, false, "GAIN_UNIT_ONLY_MANA",
                ManaGainAmount: 2, TimingKind: LegendActionTimingKinds.ResourceAction, PowerCost: 2),
            new(
                EzrealLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(EzrealLegendAbilityId),
                "探险家传奇反应抽牌技能",
                0,
                0,
                string.Empty,
                0,
                false,
                "DRAW_ONE",
                TimingKind: LegendActionTimingKinds.ReactionWindow,
                RequiresEzrealEnemyTargetsThisTurn: true),
            new(
                TeemoLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(TeemoLegendAbilityId),
                "迅捷斥候传奇召回技能",
                1,
                0,
                "SPEND_MANA:1",
                1,
                false,
                "RETURN_OWNED_TEEMO_UNIT_TO_HAND",
                RequiresOwnedTeemoUnitTarget: true),
            new(
                LegendActionAbilityCatalog.AzirLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(LegendActionAbilityCatalog.AzirLegendAbilityId),
                "沙漠皇帝传奇沙兵技能",
                1,
                0,
                "SPEND_MANA:1",
                0,
                false,
                "CREATE_SAND_SOLDIER",
                RequiresPlayedArmamentThisTurn: true),
            new(
                LilliaLegendAbilityId,
                LegendActionAbilityCatalog.SourceCardNosForAbility(LilliaLegendAbilityId),
                "莉莉娅传奇精灵技能",
                LilliaLegendBaseManaCost,
                0,
                string.Empty,
                0,
                false,
                "CREATE_FAERIE",
                ManaCostReductionKind: LegendActionManaCostReductionKinds.FriendlyEphemeralFieldObjects)
        ];
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<ActionPromptChoiceDto>> LegendActionTargetChoicesByIndex(
        MatchState state,
        string playerId,
        LegendActionAbilityDefinition ability)
    {
        if (ability.RequiredTargetCount == 0)
        {
            return new Dictionary<string, IReadOnlyList<ActionPromptChoiceDto>>(StringComparer.Ordinal);
        }

        var result = new Dictionary<string, IReadOnlyList<ActionPromptChoiceDto>>(StringComparer.Ordinal);
        if (ability.CreatedBattlefieldEquipmentTokenCardNo.Length > 0)
        {
            result["0"] = state.CardObjects.Keys
                .Where(id => BattlefieldLocalRules.Battlefield(state, id) is not null)
                .Order(StringComparer.Ordinal).Select(id => ObjectChoice(state, id, "战场")).ToArray();
            return result;
        }
        if (ability.RequiresAnyEquipmentTarget)
        {
            var equipment = state.PlayerZones.Values.SelectMany(z => z.Base.Concat(z.Battlefields))
                .Distinct(StringComparer.Ordinal)
                .Where(id => CoreRuleEngine.IsLegendEquipmentReadyTarget(state, playerId, id)).ToArray();
            var choices = PayableLegendTargets(state, playerId, ability, equipment)
                .Select(id => ObjectChoice(state, id, "场上的装备")).ToArray();
            for (var index = 0; index < ability.RequiredTargetCount; index++)
                result[index.ToString(System.Globalization.CultureInfo.InvariantCulture)] = choices;
            return result;
        }
        if (ability.RequiresAnyUnitTarget)
        {
            var units = state.PlayerZones.Values.SelectMany(z => z.Base.Concat(z.Battlefields))
                .Distinct(StringComparer.Ordinal)
                .Where(id => CoreRuleEngine.IsLegendUnitEffectTarget(state, playerId, id, ability.RequiresBattlefieldTarget)).ToArray();
            result["0"] = PayableLegendTargets(state, playerId, ability, units)
                .Select(id => ObjectChoice(state, id, LegendActionTargetScopeLabel(ability))).ToArray();
            return result;
        }
        if (ability.RequiresArmamentSecondTarget)
        {
            result["0"] = LegendActionFriendlyUnitTargetChoices(state, playerId, ability).ToArray();
            result["1"] = PublicBoardObjects(state)
                .Where(id => CoreRuleEngine.IsControlledArmamentTarget(state, playerId, id,
                    ability.RequiresUnattachedArmamentSecondTarget, ability.RequiresAttachedArmamentSecondTarget))
                .Select(id => ObjectChoice(state, id, "受控武装目标")).ToArray();
            KeepDistinctAttachmentTargets(result);
            return result;
        }

        if (ability.RequiresOwnedTeemoUnitTarget)
        {
            result["0"] = LegendActionOwnedTeemoTargetChoices(state, playerId, ability).ToArray();
            return result;
        }

        if (ability.RequiresFriendlyUnitTarget)
        {
            result["0"] = LegendActionFriendlyUnitTargetChoices(state, playerId, ability).ToArray();
        }

        return result;
    }

    private static void KeepDistinctAttachmentTargets(Dictionary<string, IReadOnlyList<ActionPromptChoiceDto>> choices)
    {
        // An animated armament can fill either role, but cannot be both targets of one activation.
        var units = choices["0"];
        var armaments = choices["1"];
        if (armaments.Count == 1) choices["0"] = units.Where(unit => unit.Id != armaments[0].Id).ToArray();
        if (units.Count == 1) choices["1"] = armaments.Where(gear => gear.Id != units[0].Id).ToArray();
    }

    private static IEnumerable<ActionPromptChoiceDto> LegendActionFriendlyUnitTargetChoices(
        MatchState state,
        string playerId,
        LegendActionAbilityDefinition ability)
    {
        return ControlledLegendActionObjects(state, playerId)
            .Where(objectId => LegendActionIsValidFriendlyUnitTarget(state, playerId, objectId, ability))
            .Select(objectId => ObjectChoice(state, objectId, LegendActionTargetScopeLabel(ability)));
    }

    private static string LegendActionAbilityLabel(LegendActionAbilityDefinition ability)
    {
        return ability.AbilityId switch
        {
            LegendActionAbilityCatalog.ZedLegendAbilityId => "迅捷解除强化并横置：弃一张手牌，然后抽一张牌",
            LegendActionAbilityCatalog.JayceLegendReadyOneAbilityId => "支付 1 法力并横置：使一件装备活跃",
            LegendActionAbilityCatalog.JayceLegendReadyTwoAbilityId => "已强化时支付 1 法力并横置：使两件装备活跃",
            LegendActionAbilityCatalog.MelLegendAbilityId => "解除强化并横置：战场上一名单位本回合战力 -2",
            LegendActionAbilityCatalog.TimeAssassinLegendAbilityId => "解除强化并横置：本回合你打出的下一名单位费用 -2 和 -1 符能，并于回合结束时摧毁",
            LegendActionAbilityCatalog.ZiggsLegendAbilityId => "支付 1 法力和 1 符能并横置：将一个炸弹打出到一处战场",
            LegendActionAbilityCatalog.KsanteLegendAbilityId => "支付 1 法力并横置：友方单位本回合具有等同于其坚守的强攻",
            LegendActionAbilityCatalog.AmbessaLegendAbilityId => "解除强化、支付 1 符能并横置：使一名单位活跃",
            LegendActionAbilityCatalog.AkaliLegendAbilityId => "迅捷横置：如果是你的回合，将法术对决中的友方单位移至基地；如果已强化，使其活跃",
            LegendActionAbilityCatalog.ShenLegendAbilityId => "迅捷横置：给予友方单位壁垒",
            YasuoLegendAbilityId => "支付 2 并横置：移动友方单位",
            LeeSinLegendAbilityId => "支付 1 并横置：给予友方单位增益",
            PoppyLegendAbilityId => "花费 3 经验并横置：抽 1 张",
            ViktorLegendAbilityId => "支付 1 并横置：打出 1 战力随从",
            MissFortuneLegendAbilityId => "横置：给予一名单位游走",
            KhazixLegendBoonAbilityId => "花费 1 经验并横置：给予一名单位增益",
            KhazixLegendMoveAbilityId => "花费 2 经验并横置：移动休眠友方单位回基地",
            PykeLegendAbilityId => "支付 1 并横置：召回战场友方单位并打出金币",
            JaxLegendAttachAbilityId => "支付 1 并横置：贴附未贴附武装",
            JaxLegendReattachAbilityId => "横置：重贴附已贴附武装",
            BattlefieldGrantedLegendAttachArmamentAbilityId => "横置：贴附受控武装",
            DariusLegendAbilityId => "鼓舞并横置：获得 1 法力",
            DianaLegendAbilityId => "法术对决横置：获得 1 法力",
            KaisaLegendAbilityId => "法术反应横置：获得 1 符能",
            OrnnLegendAbilityId => "装备反应横置：获得 1 符能",
            LegendActionAbilityCatalog.MordekaiserLegendAbilityId => "反应放逐废牌堆中的单位或装备并横置：获得 1 点仅用于打出单位或装备的符能",
            RenektonLegendAbilityId => "支付 2 符能并横置：获得仅用于打出单位或单位主动技能的 2 法力",
            EzrealLegendAbilityId => "反应横置：抽 1 张",
            TeemoLegendAbilityId => "支付 1 并横置：召回己方提莫单位",
            LegendActionAbilityCatalog.AzirLegendAbilityId => "支付 1 并横置：打出黄沙士兵",
            LilliaLegendAbilityId => "动态支付并横置：打出精灵",
            _ => ability.DisplayName
        };
    }

    private static string LegendActionTargetScopeLabel(LegendActionAbilityDefinition ability)
    {
        if (ability.RequiredTargetCount == 0)
        {
            return "无需目标";
        }

        if (ability.RequiresAnyEquipmentTarget) return "场上的装备";
        if (ability.RequiresAnyUnitTarget) return ability.RequiresBattlefieldTarget ? "战场上的单位" : "场上的单位";

        if (ability.RequiresOwnedTeemoUnitTarget)
        {
            return "己方提莫单位";
        }

        if (ability.RequiresArmamentSecondTarget)
        {
            if (ability.RequiresUnattachedArmamentSecondTarget) return "友方单位，然后未贴附的武装";
            if (ability.RequiresAttachedArmamentSecondTarget) return "友方单位，然后已贴附的武装";
            return "友方单位，然后受控武装";
        }

        if (ability.RequiresBattlefieldTarget)
        {
            return "友方战场单位";
        }

        return ability.RequiresFriendlyUnitTarget ? "友方单位" : "服务端目标";
    }

    private static string LegendActionTimingLabel(string timingKind)
    {
        return timingKind switch
        {
            LegendActionTimingKinds.QuickOpen => "主阶段或法术对决开环",
            LegendActionTimingKinds.MainOpen => "主阶段开环",
            LegendActionTimingKinds.PriorityWindow => "优先权窗口",
            LegendActionTimingKinds.ReactionWindow => "普通开环、法术对决焦点或反应优先权窗口",
            LegendActionTimingKinds.ResourceAction => "反应资源行动窗口",
            LegendActionTimingKinds.SpellDuelFocus => "法术对决焦点",
            _ => timingKind
        };
    }

    private static bool IsPromptEzrealBlueSwiftMoveSource(
        MatchState state,
        string playerId,
        string sourceObjectId,
        CardObjectState sourceState)
    {
        return P4ActivatedAbilityCatalog.TryGetByAbilityId(
                P4ActivatedAbilityCatalog.EzrealBlueSwiftMoveAbilityId,
                out var ability)
            && AttachedRuleTextRules.ActivatedInstances(state, sourceState, ability).Any()
            && sourceState.Tags.Contains(CardObjectTags.UnitCard, StringComparer.Ordinal)
            && !sourceState.IsFaceDown
            && string.Equals(sourceState.ControllerId, playerId, StringComparison.Ordinal)
            && state.PlayerZones.TryGetValue(playerId, out var zones)
            && zones.Battlefields.Contains(sourceObjectId, StringComparer.Ordinal)
            && state.ObjectLocations.TryGetValue(sourceObjectId, out var location)
            && string.Equals(location.PlayerId, playerId, StringComparison.Ordinal)
            && string.Equals(location.Zone, MoveUnitBattlefieldZone, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(location.BattlefieldObjectId);
    }

    private static int PromptMinimumManaCost(
        MatchState state, string playerId, CardBehaviorDefinition behavior,
        string? sourceObjectId = null, int additionalMana = 0, bool mostExpensiveDestination = false)
        => CoreRuleEngine.MinimumPlayManaCost(state, playerId, behavior, sourceObjectId, additionalMana,
            PromptPlayManaDestination(state, playerId, behavior, mostExpensiveDestination)).Total;

    private static string PromptPlayManaDestination(
        MatchState state, string playerId, CardBehaviorDefinition behavior, bool mostExpensiveDestination = false)
    {
        // The local discount is the only part of the mana cost that depends on entry location.
        if (!CoreRuleEngine.CanReceiveBattlefieldFirstPermanentManaReduction(state, playerId, behavior)
            || !state.PlayerZones.Values.SelectMany(zones => zones.Battlefields)
                .Any(id => CoreRuleEngine.BattlefieldFirstPermanentManaReductionAt(state, playerId, id) > 0))
            return "BASE";

        return PlayCardDestinationChoicesForBehavior(state, playerId, behavior)?.MaxBy(choice =>
        {
            var reduction = CoreRuleEngine.BattlefieldFirstPermanentManaReduction(state, playerId, behavior, choice.Id);
            return mostExpensiveDestination ? -reduction : reduction;
        })?.Id ?? "BASE";
    }

    private static IReadOnlyList<CoreRuleEngine.OptionalSacrificePlayCost> AffordableOptionalSacrificePlayCosts(
        MatchState state, string playerId, CardBehaviorDefinition behavior, string? source,
        int additionalMana = 0, int additionalPower = 0, string additionalTrait = "",
        string? destination = null, bool checkMana = true, IReadOnlyList<string>? targets = null)
    {
        var pool = PaymentCostRules.PowerPoolForPurpose(state.RunePools.GetValueOrDefault(playerId) ?? RunePool.Empty,
            CoreRuleEngine.PowerPurposeForPlay(behavior));
        var resources = PlayCardPaymentResourcePowerByTraitForBehavior(state, playerId, behavior, source);
        var reachability = new RunePaymentReachability(pool, resources);
        var prices = CoreRuleEngine.OptionalSacrificePlayCosts(state, playerId, behavior, source,
            additionalMana, additionalPower, additionalTrait,
            destination ?? PromptPlayManaDestination(state, playerId, behavior), targets);
        // Even when the cheapest choice costs zero, another choice can use ready runes.
        var availableMana = checkMana
            ? PromptAvailableManaWithLuxSpellOnlyResource(state, playerId, behavior, source,
                requiredMana: prices.Max(price => price.Mana.Total))
            : int.MaxValue;
        var legends = PlayLegendPayments(state, playerId, behavior, source);
        if (legends.Count == 0)
            return prices.Where(cost => availableMana >= cost.Mana.Total
                && reachability.CanPay(cost.GenericPower, cost.TypedPower)).ToArray();

        var ordinaryMana = AbilityAvailableManaWithRuneTaps(state, playerId, pool, ManaPaymentPurpose.PlayUnit);
        return prices.Where(cost => availableMana >= cost.Mana.Total
            && ((!checkMana || ordinaryMana >= cost.Mana.Total) && reachability.CanPay(cost.GenericPower, cost.TypedPower)
                || legends.Any(c => RemainingPower(c, PowerPaymentPurpose.PlayUnit)
                    .CanPay(cost.GenericPower, cost.TypedPower)))).ToArray();
    }

    private static bool PromptCardObjectHasTags(
        IReadOnlyDictionary<string, CardObjectState> cardObjects,
        string objectId,
        string requiredTags)
    {
        return cardObjects.TryGetValue(objectId, out var cardObject)
            && PromptDelimitedValues(requiredTags)
                .All(tag => cardObject.Tags.Contains(tag, StringComparer.Ordinal));
    }

    private static IReadOnlyList<CardBehaviorDefinition> PlayCardPromptBehaviorsForSource(
        MatchState state,
        string playerId,
        string objectId)
    {
        var cache = BuildCacheFor(state)?.PlayBehaviors;
        var key = new PromptSourceKey(playerId, objectId);
        if (cache is not null && cache.TryGetValue(key, out var cached))
            return cached;
        var behaviors = PlayCardPromptVariants(state, playerId, objectId)
            .Where(behavior => CardPermissionKeywordRules.EvaluatePlayTiming(state, playerId, behavior).IsAllowed)
            .Where(behavior => PromptCanPayPlayCosts(state, playerId, behavior, objectId))
            .Where(behavior => PromptHasRequiredDestinationChoices(state, playerId, behavior, objectId))
            .ToArray();
        var result = behaviors.Any(behavior => CoreRuleEngine.RequiresUnitPlayMode(state, playerId, behavior))
            ? behaviors.Where(behavior => !string.IsNullOrWhiteSpace(behavior.Mode)).ToArray()
            : behaviors;
        cache?.Add(key, result);
        return result;
    }

    private static IEnumerable<CardBehaviorDefinition> PlayCardPromptVariants(MatchState state, string playerId, string objectId)
    {
        if (!state.CardObjects.TryGetValue(objectId, out var cardObject)
            || string.IsNullOrWhiteSpace(cardObject.CardNo))
            return [];

        var definitions = CardBehaviorRegistry.ForCardNo(cardObject.CardNo);
        var isModal = definitions.FirstOrDefault()?.SpellModes is not null;
        return definitions.Where(behavior => !isModal || behavior.SpellModes is not null)
            .Select(behavior => CoreRuleEngine.StandbyPlayBehavior(state, playerId, objectId, CoreRuleEngine.EffectPlayBehavior(state, playerId, behavior)))
            .SelectMany(behavior => CoreRuleEngine.FlowPlayBehaviors(state, playerId, objectId, behavior))
            .SelectMany(behavior => CoreRuleEngine.NormalGraveyardPlayBehaviors(state, playerId, objectId, behavior))
            .Select(behavior => CoreRuleEngine.PlaySourceKeywordBehavior(state, playerId, objectId, behavior))
            .SelectMany(behavior => CoreRuleEngine.SpellManaAlternativePlayBehaviors(state, playerId, behavior))
            .Select(behavior => CoreRuleEngine.PromptAmbushTimingBehavior(state, playerId, behavior));
    }

    private static IReadOnlyList<ActionPromptChoiceDto> PromptTargetChoicesForIndex(
        MatchState state,
        string playerId,
        CardBehaviorDefinition behavior,
        int targetIndex,
        string? sourceObjectId = null)
    {
        var targetScope = PromptTargetScopeForBehavior(behavior);
        if (behavior.MainDeckLookCount > 0
            && targetIndex >= behavior.MainDeckLookTargetStartIndex
            && string.Equals(targetScope, CardTargetScopes.FriendlyMainDeckCard, StringComparison.Ordinal))
        {
            return PromptFriendlyMainDeckLookTargetChoices(state, playerId, behavior);
        }

        var requiredTargetCount = behavior.DamageDistributionUsesFirstTargetMight && targetIndex == 0
            ? PromptMinTargetCount(state, playerId, behavior,
                PromptTargetCountConditionApplies(state, playerId, behavior, sourceObjectId))
            : 0;

        return PromptTargetCandidateIds(state, playerId, targetScope, targetIndex)
            .Where(objectId => IsPromptTargetObjectInScope(state, playerId, objectId, targetScope, targetIndex, behavior.CanCounterAbilities)
                && IsPromptPlayCardTargetAllowed(state, playerId, behavior, objectId, targetIndex)
                && (requiredTargetCount == 0 || CoreRuleEngine.CanUseFirstTargetForMinimumDistribution(
                    state, playerId, behavior, objectId, requiredTargetCount))
                && CoreRuleEngine.IsTargetManaCostAllowed(state, playerId, objectId, behavior)
                && CoreRuleEngine.EffectPlayPermanentTargetAllowed(state, objectId, behavior)
                && CoreRuleEngine.StandbyTargetAllowed(state, behavior, objectId, targetIndex)
                && CoreRuleEngine.IsMovementEquipmentCandidate(state, playerId, behavior, objectId, targetIndex)
                && (behavior.CommandedMovement is not { } commanded || commanded.FirstTargetIndex != targetIndex
                    || CoreRuleEngine.CommandedMovementDestinations(state, playerId, commanded, objectId).Count > 0)
                && (!behavior.RequiresMovementThisTurn
                    || state.CardObjects.TryGetValue(objectId, out var moved) && moved.MovementCountThisTurn > 0)
                && (!behavior.MovesTargetsToChosenLocation || !CoreRuleEngine.IsChosenMovementTargetIndex(behavior, targetIndex)
                    || CoreRuleEngine.ChosenMovementDestinationsForTarget(state, playerId, behavior, objectId).Count > 0)
                && (!behavior.MovesTargetsToChosenLocation || !CoreRuleEngine.IsChosenMovementTargetIndex(behavior, targetIndex)
                    || CoreRuleEngine.CanMoveUnitWithAttachedEquipmentForEffect(state, playerId, objectId)))
            .Select(objectId => IsPromptStackSpellItem(state, objectId)
                ? StackItemChoice(state, objectId, "legal stack spell target")
                : ObjectChoice(state, objectId, PromptTargetReasonForScope(targetScope, targetIndex, behavior)))
            .ToArray();
    }

    // The target picker uses the intersection of each selected target's choices.
    private static IReadOnlyDictionary<string, IReadOnlyList<ActionPromptChoiceDto>> PromptSharedBattlefieldChoices(
        MatchState state,
        IEnumerable<ActionPromptChoiceDto> targetChoices,
        bool includeBases = false)
    {
        var byTarget = new Dictionary<string, IReadOnlyList<ActionPromptChoiceDto>>(StringComparer.Ordinal);
        foreach (var choice in targetChoices.DistinctBy(choice => choice.Id))
        {
            if (state.ObjectLocations.TryGetValue(choice.Id, out var location)
                && location.Zone == "BATTLEFIELD"
                && location.BattlefieldObjectId is { Length: > 0 } battlefield)
            {
                byTarget.Add(choice.Id, [new($"BATTLEFIELD:{battlefield}", BattlefieldLocationLabel(state, battlefield))]);
            }
            else if (includeBases && location is { Zone: "BASE" })
            {
                byTarget.Add(choice.Id, [new($"BASE:{location.PlayerId}", $"{state.Seats[location.PlayerId]} 的基地")]);
            }
        }
        return byTarget;
    }

    private static bool HasPlayCardTargetRelation(CardBehaviorDefinition behavior)
        => behavior.SelectedBattlefieldEffect is not null || behavior.TargetReferencedMovement is not null
            || behavior.OptionalEquipmentAfterMovement || behavior.TargetPowerComparison is not null
            || CoreRuleEngine.HasTargetGroupConstraint(behavior)
            || !string.IsNullOrWhiteSpace(behavior.AnyTargetRequiredTag)
            || behavior.SwapsTargetLocations
            || behavior.AttachesOrDetachesSecondTargetEquipmentToFirstTarget
            || behavior.RequiresTargetStackItemTargetsFirstTarget
            || behavior.MovesFriendlyEquipmentToChosenBattlefield;

    private static bool IsLegalPlayCardTargetCombination(
        MatchState state,
        string playerId,
        CardBehaviorDefinition behavior,
        IReadOnlyList<string> targetObjectIds)
    {
        for (var targetIndex = 0; targetIndex < targetObjectIds.Count; targetIndex++)
        {
            if (!CoreRuleEngine.IsSelectedBattlefieldTargetRelationAllowed(state, behavior, targetObjectIds, targetIndex)
                || !CoreRuleEngine.IsTargetPowerComparisonAllowed(state, playerId, behavior, targetObjectIds, targetIndex)
                || !CoreRuleEngine.IsTargetReferencedMovementRelationAllowed(state, playerId, behavior, targetObjectIds, targetIndex)
                || !CoreRuleEngine.IsMovementEquipmentRelationAllowed(state, playerId, behavior, targetObjectIds, targetIndex)
                || behavior.RequiresTargetStackItemTargetsFirstTarget
                    && !CoreRuleEngine.IsStackItemTargetConditionAllowed(state, playerId, targetObjectIds[targetIndex],
                        targetIndex, targetObjectIds, behavior))
                return false;
        }

        return CoreRuleEngine.HasValidTargetGroup(state, behavior, targetObjectIds)
            && CoreRuleEngine.AreAttachDetachTargetsAllowed(state, behavior, targetObjectIds)
            && (!behavior.MovesFriendlyEquipmentToChosenBattlefield
                || targetObjectIds.Count == 2 && CoreRuleEngine.IsEquipmentMovementDestinationAllowed(
                    state, playerId, "BATTLEFIELD:" + targetObjectIds[1], targetObjectIds))
            && CoreRuleEngine.HasValidDistributedSpellTargets(state, playerId, behavior, targetObjectIds)
            && PromptHasRequiredAnyTargetTag(state, behavior, targetObjectIds)
            && PromptHasValidSwapTargetLocations(state, behavior, targetObjectIds);
    }

    private static bool PromptHasRequiredAnyTargetTag(
        MatchState state,
        CardBehaviorDefinition behavior,
        IReadOnlyList<string> targetObjectIds)
    {
        return string.IsNullOrWhiteSpace(behavior.AnyTargetRequiredTag)
            || targetObjectIds.Any(targetObjectId =>
                PromptCardObjectHasTags(state.CardObjects, targetObjectId, behavior.AnyTargetRequiredTag));
    }

    private static bool IsPromptTargetObjectInScope(
        MatchState state,
        string playerId,
        string objectId,
        string targetScope,
        int targetIndex,
        bool allowAbilities = false)
    {
        return targetScope switch
        {
            CardTargetScopes.BattlefieldUnitThenAnyUnit or CardTargetScopes.FriendlyOccupiedBattlefieldThenEnemyUnit
                or CardTargetScopes.FriendlyBaseUnit or CardTargetScopes.EnemyUnitThenEnemyUnit
                or CardTargetScopes.EnemyAttackingUnit or CardTargetScopes.EnemyUnitOrEquipment => CoreRuleEngine.IsTargetObjectInScope(
                    state, playerId, objectId, targetScope, targetIndex, allowAbilities),
            CardTargetScopes.BattlefieldUnit => IsPromptBattlefieldObject(state, objectId)
                && IsPromptFieldUnitObject(state, objectId),
            CardTargetScopes.BattlefieldUnitOrEquipment => CoreRuleEngine.IsBattlefieldUnitOrEquipment(state, objectId),
            CardTargetScopes.AnyUnit => IsPromptFieldUnitObjectControlledByZonePlayer(state, objectId),
            CardTargetScopes.AnyUnitOrEquipment => CoreRuleEngine.IsFieldUnitOrEquipment(state, objectId),
            CardTargetScopes.UnitEquipmentOrRune => CoreRuleEngine.IsFieldUnitEquipmentOrRune(state, objectId),
            CardTargetScopes.UnitThenRunes => targetIndex == 0
                ? IsPromptFieldUnitObject(state, objectId) : CoreRuleEngine.IsFieldRuneObject(state, objectId),
            CardTargetScopes.AnyEmpoweredUnit => IsPromptFieldUnitObjectControlledByZonePlayer(state, objectId)
                && state.CardObjects.TryGetValue(objectId, out var empoweredTarget) && empoweredTarget.IsEmpowered,
            CardTargetScopes.BaseUnit => IsPromptBaseObject(state, objectId) && state.CardObjects.TryGetValue(objectId, out var baseUnit) && baseUnit.Tags.Contains(CardObjectTags.UnitCard, StringComparer.Ordinal),
            CardTargetScopes.FriendlyUnit => IsPromptControlledFieldObject(state, playerId, objectId),
            CardTargetScopes.ControlledBattlefieldThenFriendlyUnit => targetIndex == 0
                ? BattlefieldLocalRules.Battlefield(state, objectId)?.ControllerId == playerId
                : IsPromptControlledFieldObject(state, playerId, objectId),
            CardTargetScopes.FriendlyUnitThenBattlefield => targetIndex == 0
                ? IsPromptControlledFieldObject(state, playerId, objectId)
                : BattlefieldLocalRules.Battlefield(state, objectId) is not null,
            CardTargetScopes.FriendlyUnitThenEnemyBattlefield => targetIndex == 0
                ? IsPromptControlledFieldObject(state, playerId, objectId)
                : CoreRuleEngine.IsEnemyOccupiedBattlefield(state, playerId, objectId),
            CardTargetScopes.FriendlyEquipmentThenBattlefield => targetIndex == 0
                ? IsPromptFriendlyEquipmentObject(state, playerId, objectId)
                : BattlefieldLocalRules.Battlefield(state, objectId) is not null,
            CardTargetScopes.EnemyBattlefield => CoreRuleEngine.IsEnemyOccupiedBattlefield(state, playerId, objectId),
            CardTargetScopes.FriendlyBaseUnitThenBattlefield => targetIndex == 0
                ? IsPromptControlledBaseObject(state, playerId, objectId)
                : BattlefieldLocalRules.Battlefield(state, objectId) is not null,
            CardTargetScopes.BattlefieldThenEnemyUnit => targetIndex == 0
                ? BattlefieldLocalRules.Battlefield(state, objectId) is not null
                : IsPromptEnemyBattlefieldObject(state, playerId, objectId),
            CardTargetScopes.FriendlyUnitThenFriendlyUnit => IsPromptControlledFieldObject(state, playerId, objectId),
            CardTargetScopes.FriendlyThenEnemyUnits => targetIndex == 0
                ? IsPromptControlledFieldObject(state, playerId, objectId) && IsPromptFieldUnitObject(state, objectId)
                : IsPromptEnemyFieldObject(state, playerId, objectId) && IsPromptFieldUnitObject(state, objectId),
            CardTargetScopes.EnemyThenFriendlyUnits => targetIndex == 0
                ? IsPromptEnemyFieldObject(state, playerId, objectId) && IsPromptFieldUnitObject(state, objectId)
                : IsPromptControlledFieldObject(state, playerId, objectId) && IsPromptFieldUnitObject(state, objectId),
            CardTargetScopes.UnitThenItsControllersWeapon => targetIndex == 0
                ? IsPromptFieldUnitObject(state, objectId)
                : IsPromptEquipmentObject(state, objectId),
            CardTargetScopes.FriendlyEquipment => IsPromptFriendlyEquipmentObject(state, playerId, objectId),
            CardTargetScopes.FriendlyEquipmentThenEnemyEquipment => targetIndex == 0
                ? IsPromptFriendlyEquipmentObject(state, playerId, objectId)
                : IsPromptEnemyEquipmentObject(state, playerId, objectId),
            CardTargetScopes.FriendlyEquipmentThenBattlefieldUnit => targetIndex == 0
                ? IsPromptFriendlyEquipmentObject(state, playerId, objectId)
                : IsPromptBattlefieldObject(state, objectId) && IsPromptFieldUnitObject(state, objectId),
            CardTargetScopes.FriendlyThenEnemyBattlefieldUnits => targetIndex == 0
                ? IsPromptControlledFieldObject(state, playerId, objectId)
                : IsPromptEnemyBattlefieldObject(state, playerId, objectId),
            CardTargetScopes.FriendlyBattlefieldThenEnemyBattlefieldUnits => targetIndex == 0
                ? IsPromptControlledBattlefieldObject(state, playerId, objectId)
                : IsPromptEnemyBattlefieldObject(state, playerId, objectId),
            CardTargetScopes.FriendlyBattlefieldUnitThenStackSpell => targetIndex == 0
                ? IsPromptControlledBattlefieldObject(state, playerId, objectId)
                    && IsPromptFieldUnitObject(state, objectId)
                : StackObjectRules.CanChoose(state, objectId, allowAbilities),
            CardTargetScopes.FriendlyUnitThenStackSpell => targetIndex == 0
                ? IsPromptControlledFieldObject(state, playerId, objectId) && IsPromptFieldUnitObject(state, objectId)
                : StackObjectRules.CanChoose(state, objectId, allowAbilities),
            CardTargetScopes.FriendlyBattlefieldUnit => IsPromptControlledBattlefieldObject(state, playerId, objectId),
            CardTargetScopes.FriendlyMainDeckCard => false,
            CardTargetScopes.FriendlyGraveyardCard => IsPromptFriendlyGraveyardCard(state, playerId, objectId),
            CardTargetScopes.AnyGraveyardCard => state.CardObjects.TryGetValue(objectId, out var graveyardCard)
                && !string.IsNullOrWhiteSpace(graveyardCard.OwnerId)
                && state.Seats.ContainsKey(graveyardCard.OwnerId)
                && IsPromptFriendlyGraveyardCard(state, graveyardCard.OwnerId, objectId),
            CardTargetScopes.AttackingUnit => IsPromptAttackingBattlefieldObject(state, objectId),
            CardTargetScopes.EnemyBattlefieldUnit => IsPromptEnemyBattlefieldObject(state, playerId, objectId),
            CardTargetScopes.FriendlyUnitThenFriendlyEquipment => targetIndex == 0
                ? IsPromptControlledFieldObject(state, playerId, objectId)
                : IsPromptFriendlyEquipmentObject(state, playerId, objectId),
            CardTargetScopes.EnemyBattlefieldUnitThenFriendlyUnit => targetIndex == 0
                ? IsPromptEnemyBattlefieldObject(state, playerId, objectId) : IsPromptControlledFieldObject(state, playerId, objectId),
            CardTargetScopes.EnemyUnitAtSourceBattlefield => IsPromptEnemyBattlefieldObject(state, playerId, objectId),
            CardTargetScopes.EnemyUnitAtSourceLocation => IsPromptEnemyFieldObject(state, playerId, objectId)
                && IsPromptFieldUnitObject(state, objectId),
            CardTargetScopes.EnemyUnit => IsPromptEnemyFieldObject(state, playerId, objectId),
            CardTargetScopes.Battlefield => BattlefieldLocalRules.Battlefield(state, objectId) is not null,
            CardTargetScopes.OpponentHandCard => false,
            CardTargetScopes.OpponentGraveyardCard => IsPromptOpponentGraveyardCard(state, playerId, objectId),
            CardTargetScopes.OpponentMainDeckTopCard => false,
            CardTargetScopes.AnyMainDeckTopFiveCard => false,
            CardTargetScopes.Equipment => IsPromptEquipmentObject(state, objectId),
            CardTargetScopes.Legend => IsPromptLegendObject(state, objectId),
            CardTargetScopes.FriendlyLegend => IsPromptLegendObject(state, objectId)
                && state.PlayerZones.TryGetValue(playerId, out var friendlyLegendZones)
                && friendlyLegendZones.LegendZone.Contains(objectId, StringComparer.Ordinal)
                && state.CardObjects.TryGetValue(objectId, out var friendlyLegend)
                && SourceObjectControlledByPlayerOrLegacyOwned(friendlyLegend, playerId),
            CardTargetScopes.StackSpell => StackObjectRules.CanChoose(state, objectId, allowAbilities),
            CardTargetScopes.SacredJudgmentKeepCard => false,
            _ => IsPromptBattlefieldObject(state, objectId)
        };
    }

    private static bool IsVisibleFieldUnitPrimitiveTargetScope(string targetScope)
    {
        return targetScope is CardTargetScopes.BattlefieldUnit
            or CardTargetScopes.BattlefieldUnitThenAnyUnit
            or CardTargetScopes.BaseUnit
            or CardTargetScopes.AnyUnit
            or CardTargetScopes.AnyEmpoweredUnit
            or CardTargetScopes.FriendlyUnit
            or CardTargetScopes.FriendlyUnitThenFriendlyUnit
            or CardTargetScopes.FriendlyThenEnemyUnits
            or CardTargetScopes.EnemyThenFriendlyUnits
            or CardTargetScopes.FriendlyThenEnemyBattlefieldUnits
            or CardTargetScopes.FriendlyBattlefieldThenEnemyBattlefieldUnits
            or CardTargetScopes.FriendlyBattlefieldUnit
            or CardTargetScopes.FriendlyBaseUnit
            or CardTargetScopes.AttackingUnit
            or CardTargetScopes.EnemyAttackingUnit
            or CardTargetScopes.EnemyBattlefieldUnit
            or CardTargetScopes.EnemyUnit
            or CardTargetScopes.EnemyUnitThenEnemyUnit;
    }

    private static IReadOnlyList<ActionPromptChoiceDto>? ActivateAbilityOptionalCostChoices(
        MatchState state,
        string playerId)
    {
        var choices = ActivateAbilitySourceRequirements(state, playerId)
            .SelectMany(requirement => requirement.OptionalCostChoices)
            .GroupBy(choice => choice.Id, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
        return choices.Length == 0 ? null : choices;
    }

    private static IReadOnlyList<ActionPromptChoiceDto>? RevealCardOptionalCostChoices(
        MatchState state,
        string playerId)
    {
        var choices = RevealCardSourceRequirements(state, playerId)
            .SelectMany(requirement => requirement.OptionalCostChoices)
            .GroupBy(choice => choice.Id, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
        return choices.Length == 0 ? null : choices;
    }

    private static IReadOnlyList<ActionPromptChoiceDto> PrintedPowerChoices(CardBehaviorDefinition behavior)
        => PrintedPowerCostRules.ForPlay(behavior) is not { Amount: > 0, Traits.Count: >= 2 } ? [] :
            PrintedPowerCostRules.AllocationsForPlay(behavior).Select(allocation => new ActionPromptChoiceDto(
                PrintedPowerCostRules.ChoiceId(allocation),
                "卡面费用：" + string.Join(" + ", allocation.Select(x => $"{x.Value} {RuneTraitLabel(x.Key)}符能")),
                "选择支付卡面符能的特性，彩虹符能可补足不足部分")).ToArray();

    private static IReadOnlyList<ActionPromptChoiceDto> PlayCardOptionalCostChoicesForBehavior(
        MatchState state,
        string playerId,
        CardBehaviorDefinition behavior,
        string? sourceObjectId = null,
        ICollection<CoreRuleEngine.OptionalCostReductionGroup>? reductionGroups = null,
        IReadOnlyList<ActionPromptChoiceDto>? paymentResourceChoices = null)
    {
        var ignoresAllCosts = CoreRuleEngine.EffectPlayIgnoresAllCosts(state, playerId);
        paymentResourceChoices ??= PlayCardPaymentResourceChoicesForBehavior(state, playerId, behavior, sourceObjectId,
            MaximumPlayCost(state, playerId, behavior, sourceObjectId, PlayCardTargets(state, playerId, behavior, sourceObjectId)));
        var experience = state.PlayerExperience.TryGetValue(playerId, out var currentExperience)
            ? currentExperience
            : 0;
        var choices = new List<ActionPromptChoiceDto>();
        foreach (var choice in CoreRuleEngine.ShowcaseChoices(state, playerId, sourceObjectId, behavior))
        {
            var shown = ObjectChoice(state, choice[CoreRuleEngine.ShowcaseChoicePrefix.Length..], "亮出：确认打出时锁定此牌信息；可以不选");
            choices.Add(new(choice, "亮出：" + shown.Label, shown.Reason));
        }
        if (sourceObjectId is not null && behavior.AppliedFlowCost is null && behavior.AppliedSelfGraveyardPlay is null
            && CoreRuleEngine.NormalGraveyardPlaySources(state, playerId).Contains(sourceObjectId))
            choices.Add(new(CoreRuleEngine.NormalGraveyardPlayChoice, "从废牌堆支付普通费用打出", "遵守正常时机，支付卡面费用和额外费用"));
        if (behavior.MayEnterReadyWithMovementProhibition)
            choices.Add(new(CoreRuleEngine.ReadyRestrictedEntryChoice, "以活跃状态进场", "本回合无法移动"));
        foreach (var cost in CoreRuleEngine.OptionalLegendPlayCostChoices(state, playerId, behavior))
            choices.Add(new(cost, "休眠你的传奇", "可选额外费用；打出后选择友方单位及一处开放战场"));
        if (behavior.EffectRepeatCountIfExhaustFriendlyUnitOptionalCost > 0)
        {
            foreach (var unitId in CoreRuleEngine.ExhaustibleFriendlyFieldUnitIds(state, playerId))
            {
                var unitName = OfficialCardSourceIdentityGroups.DisplayName(state.CardObjects[unitId].CardNo ?? unitId);
                choices.Add(new(CoreRuleEngine.ExhaustFriendlyUnitOptionalCostPrefix + unitId,
                    $"让{unitName}变为休眠状态", "可选额外费用，可选择一名友方单位", [unitId]));
            }
        }
        if (!ignoresAllCosts && behavior.MayDestroyFriendlyPermanentAdditionalCost)
            foreach (var cost in CoreRuleEngine.OptionalPermanentDestructionChoices(state, playerId, behavior))
            {
                var equipmentOnly = behavior.OptionalPermanentDestructionRequiredTag == CardObjectTags.EquipmentCard;
                var target = ObjectChoice(state, cost[CoreRuleEngine.DestroyFriendlyPermanentAdditionalCostPrefix.Length..],
                    equipmentOnly ? "可选额外费用；摧毁此友方装备" : "可选额外费用；摧毁此单位或装备");
                choices.Add(new(cost, (equipmentOnly ? "摧毁友方装备：" : "摧毁友方永久物：") + target.Label, target.Reason));
            }
        if (!ignoresAllCosts && behavior.MayReturnFriendlyEquipmentAdditionalCost)
            foreach (var cost in CoreRuleEngine.OptionalReturnEquipmentChoices(state, playerId, behavior))
            {
                var target = ObjectChoice(state, cost.Split(':', 2)[1], "可选额外费用；返回其所属的手牌");
                choices.Add(new(cost, "返回友方装备：" + target.Label, target.Reason));
            }
        choices.AddRange(CoreRuleEngine.SpellPowerReductionChoices(state, playerId, behavior));
        choices.AddRange(CoreRuleEngine.OptionalPlayCostReductionChoices(state, playerId, behavior));
        choices.AddRange(CoreRuleEngine.TargetedSpellReductionChoices(state, playerId, behavior));
        choices.AddRange(TurnEquipmentPlayRules.Choices(state, playerId, behavior, sourceObjectId));
        if (behavior.AppliedFlowCost is { } flow)
            choices.Add(new(CoreRuleEngine.FlowCostChoiceId(flow), $"流转：{flow.Mana} 法力 / {flow.Power} 符能",
                "选择此替代基础费用；额外费用照常支付"));
        foreach (var alternative in CoreRuleEngine.SpellManaAlternativePlayBehaviors(state, playerId, behavior)
            .Select(b => b.AppliedSpellManaAlternativeCost).OfType<SpellManaAlternativeCostSpec>())
            choices.Add(new(CoreRuleEngine.SpellManaAlternativeCostChoiceId(alternative),
                alternative.Power == 0 ? "替代基础费用：0 法力 / 0 符能"
                    : $"替代基础费用：{alternative.Power} {string.Join('/', alternative.Traits.Select(RuneTraitLabel))}符能",
                $"本回合已确认打出实际支付至少{alternative.MinimumPaidMana}法力的法术；额外费用和增减费照常处理"));

        var reductionChoiceIds = new HashSet<string>(StringComparer.Ordinal);
        void AddReductions(IReadOnlyList<string> ids)
        {
            foreach (var reduction in CoreRuleEngine.PromptOptionalCostReductions(state, playerId, behavior, sourceObjectId, ids, reductionGroups))
                if (reductionChoiceIds.Add(reduction.Id)) choices.Add(reduction);
        }

        bool Offered(int mana = 0, int power = 0, string trait = "", EchoCostRules.Cost? echo = null)
            => CanCoverMinimumPlayCost(state, playerId, behavior, sourceObjectId, mana, power, trait, echo);
        foreach (var battlefieldCost in CoreRuleEngine.BattlefieldUnitPlayCostChoices(state, playerId, behavior, sourceObjectId))
        {
            choices.Add(battlefieldCost);
            AddReductions([battlefieldCost.Id]);
        }
        if (!ignoresAllCosts)
        {
            var mandatoryCosts = behavior.RequiresTargetCostsAtMostDestroyedAdditionalCostUnit
                ? PlayCardTargets(state, playerId, behavior, sourceObjectId).TargetObjectIdsByAdditionalCost?.Keys ?? []
                : CoreRuleEngine.MandatoryPlayAdditionalCostCandidates(state, playerId, behavior);
            choices.AddRange(mandatoryCosts.Select(cost => {
                var parts = cost.Split(':', 2);
                var choice = ObjectChoice(state, parts[1], "必付额外费用；不是法术目标");
                var label = parts[0] switch {
                    "DESTROY_FRIENDLY_POWERFUL_UNIT" => "摧毁友方强力单位", "DESTROY_FRIENDLY_TRAIT_UNIT" => "摧毁符合属性的友方单位",
                    "RETURN_FRIENDLY_EQUIPMENT" => "返回友方装备", "RETURN_FRIENDLY_UNIT" => "返回友方单位",
                    "EXHAUST_FRIENDLY_UNIT" => "横置友方单位",
                    _ => "摧毁友方单位" };
                return new ActionPromptChoiceDto(cost, $"{label}：{choice.Label}", choice.Reason);
            }));
        }

        if (behavior.MaySacrificeUnitForPrintedCostReduction)
            choices.AddRange(AffordableOptionalSacrificePlayCosts(state, playerId, behavior, sourceObjectId)
                .SelectMany(cost => cost.Choices.Where(choice => !choice.StartsWith(CoreRuleEngine.BoonPlayCostPrefix, StringComparison.Ordinal))
                    .Select(choice => (cost, choice))).DistinctBy(item => item.choice)
                .Select(item => {
                    var target = ObjectChoice(state, item.choice.Split(':', 2)[1], "可选额外费用；不是技能目标");
                    return new ActionPromptChoiceDto(item.choice, $"摧毁友方单位：{target.Label}",
                        behavior.FixedYellowPowerReductionPerSacrificedUnit > 0
                            ? $"可选择任意数量；每名减少 {behavior.FixedYellowPowerReductionPerSacrificedUnit} 黄色符能，仍支付完整法力费用"
                            : $"支付后 {item.cost.Mana.Total} 法力 / {item.cost.GenericPower + item.cost.TypedPower.Values.Sum()} 符能");
                }));

        choices.AddRange(CoreRuleEngine.BoonPlayCostChoices(state, playerId, behavior));

        var echoReduction = EchoCostRules.Reduction(state, playerId);
        foreach (var echo in EchoCostRules.SupportsRepeatResolution(behavior) ? EchoCostRules.Available(state, playerId, behavior) : [])
        {
            var mana = Math.Max(0, echo.Mana - echoReduction);
            if (!Offered(mana, echo: echo)) continue;
            var parts = new List<string>();
            if (mana > 0) parts.Add($"{mana} 法力");
            if (echo.GenericPower > 0) parts.Add($"{echo.GenericPower} 任意符能");
            parts.AddRange(echo.TypedPower.Select(entry => $"{entry.Value} {RuneTraitLabel(entry.Key)}符能"));
            if (echo.PrintedCardNo is { } printedCard)
            {
                var printed = PrintedPowerCostRules.ForCard(printedCard);
                if (printed.Amount > 0) parts.Add($"{printed.Amount} {string.Join("/", printed.Traits.Select(RuneTraitLabel))}符能");
            }
            var origin = echo.Id.StartsWith("ECHO:SOURCE:", StringComparison.Ordinal) ? "辛德拉回响" : echo.PrintedCardNo is null ? "卡牌回响" : "授予回响";
            var reason = echo.PrintedCardNo is null ? "卡牌回响；每项可支付一次" : "授予回响；支付完整基础费用";
            if (echoReduction > 0 && echo.Mana > 0) reason += $"；已减免 {Math.Min(echoReduction, echo.Mana)} 法力";
            choices.Add(new ActionPromptChoiceDto(echo.Id, $"{origin}：{(parts.Count > 0 ? string.Join(" + ", parts) : "免费")}", reason));
            AddReductions([echo.Id]);
        }

        foreach (var haste in CardPermissionKeywordRules.HasteReadyCostChoices(behavior))
        {
            var hasteReadyPowerTrait = haste.Value;
            if (!Offered(behavior.HasteReadyManaCost, behavior.HasteReadyPowerCost, hasteReadyPowerTrait)) continue;
            var powerLabel = string.IsNullOrWhiteSpace(hasteReadyPowerTrait)
                ? $"{behavior.HasteReadyPowerCost} 符能"
                : $"{behavior.HasteReadyPowerCost} {RuneTraitLabel(hasteReadyPowerTrait)}符能";
            choices.Add(new ActionPromptChoiceDto(
                haste.Key,
                $"急速活跃：额外支付 {behavior.HasteReadyManaCost} 法力 / {powerLabel}"));
            AddReductions([haste.Key]);
        }

        if (CanPromptSourceReadyOptionalCost(state, playerId, behavior))
        {
            var sourceReadyTrait = RuneTrait.Normalize(behavior.SourceReadyAdditionalPowerTrait);
            var id = $"SPEND_POWER:{sourceReadyTrait}:{behavior.SourceReadyAdditionalPowerCost}";
            if (Offered(0, behavior.SourceReadyAdditionalPowerCost, sourceReadyTrait))
            {
                choices.Add(new ActionPromptChoiceDto(id,
                    $"{behavior.DisplayName}活跃：支付 {behavior.SourceReadyAdditionalPowerCost} {RuneTraitLabel(sourceReadyTrait)}符能",
                    SourceReadyOptionalCostReason(behavior.SourceReadyConditionKind)));
                AddReductions([id]);
            }
        }

        if (CoreRuleEngine.HasOptionalExperiencePayment(behavior)
            && (ignoresAllCosts || experience >= behavior.OptionalExperienceCost))
        {
            choices.Add(new ActionPromptChoiceDto(
                $"SPEND_EXPERIENCE:{behavior.OptionalExperienceCost}",
                $"消耗 {behavior.OptionalExperienceCost} 经验：" + (behavior.RemovesTargetMightLimitIfExperiencePaid
                    ? "移除目标战力上限" : behavior.UnitEventAbility?.ExemptsControllerIfExperiencePaid == true
                        ? "本次打出技能无需摧毁自己的单位" : $"费用减少 {behavior.ManaReductionIfExperiencePaid}")));
        }

        if (behavior.SourceBoonAdditionalManaCost > 0)
        {
            var id = $"SPEND_MANA:{behavior.SourceBoonAdditionalManaCost}";
            if (Offered(behavior.SourceBoonAdditionalManaCost))
            {
                choices.Add(new ActionPromptChoiceDto(id, $"额外支付 {behavior.SourceBoonAdditionalManaCost} 法力：给予我增益",
                    $"{behavior.DisplayName}的可选额外费用"));
                AddReductions([id]);
            }
        }

        if (behavior.OptionalPowerModifier is { } modifier)
        {
            var id = CoreRuleEngine.OptionalPowerModifierCostId(modifier);
            if (Offered(0, modifier.PowerCost, modifier.Trait))
            {
                choices.Add(new ActionPromptChoiceDto(id, $"额外支付 {modifier.PowerCost} {RuneTraitLabel(modifier.Trait)}符能：第一目标本回合战力 +{modifier.Amount}",
                    $"{behavior.DisplayName}的可选额外费用"));
                AddReductions([id]);
            }
        }

        if (behavior.SourceDrawAdditionalPowerCost > 0 && behavior.SourceDrawCountIfOptionalPowerCostPaid > 0)
        {
            var sourceDrawPowerTrait = RuneTrait.Normalize(behavior.SourceDrawAdditionalPowerTrait);
            var id = $"SPEND_POWER:{sourceDrawPowerTrait}:{behavior.SourceDrawAdditionalPowerCost}";
            if (Offered(0, behavior.SourceDrawAdditionalPowerCost, sourceDrawPowerTrait))
            {
                choices.Add(new ActionPromptChoiceDto(id,
                    $"额外支付 {behavior.SourceDrawAdditionalPowerCost} {RuneTraitLabel(sourceDrawPowerTrait)}符能：抽 {behavior.SourceDrawCountIfOptionalPowerCostPaid} 张牌",
                    $"{behavior.DisplayName}的可选额外费用"));
                AddReductions([id]);
            }
        }

        if (behavior.SourceReadyPowerModifierAdditionalPowerCost > 0 && behavior.SourceReadyPowerModifierAmount != 0)
        {
            var sourceReadyPowerTrait = RuneTrait.Normalize(behavior.SourceReadyPowerModifierAdditionalPowerTrait);
            var id = $"SPEND_POWER:{sourceReadyPowerTrait}:{behavior.SourceReadyPowerModifierAdditionalPowerCost}";
            if (Offered(0, behavior.SourceReadyPowerModifierAdditionalPowerCost, sourceReadyPowerTrait))
            {
                choices.Add(new ActionPromptChoiceDto(id,
                    $"额外支付 {behavior.SourceReadyPowerModifierAdditionalPowerCost} {RuneTraitLabel(sourceReadyPowerTrait)}符能：活跃并本回合战力 +{behavior.SourceReadyPowerModifierAmount}",
                    $"{behavior.DisplayName}的可选额外费用"));
                AddReductions([id]);
            }
        }

        if (CanPromptTargetEffectAdditionalCost(state, playerId, behavior, sourceObjectId))
        {
            AddReductions(TargetEffectAdditionalCostIds(behavior));
            var targetEffectPowerTrait = RuneTrait.Normalize(behavior.TargetEffectAdditionalPowerTrait);
            if (behavior.TargetEffectAdditionalManaCost > 0)
            {
                choices.Add(new ActionPromptChoiceDto(
                    $"SPEND_MANA:{behavior.TargetEffectAdditionalManaCost}",
                    TargetEffectAdditionalManaCostLabel(behavior),
                    $"{behavior.DisplayName}的可选额外费用"));
            }

            if (behavior.TargetEffectAdditionalPowerCost > 0)
            {
                choices.Add(new ActionPromptChoiceDto(
                    $"SPEND_POWER:{targetEffectPowerTrait}:{behavior.TargetEffectAdditionalPowerCost}",
                    TargetEffectAdditionalPowerCostLabel(behavior, targetEffectPowerTrait),
                    $"{behavior.DisplayName}的可选额外费用"));
            }
        }

        choices.AddRange(PlayCardDiscardHandManaReductionOptionalCostChoices(state, playerId, behavior, sourceObjectId));
        choices.AddRange(PlayCardDiscardHandEffectOptionalCostChoices(state, playerId, behavior, sourceObjectId));

        choices.AddRange(PrintedPowerChoices(behavior));
        choices.AddRange(paymentResourceChoices);
        return ignoresAllCosts ? choices.Select(choice => choice with { Label = choice.Label + "（费用已忽略）" }).ToArray() : choices;
    }

    private static IReadOnlyList<ActionPromptChoiceDto> PlayCardDiscardHandEffectOptionalCostChoices(
        MatchState state,
        string playerId,
        CardBehaviorDefinition behavior,
        string? sourceObjectId)
    {
        var createsTokens = behavior.CreatedBaseUnitTokenConditionKind == CardTokenCreationConditionKinds.DiscardHandCardOptionalCostPaid;
        var repeatsEffect = behavior.EffectRepeatCountIfDiscardHandCardOptionalCost > 1;
        if (!repeatsEffect && behavior.DamageAmountIfDiscardHandCardOptionalCost <= 0 && !createsTokens
            || !state.PlayerZones.TryGetValue(playerId, out var zones)) return [];

        return zones.Hand
            .Where(objectId => CanPromptDiscardHandCardAsOptionalCost(state, playerId, sourceObjectId, objectId))
            .Select(objectId => new ActionPromptChoiceDto(
                $"DISCARD_HAND_CARD:{objectId}",
                repeatsEffect ? $"弃置 {PromptHandCardLabel(state, objectId)}：回响"
                    : createsTokens ? $"弃置 {PromptHandCardLabel(state, objectId)}：打出时创建 {behavior.CreatedBaseUnitTokenCount} 名{behavior.CreatedBaseUnitTokenName}"
                    : $"弃置 {PromptHandCardLabel(state, objectId)}：改为造成 {behavior.DamageAmountIfDiscardHandCardOptionalCost} 点伤害",
                $"{behavior.DisplayName}的可选额外费用"))
            .ToArray();
    }

    private static IReadOnlyList<CoreRuleEngine.RenektonPaymentChoice> PlayLegendPayments(
        MatchState state, string playerId, CardBehaviorDefinition behavior, string? sourceObjectId)
    {
        if (CoreRuleEngine.ManaPurposeForPlay(behavior) != ManaPaymentPurpose.PlayUnit) return [];
        var legends = PromptRenektonPaymentChoices(state, playerId);
        if (legends.Count == 0) return [];
        var cache = BuildCacheFor(state)?.PlayLegendPayments;
        var key = new PromptPlayCostKey(playerId, sourceObjectId, behavior);
        if (cache is not null && cache.TryGetValue(key, out var cached)) return cached;
        var result = FundedPlayLegendPayments(state, playerId, behavior, sourceObjectId, legends);
        cache?.Add(key, result);
        return result;
    }

    private static IReadOnlyList<CoreRuleEngine.RenektonPaymentChoice> FundedPlayLegendPayments(
        MatchState state, string playerId, CardBehaviorDefinition behavior, string? sourceObjectId,
        IReadOnlyList<CoreRuleEngine.RenektonPaymentChoice> legends)
    {
        var pool = state.RunePools.GetValueOrDefault(playerId, RunePool.Empty);
        var mana = PromptMinimumManaCost(state, playerId, behavior, sourceObjectId);
        if (MaximumPlayCost(state, playerId, behavior, sourceObjectId).Mana == 0
            && pool.TotalStoredPower < int.MaxValue) return [];
        var maximumMana = AvailablePlayMana(state, pool, behavior)
            + Math.Min(2L + CoreRuleEngine.TapRunePaymentResourceActionIds(state, playerId).Count,
                int.MaxValue - pool.TotalStoredMana);
        if (maximumMana < mana) return [];
        if (CoreRuleEngine.HasOptionalUnitPaymentSelection(behavior))
        {
            var prices = CoreRuleEngine.OptionalSacrificePlayCosts(state, playerId, behavior, sourceObjectId,
                destination: PromptPlayManaDestination(state, playerId, behavior));
            return legends.Where(choice => prices.Any(cost => maximumMana >= cost.Mana.Total
                && RemainingPower(choice, PowerPaymentPurpose.PlayUnit).CanPay(cost.GenericPower, cost.TypedPower))).ToArray();
        }
        return legends.Where(choice => CoreRuleEngine.CanReachPlayPowerCost(state, playerId, behavior,
            RemainingPower(choice, PowerPaymentPurpose.PlayUnit), CoreRuleEngine.SourceReplayPowerCost(state, playerId),
            new Dictionary<string, int>())).ToArray();
    }

    private static int PromptAvailableManaWithLuxSpellOnlyResource(
        MatchState state,
        string playerId,
        CardBehaviorDefinition behavior,
        string? sourceObjectId,
        int extraManaCost = 0,
        int? requiredMana = null)
    {
        var runePool = state.RunePools.TryGetValue(playerId, out var currentPool)
            ? currentPool
            : RunePool.Empty;
        var manaToPay = requiredMana ?? PromptMinimumManaCost(state, playerId, behavior, sourceObjectId, extraManaCost);
        var available = PromptAvailableManaBeforeTap(state, playerId, behavior, sourceObjectId, manaToPay);
        // CN 164.2.a, 445.2.c: a voluntary legend activation must not
        // suppress the ordinary tap route, even if both cover the whole price.
        if (AvailablePlayMana(state, runePool, behavior) < manaToPay)
            available += CoreRuleEngine.TapRunePaymentResourceActionIds(state, playerId).Count;
        if (PlayLegendPayments(state, playerId, behavior, sourceObjectId).Count > 0)
            available += 2;
        // All acquired mana shares the stored-mana capacity, including pools
        // restricted to a different purpose.
        return (int)Math.Min(available, (long)AvailablePlayMana(state, runePool, behavior)
            + Math.Max(0, int.MaxValue - runePool.TotalStoredMana));
    }

    private static long PromptAvailableManaBeforeTap(
        MatchState state,
        string playerId,
        CardBehaviorDefinition behavior,
        string? sourceObjectId,
        int requiredMana)
    {
        var runePool = state.RunePools.GetValueOrDefault(playerId, RunePool.Empty);
        return (long)AvailablePlayMana(state, runePool, behavior)
            + PromptLuxSpellOnlyGeneratedMana(state, playerId, behavior, sourceObjectId, requiredMana);
    }

    // 上界只决定是否提供产费动作。按最贵落点和全部可叠加费用计算，不代选目标或可选减费。
    private static (int Mana, long Power) MaximumPlayCost(MatchState state, string playerId,
        CardBehaviorDefinition behavior, string? sourceObjectId, PlayTargetOptions? targets = null)
    {
        if (CoreRuleEngine.EffectPlayIgnoresAllCosts(state, playerId)) return (0, 0);
        var extra = behavior.HasteReadyManaCost + behavior.SourceBoonAdditionalManaCost + behavior.TargetEffectAdditionalManaCost;
        var echoes = EchoCostRules.SupportsRepeatResolution(behavior) ? EchoCostRules.Available(state, playerId, behavior) : [];
        var reduction = echoes.Count == 0 ? 0 : EchoCostRules.Reduction(state, playerId);
        extra += echoes.Sum(cost => Math.Max(0, cost.Mana - reduction));
        var mana = CoreRuleEngine.CalculatePlayManaCost(state, playerId, behavior, extra, sourceObjectId: sourceObjectId,
            destination: PromptPlayManaDestination(state, playerId, behavior, mostExpensiveDestination: true)).Total;
        // 822.1.b：同一张单位回基地免费，伏击到战场却可能需要支付反应牌增费。
        var reaction = CoreRuleEngine.BattlefieldReactionPowerIncrease(state, playerId, behavior);
        if (state.PendingEffectPlay is not null && behavior.PlaysSourceToBaseAsUnit && AmbushInteractionSpecRules.HasAmbush(behavior.CardNo))
            foreach (var destination in CoreRuleEngine.EffectPlayDestinations(state, playerId, behavior))
                reaction = Math.Max(reaction, CoreRuleEngine.BattlefieldReactionPowerIncrease(state, playerId,
                    CoreRuleEngine.AmbushTimingBehavior(state, playerId, behavior, destination)));
        var power = (long)PrintedPowerCostRules.ForPlay(behavior).Amount + CoreRuleEngine.SourceReplayPowerCost(state, playerId)
            + reaction
            + CoreRuleEngine.OpponentSpellCostIncreases(state, playerId, behavior).Power
            + CoreRuleEngine.BattlefieldUnitPlayGrants(state, playerId, behavior).Sum(grant => grant.Ability.Amount)
            + behavior.HasteReadyPowerCost + behavior.SourceDrawAdditionalPowerCost + behavior.SourceReadyAdditionalPowerCost
            + behavior.SourceReadyPowerModifierAdditionalPowerCost + (behavior.OptionalPowerModifier?.PowerCost ?? 0)
            + behavior.TargetEffectAdditionalPowerCost + (targets?.MaximumWard ?? 0) * (1L + echoes.Count)
            + echoes.Sum(cost => cost.GenericPower + cost.TypedPower.Values.Sum()
                + (cost.PrintedCardNo is { } card ? PrintedPowerCostRules.ForCard(card).Amount : 0));
        return (mana, behavior.DamageAmountFromOptionalPowerCost || behavior.MayPayAnyAdditionalPower ? int.MaxValue : power);
    }

    private static int PromptLuxSpellOnlyGeneratedMana(
        MatchState state,
        string playerId,
        CardBehaviorDefinition behavior,
        string? sourceObjectId,
        int requiredMana)
    {
        if (!IsPromptSpellPlayBehavior(behavior))
        {
            return 0;
        }

        var runePool = state.RunePools.TryGetValue(playerId, out var currentPool)
            ? currentPool
            : RunePool.Empty;
        var sources = PromptLuxSpellOnlyResourceSourceObjectIds(state, playerId, sourceObjectId).Count;
        var capacity = Math.Max(0, int.MaxValue - runePool.TotalStoredMana);
        return Math.Min(sources, capacity / P4ActivatedAbilityCatalog.LuxGeneratedMana) * P4ActivatedAbilityCatalog.LuxGeneratedMana;
    }

    private static IReadOnlyList<string> PromptLuxSpellOnlyResourceSourceObjectIds(
        MatchState state,
        string playerId,
        string? playedSourceObjectId)
    {
        if (!state.PlayerZones.TryGetValue(playerId, out var zones))
        {
            return [];
        }

        return zones.Base
            .Concat(zones.Battlefields)
            .Where(objectId => !string.Equals(objectId, playedSourceObjectId, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .Where(objectId => CanPromptLuxSpellOnlyResourceSource(state, playerId, objectId))
            .OrderBy(objectId => objectId, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool PromptPlayerPlayedSpellThisTurn(MatchState state, string playerId)
    {
        return state.UntilEndOfTurnEffects.Contains(
            $"{PlayedSpellThisTurnEffectPrefix}{playerId}",
            StringComparer.Ordinal);
    }

    private static IReadOnlyList<ActionPromptChoiceDto> PlayCardPaymentResourceChoicesForBehavior(
        MatchState state,
        string playerId,
        CardBehaviorDefinition behavior,
        string? sourceObjectId,
        (int Mana, long Power) maximum)
    {
        if (maximum == (0, 0L)) return [];
        var current = state.RunePools.GetValueOrDefault(playerId, RunePool.Empty);
        IReadOnlyList<ActionPromptChoiceDto> tapChoices = maximum.Mana > AvailablePlayMana(state, current, behavior)
            ? CoreRuleEngine.TapRunePaymentResourceActionIds(state, playerId)
            .Select(id =>
            {
                var objectId = id["TAP_RUNE:".Length..];
                var choice = ObjectChoice(state, objectId, "payment resource action: tap rune while playing card");
                return new ActionPromptChoiceDto(
                    id,
                    $"横置符文支付：{choice.Label}",
                    "横置此符文获得 1 点法力并继续支付出牌费用");
            })
            .ToArray()
            : [];
        var legends = PlayLegendPayments(state, playerId, behavior, sourceObjectId);
        var recycles = RecycleRunePaymentResourceChoices(state, playerId, "回收符文获得符能", afterLegend: legends.Count > 0);
        var resources = tapChoices.Concat(recycles)
            .Concat(PlayCardLuxSpellOnlyResourceChoicesForBehavior(state, playerId, behavior, sourceObjectId));
        if (legends.Count == 0) return resources.ToArray();

        var pool = state.RunePools.GetValueOrDefault(playerId, RunePool.Empty);
        CoreRuleEngine.TrySelectPlayPowerCost(state, playerId, behavior, null,
            PaymentCostRules.PowerPoolForPurpose(pool, PowerPaymentPurpose.PlayUnit),
            CoreRuleEngine.SourceReplayPowerCost(state, playerId), new Dictionary<string, int>(),
            out var generic, out var typed,
            optionalPlayReduction: CoreRuleEngine.AvailableOptionalPlayPowerReduction(state, playerId, behavior));
        return resources.Concat(LegendPaymentOptions(legends, PowerPaymentPurpose.PlayUnit, generic, typed)).ToArray();
    }

    private static IReadOnlyDictionary<string, int> PlayCardPaymentResourcePowerByTraitForBehavior(
        MatchState state, string playerId, CardBehaviorDefinition behavior, string? sourceObjectId)
        => PlayCardPaymentResourcePowerByTrait(state, RecycleRunePaymentResourceChoices(state, playerId,
            "回收符文获得符能", afterLegend: PlayLegendPayments(state, playerId, behavior, sourceObjectId).Count > 0));

    private static IReadOnlyDictionary<string, int> PlayCardPaymentResourcePowerByTrait(
        MatchState state,
        IReadOnlyList<ActionPromptChoiceDto> paymentResourceChoices)
    {
        if (paymentResourceChoices.Count == 0)
        {
            return new Dictionary<string, int>(StringComparer.Ordinal);
        }

        var powerByTrait = paymentResourceChoices
            .Select(choice => TryParseRecycleRunePaymentActionId(choice.Id, out var objectId)
                && state.CardObjects.TryGetValue(objectId, out var runeState)
                && TryGetRuneTrait(runeState, out var runeTrait)
                    ? runeTrait
                    : string.Empty)
            .Where(trait => !string.IsNullOrWhiteSpace(trait))
            .GroupBy(trait => trait, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.Count() * BasicRuneRecyclePowerGain,
                StringComparer.Ordinal);

        return powerByTrait;
    }

    private static bool CanPromptTargetEffectAdditionalCost(MatchState state, string playerId,
        CardBehaviorDefinition behavior, string? sourceObjectId)
        => (behavior.TargetEffectAdditionalManaCost > 0 || behavior.TargetEffectAdditionalPowerCost > 0)
            && CanCoverMinimumPlayCost(state, playerId, behavior, sourceObjectId, behavior.TargetEffectAdditionalManaCost,
                behavior.TargetEffectAdditionalPowerCost, RuneTrait.Normalize(behavior.TargetEffectAdditionalPowerTrait))
            && (CoreRuleEngine.HasIndependentPermanentTargets(behavior)
                || PromptTargetChoicesForIndex(state, playerId, behavior, 0, sourceObjectId).Count > 0);

    private static IReadOnlyList<string> TargetEffectAdditionalCostIds(CardBehaviorDefinition behavior)
    {
        var costs = new List<string>();
        if (behavior.TargetEffectAdditionalManaCost > 0) costs.Add($"SPEND_MANA:{behavior.TargetEffectAdditionalManaCost}");
        if (behavior.TargetEffectAdditionalPowerCost > 0)
            costs.Add($"SPEND_POWER:{RuneTrait.Normalize(behavior.TargetEffectAdditionalPowerTrait)}:{behavior.TargetEffectAdditionalPowerCost}");
        return costs;
    }

    private static IReadOnlyDictionary<string, object?> CardChoiceMetadataFor(MatchState state, string playerId)
    {
        var choice = state.PendingCardChoice;
        if (choice is null)
        {
            return new Dictionary<string, object?>
            {
                ["serverCardChoiceState"] = "WAIT"
            };
        }

        var ownChoice = string.Equals(choice.PlayerId, playerId, StringComparison.Ordinal);
        var metadata = new Dictionary<string, object?>
        {
            ["choiceId"] = choice.ChoiceId,
            ["choiceWindow"] = choice.ChoiceWindow,
            ["choosingPlayerId"] = choice.PlayerId,
            ["requiredCount"] = choice.RequiredCount,
            ["maxCount"] = choice.MaxCount,
            ["reason"] = choice.Reason,
            ["sourceObjectId"] = ResolutionResult.VisibleObjectIdForViewer(state, choice.SourceObjectId, playerId),
            ["effectKind"] = choice.EffectKind,
            ["legalCount"] = choice.LegalObjectIds.Count,
            ["contextCount"] = choice.ContextObjectIds.Count,
            ["serverCardChoiceState"] = ownChoice ? "PENDING" : "WAITING"
        };

        if (ownChoice)
        {
            metadata["cardChoices"] = PendingCardChoiceDtos(state, choice);
            if (choice.DeckContext is not null)
                metadata["viewedCards"] = choice.ContextObjectIds.Select(id => new ActionPromptChoiceDto(id, CoreRuleEngine.DeckChoiceLabel(state, id), state.StackItems.LastOrDefault() is { } deckItem && CoreRuleEngine.DeckPlaySequenceReveals(deckItem) ? "已公开展示" : "仅你可见；查看不等于展示")).ToArray();
            if (choice.HandContext is not null)
            {
                metadata["viewedCardsPublic"] = true;
                metadata["viewedCards"] = choice.ContextObjectIds.Select(id => new ActionPromptChoiceDto(id, CoreRuleEngine.DeckChoiceLabel(state, id), "已公开展示")).ToArray();
            }
            metadata["legalObjectIds"] = choice.LegalObjectIds;
            if (choice.ChoiceWindow == "TRIGGER_CONFIRMATION" && choice.MaxCount > 1 && choice.ResolvingStackItemId is { } stackId
                && state.StackItems.Any(item => item.StackItemId == stackId && item.LocationDamage is not null))
            {
                // 198.1、355.9.b：第三次选择也要排除首次所选的位置，不能只看上一步。
                metadata["exclusiveChoiceGroups"] = choice.LegalObjectIds
                    .GroupBy(id => CoreRuleEngine.LocationDamageKey(state.ObjectLocations[id]))
                    .Where(group => group.Count() > 1).Select(group => group.ToArray()).ToArray();
            }
        }

        ResolutionResult.HidePrivateDeckCounts(metadata, choice, ownChoice);
        return metadata;
    }

    private static IReadOnlyList<ActionPromptChoiceDto> PendingCardChoiceDtos(
        MatchState state,
        PendingCardChoiceState choice)
    {
        return choice.LegalObjectIds
            .Select(objectId => choice.ChoiceWindow == CoreRuleEngine.ReadiedModeWindow
                ? new ActionPromptChoiceDto(objectId, CoreRuleEngine.ReadiedModeLabel(objectId), choice.Reason)
                : choice.ChoiceWindow == CoreRuleEngine.BombRebuildChoiceWindow
                ? new ActionPromptChoiceDto(objectId, "公开战场 " + objectId, choice.Reason)
                : choice.ChoiceWindow == CoreRuleEngine.UnitEventPlayerWindow
                ? new ActionPromptChoiceDto(objectId, objectId == choice.PlayerId ? $"自己（{state.Seats[objectId]}）" : $"对手（{state.Seats[objectId]}）", choice.Reason)
                : choice.ChoiceWindow == CoreRuleEngine.UnitEventModeWindow
                ? new ActionPromptChoiceDto(objectId, CoreRuleEngine.UnitEventModeLabel(state, choice, objectId), choice.Reason)
                : choice.ChoiceWindow == CoreRuleEngine.AttachmentModeWindow
                ? new ActionPromptChoiceDto(objectId, CoreRuleEngine.AttachmentModeLabel(state, choice, objectId), choice.Reason)
                : choice.ChoiceWindow == CoreRuleEngine.TemperedBaseCostWindow
                ? new ActionPromptChoiceDto(objectId, objectId.StartsWith(CoreRuleEngine.ExhaustFriendlyUnitOptionalCostPrefix, StringComparison.Ordinal)
                    ? "让" + ObjectChoice(state, objectId[CoreRuleEngine.ExhaustFriendlyUnitOptionalCostPrefix.Length..], "装配费用").Label + "变为休眠状态"
                    : "支付调整后的装配符能费用", choice.Reason)
                : choice.ChoiceWindow == CoreRuleEngine.DravenDeathOpponentWindow
                ? new ActionPromptChoiceDto(objectId, $"对手 {objectId} 获得 1 分", choice.Reason)
                : choice.ChoiceWindow == CoreRuleEngine.ResolutionDamageChoiceWindow
                ? new ActionPromptChoiceDto(objectId, "允许法术控制者抓牌", choice.Reason)
                : choice.HandContext is not null
                ? new ActionPromptChoiceDto(objectId, CoreRuleEngine.DeckChoiceLabel(state, objectId), choice.Reason)
                : choice.ChoiceWindow == "TRIGGER_CONFIRMATION"
                ? new ActionPromptChoiceDto(objectId, CoreRuleEngine.DeckChoiceLabel(state, objectId), choice.Reason)
                : choice.DeckContext is null ? ObjectChoice(state, objectId, "可选卡牌")
                : new ActionPromptChoiceDto(objectId, CoreRuleEngine.DeckChoiceLabel(state, objectId), choice.ChoiceWindow == "INSIGHT" ? "选择回收；不选则留在牌库顶" : choice.ChoiceWindow == "INSIGHT_ORDER" ? "按从顶到底顺序选择" : "选择加入手牌"))
            .ToArray();
    }

    private static IReadOnlyDictionary<string, object?> PayCostMetadataFor(MatchState state, string playerId)
    {
        var payment = state.PendingPayment;
        if (payment is null
            || !string.Equals(payment.PlayerId, playerId, StringComparison.Ordinal))
        {
            return new Dictionary<string, object?>
            {
                ["paymentState"] = "WAIT"
            };
        }

        var runePool = state.RunePools.TryGetValue(playerId, out var currentPool)
            ? currentPool
            : RunePool.Empty;
        var reachability = new RunePaymentReachability(runePool, PendingPaymentResourcePowerByTrait(state, payment));
        var view = new Dictionary<string, object?>
        {
            ["paymentId"] = payment.PaymentId,
            ["paymentWindow"] = payment.PaymentWindow,
            ["cost"] = PendingPaymentCostView(payment),
            ["paymentChoices"] = PendingPaymentChoiceDtos(state, payment),
            ["paymentResourceChoices"] = PendingPaymentResourceChoiceDtos(state, payment),
            ["paymentResourcePowerByChoice"] = PendingPaymentResourcePowerByChoice(state, payment),
            ["paymentResourceActionIds"] = CoreRuleEngine.PendingPaymentResourceActionIds(state, payment),
            ["serverPaymentState"] = "PENDING",
            ["resourceLedgerBeforePayment"] = new Dictionary<string, object?>
            {
                ["mana"] = runePool.Mana,
                ["power"] = runePool.Power,
                ["powerByTrait"] = runePool.PowerByTrait
            },
            ["availablePowerWithPaymentResources"] = reachability.MaximumTotal,
            ["availablePowerByTraitWithPaymentResources"] = reachability.TraitUpperBounds()
        };
        // Tapping the first missingMana runes offered and recycling the first missingPower pays when payable is true.
        // Whoever picks other runes checks their colors against usablePool, since a restricted resource may pay as well.
        // A rule choice asks a question instead, and its options carry their own prices.
        if (payment.PaymentWindow != CoreRuleEngine.RuleChoiceWindow)
        {
            var usable = CoreRuleEngine.PendingPaymentUsablePool(state, payment);
            view["usablePool"] = new Dictionary<string, object?> {
                ["mana"] = usable.Mana, ["power"] = usable.Power, ["powerByTrait"] = usable.PowerByTrait };
            var missing = CoreRuleEngine.PendingPaymentShortfall(state, payment);
            view["missingMana"] = missing.Mana;
            view["missingPower"] = missing.Power;
            view["payable"] = CoreRuleEngine.CanPayPendingPayment(state, payment);
        }
        return WithPowerCapacity(view, reachability);
    }

    // Both players read the same numbers, and only the assigning one is asked to act on them.
    private static IReadOnlyDictionary<string, object?> AssignCombatDamageMetadataFor(MatchState state, string playerId)
    {
        var shared = OncePerPrompt(state, CombatDamageMetadata);
        return shared.TryGetValue("assigningPlayerId", out var assigning) && string.Equals(playerId, assigning as string, StringComparison.Ordinal)
            ? new Dictionary<string, object?>(shared) { ["battleState"] = "PENDING_ASSIGNMENT" }
            : shared;
    }

    private static IReadOnlyDictionary<string, object?> CombatDamageMetadata(MatchState state)
    {
        var battle = state.BattleState;
        if (!ResolutionResult.HasOpenBattleDamageAssignmentWindow(state))
        {
            return new Dictionary<string, object?>
            {
                ["assignmentState"] = "WAIT"
            };
        }

        var assigningPlayerId = ResolutionResult.BattleDamageAssigningPlayerId(state) ?? string.Empty;
        var damagePool = ResolutionResult.BattleDamagePoolFor(state, battle);
        var legalTargets = ResolutionResult.BattleDamageLegalTargetsFor(state, battle);
        var existingDamage = ResolutionResult.BattleExistingDamageFor(state, battle);
        var lethalDamageThreshold = ResolutionResult.BattleLethalDamageThresholdFor(state, battle);
        var requiredAssignments = ResolutionResult.BattleRequiredAssignmentsFor(state, battle);
        var assigningSourceIds = ResolutionResult.BattleDamageRequiredSourceIdsForPlayer(state, battle, assigningPlayerId);
        var assigningSourceSet = assigningSourceIds.ToHashSet(StringComparer.Ordinal);
        var assignableDamagePool = damagePool
            .Where(entry => assigningSourceSet.Contains(entry.Key))
            .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        var assignableLegalTargets = legalTargets
            .Where(entry => assigningSourceSet.Contains(entry.Key))
            .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        var requiredAssignmentsForPrompt = requiredAssignments
            .Where(requirement => requirement.TryGetValue("sourceObjectId", out var sourceObjectId)
                && sourceObjectId is string source
                && assigningSourceSet.Contains(source))
            .ToArray();
        var battleParticipants = ResolutionResult.BattleParticipantObjectIds(battle)
            .Select(objectId => new Dictionary<string, object?>
            {
                ["objectId"] = objectId,
                ["role"] = ResolutionResult.BattleParticipantRole(battle, objectId),
                ["displayName"] = state.CardObjects.TryGetValue(objectId, out var participant)
                    && !participant.IsFaceDown && !string.IsNullOrWhiteSpace(participant.CardNo)
                    && CardBehaviorRegistry.TryGetByCardNo(participant.CardNo, out var behavior)
                        ? behavior.DisplayName : string.Empty,
                ["controllerId"] = battle.ParticipantControllerIds.TryGetValue(objectId, out var controllerId)
                    ? controllerId
                    : string.Empty,
                ["power"] = ResolutionResult.BattleEffectivePowerFor(state, objectId),
                ["damage"] = existingDamage.TryGetValue(objectId, out var damage) ? damage : 0
            })
            .ToArray();
        var assignmentChoices = assignableDamagePool
            .Where(entry => entry.Value > 0 && assignableLegalTargets.TryGetValue(entry.Key, out var targets) && targets.Count > 0)
            .SelectMany(entry => assignableLegalTargets[entry.Key].Select(targetObjectId => new ActionPromptChoiceDto(
                $"{entry.Key}->{targetObjectId}",
                $"{entry.Key} -> {targetObjectId}",
                $"分配 {entry.Value} 点战斗伤害候选")))
            .ToArray();

        return new Dictionary<string, object?>
        {
            ["battleId"] = battle.BattleId,
            ["battlefieldId"] = battle.BattlefieldObjectId,
            ["assigningPlayerId"] = assigningPlayerId,
            ["damagePool"] = damagePool,
            ["assignableDamagePool"] = assignableDamagePool,
            ["totalAssignableDamage"] = assignableDamagePool.Values.Sum(value => (long)value),
            ["assignmentRule"] = "SIDE_POOL_LETHAL_PRIORITY",
            ["suggestedDamageByTarget"] = CoreRuleEngine.SuggestCombatDamageByTarget(state, battle, assigningSourceIds),
            ["targetPriority"] = ResolutionResult.BattleParticipantObjectIds(battle)
                .ToDictionary(id => id, id => CoreRuleEngine.CombatDamageTargetPriorityFor(state, id), StringComparer.Ordinal),
            ["targetPriorityOptions"] = ResolutionResult.BattleParticipantObjectIds(battle)
                .ToDictionary(id => id, id => CoreRuleEngine.CombatDamageTargetPriorityOptionsFor(state, id), StringComparer.Ordinal),
            ["assignmentGuidance"] = "免伤单位可以忽略。其余单位先分配壁垒，再分配普通单位，最后分配后排；同时拥有壁垒和后排的单位可以选择最先或最后分配，同级可自由选择。一个目标达到致命伤害后才能分配下一个目标。",
            ["assigningSourceObjectIds"] = assigningSourceIds,
            ["legalTargets"] = assignableLegalTargets,
            ["allLegalTargets"] = legalTargets,
            ["existingDamage"] = existingDamage,
            ["lethalDamageThreshold"] = lethalDamageThreshold,
            // Zero means no mandatory assignment for these IDs, never lethal damage.
            ["damageImmuneTargetIds"] = ResolutionResult.BattleParticipantObjectIds(battle).Where(id => DamageImmunityRules.CannotTakeDamage(state, state.CardObjects[id])).ToArray(),
            ["requiredAssignments"] = requiredAssignmentsForPrompt,
            ["allRequiredAssignments"] = requiredAssignments,
            ["submittedAssignments"] = ResolutionResult.BattleDamageAssignmentLedgerFor(state, battle),
            ["assignmentChoices"] = assignmentChoices,
            ["battleParticipants"] = battleParticipants,
            ["battleState"] = "WAITING_FOR_ASSIGNMENT",
            ["participantControllerIds"] = battle.ParticipantControllerIds,
            ["damageLedger"] = new Dictionary<string, object?>
            {
                ["existingDamage"] = existingDamage,
                ["pendingDamage"] = damagePool
            }
        };
    }

    private static IReadOnlyDictionary<string, object?> RevealCardSourceRequirementView(
        RevealCardPromptRequirement requirement)
    {
        var view = new Dictionary<string, object?>
        {
            ["sourceObjectId"] = requirement.SourceObjectId,
            ["cardNo"] = requirement.CardNo,
            ["displayName"] = requirement.DisplayName,
            ["mode"] = requirement.Mode,
            ["modeLabel"] = requirement.ModeLabel,
            ["destinationChoices"] = requirement.DestinationChoices,
            ["optionalCostChoices"] = requirement.OptionalCostChoices,
            ["targetChoicesByIndex"] = requirement.TargetChoicesByIndex,
            ["legalTargetSelections"] = requirement.LegalTargetSelections,
            ["minTargetCount"] = requirement.MinTargetCount,
            ["maxTargetCount"] = requirement.MaxTargetCount,
            ["targetScope"] = requirement.TargetScope,
            ["requiredOptionalCosts"] = requirement.RequiredOptionalCosts,
            ["composable"] = requirement.Composable,
            ["unsupportedReason"] = requirement.UnsupportedReason
        };
        if (requirement.SharedBattlefieldChoicesByTargetObjectId is { } choices)
            view["destinationChoicesByTargetObjectId"] = choices;
        return view;
    }

    private static IReadOnlyDictionary<string, object?> HideCardSourceRequirementView(
        HideCardPromptRequirement requirement)
    {
        return new Dictionary<string, object?>
        {
            ["sourceObjectId"] = requirement.SourceObjectId,
            ["cardNo"] = requirement.CardNo,
            ["displayName"] = requirement.DisplayName,
            ["destinationChoices"] = requirement.DestinationChoices,
            ["optionalCostChoices"] = requirement.OptionalCostChoices,
            ["paymentResourceChoices"] = requirement.PaymentResourceChoices,
            ["paymentResourcePowerByChoice"] = requirement.PaymentResourcePowerByChoice,
            ["manaCost"] = requirement.ManaCost,
            ["powerCost"] = requirement.OptionalCostChoices.Any(c => c.Id == StandbyHideOptionalCost) ? 1 : 0,
            ["requiredOptionalCostChoiceCount"] = 1,
            ["costsByChoice"] = requirement.OptionalCostChoices.ToDictionary(c => c.Id, c => (object)new Dictionary<string, object?> { ["mana"] = c.Id == StandbyHideTeemoOptionalCost ? 1 : 0, ["power"] = c.Id == StandbyHideOptionalCost ? 1 : 0 }),
            ["composable"] = requirement.Composable,
            ["unsupportedReason"] = requirement.UnsupportedReason
        };
    }

    private static IReadOnlyDictionary<string, object?> DeclareBattleMetadataFor(MatchState state, string playerId)
    {
        var sourceRequirements = DeclareBattleSourceRequirements(state, playerId)
            .Select(DeclareBattleSourceRequirementView)
            .ToArray();
        return new Dictionary<string, object?>
        {
            ["sourcePolicy"] = "implemented-declare-battle-attacker-only",
            ["targetPolicy"] = "source-specific-server-filtered-defenders",
            ["battlefieldPolicy"] = "source-specific-server-filtered-battlefields",
            ["optionalCostPolicy"] = "source-specific-required-combat-assignment-plus-server-filtered-brush-score-replacement",
            ["attackerCount"] = 1,
            ["attackerCountMin"] = 1,
            ["attackerCountMax"] = sourceRequirements.Select(requirement => (int)requirement["maxAttackerCount"]!).DefaultIfEmpty(0).Max(),
            ["defenderCountMin"] = 1,
            ["defenderCountMax"] = sourceRequirements.Select(requirement => (int)requirement["maxDefenderCount"]!).DefaultIfEmpty(0).Max(),
            ["multiAttackerPolicy"] = "all-units-at-physical-battlefield",
            ["multiDefenderPolicy"] = "all-units-at-physical-battlefield",
            ["multiParticipantBattlePolicy"] = "server-includes-all-physical-battlefield-participants",
            ["samePriorityAssignmentPolicy"] = "preserve-player-submitted-object-order-within-same-priority",
            ["candidateFiltering"] = "battlefield-zone-controlled-face-up-units-not-already-in-combat",
            ["sourceRequirements"] = sourceRequirements
        };
    }

    private static IReadOnlyDictionary<string, object?> DeclareBattleSourceRequirementView(
        DeclareBattlePromptRequirement requirement)
    {
        return new Dictionary<string, object?>
        {
            ["sourceObjectId"] = requirement.SourceObjectId,
            ["cardNo"] = requirement.CardNo,
            ["displayName"] = requirement.DisplayName,
            ["minAttackerCount"] = requirement.MinAttackerCount,
            ["maxAttackerCount"] = requirement.MaxAttackerCount,
            ["attackerCountLabel"] = requirement.AttackerCountLabel,
            ["attackerChoicesByIndex"] = requirement.AttackerChoicesByIndex,
            ["minDefenderCount"] = requirement.MinDefenderCount,
            ["maxDefenderCount"] = requirement.MaxDefenderCount,
            ["defenderCountLabel"] = requirement.DefenderCountLabel,
            ["targetChoicesByIndex"] = requirement.TargetChoicesByIndex,
            ["battlefieldChoices"] = requirement.BattlefieldChoices,
            ["optionalCostChoices"] = requirement.OptionalCostChoices,
            ["requiredOptionalCosts"] = requirement.RequiredOptionalCosts,
            ["composable"] = requirement.Composable,
            ["unsupportedReason"] = requirement.UnsupportedReason
        };
    }

    private static IReadOnlyDictionary<string, object?> LegendActionSourceRequirementView(
        LegendActionPromptRequirement requirement)
    {
        var view = new Dictionary<string, object?>
        {
            ["sourceObjectId"] = requirement.SourceObjectId,
            ["cardNo"] = requirement.CardNo,
            ["abilityId"] = requirement.AbilityId,
            ["displayName"] = requirement.DisplayName,
            ["abilityLabel"] = requirement.AbilityLabel,
            ["manaCost"] = requirement.ManaCost,
            ["availableMana"] = requirement.AvailableMana,
            ["availableManaWithPaymentResources"] = requirement.AvailableManaWithPaymentResources,
            ["experienceCost"] = requirement.ExperienceCost,
            ["minTargetCount"] = requirement.MinTargetCount,
            ["maxTargetCount"] = requirement.MaxTargetCount,
            ["targetCountLabel"] = requirement.MinTargetCount == requirement.MaxTargetCount
                ? requirement.MaxTargetCount.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : $"{requirement.MinTargetCount}-{requirement.MaxTargetCount}",
            ["targetScopeLabel"] = requirement.TargetScopeLabel,
            ["targetChoicesByIndex"] = requirement.TargetChoicesByIndex,
            ["optionalCostChoices"] = requirement.OptionalCostChoices,
            ["paymentResourceChoices"] = requirement.PaymentResourceChoices ?? [],
            ["paymentResourcePowerByChoice"] = requirement.PaymentResourcePowerByChoice
                ?? new Dictionary<string, IReadOnlyDictionary<string, object?>>(),
            ["availablePower"] = requirement.AvailablePower,
            ["availablePowerWithPaymentResources"] = requirement.AvailablePowerWithPaymentResources,
            ["paymentResourceOrderMatters"] = true,
            ["requiredOptionalCosts"] = requirement.RequiredOptionalCosts,
            ["timingLabel"] = requirement.TimingLabel,
            ["exhaustsSource"] = requirement.ExhaustsSource,
            ["composable"] = requirement.Composable,
            ["unsupportedReason"] = requirement.UnsupportedReason
        };

        if (requirement.RequiredAdditionalCostChoiceCount > 0)
        {
            view["additionalCostChoices"] = requirement.OptionalCostChoices;
            view["requiredAdditionalCostChoiceCount"] = requirement.RequiredAdditionalCostChoiceCount;
        }

        if (requirement.PowerCost > 0 || requirement.SpellshieldTaxPowerByTargetObjectId?.Values.Any(value => value > 0) == true)
        {
            view["powerCost"] = requirement.PowerCost;
            view["powerSpendSelection"] = PlayPowerSpendSelectionRules.Metadata;
        }

        if (requirement.SpellshieldTaxPowerByTargetObjectId is not null)
            view["spellshieldTaxPowerByTargetObjectId"] = requirement.SpellshieldTaxPowerByTargetObjectId;

        return view;
    }

    private static IReadOnlyDictionary<string, object?> ActivateAbilitySourceRequirementView(
        MatchState state,
        ActivateAbilityPromptRequirement requirement)
    {
        var view = new Dictionary<string, object?>
        {
            ["sourceObjectId"] = requirement.SourceObjectId,
            ["cardNo"] = requirement.CardNo,
            ["abilityId"] = requirement.AbilityId,
            ["displayName"] = requirement.DisplayName,
            ["abilityLabel"] = requirement.AbilityLabel,
            ["manaCost"] = requirement.ManaCost,
            ["availableMana"] = requirement.AvailableMana,
            ["availableManaWithPaymentResources"] = requirement.AvailableManaWithPaymentResources,
            ["powerCost"] = requirement.PowerCost,
            ["experienceCost"] = requirement.ExperienceCost,
            ["powerCostByTrait"] = requirement.PowerCostByTrait,
            ["minTargetCount"] = requirement.MinTargetCount,
            ["maxTargetCount"] = requirement.MaxTargetCount,
            ["targetCountLabel"] = requirement.MinTargetCount == requirement.MaxTargetCount
                ? requirement.MaxTargetCount.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : $"{requirement.MinTargetCount}-{requirement.MaxTargetCount}",
            ["targetScopeLabel"] = requirement.TargetScopeLabel,
            ["targetChoicesByIndex"] = requirement.TargetChoicesByIndex,
            ["optionalCostChoices"] = requirement.OptionalCostChoices,
            ["paymentResourceChoices"] = requirement.PaymentResourceChoices,
            ["paymentResourcePowerByChoice"] = requirement.PaymentResourcePowerByChoice,
            ["availablePower"] = requirement.AvailablePower,
            ["availablePowerByTrait"] = requirement.AvailablePowerByTrait,
            ["availablePowerWithPaymentResources"] = requirement.AvailablePowerWithPaymentResources,
            ["availablePowerByTraitWithPaymentResources"] = requirement.AvailablePowerByTraitWithPaymentResources,
            ["requiredOptionalCosts"] = requirement.RequiredOptionalCosts,
            ["exhaustsSource"] = requirement.ExhaustsSource,
            ["resolvesImmediately"] = requirement.ResolvesImmediately,
            ["composable"] = requirement.Composable,
            ["unsupportedReason"] = requirement.UnsupportedReason
        };

        // 204.3.a：转换零点也要选定数量，不能省略这次选择。
        if (requirement.Conversion is { } conversion)
        {
            view["requiredOptionalCostChoiceCount"] = 1;
            var key = conversion.ManaToPower ? "availableMana" : "availablePower";
            view[key] = conversion.Maximum;
            view[key + "WithPaymentResources"] = conversion.WithPaymentResources;
        }
        if (requirement.RequiredAdditionalCostChoiceCount > 0)
        {
            view["additionalCostChoices"] = requirement.AdditionalCostChoices;
            view["requiredAdditionalCostChoiceCount"] = requirement.RequiredAdditionalCostChoiceCount;

            if (requirement.MovesToExhaustedCostUnit)
            {
                // 355.16：选定移动对象后，只能休眠另一名单位来支付费用。
                view["additionalCostChoiceIdsByTargetObjectId"] = requirement.TargetChoicesByIndex["0"].ToDictionary(
                    target => target.Id, target => (requirement.AdditionalCostChoices ?? [])
                        .Where(cost => CoreRuleEngine.CanMoveWithExhaustCost(target.Id, cost.Id))
                        .Select(cost => cost.Id).ToArray(), StringComparer.Ordinal);
            }

            // Recycle-Might's graveyard card is presented in optionalCostChoices,
            // but the skill requires exactly one of those choices. Keep the
            // dedicated count in the prompt so clients can enforce that
            // cardinality instead of treating every optional cost as optional.
            if (requirement.OptionalCostChoices.Any(choice =>
                    choice.Id.StartsWith(RecycleGraveyardCardAdditionalCostPrefix, StringComparison.Ordinal)))
            {
                view["requiredOptionalCostChoiceCount"] = 1;
            }
        }
        if (requirement.PaymentResourceChoices.Count > 0)
            view["paymentResourceOrderMatters"] = true;
        if (requirement.SpellshieldTaxPowerByTargetObjectId is { Count: > 0 } taxes)
        {
            view["appliesSpellshieldTargetTax"] = true;
            view["spellshieldTaxPowerByTargetObjectId"] = taxes;
        }
        if (P4ActivatedAbilityCatalog.TryGetByAbilityId(requirement.AbilityId, out var sharedPaymentAbility)
            && sharedPaymentAbility.UsesSharedPayment
            && (requirement.PowerCost > 0 || requirement.PowerCostByTrait.Count > 0
                || requirement.SpellshieldTaxPowerByTargetObjectId?.Values.Any(value => value > 0) == true))
            view["powerSpendSelection"] = PlayPowerSpendSelectionRules.Metadata;
        if (requirement.AbilityInstanceId is not null)
        {
            view["abilityInstanceId"] = requirement.AbilityInstanceId;
            view["abilityChoiceId"] = ActivationChoiceId(requirement);
        }
        // Borrowed exhaust skills already encode the instance in abilityId.
        if (requirement.CopyEquipmentObjectId is not null)
            view["copyEquipmentObjectId"] = requirement.CopyEquipmentObjectId;
        if (P4ActivatedAbilityCatalog.TryGetByAbilityId(requirement.AbilityId, out var powerAbility)
            && powerAbility.Kind == ActivatedAbilityKinds.UnitPowerModifierUntilEndOfTurn)
        {
            view["powerModifierAmount"] = powerAbility.PowerModifierAmount;
            view["minimumPowerAfterModifier"] = powerAbility.MinimumPowerAfterModifier;
            view["appliesSpellshieldTargetTax"] = true;
            view["stackPolicy"] = "ordinary-stack-item-before-power-modifier";
            view["paymentPolicy"] = "payment-plan-spellshield-tax-exhaust-as-cost";
        }
        if (P4ActivatedAbilityCatalog.TryGetByAbilityId(requirement.AbilityId, out var resourceAbility)
            && resourceAbility.IsResourceSkill && resourceAbility.ReactionSpeed)
        {
            view["resourceSkill"] = true;
            view["reactionSpeed"] = true;
            view["generatedMana"] = CoreRuleEngine.ImmediateResourceMana(resourceAbility,
                state.CardObjects.GetValueOrDefault(requirement.SourceObjectId));
            view["generatedPower"] = resourceAbility.GeneratedPower;
            view["generatedPowerByTrait"] = P4ActivatedAbilityCatalog.GeneratedPowerByTraitForAbility(resourceAbility);
            view["resourceLifecycle"] = "rune-pool";
            view["reactionPolicy"] = "resolves-immediately-without-passing-action-rights";
            view["usesSourceAsDestroyCost"] = P4ActivatedAbilityCatalog.IsGoldTokenResourceAbility(requirement.AbilityId);
            view["bonusMana"] = requirement.BonusMana;
        }

        if (string.Equals(requirement.AbilityId, P4ActivatedAbilityCatalog.MalzaharResourceAbilityId, StringComparison.Ordinal))
        {
            view["resourceSkill"] = true;
            view["paymentOnly"] = false;
            view["generatedPower"] = P4ActivatedAbilityCatalog.MalzaharResourceGeneratedPower;
            view["usesTargetAsCost"] = true;

            view["timingPolicy"] = "open-main-and-spell-duel-focus-representative";
            view["reactionPolicy"] = "resolves-immediately-without-stack-item";
            view["resourceLifecycle"] = "rune-pool";
            view["allowedPaymentKinds"] = new[] { PaymentCostRules.RuneCostPaymentKind };
        }













        if (string.Equals(requirement.AbilityId, P4ActivatedAbilityCatalog.RenataGlascDrawAbilityId, StringComparison.Ordinal))
        {
            view["requiresBattlefieldSource"] = true;
            view["drawCount"] = 1;
            view["powerSpendSelection"] = PlayPowerSpendSelectionRules.Metadata;
            view["timingPolicy"] = "open-main-representative";
            view["stackPolicy"] = "ordinary-stack-item-before-draw";
            view["paymentPolicy"] = "payment-plan-typed-blue";
        }

        if (string.Equals(requirement.AbilityId, P4ActivatedAbilityCatalog.RenataGlascScoreAbilityId, StringComparison.Ordinal))
        {
            view["requiresBattlefieldSource"] = true;
            view["scoreAmount"] = 1;
            view["powerSpendSelection"] = PlayPowerSpendSelectionRules.Metadata;
            view["timingPolicy"] = "open-main-representative";
            view["stackPolicy"] = "ordinary-stack-item-before-score";
            view["paymentPolicy"] = "payment-plan-typed-blue-exhaust-as-cost";
        }

        if (string.Equals(requirement.AbilityId, P4ActivatedAbilityCatalog.AzirSwiftSwapAbilityId, StringComparison.Ordinal))
        {
            view["swift"] = true;
            view["oncePerTurn"] = true;
            view["targetScope"] = "controlled-face-up-unit";
            view["swapPolicy"] = "two-moves-using-original-precise-locations";
            view["timingPolicy"] = "neutral-open-or-any-turn-duel-focus";
            view["stackPolicy"] = "ordinary-stack-item-before-swap";
            view["paymentPolicy"] = "payment-plan-typed-green";
            view["armamentReattachPolicy"] = P4ActivatedAbilityCatalog.AzirArmamentReattachPolicy;
            view["armamentReattachChoicePrefix"] = P4ActivatedAbilityCatalog.AzirArmamentReattachOptionalCostPrefix;
            view["armamentReattachChoicesByTargetObjectId"] =
                requirement.AzirArmamentReattachChoicesByTargetObjectId
                ?? new Dictionary<string, IReadOnlyList<ActionPromptChoiceDto>>(StringComparer.Ordinal);
            view["targetChoicesByFirstTarget"] = view["armamentReattachChoicesByTargetObjectId"];
            view["additionalTargetLabel"] = "确认武装目标";
            view["armamentDecisionTiming"] = "during-resolution-after-movements";
        }

        if (string.Equals(requirement.AbilityId, P4ActivatedAbilityCatalog.GatekeeperMaduliMoveAbilityId, StringComparison.Ordinal))
        {
            view["targetScope"] = "enemy-controlled-battlefield";
            view["movePolicy"] = "move-source-to-target-battlefield";
            view["timingPolicy"] = "open-main-representative";
            view["stackPolicy"] = "ordinary-stack-item-before-move";
            view["paymentPolicy"] = "payment-plan-typed-purple";
            view["staticCannotBecomeActivePolicy"] = "implemented";
        }

        if (string.Equals(requirement.AbilityId, P4ActivatedAbilityCatalog.EzrealBlueSwiftMoveAbilityId, StringComparison.Ordinal))
        {
            view["swift"] = true;
            view["targetScope"] = "self";
            view["destinationZone"] = MoveUnitBaseZone;
            view["movePolicy"] = "move-source-to-controller-base";
            view["timingPolicy"] = "swift";
            view["swiftTimingPolicy"] = "open-main-or-spell-duel-focus";
            view["stackPolicy"] = "ordinary-stack-item-before-move-to-base";
            view["paymentPolicy"] = "payment-plan-typed-blue";
            view["combatDamageStaticPolicy"] = "cannot-deal-combat-damage";
            view["attackDefenseDamageTriggerPolicy"] = "confirm-local-target-then-current-source-might";
        }

        if (string.Equals(requirement.AbilityId, P4ActivatedAbilityCatalog.CrimsonRoseReadyAbilityId, StringComparison.Ordinal))
        {
            view["requiresBaseEquipmentSource"] = true;
            view["readyTargetCount"] = 1;
            view["appliesSpellshieldTargetTax"] = true;
            view["timingPolicy"] = "open-main-representative";
            view["stackPolicy"] = "ordinary-stack-item-before-ready";
            view["paymentPolicy"] = "payment-plan-experience-and-spellshield-tax";
        }

        if (string.Equals(requirement.AbilityId, P4ActivatedAbilityCatalog.FluftPoroWarhawkAbilityId, StringComparison.Ordinal))
        {
            view["requiresBattlefieldSource"] = true;
            view["tokenCardNo"] = P4ActivatedAbilityCatalog.WarhawkTokenCardNo;
            view["tokenCount"] = P4ActivatedAbilityCatalog.FluftPoroWarhawkTokenCount;
            if (P6TokenFactoryCatalog.TryGetByCardNo(P4ActivatedAbilityCatalog.WarhawkTokenCardNo, out var tokenDefinition))
            {
                view["tokenName"] = tokenDefinition.TokenFamilyName;
                view["tokenPower"] = tokenDefinition.DefaultPower;
                view["tokenTags"] = tokenDefinition.Tags.ToArray();
            }

            view["timingPolicy"] = "open-main-representative";
            view["stackPolicy"] = "ordinary-stack-item-before-token-create";
            view["paymentPolicy"] = "payment-plan-zero-cost-exhaust-as-cost";
        }

        if (string.Equals(requirement.AbilityId, P4ActivatedAbilityCatalog.ShadowStunAbilityId, StringComparison.Ordinal))
        {
            view["requiresBattlefieldSource"] = true;
            view["swift"] = true;
            view["appliesSpellshieldTargetTax"] = true;
            view["targetScope"] = "enemy-attacking-unit-at-this-battlefield";
            view["statusEffectId"] = "STUNNED";
            view["timingPolicy"] = "swift-open-focus-before-combat-assignment";
            view["stackPolicy"] = "ordinary-stack-item-before-stun";
            view["paymentPolicy"] = "payment-plan-mana-generic-power-spellshield-tax-exhaust-as-cost";
        }

        var typedTotal = requirement.AvailablePowerByTrait.Values.Sum(v => (long)v);
        var actualPower = new RunePool(0, checked((int)(requirement.AvailablePower - typedTotal)), requirement.AvailablePowerByTrait);
        return WithPowerCapacity(view, new RunePaymentReachability(actualPower, CandidatePowerByTrait(requirement.PaymentResourcePowerByChoice)));
    }

    private static IReadOnlyDictionary<string, object?> PlayCardSourceRequirement(
        MatchState state,
        string playerId,
        string sourceObjectId,
        CardBehaviorDefinition behavior)
    {
        var targetCountConditionApplies = PromptTargetCountConditionApplies(state, playerId, behavior, sourceObjectId);
        var minTargetCount = PromptMinTargetCount(state, playerId, behavior, targetCountConditionApplies);
        var maxTargetCount = PromptMaxTargetCount(state, playerId, behavior, targetCountConditionApplies, sourceObjectId);
        var targetScope = PromptTargetScopeForBehavior(behavior);
        var targets = PlayCardTargets(state, playerId, behavior, sourceObjectId);
        var targetChoices = targets.Choices;
        var legalSelections = targets.Selections;
        var limits = DistributionTargetLimits(state, playerId, behavior, targetChoices);
        if (limits is not null) maxTargetCount = limits.Values.DefaultIfEmpty().Max();
        var targetChoicesByIndex = Enumerable.Range(0, maxTargetCount)
            .ToDictionary(
                targetIndex => targetIndex.ToString(System.Globalization.CultureInfo.InvariantCulture),
                targetIndex => (object?)targetChoices[targetIndex],
                StringComparer.Ordinal);
        var movementTargetObjectIds = behavior.MovesTargetsToChosenLocation
            ? targetChoices
                .Where((choices, targetIndex) => CoreRuleEngine.IsChosenMovementTargetIndex(behavior, targetIndex))
                .SelectMany(choices => choices)
                .Select(choice => choice.Id)
                .Where(state.CardObjects.ContainsKey)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(objectId => objectId, StringComparer.Ordinal)
                .ToArray()
            : [];
        IReadOnlyDictionary<string, IReadOnlyList<ActionPromptChoiceDto>>? destinationChoicesByTargetObjectId =
            behavior.MovesTargetsToChosenLocation
                ? movementTargetObjectIds.ToDictionary(
                    objectId => objectId,
                    objectId => CoreRuleEngine.ChosenMovementDestinationsForTarget(state, playerId, behavior, objectId),
                    StringComparer.Ordinal)
                : behavior.TargetsShareBattlefield || behavior.TargetsShareLocation
                    ? PromptSharedBattlefieldChoices(state, targetChoices.SelectMany(choices => choices), behavior.TargetsShareLocation)
                    : null;
        var runePool = state.RunePools.TryGetValue(playerId, out var currentPool)
            ? currentPool
            : RunePool.Empty;
        var powerPurpose = CoreRuleEngine.PowerPurposeForPlay(behavior);
        var sourceBalances = PaymentCostRules.AvailablePowerSources(runePool, powerPurpose);
        var showPowerSources = runePool.UnitOrEquipmentPlayOnlyPower > 0 || sourceBalances.Count > 1;
        runePool = PaymentCostRules.PowerPoolForPurpose(runePool, powerPurpose);
        var maximumCost = MaximumPlayCost(state, playerId, behavior, sourceObjectId, targets);
        var paymentResourceChoices = PlayCardPaymentResourceChoicesForBehavior(state, playerId, behavior, sourceObjectId, maximumCost);
        var paymentResourcePowerByTrait = PlayCardPaymentResourcePowerByTrait(state, paymentResourceChoices);
        var paymentResourcePowerByChoice = PlayCardPaymentResourcePowerByChoice(state, playerId, paymentResourceChoices);
        var availablePowerByTrait = PlayCardAvailablePowerByTrait(
            runePool,
            new Dictionary<string, int>(StringComparer.Ordinal));
        var availablePowerByTraitWithPaymentResources = PlayCardAvailablePowerByTrait(
            runePool,
            paymentResourcePowerByTrait);
        var destinationChoices = PlayCardDestinationChoicesForBehavior(state, playerId, behavior, sourceObjectId);
        if (behavior.CommandedMovement is { } commanded)
            destinationChoicesByTargetObjectId = targetChoices[commanded.FirstTargetIndex].ToDictionary(choice => choice.Id,
                choice => CoreRuleEngine.CommandedMovementDestinations(state, playerId, commanded, choice.Id), StringComparer.Ordinal);
        if (behavior.MovesFriendlyEquipmentToChosenBattlefield && destinationChoices is not null)
        {
            // The second target is also the declared destination.
            destinationChoicesByTargetObjectId = targetChoices[1].ToDictionary(choice => choice.Id,
                choice => (IReadOnlyList<ActionPromptChoiceDto>)destinationChoices
                    .Where(destination => destination.Id == "BATTLEFIELD:" + choice.Id).ToArray(),
                StringComparer.Ordinal);
        }
        var hasOptionalUnitPayment = CoreRuleEngine.HasOptionalUnitPaymentSelection(behavior);
        // Locations with the same local discount use the same price.
        var destinationsByReduction = destinationChoices is { Count: > 1 }
            && CoreRuleEngine.CanReceiveBattlefieldFirstPermanentManaReduction(state, playerId, behavior)
            ? destinationChoices.GroupBy(choice => CoreRuleEngine.BattlefieldFirstPermanentManaReduction(state, playerId, behavior, choice.Id)).ToArray()
            : [];
        (CoreRuleEngine.PlayManaCost Mana, CoreRuleEngine.OptionalSacrificePlayCost? Sacrifice) price;
        Dictionary<string, int>? manaCostByDestination = null;
        if (destinationsByReduction.Length > 1)
        {
            // Apply the same power constraints even if some locations cost more mana than is available.
            var prices = destinationsByReduction.Select(group => (Choices: group, Price: PriceAt(group.First().Id, checkMana: false))).ToArray();
            price = prices.MinBy(entry => entry.Price.Mana.Total).Price;
            if (prices.Any(entry => entry.Price.Mana.Total != price.Mana.Total))
                manaCostByDestination = prices.SelectMany(entry => entry.Choices.Select(choice => (choice.Id, entry.Price.Mana.Total)))
                    .ToDictionary(entry => entry.Id, entry => entry.Total, StringComparer.Ordinal);
        }
        else
            price = PriceAt(destinationChoices?.FirstOrDefault()?.Id ?? "BASE");

        (CoreRuleEngine.PlayManaCost Mana, CoreRuleEngine.OptionalSacrificePlayCost? Sacrifice) PriceAt(string destination, bool checkMana = true)
        {
            var sacrifice = hasOptionalUnitPayment
                ? AffordableOptionalSacrificePlayCosts(state, playerId, behavior, sourceObjectId, destination: destination, checkMana: checkMana)
                    .OrderBy(cost => cost.Mana.Total).ThenBy(cost => cost.GenericPower + cost.TypedPower.Values.Sum()).FirstOrDefault()
                : null;
            return (sacrifice?.Mana ?? CoreRuleEngine.MinimumPlayManaCost(state, playerId, behavior, sourceObjectId, destination: destination), sacrifice);
        }

        var (manaCost, sacrifice) = price;
        var minimumManaCost = manaCost.Total;
        var luxSpellOnlyGeneratedMana = PromptLuxSpellOnlyGeneratedMana(
            state,
            playerId,
            behavior,
            sourceObjectId,
            minimumManaCost);

        var flexible = CoreRuleEngine.AvailableTargetedSpellReduction(state, playerId, behavior);
        var reserved = flexible == 0 ? 0 : ReservedTargetReduction(state, playerId, behavior, sourceObjectId, manaCost);
        CoreRuleEngine.TrySelectPlayPowerCost(state, playerId, behavior, null, runePool, CoreRuleEngine.SourceReplayPowerCost(state, playerId), new Dictionary<string, int>(),
            out var printedGenericCost, out var printedTypedCost,
            optionalPlayReduction: CoreRuleEngine.AvailableOptionalPlayPowerReduction(state, playerId, behavior)
                + Math.Max(0, flexible - reserved));
        if (sacrifice is not null)
        {
            printedGenericCost = sacrifice.GenericPower;
            printedTypedCost = sacrifice.TypedPower;
        }
        var printedPowerShortfall = PaymentCostRules.PowerDeficit(runePool, printedGenericCost, printedTypedCost);
        var reductionGroups = new List<CoreRuleEngine.OptionalCostReductionGroup>();
        var optionalCostChoices = PlayCardOptionalCostChoicesForBehavior(
            state, playerId, behavior, sourceObjectId, reductionGroups, paymentResourceChoices);

        // A base-power waiver removes both the amount shown to the client and its traits.
        var printedPower = PrintedPowerCostRules.ForCard(behavior.IgnorePrintedPowerCost ? "" : behavior.CardNo);
        var availableManaWithResources = PromptAvailableManaWithLuxSpellOnlyResource(state, playerId, behavior, sourceObjectId,
            requiredMana: maximumCost.Mana);
        // A timed permission offers a normal play directly from banishment without a pending effect.
        var sourceZone = state.PendingEffectPlay?.SourceZone ?? (state.ObjectLocations.GetValueOrDefault(sourceObjectId)?.Zone == "BANISHED"
            ? "BANISHED"
            : state.PlayerZones[playerId].Graveyard.Contains(sourceObjectId) ? "GRAVEYARD"
            : behavior.StandbyPlayFrom is not null ? "STANDBY"
            : state.PlayerZones[playerId].ChampionZone.Contains(sourceObjectId, StringComparer.Ordinal) ? "CHAMPION" : "HAND");
        var requirement = new Dictionary<string, object?>
        {
            ["sourceObjectId"] = sourceObjectId,
            ["cardNo"] = behavior.CardNo,
            ["displayName"] = behavior.DisplayName,
            ["normalGraveyardPlayChoiceId"] = behavior.AppliedFlowCost is null && behavior.AppliedSelfGraveyardPlay is null
                && CoreRuleEngine.NormalGraveyardPlaySources(state, playerId).Contains(sourceObjectId) ? CoreRuleEngine.NormalGraveyardPlayChoice : null,
            ["flowCostChoiceId"] = behavior.AppliedFlowCost is { } flowCost ? CoreRuleEngine.FlowCostChoiceId(flowCost) : null,
            ["spellManaAlternativeCostChoiceId"] = behavior.AppliedSpellManaAlternativeCost is { } alternativeCost
                ? CoreRuleEngine.SpellManaAlternativeCostChoiceId(alternativeCost) : null,
            ["spellManaAlternativeCostChoices"] = CoreRuleEngine.SpellManaAlternativePlayBehaviors(state, playerId, behavior)
                .Select(b => b.AppliedSpellManaAlternativeCost).OfType<SpellManaAlternativeCostSpec>()
                .Select(c => new { id = CoreRuleEngine.SpellManaAlternativeCostChoiceId(c), mana = 0, power = c.Power, traits = c.Traits }).ToArray(),
            ["flowCostChoices"] = CoreRuleEngine.FlowPlayBehaviors(state, playerId, sourceObjectId, behavior)
                .Where(b => b.AppliedFlowCost is not null).Select(b => new {
                    id = CoreRuleEngine.FlowCostChoiceId(b.AppliedFlowCost!), mana = b.AppliedFlowCost!.Mana,
                    power = b.AppliedFlowCost.Power, traits = b.AppliedFlowCost.Traits }).ToArray(),
            ["graveyardPlayCost"] = behavior.AppliedSelfGraveyardPlay is { } graveyard ? new {
                mana = graveyard.Mana, power = graveyard.Power, traits = graveyard.Traits } : null,
            ["sourceZone"] = sourceZone,
            ["mode"] = string.IsNullOrWhiteSpace(behavior.Mode) ? null : behavior.Mode,
            ["modeLabel"] = PlayCardModeLabel(behavior.Mode),
            ["manaCost"] = behavior.ManaCost,
            ["minimumManaCost"] = minimumManaCost,
            ["minimumPowerCost"] = printedGenericCost + printedTypedCost.Values.Sum(),
            ["minimumPowerCostByTrait"] = printedTypedCost,
            ["minimumPrintedPowerShortfall"] = printedPowerShortfall,
            ["printedPowerCost"] = printedPower.Amount,
            ["effectPlayReason"] = behavior.AppliedSelfGraveyardPlay is not null ? "从废牌堆支付卡牌指定的替代费用打出" : behavior.AppliedFlowCost is not null ? "流转：从废牌堆支付替代基础费用打出；离开结算链时改为放逐" : behavior.StandbyPlayFrom is not null ? "从待命打出：免基础费用，额外费用另计；遵守原战场限制" : state.PendingEffectPlay is { } effectPlay ? CoreRuleEngine.EffectPlayReason(effectPlay) : null,
            ["printedPowerTraits"] = printedPower.Traits,
            ["printedPowerChoices"] = PrintedPowerChoices(behavior),
            ["powerSpendSelection"] = PlayPowerSpendSelectionRules.Metadata,
            ["manaSpendSelection"] = ManaSpendSelectionRules.Metadata,
            ["availableRainbowPower"] = runePool.Power,
            ["battlefieldEquipmentCostReductionMana"] = manaCost.EquipmentReduction,
            ["dragonUnitCostReductionMana"] = manaCost.UnitReduction,
            ["nextSpellCostReductionMana"] = manaCost.NextSpellReduction,
            ["battlefieldSpellCostReductionMana"] = manaCost.BattlefieldSpellReduction,
            ["battlefieldHeldUnitCostIncreaseMana"] = manaCost.Increase,
            ["minTargetCount"] = minTargetCount,
            ["maxTargetCount"] = maxTargetCount,
            ["targetCountLabel"] = minTargetCount == maxTargetCount
                ? maxTargetCount.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : $"{minTargetCount}-{maxTargetCount}",
            ["targetScope"] = targetScope,
            ["targetScopeLabel"] = PromptTargetScopeLabel(targetScope, behavior),
            ["allowsRepeatedTargets"] = behavior.AllowsRepeatedTargets,
            ["supportsSeparateExecutions"] = CoreRuleEngine.SupportsSeparateExecution(behavior),
            ["requiredModeCount"] = behavior.SpellModes?.RequiredModes,
            ["modeChoices"] = behavior.SpellModes?.Modes.Select(mode =>
            {
                // These are the choices needed if the player includes this mode.
                var conditionApplies = PromptTargetCountConditionApplies(state, playerId, mode, sourceObjectId);
                var maximum = PromptMaxTargetCount(state, playerId, mode, conditionApplies, sourceObjectId);
                var deferred = CoreRuleEngine.IsDeferredDeckChoice(mode);
                return new Dictionary<string, object?>
                {
                    ["mode"] = mode.Mode,
                    ["effectKind"] = mode.EffectKind,
                    ["minTargetCount"] = PromptMinTargetCount(state, playerId, mode, conditionApplies),
                    ["maxTargetCount"] = maximum,
                    ["deferredDeckChoice"] = deferred,
                    ["targetChoicesByIndex"] = deferred ? null : Enumerable.Range(0, maximum)
                        .ToDictionary(i => i.ToString(CultureInfo.InvariantCulture),
                            i => (object?)PromptTargetChoicesForIndex(state, playerId, mode, i, sourceObjectId))
                };
            }).ToArray(),
            ["targetChoicesByIndex"] = targetChoicesByIndex,
            ["legalTargetSelections"] = legalSelections,
            ["destinationChoices"] = destinationChoices,
            ["destinationChoicesByTargetObjectId"] = destinationChoicesByTargetObjectId,
            ["movementDestinationChoicesByIndex"] = null,
            ["destinationLabel"] = behavior.MovesTargetsToChosenLocation || behavior.CommandedMovement is not null ? "移动目的地" : "入场位置",
            ["optionalCostChoices"] = optionalCostChoices,
            ["optionalPlayCostReductionGroups"] = CoreRuleEngine.OptionalPlayCostReductionGroups(state, playerId, behavior),
            ["boonAdditionalCostGroups"] = CoreRuleEngine.BoonPlayCostGroups(state, playerId, behavior),
            ["paymentResourceChoices"] = paymentResourceChoices,
            ["paymentResourcePowerByChoice"] = paymentResourcePowerByChoice,
            ["availableMana"] = AvailablePlayMana(state, runePool, behavior),
            ["availableSpellOnlyMana"] = IsPromptSpellPlayBehavior(behavior) ? runePool.SpellOnlyMana : 0,
            ["availableManaWithPaymentResources"] = availableManaWithResources,
            ["paymentResourceMana"] = availableManaWithResources - AvailablePlayMana(state, runePool, behavior),
            ["availablePower"] = runePool.TotalPower,
            ["availablePowerByTrait"] = availablePowerByTrait,
            ["availablePowerWithPaymentResources"] = new RunePaymentReachability(runePool, paymentResourcePowerByTrait).MaximumTotal,
            ["availablePowerByTraitWithPaymentResources"] = availablePowerByTraitWithPaymentResources,
            ["hasteReadyPowerCost"] = behavior.HasteReadyPowerCost,
            ["hasteReadyPowerTrait"] = HasteReadyPowerTrait(behavior),
            ["composable"] = true,
            ["unsupportedReason"] = string.Empty
        };
        // 同一单位可能出现在多个目标位，只有每次执行中指定的那一位限制移动去处。
        if (behavior.ChosenMovementTargetIndex is { } movementTargetIndex)
            requirement["movementTargetIndex"] = movementTargetIndex;
        if (targets.TargetPayment is not null) requirement["targetPayment"] = targets.TargetPayment;
        if (manaCostByDestination is not null)
            requirement["manaCostByDestination"] = manaCostByDestination;
        // 820.2.a：额外执行的那次可以另选，网页按选中的费用逐次再问。
        var repeatCosts = CoreRuleEngine.SeparateRepeatCosts(behavior, optionalCostChoices.Select(choice => choice.Id));
        if (repeatCosts.Count > 0) requirement["repeatCostChoiceIds"] = repeatCosts;
        if (behavior.RequiresDistinctRepeatModes) requirement["requiresDistinctRepeatModes"] = true;
        if (limits is not null) requirement["maxTargetCountByFirstTargetObjectId"] = limits;
        if (behavior.AnyNumberOfTargets && CoreRuleEngine.HasTargetGroupConstraint(behavior))
        {
            // The client can filter a prefix without enumerating all valid target sets.
            requirement["targetGroupConstraint"] = new
            {
                shareBattlefield = behavior.TargetsShareBattlefield,
                shareLocation = behavior.TargetsShareLocation,
                shareController = behavior.TargetsShareController,
                maxTotalPower = behavior.MaxTotalTargetPower
            };
        }
        if (behavior.MovesTargetsSequentially)
        {
            // Each unit moves independently. The ordinary destination map
            // instead requires every chosen unit to share one destination.
            var byTarget = new Dictionary<string, IReadOnlyList<ActionPromptChoiceDto>>(StringComparer.Ordinal);
            var byIndex = new Dictionary<string, ActionPromptChoiceDto[]>(StringComparer.Ordinal);
            for (var i = 0; i < targetChoices.Length; i++)
            {
                var destinations = CoreRuleEngine.SequentialMovementDestinations(state, playerId, i);
                foreach (var target in targetChoices[i])
                    byTarget[target.Id] = destinations.Where(choice =>
                        CoreRuleEngine.IsUnitMovementDestination(state, target.Id, choice.Id)).ToArray();
                byIndex[i.ToString(CultureInfo.InvariantCulture)] = targetChoices[i]
                    .SelectMany(target => byTarget[target.Id]).DistinctBy(choice => choice.Id).ToArray();
            }
            requirement["movementDestinationChoicesByIndex"] = byIndex;
            requirement["movementDestinationChoicesByTargetObjectId"] = byTarget;
        }
        if (behavior.MayPayAnyAdditionalPower && !CoreRuleEngine.EffectPlayIgnoresAllCosts(state, playerId))
            requirement["variableAdditionalPowerCost"] = VariableAdditionalPowerCostRules.Metadata;
        var requiredAdditionalCosts = CoreRuleEngine.MandatoryPlayAdditionalCostCount(behavior);
        if (!CoreRuleEngine.EffectPlayIgnoresAllCosts(state, playerId) && requiredAdditionalCosts > 0)
        {
            var mandatoryIds = CoreRuleEngine.MandatoryPlayAdditionalCostCandidates(state, playerId, behavior).ToHashSet(StringComparer.Ordinal);
            requirement["additionalCostChoices"] = optionalCostChoices.Where(choice => mandatoryIds.Contains(choice.Id)).ToArray();
            requirement["requiredAdditionalCostChoiceCount"] = requiredAdditionalCosts;
            if (targets.TargetObjectIdsByAdditionalCost is { } byCost)
                requirement["targetObjectIdsByAdditionalCost"] = byCost;
            // 357.3、820.2：先选完各次执行的目标，才能知道是否还有目标以外的友军可付。
            if (behavior.RequiresReturnFriendlyUnitAdditionalCost && maxTargetCount > 0)
                requirement["returnCostExcludesTargets"] = true;
        }
        var spellPowerReductionChoices = CoreRuleEngine.SpellPowerReductionChoices(state, playerId, behavior);
        if (spellPowerReductionChoices.Count > 0) requirement["spellPowerReductionChoices"] = spellPowerReductionChoices;
        var targetedReductions = CoreRuleEngine.TargetedSpellReductionChoices(state, playerId, behavior);
        if (targetedReductions.Count > 0)
        {
            requirement["targetedSpellReductionChoices"] = targetedReductions;
            requirement["targetDependentCosts"] = true;
        }
        if (paymentResourceChoices.Any(choice => choice.Id.StartsWith("LEGEND_RESOURCE:", StringComparison.Ordinal)))
        {
            requirement["paymentResourceOrderMatters"] = true;
            if (AvailablePlayMana(state, runePool, behavior) + (long)CoreRuleEngine.TapRunePaymentResourceActionIds(state, playerId).Count < minimumManaCost)
            {
                var balances = PlayLegendPayments(state, playerId, behavior, sourceObjectId)
                    .Select(choice => RemainingPower(choice, powerPurpose)).ToArray();
                requirement["availablePowerWithPaymentResources"] = balances.Max(wallet => wallet.MaximumTotal);
                requirement["availablePowerByTraitWithPaymentResources"] = MaximumPowerByTrait(balances);
                requirement["requiredOptionalCosts"] = RequiredLegendCosts(state, playerId, paymentResourceChoices);
            }
        }
        if (manaCost.EmpoweredSpellReduction > 0) requirement["empoweredSpellCostReductionMana"] = manaCost.EmpoweredSpellReduction;
        if (manaCost.CombatSpellReduction > 0) requirement["combatSpellCostReductionMana"] = manaCost.CombatSpellReduction;
        if (showPowerSources) requirement["availableWildcardSources"] = sourceBalances;
        if (reductionGroups.Count > 0)
            requirement["optionalCostReductionGroups"] = reductionGroups
                .GroupBy(group => (group.SourceObjectId, group.SourceGeneration, group.SourceInstanceId, group.ComponentId))
                .Select(group => new Dictionary<string, object?> {
                    ["sourceObjectId"] = group.Key.SourceObjectId, ["sourceGeneration"] = group.Key.SourceGeneration,
                    ["sourceInstanceId"] = group.Key.SourceInstanceId, ["ruleTextOrigin"] = group.First().RuleTextOrigin,
                    ["componentId"] = group.Key.ComponentId, ["minSelections"] = 1, ["maxSelections"] = 1,
                    ["choiceIds"] = group.SelectMany(item => item.ChoiceIds).Distinct(StringComparer.Ordinal).ToArray(),
                    ["requiresOneOfOptionalCostSelections"] = group.Select(item => item.RequiredOptionalCosts)
                        .DistinctBy(costs => JsonSerializer.Serialize(costs)).ToArray() }).ToArray();
        return WithPowerCapacity(requirement, new RunePaymentReachability(runePool, paymentResourcePowerByTrait));
    }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> PlayCardPaymentResourcePowerByChoice(
        MatchState state,
        string playerId,
        IReadOnlyList<ActionPromptChoiceDto> paymentResourceChoices)
    {
        if (paymentResourceChoices.Count == 0)
        {
            return new Dictionary<string, IReadOnlyDictionary<string, object?>>(StringComparer.Ordinal);
        }

        var metadata = paymentResourceChoices
            .Select(choice => choice.Id)
            .Where(choiceId => TryParseRecycleRunePaymentActionId(choiceId, out _))
            .Select(choiceId =>
            {
                TryParseRecycleRunePaymentActionId(choiceId, out var objectId);
                return objectId;
            })
            .OrderBy(objectId => objectId, StringComparer.Ordinal)
            .Select(objectId => state.CardObjects[objectId])
            .Where(runeState => TryGetRuneTrait(runeState, out _))
            .ToDictionary(
                runeState => $"{RecycleRunePaymentOptionalCostPrefix}{runeState.ObjectId}",
                runeState =>
                {
                    TryGetRuneTrait(runeState, out var runeTrait);
                    return (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["trait"] = runeTrait,
                        ["power"] = BasicRuneRecyclePowerGain
                    };
                },
                StringComparer.Ordinal);

        foreach (var choice in paymentResourceChoices.Where(choice => choice.Id.StartsWith("TAP_RUNE:", StringComparison.Ordinal)))
        {
            var objectId = choice.Id["TAP_RUNE:".Length..];
            if (!string.IsNullOrWhiteSpace(objectId) && state.CardObjects.ContainsKey(objectId))
            {
                metadata[choice.Id] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["mana"] = 1,
                    ["paymentOnly"] = false,
                    ["sourceObjectId"] = objectId,
                    ["cardNo"] = state.CardObjects[objectId].CardNo,
                    ["abilityId"] = "BASIC_RUNE_EXHAUST_GAIN_1_MANA",
                    ["resourceLifecycle"] = "rune-pool"
                };
            }
        }

        foreach (var choice in paymentResourceChoices)
        {
            if (choice.Id.StartsWith("LEGEND_RESOURCE:", StringComparison.Ordinal))
            {
                metadata[choice.Id] = LegendPaymentMetadata(PromptRenektonPaymentChoices(state, playerId), choice.Id);
                continue;
            }
            if (!TryParseLuxSpellOnlyResourceActionId(choice.Id, out var luxSourceObjectId))
            {
                continue;
            }

            metadata[choice.Id] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["mana"] = P4ActivatedAbilityCatalog.LuxGeneratedMana,
                ["paymentOnly"] = false,
                ["spellOnly"] = true,
                ["sourceObjectId"] = luxSourceObjectId,
                ["cardNo"] = state.CardObjects[luxSourceObjectId].CardNo,
                ["abilityId"] = P4ActivatedAbilityCatalog.LuxResourceAbilityId,
                ["resourceRestriction"] = P4ActivatedAbilityCatalog.LuxSpellOnlyResourceRestriction,
                ["resourceLifecycle"] = "rune-pool",
                ["generatedResourceCannotBeTargetedAsResponse"] = true
            };
        }

        return metadata;
    }

    private static IReadOnlyList<ActionPromptChoiceDto>? PlayCardDestinationChoicesForBehavior(
        MatchState state,
        string playerId,
        CardBehaviorDefinition behavior, string? sourceObjectId = null)
    {
        if (behavior.StandbyPlayFrom is { } shadow && (behavior.PlaysSourceToBaseAsUnit || behavior.PlaysSourceToBaseAsEquipment))
            return state.CardObjects.Values.Where(field => field.ObjectId == shadow.Battlefield.ObjectId
                    || CoreRuleEngine.GrantedUnitPlayBattlefieldAllowed(state, playerId, behavior, "BATTLEFIELD:" + field.ObjectId))
                // 811.1.d.1.a 要求待命装备去原战场，禁止打出单位的效果不拦装备。
                .Where(field => !behavior.PlaysSourceToBaseAsUnit
                    || !BattlefieldLocalRules.PreventsUnitPlay(state, "BATTLEFIELD:" + field.ObjectId))
                .Select(field => new ActionPromptChoiceDto("BATTLEFIELD:" + field.ObjectId,
                    field.ObjectId == shadow.Battlefield.ObjectId ? "待命原战场" : BattlefieldLocationLabel(state, field.ObjectId))).ToArray();
        if (behavior.MovesTargetsSequentially) return [];
        if (behavior.CommandedMovement is { } commanded)
            return CoreRuleEngine.CommandedMovementDestinations(state, playerId, commanded);
        if (behavior.MovesTargetToOpenBattlefield)
            return CoreRuleEngine.OpenBattlefieldDestinations(state, playerId);
        if (behavior.MovesTargetsToChosenLocation)
            return CoreRuleEngine.ChosenMovementDestinations(state, playerId, behavior);
        if (behavior.MovesFriendlyEquipmentToChosenBattlefield)
        {
            var fields = PlayCardTargets(state, playerId, behavior, sourceObjectId).Choices[1];
            return CoreRuleEngine.ChosenMovementDestinations(state, playerId)
                .Where(choice => fields.Any(field => choice.Id == "BATTLEFIELD:" + field.Id)).ToArray();
        }
        if (state.PendingEffectPlay is not null && (behavior.PlaysSourceToBaseAsUnit || behavior.PlaysSourceToBaseAsEquipment))
            return CoreRuleEngine.EffectPlayDestinations(state, playerId, behavior)
                .Select(id => new ActionPromptChoiceDto(id, id == "BASE" ? "基地" : state.PendingEffectPlay.RevealedHand is not null ? "效果指定战场" : BattlefieldLocationLabel(state, id["BATTLEFIELD:".Length..]))).ToArray();

        if (!behavior.PlaysSourceToBaseAsUnit && !CoreRuleEngine.IsDeployedEquipment(behavior))
        {
            return null;
        }

        var choices = CoreRuleEngine.UnitPlayDestinationChoices(state, playerId, behavior, sourceObjectId)
            .Select(choice => choice.Id.StartsWith("BATTLEFIELD:", StringComparison.Ordinal)
                ? choice with { Label = BattlefieldLocationLabel(state, choice.Id["BATTLEFIELD:".Length..]) } : choice).ToArray();
        return choices.Length == 0 ? null : choices;
    }

    private static string PromptTargetScopeLabel(string targetScope, CardBehaviorDefinition behavior)
    {
        return targetScope switch
        {
            CardTargetScopes.BattlefieldUnit => "战场单位",
            CardTargetScopes.BattlefieldUnitThenAnyUnit => "战场单位，然后可选另一名单位",
            CardTargetScopes.BattlefieldUnitOrEquipment => "战场单位或装备",
            CardTargetScopes.BaseUnit => "基地单位",
            CardTargetScopes.AnyUnit => "任意单位",
            CardTargetScopes.AnyUnitOrEquipment => "单位或装备",
            CardTargetScopes.UnitEquipmentOrRune => "单位、装备或符文",
            CardTargetScopes.UnitThenRunes => "一名单位，然后符文（需要亮出）",
            CardTargetScopes.AnyEmpoweredUnit => "已强化单位",
            CardTargetScopes.FriendlyUnit => "友方单位",
            CardTargetScopes.FriendlyUnitThenBattlefield => "友方单位，然后战场",
            CardTargetScopes.FriendlyUnitThenEnemyBattlefield => "友方单位，然后敌方占领的战场",
            CardTargetScopes.FriendlyEquipmentThenBattlefield => "友方装备，然后战场",
            CardTargetScopes.EnemyBattlefield => "敌方占领的战场",
            CardTargetScopes.ControlledBattlefieldThenFriendlyUnit => "受你控制的战场，然后位于其他位置的友方单位",
            CardTargetScopes.FriendlyBaseUnitThenBattlefield => "友方基地单位，然后选择战场",
            CardTargetScopes.BattlefieldThenEnemyUnit => "战场，然后选择该处的敌方单位",
            // 月之降临 may move no unit; 奥义！影缚 has to move one.
            CardTargetScopes.FriendlyOccupiedBattlefieldThenEnemyUnit => behavior.MinTargetCount == 1
                ? "有己方单位的战场，然后可选位于其他位置的敌方单位" : "有己方单位的战场，然后位于其他位置的敌方单位",
            CardTargetScopes.FriendlyUnitThenFriendlyUnit => "友方单位，然后另一个友方单位",
            CardTargetScopes.FriendlyThenEnemyUnits => "友方单位，然后敌方单位",
            CardTargetScopes.EnemyThenFriendlyUnits => "敌方单位，然后友方单位",
            CardTargetScopes.UnitThenItsControllersWeapon => "单位，然后其控制者的武装",
            CardTargetScopes.FriendlyEquipment => "友方装备",
            CardTargetScopes.FriendlyEquipmentThenEnemyEquipment => "友方装备，然后敌方装备",
            CardTargetScopes.FriendlyEquipmentThenBattlefieldUnit => "友方装备，然后战场单位",
            CardTargetScopes.FriendlyThenEnemyBattlefieldUnits => "友方单位，然后敌方战场单位",
            CardTargetScopes.FriendlyBattlefieldThenEnemyBattlefieldUnits => "友方战场单位，然后敌方战场单位",
            CardTargetScopes.FriendlyBattlefieldUnitThenStackSpell => "友方战场单位，然后结算链法术",
            CardTargetScopes.FriendlyUnitThenStackSpell => "友方单位，然后结算链法术",
            CardTargetScopes.FriendlyBattlefieldUnit => "友方战场单位",
            CardTargetScopes.FriendlyMainDeckCard => "己方主牌堆牌",
            CardTargetScopes.FriendlyGraveyardCard => "己方废牌堆牌",
            CardTargetScopes.AnyGraveyardCard => "任意废牌堆牌",
            CardTargetScopes.AttackingUnit => "攻击中单位",
            CardTargetScopes.EnemyAttackingUnit => "敌方攻击中单位",
            CardTargetScopes.EnemyBattlefieldUnitThenFriendlyUnit => "敌方战场单位，然后可选友方单位",
            CardTargetScopes.FriendlyUnitThenFriendlyEquipment => "友方单位，然后可选同控制者武装",
            CardTargetScopes.EnemyBattlefieldUnit => "敌方战场单位",
            CardTargetScopes.EnemyUnit => "敌方单位",
            CardTargetScopes.EnemyUnitOrEquipment => "敌方单位或装备",
            CardTargetScopes.EnemyUnitThenEnemyUnit => "敌方单位，然后另一个敌方单位",
            CardTargetScopes.Battlefield => "战场",
            CardTargetScopes.OpponentHandCard => "对手手牌",
            CardTargetScopes.OpponentGraveyardCard => "对手废牌堆牌",
            CardTargetScopes.OpponentMainDeckTopCard => "对手主牌堆顶牌",
            CardTargetScopes.AnyMainDeckTopFiveCard => "主牌堆顶五张",
            CardTargetScopes.FriendlyBaseUnit => "友方基地单位",
            CardTargetScopes.Equipment => "装备",
            CardTargetScopes.Legend => "传奇",
            CardTargetScopes.FriendlyLegend => "友方传奇",
            CardTargetScopes.StackSpell => "结算链法术",
            CardTargetScopes.SacredJudgmentKeepCard => "审判日保留牌",
            _ => "战场单位"
        };
    }
}

public sealed partial class MatchSession : IMatchSession
{
    private const string ClientIntentConflictMessage = "该客户端行动编号已用于其他命令。";
    private const string BattlefieldLegendAttachArmamentSeedCardNo = "SFD·208/221";
    private const string BattlefieldWinningScoreSeedCardNo = "OGN·276/298";
    private const string BattlefieldHeldUnitCostIncreaseEffectPrefix = "BATTLEFIELD_HELD_NON_TOKEN_UNIT_COST_INCREASE:";
    private const string RagingDrakeNextSpellCostReductionEffectPrefix = "RAGING_DRAKE_NEXT_SPELL_COST_REDUCTION:";

    private static readonly SemaphoreSlim OfficialCatalogGate = new(1, 1);
    private static OfficialCardCatalog? officialCatalog;

    private readonly IRuleEngine ruleEngine;
    private readonly IMatchJournal journal;
    private readonly IMatchPlayerStore playerStore;
    private readonly MatchSessionOptions options;
    public string? MatchMode => options.Mode;
    private readonly bool allowFreshReconnectTokens;
    private readonly long openingSeed;
    private readonly object seatGate = new();
    private readonly SemaphoreSlim serialGate = new(1, 1);
    private readonly Dictionary<string, string> seats = new();
    private readonly Dictionary<string, string?> reconnectTokens = new();
    private readonly Dictionary<string, CachedResolution> intentCache = new();
    private (string Key, CachedResolution Retry)? previousStep;
    private MatchState state;
    private long lastEventSequence;
    private bool removed;
    private Func<string, CancellationToken, ValueTask<bool>>? pendingRemoval;

    private async ValueTask EnterSessionAsync(CancellationToken cancellationToken)
    {
        await LockAndResolveRemovalAsync(cancellationToken).ConfigureAwait(false);
        if (!removed) return;
        serialGate.Release();
        throw new MatchSessionException(ErrorCodes.MatchNotFound, "找不到房间。");
    }

    private async ValueTask LockAndResolveRemovalAsync(CancellationToken cancellationToken)
    {
        await serialGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (pendingRemoval is not null) await ResolveRemovalAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            serialGate.Release();
            throw;
        }
    }

    private async ValueTask ResolveRemovalAsync(CancellationToken cancellationToken)
    {
        // Clear only after a definitive read. If storage is still unavailable even a
        // writer holding an old session reference must retry the check before writing.
        removed = await pendingRemoval!(RoomId, cancellationToken).ConfigureAwait(false);
        pendingRemoval = null;
    }

    internal async ValueTask<bool> RemoveDevelopmentMatchAsync(Func<CancellationToken, ValueTask<bool>> delete,
        Func<string, CancellationToken, ValueTask<bool>> confirmRemoval, CancellationToken cancellationToken)
    {
        await LockAndResolveRemovalAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // The retry confirmed the previous close. Let its caller notify and unbind players.
            if (removed) return true;
            removed = await delete(cancellationToken).ConfigureAwait(false);
            return removed;
        }
        catch (Exception) when (state is { Status: MatchStatuses.Seating, Seats.Count: < 2 })
        {
            // A waiting room can be recreated by the next seat write. Keep the gate
            // through confirmation, independent of the closing caller's connection.
            pendingRemoval = confirmRemoval;
            await ResolveRemovalAsync(CancellationToken.None).ConfigureAwait(false);
            if (!removed) throw;
            return true;
        }
        finally { serialGate.Release(); }
    }

    internal async ValueTask<bool> EvictFinishedSessionAsync(Func<CancellationToken, ValueTask<bool>> evict,
        CancellationToken cancellationToken)
    {
        await serialGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (removed || state.Status != MatchStatuses.Finished) return false;
            removed = await evict(cancellationToken).ConfigureAwait(false);
            return removed;
        }
        finally { serialGate.Release(); }
    }

    public MatchSession(string roomId, IRuleEngine ruleEngine)
        : this(roomId, ruleEngine, NoopMatchJournal.Instance)
    {
    }

    public MatchSession(string roomId, IRuleEngine ruleEngine, IMatchJournal journal)
        : this(roomId, ruleEngine, journal, NoopMatchPlayerStore.Instance)
    {
    }

    public MatchSession(
        string roomId,
        IRuleEngine ruleEngine,
        IMatchJournal journal,
        IMatchPlayerStore playerStore)
        : this(roomId, ruleEngine, journal, playerStore, MatchSessionOptions.Default)
    {
    }

    public MatchSession(
        string roomId,
        IRuleEngine ruleEngine,
        IMatchJournal journal,
        IMatchPlayerStore playerStore,
        MatchSessionOptions options,
        TimeProvider? timeProvider = null)
        : this(roomId, ruleEngine, journal, playerStore, options, timeProvider, null)
    {
    }

    internal MatchSession(string roomId, IRuleEngine ruleEngine, IMatchJournal journal, IMatchPlayerStore playerStore,
        MatchSessionOptions options, TimeProvider? timeProvider, long? initialSeed)
    {
        this.timeProvider = timeProvider;
        RoomId = roomId;
        this.ruleEngine = ruleEngine;
        this.journal = journal;
        this.playerStore = playerStore;
        this.options = options ?? MatchSessionOptions.Default;
        if (!Enum.IsDefined(this.options.DeckFormat))
            throw new ArgumentOutOfRangeException(paramName: null, message: "房间的卡组格式无效。");
        SealedRoomPools.RequireOptions(this.options);
        CityOpeningRules.RequireOptions(this.options);
        ConstructedSeriesDecks.RequireOptions(this.options);
        state = MatchState.Create(roomId) with
        {
            Seed = initialSeed ?? CreatePrivateOpeningSeed(),
            SessionOptions = this.options == MatchSessionOptions.Default ? null : this.options
        };
        openingSeed = state.Seed;
        if (RewindAllowed) rewindFrame = RewindFrame.Start(state);
    }

    public MatchSession(MatchState initialState, IRuleEngine ruleEngine, IMatchJournal journal)
        : this(initialState, ruleEngine, journal, NoopMatchPlayerStore.Instance)
    {
    }

    public MatchSession(
        MatchState initialState,
        IRuleEngine ruleEngine,
        IMatchJournal journal,
        IMatchPlayerStore playerStore)
        : this(initialState, ruleEngine, journal, playerStore, MatchSessionOptions.Default)
    {
    }

    public MatchSession(
        MatchState initialState,
        IRuleEngine ruleEngine,
        IMatchJournal journal,
        IMatchPlayerStore playerStore,
        MatchSessionOptions options,
        TimeProvider? timeProvider = null)
        : this(
            initialState,
            0,
            initialState.Seats,
            [],
            initialState.Seed,
            ruleEngine,
            journal,
            playerStore,
            options,
            timeProvider: timeProvider)
    {
    }

    internal static MatchSession CreateDevelopmentResume(MatchState initialState, IRuleEngine ruleEngine,
        IMatchJournal journal, IMatchPlayerStore playerStore, TimeProvider? timeProvider = null, MatchClockDto? clock = null)
    {
        // Imported seats have no credentials from the source room. Issue fresh credentials
        // the first time each original participant joins the new room.
        return new MatchSession(initialState, 0, initialState.Seats, [], initialState.Seed,
            ruleEngine, journal, playerStore, initialState.SessionOptions ?? MatchSessionOptions.Default,
            allowFreshReconnectTokens: true, timeProvider: timeProvider, restoredClock: clock);
    }

    private MatchSession(
        MatchState restoredState,
        long restoredLastEventSequence,
        IReadOnlyDictionary<string, string> restoredSeats,
        IReadOnlyList<RecoveredCommand> restoredCommands,
        long openingSeed,
        IRuleEngine ruleEngine,
        IMatchJournal journal,
        IMatchPlayerStore playerStore,
        MatchSessionOptions options,
        bool allowFreshReconnectTokens = false,
        TimeProvider? timeProvider = null,
        MatchClockDto? restoredClock = null,
        IReadOnlyList<string>? enteredMatchmakingSeats = null,
        IReadOnlyDictionary<string, long>? restoredRankedPlayerElapsedTicks = null,
        MatchSession? replayed = null)
    {
        this.timeProvider = timeProvider ?? (restoredClock is null ? null : TimeProvider.System);
        RuleInputIdentity.RequireCurrentState(restoredState);
        if (!Enum.IsDefined(restoredState.RecycleShuffleVersion))
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, "match recovery main-deck recycle shuffle version is invalid");
        RoomId = restoredState.RoomId;
        this.ruleEngine = ruleEngine;
        this.journal = journal;
        this.playerStore = playerStore;
        this.allowFreshReconnectTokens = allowFreshReconnectTokens;
        this.options = restoredState.SessionOptions ?? options ?? MatchSessionOptions.Default;
        if (allowFreshReconnectTokens && restoredClock is null && timeProvider is not null
            && restoredState.Status == MatchStatuses.InProgress)
            restoredClock = EmptyClock(restoredState, timeProvider.GetUtcNow());
        RestoreClock(restoredClock, restoredRankedPlayerElapsedTicks);
        if (!Enum.IsDefined(this.options.DeckFormat))
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, "match recovery room deck format is invalid");
        if (SealedRoomPools.OptionError(this.options) is { } optionsError)
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, optionsError);
        if ((CityOpeningRules.OptionError(this.options) ?? ConstructedSeriesDecks.OptionError(this.options)) is { } openingError)
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, openingError);
        var recordedOptions = this.options == MatchSessionOptions.Default ? null : this.options;
        restoredState = restoredState.InCommandOrder();
        state = restoredState.SessionOptions == recordedOptions
            ? restoredState : restoredState with { SessionOptions = recordedOptions };
        if (SealedRoomPools.Validate(state) is { Count: > 0 } poolErrors)
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, string.Join("; ", poolErrors));
        if (RoomMatchSeries.Validate(state) is { Count: > 0 } seriesErrors)
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, string.Join("; ", seriesErrors));
        this.openingSeed = openingSeed;
        lastEventSequence = restoredLastEventSequence;
        if (RewindAllowed) rewindFrame = RewindFrame.Start(state);
        foreach (var (playerId, seat) in restoredSeats)
        {
            seats[playerId] = seat;
            reconnectTokens[playerId] = null;
        }
        this.enteredMatchmakingSeats = enteredMatchmakingSeats is null
            ? null : new HashSet<string>(enteredMatchmakingSeats, StringComparer.Ordinal);

        IReadOnlyDictionary<string, SnapshotDto>? restoredSnapshots = null;
        IReadOnlyDictionary<string, ActionPromptDto>? restoredPrompts = null;
        foreach (var command in restoredCommands)
        {
            if (command.Accepted && command.CommandType == CommandTypes.SetStopAtEveryWindow)
            {
                var setting = command.RawCommand is { } raw
                    ? GameCommandJsonMapper.Map(raw) : command.TypedCommand?.Restore();
                if (setting is not SetStopAtEveryWindowCommand stop)
                    throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, "invalid stop-at-every-window setting");
                SetWindowPreference(command.PlayerId, stop.Enabled);
            }
            else if (command.Accepted && CountsAsOwnStep(command.CommandType,
                command.StartedEventSequence, command.CompletedEventSequence))
                NoteOwnStep(command.CommandType, command.PlayerId, command.CompletedTick);
            GameEvent[] events = [];
            if (command.Accepted && restoredState.SessionOptions?.Mode is MatchModes.Ranked or MatchModes.Tournament
                && command.TypedCommand is { } input && input.TryGameLoss(out var decision)
                && (restoredState.SessionOptions.Mode == MatchModes.Ranked || command.CompletedEventSequence == restoredLastEventSequence))
            {
                var reason = decision.ForfeitReason is { } forfeit ? TournamentGameLossDecision.ForfeitCode(forfeit) : decision.Reason;
                if (decision.BothPlayers)
                    events = [DoubleLossEvent(reason!)];
                else if (restoredState.WinnerPlayerId is { } winner)
                    events = [LossEvent(winner, decision.LoserPlayerId, reason)];
            }
            restoredSnapshots ??= WithClock(ResolutionResult.BuildSnapshots(restoredState), restoredClock);
            restoredPrompts ??= ResolutionResult.BuildPrompts(restoredState);
            // The board is current, but even a rejected request keeps the tick of its original receipt.
            var result = new ResolutionResult(
                command.Accepted,
                command.ErrorMessage,
                restoredState,
                events,
                restoredSnapshots,
                restoredPrompts,
                command.ErrorCode) { TimelineTick = command.CompletedTick };
            var restoredCache = command.CommandType == TournamentGameLossDecision.CommandType ? tournamentDecisions : intentCache;
            var restoredKey = command.CommandType == TournamentGameLossDecision.CommandType
                ? command.ClientIntentId : $"{command.PlayerId}:{command.ClientIntentId}";
            // Copy only the caller's receipt from the verified replay, never the old board or event payloads.
            if (command.CommandType != TournamentGameLossDecision.CommandType
                && replayed is not null && replayed.intentCache.TryGetValue(restoredKey, out var cached))
            {
                var original = cached.Result;
                var batch = original.EventMessages.FirstOrDefault(m => m.PlayerId == command.PlayerId);
                var kinds = batch?.Payload is IReadOnlyList<GameEvent> visible ? visible.Select(e => e.Kind).ToArray() : [];
                result = result with
                {
                    IsDuplicate = true,
                    RestoredReceipt = new(original.Snapshots.Count, original.Prompts.Count, batch?.EventPosition?.Step, kinds)
                };
            }
            restoredCache[restoredKey] = new CachedResolution(
                command.CommandType,
                InputFingerprint(command.RawCommand, command.TypedCommand ?? TypedCommandInput.Parameterless(command.CommandType)),
                result);
        }
    }

    public string RoomId { get; }
    public string Status => Volatile.Read(ref state).Status;
    public string Mode => options.EffectiveMode;
    public int? DraftPackCount => options.DraftPackCount;
    public bool AllowSpectators => options.EffectiveAllowSpectators;
    internal bool MatchesDraftRules(MatchSessionOptions requested) =>
        options.TwoPlayerDraftVersion is null && requested.TwoPlayerDraftVersion is null
        // A join request describes the format. The existing table owns the pack version.
        || options == (requested with { SealedConfigurationVersion = options.SealedConfigurationVersion });
    public long EventSequence => Volatile.Read(ref lastEventSequence);
    public DateTimeOffset CreatedAtUtc { get; private set; } = DateTimeOffset.UtcNow;
    public IReadOnlyList<string> Players => Volatile.Read(ref state).Seats.Keys.Order(StringComparer.Ordinal).ToArray();

    public InviteOptionsDto InviteSettings => options.InviteSettings;

    // Only carry the public format. Registered decks, pool overrides and tournament seats belong to the old room.
    public CreatePublicMatchOptionsDto RematchOptions() => new(
        options.DeckFormat == OfficialDeckFormat.Sealed ? MatchFormats.Sealed : MatchFormats.Constructed,
        options.SealedSetCode, options.MatchBestOf, options.SealedPacks, OpeningRule,
        TwoPlayerDraft: options.TwoPlayerDraftVersion is not null, AllowSpectators: AllowSpectators, DraftSets: options.DraftSets);

    private DateTimeOffset? gameStartedAt;

    private MatchResultRecord? tournamentFinish;

    public MatchResultRecord? GetCommittedTournamentFinish() => Volatile.Read(ref tournamentFinish);

    public TournamentRoomProgress TournamentProgress()
    {
        var current = Volatile.Read(ref state);
        var games = current.SeriesState?.Games;
        var gameNumber = games?[^1].GameNumber ?? 1;
        var players = current.Seats.OrderBy(pair => pair.Value, StringComparer.Ordinal).Select(pair => pair.Key).ToArray();
        string[] pending = [];
        DateTimeOffset? preparationStartedAt = null;
        if (current.Status == MatchStatuses.Seating)
        {
            var prompts = ResolutionResult.BuildPrompts(current);
            pending = players.Where(player => prompts[player].Actionable && !current.ReadyPlayerIds.Contains(player)).ToArray();
            // The previous game's clock stops on the command that opens the next
            // preparation phase. Its timestamp is also available after recovery.
            if (gameNumber > 1 && matchClock?.Checkpoint is { MatchRunning: false } checkpoint)
                preparationStartedAt = checkpoint.AsOfUtc;
        }
        return new(current.SessionOptions?.TournamentId, current.Status, EventSequence, gameNumber,
            players, pending, preparationStartedAt,
            games?.Count(game => game.Completed && !game.Skipped && game.WinnerPlayerId == current.SeriesState!.PlayerIds[0]) ?? 0,
            games?.Count(game => game.Completed && !game.Skipped && game.WinnerPlayerId == current.SeriesState!.PlayerIds[1]) ?? 0,
            games?.Count(game => game.Completed && !game.Skipped && game.WinnerPlayerId is null) ?? 0);
    }

    public static MatchSession Restore(
        MatchRecoveryFrame recovery,
        IRuleEngine ruleEngine,
        IMatchJournal journal)
    {
        return Restore(recovery, ruleEngine, journal, NoopMatchPlayerStore.Instance);
    }

    public static MatchSession Restore(
        MatchRecoveryFrame recovery,
        IRuleEngine ruleEngine,
        IMatchJournal journal,
        IMatchPlayerStore playerStore)
    {
        return Restore(recovery, ruleEngine, journal, playerStore, MatchSessionOptions.Default);
    }

    public static MatchSession Restore(
        MatchRecoveryFrame recovery,
        IRuleEngine ruleEngine,
        IMatchJournal journal,
        IMatchPlayerStore playerStore,
        MatchSessionOptions options,
        TimeProvider? timeProvider = null)
        => Restore(recovery, ruleEngine, journal, playerStore, options, null, timeProvider);

    internal static MatchSession Restore(
        MatchRecoveryFrame recovery,
        IRuleEngine ruleEngine,
        IMatchJournal journal,
        IMatchPlayerStore playerStore,
        MatchSessionOptions options,
        MatchSession? replayed,
        TimeProvider? timeProvider,
        FinishedMatchHistory? finishedHistory = null)
    {
        if (recovery.ReplayInitialState is { } replayInitialState)
            RuleInputIdentity.RequireCurrentState(replayInitialState);
        if (recovery.Commands.Any(command => !RuleInputIdentity.IsCurrent(command.RuleInputs)))
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent,
                "match recovery command rule input identity is missing or differs from running inputs");
        if (!recovery.IsConsistent)
        {
            throw new MatchSessionException(
                ErrorCodes.RecoveryInconsistent,
                $"match recovery is inconsistent: {string.Join("; ", recovery.ValidationErrors)}");
        }

        var state = RestoreState(recovery);
        if (recovery.ReplayInitialState is { } initialConfiguration
            && (initialConfiguration.SessionOptions ?? MatchSessionOptions.Default) != (state.SessionOptions ?? MatchSessionOptions.Default))
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, "match recovery room configuration changed during the recorded game");
        if (recovery.ReplayInitialState is { } initialShuffle && initialShuffle.RecycleShuffleVersion != state.RecycleShuffleVersion)
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, "match recovery main-deck recycle shuffle version changed during the recorded game");
        if (recovery.ReplayInitialState is { } original && original.Seed != recovery.OpeningSeed
            || state.Seed != recovery.OpeningSeed && !recovery.Commands.Any(command => command.CommandType == "DEV_SEED_SCENARIO"
                || command.CommandType.StartsWith("DEV_SEED_SCENARIO:", StringComparison.Ordinal)))
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent,
                "match recovery state seed differs from recorded opening seed");
        if (state.SessionOptions?.RewindAllowed == true && recovery.Commands.Count != 0 && replayed is null && finishedHistory is null)
        {
            if (recovery.ReplayInitialState is not { } initial)
                throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, "rewind recovery requires a replay initial state");
            var verification = MatchActionLogReplayer.VerifyFinalStateAsync(initial, recovery.Commands, state,
                ruleEngine, CancellationToken.None, recovery.Events, session => replayed = session)
                .AsTask().GetAwaiter().GetResult();
            if (!verification.IsMatch)
                throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, string.Join("; ", verification.Errors));
        }

        if (state.TypeChangesThisTurn is null && replayed?.state.TypeChangesThisTurn is { } rebuilt)
            state = state with { TypeChangesThisTurn = rebuilt };
        var lastAccepted = recovery.Commands.LastOrDefault(command => command.Accepted && command.CommandType != CommandTypes.SetStopAtEveryWindow);
        var restored = new MatchSession(
            state,
            recovery.LastEventSequence,
            state.Seats,
            state.SessionOptions?.RewindAllowed == true && replayed is not null ? [] : recovery.Commands,
            recovery.OpeningSeed,
            ruleEngine,
            journal,
            playerStore,
            state.SessionOptions ?? MatchSessionOptions.Default,
            recovery.IsDevelopmentResume,
            timeProvider,
            lastAccepted?.Clock ?? recovery.ImportedClock(),
            recovery.MatchmakingSeatsEntered,
            lastAccepted?.RankedPlayerElapsedTicks,
            replayed);
        // A new game in a series starts a fresh clock. Skip rejected commands with no checkpoint.
        if (state.Status == MatchStatuses.InProgress)
        {
            foreach (var command in recovery.Commands.Reverse())
            {
                if (!command.Accepted || command.CommandType == CommandTypes.SetStopAtEveryWindow) continue;
                if (command.Clock is not { MatchRunning: true } clock) break;
                restored.gameStartedAt = clock.AsOfUtc;
            }
        }
        if (state is { Status: MatchStatuses.Finished, SessionOptions.Mode: MatchModes.Tournament })
        {
            var terminal = recovery.Events.LastOrDefault(item => item.Event.Kind is "MATCH_WON" or "MATCH_DRAWN");
            if (terminal is not null)
                restored.tournamentFinish = MatchResultRecords.FromFinishedState(state,
                    lastAccepted?.Clock?.AsOfUtc ?? (timeProvider ?? TimeProvider.System).GetUtcNow(), [terminal.Event]);
        }
        if (recovery.CurrentPlayerHandles is { } currentHandles)
            foreach (var (replayHandle, currentHandle) in currentHandles)
                restored.renamedHandles[replayHandle] = currentHandle;
        if (finishedHistory is not null)
        {
            restored.finishedHistory = finishedHistory;
            if (restored.rewindFrame is { } frame)
            {
                // Finished games expose no rewind points, but still use the transport tick after an undo.
                restored.rewindFrame = frame with { TickOffset = recovery.CurrentTick - state.Tick };
                restored.ValidateRewindProjection(recovery, restored);
            }
        }
        if (replayed is not null)
        {
            restored.eventHistory = replayed.eventHistory;
            if (restored.RewindAllowed)
                restored.RestoreRewindFrame(recovery, replayed);
        }
        return restored;
    }

    public PlayerSessionDto EnsurePlayer(string playerId)
    {
        if (HasPassword || RewindAllowed || options.DeckFormat == OfficialDeckFormat.Sealed || MatchMode == MatchModes.Ranked
            || options.PrivatePlayerIds is not null)
            return EnsurePlayerAsync(playerId, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        var normalizedPlayerId = NormalizePlayerId(playerId);
        lock (seatGate)
        {
            if (seats.ContainsKey(normalizedPlayerId))
            {
                return PlayerSessionFor(normalizedPlayerId);
            }

            if (seats.Count >= 2)
            {
                throw new MatchSessionException(ErrorCodes.RoomFull, "房间已有两名玩家。");
            }

            seats[normalizedPlayerId] = NextOpenSeat();
            reconnectTokens[normalizedPlayerId] = NewReconnectToken();
            state = StateWithRoomSeats(state, seats, normalizedPlayerId);
            return PlayerSessionFor(normalizedPlayerId);
        }
    }

    public async ValueTask<PlayerSessionDto> EnsurePlayerAsync(
        string playerId,
        CancellationToken cancellationToken)
    {
        var registered = await RegisterPlayerAsync(playerId, cancellationToken).ConfigureAwait(false);
        return registered.Player;
    }

    public PlayerSessionDto ReconnectPlayer(string playerId, string reconnectToken)
    {
        var normalizedPlayerId = NormalizePlayerId(playerId);
        lock (seatGate)
        {
            if (!reconnectTokens.TryGetValue(normalizedPlayerId, out var expectedToken)
                || string.IsNullOrWhiteSpace(reconnectToken)
                || !string.Equals(expectedToken, reconnectToken.Trim(), StringComparison.Ordinal))
            {
                throw new MatchSessionException(ErrorCodes.InvalidReconnectToken, "重连令牌无效。");
            }

            return PlayerSessionFor(normalizedPlayerId);
        }
    }

    public ValueTask<PlayerSessionDto> ReconnectPlayerAsync(
        string playerId, string reconnectToken, CancellationToken cancellationToken) =>
        ReconnectPlayerAsync(playerId, reconnectToken, cancellationToken, beforeRotation: null);

    internal async ValueTask<PlayerSessionDto> ReconnectPlayerAsync(
        string playerId, string reconnectToken, CancellationToken cancellationToken,
        Func<IMatchSession, CancellationToken, ValueTask>? beforeRotation)
    {
        var normalizedPlayerId = NormalizePlayerId(playerId);
        var normalizedToken = reconnectToken?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(normalizedToken))
        {
            throw new MatchSessionException(ErrorCodes.InvalidReconnectToken, "重连令牌无效。");
        }

        bool valid;
        lock (seatGate)
        {
            RequirePlayer(normalizedPlayerId);
            valid = reconnectTokens.TryGetValue(normalizedPlayerId, out var expectedToken)
                && !string.IsNullOrWhiteSpace(expectedToken)
                && string.Equals(expectedToken, normalizedToken, StringComparison.Ordinal);
        }

        if (!valid)
        {
            var tokenHash = ReconnectTokenHasher.Hash(normalizedToken);
            valid = await playerStore.HasReconnectTokenHashAsync(
                    RoomId,
                    normalizedPlayerId,
                    tokenHash,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (!valid)
        {
            throw new MatchSessionException(ErrorCodes.InvalidReconnectToken, "重连令牌无效。");
        }

        // Rotating the host's token also writes the seat and can recreate a deleted room.
        await EnterSessionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (beforeRotation is not null) await beforeRotation(this, cancellationToken).ConfigureAwait(false);
            return await RotateVerifiedReconnectTokenAsync(normalizedPlayerId, cancellationToken).ConfigureAwait(false);
        }
        finally { serialGate.Release(); }
    }

    public SnapshotDto SnapshotFor(string playerId)
        => SnapshotForRankedClock(playerId).Snapshot;

    public (SnapshotDto Snapshot, RankedClockSample? RankedClock) SnapshotForRankedClock(string playerId)
    {
        var normalizedPlayerId = NormalizePlayerId(playerId);
        RequirePlayer(normalizedPlayerId);
        var (current, frame, clock, rankedClock) = ReadSnapshotState();
        var snapshot = ProjectRewindSnapshot(ResolutionResult.BuildSnapshots(current)[normalizedPlayerId] with { Clock = clock },
            frame?.Summary, includeSummary: true);
        return (snapshot, rankedClock);
    }

    private (MatchState State, RewindFrame? Frame, MatchClockDto? Clock, RankedClockSample? RankedClock) ReadSnapshotState()
    {
        lock (seatGate)
        {
            var frame = rewindFrame;
            var clock = ReadMatchClock(out var rankedClock);
            return (frame?.State ?? state, frame, clock, rankedClock);
        }
    }

    public bool IsUnfinished => !Volatile.Read(ref removed) && Volatile.Read(ref state).Status != MatchStatuses.Finished;

    public long? TickForSeatedPlayer(string playerId)
    {
        var frame = Volatile.Read(ref rewindFrame);
        var current = frame?.State ?? Volatile.Read(ref state);
        return current.Seats.ContainsKey(NormalizePlayerId(playerId)) ? frame?.Tick ?? current.Tick : null;
    }

    private readonly ConcurrentDictionary<string, string> renamedHandles = new(StringComparer.Ordinal);

    public ValueTask RenamePlayerAsync(string oldPlayerId, string newPlayerId, CancellationToken cancellationToken)
    {
        foreach (var replayHandle in state.Seats.Keys)
        {
            if (renamedHandles.GetValueOrDefault(replayHandle, replayHandle) != oldPlayerId) continue;
            if (replayHandle == newPlayerId) renamedHandles.TryRemove(replayHandle, out _);
            else renamedHandles[replayHandle] = newPlayerId;
        }
        return ValueTask.CompletedTask;
    }

    private bool CacheContainsRenamedPlayer(ResolutionResult result)
    {
        var current = result.State;
        return current.Status == MatchStatuses.Finished
            && current.Seats.Keys.Any(renamedHandles.ContainsKey);
    }

    public async ValueTask<(long EventSequence, ActionPromptDto Prompt)?> CaptureIssuePromptAsync(
        string playerId, CancellationToken cancellationToken)
    {
        await serialGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            playerId = NormalizePlayerId(playerId);
            if (removed || !state.Seats.TryGetValue(playerId, out var seat)) return null;
            // Reports are visible to administrators who may be the other seat.
            // Never persist candidate ids, card labels or the private prompt.
            if (state.Draft is { } draft)
            {
                var choosing = state.Seats.Count == 2 && !draft.Confirmed(seat == "P1" ? 0 : 1);
                return (lastEventSequence, new ActionPromptDto(playerId, choosing,
                    $"轮抽第 {draft.Number} 手", [choosing ? CommandTypes.DraftPick : "WAIT"]));
            }
            return (lastEventSequence, PromptFor(playerId) with { StopAtEveryWindow = false, SpellChoiceRemake = null });
        }
        finally { serialGate.Release(); }
    }

    public ActionPromptDto PromptFor(string playerId)
    {
        var normalizedPlayerId = NormalizePlayerId(playerId);
        RequirePlayer(normalizedPlayerId);
        var frame = Volatile.Read(ref rewindFrame);
        var prompt = ProjectRewindPrompt(ResolutionResult.BuildPrompts(frame?.State ?? state)[normalizedPlayerId], frame?.Summary);
        return WithWindowPreference(prompt);
    }

    public async ValueTask<PlayCostQuoteDto> PreviewPlayCardAsync(
        string playerId, PlayCostPreviewRequestDto request, CancellationToken cancellationToken)
    {
        var normalizedPlayerId = NormalizePlayerId(playerId);
        RequirePlayer(normalizedPlayerId);
        await EnterSessionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (request.Command is null || string.IsNullOrWhiteSpace(request.RequestId))
                return PlayCostQuoteDto.Rejected(request, ServerTick, ErrorCodes.InvalidTarget, "费用预览请求不完整。");
            var prompts = BuildPromptFreshnessCandidates(state, normalizedPlayerId);
            var prompt = prompts.FirstOrDefault(p => p.PromptId == request.PromptId && p.SnapshotTick == request.SnapshotTick);
            if (prompt is null)
                return PlayCostQuoteDto.Rejected(request, ServerTick, ErrorCodes.PromptExpired, "行动窗口已更新，请重新选择。");
            if (!prompt.Actionable || !prompt.Actions.Contains(CommandTypes.PlayCard, StringComparer.Ordinal))
                return PlayCostQuoteDto.Rejected(request, ServerTick, ErrorCodes.PhaseNotAllowed, "当前不能打出卡牌。");
            return ruleEngine.PreviewPlayCard(state, normalizedPlayerId, request) with { SnapshotTick = ServerTick };
        }
        finally { serialGate.Release(); }
    }

    public async ValueTask<ResolutionResult> SeedScenarioAsync(
        string playerId,
        string clientIntentId,
        string scenarioId,
        JsonElement? rawCommand,
        CancellationToken cancellationToken)
    {
        var normalizedPlayerId = NormalizePlayerId(playerId);
        RequirePlayer(normalizedPlayerId);
        var normalizedIntentId = NormalizeClientIntentId(clientIntentId);
        var normalizedScenarioId = NormalizeScenarioId(scenarioId);
        if (MatchMode == MatchModes.Ranked)
            throw new MatchSessionException(ErrorCodes.UnsupportedCommand, "排位房间不能载入开发测试场景。");
        if (MatchMode == MatchModes.Tournament)
            throw new MatchSessionException(ErrorCodes.UnsupportedCommand, "赛事房间不能载入开发测试场景。");
        if (RoomMatchSeries.Enabled(options))
            throw new MatchSessionException(ErrorCodes.UnsupportedCommand, options.DeckFormat == OfficialDeckFormat.Sealed
                ? "现开房间不能载入开发测试场景。" : "多局比赛房间不能载入开发测试场景。");
        var commandType = $"DEV_SEED_SCENARIO:{normalizedScenarioId}";
        var cacheKey = $"{normalizedPlayerId}:{normalizedIntentId}";
        if (rawCommand is { } presentRaw && presentRaw.ValueKind != JsonValueKind.Undefined)
            rawCommand = presentRaw.Clone();
        var typedInput = TypedCommandInput.CaptureScenario(normalizedScenarioId);
        var rawCommandHash = InputFingerprint(rawCommand, typedInput);

        await EnterCommandAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            BeginClockCommand();
            if (intentCache.TryGetValue(cacheKey, out var cached))
            {
                if (IntentConflicts(cached, commandType, rawCommandHash))
                {
                    throw new MatchSessionException(
                        ErrorCodes.ClientIntentConflict,
                        ClientIntentConflictMessage);
                }

                if (!MatchesPresentInput(rawCommand, commandType, typedInput))
                    return Rejected(state, "行动请求输入不一致或格式无效。", ErrorCodes.InvalidPayload);

                return cached.Result with { IsDuplicate = true };
            }

            if (!HasCanonicalPresentRawEnvelope(rawCommand, "DEV_SEED_SCENARIO"))
                return Rejected(state, "行动请求格式无效，请按最新提示重试。", ErrorCodes.InvalidPayload);

            if (!MatchesPresentInput(rawCommand, commandType, typedInput))
                return Rejected(state, "行动请求输入不一致或格式无效。", ErrorCodes.InvalidPayload);

            var nextState = BuildDevScenarioState(state, normalizedScenarioId) with
            {
                Tick = state.Tick + 1,
                SessionOptions = state.SessionOptions
            };
            IReadOnlyList<GameEvent> preparationEvents = [];
            if (normalizedScenarioId == "standby-reaction")
            {
                var preparation = await PrepareStandbyDevelopmentScenario(nextState, cancellationToken).ConfigureAwait(false);
                nextState = preparation.State;
                preparationEvents = preparation.Events;
            }
            nextState = nextState.InCommandOrder();
            var events = new[]
            {
                new GameEvent(
                    "DEV_SCENARIO_SEEDED",
                    "已载入测试对局",
                    new Dictionary<string, object?>
                    {
                        ["playerId"] = normalizedPlayerId,
                        ["scenarioId"] = normalizedScenarioId
                    })
            }.Concat(preparationEvents).ToArray();
            var result = new ResolutionResult(
                true,
                null,
                nextState,
                events,
                ResolutionResult.BuildSnapshots(nextState),
                ResolutionResult.BuildPrompts(nextState));

            result = await RecordCommandAsync(normalizedPlayerId, normalizedIntentId, commandType, rawCommand, typedInput,
                result, cancellationToken).ConfigureAwait(false);
            intentCache[cacheKey] = new CachedResolution(commandType, rawCommandHash, result);
            return result;
        }
        finally
        {
            EndClockCommand();
            serialGate.Release();
        }
    }

    public async ValueTask<ResolutionResult> SubmitDeckAsync(
        string playerId,
        string clientIntentId,
        SubmitDeckCommand command,
        JsonElement? rawCommand,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var normalizedPlayerId = NormalizePlayerId(playerId);
        RequirePlayer(normalizedPlayerId);
        var normalizedIntentId = NormalizeClientIntentId(clientIntentId);
        var cacheKey = $"{normalizedPlayerId}:{normalizedIntentId}";
        if (rawCommand is { } presentRaw && presentRaw.ValueKind != JsonValueKind.Undefined)
            rawCommand = presentRaw.Clone();
        var typedInput = TypedCommandInput.Capture(command);
        command = (SubmitDeckCommand)typedInput.Restore();
        var rawCommandHash = InputFingerprint(rawCommand, typedInput);

        await EnterCommandAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            BeginClockCommand();
            if (intentCache.TryGetValue(cacheKey, out var cached))
            {
                if (IntentConflicts(cached, "SUBMIT_DECK", rawCommandHash))
                {
                    throw new MatchSessionException(
                        ErrorCodes.ClientIntentConflict,
                        ClientIntentConflictMessage);
                }

                if (!MatchesPresentInput(rawCommand, "SUBMIT_DECK", typedInput))
                    return Rejected(state, "行动请求输入不一致或格式无效。", ErrorCodes.InvalidPayload);

                return cached.Result with { IsDuplicate = true };
            }

            if (!HasCanonicalPresentRawEnvelope(rawCommand, "SUBMIT_DECK"))
                return Rejected(state, "行动请求格式无效，请按最新提示重试。", ErrorCodes.InvalidPayload);

            if (!MatchesPresentInput(rawCommand, "SUBMIT_DECK", typedInput))
                return Rejected(state, "行动请求输入不一致或格式无效。", ErrorCodes.InvalidPayload);

            ResolutionResult result;
            if (state.Status == MatchStatuses.Finished)
            {
                result = Rejected(
                    state,
                    "对局已经结束，不能提交卡组。",
                    ErrorCodes.MatchFinished);
            }
            else if (options.MatchmakingDecks?.ContainsKey(normalizedPlayerId) == true
                && !ConstructedSeriesDecks.Enabled(state))
            {
                result = Rejected(state, MatchMode == MatchModes.Tournament ? "本局使用比赛报名时的卡组。" : "本局使用入队时的卡组。",
                    ErrorCodes.DeckLocked);
            }
            else if (TryRejectStalePrompt(state, normalizedPlayerId, rawCommand, out var promptRejection))
            {
                result = promptRejection;
            }
            else if (state.Status == MatchStatuses.InProgress)
            {
                result = Rejected(
                    state,
                    "对局开始后不能更改卡组。",
                    ErrorCodes.PhaseNotAllowed);
            }
            else if (RoomMatchSeries.Enabled(options) && RoomMatchSeries.Current(state)?.Phase != MatchSeriesPhase.SubmittingDecks)
            {
                result = Rejected(state, "请先等待双方入座并完成先后手选择。", ErrorCodes.PhaseNotAllowed);
            }
            else if (state.ReadyPlayerIds.Contains(normalizedPlayerId, StringComparer.Ordinal))
            {
                result = Rejected(
                    state,
                    "玩家准备后不能更改卡组。",
                    ErrorCodes.PhaseNotAllowed);
            }
            else
            {
                var decklist = OfficialDeckValidator.Normalize(new OfficialDecklist(
                    command.LegendCardNo,
                    command.ChampionCardNo,
                    command.MainDeck,
                    command.RuneDeck,
                    command.Battlefields,
                    command.AdditionalLegendCardNos));
                var catalog = await LoadOfficialCatalogAsync(cancellationToken).ConfigureAwait(false);
                var validation = OfficialDeckValidator.Validate(decklist, catalog, options.DeckFormat,
                    SealedContextFor(normalizedPlayerId));
                var sideboard = (command.Sideboard ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToArray();
                var errors = validation.Errors.Concat(SealedSeriesDecks.SubmissionErrors(state, normalizedPlayerId, decklist))
                    .Concat(CityOpeningRules.SubmissionErrors(state, normalizedPlayerId, decklist, sideboard, catalog)).ToArray();
                if (errors.Length > 0)
                {
                    result = Rejected(
                        state,
                        $"卡组不合法：{string.Join("；", errors)}",
                        ErrorCodes.InvalidDeck);
                }
                else if (state.PlayerDecklists.TryGetValue(normalizedPlayerId, out var existingDecklist)
                    && OfficialDecklistsEqual(existingDecklist, decklist)
                    && (!CityOpeningRules.SupportsSideboards(state) || state.CityOpening?.Sideboards.GetValueOrDefault(normalizedPlayerId) is { } currentReserve
                        && CityOpeningRules.SamePool(currentReserve, sideboard)))
                {
                    result = Rejected(
                        state,
                        "玩家已经提交相同卡组。",
                        ErrorCodes.PhaseNotAllowed);
                }
                else
                {
                    var decklists = state.PlayerDecklists.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
                    decklists[normalizedPlayerId] = decklist;
                    var nextState = state with
                    {
                        Tick = state.Tick + 1,
                        PlayerDecklists = decklists
                    };
                    var events = new List<GameEvent> { BuildDeckSubmittedEvent(normalizedPlayerId, decklist) };
                    nextState = RecordConstructedRegistration(nextState, normalizedPlayerId, decklist, sideboard, events);
                    result = new ResolutionResult(
                        true,
                        null,
                        nextState,
                        events,
                        ResolutionResult.BuildSnapshots(nextState),
                        ResolutionResult.BuildPrompts(nextState));
                }
            }

            result = await RecordCommandAsync(normalizedPlayerId, normalizedIntentId, "SUBMIT_DECK", rawCommand, typedInput,
                result, cancellationToken).ConfigureAwait(false);
            intentCache[cacheKey] = new CachedResolution("SUBMIT_DECK", rawCommandHash, result);
            return result;
        }
        finally
        {
            EndClockCommand();
            serialGate.Release();
        }
    }

    public async ValueTask<ResolutionResult> ReadyAsync(
        string playerId,
        string clientIntentId,
        JsonElement? rawCommand,
        CancellationToken cancellationToken)
    {
        var normalizedPlayerId = NormalizePlayerId(playerId);
        RequirePlayer(normalizedPlayerId);
        var normalizedIntentId = NormalizeClientIntentId(clientIntentId);
        var cacheKey = $"{normalizedPlayerId}:{normalizedIntentId}";
        if (rawCommand is { } presentRaw && presentRaw.ValueKind != JsonValueKind.Undefined)
            rawCommand = presentRaw.Clone();
        var typedInput = TypedCommandInput.Capture(new ReadyCommand());
        var rawCommandHash = InputFingerprint(rawCommand, typedInput);

        await EnterCommandAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (intentCache.TryGetValue(cacheKey, out var cached))
            {
                if (IntentConflicts(cached, "READY", rawCommandHash))
                {
                    throw new MatchSessionException(
                        ErrorCodes.ClientIntentConflict,
                        ClientIntentConflictMessage);
                }

                if (!MatchesPresentInput(rawCommand, "READY", typedInput))
                    return Rejected(state, "行动请求输入不一致或格式无效。", ErrorCodes.InvalidPayload);

                return cached.Result with { IsDuplicate = true };
            }

            if (!HasCanonicalPresentRawEnvelope(rawCommand, "READY"))
                return Rejected(state, "行动请求格式无效，请按最新提示重试。", ErrorCodes.InvalidPayload);

            if (!MatchesPresentInput(rawCommand, "READY", typedInput))
                return Rejected(state, "行动请求输入不一致或格式无效。", ErrorCodes.InvalidPayload);

            if (state.Status == MatchStatuses.Finished)
            {
                throw new MatchSessionException(ErrorCodes.MatchFinished, "对局已经结束，不能准备。");
            }

            // Deck registration and readiness can change before retry, even when this READY produced no events.
            async ValueTask<ResolutionResult> RecordReadyAsync(ResolutionResult outcome)
            {
                outcome = await RecordCommandAsync(normalizedPlayerId, normalizedIntentId, "READY", rawCommand,
                    typedInput, outcome, cancellationToken).ConfigureAwait(false);
                intentCache[cacheKey] = new CachedResolution("READY", rawCommandHash, outcome);
                return outcome;
            }

            if (TryRejectStalePrompt(state, normalizedPlayerId, rawCommand, out var promptRejection))
                return await RecordReadyAsync(promptRejection).ConfigureAwait(false);

            if (state.Status == MatchStatuses.InProgress)
            {
                // An in-game READY only republishes the live view. Do not pause the running clocks.
                var (live, frame, clock, rankedClock) = ReadSnapshotState();
                var current = new ResolutionResult(true, null, live, [],
                    WithClock(ResolutionResult.BuildSnapshots(live), clock), ResolutionResult.BuildPrompts(live))
                {
                    CommittedRankedClock = rankedClock
                };
                current = ProjectRewindResult(current, frame?.Summary, includeSummary: true);
                intentCache[cacheKey] = new CachedResolution("READY", rawCommandHash, current);
                return current;
            }

            BeginClockCommand();
            if (CityOpeningRules.Enabled(state) && !ConstructedSeriesDecks.Enabled(state)
                && state.CityOpening?.FirstPlayerId is null)
            {
                var rejected = Rejected(state, "请等待双方登记卡组，确定先后手与随机战场后再完成备牌。", ErrorCodes.PhaseNotAllowed);
                return await RecordReadyAsync(rejected).ConfigureAwait(false);
            }

            if (!state.PlayerDecklists.ContainsKey(normalizedPlayerId)
                && (!options.AllowLegacyReadyWithoutDeck || state.PlayerDecklists.Count > 0))
            {
                var rejected = Rejected(
                    state,
                    "正式卡组房间需要先提交合法卡组才能准备。",
                    ErrorCodes.InvalidDeck);
                return await RecordReadyAsync(rejected).ConfigureAwait(false);
            }

            if (RoomMatchSeries.Enabled(options) && RoomMatchSeries.Current(state)?.Phase != MatchSeriesPhase.SubmittingDecks)
            {
                var rejected = Rejected(state, "请先完成先后手选择。", ErrorCodes.PhaseNotAllowed);
                return await RecordReadyAsync(rejected).ConfigureAwait(false);
            }

            if (ConstructedSeriesDecks.Enabled(state) && ConstructedSeriesDecks.Selected(state, normalizedPlayerId) is null)
            {
                var rejected = Rejected(state, "请先选择本局战场。", ErrorCodes.PhaseNotAllowed);
                return await RecordReadyAsync(rejected).ConfigureAwait(false);
            }

            if (ConstructedSeriesDecks.Enabled(state)
                && CityOpeningRules.MaySideboardInSeries(state) && !ConstructedSeriesDecks.BothSelected(state))
            {
                var rejected = Rejected(state, "请等待双方选定战场后再准备。", ErrorCodes.PhaseNotAllowed);
                return await RecordReadyAsync(rejected).ConfigureAwait(false);
            }

            if (options.DeckFormat != OfficialDeckFormat.CoreRules)
            {
                var catalog = await LoadOfficialCatalogAsync(cancellationToken).ConfigureAwait(false);
                foreach (var (owner, submitted) in state.PlayerDecklists)
                {
                    var validation = OfficialDeckValidator.Validate(submitted, catalog, options.DeckFormat,
                        SealedContextFor(owner));
                    var errors = validation.Errors.Concat(SealedSeriesDecks.SubmissionErrors(state, owner, submitted)).ToArray();
                    if (errors.Length > 0)
                    {
                        var rejected = Rejected(state,
                            owner != normalizedPlayerId
                                ? "对手的卡组需要更新。"
                                : $"卡组需要更新：{string.Join("；", errors)}", ErrorCodes.InvalidDeck);
                        return await RecordReadyAsync(rejected).ConfigureAwait(false);
                    }
                }
            }

            var readyPlayers = state.ReadyPlayerIds.ToHashSet(StringComparer.Ordinal);
            var events = new List<GameEvent>();
            var addedReady = readyPlayers.Add(normalizedPlayerId);

            if (state.Status != MatchStatuses.InProgress && addedReady)
            {
                events.Add(new GameEvent(
                    "PLAYER_READY",
                    $"{normalizedPlayerId} 已准备",
                    new Dictionary<string, object?>
                    {
                        ["playerId"] = normalizedPlayerId
                    }));
            }

            var nextStatus = state.Status;
            if (state.Status != MatchStatuses.InProgress)
            {
                nextStatus = readyPlayers.Count == 2 && state.Seats.Count == 2
                    ? MatchStatuses.InProgress
                    : MatchStatuses.Seating;
            }

            var nextState = state with
            {
                Status = nextStatus,
                Phase = nextStatus == MatchStatuses.InProgress ? MatchPhases.Main : MatchPhases.Room,
                TimingState = nextStatus == MatchStatuses.InProgress
                    ? TimingStates.NeutralOpen
                    : TimingStates.Room,
                TurnPlayerId = state.ActivePlayerId,
                ReadyPlayerIds = readyPlayers
                    .OrderBy(readyPlayerId => readyPlayerId, StringComparer.Ordinal)
                    .ToArray()
            };
            if (nextStatus == MatchStatuses.InProgress
                && HasOfficialDecklistsForAllSeats(nextState))
            {
                if (RoomMatchSeries.Current(nextState) is { } series)
                    nextState = nextState with { SeriesState = series.StartGame().State };
                var catalog = await LoadOfficialCatalogAsync(cancellationToken).ConfigureAwait(false);
                var officialOpening = BuildOfficialOpeningState(nextState, catalog);
                nextState = officialOpening.State;
                events.AddRange(officialOpening.Events);
            }

            if (nextStatus == MatchStatuses.InProgress)
            {
                events.Add(new GameEvent(
                    "MATCH_STARTED",
                    "双方已准备，比赛开始",
                    new Dictionary<string, object?>
                    {
                        ["activePlayerId"] = nextState.ActivePlayerId
                    }));
            }
            var result = new ResolutionResult(
                true,
                null,
                nextState,
                events,
                ResolutionResult.BuildSnapshots(nextState),
                ResolutionResult.BuildPrompts(nextState));

            return await RecordReadyAsync(result).ConfigureAwait(false);
        }
        finally
        {
            EndClockCommand();
            serialGate.Release();
        }
    }

    public ValueTask<ResolutionResult> SubmitAsync(
        string playerId,
        string clientIntentId,
        GameCommand command,
        JsonElement? rawCommand,
        CancellationToken cancellationToken)
        => SubmitAsync(playerId, clientIntentId, command, rawCommand, cancellationToken, replayAcceptedCommand: false);

    internal async ValueTask<ResolutionResult> SubmitAsync(
        string playerId,
        string clientIntentId,
        GameCommand command,
        JsonElement? rawCommand,
        CancellationToken cancellationToken,
        bool replayAcceptedCommand)
    {
        var normalizedPlayerId = NormalizePlayerId(playerId);
        RequirePlayer(normalizedPlayerId);
        var normalizedIntentId = NormalizeClientIntentId(clientIntentId);
        var cacheKey = $"{normalizedPlayerId}:{normalizedIntentId}";
        if (rawCommand is { } presentRaw && presentRaw.ValueKind != JsonValueKind.Undefined)
            rawCommand = presentRaw.Clone();
        var typedInput = TypedCommandInput.Capture(command);
        command = (GameCommand)typedInput.Restore();
        var rawCommandHash = InputFingerprint(rawCommand, typedInput);

        await EnterCommandAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (command.CmdType != CommandTypes.SetStopAtEveryWindow) BeginClockCommand();
            if (command.CmdType == TournamentGameLossDecision.CommandType)
                return Rejected(state, "单局判负只能由服务端可信裁定入口执行。", ErrorCodes.UnsupportedCommand);
            if (intentCache.TryGetValue(cacheKey, out var cached))
            {
                if (IntentConflicts(cached, command.CmdType, rawCommandHash))
                {
                    return Rejected(
                        state,
                        ClientIntentConflictMessage,
                        ErrorCodes.ClientIntentConflict);
                }

                if (!MatchesPresentInput(rawCommand, command.CmdType, typedInput))
                    return Rejected(state, "行动请求输入不一致或格式无效。", ErrorCodes.InvalidPayload);

                return cached.Result with
                {
                    IsDuplicate = true,
                    SuppressDuplicateReplay = CacheContainsRenamedPlayer(cached.Result)
                };
            }

            if (!HasCanonicalPresentRawEnvelope(rawCommand, command.CmdType))
                return Rejected(state, "行动请求格式无效，请按最新提示重试。", ErrorCodes.InvalidPayload);

            if (CommandObjectIds.HasBlank(rawCommand ?? typedInput.Value))
                return Rejected(state, CommandObjectIds.Message, ErrorCodes.InvalidTarget);

            // 旧映射器会把缺失或非字符串的付款编号也读成空串，先保留格式错误的语义。
            if (command is PayCostCommand && rawCommand is { } payRaw
                && (!payRaw.TryGetProperty("paymentId", out var paymentId) || paymentId.ValueKind != JsonValueKind.String))
                return Rejected(state, "支付费用的信息不完整，请重新选择。", ErrorCodes.InvalidPayload);

            // Both accepted and rejected journal rows undergo independent raw
            // recovery validation. Reject malformed arrays before any path can
            // persist the request, including stale-prompt rejections.
            if (command is (PlayCardCommand or RefusePlayPaymentCommand)
                && rawCommand is { ValueKind: JsonValueKind.Object } playRaw
                && !HasCanonicalRequiredStringArray(playRaw, "targetObjectIds"))
                return Rejected(state, "出牌目标格式无效，请按最新提示重试。", ErrorCodes.InvalidPayload);
            if (!HasCanonicalOptionalCosts(command, rawCommand))
                return Rejected(state, "可选费用格式无效，请按最新提示重试。", ErrorCodes.InvalidPayload);
            if (command is RefusePlayPaymentCommand && rawCommand is { ValueKind: JsonValueKind.Object } refusalRaw
                && (!HasCanonicalRequiredText(refusalRaw, "sourceObjectId") || !HasCanonicalRequiredText(refusalRaw, "cardNo")))
                return Rejected(state, "拒付的出牌来源格式无效，请按最新提示重试。", ErrorCodes.InvalidPayload);

            if (command is ChooseSeriesBattlefieldCommand && rawCommand is { } battlefieldRaw
                && !HasCanonicalRequiredText(battlefieldRaw, "cardNo"))
                return Rejected(state, "战场牌号格式无效。", ErrorCodes.InvalidPayload);

            if (!MatchesPresentInput(rawCommand, command.CmdType, typedInput))
                return Rejected(state, "行动请求输入不一致或格式无效。", ErrorCodes.InvalidPayload);

            ResolutionResult result;
            RewindRequestDto? nextRequest = null;
            if (command is SetStopAtEveryWindowCommand setting)
            {
                if (state.Status == MatchStatuses.Finished)
                    return Rejected(state, "对局已经结束，不能修改设置。", ErrorCodes.MatchFinished);
                result = await RecordWindowPreferenceAsync(normalizedPlayerId, normalizedIntentId, setting, rawCommand,
                    typedInput, cancellationToken).ConfigureAwait(false);
                intentCache[cacheKey] = new CachedResolution(command.CmdType, rawCommandHash, result);
                return result;
            }
            if (command is RewindCommand rewindCommand)
            {
                result = TryRejectStalePrompt(state, normalizedPlayerId, rawCommand, out var staleRewind)
                    ? staleRewind : ResolveRewind(normalizedPlayerId, rewindCommand, replayAcceptedCommand, out nextRequest);
            }
            else if (command is DraftPickCommand pick)
            {
                result = DraftRoom.Pick(state, normalizedPlayerId, pick, rawCommand);
            }
            else if (command is ChoosePlayOrderCommand choice)
            {
                if (TryRejectStalePrompt(state, normalizedPlayerId, rawCommand, out var staleChoice))
                    result = staleChoice;
                else if (TryRejectUnavailablePromptAction(state, normalizedPlayerId, command, rawCommand, out var unavailableChoice))
                    result = unavailableChoice;
                else result = RoomMatchSeries.Choose(state, normalizedPlayerId, choice);
            }
            else if (command is ChooseSeriesBattlefieldCommand battlefield)
            {
                result = TryRejectStalePrompt(state, normalizedPlayerId, rawCommand, out var staleBattlefield)
                    ? staleBattlefield : ConstructedSeriesDecks.Choose(state, normalizedPlayerId, battlefield);
            }
            else if (command is UnreadyCommand)
            {
                result = TryRejectStalePrompt(state, normalizedPlayerId, rawCommand, out var staleUnready)
                    ? staleUnready : ResolveUnready(normalizedPlayerId);
            }
            else if (state.Status == MatchStatuses.Finished)
            {
                if (TryRejectStalePrompt(state, normalizedPlayerId, rawCommand, out var promptRejection))
                {
                    result = promptRejection;
                }
                else
                {
                    throw new MatchSessionException(ErrorCodes.MatchFinished, "对局已经结束，不能继续提交行动。");
                }
            }
            else if (state.Status != MatchStatuses.InProgress)
            {
                throw new MatchSessionException(ErrorCodes.MatchNotStarted, "对局尚未开始。");
            }
            else if (TryRejectStalePrompt(state, normalizedPlayerId, rawCommand, out var promptRejection))
            {
                result = promptRejection;
            }
            else if (TryRejectUnavailablePromptAction(state, normalizedPlayerId, command, rawCommand, out var unavailablePromptRejection, replayAcceptedCommand))
            {
                result = unavailablePromptRejection;
            }
            else
            {
                var intent = new PlayerIntent(normalizedIntentId, normalizedPlayerId, command.CmdType);
                if (command is DeclareBattleCommand && !stopSeats.IsEmpty)
                    intent = intent with { StopAtEveryWindowSeats = stopSeats.Order(StringComparer.Ordinal).ToArray() };
                result = replayAcceptedCommand && command is PlayCardCommand && ruleEngine is CoreRuleEngine core
                    ? await core.ResolveAsync(state, intent, command, cancellationToken, replayAcceptedCommand).ConfigureAwait(false)
                    : await ruleEngine.ResolveAsync(state, intent, command, cancellationToken).ConfigureAwait(false);
                result = CompleteSeriesGame(result);
            }
            var startedTick = ServerTick;
            result = await RecordCommandAsync(normalizedPlayerId, normalizedIntentId, command.CmdType, rawCommand, typedInput,
                result, cancellationToken, nextRequest, command).ConfigureAwait(false);

            var entry = new CachedResolution(command.CmdType, rawCommandHash, result);
            if (result.Accepted)
            {
                // A private answer commits without advancing the tick. Retire the original
                // views first so the answering seat can be replaced without rebuilding them.
                if (previousStep is { } previous) intentCache[previous.Key] = previous.Retry;
                if (result.ServerTick == startedTick)
                {
                    RenewCachedViews(result);
                    previousStep = null;
                }
                else
                {
                    // Replay already defers these views. Preparing a second copy would read every snapshot for its clock.
                    previousStep = !DeferredResolutionViews.Replaying && ruleEngine is CoreRuleEngine
                        && result.State.Status == MatchStatuses.InProgress
                        && result.OnlyFor is null
                        ? (cacheKey, entry with { Result = DeferRetryViews(result, rewindFrame?.Summary, stopSeats) }) : null;
                }
            }
            intentCache[cacheKey] = entry;
            return result;
        }
        finally
        {
            if (command.CmdType != CommandTypes.SetStopAtEveryWindow) EndClockCommand();
            serialGate.Release();
        }
    }

    // A client takes any view of its current step, and the answers to private looks stay within one. So a command of that step that
    // is sent again must not bring an answered question back. A player who may not notice the answer gets the same views as before.
    private void RenewCachedViews(ResolutionResult latest)
    {
        foreach (var (key, cached) in intentCache.Where(entry => entry.Value.Result.ServerTick == latest.ServerTick).ToArray())
            intentCache[key] = cached with { Result = cached.Result with
            {
                Snapshots = Renew(cached.Result.Snapshots, latest.Snapshots), Prompts = Renew(cached.Result.Prompts, latest.Prompts)
            } };

        IReadOnlyDictionary<string, T> Renew<T>(IReadOnlyDictionary<string, T> views, IReadOnlyDictionary<string, T> current)
            => latest.OnlyFor is not { } player ? current
                : DeferredResolutionViews.ReplacePlayer(views, current, player);
    }

    private sealed record CachedResolution(string CommandType, string? InputHash, ResolutionResult Result);

    private sealed record OfficialOpeningBuildResult(
        MatchState State,
        IReadOnlyList<GameEvent> Events);

    private sealed record OfficialPlayerOpeningBuildResult(
        PlayerZones Zones,
        IReadOnlyDictionary<string, CardObjectState> CardObjects,
        IReadOnlyDictionary<string, ObjectLocationState> ObjectLocations,
        IReadOnlyList<GameEvent> Events,
        long RngCursor,
        string SelectedBattlefieldCardNo);

    private sealed record DevScenarioSeed(string P1, string P2);
}
