using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public interface IRuleEngine
{
    PlayCostQuoteDto PreviewPlayCard(MatchState state, string playerId, PlayCostPreviewRequestDto request)
        => PlayCostQuoteDto.Rejected(request, state.Tick, ErrorCodes.UnsupportedCommand, "当前引擎不支持费用预览。");

    ValueTask<ResolutionResult> ResolveAsync(
        MatchState state,
        PlayerIntent intent,
        GameCommand command,
        CancellationToken cancellationToken);
}

public static class MatchStatuses
{
    public const string Empty = "EMPTY";
    public const string Seating = "SEATING";
    public const string InProgress = "IN_PROGRESS";
    public const string Finished = "FINISHED";
}

public static class MatchPhases
{
    public const string Room = "ROOM";
    public const string Mulligan = "MULLIGAN";
    public const string TurnStart = "TURN_START";
    public const string Main = "MAIN";
    public const string TurnEnd = "TURN_END";
}

public static class TimingStates
{
    public const string Room = "ROOM";
    public const string Mulligan = "MULLIGAN";
    public const string NeutralOpen = "NEUTRAL_OPEN";
    public const string NeutralClosed = "NEUTRAL_CLOSED";
    public const string SpellDuelOpen = "SPELL_DUEL_OPEN";
    public const string SpellDuelClosed = "SPELL_DUEL_CLOSED";
}

public static class BattlefieldTaskMarkers
{
    public const string ActiveSpellDuelPrefix = "ACTIVE_BATTLEFIELD_SPELL_DUEL:";
    public const string SpellDuelCompletedPrefix = "BATTLEFIELD_SPELL_DUEL_COMPLETED:";
    public const string BattleSkippedPrefix = "BATTLEFIELD_BATTLE_SKIPPED:";
    public const string ScoreGainedThisTurnPrefix = "BATTLEFIELD_SCORE_GAINED_THIS_TURN:";

    public static string SpellDuelCompleted(string battlefieldObjectId)
    {
        return $"{SpellDuelCompletedPrefix}{battlefieldObjectId}";
    }

    public static string ActiveSpellDuel(string battlefieldObjectId)
    {
        return $"{ActiveSpellDuelPrefix}{battlefieldObjectId}";
    }

    public static string? ActiveSpellDuelBattlefieldId(MatchState state)
    {
        // Recovery also builds the board while reporting invalid effect lists.
        var marker = state.UntilEndOfTurnEffects?.FirstOrDefault(effectId =>
            effectId?.StartsWith(ActiveSpellDuelPrefix, StringComparison.Ordinal) == true);
        return marker is null ? null : marker[ActiveSpellDuelPrefix.Length..];
    }

    public static IReadOnlyList<string> SetActiveSpellDuel(
        IReadOnlyList<string> effects,
        string battlefieldObjectId)
    {
        return effects.Where(effectId => !effectId.StartsWith(ActiveSpellDuelPrefix, StringComparison.Ordinal))
            .Append(ActiveSpellDuel(battlefieldObjectId))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(effectId => effectId, StringComparer.Ordinal)
            .ToArray();
    }

    public static IReadOnlyList<string> ClearActiveSpellDuel(IReadOnlyList<string> effects)
    {
        return effects.Where(effectId => !effectId.StartsWith(ActiveSpellDuelPrefix, StringComparison.Ordinal)).ToArray();
    }

    public static string BattleSkipped(string battlefieldObjectId)
    {
        return $"{BattleSkippedPrefix}{battlefieldObjectId}";
    }

    public static string ScoreGainedThisTurn(string battlefieldObjectId, string playerId)
    {
        return $"{ScoreGainedThisTurnPrefix}{battlefieldObjectId}:{playerId}";
    }
}

public sealed record RunePool
{
    private static readonly IReadOnlyDictionary<string, int> EmptyPowerByTrait =
        new Dictionary<string, int>(StringComparer.Ordinal);

    [JsonConstructor]
    public RunePool(
        int mana,
        int power,
        IReadOnlyDictionary<string, int>? powerByTrait = null,
        int spellOnlyMana = 0,
        int spellOnlyPower = 0,
        int equipmentOnlyPower = 0,
        int duelOnlyMana = 0,
        int unitOrEquipmentPlayOnlyPower = 0,
        int unitPlayOrUnitAbilityOnlyMana = 0,
        long paidPowerThisTurn = 0)
    {
        // Preserve malformed input for recovery validation instead of washing
        // negative or unrepresentable resource amounts into a legal pool.
        Mana = mana;
        Power = power;
        PowerByTrait = NormalizePowerByTrait(powerByTrait);
        SpellOnlyMana = spellOnlyMana;
        SpellOnlyPower = spellOnlyPower;
        EquipmentOnlyPower = equipmentOnlyPower;
        DuelOnlyMana = duelOnlyMana;
        UnitOrEquipmentPlayOnlyPower = unitOrEquipmentPlayOnlyPower;
        UnitPlayOrUnitAbilityOnlyMana = unitPlayOrUnitAbilityOnlyMana;
        PaidPowerThisTurn = paidPowerThisTurn;
    }

    public static RunePool Empty { get; } = new(0, 0);

    [JsonNumberHandling(JsonNumberHandling.Strict)]
    public int Mana { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    public int SpellOnlyMana { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    public int DuelOnlyMana { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    public int UnitPlayOrUnitAbilityOnlyMana { get; init; }

    [JsonNumberHandling(JsonNumberHandling.Strict)]
    public int Power { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    public int SpellOnlyPower { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    public int EquipmentOnlyPower { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    public int UnitOrEquipmentPlayOnlyPower { get; init; }

    // Debit history travels with an immutable payment result. A discarded
    // quote cannot change it; ordinary resource gains preserve the value.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    public long PaidPowerThisTurn { get; init; }

    [JsonNumberHandling(JsonNumberHandling.Strict)]
    public IReadOnlyDictionary<string, int> PowerByTrait { get; init; }

    [JsonIgnore]
    public int TotalPower => PowerByTrait is not null
        && (long)Power + PowerByTrait.Values.Sum(value => (long)value) is >= 0 and <= int.MaxValue
            ? (int)((long)Power + PowerByTrait.Values.Sum(value => (long)value)) : -1;

    // TotalPower remains ordinary spendable power. A payment purpose selects
    // eligible restricted power; all stored power shares the representation limit.
    [JsonIgnore]
    public int TotalStoredPower => PowerByTrait is not null
        && (long)Power + PowerByTrait.Values.Sum(value => (long)value) + SpellOnlyPower + EquipmentOnlyPower + UnitOrEquipmentPlayOnlyPower is >= 0 and <= int.MaxValue
            ? (int)((long)Power + PowerByTrait.Values.Sum(value => (long)value) + SpellOnlyPower + EquipmentOnlyPower + UnitOrEquipmentPlayOnlyPower) : -1;

    [JsonIgnore]
    public int TotalStoredMana => (long)Mana + SpellOnlyMana + DuelOnlyMana + UnitPlayOrUnitAbilityOnlyMana is >= 0 and <= int.MaxValue
        ? (int)((long)Mana + SpellOnlyMana + DuelOnlyMana + UnitPlayOrUnitAbilityOnlyMana) : -1;

    [JsonIgnore]
    public bool HasSupportedAmounts => PowerByTrait is not null && PaidPowerThisTurn >= 0 && Mana >= 0 && SpellOnlyMana >= 0 && DuelOnlyMana >= 0 && UnitPlayOrUnitAbilityOnlyMana >= 0 && Power >= 0
        && SpellOnlyPower >= 0 && EquipmentOnlyPower >= 0 && UnitOrEquipmentPlayOnlyPower >= 0
        && (long)Mana + SpellOnlyMana + DuelOnlyMana + UnitPlayOrUnitAbilityOnlyMana <= int.MaxValue
        && PowerByTrait.Values.All(value => value >= 0)
        && (long)Power + PowerByTrait.Values.Sum(value => (long)value) + SpellOnlyPower + EquipmentOnlyPower + UnitOrEquipmentPlayOnlyPower <= int.MaxValue;

    // Pool equality describes current resource balances. Turn history is
    // serialized and authenticated separately; spending and then gaining the
    // same resources leaves equal balances, but a different authoritative hash.
    public bool Equals(RunePool? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return other is not null
            && Mana == other.Mana
            && SpellOnlyMana == other.SpellOnlyMana
            && DuelOnlyMana == other.DuelOnlyMana
            && UnitPlayOrUnitAbilityOnlyMana == other.UnitPlayOrUnitAbilityOnlyMana
            && Power == other.Power
            && SpellOnlyPower == other.SpellOnlyPower
            && EquipmentOnlyPower == other.EquipmentOnlyPower
            && UnitOrEquipmentPlayOnlyPower == other.UnitOrEquipmentPlayOnlyPower
            && PowerByTrait.Count == other.PowerByTrait.Count
            && PowerByTrait.All(entry =>
                other.PowerByTrait.TryGetValue(entry.Key, out var otherValue)
                && entry.Value == otherValue);
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Mana);
        hash.Add(SpellOnlyMana);
        hash.Add(DuelOnlyMana);
        hash.Add(UnitPlayOrUnitAbilityOnlyMana);
        hash.Add(Power);
        hash.Add(SpellOnlyPower);
        hash.Add(EquipmentOnlyPower);
        hash.Add(UnitOrEquipmentPlayOnlyPower);
        foreach (var entry in PowerByTrait.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            hash.Add(entry.Key);
            hash.Add(entry.Value);
        }

        return hash.ToHashCode();
    }

    private static IReadOnlyDictionary<string, int> NormalizePowerByTrait(
        IReadOnlyDictionary<string, int>? powerByTrait)
    {
        if (powerByTrait is not null && (powerByTrait.Values.Any(value => value < 0)
            || powerByTrait.Values.Sum(value => (long)value) > int.MaxValue))
            return powerByTrait.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        var normalized = (powerByTrait ?? EmptyPowerByTrait)
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Key) && entry.Value > 0)
            .GroupBy(entry => RuneTrait.Normalize(entry.Key), StringComparer.Ordinal)
            .Where(group => !string.IsNullOrWhiteSpace(group.Key))
            .ToDictionary(
                group => group.Key,
                group => group.Sum(entry => Math.Max(0, entry.Value)),
                StringComparer.Ordinal);

        return normalized.Count == 0
            ? EmptyPowerByTrait
            : normalized;
    }
}

public static class RuneTrait
{
    public const string Red = "red";
    public const string Green = "green";
    public const string Blue = "blue";
    public const string Yellow = "yellow";
    public const string Orange = "orange";
    public const string Purple = "purple";

    // Official metadata uses both names for cards with no domain. Neutral
    // cards neither require a legend's domain nor use a sealed domain slot.
    internal static bool IsNeutral(string? trait) => Normalize(trait) is "colorless" or "neutral";

    private static readonly IReadOnlyDictionary<string, string> Aliases =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["red"] = Red,
            ["红"] = Red,
            ["红色"] = Red,
            ["green"] = Green,
            ["绿"] = Green,
            ["绿色"] = Green,
            ["blue"] = Blue,
            ["蓝"] = Blue,
            ["蓝色"] = Blue,
            ["yellow"] = Yellow,
            ["黄"] = Yellow,
            ["黄色"] = Yellow,
            ["orange"] = Orange,
            ["橙"] = Orange,
            ["橙色"] = Orange,
            ["purple"] = Purple,
            ["紫"] = Purple,
            ["紫色"] = Purple
        };

    public static string Normalize(string? trait)
    {
        if (string.IsNullOrWhiteSpace(trait))
        {
            return string.Empty;
        }

        var normalized = trait.Trim();
        return Aliases.TryGetValue(normalized, out var alias)
            ? alias
            : normalized.ToLowerInvariant();
    }
}

public sealed record PlayerZones(
    IReadOnlyList<string> MainDeck,
    IReadOnlyList<string> RuneDeck,
    IReadOnlyList<string> Hand,
    IReadOnlyList<string> Base,
    IReadOnlyList<string> Battlefields,
    IReadOnlyList<string> Graveyard,
    IReadOnlyList<string> Banished,
    IReadOnlyList<string> LegendZone,
    IReadOnlyList<string> ChampionZone)
{
    public static PlayerZones Empty { get; } = new([], [], [], [], [], [], [], [], []);
}

public sealed record ObjectLocationState(
    string PlayerId,
    string Zone,
    string? BattlefieldObjectId = null)
{
    public static ObjectLocationState Normalize(ObjectLocationState location)
    {
        return new ObjectLocationState(
            string.IsNullOrWhiteSpace(location.PlayerId) ? string.Empty : location.PlayerId.Trim(),
            string.IsNullOrWhiteSpace(location.Zone) ? string.Empty : location.Zone.Trim(),
            string.IsNullOrWhiteSpace(location.BattlefieldObjectId) ? null : location.BattlefieldObjectId.Trim());
    }
}

public sealed record BattlefieldState(
    string BattlefieldObjectId,
    string ZonePlayerId,
    string? CardNo,
    string? ControllerId,
    string Status,
    bool Contested,
    IReadOnlyList<string> OccupantObjectIds,
    IReadOnlyList<string> OccupantControllerIds,
    IReadOnlyList<string> StandbyObjectIds,
    int FaceDownStandbyCount);

public sealed record CleanupTaskState(
    string TaskId,
    string Kind,
    string Reason,
    string? PlayerId = null,
    string? ObjectId = null,
    string? BattlefieldObjectId = null);

public sealed record BattlefieldTaskState(
    string TaskId,
    string Kind,
    string Status,
    string Reason,
    string BattlefieldObjectId,
    IReadOnlyList<string> ParticipantControllerIds,
    IReadOnlyList<string> ParticipantObjectIds,
    string? ActingPlayerId,
    IReadOnlyList<string> StackItemIds);

public sealed record BattlefieldResolutionState(
    string ResolutionId,
    long Tick,
    string Kind,
    string Reason,
    string BattlefieldObjectId,
    string? PlayerId,
    string? PreviousControllerId,
    string? ControllerId,
    string? SourceObjectId,
    IReadOnlyList<string> ParticipantObjectIds,
    IReadOnlyList<string> RelatedEventKinds)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ObjectBinding>? PublicObjectBindings { get; init; }
}

public sealed record BattleResolutionState(
    string ResolutionId,
    long Tick,
    string Kind,
    string Reason,
    string BattlefieldId,
    string? AttackingPlayerId,
    string? DefendingPlayerId,
    string? WinnerPlayerId,
    IReadOnlyList<string> AttackerObjectIds,
    IReadOnlyList<string> DefenderObjectIds,
    IReadOnlyList<string> SurvivingAttackerObjectIds,
    IReadOnlyList<string> SurvivingDefenderObjectIds,
    IReadOnlyList<string> DestroyedObjectIds,
    IReadOnlyList<string> RelatedEventKinds)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ObjectBinding>? PublicObjectBindings { get; init; }
}

public sealed record PendingTaskQueueState(
    bool HasTasks,
    bool IsBlocking,
    string Phase,
    string? ActiveTaskId,
    IReadOnlyList<CleanupTaskState> Tasks);

public sealed record TurnWindowState(
    string State,
    bool IsSpellDuel,
    bool IsClosed,
    bool HasStack,
    string? ActingPlayerId);

public sealed record SpellDuelState(
    bool IsActive,
    bool IsClosed,
    string? SpellDuelId,
    string? BattlefieldObjectId,
    string? FocusPlayerId,
    IReadOnlyList<string> PassedFocusPlayerIds,
    IReadOnlyList<string> StackItemIds,
    IReadOnlyList<string> StackControllerIds);

public sealed record BattleState(
    bool IsActive,
    string? BattleId,
    string? BattlefieldObjectId,
    IReadOnlyList<string> AttackerObjectIds,
    IReadOnlyList<string> DefenderObjectIds,
    IReadOnlyDictionary<string, string> ParticipantControllerIds);

internal sealed record BattleDamageAssignmentLedger(
    string BattleId,
    string BattlefieldId,
    IReadOnlyList<CombatDamageAssignmentDto> Assignments);

internal static class BattleLifecycleIds
{
    public static string? SpellDuelIdForBattlefield(string? battlefieldObjectId)
    {
        return string.IsNullOrWhiteSpace(battlefieldObjectId)
            ? null
            : $"spell-duel:{battlefieldObjectId}";
    }

    public static string? BattleIdForBattlefield(string? battlefieldObjectId)
    {
        return string.IsNullOrWhiteSpace(battlefieldObjectId)
            ? null
            : $"battle:{battlefieldObjectId}";
    }
}

public static class ContinuousEffectLayers
{
    public const string PowerModifier = "POWER_MODIFIER";
    public const string RuleText = "RULE_TEXT";
    public const string StaticAura = "STATIC_AURA";
}

public sealed record ContinuousEffectState(
    string EffectId,
    string Scope,
    string Layer,
    string Duration,
    string? TargetObjectId = null,
    string? SourceObjectId = null,
    int PowerDelta = 0,
    int BasePower = 0,
    int EffectivePower = 0,
    string EffectKind = "",
    string? SourceCardNo = null,
    string SourcePath = "",
    bool IsLayerEngineFoundationOnly = false,
    IReadOnlyList<string>? DeferredLayerEngineResiduals = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? RequestedPowerDelta = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? AppliedPowerDelta = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? MinimumPower = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? ResultingPower = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? AppliedOrder = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Condition = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Lifecycle = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? ParticipantObjectIds = null,
    int Sequence = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? SourceDependencyObjectIds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? TargetDependencyObjectIds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? ParticipantDependencyObjectIds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? SourceOrder = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? SnapshotMight = null);

public sealed record PowerModifierLedgerEntry
{
    [JsonConstructor]
    public PowerModifierLedgerEntry(
        string? effectId = null,
        string? effectKind = null,
        string? duration = null,
        string? targetObjectId = null,
        string? sourceObjectId = null,
        string? sourceCardNo = null,
        int powerDelta = 0,
        int basePower = 0,
        int effectivePower = 0,
        string? sourcePath = null,
        int requestedPowerDelta = int.MinValue,
        int minimumPower = 0,
        int resultingPower = int.MinValue,
        int? appliedOrder = null,
        int? snapshotMight = null)
    {
        EffectId = NormalizeText(effectId);
        EffectKind = NormalizeText(effectKind);
        Duration = string.IsNullOrWhiteSpace(duration) ? "UNTIL_END_OF_TURN" : duration.Trim();
        TargetObjectId = NormalizeOptionalText(targetObjectId);
        SourceObjectId = NormalizeOptionalText(sourceObjectId);
        SourceCardNo = NormalizeOptionalText(sourceCardNo);
        PowerDelta = powerDelta;
        BasePower = basePower;
        EffectivePower = effectivePower;
        SourcePath = string.IsNullOrWhiteSpace(sourcePath) ? "CoreRuleEngine.ApplyPowerModifier" : sourcePath.Trim();
        RequestedPowerDelta = requestedPowerDelta == int.MinValue ? powerDelta : requestedPowerDelta;
        MinimumPower = Math.Max(0, minimumPower);
        ResultingPower = resultingPower == int.MinValue ? effectivePower : resultingPower;
        AppliedOrder = appliedOrder is > 0 ? appliedOrder.Value : null;
        SnapshotMight = snapshotMight;
    }

    public string EffectId { get; init; }

    public string EffectKind { get; init; }

    public string Duration { get; init; }

    public string? TargetObjectId { get; init; }

    public string? SourceObjectId { get; init; }

    public string? SourceCardNo { get; init; }

    public int PowerDelta { get; init; }

    public int BasePower { get; init; }

    public int EffectivePower { get; init; }

    public string SourcePath { get; init; }

    public int RequestedPowerDelta { get; init; }

    public int MinimumPower { get; init; }

    public int ResultingPower { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AppliedOrder { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SnapshotMight { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ChosenNegativeMightContext? ChosenNegativeMight { get; init; }

    private static string NormalizeText(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
    }

    private static string? NormalizeOptionalText(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}

public sealed record SpellExecutionState(string EffectKind, IReadOnlyList<string> TargetObjectIds, IReadOnlyDictionary<string, long> TargetGenerations, IReadOnlyList<string>? MovementDestinations = null, string Destination = "",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MovementDeclarationPlayerId = null);

public sealed record CeasedTargetedPowerSource(ObjectBinding Source, string CardNo, long FaceRevision,
    long AcquiredTick, string TokenFactoryCardNo, long DepartedTick);

public sealed record TargetedPowerAbilityGrant(ObjectBinding Source, long FaceRevision,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TokenFactoryCardNo = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RuleTextInstanceBinding? Origin { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CeasedTargetedPowerSource? CeasedSource { get; init; }
}

public sealed record TargetedPowerAbilityContext(string AbilityId, string SourceObjectId, long SourceGeneration,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? LastKnownSourceEmpowered = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long AcquiredTick { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long SourceFaceRevision { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceTokenFactoryCardNo { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CeasedTargetedPowerSource? CeasedSource { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TargetedPowerAbilityGrant? Grant { get; init; }
}

public sealed record PendingPaymentState
{
    [JsonConstructor]
    public PendingPaymentState(
        string? paymentId = null,
        string? paymentWindow = null,
        string? playerId = null,
        int manaCost = 0,
        int powerCost = 0,
        IReadOnlyDictionary<string, int>? powerCostByTrait = null,
        IReadOnlyList<string>? legalPaymentChoiceIds = null,
        string? reason = null,
        IReadOnlyList<string>? paymentResourceActionIds = null)
    {
        PaymentId = Normalize(paymentId);
        PaymentWindow = Normalize(paymentWindow);
        PlayerId = Normalize(playerId);
        ManaCost = Math.Max(0, manaCost);
        PowerCost = Math.Max(0, powerCost);
        PowerCostByTrait = PaymentCostRules.NormalizePowerCostByTrait(
            powerCostByTrait ?? new Dictionary<string, int>(StringComparer.Ordinal));
        LegalPaymentChoiceIds = NormalizeList(legalPaymentChoiceIds);
        Reason = Normalize(reason);
        PaymentResourceActionIds = NormalizeList(paymentResourceActionIds);
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ResolvingStackItemId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ExperienceCost { get; init; }

    public string PaymentId { get; init; }

    public string PaymentWindow { get; init; }

    public string PlayerId { get; init; }

    public int ManaCost { get; init; }

    public int PowerCost { get; init; }

    public IReadOnlyDictionary<string, int> PowerCostByTrait { get; init; }

    public IReadOnlyList<string> LegalPaymentChoiceIds { get; init; }

    public string Reason { get; init; }

    public IReadOnlyList<string> PaymentResourceActionIds { get; init; }

    internal Dictionary<string, object?> CostView()
    {
        var view = new Dictionary<string, object?> { ["mana"] = ManaCost, ["power"] = PowerCost, ["powerByTrait"] = PowerCostByTrait };
        if (ExperienceCost > 0) view["experience"] = ExperienceCost;
        return view;
    }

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

public sealed record PendingCardChoiceState
{
    [JsonConstructor]
    public PendingCardChoiceState(
        string? choiceId = null,
        string? choiceWindow = null,
        string? playerId = null,
        int requiredCount = 0,
        int maxCount = 0,
        IReadOnlyList<string>? legalObjectIds = null,
        IReadOnlyList<string>? contextObjectIds = null,
        string? reason = null,
        string? sourceObjectId = null,
        string? effectKind = null)
    {
        ChoiceId = Normalize(choiceId);
        ChoiceWindow = Normalize(choiceWindow);
        PlayerId = Normalize(playerId);
        RequiredCount = Math.Max(0, requiredCount);
        MaxCount = Math.Max(RequiredCount, maxCount);
        LegalObjectIds = NormalizeList(legalObjectIds);
        ContextObjectIds = NormalizeList(contextObjectIds);
        Reason = Normalize(reason);
        SourceObjectId = Normalize(sourceObjectId);
        EffectKind = Normalize(effectKind);
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ResolvingStackItemId { get; init; }


    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DeckChoiceContext? DeckContext { get; init; }
    public RevealedHandChoiceContext? HandContext { get; init; }

    public string ChoiceId { get; init; }

    public string ChoiceWindow { get; init; }

    public string PlayerId { get; init; }

    public int RequiredCount { get; init; }

    public int MaxCount { get; init; }

    public IReadOnlyList<string> LegalObjectIds { get; init; }

    public IReadOnlyList<string> ContextObjectIds { get; init; }

    public string Reason { get; init; }

    public string SourceObjectId { get; init; }

    public string EffectKind { get; init; }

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

public interface IMatchSession
{
    string RoomId { get; }
    string Status => MatchStatuses.Empty;
    string Mode => "friend";
    int? DraftPackCount => null;
    bool AllowSpectators => true;
    bool HasPassword => false;
    long EventSequence => 0;
    DateTimeOffset CreatedAtUtc => DateTimeOffset.UtcNow;
    IReadOnlyList<string> Players => [];
    string OpeningRule => OpeningRules.Standard;
    bool RewindAllowed => false;
    string? MatchMode => null;
    bool IsUnfinished => true;

    PlayerSessionDto EnsurePlayer(string playerId);

    ValueTask<PlayerSessionDto> EnsurePlayerAsync(string playerId, CancellationToken cancellationToken);

    MatchmakingQueueResult? MatchmakingResultFor(string playerId, bool unclaimedOnly = false) => null;
    ValueTask MarkMatchmakingSeatEnteredAsync(string playerId, CancellationToken cancellationToken = default) =>
        ValueTask.CompletedTask;

    PlayerSessionDto ReconnectPlayer(string playerId, string reconnectToken);

    ValueTask<PlayerSessionDto> ReconnectPlayerAsync(
        string playerId,
        string reconnectToken,
        CancellationToken cancellationToken);

    SnapshotDto SnapshotFor(string playerId);

    RewindTargetListDto ReadRewindTargets(string playerId);

    long? TickForSeatedPlayer(string playerId);
    ValueTask RenamePlayerAsync(string oldPlayerId, string newPlayerId, CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;
    ValueTask<(long EventSequence, ActionPromptDto Prompt)?> CaptureIssuePromptAsync(
        string playerId, CancellationToken cancellationToken) =>
        ValueTask.FromResult<(long, ActionPromptDto)?>(TickForSeatedPlayer(playerId) is null
            ? null : (EventSequence, PromptFor(playerId)));

    long? TickForPublicPingTarget(string targetId);

    ActionPromptDto PromptFor(string playerId);

    ActionPromptDto WithWindowPreference(ActionPromptDto prompt) => prompt;

    ValueTask<EventHistoryPageDto> ReadEventHistoryAsync(string playerId, long afterStep, int limit,
        CancellationToken cancellationToken);

    ValueTask<PlayCostQuoteDto> PreviewPlayCardAsync(string playerId, PlayCostPreviewRequestDto request, CancellationToken cancellationToken);

    ValueTask<ResolutionResult> SeedScenarioAsync(
        string playerId,
        string clientIntentId,
        string scenarioId,
        JsonElement? rawCommand,
        CancellationToken cancellationToken);

    ValueTask<ResolutionResult> ReadyAsync(
        string playerId,
        string clientIntentId,
        JsonElement? rawCommand,
        CancellationToken cancellationToken);

    ValueTask<ResolutionResult> SubmitDeckAsync(
        string playerId,
        string clientIntentId,
        SubmitDeckCommand command,
        JsonElement? rawCommand,
        CancellationToken cancellationToken);

    ValueTask<ResolutionResult> SubmitAsync(
        string playerId,
        string clientIntentId,
        GameCommand command,
        JsonElement? rawCommand,
        CancellationToken cancellationToken);
}

public interface IMatchSessionRegistry
{
    int ActiveCount => 0;
    ValueTask<bool> IsClosedRoomAsync(string roomId, CancellationToken cancellationToken) => ValueTask.FromResult(false);
    IEnumerable<MatchSession> LiveMatches() => [];
    IEnumerable<MatchSession> LobbySessions() => LiveMatches();
    MatchSession? FindLobbyRoom(string roomId) => null;
    IEnumerable<MatchSession> LiveMatchmakingClocks() => [];
    ValueTask<IReadOnlyList<AdminMatchState>> ListAdminMatchesAsync(CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<AdminMatchState>>([]);
    ValueTask<string?> FindActiveRoomForPlayerAsync(string playerId, CancellationToken cancellationToken) => ValueTask.FromResult<string?>(null);
    MatchmakingQueueResult? FindActiveMatchmaking(string playerId, string? mode = null, bool unclaimedOnly = false) => null;
    ValueTask<MatchmakingQueueResult?> FindActiveMatchmakingForReconnectAsync(
        string playerId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(FindActiveMatchmaking(playerId, unclaimedOnly: true));
    ValueTask RenamePlayerAsync(string oldPlayerId, string newPlayerId, CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;
    MatchSessionOptions PlayerRoomDefaults => MatchSessionOptions.Default with { RewindAllowed = true };

    ValueTask<IMatchSession> GetOrCreatePlayerRoomAsync(string roomId, CancellationToken cancellationToken) =>
        GetOrCreateAsync(roomId, cancellationToken);

    async ValueTask<(IMatchSession Session, PlayerSessionDto Player)> CreatePlayerRoomAsync(
        string roomId, string playerId, MatchSessionOptions? options, CancellationToken cancellationToken,
        RoomPassword? password = null)
    {
        if (password is not null) throw new NotSupportedException("This registry does not support room passwords.");
        var session = options is null
            ? await GetOrCreatePlayerRoomAsync(roomId, cancellationToken).ConfigureAwait(false)
            : await GetOrCreateAsync(roomId, options, cancellationToken).ConfigureAwait(false);
        return (session, await session.EnsurePlayerAsync(playerId, cancellationToken).ConfigureAwait(false));
    }

    ValueTask<RoomPreviewDto> PreviewRoomAsync(string roomId, string playerId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This registry does not support room previews.");

    internal static MatchSessionException RoomNotFound() =>
        new(ErrorCodes.MatchNotFound, "找不到房间，请核对房间号。");

    ValueTask<RoomJoinApproval?> PrepareRoomJoinAsync(string roomId, string playerId, string? password,
        CancellationToken cancellationToken) => ValueTask.FromResult<RoomJoinApproval?>(null);

    ValueTask VerifySpectatorPasswordAsync(IMatchSession room, string viewerId, string? password,
        CancellationToken cancellationToken) => throw new NotSupportedException();

    async ValueTask<(IMatchSession Session, PlayerSessionDto Player)> JoinPlayerRoomAsync(
        string roomId, string playerId, CancellationToken cancellationToken, RoomJoinApproval? approval = null,
        bool identityVerified = false)
    {
        var session = await FindAsync(roomId, cancellationToken).ConfigureAwait(false)
            ?? throw RoomNotFound();
        return await JoinExistingAsync(session, playerId, cancellationToken, approval, identityVerified).ConfigureAwait(false);
    }

    internal static void RequireJoinMode(string mode, bool seated)
    {
        // MATCHED clients use JoinRoom to enter their assigned seats. Never admit a new player here.
        if (mode is MatchModes.Quick or MatchModes.Ranked && !seated)
            throw RoomNotFound();
        if (mode == MatchModes.Tournament)
            throw new MatchSessionException(ErrorCodes.PhaseNotAllowed, "请从赛事页面领取席位。");
    }

    internal static async ValueTask<(IMatchSession Session, PlayerSessionDto Player)> JoinExistingAsync(
        IMatchSession session, string playerId, CancellationToken cancellationToken, RoomJoinApproval? approval, bool identityVerified)
    {
        RequireJoinMode(session.Mode, session.TickForSeatedPlayer(playerId) is not null);
        if (session is MatchSession match)
            return (match, await match.JoinSeatAsync(playerId, approval, identityVerified, cancellationToken).ConfigureAwait(false));
        return (session, await session.EnsurePlayerAsync(playerId, cancellationToken).ConfigureAwait(false));
    }

    ValueTask<PairedRoom> CreateQuickPairAsync(string roomId, string firstPlayer, string secondPlayer,
        IReadOnlyDictionary<string, MatchmakingDeckDto>? decks, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("This registry does not support paired room creation.");

    ValueTask<PairedRoom> CreatePairAsync(string roomId, MatchSessionOptions options, string firstPlayer,
        string secondPlayer, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("This registry does not support paired room creation.");

    ValueTask<IMatchSession> OpenTournamentPairAsync(string roomId, MatchSessionOptions options,
        string firstPlayer, string secondPlayer, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("This registry does not support tournament rooms.");

    ValueTask<IMatchSession?> FindAsync(string roomId, CancellationToken cancellationToken);
    ValueTask<int> ReleasePersistedRoomIdsAsync(CancellationToken cancellationToken) => ValueTask.FromResult(0);
    ValueTask<int> EvictExpiredFinishedSessionsAsync(CancellationToken cancellationToken) => ValueTask.FromResult(0);
    AccountOperations AccountOperations { get; }
    RoomOperations RoomOperations { get; }

    async ValueTask<IMatchSession> RequirePlayerRoomAsync(string roomId, string playerId, CancellationToken cancellationToken) =>
        await FindAsync(roomId, cancellationToken).ConfigureAwait(false)
            ?? throw new MatchSessionException(ErrorCodes.MatchNotFound, "找不到房间。");

    async ValueTask<(IMatchSession Session, PlayerSessionDto Player)> ReconnectAsync(
        string roomId, string playerId, string reconnectToken, CancellationToken cancellationToken,
        Func<IMatchSession, CancellationToken, ValueTask>? beforeRotation = null)
    {
        var session = await RequirePlayerRoomAsync(roomId, playerId, cancellationToken).ConfigureAwait(false);
        return (session, await ReconnectLiveSessionAsync(session, playerId, reconnectToken, cancellationToken, beforeRotation)
            .ConfigureAwait(false));
    }

    internal static async ValueTask<PlayerSessionDto> ReconnectLiveSessionAsync(IMatchSession session,
        string playerId, string reconnectToken, CancellationToken cancellationToken,
        Func<IMatchSession, CancellationToken, ValueTask>? beforeRotation)
    {
        if (session is MatchSession match)
            return await match.ReconnectPlayerAsync(playerId, reconnectToken, cancellationToken, beforeRotation).ConfigureAwait(false);
        if (beforeRotation is not null) await beforeRotation(session, cancellationToken).ConfigureAwait(false);
        return await session.ReconnectPlayerAsync(playerId, reconnectToken, cancellationToken).ConfigureAwait(false);
    }

    ValueTask<IMatchSession> GetOrCreateAsync(string roomId, CancellationToken cancellationToken);

    ValueTask<IMatchSession> GetOrCreateAsync(string roomId, MatchSessionOptions creationOptions,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException("This registry does not support room-specific rule configuration.");

    ValueTask<DevelopmentMatchRemoval> RemoveDevelopmentMatchAsync(string roomId, PlayerConnections connections,
        Func<CancellationToken, ValueTask<bool>> delete, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This registry does not support development match removal.");

    ValueTask<DevelopmentMatchRemoval> CloseUnfinishedRoomAsync(string roomId,
        Func<CancellationToken, ValueTask<bool>> delete, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This registry does not support closing unfinished rooms.");

    ValueTask<IMatchSession> CreateDevelopmentResumeAsync(string roomId, MatchState state,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException("This registry does not support development match resumes.");

    ValueTask<IMatchSession> CreateDevelopmentResumeAsync(string roomId, MatchState state,
        Func<CancellationToken, ValueTask<MatchClockDto?>>? beforeCreate, CancellationToken cancellationToken) =>
        CreateDevelopmentResumeAsync(roomId, state, cancellationToken);
}

public static class RoomCapacity
{
    public const string BusyMessage = "服务器繁忙，当前对局已满，请稍后再试";
}

public sealed record AdminMatchState(string RoomId,string Mode,IReadOnlyList<string> Players,string Status,DateTimeOffset CreatedAtUtc,long EventSequence);

public sealed record PairedRoom(IMatchSession Session, PlayerSessionDto First, PlayerSessionDto Second);

public sealed class PairedSeatWriteException(Exception innerException)
    : Exception("双人房间入座失败。", innerException);

public enum DevelopmentMatchRemoval
{
    NotFound,
    InUse,
    Removed
}

public sealed record MatchSessionOptions(
    bool AllowLegacyReadyWithoutDeck = true,
    OfficialDeckFormat DeckFormat = OfficialDeckFormat.CoreRules)
{
    public static MatchSessionOptions Default { get; } = new();

    internal string EffectiveMode => Mode ?? (DeckFormat == OfficialDeckFormat.Sealed ? MatchModes.Sealed : MatchModes.Friend);

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RewindAllowed { get; init; }

    // Old state hashes include the serialized options. Keep an absent flag absent on recovery.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AllowSpectators { get; init; }

    [JsonIgnore]
    public bool EffectiveAllowSpectators => AllowSpectators ?? true;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OpeningRule { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Mode { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? RankedPlayerIds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? PrivatePlayerIds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? TournamentId { get; init; }

    // Seat registration and replay install these same private lists.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, MatchmakingDeckDto>? MatchmakingDecks { get; init; }

    public static MatchSessionOptions ForRanked(string firstPlayer, string secondPlayer) =>
        ForOpeningRule(OpeningRules.Standard) with
        {
            Mode = MatchModes.Ranked,
            RankedPlayerIds = [firstPlayer, secondPlayer]
        };

    public static MatchSessionOptions ForOpeningRule(string openingRule)
    {
        if (!OpeningRules.IsValid(openingRule)) throw new ArgumentException("未知的开局规则。");
        return new(false, OfficialDeckFormat.ChinaStandard20260724)
        {
            OpeningRule = openingRule == OpeningRules.Standard ? null : openingRule,
            HideSubmittedDeckIdentities = openingRule != OpeningRules.Standard
        };
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HideSubmittedDeckIdentities { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SealedSetCode { get; init; }

    // Rooms created before versioning omit this field, including in their state hash.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SealedConfigurationVersion { get; init; }

    internal SealedSetConfiguration? SealedConfiguration => SealedSetCatalog.ForVersion(SealedConfigurationVersion ?? 1);

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int SealedBestOf { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TwoPlayerDraftVersion { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? DraftSets { get; init; }

    // Enough to invite somebody to the same table again. Decks, pools and seats stay with the old room.
    [JsonIgnore]
    public InviteOptionsDto InviteSettings => new(OpeningRule ?? OpeningRules.Standard, MatchBestOf, EffectiveAllowSpectators,
        DeckFormat == OfficialDeckFormat.Sealed ? MatchFormats.Sealed : MatchFormats.Constructed, SealedSetCode, SealedPacks,
        TwoPlayerDraftVersion is not null, SealedSetCode is null ? DraftSets : null);

    [JsonIgnore]
    public int? DraftPackCount => TwoPlayerDraftVersion is null ? null : PassDraft.Rounds * PassDraft.Seats;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ConstructedBestOf { get; init; }

    [JsonIgnore]
    public int MatchBestOf => DeckFormat == OfficialDeckFormat.Sealed ? SealedBestOf
        : ConstructedBestOf == 0 ? 1 : ConstructedBestOf;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<SealedPackChoiceDto>? SealedPacks { get; init; }

    // Development sealed-room restarts can keep the exact generated pools while
    // the new room gets a fresh opening seed for its series and play order.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, SealedPoolGeneration>? SealedPoolOverridesByPlayer { get; init; }

    public static MatchSessionOptions ForSealed(string setCode, int bestOf = 1) =>
        ForSealed(setCode, null, bestOf, false);

    public static MatchSessionOptions ForSealed(IReadOnlyList<SealedPackChoiceDto> packs, int bestOf = 1)
    {
        ArgumentNullException.ThrowIfNull(packs);
        return ForSealed(null, packs, bestOf, false);
    }

    // Creation and accepted rematches must validate the same version and ordered pack mix.
    public static MatchSessionOptions ForSealed(string? setCode, IReadOnlyList<SealedPackChoiceDto>? packs,
        int bestOf, bool twoPlayerDraft, IReadOnlyList<string>? draftSets = null,
        IReadOnlyDictionary<string, SealedPoolGeneration>? poolOverrides = null)
    {
        if (draftSets is not null && (!twoPlayerDraft || !string.IsNullOrWhiteSpace(setCode)))
            throw new ArgumentException("轮抽请选择单一系列或按顺序指定四包。");
        if (twoPlayerDraft && draftSets is null)
            draftSets = Enumerable.Repeat(setCode ?? "", PassDraft.Rounds).ToArray();
        var options = new MatchSessionOptions(false, OfficialDeckFormat.Sealed)
        {
            HideSubmittedDeckIdentities = true,
            SealedSetCode = string.IsNullOrWhiteSpace(setCode) ? null : setCode.Trim().ToUpperInvariant(),
            SealedPacks = packs?.Select(pack => pack is null ? null! : pack with
            {
                SetCode = (pack.SetCode ?? string.Empty).Trim().ToUpperInvariant()
            }).ToImmutableArray(),
            SealedBestOf = bestOf,
            SealedConfigurationVersion = poolOverrides?.Values.FirstOrDefault()?.ConfigurationVersion ?? SealedSetCatalog.Version,
            SealedPoolOverridesByPlayer = poolOverrides,
            TwoPlayerDraftVersion = twoPlayerDraft ? PassDraft.Version : null,
            DraftSets = draftSets?.Select(code => (code ?? "").Trim().ToUpperInvariant()).ToImmutableArray()
        };
        SealedRoomPools.RequireOptions(options);
        return options;
    }

    public static MatchSessionOptions ForConstructedSeries(string openingRule = OpeningRules.Standard)
        => ForOpeningRule(openingRule) with { ConstructedBestOf = 3, HideSubmittedDeckIdentities = true };

    public bool Equals(MatchSessionOptions? other) => other is not null
        && AllowLegacyReadyWithoutDeck == other.AllowLegacyReadyWithoutDeck
        && DeckFormat == other.DeckFormat
        && RewindAllowed == other.RewindAllowed
        && EffectiveAllowSpectators == other.EffectiveAllowSpectators
        && HideSubmittedDeckIdentities == other.HideSubmittedDeckIdentities
        && OpeningRule == other.OpeningRule
        && Mode == other.Mode
        && (RankedPlayerIds ?? []).SequenceEqual(other.RankedPlayerIds ?? [], StringComparer.Ordinal)
        && (PrivatePlayerIds ?? []).SequenceEqual(other.PrivatePlayerIds ?? [], StringComparer.Ordinal)
        && TournamentId == other.TournamentId
        && (ReferenceEquals(MatchmakingDecks, other.MatchmakingDecks)
            || MatchStateHasher.HashValue(MatchmakingDecks) == MatchStateHasher.HashValue(other.MatchmakingDecks))
        && SealedSetCode == other.SealedSetCode
        && SealedConfigurationVersion == other.SealedConfigurationVersion
        && SealedBestOf == other.SealedBestOf
        && TwoPlayerDraftVersion == other.TwoPlayerDraftVersion
        && (DraftSets ?? []).SequenceEqual(other.DraftSets ?? [])
        && ConstructedBestOf == other.ConstructedBestOf
        && (SealedPacks ?? []).SequenceEqual(other.SealedPacks ?? [])
        && (ReferenceEquals(SealedPoolOverridesByPlayer, other.SealedPoolOverridesByPlayer)
            || MatchStateHasher.HashValue(SealedPoolOverridesByPlayer) == MatchStateHasher.HashValue(other.SealedPoolOverridesByPlayer));

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(AllowLegacyReadyWithoutDeck);
        hash.Add(DeckFormat);
        hash.Add(RewindAllowed);
        hash.Add(EffectiveAllowSpectators);
        hash.Add(HideSubmittedDeckIdentities);
        hash.Add(OpeningRule, StringComparer.Ordinal);
        hash.Add(Mode, StringComparer.Ordinal);
        foreach (var player in RankedPlayerIds ?? []) hash.Add(player, StringComparer.Ordinal);
        foreach (var player in PrivatePlayerIds ?? []) hash.Add(player, StringComparer.Ordinal);
        hash.Add(TournamentId);
        if (MatchmakingDecks is not null) hash.Add(MatchStateHasher.HashValue(MatchmakingDecks), StringComparer.Ordinal);
        hash.Add(SealedSetCode, StringComparer.Ordinal);
        hash.Add(SealedConfigurationVersion);
        hash.Add(SealedBestOf);
        hash.Add(TwoPlayerDraftVersion, StringComparer.Ordinal);
        foreach (var set in DraftSets ?? []) hash.Add(set, StringComparer.Ordinal);
        hash.Add(ConstructedBestOf);
        foreach (var pack in SealedPacks ?? []) hash.Add(pack);
        hash.Add(MatchStateHasher.HashValue(SealedPoolOverridesByPlayer), StringComparer.Ordinal);
        return hash.ToHashCode();
    }
}

public sealed class InMemoryMatchSessionRegistry : IMatchSessionRegistry
{
    // A test registry can reproduce a deal without putting the seed in client options or changing recovery.
    internal Func<long>? PairOpeningSeed { private get; init; }

    private readonly RoomPasswordChecks passwordChecks;
    private readonly IRuleEngine ruleEngine;
    private readonly IMatchJournal journal;
    private readonly IMatchRecoveryStore recoveryStore;
    private readonly IMatchPlayerStore playerStore;
    private readonly MatchSessionOptions sessionOptions;
    private readonly TimeProvider? timeProvider;
    private readonly Action<string, long?, string>? logRecoveryFailure;
    private readonly Func<bool>? canCreateSession;
    private readonly IMatchResultStore? matchResultStore;
    private readonly Func<string, bool>? isRoomInUse;
    private readonly TimeSpan finishedSessionRetention;
    private readonly ConcurrentDictionary<string, IMatchSession> sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, MatchSession> matchmakingClocks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> removedRooms = new(StringComparer.Ordinal);
    // Registry callers can operate directly. Serialize storage for each room and keep
    // the capacity check and publication of a new room atomic across rooms.
    private readonly RoomOperations storageOperations = new();
    private readonly CancellationToken applicationStopping;
    private readonly object capacityGate = new();
    private readonly Dictionary<string, DateTimeOffset> finishedSessionOfflineSince = new(StringComparer.Ordinal);
    private int pendingRooms;
    public AccountOperations AccountOperations { get; } = new();
    public RoomOperations RoomOperations { get; } = new();

    public int ActiveCount
    {
        get
        {
            lock (capacityGate)
                return pendingRooms + sessions.Values.Count(session => session.Status != MatchStatuses.Finished);
        }
    }

    public async ValueTask<bool> IsClosedRoomAsync(string roomId, CancellationToken cancellationToken)
    {
        var canonicalRoomId = RoomIdentifiers.Canonicalize(roomId);
        cancellationToken.ThrowIfCancellationRequested();
        if (removedRooms.ContainsKey(canonicalRoomId)) return true;
        return await recoveryStore.IsRemovedAsync(canonicalRoomId, cancellationToken).ConfigureAwait(false);
    }

    // Finished rooms remain cached for reads and retries. Keep them out of the worker's index.
    public IEnumerable<MatchSession> LiveMatches()
    {
        foreach (var (_, session) in sessions)
            if (session is MatchSession { Status: MatchStatuses.InProgress } live)
                yield return live;
    }

    // The match clock only needs started games. The lobby also needs drafting, preparation and sideboarding.
    public IEnumerable<MatchSession> LobbySessions()
    {
        foreach (var (_, session) in sessions)
            if (session is MatchSession { Status: MatchStatuses.Seating or MatchStatuses.InProgress } room)
                yield return room;
    }

    // A listing is only a hint. Look up the currently published session without loading a save.
    public MatchSession? FindLobbyRoom(string roomId) =>
        sessions.GetValueOrDefault(RoomIdentifiers.Canonicalize(roomId)) as MatchSession;

    public IEnumerable<MatchSession> LiveMatchmakingClocks()
    {
        foreach (var (roomId, session) in matchmakingClocks)
        {
            if (!session.IsUnfinished || session is { Mode: MatchModes.Quick, Status: MatchStatuses.InProgress })
                matchmakingClocks.TryRemove(roomId, out _);
            else if (session.Status is MatchStatuses.Seating or MatchStatuses.InProgress)
                yield return session;
        }
    }

    private void PublishSession(string roomId, IMatchSession session)
    {
        var canonicalRoomId = RoomIdentifiers.Canonicalize(roomId);
        sessions[canonicalRoomId] = session;
        lock (capacityGate) finishedSessionOfflineSince.Remove(canonicalRoomId);
        if (session is MatchSession { Mode: MatchModes.Quick or MatchModes.Ranked, IsUnfinished: true } match)
            matchmakingClocks[canonicalRoomId] = match;
    }

    public async ValueTask RenamePlayerAsync(string oldPlayerId, string newPlayerId, CancellationToken cancellationToken)
    {
        foreach (var session in sessions.Values.Where(session =>
            session.Status == MatchStatuses.Finished))
            await session.RenamePlayerAsync(oldPlayerId, newPlayerId, cancellationToken).ConfigureAwait(false);
    }

    public ValueTask<string?> FindActiveRoomForPlayerAsync(string playerId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        playerId = PlayerIdentityService.NormalizeHandle(playerId);
        return ValueTask.FromResult(sessions.Values.FirstOrDefault(session =>
            session.IsUnfinished && session.Players.Contains(playerId, StringComparer.Ordinal))?.RoomId);
    }

    public MatchmakingQueueResult? FindActiveMatchmaking(string playerId, string? mode = null,
        bool unclaimedOnly = false)
    {
        return sessions.Values
            .Where(session => session.IsUnfinished && session.MatchMode is MatchModes.Quick or MatchModes.Ranked
                && (mode is null || session.MatchMode == mode))
            .OrderByDescending(session => session.CreatedAtUtc)
            .Select(session => session.MatchmakingResultFor(playerId, unclaimedOnly))
            .FirstOrDefault(result => result is not null);
    }

    public async ValueTask<MatchmakingQueueResult?> FindActiveMatchmakingForReconnectAsync(
        string playerId, CancellationToken cancellationToken)
    {
        foreach (var session in sessions.Values.OfType<MatchSession>()
            .Where(session => (session.MatchMode is MatchModes.Quick or MatchModes.Ranked)
                && session.CanReplayMatchmakingSeat(playerId))
            .OrderByDescending(session => session.CreatedAtUtc))
        {
            using var operation = await storageOperations.BeginAsync(
                cancellationToken, RoomIdentifiers.Canonicalize(session.RoomId)).ConfigureAwait(false);
            if (sessions.GetValueOrDefault(session.RoomId) == session
                && await session.ReplayMatchmakingSeatAsync(playerId, cancellationToken).ConfigureAwait(false) is { } match)
                return match;
        }

        foreach (var roomId in await recoveryStore.ListUnenteredMatchmakingRoomsAsync(playerId, cancellationToken)
            .ConfigureAwait(false))
        {
            var canonicalRoomId = RoomIdentifiers.Canonicalize(roomId);
            using var operation = await BeginRecoveryAccessAsync(cancellationToken, canonicalRoomId).ConfigureAwait(false);
            var existing = sessions.GetValueOrDefault(canonicalRoomId) ?? sessions.GetValueOrDefault(roomId);
            if (existing is MatchSession live)
            {
                if ((live.MatchMode is MatchModes.Quick or MatchModes.Ranked) && live.CanReplayMatchmakingSeat(playerId)
                    && !await IsClosedRoomAsync(canonicalRoomId, cancellationToken).ConfigureAwait(false)
                    && await live.ReplayMatchmakingSeatAsync(playerId, cancellationToken).ConfigureAwait(false) is { } liveMatch)
                    return liveMatch;
                continue;
            }

            // Loading metadata checks the durable closure in the same query. A room can
            // close between listing candidates and acquiring its storage lock.
            MatchRecoveryFrame? recovery;
            try
            {
                recovery = await LoadNewRoomRecoveryAsync(roomId, canonicalRoomId, cancellationToken).ConfigureAwait(false);
            }
            catch (MatchSessionException exception) when (exception.Code == ErrorCodes.MatchNotFound)
            {
                continue;
            }
            if (recovery?.AuthoritativeState is not { Seats.Count: 2, Status: not MatchStatuses.Finished } state
                || state.SessionOptions?.Mode is not (MatchModes.Quick or MatchModes.Ranked)
                || !state.Seats.ContainsKey(playerId) || recovery.MatchmakingSeatsEntered.Contains(playerId, StringComparer.Ordinal))
                continue;

            MatchSession restored;
            try
            {
                restored = await operation.RecoverAsync(token =>
                    CreateSessionAsync(roomId, sessionOptions, recovery, token).AsTask()).ConfigureAwait(false);
            }
            catch (MatchSessionException exception) when (exception.Code == ErrorCodes.RecoveryInconsistent)
            {
                // The recovery path reports the invalid journal. Let the account still enter the lobby.
                continue;
            }

            var match = await restored.ReplayMatchmakingSeatAsync(playerId, cancellationToken).ConfigureAwait(false);
            if (match is null) continue;
            lock (capacityGate) PublishSession(roomId, restored);
            return match;
        }

        return null;
    }

    public ValueTask<IReadOnlyList<AdminMatchState>> ListAdminMatchesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<IReadOnlyList<AdminMatchState>>(sessions.Values
            .Where(session => session.IsUnfinished)
            .Select(session => new AdminMatchState(session.RoomId, session.Mode, session.Players,
                session.Status, session.CreatedAtUtc, session.EventSequence))
            .OrderByDescending(room => room.CreatedAtUtc).ToArray());
    }

    public InMemoryMatchSessionRegistry(IRuleEngine ruleEngine, IMatchJournal journal)
        : this(ruleEngine, journal, NoopMatchRecoveryStore.Instance, NoopMatchPlayerStore.Instance)
    {
    }

    public InMemoryMatchSessionRegistry(
        IRuleEngine ruleEngine,
        IMatchJournal journal,
        IMatchRecoveryStore recoveryStore)
        : this(ruleEngine, journal, recoveryStore, NoopMatchPlayerStore.Instance)
    {
    }

    public InMemoryMatchSessionRegistry(
        IRuleEngine ruleEngine,
        IMatchJournal journal,
        IMatchRecoveryStore recoveryStore,
        IMatchPlayerStore playerStore)
        : this(ruleEngine, journal, recoveryStore, playerStore, MatchSessionOptions.Default)
    {
    }

    public InMemoryMatchSessionRegistry(
        IRuleEngine ruleEngine,
        IMatchJournal journal,
        IMatchRecoveryStore recoveryStore,
        IMatchPlayerStore playerStore,
        MatchSessionOptions sessionOptions,
        Action<string, long?, string>? logRecoveryFailure = null,
        TimeProvider? timeProvider = null,
        Func<bool>? canCreateSession = null,
        IMatchResultStore? matchResultStore = null,
        Func<string, bool>? isRoomInUse = null,
        TimeSpan? finishedSessionRetention = null,
        CancellationToken applicationStopping = default)
    {
        this.applicationStopping = applicationStopping;
        this.timeProvider = timeProvider;
        passwordChecks = new(timeProvider ?? TimeProvider.System);
        this.ruleEngine = ruleEngine;
        this.journal = journal;
        this.recoveryStore = recoveryStore;
        this.playerStore = playerStore;
        this.sessionOptions = sessionOptions ?? MatchSessionOptions.Default;
        this.logRecoveryFailure = logRecoveryFailure;
        this.canCreateSession = canCreateSession;
        this.matchResultStore = matchResultStore;
        this.isRoomInUse = isRoomInUse;
        this.finishedSessionRetention = finishedSessionRetention ?? TimeSpan.FromMinutes(10);
        if (this.finishedSessionRetention < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(finishedSessionRetention));
    }

    public async ValueTask<IMatchSession?> FindAsync(string roomId, CancellationToken cancellationToken)
    {
        var canonicalRoomId = RoomIdentifiers.Canonicalize(roomId);
        using var operation = await storageOperations.BeginAsync(cancellationToken, canonicalRoomId).ConfigureAwait(false);
        return sessions.GetValueOrDefault(canonicalRoomId) ?? sessions.GetValueOrDefault(roomId);
    }

    public async ValueTask<int> ReleasePersistedRoomIdsAsync(CancellationToken cancellationToken)
    {
        // Keep local-only closures. A durable marker also blocks recovery after restart.
        if (removedRooms.IsEmpty) return 0;
        var persisted = await recoveryStore.ListRemovedRoomsAsync(removedRooms.Keys.ToArray(), cancellationToken)
            .ConfigureAwait(false);
        var released = 0;
        foreach (var roomId in persisted)
            if (removedRooms.TryRemove(roomId, out _)) released++;
        return released;
    }

    public async ValueTask<int> EvictExpiredFinishedSessionsAsync(CancellationToken cancellationToken)
    {
        if (!recoveryStore.SupportsFinishedSessionEviction || matchResultStore is null || isRoomInUse is null)
            return 0;

        var evicted = 0;
        foreach (var (roomId, candidate) in sessions.ToArray())
        {
            if (candidate is not MatchSession session || session.Status != MatchStatuses.Finished)
            {
                ForgetFinishedSessionAge(roomId);
                continue;
            }

            using var operation = await storageOperations.BeginAsync(cancellationToken, roomId).ConfigureAwait(false);
            if (!ReferenceEquals(sessions.GetValueOrDefault(roomId), session)) continue;
            if (session.Status != MatchStatuses.Finished || isRoomInUse(roomId)
                || await matchResultStore.GetMatchResultAsync(roomId, cancellationToken).ConfigureAwait(false) is null)
            {
                ForgetFinishedSessionAge(roomId);
                continue;
            }

            var now = (timeProvider ?? TimeProvider.System).GetUtcNow();
            var expired = false;
            lock (capacityGate)
            {
                if (!sessions.TryGetValue(roomId, out var current) || !ReferenceEquals(current, session)) continue;
                if (!finishedSessionOfflineSince.TryGetValue(roomId, out var offlineSince))
                {
                    finishedSessionOfflineSince[roomId] = now;
                    expired = finishedSessionRetention == TimeSpan.Zero;
                }
                else
                {
                    expired = now - offlineSince >= finishedSessionRetention;
                }
            }
            if (!expired) continue;

            if (await session.EvictFinishedSessionAsync(async token =>
            {
                if (isRoomInUse(roomId)
                    || await matchResultStore.GetMatchResultAsync(roomId, token).ConfigureAwait(false) is null)
                    return false;
                lock (capacityGate)
                {
                    if (!sessions.TryGetValue(roomId, out var current) || !ReferenceEquals(current, session)
                        || isRoomInUse(roomId))
                        return false;
                    sessions.TryRemove(roomId, out _);
                    matchmakingClocks.TryRemove(roomId, out _);
                    finishedSessionOfflineSince.Remove(roomId);
                    return true;
                }
            }, cancellationToken).ConfigureAwait(false))
                evicted++;
        }
        return evicted;
    }

    private void ForgetFinishedSessionAge(string roomId)
    {
        lock (capacityGate) finishedSessionOfflineSince.Remove(roomId);
    }

    public async ValueTask<IMatchSession> RequirePlayerRoomAsync(
        string roomId, string playerId, CancellationToken cancellationToken)
    {
        var canonicalRoomId = RoomIdentifiers.Canonicalize(roomId);
        using var operation = await BeginRecoveryAccessAsync(cancellationToken, canonicalRoomId).ConfigureAwait(false);
        if (sessions.TryGetValue(canonicalRoomId, out var session)
            || sessions.TryGetValue(roomId, out session))
        {
            if (session.TickForSeatedPlayer(playerId) is null)
                throw new MatchSessionException(ErrorCodes.PlayerNotInRoom, "玩家不在房间中。");
            return session;
        }

        session = await operation.RecoverAsync(async token =>
        {
            var recovery = await LoadPlayerRecoveryAsync(roomId, playerId, token).ConfigureAwait(false);
            return await CreateSessionAsync(roomId, sessionOptions, recovery, token).ConfigureAwait(false);
        }).ConfigureAwait(false);
        lock (capacityGate) PublishSession(roomId, session);
        return session;
    }

    public async ValueTask<(IMatchSession Session, PlayerSessionDto Player)> ReconnectAsync(
        string roomId, string playerId, string reconnectToken, CancellationToken cancellationToken,
        Func<IMatchSession, CancellationToken, ValueTask>? beforeRotation = null)
    {
        var canonicalRoomId = RoomIdentifiers.Canonicalize(roomId);
        using var operation = await BeginRecoveryAccessAsync(cancellationToken, canonicalRoomId).ConfigureAwait(false);
        if (sessions.TryGetValue(canonicalRoomId, out var live)
            || sessions.TryGetValue(roomId, out live))
            return (live, await IMatchSessionRegistry.ReconnectLiveSessionAsync(
                live, playerId, reconnectToken, cancellationToken, beforeRotation).ConfigureAwait(false));

        var session = await operation.RecoverAsync(async token =>
        {
            var recovery = await LoadPlayerRecoveryAsync(roomId, playerId, token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(reconnectToken)
                || !await playerStore.HasReconnectTokenHashAsync(roomId, playerId, ReconnectTokenHasher.Hash(reconnectToken),
                    token).ConfigureAwait(false))
                throw new MatchSessionException(ErrorCodes.InvalidReconnectToken, "重连令牌无效。");

            return await CreateSessionAsync(roomId, sessionOptions, recovery, token).ConfigureAwait(false);
        }).ConfigureAwait(false);
        if (beforeRotation is not null) await beforeRotation(session, cancellationToken).ConfigureAwait(false);
        var seat = await session.RotateVerifiedReconnectTokenAsync(playerId, cancellationToken).ConfigureAwait(false);
        lock (capacityGate) PublishSession(roomId, session);
        return (session, seat);
    }

    private async ValueTask<MatchRecoveryFrame> LoadPlayerRecoveryAsync(
        string roomId, string playerId, CancellationToken cancellationToken)
    {
        var recovery = removedRooms.ContainsKey(RoomIdentifiers.Canonicalize(roomId)) ? null
            : await recoveryStore.LoadForPlayerAsync(roomId, cancellationToken).ConfigureAwait(false);
        if (recovery is null)
            throw new MatchSessionException(ErrorCodes.MatchNotFound, "找不到房间。");
        var seats = recovery.RecoverySeats ?? recovery.AuthoritativeState?.Seats;
        if (seats is not null && !seats.ContainsKey(playerId))
            throw new MatchSessionException(ErrorCodes.PlayerNotInRoom, "玩家不在房间中。");
        return recovery;
    }

    public MatchSessionOptions PlayerRoomDefaults => sessionOptions with { RewindAllowed = true };

    public ValueTask<IMatchSession> GetOrCreatePlayerRoomAsync(string roomId, CancellationToken cancellationToken) =>
        GetOrCreateCoreAsync(roomId, PlayerRoomDefaults, false, cancellationToken);

    public async ValueTask<(IMatchSession Session, PlayerSessionDto Player)> CreatePlayerRoomAsync(
        string roomId, string playerId, MatchSessionOptions? options, CancellationToken cancellationToken,
        RoomPassword? password = null)
    {
        roomId = RoomIdentifiers.Canonicalize(roomId);
        var creationOptions = options ?? PlayerRoomDefaults;
        RequireRoomOptions(creationOptions);
        using var operation = await storageOperations.BeginAsync(cancellationToken, roomId).ConfigureAwait(false);
        if (sessions.ContainsKey(roomId)
            || await LoadNewRoomRecoveryAsync(roomId, roomId, cancellationToken).ConfigureAwait(false) is not null)
            throw new MatchSessionException(ErrorCodes.InvalidPayload, "新房间编号已被使用。");

        ReserveRoomCapacity();
        try
        {
            var session = new MatchSession(roomId, ruleEngine, journal, playerStore, creationOptions, timeProvider);
            var player = await session.SeatHostAsync(playerId, password, cancellationToken).ConfigureAwait(false);
            lock (capacityGate)
            {
                PublishSession(roomId, session);
                pendingRooms--;
            }
            return (session, player);
        }
        catch
        {
            lock (capacityGate) pendingRooms--;
            throw;
        }
    }

    // The hub has verified the connection's identity. Check the password before taking transition locks.
    public async ValueTask<RoomJoinApproval?> PrepareRoomJoinAsync(string roomId, string playerId, string? password,
        CancellationToken cancellationToken)
    {
        roomId = RoomIdentifiers.Canonicalize(roomId);
        RoomPassword? required;
        if (sessions.TryGetValue(roomId, out var live))
        {
            if (live is not MatchSession { HasPassword: true } match) return null;
            required = match.PasswordForNewSeat(playerId);
        }
        else
        {
            var (_, stored) = await playerStore.ReadRoomMetadataAsync(roomId, cancellationToken).ConfigureAwait(false);
            required = stored?.ForNewSeat(playerId);
        }
        if (required is null) return null;
        await passwordChecks.VerifyAsync(required, playerId, password, cancellationToken).ConfigureAwait(false);
        return new(roomId, playerId, required);
    }

    // The subscription owner checks identity, room eligibility and spectator permissions separately.
    public ValueTask VerifySpectatorPasswordAsync(IMatchSession room, string viewerId, string? password,
        CancellationToken cancellationToken)
    {
        if (!sessions.TryGetValue(room.RoomId, out var live) || !ReferenceEquals(live, room) || live is not MatchSession match)
            throw IMatchSessionRegistry.RoomNotFound();
        return match.PasswordLock is { } required
            ? passwordChecks.VerifyAsync(required, viewerId, password, cancellationToken) : ValueTask.CompletedTask;
    }

    public async ValueTask<(IMatchSession Session, PlayerSessionDto Player)> JoinPlayerRoomAsync(
        string roomId, string playerId, CancellationToken cancellationToken, RoomJoinApproval? approval = null,
        bool identityVerified = false)
    {
        roomId = RoomIdentifiers.Canonicalize(roomId);
        using var operation = await BeginRecoveryAccessAsync(cancellationToken, roomId).ConfigureAwait(false);
        if (sessions.TryGetValue(roomId, out var live))
            return await IMatchSessionRegistry.JoinExistingAsync(live, playerId, cancellationToken, approval, identityVerified)
                .ConfigureAwait(false);

        var session = await operation.RecoverAsync(async token =>
        {
            var recovery = await RequireRoomRecoveryAsync(roomId, token).ConfigureAwait(false);
            if (recovery.AuthoritativeState is { } state)
            {
                var options = state.SessionOptions ?? MatchSessionOptions.Default;
                IMatchSessionRegistry.RequireJoinMode(options.EffectiveMode, state.Seats.ContainsKey(playerId));
                // A visitor cannot take a full room's seat. Do not hold its lock replaying the game for them.
                if (!state.Seats.ContainsKey(MatchSession.RequireRosterMember(options, playerId)))
                    MatchSession.RequireSeatCapacity(state.Seats.Count);
            }
            return await CreateSessionAsync(roomId, sessionOptions, recovery, token).ConfigureAwait(false);
        }, restored => identityVerified && restored.Mode != MatchModes.Tournament
            && restored.TickForSeatedPlayer(playerId) is not null).ConfigureAwait(false);
        var joined = await IMatchSessionRegistry.JoinExistingAsync(session, playerId, cancellationToken, approval, identityVerified)
            .ConfigureAwait(false);
        lock (capacityGate) PublishSession(roomId, session);
        return joined;
    }

    private async ValueTask<MatchRecoveryFrame> RequireRoomRecoveryAsync(string roomId, CancellationToken cancellationToken) =>
        await LoadNewRoomRecoveryAsync(roomId, roomId, cancellationToken).ConfigureAwait(false)
            ?? throw IMatchSessionRegistry.RoomNotFound();

    public async ValueTask<RoomPreviewDto> PreviewRoomAsync(string roomId, string playerId, CancellationToken cancellationToken)
    {
        roomId = RoomIdentifiers.Canonicalize(roomId);
        using var operation = await storageOperations.BeginAsync(cancellationToken, roomId).ConfigureAwait(false);
        if (sessions.TryGetValue(roomId, out var live))
        {
            if (live.Mode == MatchModes.Tournament && live.TickForSeatedPlayer(playerId) is not null)
                return new(roomId, MatchModes.Tournament, 0) { AllowSpectators = live.AllowSpectators };
            if (live is not MatchSession match || match.ReadLobbyRoom(out _) is not { } row)
                throw IMatchSessionRegistry.RoomNotFound();
            return row with { CanJoin = match.CanJoinFromLobby(playerId) };
        }

        // Preview must not install a recovered session, rotate tokens or deal sealed pools.
        var recovery = await RequireRoomRecoveryAsync(roomId, cancellationToken).ConfigureAwait(false);
        if (recovery.RoomId != roomId || recovery.AuthoritativeState is not { } state)
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, "这场对局暂时无法恢复。");
        var options = state.SessionOptions ?? MatchSessionOptions.Default;
        var tournament = options.EffectiveMode == MatchModes.Tournament && state.Seats.ContainsKey(playerId);
        if (!tournament && options.EffectiveMode is not (MatchModes.Friend or MatchModes.Sealed))
            throw IMatchSessionRegistry.RoomNotFound();
        if (!recovery.IsConsistent)
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, "这场对局暂时无法恢复。");
        if (tournament) return new(roomId, MatchModes.Tournament, 0) { AllowSpectators = options.EffectiveAllowSpectators };
        var metadata = await playerStore.ReadRoomMetadataAsync(roomId, cancellationToken).ConfigureAwait(false);
        var preview = MatchSession.DescribeRoom(state, options, metadata.CreatedAt, metadata.Lock is not null)
            ?? throw IMatchSessionRegistry.RoomNotFound();
        return preview with { CanJoin = MatchSession.CanJoinFromLobby(state, options, playerId) };
    }

    public ValueTask<PairedRoom> CreateQuickPairAsync(string roomId, string firstPlayer, string secondPlayer,
        IReadOnlyDictionary<string, MatchmakingDeckDto>? decks, CancellationToken cancellationToken)
    {
        RequireRoomOptions(sessionOptions);
        if ((sessionOptions.OpeningRule ?? OpeningRules.Standard) != OpeningRules.Standard || sessionOptions.RewindAllowed)
            throw new InvalidOperationException("快速匹配只支持关闭回退的标准开局房间。");
        return CreatePairAsync(roomId, sessionOptions with
        {
            Mode = MatchModes.Quick, PrivatePlayerIds = [firstPlayer, secondPlayer], MatchmakingDecks = decks
        }, firstPlayer, secondPlayer, cancellationToken);
    }

    public async ValueTask<PairedRoom> CreatePairAsync(string roomId, MatchSessionOptions options, string firstPlayer,
        string secondPlayer, CancellationToken cancellationToken)
    {
        roomId = RoomIdentifiers.Canonicalize(roomId);
        RequireRoomOptions(options);
        using var operation = await storageOperations.BeginAsync(cancellationToken, roomId).ConfigureAwait(false);
        if (sessions.ContainsKey(roomId)
            || await LoadPairRecoveryAsync(roomId, cancellationToken).ConfigureAwait(false) is not null)
            throw new MatchSessionException(ErrorCodes.InvalidPayload, "新房间编号已被使用。");
        return await CommitNewPairAsync(roomId, options, firstPlayer, secondPlayer, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<MatchRecoveryFrame?> LoadPairRecoveryAsync(string roomId, CancellationToken cancellationToken)
    {
        try
        {
            return await LoadNewRoomRecoveryAsync(roomId, roomId, cancellationToken).ConfigureAwait(false);
        }
        catch (MatchSessionException error) when (error.Code == ErrorCodes.MatchNotFound)
        {
            throw new MatchSessionException(ErrorCodes.InvalidPayload, "新房间编号已被使用。");
        }
    }

    public async ValueTask<IMatchSession> OpenTournamentPairAsync(string roomId, MatchSessionOptions options,
        string firstPlayer, string secondPlayer, CancellationToken cancellationToken)
    {
        if (options.Mode != MatchModes.Tournament || options.TournamentId is null)
            throw new ArgumentException("赛事房间需要比赛 ID。", nameof(options));
        roomId = RoomIdentifiers.Normalize(roomId);
        RequireRoomOptions(options);
        using var operation = await BeginRecoveryAccessAsync(cancellationToken, roomId).ConfigureAwait(false);
        if (sessions.TryGetValue(roomId, out var existing))
        {
            if (existing is not MatchSession live || !live.IsTournamentPair(options, firstPlayer, secondPlayer))
                throw new MatchSessionException(ErrorCodes.InvalidPayload, "新房间编号已被使用。");
            return existing;
        }
        if (await LoadPairRecoveryAsync(roomId, cancellationToken).ConfigureAwait(false) is { } recovery)
        {
            if (recovery.AuthoritativeState?.SessionOptions?.TournamentId != options.TournamentId)
                throw new MatchSessionException(ErrorCodes.InvalidPayload, "新房间编号已被使用。");
            var restored = await operation.RecoverAsync(async token =>
            {
                var match = await CreateSessionAsync(roomId, options, recovery, token).ConfigureAwait(false);
                if (!match.IsTournamentPair(options, firstPlayer, secondPlayer))
                    throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, "恢复的赛事房间与原对阵不一致。");
                return match;
            }).ConfigureAwait(false);
            lock (capacityGate) PublishSession(roomId, restored);
            return restored;
        }
        return (await CommitNewPairAsync(roomId, options, firstPlayer, secondPlayer, cancellationToken).ConfigureAwait(false)).Session;
    }

    private async ValueTask<PairedRoom> CommitNewPairAsync(string roomId, MatchSessionOptions options, string firstPlayer,
        string secondPlayer, CancellationToken cancellationToken)
    {
        // Reserve capacity before storage. The room becomes visible only after both seats commit.
        ReserveRoomCapacity();
        MatchSession? committed = null;
        try
        {
            var session = new MatchSession(roomId, ruleEngine, journal, playerStore, options, timeProvider,
                PairOpeningSeed?.Invoke());
            var (first, second) = await session.SeatNewPairAsync(firstPlayer, secondPlayer, cancellationToken).ConfigureAwait(false);
            committed = session;
            return new(session, first, second);
        }
        finally
        {
            lock (capacityGate)
            {
                pendingRooms--;
                if (committed is not null) PublishSession(roomId, committed);
            }
        }
    }

    public ValueTask<IMatchSession> GetOrCreateAsync(string roomId, CancellationToken cancellationToken) =>
        GetOrCreateCoreAsync(roomId, sessionOptions, false, cancellationToken);

    public ValueTask<IMatchSession> GetOrCreateAsync(string roomId, MatchSessionOptions creationOptions,
        CancellationToken cancellationToken) => GetOrCreateCoreAsync(roomId, creationOptions, true, cancellationToken);

    public ValueTask<DevelopmentMatchRemoval> RemoveDevelopmentMatchAsync(string roomId,
        PlayerConnections connections, Func<CancellationToken, ValueTask<bool>> delete,
        CancellationToken cancellationToken) =>
        RemoveRoomAsync(roomId, connections, delete, cancellationToken);

    public ValueTask<DevelopmentMatchRemoval> CloseUnfinishedRoomAsync(string roomId,
        Func<CancellationToken, ValueTask<bool>> delete, CancellationToken cancellationToken) =>
        RemoveRoomAsync(roomId, null, delete, cancellationToken);

    private async ValueTask<DevelopmentMatchRemoval> RemoveRoomAsync(string roomId,
        PlayerConnections? connections, Func<CancellationToken, ValueTask<bool>> delete,
        CancellationToken cancellationToken)
    {
        roomId = RoomIdentifiers.Canonicalize(roomId);
        using var operation = await storageOperations.BeginAsync(cancellationToken, roomId).ConfigureAwait(false);
        if (connections?.IsRoomInUse(roomId) == true) return DevelopmentMatchRemoval.InUse;

        var live = sessions.GetValueOrDefault(roomId) as MatchSession;
        async ValueTask<bool> DeleteAndDetachAsync(CancellationToken token)
        {
            if (live?.Status == MatchStatuses.Finished || !await delete(token).ConfigureAwait(false)) return false;
            DetachRemovedRoom(roomId);
            return true;
        }

        // Keep recovery out until deletion commits. The session lock drains writers
        // that already obtained this session and stops queued writers after deletion.
        var removed = live is not null
            ? await live.RemoveDevelopmentMatchAsync(DeleteAndDetachAsync, ConfirmRemovalAsync, cancellationToken)
                .ConfigureAwait(false)
            : await DeleteAndDetachAsync(cancellationToken).ConfigureAwait(false);
        return removed ? DevelopmentMatchRemoval.Removed : DevelopmentMatchRemoval.NotFound;
    }

    private async ValueTask<bool> ConfirmRemovalAsync(string roomId, CancellationToken cancellationToken)
    {
        roomId = RoomIdentifiers.Canonicalize(roomId);
        if (!await recoveryStore.ConfirmRemovalAsync(roomId, cancellationToken).ConfigureAwait(false)) return false;
        DetachRemovedRoom(roomId);
        return true;
    }

    private void DetachRemovedRoom(string roomId)
    {
        removedRooms.TryAdd(roomId, 0);
        sessions.TryRemove(roomId, out _);
        matchmakingClocks.TryRemove(roomId, out _);
    }

    public ValueTask<IMatchSession> CreateDevelopmentResumeAsync(string roomId, MatchState state,
        CancellationToken cancellationToken) =>
        CreateDevelopmentResumeAsync(roomId, state, null, cancellationToken);

    public async ValueTask<IMatchSession> CreateDevelopmentResumeAsync(string roomId, MatchState state,
        Func<CancellationToken, ValueTask<MatchClockDto?>>? beforeCreate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        roomId = RoomIdentifiers.Canonicalize(roomId);
        if (!string.Equals(roomId, state.RoomId, StringComparison.Ordinal))
            throw new ArgumentException("Development resume state must use the new room ID.", nameof(state));
        using var operation = await storageOperations.BeginAsync(cancellationToken, roomId).ConfigureAwait(false);
        if (sessions.ContainsKey(roomId) || await IsClosedRoomAsync(roomId, cancellationToken).ConfigureAwait(false))
            throw new MatchSessionException(ErrorCodes.InvalidPayload, "新房间编号已被使用。");
        ReserveRoomCapacity();
        try
        {
            var clock = beforeCreate is null ? null : await beforeCreate(cancellationToken).ConfigureAwait(false);
            var session = MatchSession.CreateDevelopmentResume(state, ruleEngine, journal, playerStore, timeProvider, clock);
            await session.RestoreRoomMetadataAsync(cancellationToken).ConfigureAwait(false);
            lock (capacityGate)
            {
                PublishSession(roomId, session);
                pendingRooms--;
            }
            return session;
        }
        catch
        {
            lock (capacityGate) pendingRooms--;
            throw;
        }
    }

    private async ValueTask<IMatchSession> GetOrCreateCoreAsync(string roomId, MatchSessionOptions creationOptions,
        bool explicitCreation, CancellationToken cancellationToken)
    {
        var requestedRoomId = roomId;
        var canonicalRoomId = RoomIdentifiers.Canonicalize(roomId);
        RequireRoomOptions(creationOptions);

        using var operation = await BeginRecoveryAccessAsync(cancellationToken, canonicalRoomId).ConfigureAwait(false);
        if (!sessions.TryGetValue(canonicalRoomId, out var session)
            && !sessions.TryGetValue(requestedRoomId, out session))
        {
            MatchRecoveryFrame? recovery = null;
            session = await operation.RecoverAsync(async token =>
            {
                recovery = await LoadNewRoomRecoveryAsync(requestedRoomId, canonicalRoomId, token).ConfigureAwait(false);
                var restored = await CreateSessionAsync(recovery is null ? canonicalRoomId : requestedRoomId,
                    creationOptions, recovery, token).ConfigureAwait(false);
                CheckExplicitRoomRules(restored, creationOptions, explicitCreation);
                return restored;
            }, _ => recovery is not null).ConfigureAwait(false);
            lock (capacityGate)
            {
                if (recovery is null && canCreateSession?.Invoke() == false)
                    throw new MatchSessionException(ErrorCodes.ServerBusy, RoomCapacity.BusyMessage);
                PublishSession(session.RoomId, session);
            }
        }

        CheckExplicitRoomRules(session, creationOptions, explicitCreation);
        return session;
    }

    private static void RequireRoomOptions(MatchSessionOptions creationOptions)
    {
        ArgumentNullException.ThrowIfNull(creationOptions);
        if (!Enum.IsDefined(creationOptions.DeckFormat))
            throw new ArgumentOutOfRangeException(paramName: null, message: "房间的卡组格式无效。");
        SealedRoomPools.RequireOptions(creationOptions);
        CityOpeningRules.RequireOptions(creationOptions);
        ConstructedSeriesDecks.RequireOptions(creationOptions);
    }

    private ValueTask<MatchRecoveryFrame?> LoadNewRoomRecoveryAsync(string roomId, string canonicalRoomId,
        CancellationToken cancellationToken)
    {
        if (removedRooms.ContainsKey(canonicalRoomId))
            throw new MatchSessionException(ErrorCodes.MatchNotFound, "找不到房间。");
        return recoveryStore.LoadAsync(roomId, cancellationToken);
    }

    private void ReserveRoomCapacity()
    {
        lock (capacityGate)
        {
            if (canCreateSession?.Invoke() == false)
                throw new MatchSessionException(ErrorCodes.ServerBusy, RoomCapacity.BusyMessage);
            pendingRooms++;
        }
    }

    private static void CheckExplicitRoomRules(IMatchSession session, MatchSessionOptions creationOptions, bool explicitCreation)
    {
        if (!explicitCreation) return;
        if (session.MatchMode != creationOptions.Mode)
            throw new MatchSessionException(ErrorCodes.InvalidPayload, "已创建对局的模式不可更改。");
        if (session.AllowSpectators != creationOptions.EffectiveAllowSpectators)
            throw new MatchSessionException(ErrorCodes.InvalidPayload, "已创建对局的观战设置不可更改。");
        if (session is MatchSession match && !match.MatchesDraftRules(creationOptions))
            throw new MatchSessionException(ErrorCodes.InvalidPayload, "已创建对局的轮抽设置不可更改。");
        if (session.OpeningRule != (creationOptions.OpeningRule ?? OpeningRules.Standard))
            throw new MatchSessionException(ErrorCodes.InvalidPayload, "已创建对局的开局规则不可更改。");
        if (session.RewindAllowed != creationOptions.RewindAllowed)
            throw new MatchSessionException(ErrorCodes.InvalidPayload, "已创建对局的回退规则不可更改。");
    }

    private async ValueTask<RecoveryAccess> BeginRecoveryAccessAsync(CancellationToken caller, string roomId) =>
        new(this, roomId, await storageOperations.BeginAsync(caller, roomId).ConfigureAwait(false), caller);

    // Keep the storage lock through publication, even when the connection stops waiting.
    private sealed class RecoveryAccess(InMemoryMatchSessionRegistry registry, string roomId, IDisposable operation, CancellationToken caller)
        : IDisposable
    {
        private bool detached;

        public async ValueTask<MatchSession> RecoverAsync(Func<CancellationToken, Task<MatchSession>> recover,
            Func<MatchSession, bool>? canPublish = null)
        {
            var stopping = registry.applicationStopping;
            if (!caller.CanBeCanceled) return await recover(stopping).ConfigureAwait(false);

            var pending = Task.Run(() => recover(stopping), stopping);
            try
            {
                var session = await pending.WaitAsync(caller).ConfigureAwait(false);
                caller.ThrowIfCancellationRequested();
                return session;
            }
            catch (OperationCanceledException) when (caller.IsCancellationRequested)
            {
                detached = true;
                _ = FinishAsync(pending, canPublish);
                throw;
            }
        }

        private async Task FinishAsync(Task<MatchSession> pending, Func<MatchSession, bool>? canPublish)
        {
            using (operation)
            {
                MatchSession session;
                try { session = await pending.ConfigureAwait(false); }
                catch (OperationCanceledException) when (registry.applicationStopping.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    registry.logRecoveryFailure?.Invoke(roomId, null, $"detached recovery failed ({ex.GetType().Name})");
                    return;
                }
                if (!registry.applicationStopping.IsCancellationRequested && (canPublish?.Invoke(session) ?? true))
                    lock (registry.capacityGate) registry.PublishSession(session.RoomId, session);
            }
        }

        public void Dispose()
        {
            if (!detached) operation.Dispose();
        }
    }

    private async ValueTask<MatchSession> CreateSessionAsync(string roomId, MatchSessionOptions creationOptions,
        MatchRecoveryFrame? recovery, CancellationToken cancellationToken)
    {
        if (recovery is null)
        {
            return new MatchSession(roomId, ruleEngine, journal, playerStore, creationOptions, timeProvider);
        }

        if (!string.Equals(recovery.RoomId, roomId, StringComparison.Ordinal))
        {
            logRecoveryFailure?.Invoke(roomId, recovery.LastEventSequence, "stored room ID differs from requested room ID");
            var canonicalRoomId = RoomIdentifiers.Canonicalize(roomId);
            throw new MatchSessionException(
                ErrorCodes.RecoveryInconsistent,
                $"match recovery returned room {recovery.RoomId} for requested room {canonicalRoomId}");
        }

        var initial = recovery.IsDevelopmentResume ? recovery.ReplayInitialState : null;
        var validationErrors = MatchRecoveryValidator.Validate(
            recovery.RoomId,
            recovery.LastEventSequence,
            recovery.Commands,
            recovery.Events,
            recovery.PlayerViews,
            recovery.AuthoritativeState,
            recovery.CurrentTick,
            recovery.SpectatorReplayFrame,
            initial?.Tick ?? 0, initial?.Seats, initial?.PendingRuleChoice);
        if (validationErrors.Count > 0)
        {
            logRecoveryFailure?.Invoke(roomId, recovery.LastEventSequence,
                RecoveryValidationDiagnostic(recovery, validationErrors));
            throw new MatchSessionException(
                ErrorCodes.RecoveryInconsistent,
                $"match recovery validation failed: {string.Join("; ", validationErrors)}");
        }

        if (!recovery.IsConsistent)
        {
            logRecoveryFailure?.Invoke(roomId, recovery.LastEventSequence,
                RecoveryValidationDiagnostic(recovery, recovery.ValidationErrors));
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent,
                $"match recovery is inconsistent: {string.Join("; ", recovery.ValidationErrors)}");
        }

        // Only a separate, durable result can corroborate a terminal checkpoint. A status flag alone
        // cannot authorize showing the other seat's cards. Between games the room still needs full replay.
        FinishedMatchHistory? history = null;
        if (recovery.AuthoritativeState is { Status: MatchStatuses.Finished } final
            && final.SessionOptions?.TournamentId is null // The bracket can still need this result after a restart.
            && RoomMatchSeries.Current(final) is null or { Phase: MatchSeriesPhase.Finished }
            && recovery.Events.LastOrDefault(e => e.Event.Kind is "MATCH_WON" or "MATCH_DRAWN") is { } terminal
            && matchResultStore is not null
            && await matchResultStore.GetMatchResultAsync(roomId, cancellationToken).ConfigureAwait(false) is { } saved)
        {
            MatchResultRecords.RequireSameFinalResult(saved,
                MatchResultRecords.FromFinishedState(final, saved.FinishedAtUtc, [terminal.Event]));
            history = new(() => RestoreRoomAsync(recovery, null, applicationStopping));
        }

        var restored = await RestoreRoomAsync(recovery, history, cancellationToken).ConfigureAwait(false);
        await restored.RestoreRoomMetadataAsync(cancellationToken).ConfigureAwait(false);
        return restored;
    }

    private async Task<MatchSession> RestoreRoomAsync(MatchRecoveryFrame recovery,
        FinishedMatchHistory? history, CancellationToken cancellationToken)
    {
        var roomId = recovery.RoomId;
        MatchSession? replayed = null;
        string? replayDiagnostic = null;
        var replayErrors = history is not null
            ? MatchActionLogReplayer.ValidateReplayInputs(recovery)
            : await MatchActionLogReplayer.ValidateRecoveryFrameAsync(
                recovery, ruleEngine, cancellationToken, session => replayed = session,
                diagnostic => replayDiagnostic = diagnostic).ConfigureAwait(false);
        if (replayErrors.Count > 0)
        {
            logRecoveryFailure?.Invoke(roomId, recovery.LastEventSequence, replayDiagnostic
                ?? $"action-log input validation failed ({replayErrors.Count} checks)");
            throw new MatchSessionException(
                ErrorCodes.RecoveryInconsistent,
                $"match recovery action-log audit failed: {string.Join("; ", replayErrors)}");
        }

        try
        {
            return MatchSession.Restore(recovery, ruleEngine, journal, playerStore, MatchSessionOptions.Default,
                replayed, timeProvider, history);
        }
        catch (MatchSessionException ex) when (ex.Code == ErrorCodes.RecoveryInconsistent)
        {
            logRecoveryFailure?.Invoke(roomId, recovery.LastEventSequence, "restored session position or rewind projection is inconsistent");
            throw;
        }
    }

    private static string RecoveryValidationDiagnostic(MatchRecoveryFrame recovery, IReadOnlyList<string> errors)
    {
        if (errors.Contains("stored match rule input identity/version is missing or differs from running inputs"))
            return "stored match rule input identity/version differs from running inputs";
        // Detailed validator messages can contain private card IDs and lists.
        if (recovery.AuthoritativeState?.RuleInputs is { } stored && stored != RuleInputIdentity.Current)
        {
            var current = RuleInputIdentity.Current;
            return $"rule input identity differs (stored {stored.IdentitySha256}, running {current.IdentitySha256}; "
                + $"implementation stored {stored.ImplementationSha256}, running {current.ImplementationSha256})";
        }
        if (errors.Contains(MatchRecoveryValidator.BattlefieldPermanentPlayHistoryMismatch))
            return MatchRecoveryValidator.BattlefieldPermanentPlayHistoryMismatch;

        return $"stored match frame validation failed ({errors.Count} checks)";
    }
}

public sealed class MatchSessionException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}
