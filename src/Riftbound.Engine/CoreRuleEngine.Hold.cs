using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    private static readonly IReadOnlyDictionary<string, (string Kind, int Amount)> HeldRepresentatives =
        new Dictionary<string, (string, int)> {
            ["OGN·275/298"] = ("MINION", 1), ["OGN·280/298"] = ("DRAW", 1),
            ["OGN·281/298"] = ("RETURN_HERO", 1), ["OGN·283/298"] = ("BOON", 1),
            ["OGN·286/298"] = ("ACTIVATE_CONQUEST", 1), ["OGN·288/298"] = ("CHANNEL_OPTIONAL", 1), ["OGN·293/298"] = ("SEVEN_WIN", 7),
            ["OGN·066/298"] = ("SCORE", 1), ["OGN·067/298"] = ("RETURN_SELF", 1),
            ["SFD·058/221"] = ("LOOK_EQUIPMENT", 1),
            ["RAD·156/167"] = ("OPTIONAL_RETURN_SELF", 1),
            ["RAD·106/167"] = ("RETURN_SELF", 1),
            ["SFD·027/221"] = ("DRAW", 2), ["SFD·035/221"] = ("RETURN_PERMANENT", 1),
            ["SFD·089/221"] = ("ROBOT", 1), ["SFD·152/221"] = ("GOLD", 2),
            ["SFD·201/221"] = ("RENATA", 1), ["SFD·214/221"] = ("PAY_POWER_SCORE", 4), ["SFD·219/221"] = ("CHANNEL_ALL", 1),
            ["UNL-043/219"] = ("BOON_ALL", 1), ["UNL-060/219"] = ("DRAW", 1),
            ["UNL-087/219"] = ("BLUE_DELAYED_POWER", 1), ["UNL-193/219"] = ("VEX", 1),
            ["UNL-195/219"] = ("IVERN", 1), ["UNL-199/219"] = ("LEBLANC_DISCARD", 1), ["UNL-203/219"] = ("EXPERIENCE", 1), ["UNL-207/219"] = ("MOVE_BASE", 1),
            ["UNL-216/219"] = ("NEXT_ECHO", 1), ["UNL-219/219"] = ("UNIT_TAX", 1)
        };
    private static readonly Lazy<IReadOnlyDictionary<string, (string Kind, int Amount)>> HeldCards = new(() => {
        var groups = OfficialCardSourceIdentityGroups.BuildByRepresentativeCardNo(HeldRepresentatives.Keys);
        return HeldRepresentatives.SelectMany(pair => groups.GetValueOrDefault(pair.Key, [pair.Key])
                .Select(no => (no, pair.Value))).ToDictionary(x => x.no, x => x.Value, StringComparer.Ordinal);
    });
    private static (string Kind, int Amount)? HeldDefinition(string? cardNo) =>
        BattlefieldTriggerSpecRules.TryGetTrigger(cardNo, BattlefieldTriggerSpecRules.IsBattlefieldHeldBurnTrigger, out var burn) ? ("BURN", burn.MillCount!.Value) :
        BattlefieldTriggerSpecRules.TryGetTrigger(cardNo, BattlefieldTriggerSpecRules.IsBattlefieldHeldEmptyRuneScoreTrigger, out var emptyRune) ? ("EMPTY_RUNE_SCORE", emptyRune.ScoreAmount!.Value) :
        CardBehaviorRegistry.TryGetByCardNo(cardNo ?? "", out var linked) && linked.HeldPlaysLinkedExile ? (LinkedExileHeldKind, 0) :
        HeldCards.Value.TryGetValue(OfficialCardSourceIdentityGroups.NormalizeCardNo(cardNo), out var definition) ? definition : null;

    private static TriggerSpec? ExactOtherFriendlyHeldSpec(string cardNo)
        => UnitBattlefieldHeldTriggerSpecRules.TryGetTrigger(cardNo, trigger =>
            trigger.RequiredExactOtherFriendlyBattlefieldUnits is >= 0
            && trigger.Timing == TriggerTimings.BattlefieldHeld && trigger.TargetScope == TriggerTargetScopes.SourceUnit
            && (trigger.Kind == TriggerKinds.UnitBattlefieldHeldDraw && trigger.DrawCount is > 0
                || trigger.Kind == TriggerKinds.UnitBattlefieldHeldScore && trigger.ScoreAmount is > 0), out var spec) ? spec : null;

    internal static bool ValidExactOtherFriendlyHeldContext(MatchState state, HeldTriggerContext context,
        string effect, string controller, string source, string? cardNo)
    {
        if (context.Kind == LinkedExileHeldKind)
            return ValidLinkedExileHeldContext(state, context, effect, controller, source, cardNo);
        if (context.LinkedExile is not null) return false;
        if (context.Kind == DeploymentHeldKind)
            return ValidDeploymentHeldContext(state, context, effect, controller, source, cardNo);
        if (IsParsedUnitHeldContext(context)) return ValidParsedUnitHeld(state, context, effect, controller, source, cardNo);
        if (context.UnitSource is not null) return false;
        if (context.Deployment is not null) return false;
        var conditional = context.Kind is "EXACT_OTHER_DRAW" or "EXACT_OTHER_SCORE";
        if (context.Kind is "BURN" or "EMPTY_RUNE_SCORE") return HeldDefinition(context.CardNo) is { } burn
            && burn.Kind == context.Kind
            && context.Amount == burn.Amount && effect == "HOLD_" + context.Kind && cardNo == context.CardNo
            && controller == state.TurnPlayerId && state.Phase == MatchPhases.TurnStart && state.TurnStartStep == "CHANNEL"
            && context.Origin is null && context.RuleTextInstanceId is null && context.RequiredExactOtherFriendlyBattlefieldUnits is null
            && context.SourceGeneration >= 0 && source == context.BattlefieldObjectId
            && BattlefieldLocalRules.Battlefield(state, source) is { } battlefield && battlefield.CardNo == context.CardNo
            && battlefield.ObjectGeneration >= context.SourceGeneration;
        if (!conditional) return context.RequiredExactOtherFriendlyBattlefieldUnits is null
            && (context.Origin is null ? context.RuleTextInstanceId is null
                : context.RuleTextInstanceId == $"ATTACHED:{context.Origin.Equipment.ObjectId}:{context.Origin.Equipment.Generation}:{context.Origin.Revision}"
                    && AttachedRuleTextRules.ValidCaptured(state, context.Origin, source, context.SourceGeneration, context.CardNo));
        var spec = ExactOtherFriendlyHeldSpec(context.CardNo);
        return spec is not null && context.Kind == (spec.DrawCount is > 0 ? "EXACT_OTHER_DRAW" : "EXACT_OTHER_SCORE")
            && context.Amount == (spec.DrawCount ?? spec.ScoreAmount) && context.RequiredExactOtherFriendlyBattlefieldUnits == spec.RequiredExactOtherFriendlyBattlefieldUnits
            && effect == "HOLD_" + context.Kind && cardNo == context.CardNo && IsHeldCaptureTiming(state, context, controller)
            && context.RuleTextInstanceId == (context.Origin is { } origin
                ? $"ATTACHED:{origin.Equipment?.ObjectId}:{origin.Equipment?.Generation}:{origin.Revision}"
                : $"PRINTED:{source}:{context.SourceGeneration}")
            && context.SourceGeneration >= 0 && !string.IsNullOrWhiteSpace(source)
            && (!state.CardObjects.TryGetValue(source, out var current) || context.SourceGeneration <= current.ObjectGeneration)
            && BattlefieldLocalRules.Battlefield(state, context.BattlefieldObjectId) is not null
            && AttachedRuleTextRules.ValidCaptured(state, context.Origin, source, context.SourceGeneration, context.CardNo);
    }

    private static string[] HeldUnitsAt(MatchState state, string field, string? controller = null) => state.CardObjects
        .Where(e => e.Value.Tags.Contains(CardObjectTags.UnitCard) && !e.Value.IsFaceDown && IsObjectOnField(state.PlayerZones, e.Key)
            && (controller is null || e.Value.ControllerId == controller)
            && state.ObjectLocations.TryGetValue(e.Key, out var location) && location.Zone == MoveUnitBattlefieldZone
            && location.BattlefieldObjectId == field).Select(e => e.Key).Order(StringComparer.Ordinal).ToArray();

    private static MatchState QueueHeldAbilities(MatchState state, IReadOnlyList<string> fields, List<GameEvent> events,
        string? aliasPlayer = null, IReadOnlySet<string>? aliasUnits = null, string eventKind = "BATTLEFIELD_HELD",
        NamedConquestActivationOrigin? activation = null)
    {
        var queue = state.TriggerQueue.ToList();
        var delayed = state.DelayedResourceGains.ToList();
        var player = aliasPlayer ?? state.TurnPlayerId;
        var frame = RuleChoices.Value;
        var unitEventOrdinal = frame?.UnitEventOrdinal ?? 0;
        foreach (var field in fields)
        {
            var units = HeldUnitsAt(state, field, player);
            var copies = aliasUnits is null ? HeldEffectCopies(state, field, player)
                : activation is null ? ResolveUnitConquestEffectRepeatCount(state.PlayerZones, state.CardObjects,
                    state.ObjectLocations, player, field, eventKind) : 1;
            var selectedUnits = aliasUnits is null ? units : units.Where(aliasUnits.Contains).ToArray();
            foreach (var observation in CaptureUnitEvents(state.PlayerZones, state.CardObjects, selectedUnits, "HOLD")
                .Where(o => aliasUnits is null || !UnitEventTimingMatches(o.Context.Timing, "CONQUEST"))
                .Select(o => CaptureTriggeredUnitEventBattlefield(state, o, field)))
                for (var copy = 0; copy < copies; copy++)
                {
                    var trigger = UnitEventTrigger(observation, frame?.CompletionTick ?? state.Tick,
                        unitEventOrdinal++, eventKind);
                    Add(trigger);
                }
            var equipment = state.CardObjects.Values.Where(c => !c.IsFaceDown && c.Tags.Contains(CardObjectTags.EquipmentCard)
                && IsObjectOnField(state.PlayerZones, c.ObjectId) && c.ControllerId == player
                && state.ObjectLocations.TryGetValue(c.ObjectId, out var at) && at.Zone == "BATTLEFIELD" && at.BattlefieldObjectId == field)
                .Select(c => c.ObjectId);
            var sources = aliasUnits is null
                ? new[] { field }.Concat(units).Concat(equipment).Concat(state.PlayerZones[player].LegendZone).Distinct().ToArray()
                : selectedUnits;
            foreach (var source in sources)
            {
                if (!state.CardObjects.TryGetValue(source, out var card) || card.IsFaceDown
                    || (source != field && card.ControllerId != player)) continue;
                var abilities = new List<(string Kind, int Amount, RuleTextInstance? Instance, int? ExactCount)>();
                foreach (var instance in AttachedRuleTextRules.Instances(state, card))
                    if (HeldDefinition(instance.CardNo) is { } definition
                    && definition.Kind != LinkedExileHeldKind
                    && (aliasUnits is null || definition.Kind != "EXPERIENCE")
                    && (definition.Kind != "SEVEN_WIN" || units.Length >= definition.Amount)
                    && (definition.Kind != "EMPTY_RUNE_SCORE" || state.PlayerZones[player].RuneDeck.Count == 0)
                    && (definition.Kind != "RETURN_HERO" || ChosenChampionRules.CanReturnToChampionZone(state, player)))
                        abilities.Add((definition.Kind, definition.Amount, instance.Origin is null ? null : instance, null));
                foreach (var instance in AttachedRuleTextRules.Instances(state, card))
                    if (CardBehaviorRegistry.TryGetByCardNo(instance.CardNo, out var linkedBehavior) && linkedBehavior.HeldPlaysLinkedExile)
                        abilities.Add((LinkedExileHeldKind, 0, instance, null));
                if (aliasUnits is null && units.Contains(source) && CurrentHuntAmount(card) is > 0 and var hunt)
                    abilities.Add(("EXPERIENCE", hunt, null, null));
                if (units.Contains(source))
                    foreach (var instance in AttachedRuleTextRules.Instances(state, card))
                        if (ExactOtherFriendlyHeldSpec(instance.CardNo) is { } exact
                            && HasExactOtherFriendlyBattlefieldUnitCount(state, card, exact.RequiredExactOtherFriendlyBattlefieldUnits))
                            abilities.Add((exact.DrawCount is > 0 ? "EXACT_OTHER_DRAW" : "EXACT_OTHER_SCORE",
                                exact.DrawCount ?? exact.ScoreAmount!.Value, instance, exact.RequiredExactOtherFriendlyBattlefieldUnits));
                if (units.Contains(source))
                    foreach (var capture in CaptureSourceUnitTokens(state.PlayerZones, state.CardObjects, card, player, "HOLD", field))
                        for (var copy = 0; copy < copies; copy++) {
                            var context = capture with { CapturedTick = RuleChoices.Value?.CompletionTick ?? state.Tick };
                            var tokenTrigger = new TriggerQueueItemState($"source-token-held-{state.Tick}-{source}-{context.Origin?.Equipment.ObjectId}-{copy}",
                                player, source, SourceUnitTokenEffect, eventKind) {
                                SourceCardNo = context.CardNo, SourceUnitTokens = context };
                            Add(tokenTrigger);
                        }
                if (units.Contains(source))
                    foreach (var instance in AttachedRuleTextRules.Instances(state, card))
                        if (UnitHeldSpec(instance.CardNo) is { } held
                            && (held.RequiresControlledFaceDownCardHere != true || ControlsFaceDownCardHere(state, player, field)))
                            for (var copy = 0; copy < copies; copy++)
                            {
                                var trigger = CaptureUnitHeld(state, source, player, field, card, instance, held, copy);
                                Add(trigger);
                            }
                if (units.Contains(source))
                    foreach (var instance in AttachedRuleTextRules.Instances(state, card))
                        if (HeldInsightSpec(instance.CardNo) is { RevealCount: > 0 } insight)
                            for (var copy = 0; copy < copies; copy++)
                            {
                                var trigger = new TriggerQueueItemState($"held-insight-{state.TurnNumber}-{state.Tick}-{field}-{instance.Id}-{copy}",
                                    player, source, InsightTriggerEffect, eventKind) {
                                    InsightContext = new(instance.CardNo, player, insight.RevealCount.Value, card.ObjectGeneration, "HELD", field,
                                        Origin: instance.Origin, SourceTokenFactoryCardNo: card.TokenFactoryCardNo), SourceCardNo = instance.CardNo };
                                Add(trigger);
                            }
                foreach (var ability in abilities)
                    for (var copy = 0; copy < copies; copy++)
                    {
                        var id = $"held-{state.TurnNumber}-{state.Tick}-{field}-{source}-{ability.Kind}-{copy}"
                            + (ability.Instance is null ? "" : "-" + ability.Instance.Id);
                        if (ability.Kind == "BLUE_DELAYED_POWER")
                        {
                            var gain = new DelayedResourceGain(id, player, source, ability.Instance?.CardNo ?? card.CardNo ?? "",
                                field, state.TurnNumber + (state.Phase == MatchPhases.TurnStart && player == state.TurnPlayerId ? 0 : 1), ability.Amount) {
                                TimingAlias = aliasUnits is null ? null : CaptureTimingAlias(state, source, player, field,
                                    frame?.CompletionTick ?? state.Tick, "HOLD", activation) };
                            delayed.Add(gain);
                            events.Add(new("DELAYED_ABILITY_CREATED", "已登记下一个主阶段的资源技能",
                                new Dictionary<string, object?> { ["triggerId"] = id, ["controllerId"] = player,
                                    ["sourceObjectId"] = source, ["battlefieldObjectId"] = field,
                                    ["timingCaptureHash"] = DelayedTimingCaptureHash(gain) }));
                        }
                        else
                        {
                            var trigger = new TriggerQueueItemState(id, player, source, "HOLD_" + ability.Kind, eventKind) {
                                HeldContext = new(ability.Instance?.CardNo ?? card.CardNo ?? "", field, ability.Kind, ability.Amount, card.ObjectGeneration, ability.ExactCount, ability.Instance?.Origin, ability.Instance?.Id) {
                                    LinkedExile = ability.Kind == LinkedExileHeldKind ? new(
                                        new(new(source, card.ObjectGeneration), card.CardNo!, card.CopyFaceTransitions?.Count ?? 0, card.TokenFactoryCardNo),
                                        new(field, state.CardObjects[field].ObjectGeneration), player, state.Tick) : null },
                                SourceCardNo = ability.Instance?.CardNo };
                            Add(trigger);
                        }
                    }
            }
            if (aliasUnits is null)
                foreach (var conquest in CaptureConquestAliasesForHold(state, player, field, frame?.CompletionTick ?? state.Tick))
                    Add(conquest);

            void Add(TriggerQueueItemState trigger)
            {
                if (aliasUnits is not null)
                    trigger = trigger with { TriggeredByEventKind = eventKind,
                        TimingAlias = CaptureTimingAlias(state, trigger.SourceObjectId, player, field,
                            frame?.CompletionTick ?? state.Tick, "HOLD", activation) };
                queue.Add(trigger);
                var source = GameEventText.ObjectName(state, trigger.SourceObjectId, "卡牌");
                events.Add(BuildTriggerQueuedEvent(trigger, $"{source}的据守技能触发"));
            }
        }
        if (frame is not null) frame.UnitEventOrdinal = unitEventOrdinal;
        var result = state with { TriggerQueue = queue, DelayedResourceGains = delayed };
        return aliasUnits is null ? QueueDeploymentHeldAbilities(result, fields, events) : result;
    }

    private static StackResolutionResult ResolveHeldStackItem(MatchState state, StackItemState item)
    {
        var context = item.HeldContext!;
        if (context.Kind == LinkedExileHeldKind) return ResolveLinkedExileHeld(state, item);
        if (IsParsedUnitHeldContext(context)
            && !ValidParsedUnitHeld(state, context, item.EffectKind, item.ControllerId, item.SourceObjectId, item.CardNo))
            throw new InvalidOperationException("Invalid captured unit Hold effect.");
        if (context.Kind == DeploymentHeldKind) return ResolveDeploymentHeld(state, item);
        if (context.Kind == UnitHeldEquipmentKind) return ResolveUnitHeldEquipment(state, item);
        if (LeadingTriggerCost(item) is not null && item.TriggerCost is null) return NoopStackResolutionResult(state);
        if (context.Kind is "IVERN" or "BRUSH_RETURN") return ResolveBattlefieldReplacement(state, item);
        if (context.Kind == "LEBLANC_DISCARD") return ResolveDiscardTokenCreation(state, item);
        if (context.Kind == "LOOK_EQUIPMENT" && TryGetDeckChoiceBehavior(state,item, out var deckBehavior))
        {
            if (!item.DeckChoiceCompleted) return BeginDeckChoice(state, item, deckBehavior);
            return new(state.PlayerZones, state.CardObjects, state.PlayerScores, state.PlayerExperience, state.RunePools,
                state.UntilEndOfTurnEffects, null,
                [new("TRIGGER_RESOLVED", "据守查看装备技能结算完成", new Dictionary<string, object?>
                    { ["sourceObjectId"] = item.SourceObjectId, ["controllerId"] = item.ControllerId,
                      ["effectKind"] = item.EffectKind, ["battlefieldObjectId"] = context.BattlefieldObjectId })],
                [], null, [], null, [], state.RngCursor);
        }
        var zones = NormalizeZonesForSeats(state);
        var cards = state.CardObjects.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        var scores = state.PlayerScores;
        var pools = state.RunePools.ToDictionary(e => e.Key, e => e.Value);
        var experience = NormalizeExperienceForSeats(state);
        var effects = state.UntilEndOfTurnEffects;
        var player = item.ControllerId;
        var visibleSource = ResolutionResult.VisibleObjectIdForViewer(state, item.SourceObjectId, ProjectionViewers.Spectator);
        var field = context.BattlefieldObjectId;
        var events = new List<GameEvent>();
        var triggers = new List<TriggerQueueItemState>();
        var rng = state.RngCursor;
        IReadOnlyList<DelayedResourceGain>? delayedResources = null;
        string? winner = null;
        PendingPaymentState? payment = null;
        var sourceExists = cards.TryGetValue(item.SourceObjectId, out var source)
            && source.ObjectGeneration == context.SourceGeneration
            && (IsObjectOnField(zones, item.SourceObjectId) || zones[player].LegendZone.Contains(item.SourceObjectId));
        var resolvedTarget = HasHeldTargetConfirmation(item) ? HeldResolvedTarget(state, item) : null;
        if (HasHeldTargetConfirmation(item) && resolvedTarget is null) return Result();
        var action = GameEventText.StackAction(state, item);
        events.Add(new("TRIGGER_RESOLVED", context.Kind == "EXPERIENCE" ? $"{action}结算" : $"{action}因据守结算", new Dictionary<string, object?> {
            ["triggerId"] = item.StackItemId, ["controllerId"] = player, ["sourceObjectId"] = visibleSource,
            ["effectKind"] = item.EffectKind, ["battlefieldObjectId"] = field }));
        switch (context.Kind)
        {
            case "ACTIVATE_CONQUEST":
                var activated = CaptureNamedUnitConquestAbilities(state, item, state.Tick + 1);
                triggers.AddRange(activated.Triggers); events.AddRange(activated.Triggers.Select(BuildTriggerQueuedEvent));
                events.AddRange(activated.AdditionalEvents); delayedResources = activated.DelayedResourceGains;
                events[0] = events[0] with { Payload = new Dictionary<string, object?>(events[0].Payload) {
                    ["sourceGeneration"] = context.SourceGeneration, ["sourceCardNo"] = context.CardNo } };
                break;
            case "DRAW": case "EXACT_OTHER_DRAW": Draw(context.Amount); break;
            case "BURN":
                var burned = ApplyBurnToPlayer(state, zones, cards, scores, player, context.Amount, rng, item, events);
                scores = burned.PlayerScores; winner = burned.WinnerPlayerId; rng = burned.RngCursor;
                break;
            case "MINION": case "ROBOT":
                CreateBattlefieldUnitTokensInBase(state.PlayerExperience, zones, cards, player, item.SourceObjectId,
                    context.Kind == "MINION" ? "随从" : "机器人", context.Kind == "MINION" ? 1 : 3, context.Amount + AdditionalUnitTokens(item), item.EffectKind, events, effects, item);
                break;
            case "GOLD": case "RENATA":
                for (var i = 0; i < context.Amount; i++)
                    CreateLegendEquipmentToken(zones, cards, player, item.SourceObjectId, item.EffectKind, "金币",
                        [CardObjectTags.EquipmentCard, "金币", "反应"], true, events);
                break;
            case "VEX":
                Draw(1); break;
            case "CHANNEL_ALL": case "CHANNEL_OPTIONAL": case UnitHeldRuneKind:
                foreach (var recipient in context.Kind == "CHANNEL_ALL" ? state.Seats.Keys.Order().ToArray() : new[] { player })
                {
                    var called = context.Kind == UnitHeldRuneKind
                        ? ApplyRuneCall(zones, cards, recipient, context.Amount, originalExhausted: false)
                        : CallRunes(zones, cards, recipient, context.Amount);
                    events.Add(new("RUNES_CALLED", context.Kind == UnitHeldRuneKind ? "据守技能召出活跃符文" : "据守技能召出休眠符文", new Dictionary<string, object?> {
                        ["playerId"] = recipient, ["sourceObjectId"] = visibleSource,
                        ["count"] = called.CalledRuneObjectIds.Count, ["runeObjectIds"] = called.CalledRuneObjectIds }));
                }
                break;
            case "EXPERIENCE":
                experience = GainExperience(experience, player, context.Amount, item, events, item.SourceObjectId, context.CardNo);
                effects = MarkPlayersWhoGainedExperienceThisTurn(effects, events);
                break;
            case "BOON": case "BOON_ALL":
                foreach (var id in context.Kind == "BOON" ? new[] { resolvedTarget! } : HeldUnitsAt(state, field))
                    GrantLegendBoon(cards, id, player, item.SourceObjectId, item.EffectKind, events, zones);
                break;
            case "OPTIONAL_RETURN_SELF":
                if (sourceExists && RuleChoices.Value!.Choose(player, "可以让此牌返回所属手牌。",
                    [new("RETURN", "返回手牌", [item.SourceObjectId]), new("KEEP", "留在场上")], kind: "HOLD_RETURN") == "RETURN")
                    ReturnToHand(item.SourceObjectId);
                break;
            case "RETURN_SELF": if (sourceExists) ReturnToHand(item.SourceObjectId); break;
            case "RETURN_PERMANENT": ReturnToHand(resolvedTarget!); break;
            case "RETURN_HERO":
                var hero = resolvedTarget!; zones[player] = zones[player] with { Graveyard = RemoveFromZone(zones[player].Graveyard, hero), ChampionZone = [hero] };
                ResetCardOutsidePlay(zones, cards, hero, cards[hero], player);
                events.Add(new("HERO_RETURNED_TO_CHAMPION_ZONE", "英雄从废牌堆返回英雄区域", new Dictionary<string,object?> {
                    ["playerId"] = player, ["sourceObjectId"] = item.SourceObjectId, ["targetObjectId"] = hero }));
                break;
            case "MOVE_BASE":
                var target = resolvedTarget!;
                var controller = cards[target].ControllerId!;
                var locations = ReconcileObjectLocations(state.ObjectLocations, zones);
                var moved = MoveFieldUnitsToChosenLocation(state, zones, cards, locations, pools, item,
                    [target], "BASE:" + controller, events);
                if (moved.Length != 0) cards[target] = cards[target] with { IsAttacking = false, IsDefending = false };
                break;
            case "PAY_POWER_SCORE":
            case "SCORE":
            case "EXACT_OTHER_SCORE":
            case UnitHeldHiddenScoreKind:
                var scoreAmount = context.Kind == "PAY_POWER_SCORE" ? 1 : context.Amount;
                if (TryPreventPointGain(state, player, scoreAmount, item.EffectKind, item.SourceObjectId, events, zones, cards)) break;
                var nextScores = scores.ToDictionary(e => e.Key, e => e.Value); nextScores[player] += scoreAmount; scores = nextScores;
                if (nextScores[player] >= EffectiveWinningScore(state)) winner = player;
                events.Add(new("SCORE_GAINED", "据守技能获得分数", new Dictionary<string, object?> { ["playerId"] = player, ["amount"] = scoreAmount, ["score"] = nextScores[player], ["sourceObjectId"] = visibleSource }));
                break;
            case "EMPTY_RUNE_SCORE":
                if (state.PlayerZones.GetValueOrDefault(player)?.RuneDeck.Count == 0)
                {
                    if (TryPreventPointGain(state, player, context.Amount, item.EffectKind, item.SourceObjectId, events, zones, cards)) break;
                    var emptyScores = scores.ToDictionary(e => e.Key, e => e.Value);
                    emptyScores[player] += context.Amount;
                    scores = emptyScores;
                    if (emptyScores[player] >= EffectiveWinningScore(state)) winner = player;
                    events.Add(new("SCORE_GAINED", "符文牌堆为空时据守获得分数", new Dictionary<string, object?> {
                        ["playerId"] = player, ["amount"] = context.Amount, ["score"] = emptyScores[player],
                        ["sourceObjectId"] = item.SourceObjectId, ["battlefieldId"] = field }));
                }
                break;
            case "SEVEN_WIN":
                if (HeldUnitsAt(state, field, player).Length >= context.Amount) {
                    winner = player;
                    events.Add(new("MATCH_WON", "宏伟广场据守条件达成", new Dictionary<string,object?> {
                        ["winnerPlayerId"] = player, ["reason"] = "BATTLEFIELD_HELD_SEVEN_UNITS_WIN",
                        ["battlefieldObjectId"] = field, ["requiredUnitCount"] = context.Amount }));
                }
                break;
            case "NEXT_ECHO":
                effects = EchoCostRules.AddBaseCostGrant(effects, player);
                break;
            case "UNIT_TAX": effects = AddUntilEndOfTurnEffect(effects, BuildBattlefieldHeldUnitCostIncreaseEffectId(player, context.Amount)); break;
            default: throw new InvalidOperationException($"Unimplemented captured Hold effect: {context.Kind}");
        }
        return Result();

        void Draw(int count)
        {
            var draw = ApplyDrawToPlayer(state, zones, cards, scores, player, count, rng, events, deferNormalVictory: true);
            scores = draw.PlayerScores; rng = draw.RngCursor; winner = draw.WinnerPlayerId;
        }
        void ReturnToHand(string id)
        {
            if (!cards.TryGetValue(id, out var card)) return;
            var owner = NonFieldDestinationOwner(zones, card, player);
            CaptureFieldDeparture(zones, cards, id);
            DetachEquipmentFromRemovedHost(cards, id);
            foreach (var p in zones.Keys.ToArray()) zones[p] = zones[p] with { Base = RemoveFromZone(zones[p].Base, id),
                Battlefields = RemoveFromZone(zones[p].Battlefields, id), Graveyard = RemoveFromZone(zones[p].Graveyard, id) };
            zones[owner] = zones[owner] with { Hand = zones[owner].Hand.Concat([id]).ToArray() };
            ResetCardOutsidePlay(zones, cards, id, card, owner);
            events.Add(new("CARD_RETURNED_TO_HAND", "据守效果将卡牌返回所属手牌", new Dictionary<string,object?> {
                ["playerId"] = owner, ["sourceObjectId"] = item.SourceObjectId, ["targetObjectId"] = id }));
        }
        IReadOnlyDictionary<string, ObjectLocationState> HoldResultLocations()
        {
            var locations = ReconcileObjectLocations(state.ObjectLocations, zones);
            foreach (var created in events.Where(e => e.Kind is "UNIT_TOKEN_CREATED" or "BATTLEFIELD_TOKEN_CREATED"))
                if (created.Payload.TryGetValue("tokenObjectId", out var token) && token is string tokenId
                    && created.Payload.TryGetValue("destinationZone", out var zone) && zone is string destination)
                    locations[tokenId] = new(player, destination, destination == "BATTLEFIELD" ? field : null);
            return locations;
        }
        StackResolutionResult Result() => new(zones, cards, scores, experience, pools, effects, winner,
            events, [], null, [], null, triggers, rng, PendingPayment: payment,
            ObjectLocations: HoldResultLocations(), DelayedResourceGains: delayedResources);
    }

}
