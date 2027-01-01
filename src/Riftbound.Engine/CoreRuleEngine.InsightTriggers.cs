using Riftbound.Contracts;
using Riftbound.CardCatalog;

namespace Riftbound.Engine;

public sealed record InsightTriggerContext(string CardNo, string ControllerId, int Count, long SourceGeneration, string Kind,
    string? BattlefieldObjectId = null, string? ReturnFocusPlayerId = null, bool PaymentAccepted = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] PredictGrantOrigin? PredictGrant = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] PrintedPredictEntryOrigin? PrintedPredict = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] RuleTextInstanceBinding? Origin = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? SourceTokenFactoryCardNo = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] long? SourceFaceRevision = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] long? SourceCapturedTick = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LastBreathRepetitionContext? Repetition { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CeasedSelfAbilitySource? CeasedSource { get; init; }
}

public sealed partial class CoreRuleEngine
{
    internal const string InsightTriggerEffect = "INSIGHT_TRIGGER";
    private static readonly Lazy<IReadOnlyDictionary<string, IReadOnlyList<string>>> InsightSourceFamilies = new(() =>
        OfficialCardSourceIdentityGroups.BuildByRepresentativeCardNo(["UNL-211/219", "UNL-062/219", "UNL-079/219", "UNL-136/219", "VEN·047"]));

    private static readonly Lazy<IReadOnlyDictionary<string, TriggerSpec>> HeldInsightSpecs = new(() =>
        RuntimeCardBehaviorSpecs.Entries
            .Select(c => (c.CardNo, Spec: c.Triggers.SingleOrDefault(t => t.Kind == TriggerKinds.UnitBattlefieldHeldInsight)))
            .Where(c => c.Spec is not null).ToDictionary(c => c.CardNo, c => c.Spec!, StringComparer.Ordinal));

    private static TriggerSpec? HeldInsightSpec(string? cardNo) => cardNo is not null ? HeldInsightSpecs.Value.GetValueOrDefault(cardNo) : null;

    private static bool IsInsightSource(string? cardNo, string kind)
        => kind == "FIRST_PERMANENT" ? FirstPermanentInsightSpec(cardNo) is not null
            : kind == "EXHAUSTED" ? UnitEventSpec(cardNo) is { Timing: "BECAME_EXHAUSTED", Effect: "INSIGHT" }
            : kind == "HELD" ? HeldInsightSpec(cardNo) is not null : InsightSourceFamilies.Value[kind switch { "SPELL_PLAYED" => "UNL-211/219", "LAST_BREATH" => "UNL-062/219", "DUEL" => "UNL-079/219", "EMPOWERED" => "VEN·047", _ => "UNL-136/219" }]
            .Contains(OfficialCardSourceIdentityGroups.NormalizeCardNo(cardNo), StringComparer.Ordinal);

    internal static bool IsCapturedInsightKind(string? kind) => kind is "LAST_BREATH" or "DUEL" or "EMPOWERED" or "HELD" or "EXHAUSTED";

    private static InsightTriggerContext[] CaptureLastBreathInsights(
        MatchState state, IReadOnlyDictionary<string, PlayerZones> zones, IReadOnlyDictionary<string, CardObjectState> cards,
        CardObjectState unit, string controller)
    {
        var instances = CaptureRuleTextInsights(zones, cards, unit, controller, "LAST_BREATH");
        if (instances.Count == 0) return [];
        var repetitions = CaptureLastBreathRepetitions(state, zones, cards, unit);
        return instances.SelectMany(context => repetitions.Select(repetition => context with { Repetition = repetition })).ToArray();
    }

    internal static string LastBreathInsightInstanceId(InsightTriggerContext context, string source)
        => context.Origin is { Equipment: not null } origin
            ? $"ATTACHED:{origin.Equipment.ObjectId}:{origin.Equipment.Generation}:{origin.Revision}"
            : $"PRINTED:{source}:{context.SourceGeneration}";

    private static bool ValidLastBreathInsightIdentity(InsightTriggerContext? context, string id, bool ordered)
        => context?.Kind != "LAST_BREATH" || id.StartsWith(ordered ? "ordered-insight-death-" : "insight-death-", StringComparison.Ordinal)
            && (context.Repetition is { } repetition
                ? id.EndsWith(LastBreathOccurrenceSuffix(repetition), StringComparison.Ordinal)
                : !id.Contains(":occurrence-", StringComparison.Ordinal));

    internal static bool ValidLastBreathInsightTriggerIdentity(TriggerQueueItemState item)
        => ValidLastBreathInsightIdentity(item.InsightContext, item.TriggerId, false)
            && (item.InsightContext?.Kind != "LAST_BREATH"
                || item.TriggeredByEventKind == "UNIT_DESTROYED" && item.SourceCardNo == item.InsightContext.CardNo);

    internal static bool ValidLastBreathInsightStackIdentity(StackItemState item)
        => ValidLastBreathInsightIdentity(item.InsightContext, item.StackItemId, true)
            && (item.InsightContext?.Kind != "LAST_BREATH" || item.CardNo == item.InsightContext.CardNo
                && item.TargetObjectIds.Count == 0 && item.TargetGenerations is null);

    private static IReadOnlyList<InsightTriggerContext> CaptureRuleTextInsights(
        IReadOnlyDictionary<string, PlayerZones> zones, IReadOnlyDictionary<string, CardObjectState> cards,
        CardObjectState unit, string controller, string kind)
        => unit.IsFaceDown || !unit.Tags.Contains(CardObjectTags.UnitCard) ? []
            : AttachedRuleTextRules.Instances(zones, cards, unit).Where(i => IsInsightSource(i.CardNo, kind))
                .Select(i => new InsightTriggerContext(i.CardNo, controller, 2, unit.ObjectGeneration, kind,
                    Origin: i.Origin, SourceTokenFactoryCardNo: unit.TokenFactoryCardNo)).ToArray();

    internal static bool ValidInsightRuleTextSource(MatchState state, InsightTriggerContext context, string source)
        => (!IsCapturedInsightKind(context.Kind) || !string.IsNullOrWhiteSpace(source) && (state.CardObjects.TryGetValue(source, out var unit)
                ? unit.ObjectGeneration >= context.SourceGeneration && unit.TokenFactoryCardNo == context.SourceTokenFactoryCardNo
                : context.SourceTokenFactoryCardNo is not null && P6TokenFactoryCatalog.IsTokenFactory(context.SourceTokenFactoryCardNo)))
            && (context.Origin is null || IsCapturedInsightKind(context.Kind)
                && AttachedRuleTextRules.ValidCaptured(state, context.Origin, source, context.SourceGeneration, context.CardNo))
            && (context.Repetition is null || context.Kind == "LAST_BREATH"
                && ValidLastBreathRepetition(state, context.Repetition, new(source, context.SourceGeneration),
                    context.ControllerId, context.CardNo, LastBreathInsightInstanceId(context, source)))
            && (context.Kind != "EXHAUSTED" || context.SourceCapturedTick is > 0 && context.SourceCapturedTick <= state.Tick
                && context.SourceFaceRevision is >= 0 && SelfAbilitySourceRules.Valid(state,
                    new(source, context.SourceGeneration), context.CardNo, context.SourceFaceRevision.Value,
                    context.SourceCapturedTick.Value, context.SourceTokenFactoryCardNo, context.CeasedSource,
                    usesPrintedFace: context.Origin is null, ceasedAsCost: true));

    private static MatchState RecordCeasedExhaustedInsightSources(MatchState before, MatchState state,
        IReadOnlySet<string> departed)
    {
        // An instruction may exhaust and kill the token in the same command
        // (Overcharged Energy). Its new trigger uses the completed command tick.
        var captureState = before with { Tick = state.Tick };
        InsightTriggerContext? Bind(string source, InsightTriggerContext? context)
            => context is { Kind: "EXHAUSTED", CeasedSource: null }
                && departed.Contains(source) && ValidInsightRuleTextSource(captureState, context, source)
                ? context with { CeasedSource = SelfAbilitySourceRules.Capture(before, state.Tick,
                    new(source, context.SourceGeneration), context.CardNo, context.SourceFaceRevision!.Value,
                    context.SourceCapturedTick!.Value, context.SourceTokenFactoryCardNo) } : context;
        return state with {
            StackItems = state.StackItems.Select(i => i with { InsightContext = Bind(i.SourceObjectId, i.InsightContext) }).ToArray(),
            TriggerQueue = state.TriggerQueue.Select(t => t with { InsightContext = Bind(t.SourceObjectId, t.InsightContext) }).ToArray()
        };
    }

    internal static bool ValidCeasedInsightSource(MatchState state, InsightTriggerContext? context,
        string source, string effect, string controller, string? cardNo = null)
        => context is { SourceTokenFactoryCardNo: not null } && IsCapturedInsightKind(context.Kind)
            && !string.IsNullOrWhiteSpace(source) && !state.CardObjects.ContainsKey(source) && ValidInsightTrigger(context, effect, controller, cardNo)
            && ValidInsightRuleTextSource(state, context, source);

    internal static bool ValidInsightTrigger(InsightTriggerContext context, string effect, string controller, string? cardNo = null)
        => context.SourceGeneration >= 0 && ValidInsightFields(context, effect, controller, cardNo);

    internal static bool ValidInsightFields(InsightTriggerContext context, string effect, string controller, string? cardNo = null)
        => effect == InsightTriggerEffect && context.ControllerId == controller
            && (context.Repetition is null || context.Kind == "LAST_BREATH")
            && (context.Kind == "EXHAUSTED" ? context.SourceFaceRevision is >= 0 && context.SourceCapturedTick is > 0
                : context.SourceFaceRevision is null && context.SourceCapturedTick is null && context.CeasedSource is null)
            && (context.SourceTokenFactoryCardNo is null || IsCapturedInsightKind(context.Kind)
                && P6TokenFactoryCatalog.IsTokenFactory(context.SourceTokenFactoryCardNo))
            && (context.Origin is null || IsCapturedInsightKind(context.Kind) && context.Origin.CardNo == context.CardNo
                && context.Origin.Unit is { } unit && unit.Generation == context.SourceGeneration)
            && context.Kind is "SPELL_PLAYED" or "LAST_BREATH" or "DUEL" or "ACTIVATED" or "CONQUEST_LOOK" or "GRANTED_PREDICT" or "PRINTED_PREDICT" or "EMPOWERED" or "HELD" or "EXHAUSTED" or "FIRST_PERMANENT"
            && context.Count == (context.Kind == "EXHAUSTED" ? UnitEventSpec(context.CardNo)?.Amount ?? 0 : context.Kind == "HELD" ? HeldInsightSpec(context.CardNo)?.RevealCount ?? 0 : context.Kind=="CONQUEST_LOOK" ? ConquestLookSpec(context.CardNo)?.RevealCount ?? 0
                : context.Kind is "SPELL_PLAYED" or "DUEL" or "GRANTED_PREDICT" or "PRINTED_PREDICT" or "FIRST_PERMANENT" ? 1 : 2) && context.Count>0
            && (context.Kind == "DUEL" ? !string.IsNullOrEmpty(context.BattlefieldObjectId) && !string.IsNullOrEmpty(context.ReturnFocusPlayerId)
                : (context.Kind is "CONQUEST_LOOK" or "HELD" or "FIRST_PERMANENT" ? !string.IsNullOrWhiteSpace(context.BattlefieldObjectId) : context.BattlefieldObjectId is null)
                    && context.ReturnFocusPlayerId is null && !context.PaymentAccepted)
            && (context.Kind == "GRANTED_PREDICT" ? context.PrintedPredict is null && ValidPredictGrant(context.PredictGrant, context.CardNo)
                : context.Kind == "PRINTED_PREDICT" ? context.PredictGrant is null && ValidPrintedPredict(context.CardNo, context.PrintedPredict)
                : context.PredictGrant is null && context.PrintedPredict is null && (context.Kind=="CONQUEST_LOOK" || IsInsightSource(context.CardNo, context.Kind)))
            && (cardNo is null || cardNo == context.CardNo);

    private static TriggerSpec? ConquestLookSpec(string? cardNo)
        => BattlefieldTriggerSpecRules.TryGetTrigger(cardNo,BattlefieldTriggerSpecRules.IsBattlefieldConquerRevealRecycleTrigger,out var trigger)
            ? trigger : null;

    internal static bool ValidConquestLookSource(MatchState state,InsightTriggerContext? context,string source)
        => context?.Kind is not ("CONQUEST_LOOK" or "FIRST_PERMANENT") || context.BattlefieldObjectId==source
            && state.CardObjects.TryGetValue(source,out var card) && BattlefieldIsOrWas(state,card,context.CardNo)
            && card.ObjectGeneration==context.SourceGeneration && card.Tags.Contains(P6TokenFactoryCatalog.BattlefieldCardTag);

    private static IReadOnlyList<TriggerQueueItemState> CaptureBattlefieldConquestLook(
        IReadOnlyDictionary<string,PlayerZones> zones,IReadOnlyDictionary<string,CardObjectState> cards,
        string player,string battlefield,long tick)
    {
        if(!TryGetBattlefieldCardObject(zones,cards,battlefield,out var source,out var card)
            || ConquestLookSpec(card.CardNo) is not { } spec)return [];
        return [new TriggerQueueItemState(StackObjectRules.TriggerId("conquest-look", tick, source),player,source,InsightTriggerEffect,"BATTLEFIELD_CONQUERED") {
            InsightContext=new(card.CardNo!,player,spec.RevealCount!.Value,card.ObjectGeneration,"CONQUEST_LOOK",source) }];
    }

    private static IReadOnlyList<TriggerQueueItemState> BuildSpellPlayedInsightTriggers(MatchState state, string player,
        CardBehaviorDefinition behavior, StackItemState played, int paidMana)
    {
        if (!IsSpellPlayBehavior(behavior)) return [];
        return BattlefieldLocalRules.ControlledBy(state, player)
            .Where(card => IsInsightSource(card.CardNo, "SPELL_PLAYED")
                && BattlefieldTriggerSpecRules.TryGetTrigger(card.CardNo,
                    BattlefieldTriggerSpecRules.IsBattlefieldHighCostSpellInsightRecycleTrigger, out var trigger)
                && paidMana >= trigger.MinimumPaidMana.GetValueOrDefault())
            .OrderBy(card => card.ObjectId, StringComparer.Ordinal)
            .Select(card => new TriggerQueueItemState(StackObjectRules.TriggerId("insight-play", state.Tick, new { played.StackItemId, source = card.ObjectId }), player,
                card.ObjectId, InsightTriggerEffect, "CARD_PLAYED", played.TimingContext)
                { InsightContext = new(card.CardNo!, player, 1, card.ObjectGeneration, "SPELL_PLAYED") }).ToArray();
    }

    // Destruction captures this context before resetting the card outside play.
    // This single handoff covers damage, explicit destruction and destruction costs.
    private static ResolutionResult QueueInsightEventTriggers(ResolutionResult result, int eventOffset)
    {
        if (!result.Accepted || result.State.Status != MatchStatuses.InProgress) return result;
        var queue = result.State.TriggerQueue.ToList();
        var events = result.Events.ToList();
        for (var index = 0; index < result.Events.Count; index++)
        {
            var ev = result.Events[index];
            if (ev.Kind == "SPELL_DUEL_STARTED" && ev.Payload.TryGetValue("battlefieldObjectId", out var fieldValue)
                && fieldValue is string field && ev.Payload.TryGetValue("focusPlayerId", out var focusValue) && focusValue is string focus)
            {
                foreach (var id in HeldUnitsAt(result.State, field))
                {
                    var card = result.State.CardObjects[id];
                    if (card.ControllerId is not { Length: > 0 } controller) continue;
                    var instances = AttachedRuleTextRules.Instances(result.State, card).Where(i => IsInsightSource(i.CardNo, "DUEL"));
                    foreach (var (instance, ordinal) in instances.Select((value, ordinal) => (value, ordinal)))
                    {
                        // The duel may start in a later batch. Keep the event's order within the whole command.
                        var duelTrigger = new TriggerQueueItemState(StackObjectRules.TriggerId("insight-duel", result.State.Tick,
                            new { index = eventOffset + index, source = id, ordinal }), controller,
                            id, InsightTriggerEffect, "SPELL_DUEL_STARTED", TimingStates.SpellDuelOpen) {
                            InsightContext = new(instance.CardNo, controller, 1, card.ObjectGeneration, "DUEL", field, focus,
                                Origin: instance.Origin, SourceTokenFactoryCardNo: card.TokenFactoryCardNo), SourceCardNo = instance.CardNo };
                        queue.Add(duelTrigger); events.Add(BuildTriggerQueuedEvent(duelTrigger));
                    }
                }
            }
            if (ev.Kind is not ("UNIT_DESTROYED" or "OBJECT_EMPOWERED")
                || !ev.Payload.TryGetValue("insightTriggerContexts", out var raw) || raw is not IReadOnlyList<InsightTriggerContext> contexts
                || !ev.Payload.TryGetValue(ev.Kind == "OBJECT_EMPOWERED" ? "sourceObjectId" : "targetObjectId", out var target) || target is not string source) continue;
            foreach (var (context, ordinal) in contexts.Select((c, i) => (c, i)))
            {
                var prefix = ev.Kind == "OBJECT_EMPOWERED" ? "empower" : "death";
                var trigger = new TriggerQueueItemState(StackObjectRules.TriggerId($"insight-{prefix}", result.State.Tick, new { index, source, ordinal })
                    + LastBreathOccurrenceSuffix(context.Repetition), context.ControllerId,
                    source, InsightTriggerEffect, ev.Kind) { InsightContext = context, SourceCardNo = context.CardNo };
                RecordDestructionPhase(trigger, contexts);
                queue.Add(trigger); events.Add(BuildTriggerQueuedEvent(trigger));
            }
        }
        if (queue.Count == result.State.TriggerQueue.Count) return result;
        var state = result.State with { TriggerQueue = queue };
        return result with { State = state, Events = events,
            Snapshots = ResolutionResult.BuildSnapshots(state), Prompts = BuildCorePrompts(state) };
    }

    private static StackResolutionResult ResolveInsightTrigger(MatchState state, StackItemState item)
    {
        if (!ValidLastBreathInsightStackIdentity(item)
            || item.InsightContext is not { } context || !ValidInsightTrigger(context, item.EffectKind, item.ControllerId, item.CardNo)
            || !ValidInsightRuleTextSource(state, context, item.SourceObjectId))
            throw new InvalidOperationException("Invalid captured Insight skill.");
        if (item.InsightCompleted) return FinishInsight(state, item);
        return BeginInsight(state, item, NoopStackResolutionResult(state), item.InsightContext!.Count);
    }

    internal static bool ValidInsightPayment(MatchState state, PendingPaymentState payment)
        => state.StackItems.FirstOrDefault(i => i.StackItemId == payment.ResolvingStackItemId) is { InsightContext: { Kind: "DUEL", PaymentAccepted: false } context } item
            && ValidInsightTrigger(context, item.EffectKind, item.ControllerId, item.CardNo)
            && ValidInsightRuleTextSource(state, context, item.SourceObjectId)
            && !item.InsightCompleted && payment.ResolvingStackItemId == item.StackItemId
            && payment.PaymentId == "INSIGHT-PAY:" + item.StackItemId && payment.PaymentWindow == "INSIGHT_EFFECT"
            && payment.PlayerId == item.ControllerId && payment.ManaCost == 1 && payment.PowerCost == 0
            && payment.PowerCostByTrait.Count == 0 && payment.PaymentResourceActionIds.Count == 0
            && payment.LegalPaymentChoiceIds.SequenceEqual(["PAY", "DECLINE"]);

    private static ResolutionResult ResolveInsightPayment(MatchState state, PlayerIntent intent, PendingPaymentState pending,
        IReadOnlyList<string> choices, int rawCount)
    {
        if (!ValidInsightPayment(state, pending) || choices.Count != 1 || rawCount != 1 || choices[0] is not ("PAY" or "DECLINE"))
            return RejectWithCorePrompts(state, "请选择支付或放弃。", ErrorCodes.InvalidTarget);
        var item = state.StackItems.Single(i => i.StackItemId == pending.ResolvingStackItemId);
        var events = new List<GameEvent>();
        var pools = state.RunePools;
        var experience = state.PlayerExperience;
        var accepted = choices[0] == "PAY";
        if (accepted)
        {
            var plan = new PaymentCostRules.PaymentPlan(pending.PaymentId, pending.PaymentWindow, intent.PlayerId,
                baseManaCost: 1, totalManaCost: 1, reason: "黛安娜的可选洞察费用", sourceObjectId: item.SourceObjectId);
            var committed = PaymentCostRules.TryCommitPayment(plan, pools, experience, state: state);
            if (!committed.Accepted)
                return RejectWithCorePrompts(state, "法力不足，可以先横置符文或使用反应资源技能。", ErrorCodes.InsufficientCost);
            pools = committed.RunePools; experience = committed.PlayerExperience;
            events.Add(new("COST_PAID", "支付黛安娜洞察费用", PaymentCostRules.BuildCostPaidPayload(plan, pools, experience, new Dictionary<string, object?> { ["sourceObjectId"] = item.SourceObjectId })));
        }
        else events.Add(new("TRIGGER_PAYMENT_DECLINED", "放弃黛安娜的可选洞察", new Dictionary<string, object?> {
            ["playerId"] = intent.PlayerId, ["sourceObjectId"] = item.SourceObjectId }));
        var next = state with { Tick = state.Tick + 1, PendingPayment = null, RunePools = pools, PlayerExperience = experience,
            StackItems = state.StackItems.Select(i => i.StackItemId == item.StackItemId
                ? i with { InsightContext = i.InsightContext! with { PaymentAccepted = true } } : i).ToArray() };
        var result = new ResolutionResult(true, null, next, events, ResolutionResult.BuildSnapshots(next), BuildCorePrompts(next));
        if (!accepted) return DiscardUnconfirmedTrigger(result, item);
        next = RestoreAfterTriggerConfirmation(next, item);
        return result with { State = next, Snapshots = ResolutionResult.BuildSnapshots(next), Prompts = BuildCorePrompts(next) };
    }
}
