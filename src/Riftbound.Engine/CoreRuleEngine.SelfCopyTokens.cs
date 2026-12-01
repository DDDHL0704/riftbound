using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    internal static bool ValidSelfCopyTokenPlay(MatchState state, StackItemState item)
    {
        var expected = item.SourceConfirmed && CardBehaviorRegistry.TryGetByCardNo(item.CardNo, out var behavior)
            && behavior.CreatedBaseUnitTokensCopySource && behavior.EffectKind == item.EffectKind;
        if (item.SelfCopySource is not { } source) return !expected;
        return expected && source.ObjectId == item.SourceObjectId && source.Generation >= 0
            && item.TargetObjectIds.Count == 0 && item.TargetGenerations is null
            && state.CardObjects.TryGetValue(source.ObjectId, out var card) && source.Generation <= card.ObjectGeneration;
    }

    private static ObjectLocationState? SelfCopyTokenLocation(MatchState state, StackItemState item)
        => item.SelfCopySource is { } source && ValidSelfCopyTokenPlay(state, item)
            ? UnitSourceLocation(state, item.ControllerId, source) : null;

    private static StackResolutionResult ResolveSelfCopyTokenPlay(MatchState state, StackItemState item, CardBehaviorDefinition behavior)
    {
        if (SelfCopyTokenLocation(state, item) is not { } location) return NoopStackResolutionResult(state);
        var card = state.CardObjects[item.SourceObjectId];
        var field = location.Zone == "BASE" ? null : location.BattlefieldObjectId;
        var result = CreateUnitTokenBatch(state, item, P6TokenFactoryCatalog.ImageTokenCardNo,
            behavior.CreatedBaseUnitTokenCount * item.EffectRepeatCount + AdditionalUnitTokens(item), behavior.CreatedBaseUnitTokenEntersReady, field,
            instructionAllowsLocationChoice: false);
        var recipients = result.Events.Where(e => e.Kind == "UNIT_TOKEN_CREATED")
            .Select(e => result.CardObjects[(string)e.Payload["tokenObjectId"]!]).ToArray();
        if (recipients.Length == 0) return result;
        var events = result.Events.ToList();
        // April CN erratum, DOC-10-P003-B007: "then do this" creates a
        // separate reflexive trigger. Its self reference is not a chosen target.
        AddReflexiveCopyEvent(events, item.ControllerId, item.SourceObjectId, item.CardNo, card, recipients, copySourceIsSelf: true);
        return result with { Events = events };
    }
}
