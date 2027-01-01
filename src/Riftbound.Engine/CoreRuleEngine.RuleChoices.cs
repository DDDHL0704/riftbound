using System.Text.Json;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed record RuleChoiceOption(string Id, string Label, IReadOnlyList<string>? ObjectIds = null);
public sealed record RuleChoiceRequest(string Id, string PlayerId, string Reason, IReadOnlyList<RuleChoiceOption> Options, int PowerCost = 0, string Kind = "DESTRUCTION_REPLACEMENT", MatchState? Preview = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? PrivateReason = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int ManaCost = 0)
{
    // Derived from this invocation only. Never part of the saved question, id or answer hash.
    [System.Text.Json.Serialization.JsonIgnore]
    internal SpellChoiceRemakeDto? SpellChoiceRemake { get; init; }
}
// RequestHash covers the question itself, without the position it was shown on (RuleChoiceHash).
// PrivateLook: the question came from a private look, and answering it was no step of the match.
public sealed record RuleChoiceAnswer(string RequestHash, string OptionId,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool PrivateLook = false)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PublicRuleChoice? Selection { get; init; }
}

public sealed record PublicRuleChoice(string PlayerId, string Kind, string ObjectId, string CardName)
{
    internal Dictionary<string, object?> Payload() => new()
    {
        ["playerId"] = PlayerId, ["kind"] = Kind, ["objectId"] = ObjectId, ["cardName"] = CardName
    };
}

// Deterministic command checkpoint for synchronous decisions.
// The outer action is uncommitted; completed resource children settle independently.
public sealed record RuleChoiceContinuation(MatchState Origin, PlayerIntent Intent, JsonElement Command,
    IReadOnlyList<RuleChoiceAnswer> Answers, RuleChoiceRequest Request)
{
    // 旧版「圣裁之刻」只选自己场上的牌，首问相同也不能中途切换范围。
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool SharedKeepScope { get; init; }

    // Only beside a private look: the choice at which the command stops for everyone once the card is kept.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RuleChoiceContinuation? IfKept { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<DeckPlayPendingCardContext>? DiscardQueue { get; init; }
}

public sealed partial class CoreRuleEngine
{
    internal const string RuleChoiceWindow = "RULE_REPLACEMENT";
    private static readonly AsyncLocal<RuleChoiceFrame?> RuleChoices = new();
    internal static bool IsRuleChoiceResolutionActive => RuleChoices.Value is not null;
    internal const string AssemblyCancelled = "ASSEMBLY_CANCELLED";
    internal const string AmbushCancelled = "AMBUSH_CANCELLED";
    private sealed class InvalidAfterPayment(GameEvent cancellation, string? rejection = null) : InvalidOperationException(rejection ?? cancellation.Description)
    {
        public GameEvent Cancellation => cancellation;
    }
    private sealed class RuleChoiceRequired(RuleChoiceRequest request) : Exception { public RuleChoiceRequest Request { get; } = request; }
    // 赛事规则 502.4.f。只公开选场上明牌的决定，回收顺序、手牌等即使能定位到物件也不能公开。
    private static PublicRuleChoice? PublicSelection(RuleChoiceRequest request, string selected)
    {
        if (request.Kind is not ("KEEP_TWO_UNIT" or "KEEP_TWO_EQUIPMENT" or "KEEP_TWO_RUNE"
                or "KINGS_EDICT_CHOOSE_UNIT" or "MASS_DESTRUCTION_SURVIVOR")
            || request.PrivateReason is not null || request.Preview is not { } state
            || !request.Options.All(o => o.ObjectIds is [var id] && o.Id == id
                && state.CardObjects.TryGetValue(id, out var card) && !card.IsFaceDown
                && IsObjectOnField(state.PlayerZones, id))) return null;
        return new(request.PlayerId, request.Kind, selected, DeckChoiceLabel(state, selected));
    }

    private static long StepAfter(MatchState origin, IEnumerable<RuleChoiceAnswer> answers)
        => origin.Tick + Steps(answers) + 1;

    private sealed class RuleChoiceFrame(MatchState origin, IReadOnlyList<RuleChoiceAnswer> answers, RuleChoiceContinuation? saved)
    {
        public MatchState Origin { get; } = origin;
        public string? CommandType { get; set; }
        public bool SharedKeepScope { get; init; }
        // Every question and every answer is a step of the match, so the command ends one step later with each of them.
        // A card kept in private is no step: the others would count it.
        public long CompletionTick { get; set; } = StepAfter(origin, answers);
        public long AnswerTick => StepAfter(Origin, answers.Take(cursor));

        // Resolvers stamp costs and stack items at state.Tick + 1. Only the question ids and replay checkpoint stay at Origin.
        public long StartTick => CompletionTick - 1;
        public MatchState BeforeCompletion => StartTick == Origin.Tick ? Origin : Origin with { Tick = StartTick };
        public TurnDeathLedger? ResourceDeathLedger { get; set; }
        public HashSet<string> DestructionCandidates { get; set; } = new(StringComparer.Ordinal);
        public HashSet<string> CurrentDestructions { get; set; } = [];
        public HashSet<string> ConsumedNextUnitPlayGrants { get; } = new(StringComparer.Ordinal);
        public HashSet<string> KingsEdictChosenUnits { get; } = new(StringComparer.Ordinal);
        public HashSet<string> AppliedDestructionReplacements { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int>? LastTokenNumbers { get; set; }
        public Dictionary<ObjectBinding, (CardObjectState Card, long Tick)>? LeavingPlay { get; set; }
        private int deathSequence;
        public (string Id, string ChoiceId) NextDeath()
        {
            // The occurrence offered for ordering must keep its id while later answers move the resulting skill.
            var ordinal = deathSequence++;
            return ($"death-{StartTick}-{ordinal}", $"death-{Origin.Tick}-{ordinal}");
        }
        public List<(int Turn, PermanentDeath Death)>? TurnDeaths { get; } =
            TurnDeathScope.Current is not null || EntryTimingScope.Current?.TracksEquipmentDeaths == true ? [] : null;
        public int DiscardSequence { get; set; }
        public int DestructionBatchSequence { get; set; }
        public int? CurrentDestructionBatch { get; set; }
        public LastKnownMightFrame? CurrentDestructionMightFrame { get; set; }
        public LastKnownMightFrame? CurrentDestructionDrawFrame { get; set; }
        public IReadOnlyDictionary<string, ObjectLocationState>? CurrentDestructionLocations { get; set; }
        public MatchState? ResolutionState { get; set; }
        public StackItemState? ResolutionItem { get; set; }
        public List<AppliedDamageFact> AppliedDamages { get; }
            = [.. (origin.UnfinishedDamage ?? []).Select(dealt => new AppliedDamageFact(dealt.Target, dealt.Attribution))];
        public List<UnitEventObservation> InstructionUnitEvents { get; } = [];
        // Whether a cleanup is running, what the cleanups of this command removed from the field, and the skills known to come from them.
        public bool InCleanup { get; set; }
        public HashSet<string> CleanedUpObjects { get; } = new(StringComparer.Ordinal);
        public HashSet<string> CleanupTriggers { get; } = new(StringComparer.Ordinal);
        public bool ConfirmingPermanent { get; set; }
        public bool PayingPlayAdditionalCost { get; set; }
        // 观察和入队可能隔着多次选择。观察时保留阶段，不按技能来源反查祭品。
        public PermanentPlayPhase? ObservationPhase => CommandType != CommandTypes.PlayCard ? null
            : InCleanup ? ConfirmingPermanent ? PermanentPlayPhase.Cleanup : PermanentPlayPhase.BeforeEntryCleanup
            : PayingPlayAdditionalCost ? PermanentPlayPhase.AdditionalCost : null;
        public Dictionary<string, PermanentPlayPhase> PlayTriggerPhases { get; } = new(StringComparer.Ordinal);
        public void RecordPlayPhase(string triggerId, PermanentPlayPhase? phase)
        {
            if (phase is { } observed) PlayTriggerPhases[triggerId] = observed;
        }
        public Dictionary<string, int> DeckInstructionOrders { get; } = new(StringComparer.Ordinal);
        public List<(FieldTriggerContext Context, PermanentPlayPhase? Phase)> BattlefieldUnitReturns { get; } = [];
        public int UnitEventOrdinal { get; set; }
        public List<TriggerQueueItemState> NestedTriggers { get; } = [];
        public List<ObservedDeckPlayContext> ObservedPlays {get;}=[];
        public HashSet<string> ConsumedUnitPlayGrants { get; } = new(StringComparer.Ordinal);
        // Save an empty queue from the first question, even when the discard is a later instruction.
        public List<StackItemState>? DiscardSlots { get; } = saved is { DiscardQueue: null } ? null : [];
        public DeckPlayPendingCardContext[]? DiscardQueue => DiscardSlots?.Select(s => s.DeckPlayPendingCard!).ToArray();
        public Dictionary<string, string> DiscardPlayBattlefields { get; } = new(StringComparer.Ordinal);
        public HashSet<string> NestedDestroyedOwners { get; } = [];
        public HashSet<(int TurnNumber, string ControllerId)> DestroyedPermanentControllers { get; } = [];
        public HashSet<(int TurnNumber, string ControllerId)> StartPhaseDestroyedUnitControllers { get; } = [];
        private int cursor;
        private readonly Dictionary<string, int> keptInPrivate = new(StringComparer.Ordinal);
        public string Choose(string player, string reason, IReadOnlyList<RuleChoiceOption> options, int powerCost = 0, string kind = "DESTRUCTION_REPLACEMENT", MatchState? preview = null, string? privateReason = null, int manaCost = 0,
            SpellChoiceRemakeDto? spellChoiceRemake = null)
        {
            // A resource can remove a stack target before its outer instruction is confirmed.
            if (cursor == answers.Count && preview is not null && LeavingPlay is not null)
                preview = RecordDepartedTokenTargets(Origin, preview);
            var request = new RuleChoiceRequest("", player, reason, options, powerCost, kind, preview, privateReason, manaCost)
                { SpellChoiceRemake = spellChoiceRemake };
            request = request with { Id = RuleChoiceId(Origin, answers.Take(cursor), request, keptInPrivate.GetValueOrDefault(player)) };
            if (cursor == answers.Count) throw new RuleChoiceRequired(request);
            var answer = answers[cursor++];
            if (answer.RequestHash != RuleChoiceHash(request) || !options.Any(o => o.Id == answer.OptionId)
                || answer.PrivateLook && !IsPrivateLook(request)
                || answer.Selection is not null && answer.Selection != PublicSelection(request, answer.OptionId))
                throw new InvalidOperationException("Replacement decision transcript no longer matches its command.");
            if (KeptInPrivate(answer)) keptInPrivate[player] = keptInPrivate.GetValueOrDefault(player) + 1;
            return answer.OptionId;
        }
        public bool Complete => cursor == answers.Count;
    }

    public ValueTask<ResolutionResult> ResolveAsync(MatchState state, PlayerIntent intent, GameCommand command, CancellationToken cancellationToken)
        => ResolveAsync(state, intent, command, cancellationToken, replayAcceptedCommand: false);

    internal async ValueTask<ResolutionResult> ResolveAsync(MatchState state, PlayerIntent intent, GameCommand command,
        CancellationToken cancellationToken, bool replayAcceptedCommand)
    {
        if (!RuleInputIdentity.IsCurrentState(state))
            return RejectWithCorePrompts(state, "对局规则输入身份与当前规则、目录或实现不匹配。", ErrorCodes.RecoveryInconsistent);
        if (CommandObjectIds.HasBlank(command))
            return RejectWithCorePrompts(state, CommandObjectIds.Message, ErrorCodes.InvalidTarget);
        // 旧日志中已确认的选择仍按原命令付款，重启后继续的替换选择也不重新选费。
        if (!replayAcceptedCommand && command is PlayCardCommand play && MustReturnAnotherUnit(state, intent.PlayerId, play))
            return RejectWithCorePrompts(state, ReturnAnotherUnitMessage, ErrorCodes.InvalidTarget);
        if (!ValidCombatDamageOrder(state))
            return RejectWithCorePrompts(state, "战斗伤害替换顺序与当前单位或战斗不一致。", ErrorCodes.RecoveryInconsistent);
        var pending = state.PendingRuleChoice;
        if (!TryGetPublishedRuleChoice(state, out var published))
            return RejectWithCorePrompts(state, "结算选择与已提交资源记录不一致。", ErrorCodes.RecoveryInconsistent);
        if (pending is not null && command is SurrenderCommand)
            return GameSummaryRules.Record(state,
                await ResolveCoreAsync(state with { PendingRuleChoice = null }, intent, command, cancellationToken));
        var origin = pending?.Origin.InCommandOrder() ?? state; var originalIntent = pending?.Intent ?? intent;
        var answers = pending?.Answers ?? [];
        var sharedKeepScope = pending?.SharedKeepScope ?? true;
        var events = new List<GameEvent>();
        if (pending is not null) {
            if (intent.PlayerId != pending.Request.PlayerId || command is not PayCostCommand choice
                || choice.PaymentId != pending.Request.Id || choice.PaymentWindow != RuleChoiceWindow
                || choice.PaymentChoiceIds is not { Count: 1 } selected || !pending.Request.Options.Any(o => o.Id == selected[0]))
                return RejectWithCorePrompts(state, "请由当前结算选择的玩家确认。", ErrorCodes.InvalidTarget);
            answers = [.. answers, AnswerTo(pending.Request, selected[0], ended: published.Kept is not null)];
            // 结算可能立即开战，计算攻防事件在本批的位置时必须已经包含这次选择。
            if (answers[^1].Selection is { } selection)
                events.Add(new GameEvent("RULE_CHOICE_SELECTED", $"选择了{selection.CardName}", selection.Payload()));
            if (IsPrivateLook(pending.Request) && selected[0] == KeepObservedCard) return KeepLookedAtCard(state, pending, answers);
            command = GameCommandJsonMapper.Map(pending.Command);
        }
        RuleChoiceContinuation? look = null;
        using var views = DeferredResolutionViews.DuringResolution();
        var previous = RuleChoices.Value;
        // The players' prompts are built once the command's own choices are over, as a recovered match builds them. Only then
        // can a prompt keep what it has worked out (PromptBuildCache).
        ResolutionResult Publish(ResolutionResult result)
        {
            RuleChoices.Value = previous;
            if (look is not null && result.Accepted)
            {
                var beside = result.State with { PendingRuleChoice = look with { IfKept = result.State.PendingRuleChoice } };
                result = result with { State = beside, Snapshots = ResolutionResult.BuildSnapshots(beside), Prompts = BuildCorePrompts(beside) };
            }
            // Select the ordered state while views are still lazy. Only its projections need to run.
            return DeferredResolutionViews.Materialize(result.InCommandOrder());
        }

        while (true)
        {
            var frame = new RuleChoiceFrame(origin, answers, pending) { CommandType = command.CmdType, SharedKeepScope = sharedKeepScope }; RuleChoices.Value = frame;
            var tick = frame.CompletionTick;
            try {
                var result = await ResolveCoreAsync(frame.BeforeCompletion, originalIntent, command, cancellationToken);
                if (!frame.Complete) return Publish(RejectWithCorePrompts(state, "替换选择记录未完整消费。", ErrorCodes.InvalidTarget));
                if (pending is null) return Publish(RecordPowerPayments(state, GameSummaryRules.Record(state, result)));
                if (!result.Accepted) return Publish(RejectWithCorePrompts(state, result.ErrorMessage!, result.ErrorCode!));
                events.AddRange(UnpublishedRuleChoiceEvents(result.Events, published));
                var next = FinalizeRuleChoiceBattleRoleCoordinates(state, result, events, tick)
                    with { Tick = tick, PendingRuleChoice = null };
                return Publish(RecordPowerPayments(state, GameSummaryRules.Record(state,
                    result with { State = next, Events = events, Snapshots = ResolutionResult.BuildSnapshots(next), Prompts = BuildCorePrompts(next) })));
            }
            catch (InvalidAfterPayment invalid) when (frame.Complete)
            {
                // 358.5：没有回答时还没有提交过中间步骤，拒绝原命令即可。
                if (answers.Count == 0)
                    return Publish(RejectWithCorePrompts(state, invalid.Message, ErrorCodes.InvalidTarget));
                var restored = origin with { Tick = tick };
                return Publish(new(true, null, restored, [invalid.Cancellation], ResolutionResult.BuildSnapshots(restored), BuildCorePrompts(restored)));
            }
            catch (Exception unsupported) when (unsupported is DamageNumericLimitException or ResourceNumericLimitException) {
                return Publish(RejectWithCorePrompts(state, $"当前服务端数值范围尚未支持本次结算的{unsupported.Message}。", ErrorCodes.UnsupportedCardBehavior));
            }
            catch (RuleChoiceRequired required) when (IsPrivateLook(required.Request)) {
                // Only the player who looked may know that there is something to decide. For everyone else the command goes on as
                // it does when any other card is seen, and the question waits beside the position that leads to.
                look ??= new(origin, originalIntent, pending?.Command ?? CaptureRuleChoiceCommand(command), answers, required.Request)
                    { SharedKeepScope = sharedKeepScope, DiscardQueue = frame.DiscardQueue };
                answers = [.. answers, AnswerTo(required.Request, KeepObservedCard)];
            }
            catch (RuleChoiceRequired required) {
                var raw = pending?.Command ?? CaptureRuleChoiceCommand(command);
                var resources = GetCompletedRuleChoiceResources(frame);
                var next = PausedForRuleChoice(origin, resources) with {
                    Tick = tick, PendingRuleChoice = new(origin, originalIntent, raw, answers, required.Request)
                        { SharedKeepScope = sharedKeepScope, DiscardQueue = frame.DiscardQueue } };
                events.AddRange(UncommittedRuleChoiceEvents(resources.SelectMany(step => step.Events).ToArray(), published.Resources));
                events.Add(new GameEvent("RULE_CHOICE_REQUESTED", required.Request.Reason,
                    new Dictionary<string,object?> { ["playerId"] = required.Request.PlayerId, ["choiceId"] = required.Request.Id }));
                return Publish(RecordPowerPayments(state, GameSummaryRules.Record(state,
                    new(true, null, next, events, ResolutionResult.BuildSnapshots(next), BuildCorePrompts(next)))));
            }
            finally { RuleChoices.Value = previous; }
        }
    }

    // What an answer belongs to. The position shown with a question is left out: skills earned before it carry the step at which
    // the command ends, and that step moves on with every answer. The position follows from the origin, the command and the
    // answers anyway, and the one shown with the open question is compared whole (TryGetCommittedRuleChoiceResources).
    private static string RuleChoiceHash(RuleChoiceRequest request) => MatchStateHasher.HashValue(request with { Preview = null });

    private static JsonElement CaptureRuleChoiceCommand(GameCommand command)
    {
        // Continuations replay through the wire mapper. Capture that same form
        // so equivalent typed nulls and wire defaults produce one checkpoint.
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var serialized = JsonSerializer.SerializeToElement(command, command.GetType(), json);
        var replayed = GameCommandJsonMapper.Map(serialized);
        return JsonSerializer.SerializeToElement(replayed, replayed.GetType(), json);
    }

    // Intermediate effects are displayed through the normal per-viewer privacy
    // projection. The original action remains the deterministic recovery checkpoint.
    // The question of a private look is there for the player who looked only; no viewer means what is public.
    internal static MatchState VisibleRuleChoiceState(MatchState state, string? viewer)
    {
        if (PrivateLooker(state) is { } looker && looker != viewer) state = WithoutPrivateLook(state);
        return state.PendingRuleChoice is { Request.Preview: { } preview } pending
            ? preview with { Tick = state.Tick, PendingRuleChoice = pending, GameSummaries = state.GameSummaries } : state;
    }

    internal static PendingPaymentState? VisiblePendingPayment(MatchState state)
        => state.PendingRuleChoice is { } pending ? RuleChoicePayment(pending)
            : state.PendingPayment is { } payment ? CurrentTriggerPayment(state, payment) : null;

    internal static PendingPaymentState RuleChoicePayment(RuleChoiceContinuation pending)
        => new(pending.Request.Id, RuleChoiceWindow, pending.Request.PlayerId, manaCost: pending.Request.ManaCost, powerCost: pending.Request.PowerCost,
            legalPaymentChoiceIds: pending.Request.Options.Select(o => o.Id).ToArray(), reason: pending.Request.Reason);

    internal static IReadOnlyDictionary<string, ActionPromptDto> BuildRuleChoicePrompts(MatchState state)
    {
        var pending = state.PendingRuleChoice!;
        var projection = VisibleRuleChoiceState(state, pending.Request.PlayerId) with { PendingPayment = RuleChoicePayment(pending) };
        var others = PrivateLooker(state) is null ? null : ResolutionResult.BuildPrompts(WithoutPrivateLook(state));
        return state.Seats.Keys.ToDictionary(id => id, id =>
        {
            var choosing = id == pending.Request.PlayerId;
            if (!choosing && others is not null) return others[id];
            var visible = choosing ? projection : projection with
            {
                PendingRuleChoice = pending with { Request = pending.Request with { Options = [], PrivateReason = null, SpellChoiceRemake = null } },
                PendingPayment = projection.PendingPayment! with { LegalPaymentChoiceIds = [], PaymentResourceActionIds = [] }
            };
            // Each viewer gets a different state, so the outer prompt cache cannot reuse its cleanup tasks.
            using var scope = new ActionPromptBuilder.PromptBuildCacheScope(visible);
            var prompt = ActionPromptBuilder.Build(visible, id, choosing,
                choosing ? pending.Request.PrivateReason ?? pending.Request.Reason : "等待对手完成结算选择",
                choosing ? [CommandTypes.PayCost, CommandTypes.Surrender] : ["WAIT", CommandTypes.Surrender]);
            if (!choosing || pending.Request.Kind != "SPELL_CHOICE_REMAKE") return prompt;
            // A cold restore has only the command and answers. Replay to this exact stop, including echoed steals.
            return prompt with { SpellChoiceRemake = pending.Request.SpellChoiceRemake
                ?? ReplayRuleChoice(pending)?.Request?.SpellChoiceRemake };
        });
    }

    internal static bool HasRuleChoiceCheckpoint(MatchState state, RuleChoiceContinuation p)
        => p is { Origin.PendingRuleChoice: null, Intent: not null, Answers: not null, Request.Options: not null }
            && !p.Request.Options.Any(o => o is null) && !p.Answers.Any(a => a is null)
            && state.UntilEndOfTurnEffects is not null && !state.UntilEndOfTurnEffects.Any(effect => effect is null)
            && p.Origin.UntilEndOfTurnEffects is not null && !p.Origin.UntilEndOfTurnEffects.Any(effect => effect is null)
            && p.Command.ValueKind == JsonValueKind.Object
            && state.Tick == StepAfter(p.Origin, p.Answers) && state.Seats.ContainsKey(p.Intent.PlayerId);

    internal static bool ValidRuleChoice(MatchState state)
        => TryGetPublishedRuleChoice(state, out _);

    private static bool TryGetPublishedRuleChoice(MatchState state, out PublishedRuleChoice published)
    {
        published = new([]);
        if (state.PendingRuleChoice is not { } p) return true;
        if (!HasRuleChoiceCheckpoint(state, p)) return false;
        if (ReplayRuleChoice(p) is not { Request: { } request } current
            || MatchStateHasher.HashValue(request) != MatchStateHasher.HashValue(p.Request)) return false;
        var resources = GetCompletedRuleChoiceResources(current.Frame);
        published = new(resources);
        var last = p.Answers.ToList().FindLastIndex(answer => answer.PrivateLook);
        var look = IsPrivateLook(p.Request) ? p : last < 0 ? null : p with { Answers = p.Answers.Take(last).ToArray() };
        if (look is not null)
        {
            if (KeepPrivateLook(look) is not { } kept) return false;
            published = new(resources, kept.Result?.Events, kept.ResourcesBefore);
            if (ReferenceEquals(look, p))
                return MatchStateHasher.HashValue(p.IfKept) == MatchStateHasher.HashValue(kept.Stop)
                    && SamePosition(WithoutRolePlaces(state), WithoutRolePlaces(kept.State));
        }
        if (p.IfKept is not null) return false;
        return SamePosition(state, PausedForRuleChoice(p.Origin, resources));
    }

    // A pending synchronous choice closes the priority window while the designated player confirms it.
    private static MatchState PausedForRuleChoice(MatchState origin, IReadOnlyList<RuleChoiceResourceStep> resources)
        => CommitRuleChoiceResources(origin, resources) with { PriorityPlayerId = null, PassedPriorityPlayerIds = [] };

    // Game statistics follow accepted events. The replay of a command reconstructs the gameplay state that produced them.
    private static bool SamePosition(MatchState state, MatchState expected)
        => MatchStateHasher.Hash(state with
        {
            Tick = expected.Tick, PendingRuleChoice = null, CurrentGameStats = expected.CurrentGameStats
        }) == MatchStateHasher.Hash(expected with { PendingRuleChoice = null });

    // Choose checks each stored answer as the command runs. The open question also has to match its full preview.
    internal static RuleChoiceContinuation? AskRuleChoiceAgain(RuleChoiceContinuation saved, MatchState origin,
        Func<MatchState, MatchState> renew)
    {
        var pending = saved with { Origin = origin };
        if (ReplayRuleChoice(pending) is not { Request: { } next }) return null;
        return Question(next) == Question(saved.Request) ? pending with { Request = next } : null;

        // An unanswered question can be renumbered. A recorded answer still has to match its full question id.
        string Question(RuleChoiceRequest request) => MatchStateHasher.HashValue(
            request with { Id = "", Preview = request.Preview is { } shown ? renew(shown) : null });
    }

    // One run of the command with the answers given so far: it stops at the next question or it completes.
    private static (RuleChoiceFrame Frame, RuleChoiceRequest? Request, ResolutionResult? Result)? ReplayRuleChoice(RuleChoiceContinuation pending)
    {
        // Rebuilding a choice consumes its question or result, never the intermediate player views.
        using var views = DeferredResolutionViews.DuringResolution();
        var frame = new RuleChoiceFrame(pending.Origin.InCommandOrder(), pending.Answers, pending) { SharedKeepScope = pending.SharedKeepScope };
        var previous = RuleChoices.Value; RuleChoices.Value = frame;
        try {
            var command = GameCommandJsonMapper.Map(pending.Command);
            frame.CommandType = command.CmdType;
            var result = new CoreRuleEngine().ResolveCoreAsync(frame.BeforeCompletion, pending.Intent,
                command, default).GetAwaiter().GetResult();
            return result.Accepted && frame.Complete ? (frame, null, result) : null;
        } catch (RuleChoiceRequired required) { return (frame, required.Request, null); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or JsonException or KeyNotFoundException or DamageNumericLimitException or ResourceNumericLimitException) { return null; }
        finally { RuleChoices.Value = previous; }
    }
}
