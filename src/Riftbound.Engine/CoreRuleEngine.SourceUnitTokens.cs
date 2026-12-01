using System.Text.Json.Serialization;
using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SourceUnitTokenContext(string CardNo, ObjectBinding Source, string ControllerId,
    long CapturedTick, long FaceRevision, string Timing, string? BattlefieldId = null,
    RuleTextInstanceBinding? Origin = null, string? TokenFactoryCardNo = null);

public sealed partial class CoreRuleEngine
{
    internal const string SourceUnitTokenEffect = "SOURCE_PLAY_OR_SCORE_UNIT_TOKEN";
    private const string SourceUnitTokenObservationKey = "sourceUnitTokenObservations";
    private static readonly Lazy<IReadOnlyDictionary<string, TriggerSpec>> SourceUnitTokenSpecs = new(() =>
        RuntimePlayTriggerCatalog.Entries.Value
            .Select(c => (c.CardNo, Spec: c.Triggers.FirstOrDefault(t =>
                t.Kind is TriggerKinds.SourceUnitPlayedOrScoredCreateUnit or TriggerKinds.UnitBattlefieldHeldCreateUnitHere)))
            .Where(c => c.Spec is not null).ToDictionary(c => c.CardNo, c => c.Spec!, StringComparer.Ordinal));

    private static P6TokenFactoryDefinition? SourceUnitTokenFactory(string no)
        => SourceUnitTokenSpecs.Value.TryGetValue(no, out var spec)
            ? P6TokenFactoryCatalog.GetAll().FirstOrDefault(f => f.TokenFamilyName == spec.CreatedTokenName
                && f.DefaultPower == spec.CreatedTokenPower && f.Tags.Contains(CardObjectTags.UnitCard)
                && (spec.CreatedTokenKeywords ?? []).All(f.Tags.Contains)) : null;

    private static SourceUnitTokenContext[] CaptureSourceUnitTokens(IReadOnlyDictionary<string, PlayerZones> zones,
        IReadOnlyDictionary<string, CardObjectState> cards, CardObjectState source, string player, string timing, string? field = null)
        => source.IsFaceDown ? [] : AttachedRuleTextRules.Instances(zones, cards, source)
            .Where(i => SourceUnitTokenFactory(i.CardNo) is not null
                && (timing == "PLAY" && SourceUnitTokenSpecs.Value[i.CardNo].Timing is TriggerTimings.SourceUnitPlayed or TriggerTimings.SourceUnitPlayedOrScored
                    || timing == "SCORE" && SourceUnitTokenSpecs.Value[i.CardNo].Timing == TriggerTimings.SourceUnitPlayedOrScored
                    || timing == "HOLD" && SourceUnitTokenSpecs.Value[i.CardNo].Timing == TriggerTimings.BattlefieldHeld))
            .Select(i => new SourceUnitTokenContext(i.CardNo, new(source.ObjectId, source.ObjectGeneration), player,
                0, source.CopyFaceTransitions?.Count ?? 0, timing, field, i.Origin, source.TokenFactoryCardNo)).ToArray();

    private static GameEvent CaptureSourcePlayTokens(GameEvent ev, IReadOnlyDictionary<string, PlayerZones> zones,
        IReadOnlyDictionary<string, CardObjectState> cards, CardObjectState entered, string player)
        => ev.Kind is not ("UNIT_PLAYED_TO_BASE" or "UNIT_PLAYED_TO_BATTLEFIELD" or "UNIT_TOKEN_CREATED") ? ev
            : ev with { Payload = new Dictionary<string, object?>(ev.Payload) {
                [SourceUnitTokenObservationKey] = CaptureSourceUnitTokens(zones, cards, entered, player, "PLAY") } };

    // CN 470-473: scoring remains an action when the last point becomes a draw.
    private static SourceUnitTokenContext[] CaptureScoringUnitTokens(MatchState state,
        IReadOnlyDictionary<string, PlayerZones> zones, IReadOnlyDictionary<string, CardObjectState> cards,
        string player, string battlefield)
    {
        var atScore = state with { PlayerZones = zones, CardObjects = cards,
            ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, zones) };
        return zones.Values.SelectMany(z => z.Battlefields).Distinct(StringComparer.Ordinal)
            .Where(id => cards.TryGetValue(id, out var c) && !c.IsFaceDown && c.Tags.Contains(CardObjectTags.UnitCard)
                && EffectiveFieldControllerId(zones, id, c) == player && BattlefieldLocalRules.AtUnit(atScore, id)?.ObjectId == battlefield)
            .Order(StringComparer.Ordinal).SelectMany(id => CaptureSourceUnitTokens(zones, cards, cards[id], player, "SCORE", battlefield)).ToArray();
    }

    private static ResolutionResult QueueSourceUnitTokens(MatchState before, ResolutionResult result)
    {
        if (!result.Accepted) return result;
        var events = result.Events.ToList(); var queue = result.State.TriggerQueue.ToList();
        foreach (var (ev, index) in result.Events.Select((e, i) => (e, i))) {
            if (ev.Payload.GetValueOrDefault(SourceUnitTokenObservationKey) is not SourceUnitTokenContext[] observations) continue;
            events[index] = ev with { Payload = ev.Payload.Where(p => p.Key != SourceUnitTokenObservationKey).ToDictionary(p => p.Key, p => p.Value) };
            foreach (var (captured, instance) in observations.Select((c, i) => (c, i))) {
                var generation = captured.Source.Generation;
                if (captured.Timing == "PLAY" && before.CardObjects.TryGetValue(captured.Source.ObjectId, out var old)
                    && !IsObjectOnField(before.PlayerZones, old.ObjectId)) generation = Math.Max(generation, old.ObjectGeneration + 1);
                var context = captured with { Source = captured.Source with { Generation = generation }, CapturedTick = result.State.Tick };
                var trigger = new TriggerQueueItemState($"source-token-{result.State.Tick}-{index}-{instance}",
                    context.ControllerId, context.Source.ObjectId, SourceUnitTokenEffect, ev.Kind) {
                    SourceCardNo = context.CardNo, SourceUnitTokens = context };
                queue.Add(trigger); events.Add(BuildTriggerQueuedEvent(trigger));
            }
        }
        return result with { State = result.State with { TriggerQueue = queue }, Events = events };
    }

    internal static bool ValidSourceUnitTokens(MatchState state, SourceUnitTokenContext? context,
        string effect, string source, string controller, string? no = null)
    {
        if (context is null) return effect != SourceUnitTokenEffect;
        if (effect != SourceUnitTokenEffect || context.Source is not { Generation: >= 0 } || context.Source.ObjectId != source
            || context.ControllerId != controller || !state.Seats.ContainsKey(controller) || no is not null && no != context.CardNo
            || context.CapturedTick <= 0 || context.CapturedTick > state.Tick || context.FaceRevision < 0
            || SourceUnitTokenFactory(context.CardNo) is null || context.Timing is not ("PLAY" or "SCORE" or "HOLD")
            || context.Timing == "SCORE" && SourceUnitTokenSpecs.Value[context.CardNo].Timing != TriggerTimings.SourceUnitPlayedOrScored
            || context.Timing == "PLAY" && SourceUnitTokenSpecs.Value[context.CardNo].Timing is not (TriggerTimings.SourceUnitPlayed or TriggerTimings.SourceUnitPlayedOrScored)
            || context.Timing == "HOLD" && (SourceUnitTokenSpecs.Value[context.CardNo].Timing != TriggerTimings.BattlefieldHeld
                || !IsHeldCaptureTiming(state, context, controller))
            || (context.Timing == "PLAY" ? context.BattlefieldId is not null
                : context.BattlefieldId is null || !state.BattlefieldStates.ContainsKey(context.BattlefieldId))) return false;
        return context.Origin is { } origin
            ? AttachedRuleTextRules.ValidCaptured(state, origin, source, context.Source.Generation, context.CardNo)
            : PredictBindingMatches(state, context.Source, context.CardNo, context.FaceRevision, context.CapturedTick, context.TokenFactoryCardNo);
    }

    private static StackResolutionResult ResolveSourceUnitTokens(MatchState state, StackItemState item)
    {
        if (!ValidSourceUnitTokens(state, item.SourceUnitTokens, item.EffectKind, item.SourceObjectId, item.ControllerId, item.CardNo))
            throw new InvalidOperationException("Invalid source unit token trigger.");
        if (BeginTokenReplacement(state, item) is { } replacement) return replacement;
        var spec = SourceUnitTokenSpecs.Value[item.SourceUnitTokens!.CardNo];
        if (!TrySourceUnitTokenDestination(state, item, out var battlefield)) return NoopStackResolutionResult(state);
        return CreateUnitTokenBatch(state, item, SourceUnitTokenFactory(item.SourceUnitTokens.CardNo)!.CardNo,
            spec.CreatedTokenCount!.Value + AdditionalUnitTokens(item), entersReady: spec.CreatedTokenExhausted != true,
            battlefieldId: battlefield, instructionAllowsLocationChoice:
                spec.CreatedTokenDestination == TriggerTokenDestinations.SourceLocation ? false : null);
    }

    // CN 359.3.f.2: "here" is the original source object's location when this
    // instruction resolves. A card that left and returned is a different object.
    private static bool TrySourceUnitTokenDestination(MatchState state, StackItemState item, out string? battlefield)
    {
        battlefield = null;
        if (item.SourceUnitTokens is not { } context) return false;
        if (!SourceUnitTokenSpecs.Value.TryGetValue(context.CardNo, out var spec)) return false;
        if (spec.CreatedTokenDestination == TriggerTokenDestinations.OwnerBase) return true;
        if (spec.CreatedTokenDestination != TriggerTokenDestinations.SourceLocation
            || UnitSourceLocation(state, item.ControllerId, context.Source) is not { } location) return false;
        battlefield = location.BattlefieldObjectId;
        return true;
    }

    // CN 359.3.f.1–2: resolve “here” against the original unit's current location.
    private static ObjectLocationState? UnitSourceLocation(MatchState state, string controller, ObjectBinding source)
    {
        if (!state.CardObjects.TryGetValue(source.ObjectId, out var card)
            || card.ObjectGeneration != source.Generation || !IsFaceUpNonStandbyUnit(card)
            || !IsObjectOnField(state.PlayerZones, source.ObjectId)
            || !state.ObjectLocations.TryGetValue(source.ObjectId, out var location)) return null;
        if (location.Zone == "BASE")
            return location.PlayerId == controller && location.BattlefieldObjectId is null ? location : null;
        return location.Zone == "BATTLEFIELD"
            && BattlefieldLocalRules.Battlefield(state, location.BattlefieldObjectId) is not null
            && !BattlefieldLocalRules.PreventsUnitPlay(state, "BATTLEFIELD:" + location.BattlefieldObjectId)
                ? location : null;
    }
}
