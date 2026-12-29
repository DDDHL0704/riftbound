using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed record AttachedRuleTextState(ObjectBinding Unit, string CardNo, long Revision, long? CapturedTick, long? FaceRevision);
public sealed record RuleTextInstanceBinding(string CardNo, ObjectBinding Unit, ObjectBinding Equipment, long Revision, long? CapturedTick, long? FaceRevision,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool ArmamentGranted = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? ArmamentHostCardNo = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? ArmamentEquipmentFactory = null);
internal sealed record RuleTextInstance(string Id, string CardNo, RuleTextInstanceBinding? Origin = null);

// Enumerate printed text sets, never the host's materialized tags, temporary
// effects, or text granted by another armament (current core 477/719).
internal static class AttachedRuleTextRules
{
    internal static bool CopiesPrintedText(string? no) => OfficialArmamentCatalog.Find(no)?.CopiesHostPrintedRulesText == true;
    internal static string? Face(CardObjectState card) => card.CardNo ?? card.TokenFactoryCardNo;
    internal static bool Field(MatchState state, string id) => Field(state.PlayerZones, id);
    private static bool Field(IReadOnlyDictionary<string, PlayerZones> zones, string id) => zones.Values
        .Any(z => z.Base.Contains(id, StringComparer.Ordinal) || z.Battlefields.Contains(id, StringComparer.Ordinal));

    internal static bool Bound(MatchState state, CardObjectState gear)
        => Bound(state.PlayerZones, state.CardObjects, gear);

    private static bool Bound(IReadOnlyDictionary<string, PlayerZones> zones,
        IReadOnlyDictionary<string, CardObjectState> cards, CardObjectState gear)
        => gear.AttachedRuleText is { Unit: not null } copy && copy.Revision > 0 && copy.Revision == gear.AttachmentRevision
            && CopiesPrintedText(gear.CardNo)
            && gear.Tags.Contains(CardObjectTags.EquipmentCard) && Field(zones, gear.ObjectId)
            && gear.AttachedToObjectId == copy.Unit.ObjectId
            && cards.TryGetValue(copy.Unit.ObjectId, out var unit) && unit.ObjectGeneration == copy.Unit.Generation
            && (unit.Tags.Contains(CardObjectTags.UnitCard) || unit.Tags.Contains(CardObjectTags.EquipmentCard))
            && Field(zones, unit.ObjectId) && copy.CapturedTick is >= 0
            && CopyFaceTimeline.FaceAt(unit, copy.FaceRevision, copy.CapturedTick) == copy.CardNo && CopyCharacteristics.HasFace(copy.CardNo);

    internal static IEnumerable<RuleTextInstance> Copies(MatchState state, CardObjectState unit)
        => Copies(state.PlayerZones, state.CardObjects, unit);

    internal static IEnumerable<RuleTextInstance> Copies(IReadOnlyDictionary<string, PlayerZones> zones,
        IReadOnlyDictionary<string, CardObjectState> cards, CardObjectState unit)
    {
        if (unit.IsFaceDown
            || !unit.Tags.Contains(CardObjectTags.UnitCard) && !unit.Tags.Contains(CardObjectTags.EquipmentCard)
            || !Field(zones, unit.ObjectId)) yield break;
        foreach (var gear in cards.Values.Where(c => c.AttachedToObjectId == unit.ObjectId)
            .OrderBy(c => c.ObjectId, StringComparer.Ordinal))
        {
            if (!Bound(zones, cards, gear) || gear.IsFaceDown) continue;
            var copy = gear.AttachedRuleText!;
            var origin = new RuleTextInstanceBinding(copy.CardNo, copy.Unit, new(gear.ObjectId, gear.ObjectGeneration), copy.Revision, copy.CapturedTick, copy.FaceRevision);
            yield return new($"ATTACHED:{gear.ObjectId}:{gear.ObjectGeneration}:{copy.Revision}", copy.CardNo, origin);
        }
    }

    internal static IEnumerable<RuleTextInstance> Instances(MatchState state, CardObjectState unit)
        => Instances(state.PlayerZones, state.CardObjects, unit);

    internal static IEnumerable<RuleTextInstance> Instances(IReadOnlyDictionary<string, PlayerZones> zones,
        IReadOnlyDictionary<string, CardObjectState> cards, CardObjectState unit)
    {
        if (AttachmentUnitCopyRules.CurrentText(unit) is { } copied) yield return copied;
        else if (Face(unit) is { } no) yield return new($"PRINTED:{unit.ObjectId}:{unit.ObjectGeneration}", no);
        foreach (var copy in Copies(zones, cards, unit)) yield return copy;
    }

    // CN 479.1.b: a copied skill works beside the unit's own, so each of them gives its aura.
    internal static IEnumerable<StaticAuraSpec> StaticAuras(MatchState state,
        IReadOnlyDictionary<string, PlayerZones> zones, CardObjectState source)
        => ListedStaticAuras(state, zones, source).Select(item => item.Aura);

    // Keep the armament's identity so a grant that fills a missing keyword appears exactly once.
    internal static IEnumerable<(StaticAuraSpec Aura, string CardNo, string CopyId)> ListedStaticAuras(
        MatchState state, IReadOnlyDictionary<string, PlayerZones> zones, CardObjectState source)
    {
        if ((AttachmentUnitCopyRules.CurrentText(source)?.CardNo ?? Face(source)) is { } face)
            foreach (var aura in StaticAuraSpecRules.GetStaticAuras(face)) yield return (aura, face, "");
        foreach (var copy in Copies(zones, state.CardObjects, source))
            foreach (var aura in StaticAuraSpecRules.GetStaticAuras(copy.CardNo)) yield return (aura, copy.CardNo, ":" + copy.Id);
    }

    internal static IEnumerable<RuleTextInstance> ActivatedInstances(MatchState state, CardObjectState source,
        P4ActivatedAbilityDefinition ability)
    {
        if (ability.SourceScope == ActivatedAbilitySourceScopes.FriendlyLegend
            && source.ControllerId is { Length: > 0 } controllerId
            && state.PlayerZones.TryGetValue(controllerId, out var zones)
            && zones.LegendZone.Contains(source.ObjectId, StringComparer.Ordinal)
            && source.ControllerId == controllerId
            && (string.IsNullOrWhiteSpace(ability.RequiredControllerCardNoOnField)
                || state.CardObjects.Values.Any(candidate => candidate.ControllerId == controllerId
                    && candidate.CardNo == ability.RequiredControllerCardNoOnField
                    && Field(state.PlayerZones, candidate.ObjectId))))
        {
            yield return new($"GRANTED:{ability.AbilityId}:{source.ObjectId}:{source.ObjectGeneration}", ability.SourceCardNo);
        }

        // CN 479.1.b, 718.3: each copy of the current face offers its own activation.
        foreach (var instance in Instances(state, source).Where(i => P4ActivatedAbilityCatalog.IsActivationSourceCardNoForAbility(ability, i.CardNo)
            && (i.Origin is null || i.CardNo == source.CardNo || ability.SupportsCopiedRuleText || ability.SimpleEffect is not null)))
        {
            yield return instance;
        }
    }

    internal static bool SelectActivatedInstance(MatchState state, CardObjectState source, P4ActivatedAbilityDefinition ability,
        string? id, out RuleTextInstance instance)
    {
        instance = ActivatedInstances(state, source, ability).FirstOrDefault(i =>
            string.IsNullOrWhiteSpace(id) ? i.Origin is null : i.Id == id)!;
        return instance is not null;
    }

    internal static string[] PrintedKeywords(string no)
        => CardBehaviorRegistry.TryGetByCardNo(no, out var behavior)
            ? behavior.SourceUnitTags.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : P6TokenFactoryCatalog.TryGetByCardNo(no, out var token)
                ? token.CreateObject("definition", "P1", "P1").Tags.ToArray() : [];

    internal static bool ValidState(MatchState state, CardObjectState gear)
    {
        if (gear.AttachmentRevision < 0 || gear.AttachmentRevision > 0
            && !CopiesPrintedText(gear.CardNo) && !AttachmentUnitCopyRules.GrantsCopy(gear.CardNo)) return false;
        if (gear.AttachedRuleText is { } text) return text.CapturedTick <= state.Tick && Bound(state, gear);
        return !CopiesPrintedText(gear.CardNo) || gear.AttachedToObjectId is null || !Field(state, gear.ObjectId);
    }

    // A captured ability remains independent when the granting equipment leaves.
    // A new attachment/version cannot retroactively become its source.
    internal static bool ValidCaptured(MatchState state, RuleTextInstanceBinding? origin,
        string unitId, long generation, string cardNo)
    {
        if (origin is null) return true;
        if (origin.ArmamentGranted) return ArmamentUnitEventRules.ValidCaptured(state, origin, unitId, generation, cardNo);
        if (origin.ArmamentHostCardNo is not null || origin.ArmamentEquipmentFactory is not null) return false;
        if (origin.Unit is null || origin.Equipment is not { ObjectId.Length: > 0 } || origin.CardNo != cardNo
            || origin.Unit.ObjectId != unitId || origin.Unit.Generation != generation
            || generation < 0 || origin.Revision <= 0 || origin.Equipment.Generation < 0
            || origin.CapturedTick is not >= 0 || origin.CapturedTick > state.Tick || origin.FaceRevision is not >= 0
            || origin.Equipment.ObjectId == unitId || !CopyCharacteristics.HasFace(cardNo)) return false;
        string? gearFace;
        if (state.CardObjects.TryGetValue(origin.Equipment.ObjectId, out var gear))
        {
            if (origin.Equipment.Generation > gear.ObjectGeneration
                || origin.Equipment.Generation == gear.ObjectGeneration && origin.Revision > gear.AttachmentRevision) return false;
            gearFace = gear.CardNo;
        }
        else
        {
            // 186.1、383.2.c：映像离场后仅用同代离场记录核对授予文字时的牌面。
            if (state.Departure(origin.Equipment.ObjectId, origin.Equipment.Generation) is not { WasEquipment: true } departed
                || departed.DepartedTick < origin.CapturedTick) return false;
            gearFace = departed.FaceTransitions?.FirstOrDefault(t => t.Tick > origin.CapturedTick)?.FromCardNo ?? departed.CardNo;
        }
        if (!CopiesPrintedText(gearFace) && !AttachmentUnitCopyRules.GrantsCopy(gearFace)) return false;
        return !state.CardObjects.TryGetValue(unitId, out var unit) || generation < unit.ObjectGeneration
            || generation == unit.ObjectGeneration && CopyFaceTimeline.Valid(state, unit)
                && CopyFaceTimeline.FaceAt(unit, origin.FaceRevision, origin.CapturedTick) == cardNo;
    }
}
