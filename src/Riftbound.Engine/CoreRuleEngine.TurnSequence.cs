using Riftbound.Contracts;

namespace Riftbound.Engine;

// Captured when the ability triggers. Its controller and battlefield do not follow
// later source control changes, movement, or departure (CN 390–392).
public sealed record HeldTriggerContext(string CardNo, string BattlefieldObjectId, string Kind,
    int Amount = 0, long SourceGeneration = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? RequiredExactOtherFriendlyBattlefieldUnits = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    RuleTextInstanceBinding? Origin = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? RuleTextInstanceId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    HeldUnitSource? UnitSource = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DeploymentHoldOrigin? Deployment { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LinkedExileHeldOrigin? LinkedExile { get; init; }
}
public sealed record HeldUnitSource(long CapturedTick, long FaceRevision, string FaceCardNo,
    string? TokenFactoryCardNo = null, bool Ceased = false);
public sealed partial record DelayedResourceGain(string Id, string ControllerId, string SourceObjectId,
    string SourceCardNo, string BattlefieldObjectId, int DueTurn, int Power);

public sealed partial class CoreRuleEngine
{
    // CN 315.1–4. The cursor names the next task. While a chain or battle
    // runs, START follows readying, SCORE and CHANNEL follow the two beginning
    // steps, DRAW follows channeling, and S5_DRAW and MAIN belong to the draw.
    private static bool IsOwnBeginningPhase(MatchState state, string controller)
        => state.Phase == MatchPhases.TurnStart && state.TurnPlayerId == controller
            && state.TurnStartStep is "SCORE" or "CHANNEL";

    private static ResolutionResult ResolveTurnStart(MatchState state, bool advanceTick = true)
    {
        var next = state with { Tick = state.Tick + (advanceTick ? 1 : 0), Phase = MatchPhases.TurnStart,
            TurnStartStep = state.TurnStartStep ?? "READY", ActivePlayerId = state.TurnPlayerId };
        return new(true, null, next, [new("TURN_START_BEGAN", "开始回合流程",
            new Dictionary<string, object?> { ["turnPlayerId"] = state.TurnPlayerId })],
            ResolutionResult.BuildSnapshots(next), BuildCorePrompts(next));
    }

    private static ResolutionResult AdvanceTurnStartSequence(MatchState before, ResolutionResult result, int eventOffset)
    {
        if (!result.Accepted) return result;
        var state = result.State;
        var events = result.Events.ToList();
        while (state.Status == MatchStatuses.InProgress && state.TurnStartStep is not null
            && !IsChainUnfinished(state) && !IsResolvingBattlefield(state))
        {
            // CN 323.5 precedes each step, in particular Hold after beginning abilities.
            var cleanup = ClearUnoccupiedBattlefieldControl(before, result with { State = state, Events = [] },
                eventOffset + events.Count);
            state = cleanup.State;
            events.AddRange(cleanup.Events);
            // CN 323.7–12 precedes the next task, including 315.2.b. Leave
            // TurnStartStep pointing at that task until the last contest ends.
            if (MustWaitBeforeTurnStep(state)) break;
            var stepStart = state;
            var stepEventIndex = events.Count;
            var player = state.TurnPlayerId;
            var zones = NormalizeZonesForSeats(state);
            var cards = state.CardObjects.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
            switch (state.TurnStartStep)
            {
                case "READY":
                    events.AddRange(ReadyTurnPlayerObjectsAtTurnStart(zones, cards, player).Events);
                    state = state with { CardObjects = cards, TurnStartStep = "START" };
                    break;
                case "START":
                    state = state with { PlayerScores = NormalizeScoresForSeats(state), TurnStartStep = "SCORE" };
                    state = ApplyOpeningRoleDraw(state, events);
                    if (state.Status == MatchStatuses.Finished) break;
                    state = QueueEphemeralStartAbilities(state, events);
                    state = QueueBattlefieldStartAbilities(state, events);
                    state = QueueBeginningDrawAbilities(state, events);
                    state = QueueBeginningRecycleAbilities(state, events);
                    state = QueueBeginningRuneAbilities(state, events);
                    state = QueueBeginningUnitEventAbilities(state, events);
                    break;
                case "SCORE":
                    if (state.WinnerPlayerId is null)
                    {
                        // Capture actual Hold actions before points change. Point prevention and draw replacement retain Hold.
                        var heldFields = zones.Values.SelectMany(z => z.Battlefields).Distinct(StringComparer.Ordinal)
                            .Where(id => cards.TryGetValue(id, out var card) && IsBattlefieldCardObject(card)
                                && EffectiveFieldControllerId(zones, id, card) == player
                                && !BattlefieldScoredThisTurn(state.UntilEndOfTurnEffects, id, player)
                                && !TryBuildBattlefieldScorePreventedEvent(state, player, "BATTLEFIELD_HELD_SCORE", [id], out _))
                            .Order(StringComparer.Ordinal).ToArray();
                        var heldScore = ApplyBattlefieldHeldScoresAtTurnStart(state, zones, cards, player);
                        events.AddRange(heldScore.Events);
                        state = state with { PlayerScores = heldScore.PlayerScores, WinnerPlayerId = heldScore.WinnerPlayerId,
                            UntilEndOfTurnEffects = heldScore.UntilEndOfTurnEffects, PlayerZones = zones, CardObjects = cards,
                            RngCursor = heldScore.RngCursor ?? state.RngCursor };
                        if (state.WinnerPlayerId is null)
                        {
                            state = QueueHeldAbilities(state, heldFields, events);
                            state = QueueOpponentHoldUnitEvents(state, heldFields, events);
                        }
                    }
                    state = state with { TurnStartStep = "CHANNEL", Status = state.WinnerPlayerId is null ? state.Status : MatchStatuses.Finished };
                    break;
                case "CHANNEL":
                    var runes = ApplyRuneCall(zones, cards, player, RuneCallCount(state), originalExhausted: false, maximumCount: StageRuneCallLimit(state)).CalledRuneObjectIds;
                    var locations = ReconcileObjectLocations(state.ObjectLocations, zones);
                    foreach (var id in runes) locations[id] = new(player, MoveUnitBaseZone);
                    events.Add(new("RUNES_CALLED", $"召出 {runes.Count} 张符文", new Dictionary<string, object?> { ["playerId"] = player, ["count"] = runes.Count }));
                    state = state with { PlayerZones = zones, CardObjects = cards, ObjectLocations = locations, TurnStartStep = "DRAW" };
                    break;
                case "DRAW":
                case "S5_DRAW":
                    if (state.TurnStartStep == "DRAW" && ActiveFieldCardBehaviors(zones, cards, player).Any(b => b.SkipsDrawPhase)) {
                        events.Add(new("DRAW_PHASE_SKIPPED", "卡牌效果跳过抽牌阶段", new Dictionary<string, object?> { ["playerId"] = player }));
                        state = state with { TurnStartStep = "MAIN" }; break;
                    }
                    var secondOpeningDraw = IsSecondActionPlayersFirstTurn(state);
                    if (state.TurnStartStep == "DRAW" && secondOpeningDraw
                        && CityOpeningRules.Rule(state) == OpeningRules.S5CityMode2)
                    {
                        state = BeginCityOpeningInsight(state, events);
                        break;
                    }
                    var draw = DrawCards(state, cards, player, zones[player], secondOpeningDraw
                        && CityOpeningRules.Rule(state) == OpeningRules.S5CityMode1 ? 2 : 1);
                    zones[player] = zones[player] with { MainDeck = draw.MainDeck, Graveyard = draw.Graveyard,
                        Hand = zones[player].Hand.Concat(draw.DrawnCards).ToArray() };
                    events.AddRange(BuildTurnStartEvents(state, 0, draw, []).Where(e => e.Kind is not
                        ("TURN_START_BEGAN" or "RUNES_CALLED" or "RUNE_POOL_CLEARED" or "MAIN_PHASE_BEGAN")));
                    state = state with { PlayerZones = zones, CardObjects = cards, PlayerScores = draw.PlayerScores, RngCursor = draw.RngCursor,
                        WinnerPlayerId = draw.WinnerPlayerId, Status = draw.WinnerPlayerId is null ? state.Status : MatchStatuses.Finished,
                        ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, zones), TurnStartStep = "MAIN" };
                    break;
                case "MAIN":
                    var pools = ClearRunePools(state).ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
                    events.Add(new("RUNE_POOL_CLEARED", "所有玩家的符文池已清空", new Dictionary<string, object?> { ["playerIds"] = state.Seats.Keys.Order().ToArray() }));
                    events.Add(CapturePhaseCardEvents(new("MAIN_PHASE_BEGAN", "进入主阶段",
                        new Dictionary<string, object?> { ["turnPlayerId"] = player }), zones, cards, player, "MAIN"));
                    var due = state.DelayedResourceGains.Where(d => d.ControllerId == player && d.DueTurn <= state.TurnNumber).ToArray();
                    foreach (var delayed in due)
                    {
                        var pool = pools.GetValueOrDefault(delayed.ControllerId, RunePool.Empty);
                        pools[delayed.ControllerId] = pool with { Power = pool.Power + delayed.Power };
                        events.Add(new("POWER_GAINED", "延迟资源技能获得符能", new Dictionary<string, object?> {
                            ["playerId"] = delayed.ControllerId,
                            ["sourceObjectId"] = ResolutionResult.VisibleObjectIdForViewer(state, delayed.SourceObjectId, ProjectionViewers.Spectator),
                            ["sourceCardNo"] = delayed.SourceCardNo, ["triggerId"] = delayed.Id,
                            ["generatedPower"] = delayed.Power, ["power"] = delayed.Power, ["resourceLifecycle"] = "rune-pool" }));
                    }
                    state = state with { RunePools = pools, DelayedResourceGains = state.DelayedResourceGains.Except(due).ToArray(),
TurnStartStep = null, Phase = MatchPhases.Main,
                        TimingState = TimingStates.NeutralOpen, ActivePlayerId = player, PriorityPlayerId = null,
                        PassedPriorityPlayerIds = [], FocusPlayerId = null };
                    state = QueueNextMainUnitEvents(state, events);
                    break;
                default: throw new InvalidOperationException($"Unknown turn-start continuation: {state.TurnStartStep}");
            }
            var collected = QueueSourceReadied(RecordDeathObservers(stepStart, RecordDrawTriggers(stepStart, QueueBattlefieldReturnTriggers(new(true, null, state, events.Skip(stepEventIndex).ToArray(), ResolutionResult.BuildSnapshots(state), BuildCorePrompts(state))))));
            collected = QueueUnitEvents(stepStart, collected);
            collected = QueueSelfActionObservers(stepStart, collected);
            collected = QueueSourceUnitTokens(stepStart, collected);
            collected = QueueOwnedBanishObservers(collected);
            collected = AdvanceObservedDeckPlays(BindDeckConfirmationOrder(stepStart, CollectObservedDeckPlays(collected)));
            // The might of a unit can depend on the points scored in these steps, which come after the command itself was looked at.
            collected = RecordMightyTransitions(stepStart, collected);
            var published = PrepareTriggerConfirmation(PublishPendingTriggers(collected));
            events.RemoveRange(stepEventIndex, events.Count - stepEventIndex);
            before = stepStart;
            state = published.State; events.AddRange(published.Events);
        }
        return result with { State = state, Events = events, Snapshots = ResolutionResult.BuildSnapshots(state), Prompts = BuildCorePrompts(state) };
    }
}
