namespace Riftbound.Engine;

public static class TokenObjectRules
{
    // CardNo is the current face. An Image keeps its intrinsic token origin when
    // its face becomes a printed card; tags are changeable characteristics.
    public static bool IsToken(CardObjectState card) => card.TokenFactoryCardNo is not null
        || P6TokenFactoryCatalog.IsTokenFactory(CopyFaceTimeline.OriginalFace(card));
}

internal static class CopyCharacteristics
{
    private static bool FaceHasType(string? face, string type)
        => face is not null && (P6TokenFactoryCatalog.TryGetByCardNo(face, out var token)
            ? token.Tags.Contains(type)
            : PrintedCardFactory.TryCreate("face", "P1", face, out var card) && card.Tags.Contains(type));

    internal static bool IsUnitFace(string? face) => FaceHasType(face, CardObjectTags.UnitCard);

    // A copy changes the face without changing the object (CN 479.1). Earlier
    // choices and movement records survive even when it is no longer a unit.
    internal static bool HadType(CardObjectState card, string type, long? acquiredTick = null)
        => card.Tags.Contains(type) || EarlierFaceHadType(card.CopyFaceTransitions, type, acquiredTick);

    internal static bool EarlierFaceHadType(IReadOnlyList<CopyFaceTransition>? changes, string type, long? acquiredTick = null)
    {
        if (changes is null) return false;
        // Only the first change after selection identifies the face the player chose.
        if (acquiredTick is { } tick)
            return changes.FirstOrDefault(c => c is not null && c.Tick > tick) is { } change && FaceHasType(change.FromCardNo, type);
        return type == CardObjectTags.UnitCard && changes.Any(c => c is not null && IsUnitFace(c.FromCardNo));
    }

    internal static bool HasFace(string? cardNo) => P6TokenFactoryCatalog.IsTokenFactory(cardNo)
        || PrintedCardFactory.TryCreate("", "", cardNo, out _);

    // CN 479.1.b.1 / 479.1.c: copy the printed/copied face, never a materialized combat value,
    // buffs, granted keywords, damage, attachments, controller or status. CardNo
    // already resolves rules text/cost/name/traits for a copy of another copy.
    internal static CardObjectState CreateImage(string objectId, string controller, CardObjectState source, bool grantsEphemeral = true)
    {
        CardObjectState copied;
        if (source.CardNo is not null && P6TokenFactoryCatalog.TryGetByCardNo(source.CardNo, out var token))
            copied = token.CreateObject(objectId, controller, controller);
        else if (PrintedCardFactory.TryCreate(objectId, controller, source.CardNo, out var printed))
            copied = printed;
        else
            throw new InvalidOperationException("Copy source has no authoritative card face.");

        var printedKeywords = source.CardNo is not null && CardBehaviorRegistry.TryGetByCardNo(source.CardNo, out var behavior)
            ? (behavior.SourceUnitTags + "|" + behavior.SourceEquipmentTags)
                .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [];
        return copied with {
            TokenFactoryCardNo = P6TokenFactoryCatalog.ImageTokenCardNo,
            Tags = copied.Tags.Concat(printedKeywords).Concat(grantsEphemeral ? [CardObjectTags.Ephemeral] : [])
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
            IsExhausted = false
        };
    }
}
