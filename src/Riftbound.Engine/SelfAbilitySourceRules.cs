using System.Text.Json.Serialization;

namespace Riftbound.Engine;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CeasedSelfAbilitySource(ObjectBinding Source, string CardNo, long FaceRevision,
    long AcquiredTick, string TokenFactoryCardNo, long DepartedTick);

internal static class SelfAbilitySourceRules
{
    // A modifier can outlive both its skill on the chain and the token that produced it.
    internal static CeasedSelfAbilitySource? ModifierSource(StackItemState item)
    {
        if (item.TargetedPowerAbility?.CeasedSource is { } power)
            return new(power.Source, power.CardNo, power.FaceRevision, power.AcquiredTick,
                power.TokenFactoryCardNo, power.DepartedTick);
        if (item.SimpleActivation is { CeasedSource: { } ceased } simple)
            return new(simple.Source, item.CardNo, simple.SourceFaceRevision, simple.AcquiredTick,
                ceased.TokenFactoryCardNo, ceased.DepartedTick);
        return item.BorrowedExhaust?.Borrower.CeasedSource ?? item.MovementObserver?.CeasedSource;
    }

    internal static bool ValidResolvedModifier(MatchState state, PowerModifierLedgerEntry modifier)
        => modifier.CeasedSource is { } source && modifier.Duration == "UNTIL_END_OF_TURN"
            && modifier.SourceObjectId == source.Source.ObjectId && modifier.SourceCardNo == source.CardNo
            && (modifier.TokenSourceGeneration is null || modifier.TokenSourceGeneration == source.Source.Generation)
            && Valid(state, source.Source, source.CardNo, source.FaceRevision, source.AcquiredTick,
                source.TokenFactoryCardNo, source, usesPrintedFace: true, ceasedAsCost: true);

    internal static bool Valid(MatchState state, ObjectBinding source, string cardNo, long revision,
        long acquiredTick, string? tokenFactory, CeasedSelfAbilitySource? ceased, bool usesPrintedFace,
        bool ceasedAsCost = false)
    {
        if (string.IsNullOrWhiteSpace(source.ObjectId) || source.Generation < 0 || revision < 0
            || acquiredTick <= 0 || acquiredTick > state.Tick) return false;
        if (state.CardObjects.TryGetValue(source.ObjectId, out var current))
            return ceased is null && current.ObjectGeneration >= source.Generation
                && current.TokenFactoryCardNo == tokenFactory
                && (!usesPrintedFace || current.ObjectGeneration > source.Generation
                    || CopyFaceTimeline.FaceAt(current, revision, acquiredTick) == cardNo);
        // CN 186.1: the token ceases. CN 355.9.c treats the skill and its
        // source as distinct objects. Only a receipt captured before departure
        // can authorize the missing source during recovery.
        return P6TokenFactoryCatalog.IsUnitTokenFactory(tokenFactory) && ceased is not null
            && ceased.Source == source && ceased.CardNo == cardNo && ceased.FaceRevision == revision
            && ceased.AcquiredTick == acquiredTick && ceased.TokenFactoryCardNo == tokenFactory
            && (ceased.DepartedTick > acquiredTick || ceasedAsCost && ceased.DepartedTick == acquiredTick)
            && ceased.DepartedTick <= state.Tick;
    }

    internal static CeasedSelfAbilitySource? Capture(MatchState before, long departedTick,
        ObjectBinding source, string cardNo, long revision, long acquiredTick, string? tokenFactory)
        => P6TokenFactoryCatalog.IsUnitTokenFactory(tokenFactory)
            && before.CardObjects.TryGetValue(source.ObjectId, out var previous)
            && previous.ObjectGeneration == source.Generation && previous.TokenFactoryCardNo == tokenFactory
            ? new(source, cardNo, revision, acquiredTick, tokenFactory!, departedTick) : null;
}

public sealed partial class CoreRuleEngine
{
    private static MatchState RecordCeasedSelfAbilitySources(MatchState before, MatchState state, IReadOnlySet<string> departed)
    {
        StackItemState Record(StackItemState item)
        {
            // A borrowed skill may destroy its token source while paying the
            // activation cost, on the same tick on which the skill is captured.
            if (item.BorrowedExhaust is { } borrowed && BorrowedExhaustRules.Valid(before with { Tick = state.Tick }, item))
            {
                BorrowedTextSource CaptureBorrowed(BorrowedTextSource text) => text.CeasedSource is null && departed.Contains(text.Object.ObjectId)
                    ? text with { CeasedSource = SelfAbilitySourceRules.Capture(before, state.Tick, text.Object,
                        text.PhysicalCardNo, text.FaceRevision, borrowed.AcquiredTick, text.TokenFactoryCardNo) } : text;
                return item with { BorrowedExhaust = borrowed with {
                    Borrower = CaptureBorrowed(borrowed.Borrower), Donor = CaptureBorrowed(borrowed.Donor) } };
            }
            if (item.NativeUnitActivation is { CeasedSource: null } native
                && departed.Contains(native.Source.ObjectId) && ValidNativeUnitActivation(before, item))
                return item with { NativeUnitActivation = native with { CeasedSource = SelfAbilitySourceRules.Capture(
                    before, state.Tick, native.Source, native.CardNo, native.FaceRevision, native.AcquiredTick,
                    native.TokenFactoryCardNo) } };
            if (item.SelfMightActivation is { CeasedSource: null } self
                && departed.Contains(self.Source.ObjectId) && SelfMightRules.Valid(before, item))
                return item with { SelfMightActivation = self with { CeasedSource = SelfAbilitySourceRules.Capture(
                    before, state.Tick, self.Source, self.CardNo, self.FaceRevision, self.AcquiredTick, self.SourceTokenFactoryCardNo) } };
            if (item.RecycleMightActivation is { CeasedSource: null } recycle
                && departed.Contains(recycle.Source.ObjectId) && RecycleMightRules.Valid(before, item))
                return item with { RecycleMightActivation = recycle with { CeasedSource = SelfAbilitySourceRules.Capture(
                    before, state.Tick, recycle.Source, recycle.CardNo, recycle.FaceRevision, recycle.AcquiredTick, recycle.SourceTokenFactoryCardNo) } };
            if (item.EmpowerActivation is { Borrowed: { } borrowedEmpower } keyword && EmpowerRules.Valid(before, item))
            {
                BorrowedTextSource CaptureKeyword(BorrowedTextSource text) => text.CeasedSource is null && departed.Contains(text.Object.ObjectId)
                    ? text with { CeasedSource = SelfAbilitySourceRules.Capture(before, state.Tick, text.Object,
                        text.PhysicalCardNo, text.FaceRevision, keyword.AcquiredTick, text.TokenFactoryCardNo) } : text;
                return item with { EmpowerActivation = keyword with { Borrowed = borrowedEmpower with {
                    Borrower = CaptureKeyword(borrowedEmpower.Borrower), Donor = CaptureKeyword(borrowedEmpower.Donor) } } };
            }
            if (item.EmpowerActivation is { CeasedSource: null, Borrowed: null } empower
                && departed.Contains(empower.Source.ObjectId) && EmpowerRules.Valid(before, item))
                return item with { EmpowerActivation = empower with { CeasedSource = SelfAbilitySourceRules.Capture(
                    before, state.Tick, empower.Source, empower.CardNo, empower.FaceRevision, empower.AcquiredTick, empower.SourceTokenFactoryCardNo) } };
            if (item.SelfMovement is { CeasedSource: null } movement
                && departed.Contains(movement.Source.ObjectId) && ValidSelfMovement(before, item))
                return item with { SelfMovement = movement with { CeasedSource = SelfAbilitySourceRules.Capture(
                    before, state.Tick, movement.Source, item.CardNo!, movement.FaceRevision, movement.CapturedTick, movement.SourceTokenFactoryCardNo) } };
            if (item.TemporaryActivation is { CeasedSource: null } temporary
                && departed.Contains(temporary.Grant.Unit.ObjectId) && ValidTemporaryActivation(before, item))
                return item with { TemporaryActivation = temporary with { CeasedSource = SelfAbilitySourceRules.Capture(
                    before, state.Tick, temporary.Grant.Unit, temporary.CardNo, temporary.FaceRevision, temporary.ActivatedTick, temporary.SourceTokenFactoryCardNo) } };
            if (item.EndAbility is { Kind: TimeAssassinEndDestructionKind, CeasedSource: null, CapturedTick: { } captured } ending
                && departed.Contains(item.SourceObjectId) && ValidEndAbility(before, item))
                return item with { EndAbility = ending with { CeasedSource = SelfAbilitySourceRules.Capture(
                    before, state.Tick, new(ending.Source.ObjectId, ending.Source.ObjectGeneration), ending.Source.CardNo!,
                    ending.Source.CopyFaceTransitions?.Count ?? 0, captured, ending.Source.TokenFactoryCardNo) } };
            return item;
        }
        // A skill that removes the token it came from may already be waiting for its player to play a card.
        state = state with { StackItems = state.StackItems.Select(Record).ToArray(),
            PendingEffectPlay = state.PendingEffectPlay is { } playing ? playing with { Parent = Record(playing.Parent) } : null };
        state = RecordCeasedActivatedPlayGrantSources(before, state, departed);
        return RecordCeasedExhaustedInsightSources(before, state, departed);
    }
}
