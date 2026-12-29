namespace Riftbound.Engine;

public sealed record CopyFaceTransition(long Tick, long Generation, string FromCardNo, string ToCardNo);

// Copying changes characteristics of the same object. Keep the preceding face
// so an earlier text acquisition can be checked without consulting today's face.
internal static class CopyFaceTimeline
{
    // Leaving play restores the original printing, even when the current face is a token.
    internal static string? OriginalFace(CardObjectState card)
        => card.TokenFactoryCardNo ?? card.CopyFaceTransitions?.FirstOrDefault()?.FromCardNo
            ?? card.AttachmentUnitCopies?.Basis.CardNo ?? card.CardNo;

    internal static CardObjectState ChangeFace(CardObjectState card, string face, long tick)
    {
        var previous = AttachedRuleTextRules.Face(card)!;
        if (previous == face) return card;
        return card with { CardNo = face, CopyFaceTransitions = (card.CopyFaceTransitions ?? [])
            .Append(new CopyFaceTransition(tick, card.ObjectGeneration, previous, face)).ToArray() };
    }

    internal static bool Valid(MatchState state, CardObjectState card)
        => Valid(state.Tick, card.ObjectGeneration, card.TokenFactoryCardNo,
            AttachedRuleTextRules.Face(card), card.CopyFaceTransitions);

    internal static bool Valid(long atTick, long generation, string? factory, string? face,
        IReadOnlyList<CopyFaceTransition>? transitions)
    {
        if (transitions is null) return factory is null || factory == face;
        if (transitions.Count == 0 || factory is not null && transitions[0]?.FromCardNo != factory) return false;
        string? preceding = null; long tick = -1;
        foreach (var frame in transitions) {
            if (frame is null || frame.Tick < tick || frame.Tick > atTick || frame.Generation != generation
                || !CopyCharacteristics.HasFace(frame.FromCardNo) || !CopyCharacteristics.HasFace(frame.ToCardNo)
                || frame.FromCardNo == frame.ToCardNo || preceding is not null && frame.FromCardNo != preceding) return false;
            tick = frame.Tick; preceding = frame.ToCardNo;
        }
        return preceding == face;
    }

    // Older captures have no face revision. An Image can acquire a skill between two changes in the same generation.
    internal static bool HadFace(MatchState state, CardObjectState card, string face, long? acquiredTick = null)
    {
        if (!Valid(state, card)) return false;
        if (acquiredTick is { } tick)
        {
            // 主动技能单独入链，激活时已经完成的换面才属于这次授予。
            var revision = card.CopyFaceTransitions?.Count(frame => frame.Tick <= tick) ?? 0;
            return FaceAt(card, revision, tick) == face;
        }
        return AttachedRuleTextRules.Face(card) == face
            || card.CopyFaceTransitions?.Any(frame => frame.FromCardNo == face) == true;
    }

    internal static string? FaceAt(CardObjectState card, long? revision, long? acquiredTick)
    {
        if (revision is not >= 0 || acquiredTick is not >= 0) return null;
        var transitions = card.CopyFaceTransitions;
        if (transitions is null) return revision == 0 ? AttachedRuleTextRules.Face(card) : null;
        if (transitions.Count == 0 || transitions.Any(frame => frame is null)) return null;
        if (revision > transitions.Count) return null;
        var index = (int)revision.Value;
        if (index > 0 && transitions[index - 1].Tick > acquiredTick
            || index < transitions.Count && transitions[index].Tick < acquiredTick) return null;
        return index == 0 ? transitions[0].FromCardNo : transitions[index - 1].ToCardNo;
    }
}
