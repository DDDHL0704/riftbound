using System.Text.Json.Serialization;

namespace Riftbound.Engine;

// CN 124, 178, 479.1–2. Copying a face and applying a type-changing effect
// are separate layers. Record the effective types before either changes.
public sealed record TurnTypeChange(string ObjectId, long Generation, int TurnNumber, long Tick, bool WasUnit, bool WasEquipment,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DepartedFace = null);

public sealed partial record MatchState
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<TurnTypeChange>? TypeChangesThisTurn { get; init; }

    internal bool ValidTypeHistory()
    {
        if (TypeChangesThisTurn is null) return true;
        long tick = 0;
        foreach (var change in TypeChangesThisTurn)
        {
            if (change is null || string.IsNullOrWhiteSpace(change.ObjectId) || change.Generation < 0
                || change.TurnNumber != TurnNumber || change.Tick <= 0 || change.Tick < tick || change.Tick > Tick) return false;
            tick = change.Tick;
            if (CardObjects.TryGetValue(change.ObjectId, out var card))
            {
                if (card is null || card.ObjectGeneration < change.Generation || change.DepartedFace is { } face
                    && (card.ObjectGeneration == change.Generation || !CopyCharacteristics.HasFace(face))) return false;
            }
            else if (change.DepartedFace is not null
                || Departure(change.ObjectId, change.Generation, null) is not { } token || tick > token.DepartedTick) return false;
        }
        return TypeChangesThisTurn.Count > 0;
    }

    // A tick names the state after that instruction. Untimed counters (damage and
    // movements) need only a witness in this incarnation during the current turn.
    internal bool HadType(string id, long generation, string? factory = null,
        string type = CardObjectTags.UnitCard, long? atTick = null)
    {
        var card = CardObjects.GetValueOrDefault(id);
        var token = card is null ? Departure(id, generation, factory) : null;
        if (generation < 0 || card is null && token is null || card is not null && generation > card.ObjectGeneration
            || token is not null && atTick > token.DepartedTick) return false;
        if (factory is not null && card is not null && (generation != card.ObjectGeneration
            || !TokenObjectRules.IsToken(card) || (card.TokenFactoryCardNo ?? card.CardNo) != factory)) return false;
        if (type is not (CardObjectTags.UnitCard or CardObjectTags.EquipmentCard))
            return CopyCharacteristics.FaceHasType(factory, type);

        // An older checkpoint may have face changes before the first type entry for this same incarnation.
        var faces = card?.CopyFaceTransitions ?? token?.FaceTransitions;
        var next = atTick is { } tick ? faces?.FirstOrDefault(c => c is not null && c.Generation == generation && c.Tick > tick) : null;
        var recorded = false;
        if (TypeChangesThisTurn is not null)
            foreach (var change in TypeChangesThisTurn)
            {
                if (change is null || change.ObjectId != id || change.Generation != generation) continue;
                if (!recorded && next is not null && next.Tick < change.Tick)
                    return CopyCharacteristics.FaceHasType(next.FromCardNo, type);
                recorded = true;
                if (change.DepartedFace is not null && atTick > change.Tick) return false;
                if (change.DepartedFace is null && atTick >= change.Tick) continue;
                var matched = type == CardObjectTags.UnitCard ? change.WasUnit : change.WasEquipment;
                if (matched || atTick is not null || change.DepartedFace is not null) return matched;
            }
        if (card is not null && card.ObjectGeneration != generation)
            return CopyCharacteristics.FaceHasType(CopyFaceTimeline.OriginalFace(card), type);
        if (card is not null ? card.Tags.Contains(type)
            : type == CardObjectTags.UnitCard ? token!.WasUnit : token!.WasEquipment) return true;

        if (recorded) return false;
        return atTick is not null
            ? next is not null && CopyCharacteristics.FaceHasType(next.FromCardNo, type)
            : faces?.Any(c => c is not null && c.Generation == generation && CopyCharacteristics.FaceHasType(c.FromCardNo, type)) == true;
    }

    internal TurnTypeChange? PhysicalDeparture(ObjectBinding source)
        => TypeChangesThisTurn?.FirstOrDefault(c => c is not null && c.ObjectId == source.ObjectId
            && c.Generation == source.Generation && c.DepartedFace is not null);

    // A skill granted by an attachment has its own text binding. Otherwise the
    // source must match the face at death, including equipment copied by an Image.
    internal bool MatchesDeathSource(ObjectBinding source, string? factory, string? face)
    {
        if (factory is not null)
            return Departure(source.ObjectId, source.Generation, factory) is { } token
                && (face is null || token.CardNo == face);
        if (!CardObjects.TryGetValue(source.ObjectId, out var current) || current.TokenFactoryCardNo is not null
            || current.ObjectGeneration <= source.Generation) return false;
        if (face is null) return true;
        var departure = PhysicalDeparture(source);
        return departure is not null ? departure.DepartedFace == face
            : current.ObjectGeneration != source.Generation + 1 || current.CardNo == face;
    }
}

public sealed partial class CoreRuleEngine
{
    internal static (CardObjectState Card, long Tick) AtDeparture(CardObjectState card, long tick)
        => RuleChoices.Value?.LeavingPlay?.GetValueOrDefault(new(card.ObjectId, card.ObjectGeneration), (card, tick)) ?? (card, tick);

    private static ResolutionResult CollectDeparturesAndTypeChanges(MatchState before, ResolutionResult result, long tick,
        HashSet<string> departed)
    {
        var after = result.State;
        List<TurnTypeChange>? changes = null;

        void Record(CardObjectState card, long changedAt, string? departedFace = null)
        {
            changes ??= [..after.TypeChangesThisTurn ?? []];
            var change = new TurnTypeChange(card.ObjectId, card.ObjectGeneration, after.TurnNumber, changedAt,
                card.Tags.Contains(CardObjectTags.UnitCard), card.Tags.Contains(CardObjectTags.EquipmentCard), departedFace);
            // A resource may already have left on an earlier answer.
            if (changedAt == tick) changes.Add(change);
            else changes.Insert(changes.FindLastIndex(c => c.Tick <= changedAt) + 1, change);
        }

        foreach (var (id, previous) in before.CardObjects)
        {
            var current = after.CardObjects.GetValueOrDefault(id);
            if (ReferenceEquals(previous, current)) continue;
            if (current is null && IsTokenObject(previous)) departed.Add(id);
            if (before.TurnNumber != after.TurnNumber || !IsObjectOnField(before.PlayerZones, id)) continue;
            var left = current is null || previous.ObjectGeneration != current.ObjectGeneration
                || !IsObjectOnField(after.PlayerZones, id);
            var (last, changedAt) = left ? AtDeparture(previous, tick) : (current!, tick);
            if (previous.Tags.Contains(CardObjectTags.UnitCard) != last.Tags.Contains(CardObjectTags.UnitCard)
                || previous.Tags.Contains(CardObjectTags.EquipmentCard) != last.Tags.Contains(CardObjectTags.EquipmentCard))
                Record(previous, changedAt);

            // Vanished tokens already have a TurnTokenDeparture. Only changed
            // physical cards need a second identity after their printed face returns.
            if (left && current is not null && (last.LegendEquipmentUnit is not null || last.CopyFaceTransitions is not null
                || previous.LegendEquipmentUnit is not null || previous.CopyFaceTransitions is not null
                || before.TypeChangesThisTurn?.Any(c => c.ObjectId == id && c.Generation == previous.ObjectGeneration) == true))
                Record(last, changedAt, AttachedRuleTextRules.Face(last));
        }
        return changes is null ? result : result with { State = after with { TypeChangesThisTurn = changes } };
    }
}
