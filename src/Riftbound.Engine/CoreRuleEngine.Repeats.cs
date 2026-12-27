using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    private static bool TryBuildRepeatExecutions(MatchState state, PlayerIntent intent, PlayCardCommand command,
        CardBehaviorDefinition behavior, IReadOnlyList<string> targets, int count,
        out IReadOnlyList<SpellExecutionState>? executions, out string error)
    {
        executions = null;
        error = "回响的逐次选择数量、模式或目标不合法。";
        if (behavior.SpellModes is not null) return true;
        if (count < 2 || !SupportsSeparateExecution(behavior))
            return command.RepeatChoices is not { Count: > 0 };
        var choices = command.RepeatChoices is { Count: > 0 } supplied ? supplied
            : Enumerable.Range(1, count - 1).Select(_ => new SpellRepeatChoice(command.Mode, targets)).ToArray();
        if (choices.Count != count - 1) return false;
        SpellExecutionState Capture(CardBehaviorDefinition definition, IReadOnlyList<string> ids, IReadOnlyList<string>? destinations, string? destination)
            => new(definition.EffectKind, ids, ids.Distinct(StringComparer.Ordinal)
                .Where(state.CardObjects.ContainsKey).ToDictionary(id => id, id => state.CardObjects[id].ObjectGeneration), destinations,
                DeclaredPlayDestination(state, definition, command with { TargetObjectIds = ids, Destination = destination ?? string.Empty }),
                definition.MovesTargetsToChosenLocation ? intent.PlayerId : null);
        var result = new List<SpellExecutionState> { Capture(behavior, targets, command.MovementDestinations, command.Destination) };
        foreach (var choice in choices)
        {
            if (choice is null || choice.TargetObjectIds is null) return false;
            var repeatCommand = command with { Mode = choice.Mode, TargetObjectIds = choice.TargetObjectIds, Destination = choice.Destination ?? command.Destination, MovementDestinations = choice.MovementDestinations ?? command.MovementDestinations, RepeatChoices = null, ModeChoices = choice.ModeChoices };
            // Validate with the same authoritative target rules as the initial play.
            // A quote may be short of resources; resource authorization belongs to
            // the combined plan after all target taxes have been counted.
            if (!TryBuildPlayCardPlan(state, intent, repeatCommand, out var repeatPlan, out var rejection,
                    includeRejectionProjections: false, validateRepeats: false)
                && (repeatPlan is null || rejection.ErrorCode != ErrorCodes.InsufficientCost)) return false;
            if (!SupportsSeparateExecution(repeatPlan.Behavior)
                || behavior.RequiresDistinctRepeatModes && result.Any(execution => execution.EffectKind == repeatPlan.Behavior.EffectKind)) return false;
            result.Add(Capture(repeatPlan.Behavior, repeatPlan.TargetObjectIds, repeatCommand.MovementDestinations, repeatCommand.Destination));
        }
        executions = result;
        return true;
    }

    internal static bool ValidDistinctRepeatModes(StackItemState item)
        => !CardBehaviorRegistry.TryGetByEffectKind(item.EffectKind, out var definition)
            || !definition.RequiresDistinctRepeatModes
            || (item.RepeatExecutions is { } executions
                ? executions.All(execution => execution is not null)
                    && executions.Select(execution => execution.EffectKind).Distinct(StringComparer.Ordinal).Count() == executions.Count
                : item.EffectRepeatCount == 1);

    private static string NormalizeRepeatDestination(string? destination)
        => destination?.Trim() is { Length: > 0 } value && value != "BASE" ? value : string.Empty;

    // A response can change control, location or target legality. Recovery checks
    // the declaration structure, not the current legality of executing the move.
    internal static bool ValidRepeatDestination(MatchState state, string controller, SpellExecutionState execution)
    {
        if (!CardBehaviorRegistry.TryGetByEffectKind(execution.EffectKind, out var behavior)) return false;
        var destination = execution.Destination;
        if (destination is null || destination != NormalizeRepeatDestination(destination)) return false;
        if (behavior.MovesFriendlyEquipmentToChosenBattlefield)
            return execution.TargetObjectIds is [_, var field] && destination == "BATTLEFIELD:" + field
                && BattlefieldLocalRules.Battlefield(state, field) is not null;
        if (!behavior.MovesTargetsToChosenLocation && behavior.CommandedMovement is null) return destination.Length == 0;
        if (behavior.MovesTargetsToChosenLocation && (execution.MovementDeclarationPlayerId is null
            || !state.Seats.ContainsKey(execution.MovementDeclarationPlayerId))) return false;
        if (destination.Length == 0) return behavior.MinTargetCount == 0 && execution.TargetObjectIds.Count == 0;
        var movesFriendlyUnit = behavior.TargetScope is CardTargetScopes.FriendlyUnit
            or CardTargetScopes.FriendlyUnitThenFriendlyEquipment
            || behavior.ChosenMovementTargetIndex == 0 && behavior.TargetScope is
                CardTargetScopes.FriendlyThenEnemyUnits or CardTargetScopes.FriendlyThenEnemyBattlefieldUnits
                or CardTargetScopes.FriendlyUnitThenBattlefield;
        if (destination.StartsWith("BASE:", StringComparison.Ordinal))
            return behavior.MovesTargetsToChosenLocation && state.Seats.ContainsKey(destination[5..])
                && (execution.TargetObjectIds.Count == 0 || behavior.TargetScope == CardTargetScopes.AnyUnit
                    || (movesFriendlyUnit
                    ? destination[5..] == execution.MovementDeclarationPlayerId : destination[5..] != execution.MovementDeclarationPlayerId));
        return destination.StartsWith("BATTLEFIELD:", StringComparison.Ordinal)
            && state.CardObjects.TryGetValue(destination[12..], out var battlefield)
            && battlefield.Tags.Contains(P6TokenFactoryCatalog.BattlefieldCardTag);
    }

    internal static bool SupportsSeparateExecution(CardBehaviorDefinition behavior)
        => !behavior.PlaysSourceToBaseAsUnit && !behavior.PlaysSourceToBaseAsEquipment
            && behavior.HandChoice is null && (behavior.MainDeckLookCount == 0 || IsDeckLookAmongModes(behavior))
            && !behavior.GainsControlOfTargetStackSpell && (!behavior.PerformsInsight || SupportsTargetedInsightRepeat(behavior))
            // Pure counters and Nightfall's controller restriction have completed the repeat audit.
            // Other counters still need their follow-up choices, restrictions,
            // ability targets or optional payments checked before charging Echo.
            && (!behavior.CountersTargetStackSpell || SupportsTargetedInsightRepeat(behavior)
                || behavior.CounterUnlessControllerPaysMana > 0
                || behavior.EffectKind is "WIND_WALL_COUNTER_SPELL" or "NIGHTFALL_LULLABY_COUNTER_SPELL_AND_SPELL_LOCK");

    // 牌上还有别的效果可选时，查看牌堆的那次也要单独记；只会查看牌堆的牌没有可另选的，仍按次数重复。
    private static bool IsDeckLookAmongModes(CardBehaviorDefinition behavior)
        => IsDeferredDeckChoice(behavior)
            && CardBehaviorRegistry.ForCardNo(behavior.CardNo).Any(other => other.EffectKind != behavior.EffectKind);

    // 结算停在半路时，正在进行的那次执行。
    internal static StackItemState ActiveRepeatExecution(StackItemState parent)
        => parent.RepeatExecutions is { } executions && parent.CompletedRepeatExecutions < executions.Count
            ? parent with { EffectKind = executions[parent.CompletedRepeatExecutions].EffectKind,
                TargetObjectIds = executions[parent.CompletedRepeatExecutions].TargetObjectIds,
                TargetGenerations = executions[parent.CompletedRepeatExecutions].TargetGenerations,
                Destination = executions[parent.CompletedRepeatExecutions].Destination }
            : parent;

    // CN 820.2: every execution, and every effect of a card with several, has its own targets, all declared with the play.
    private static IEnumerable<string> DeclaredTargets(StackItemState item)
        => (item.ModeExecutions?.Select(mode => mode.Execution) ?? item.RepeatExecutions)?.SelectMany(execution => execution.TargetObjectIds)
            ?? item.TargetObjectIds;

    // 每选中一个，就要多带一项 repeatChoices。不能逐次选择的牌没有。
    internal static IReadOnlyList<string> SeparateRepeatCosts(CardBehaviorDefinition behavior, IEnumerable<string> optionalCosts)
        => behavior.SpellModes is null && !SupportsSeparateExecution(behavior) ? []
            : optionalCosts.Where(cost => EchoCostRules.IsEcho(cost)
                || behavior.EffectRepeatCountIfDiscardHandCardOptionalCost > 0
                    && cost.StartsWith(DiscardHandCardOptionalCostPrefix, StringComparison.Ordinal)
                || behavior.EffectRepeatCountIfExhaustFriendlyUnitOptionalCost > 0
                    && cost.StartsWith(ExhaustFriendlyUnitOptionalCostPrefix, StringComparison.Ordinal)).ToArray();

    private static int SpellExecutionDamage(StackItemState spell, string effectKind)
    {
        // A paid cost can change the original damage. A different mode supplies its own amount, even zero.
        if (effectKind == spell.EffectKind) return spell.DamageAmount;
        return CardBehaviorRegistry.TryGetByEffectKind(effectKind, out var mode) ? mode.DamageAmount : 0;
    }

    // A deck choice can suspend the spell. Bind its reveal and draw before the next execution resumes.
    private static void IndexRevealsAndDraws(StackItemState spell, int index, List<GameEvent> events, int start = 0)
    {
        if (spell.EffectRepeatCount <= 1) return;
        for (var i = start; i < events.Count; i++)
        {
            var action = events[i];
            if (action.Kind is not ("CARD_REVEALED" or "CARDS_REVEALED" or "MAIN_DECK_CARDS_REVEALED" or "CARD_DRAWN")) continue;
            events[i] = action with { Payload = new Dictionary<string, object?>(action.Payload) {
                ["stackItemId"] = spell.StackItemId, ["executionIndex"] = index } };
        }
    }

    private static GameEvent SpellExecutionCompleted(StackItemState spell, int index)
    {
        var execution = spell.RepeatExecutions?[index];
        var payload = new Dictionary<string, object?> {
            ["stackItemId"] = spell.StackItemId, ["executionIndex"] = index,
            ["effectKind"] = execution?.EffectKind ?? spell.EffectKind,
            ["targetObjectIds"] = execution?.TargetObjectIds ?? spell.TargetObjectIds
        };
        if (spell.SimpleActivation is not null)
            return new("ABILITY_EXECUTION_COMPLETED", $"第 {index + 1} 次技能效果完成", payload);
        // The play has a single public confirmation, even when several executions use it.
        if (spell.Showcase is not null) payload["showcased"] = true;
        return new("SPELL_EXECUTION_COMPLETED", $"第 {index + 1} 次法术效果完成", payload);
    }

    private static StackResolutionResult ResolveSeparateSpellExecutions(MatchState state, StackItemState original)
    {
        var current = state;
        var events = new List<GameEvent>();
        var triggers = new List<TriggerQueueItemState>();
        var destroyed = new List<string>();
        var countered = new List<string>();
        StackResolutionResult result = null!;
        var executions = original.RepeatExecutions!;
        var skill = original.SimpleActivation is not null;
        // CN 359.3.e.15, 820.1.d.2: “放逐此牌” takes the spell off the chain at the end of its first execution, and that ends it.
        if (CardBehaviorRegistry.TryGetByEffectKind(original.EffectKind, out var printed) && printed.BanishesSourceOnResolution)
            executions = executions.Take(1).ToArray();
        if (original.SourceReplayDecisionCompleted) return CompleteSourceReplayDecision(state, original);
        var damageDestroyTargets = new HashSet<string>(StringComparer.Ordinal);
        var offers = new List<SourceReplayOffer>();
        // A choice made or cards played halfway belong to the execution that stopped for them; a later one starts afresh.
        var paused = original;
        original = original with { CompletedDeckExecutions = 0, DeckChoiceCompleted = false,
            EffectPlayCompleted = false, EffectPlayCount = 0 };
        for (var index = original.CompletedRepeatExecutions; index < executions.Count; index++)
        {
            var execution = executions[index];
            var resumes = index == paused.CompletedRepeatExecutions;
            // Echo shares one stack item, but each execution creates its own grants and delayed effects.
            var item = skill ? SkillExecution(original, execution) : original with {
                EffectKind = execution.EffectKind, DamageAmount = SpellExecutionDamage(original, execution.EffectKind),
                TargetObjectIds = execution.TargetObjectIds, TargetGenerations = execution.TargetGenerations,
                Destination = execution.Destination, MovementDestinations = execution.MovementDestinations,
                CompletedRepeatExecutions = index,
                DeckChoiceCompleted = resumes && paused.DeckChoiceCompleted,
                EffectPlayCompleted = resumes && paused.EffectPlayCompleted, EffectPlayCount = resumes ? paused.EffectPlayCount : 0,
                EffectRepeatCount = 1, RepeatExecutions = null, PlayCost = null,
                // The last execution sends the spell to where it goes. Recycling it follows once the whole spell is done.
                AfterPlayRecycle = BanishesAfterPlay(original) ? original.AfterPlayRecycle : null,
                ResolutionDamageChoice = original.ResolutionDamageChoice?.ExecutionIndex == index ? original.ResolutionDamageChoice : null,
                MovementFollowUp = index == original.CompletedRepeatExecutions ? original.MovementFollowUp : null,
                TokenEntryPlan = index == original.CompletedRepeatExecutions ? original.TokenEntryPlan : null };
            // The card stays on the chain if an earlier execution offers to play it again.
            result = ResolveStackItemEffect(current, item, deferCompletion: index < executions.Count - 1 || offers.Count > 0,
                repeatDamageDestroyTargets: damageDestroyTargets);
            // A skill that loses its target returns no location changes. Preserve
            // the previous execution's precise battlefield through that no-op.
            if (skill && result.ObjectLocations is null)
                result = result with { ObjectLocations = ReconcileObjectLocations(current.ObjectLocations, result.PlayerZones) };
            var firstEvent = events.Count;
            events.AddRange(result.Events);
            IndexRevealsAndDraws(original, index, events, firstEvent);
            triggers.AddRange(result.TriggerQueue);
            destroyed.AddRange(result.DestroyedUnitOwnerIds);
            countered.AddRange(result.CounteredStackItemIds);
            if (result.PendingEffectPlay?.SourceReplay is { } offer)
            {
                offers.Add(new(offer.Unit, offer.ControllerId));
                original = original with { SourceReplay = offer.Progress };
                result = result with { PendingEffectPlay = null };
            }
            if (result.PendingEffectPlay is { } play)
                return result with { Events = events, TriggerQueue = triggers,
                    DestroyedUnitOwnerIds = destroyed.Distinct(StringComparer.Ordinal).ToArray(), CounteredStackItemIds = countered,
                    PendingEffectPlay = play with { Parent = original with { CompletedRepeatExecutions = index, EffectPlayCount = item.EffectPlayCount } },
                    StackItems = current.StackItems.Where(i => i.StackItemId != original.StackItemId).ToArray() };
            if (result.PendingCardChoice?.ChoiceWindow == "DECK_EFFECT")
                return result with { Events = events, TriggerQueue = triggers,
                    DestroyedUnitOwnerIds = destroyed.Distinct(StringComparer.Ordinal).ToArray(), CounteredStackItemIds = countered,
                    StackItems = current.StackItems.Where(i => i.StackItemId != original.StackItemId)
                        .Append(original with { CompletedRepeatExecutions = index }).ToArray() };
            if (result.PendingCardChoice?.ChoiceWindow == MovementAttachmentWindow)
            {
                var suspended = original with { CompletedRepeatExecutions = index, MovementFollowUp = result.StackItems![^1].MovementFollowUp };
                return result with { Events = events, TriggerQueue = triggers,
                    DestroyedUnitOwnerIds = destroyed.Distinct(StringComparer.Ordinal).ToArray(), CounteredStackItemIds = countered,
                    StackItems = current.StackItems.Where(i => i.StackItemId != original.StackItemId).Append(suspended).ToArray() };
            }
            if (result.PendingCardChoice?.ChoiceWindow == ResolutionDamageChoiceWindow)
            {
                var suspended = original with { CompletedRepeatExecutions = index,
                    ResolutionDamageChoice = result.StackItems![^1].ResolutionDamageChoice };
                return result with { Events = events, TriggerQueue = triggers,
                    DestroyedUnitOwnerIds = destroyed.Distinct(StringComparer.Ordinal).ToArray(), CounteredStackItemIds = countered,
                    StackItems = current.StackItems.Where(i => i.StackItemId != original.StackItemId).Append(suspended).ToArray() };
            }
            if (result.PendingCardChoice?.ChoiceWindow == TokenReplacementWindow)
            {
                var suspended = original with { CompletedRepeatExecutions = index, TokenEntryPlan = result.StackItems![^1].TokenEntryPlan };
                return result with { Events = events, TriggerQueue = triggers,
                    PendingCardChoice = TokenReplacementChoice(current, suspended, suspended.TokenEntryPlan!),
                    DestroyedUnitOwnerIds = destroyed.Distinct(StringComparer.Ordinal).ToArray(), CounteredStackItemIds = countered,
                    StackItems = current.StackItems.Where(i => i.StackItemId != original.StackItemId).Append(suspended).ToArray() };
            }
            events.Add(SpellExecutionCompleted(original, index));
            current = current with
            {
                PlayerZones = result.PlayerZones, CardObjects = result.CardObjects, RunePools = result.RunePools,
                PlayerScores = result.PlayerScores, PlayerExperience = result.PlayerExperience,
                UntilEndOfTurnEffects = result.UntilEndOfTurnEffects, RngCursor = result.RngCursor,
                StackItems = RemoveCounteredStackItems(result.StackItems ?? current.StackItems, result.CounteredStackItemIds),
                ObjectLocations = result.ObjectLocations ?? ReconcileObjectLocations(current.ObjectLocations, result.PlayerZones),
                DestroyedUnitOwnerIdsThisTurn = MergeDestroyedUnitOwnerIds(current.DestroyedUnitOwnerIdsThisTurn, result.DestroyedUnitOwnerIds)
            };
            if (result.WinnerPlayerId is not null) break;
        }
        // CN 354.3: playing the spell again waits until all of it has resolved.
        if (offers.Count > 0 && result.WinnerPlayerId is null)
            result = result with { CleanupDue = true, PendingEffectPlay = SourceReplayChoice(state,
                original with { CompletedRepeatExecutions = executions.Count }, original.SourceReplay!, offers) };
        // A later execution may leave locations untouched. Keep the exact
        // battlefield reached earlier instead of rebuilding it from the pre-spell zones.
        return result with { Events = events, TriggerQueue = triggers, ObjectLocations = current.ObjectLocations,
            DestroyedUnitOwnerIds = destroyed.Distinct(StringComparer.Ordinal).ToArray(), CounteredStackItemIds = countered,
            StackItems = current.StackItems.Where(item => item.StackItemId != original.StackItemId).ToArray() };
    }
}
