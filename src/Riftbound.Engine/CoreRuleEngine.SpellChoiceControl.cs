using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    private static StackResolutionResult ResolveSpellControl(MatchState state, StackItemState item, CardBehaviorDefinition behavior,
        bool deferCompletion)
    {
        var target = state.StackItems.FirstOrDefault(s => item.TargetObjectIds.Contains(s.StackItemId));
        var zones = NormalizeZonesForSeats(state);
        var cards = state.CardObjects.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var pools = state.RunePools.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var events = new List<GameEvent>();
        var countered = new List<string>();
        var triggers = new List<TriggerQueueItemState>();
        var effects = state.UntilEndOfTurnEffects;
        IReadOnlyList<StackItemState>? stack = null;
        if (target is not null && !StackObjectRules.IsAbility(target)
            && IsLegalChosenCardTarget(state, item.ControllerId, target.StackItemId, 0, item.TargetObjectIds,
                CardTargetScopes.StackSpell, behavior)
            && (item.TargetStackSources is null || item.TargetStackSources.GetValueOrDefault(target.StackItemId) == target.SourceObjectId))
        {
            if (!behavior.MayPayPowerToGainControlAndRemakeSpellChoices
                || ChooseOptionalControlPayment(state, item, zones, cards, pools, events))
            {
                if (!TryGainControlOfTargetStackSpell(state.StackItems, behavior, item, out var transferred, out var controlEvent))
                    throw new InvalidOperationException("A confirmed spell target disappeared within its resolution.");
                var controlled = transferred.Single(s => s.StackItemId == target.StackItemId);
                var context = state with { PlayerZones = zones, CardObjects = cards, RunePools = pools,
                    StackItems = state.StackItems.Select(s => s.StackItemId == target.StackItemId ? controlled : s).ToArray() };
                var remade = false;
                if (behavior.MayPayPowerToGainControlAndRemakeSpellChoices || behavior.MayChooseNewTargetsForControlledSpell)
                    controlled = RemakeSpellChoices(context, controlled,
                        behavior.MayChooseNewTargetsForControlledSpell, out remade);
                // CN 359.3.d: this spell leaves the chain with its last execution. An echoed one still has another to go.
                stack = transferred.Where(s => deferCompletion || s.StackItemId != item.StackItemId)
                    .Select(s => s.StackItemId == target.StackItemId ? controlled : s).ToArray();
                events.Add(controlEvent);
                if (remade)
                {
                    events.Add(new("SPELL_CHOICES_REMADE", "为法术做出新的选择", new Dictionary<string, object?> {
                        ["stackItemId"] = target.StackItemId, ["effectKind"] = controlled.EffectKind,
                        ["targetObjectIds"] = controlled.TargetObjectIds, ["repeatExecutions"] = controlled.RepeatExecutions,
                        ["destination"] = controlled.Destination, ["movementDestinations"] = controlled.MovementDestinations }));
                    if (!CardBehaviorRegistry.TryGetByEffectKind(controlled.EffectKind, out var controlledBehavior))
                        throw new InvalidOperationException("A remade spell must retain a registered mode.");
                    var selected = CaptureSpellTriggers(context, controlled, controlledBehavior, out effects, whenChosen: context)
                        // 回响可以让同一个法术被重选两次，两次引出的触发要分得开。
                        .Select(t => t with { TriggerId = StackObjectRules.TriggerId("spell-remade", state.Tick,
                            new { item.StackItemId, item.CompletedRepeatExecutions, t.TriggerId }) }).ToArray();
                    // CN 753: confirming a remake makes each choice again.
                    effects = MarkEzrealEnemyTargetsThisTurn(context, effects, controlled.ControllerId, controlledBehavior, controlled);
                    if (ChoosesEnemyUnit(context, controlled.ControllerId, DeclaredTargets(controlled)))
                        effects = AddUntilEndOfTurnEffect(effects, EnemyUnitTargetMarker(controlled.ControllerId));
                    foreach (var unit in ChosenUnits(cards, controlled))
                        CaptureImmediateTargetSelection(events, zones, cards, [unit.ObjectId], controlled.ControllerId,
                            controlled.StackItemId, spell: true);
                    triggers.AddRange(selected);
                    events.AddRange(selected.Select(BuildTriggerQueuedEvent));
                }
            }
            else if (TryCounterStackItem(state, zones, cards, target.StackItemId, item, behavior, out var counterEvent))
            {
                countered.Add(target.StackItemId); events.Add(counterEvent);
            }
        }
        if (!deferCompletion) CompleteSpellSource(zones, cards, item, behavior, events);
        return new(zones, cards, state.PlayerScores, state.PlayerExperience, pools, effects,
            null, events, [], stack, countered, null, triggers, state.RngCursor,
            ObjectLocations: ReconcileObjectLocations(state.ObjectLocations, zones));
    }

    private static bool ChooseOptionalControlPayment(MatchState state, StackItemState item,
        Dictionary<string, PlayerZones> zones, Dictionary<string, CardObjectState> cards,
        Dictionary<string, RunePool> pools, List<GameEvent> events)
    {
        var player = item.ControllerId;
        while (true)
        {
            var context = ReplacementResourceContext(state, zones, cards, pools, player);
            var pool = pools.GetValueOrDefault(player) ?? RunePool.Empty;
            var options = new List<RuleChoiceOption> { new("DECLINE", "不支付：尝试无效化该法术") };
            if (pool.Power > 0) options.Add(new("PAY:ANY", "支付 1 点通用符能：获得控制权"));
            foreach (var trait in pool.PowerByTrait.Where(t => t.Value > 0).OrderBy(t => t.Key, StringComparer.Ordinal))
                options.Add(new("PAY:TRAIT:" + trait.Key, "支付 1 点" + RuneTraitLabel(trait.Key) + "符能：获得控制权"));
            foreach (var rune in zones[player].Base.Where(id => cards.TryGetValue(id, out var card)
                && card.Tags.Contains(CardObjectTags.RuneCard) && !card.IsFaceDown
                && SourceObjectControlledByPlayerOrLegacyOwned(card, player) && TryGetRuneTrait(card, out _)).Order(StringComparer.Ordinal))
                options.Add(new("PAY:RUNE:" + rune, "回收符文 " + rune + "，支付 1 点符能：获得控制权", [rune]));
            var resources = ReplacementResourceActions(context, player);
            options.AddRange(resources.Select(r => r.Choice));
            options.AddRange(TapRuneChoices(context, player));
            var selected = RuleChoices.Value!.Choose(player, "结算时可支付 1 点任意符能，获得法术控制权并可重选；不支付则尝试无效化。",
                options, powerCost: 1, kind: "OPTIONAL_SPELL_CONTROL_PAYMENT", preview: context with { PendingPayment = null });
            if (selected == "DECLINE") return false;
            if (resources.FirstOrDefault(r => r.Choice.Id == selected) is { } resource)
            {
                ApplyReplacementResourceAction(context, zones, cards, pools, player, resource, events); continue;
            }
            if (TryParseTapRunePaymentOptionalCost(selected, out var tappedRune))
            {
                ApplyRuleChoiceTapRuneResource(context, zones, cards, pools, player, tappedRune, events); continue;
            }
            string? traitToSpend = selected.StartsWith("PAY:TRAIT:", StringComparison.Ordinal) ? selected[10..] : null;
            if (selected.StartsWith("PAY:RUNE:", StringComparison.Ordinal))
            {
                var rune = selected[9..];
                ApplyRuleChoiceRecycleRuneResource(context, zones, cards, pools, player, rune, events, RuleChoiceWindow);
                TryGetRuneTrait(cards[rune], out traitToSpend!);
            }
            pool = pools[player];
            var traits = traitToSpend is null ? new Dictionary<string, int>() : new Dictionary<string, int> { [traitToSpend] = 1 };
            var power = PayPowerCost(pool, traitToSpend is null ? 1 : 0, traits);
            pools[player] = power;
            events.Add(new("COST_PAID", "支付结算中的 1 点任意符能", new Dictionary<string, object?> {
                ["playerId"] = player, ["mana"] = 0, ["power"] = 1, ["powerByTrait"] = traits,
                ["sourceObjectId"] = item.SourceObjectId, ["reason"] = "OPTIONAL_SPELL_CONTROL_PAYMENT" }));
            return true;
        }
    }

    private static StackItemState RemakeSpellChoices(MatchState state, StackItemState spell,
        bool targetsOnly, out bool remade)
    {
        // Editing one choice at a time represents partial remakes and arbitrary target counts
        // without materializing every combination. Confirmation validates the whole draft.
        var executions = (spell.ModeExecutions?.Select(m => m.Execution).ToArray() ?? spell.RepeatExecutions ?? [new(spell.EffectKind, spell.TargetObjectIds,
            spell.TargetGenerations ?? new Dictionary<string, long>(), spell.MovementDestinations, spell.Destination)]).ToArray();
        remade = false;
        if (!executions.Any(e => HasRemakableSpellDeclaration(spell, e, targetsOnly))) return spell;
        if (HasNoLegalSingleTargetRemake(state, spell, executions, targetsOnly)) return spell;
        while (true)
        {
            var options = new List<RuleChoiceOption> { new("KEEP_ALL", "不做新的选择：保留所有原选择（包括已不合法的选择）") };
            var edits = new Dictionary<string, (int Index, SpellExecutionState Execution)>();
            // Earlier answers are being replayed. Only the unanswered question needs a private prompt.
            var details = RuleChoices.Value!.Complete ? new Dictionary<string, SpellChoiceRemakeOptionDto>() : null;
            details?.Add("KEEP_ALL", new("KEEP_ALL"));
            if (executions.All(e => HasLegalRemadeExecution(state, spell, e)) && HasDistinctRemadeModes(spell, executions))
            {
                options.Add(new("CONFIRM", "确认新的选择；所有目标与保留选择均合法"));
                details?.Add("CONFIRM", new("CONFIRM"));
            }
            for (var i = 0; i < executions.Length; i++)
            {
                var execution = executions[i];
                if (!CardBehaviorRegistry.TryGetByEffectKind(execution.EffectKind, out var definition)) continue;
                definition = OptionalExperienceTargetDefinition(ShowcaseDefinition(definition, spell), spell.OptionalCosts)
                    with { StandbyPlayFrom = spell.PlayedFromStandby };
                if (!targetsOnly)
                    foreach (var mode in CardBehaviorRegistry.GetAll().Where(d => d.CardNo == spell.CardNo && d.EffectKind != execution.EffectKind && d.SpellModes is null))
                        Add(execution with { EffectKind = mode.EffectKind }, $"第 {i + 1} 次：模式 {mode.Mode}（{mode.DisplayName}）",
                            "MODE", valueId: mode.Mode);
                var candidates = RemakeTargetCandidates(state, spell)
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
                // CN 753.1–2: the new controller needs a complete unit/destination pair, even when editing one choice at a time.
                IReadOnlyList<ActionPromptChoiceDto> movementChoices = [];
                if (definition.CommandedMovement is { } move)
                {
                    var pairs = candidates.Where(id => HasLegalDeclaredTargets(state, spell.ControllerId, spell.SourceObjectId,
                            definition, [id], PlayCardTargetScopeForBehavior(definition), spell))
                        .ToDictionary(id => id, id => CommandedMovementDestinations(state, spell.ControllerId, move, id));
                    candidates = pairs.Where(p => targetsOnly ? p.Value.Any(d => d.Id == execution.Destination) : p.Value.Count > 0)
                        .Select(p => p.Key).ToArray();
                    if (candidates.Length == 0) return spell;
                    if (execution.TargetObjectIds.ElementAtOrDefault(move.FirstTargetIndex) is { } unit)
                        movementChoices = pairs.GetValueOrDefault(unit) ?? [];
                }
                for (var j = 0; j <= execution.TargetObjectIds.Count; j++)
                {
                    var index = j;
                    foreach (var id in candidates)
                    {
                        var targets = execution.TargetObjectIds.ToList();
                        if (index == targets.Count) targets.Add(id); else targets[index] = id;
                        if (targets.Count > MaxTargetCount(state, spell.ControllerId, definition, TargetCountConditionApplies(state, spell.ControllerId, definition, spell.SourceObjectId))
                            && !IsStandbyReactionStackItem(definition, spell)) continue;
                        if (index < execution.TargetObjectIds.Count && id == execution.TargetObjectIds[index]
                            && CurrentChosenIncarnation(state, execution, id)) continue;
                        var scope = IsStandbyReactionStackItem(definition, spell) ? definition.StandbyReactionTargetScope : PlayCardTargetScopeForBehavior(definition);
                        if (!IsLegalChosenCardTarget(state, spell.ControllerId, id, index, targets, scope, definition)
                            || !PermanentPlayHereTargetAllowed(state, spell, definition, id)
                            || !WithinDestroyedUnitCosts(state, definition, [id], spell)) continue;
                        var label = ChoiceObjectLabel(state, id, spell.ControllerId);
                        if (label is null) continue;
                        var generations = execution.TargetGenerations.Where(p => targets.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value);
                        if (state.CardObjects.TryGetValue(id, out var card)) generations[id] = card.ObjectGeneration;
                        Add(execution with { TargetObjectIds = targets.ToArray(), TargetGenerations = generations },
                            $"第 {i + 1} 次：{(index == execution.TargetObjectIds.Count ? "添加" : "重选")}目标 {index + 1} 为 {label}", "TARGET", index, id, [id]);
                    }
                    if (index < execution.TargetObjectIds.Count && definition.CommandedMovement is null)
                    {
                        var targets = execution.TargetObjectIds.Where((_, k) => k != index).ToArray();
                        Add(execution with { TargetObjectIds = targets, TargetGenerations = execution.TargetGenerations.Where(p => targets.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value) },
                            $"第 {i + 1} 次：移除目标 {index + 1}", "REMOVE", index);
                    }
                }
                var destinations = targetsOnly ? [] : definition.CommandedMovement is not null ? movementChoices
                    : definition.MovesTargetsToChosenLocation ? ChosenMovementDestinations(state, spell.ControllerId, definition,
                        ChosenMovementTargets(definition, execution.TargetObjectIds)) : [];
                foreach (var destination in destinations.Where(d => d.Id != execution.Destination))
                    Add(execution with { Destination = destination.Id }, $"第 {i + 1} 次：目的地 {destination.Label}",
                        "DESTINATION", valueId: destination.Id);
                if (!targetsOnly && definition.MovesTargetsSequentially)
                    for (var j = 0; j < execution.TargetObjectIds.Count; j++)
                        foreach (var destination in SequentialMovementDestinations(state, spell.ControllerId, j))
                        {
                            var locations = (execution.MovementDestinations ?? Enumerable.Repeat("", execution.TargetObjectIds.Count).ToArray()).ToArray();
                            if (locations.Length != execution.TargetObjectIds.Count || locations[j] == destination.Id) continue;
                            locations[j] = destination.Id;
                            Add(execution with { MovementDestinations = locations }, $"第 {i + 1} 次：目标 {j + 1} 的目的地 {destination.Label}",
                                "DESTINATION", j, destination.Id);
                        }
                void Add(SpellExecutionState draft, string label, string kind, int? position = null,
                    string? valueId = null, IReadOnlyList<string>? ids = null)
                {
                    var movement = CardBehaviorRegistry.TryGetByEffectKind(draft.EffectKind, out var chosen) ? chosen : definition;
                    // 目的地跟着这次选的效果走：不移动的没有目的地，移动装备的就是所选的那处战场。
                    draft = draft with { MovementDeclarationPlayerId = movement.MovesTargetsToChosenLocation ? spell.ControllerId : null,
                        Destination = !UsesDeclaredMovementDestination(movement) ? string.Empty
                            : !movement.MovesFriendlyEquipmentToChosenBattlefield ? draft.Destination
                            : draft.TargetObjectIds is [_, var field] ? "BATTLEFIELD:" + field : string.Empty };
                    var key = "EDIT:" + i + ":" + MatchStateHasher.HashValue(draft);
                    if (!edits.TryAdd(key, (i, draft))) return;
                    options.Add(new(key, label, ids));
                    details?.Add(key, new(kind, i, position, valueId));
                }
            }
            // Reason is public in RULE_CHOICE_REQUESTED. Even the chooser cannot see the former controller's hand.
            var reason = (targetsOnly ? "可重新指定目标，原模式、终点和已支付的额外费用保持不变。" : "可为任意目标或模式做出新的选择。")
                + "确认时，保留的选择也必须合法。也可保留全部原选择。";
            var current = executions.Select((e, i) =>
            {
                var labels = e.TargetObjectIds.Select(id => ChoiceObjectLabel(state, id, spell.ControllerId) ?? "隐藏卡牌");
                return $"第 {i + 1} 次 {e.EffectKind}：{string.Join("、", labels)} {e.Destination}";
            });
            var selected = RuleChoices.Value!.Choose(spell.ControllerId, reason, options, kind: "SPELL_CHOICE_REMAKE",
                preview: state, privateReason: reason + "当前选择：" + string.Join("；", current),
                spellChoiceRemake: details is null ? null : new(spell.StackItemId,
                    RemadeExecutionPrompts(state, spell, executions), details));
            if (selected == "KEEP_ALL") return spell;
            if (selected == "CONFIRM") { remade = true; return ApplyRemadeExecutions(state, spell, executions); }
            var edit = edits[selected]; executions[edit.Index] = edit.Execution;
        }
    }

    // 158.1、359.3.d：每组按印刷顺序结算。草稿允许临时重复模式，位置仍各自保留到确认。
    private static IEnumerable<(int Index, string Mode)> OrderedRemadeModes(SpellModeSetSpec spec,
        IReadOnlyList<SpellExecutionState> executions)
    {
        foreach (var batch in Enumerable.Range(0, executions.Count).Chunk(spec.RequiredModes))
            foreach (var mode in spec.Modes)
                foreach (var index in batch)
                    if (executions[index].EffectKind == mode.EffectKind) yield return (index, mode.Mode);
    }

    private static SpellChoiceExecutionDto[] RemadeExecutionPrompts(MatchState state, StackItemState spell,
        IReadOnlyList<SpellExecutionState> executions)
    {
        var order = Enumerable.Range(0, executions.Count).ToArray();
        if (spell.ModeExecutions is not null && CardBehaviorRegistry.TryGetByCardNo(spell.CardNo!, out var root)
            && root.SpellModes is { } spec)
        {
            var next = 0;
            foreach (var mode in OrderedRemadeModes(spec, executions)) order[mode.Index] = next++;
        }
        return executions.Select((e, i) => RemadeExecutionPrompt(state, spell, e, order[i])).ToArray();
    }

    private static SpellChoiceExecutionDto RemadeExecutionPrompt(MatchState state, StackItemState spell,
        SpellExecutionState execution, int resolutionOrder)
    {
        var behavior = RemadeDefinition(spell, execution);
        var targets = execution.TargetObjectIds;
        var visible = targets.Select(id => ResolutionResult.VisiblePublicSkillSourceObjectIdForViewer(state, id, spell.ControllerId)
            is "HIDDEN" or "" ? null : id).ToArray();
        // 关联目标看完整草稿。组合限制按顺序检查，冲突只标后一个，跳过它再检查后续位置。
        var legal = new bool[targets.Count];
        var group = new List<string>();
        for (var index = 0; index < targets.Count; index++)
        {
            group.Add(targets[index]);
            legal[index] = behavior is not null && HasLegalRemadeTargets(state, spell, execution, behavior, index, group);
            if (!legal[index]) group.RemoveAt(group.Count - 1);
        }
        var moves = execution.MovementDestinations ?? [];
        return new(execution.EffectKind, resolutionOrder, visible, legal, execution.Destination,
            behavior is not null && RemadeDestinationAllowed(state, spell, execution, behavior), moves,
            moves.Select((destination, index) => behavior?.MovesTargetsSequentially == true
                && IsSequentialMovementDestinationAllowed(state, spell.ControllerId, targets, index, destination)).ToArray());
    }

    private static bool HasRemakableSpellDeclaration(StackItemState spell, SpellExecutionState execution, bool targetsOnly)
    {
        if (!CardBehaviorRegistry.TryGetByEffectKind(execution.EffectKind, out var behavior)) return false;
        // CN355.10.a: choosing a hidden deck card during resolution is not
        // a casting target declaration and cannot be remade on control change.
        return !IsDeferredDeckChoice(behavior) && (behavior.RequiredTargetCount > 0 || behavior.AnyNumberOfTargets
            || behavior.UsesFriendlyBattlefieldUnitCountAsMaxTargetCount)
            || IsStandbyReactionStackItem(behavior, spell)
            || !targetsOnly && (behavior.CommandedMovement is not null || behavior.MovesTargetsToChosenLocation
                || behavior.MovesTargetsSequentially
                || CardBehaviorRegistry.GetAll().Any(other => other.CardNo == spell.CardNo && other.EffectKind != execution.EffectKind));
    }

    // 355.9.c、359.3.d：只排除正在重新选目标的法术本身，要求重选的法术仍在链上。
    private static IEnumerable<string> RemakeTargetCandidates(MatchState state, StackItemState spell)
        => state.CardObjects.Keys.Concat(state.StackItems.Where(s => s.StackItemId != spell.StackItemId).Select(s => s.StackItemId));

    private static bool HasNoLegalSingleTargetRemake(MatchState state, StackItemState spell,
        IReadOnlyList<SpellExecutionState> executions, bool targetsOnly)
    {
        // With one target slot and the other declarations fixed, no target and each object or chain item in turn
        // are all the choices there are. A shown card can add slots.
        if (executions.Count != 1 || spell.EffectRepeatCount != 1 || spell.PlayedFromStandby is not null
            || spell.Showcase is not null) return false;
        var execution = executions[0];
        if (!CardBehaviorRegistry.TryGetByEffectKind(execution.EffectKind, out var behavior)
            || behavior.RequiredTargetCount != 1 || behavior.AnyNumberOfTargets
            || behavior.UsesFriendlyBattlefieldUnitCountAsMaxTargetCount
            || behavior.CommandedMovement is not null || behavior.MovesTargetsToChosenLocation || behavior.MovesTargetsSequentially
            || !string.IsNullOrEmpty(execution.Destination) || execution.MovementDestinations is { Count: > 0 }
            || !targetsOnly && CardBehaviorRegistry.GetAll().Any(b => b.CardNo == spell.CardNo && b.EffectKind != execution.EffectKind)
            || MaxTargetCount(state, spell.ControllerId, behavior, TargetCountConditionApplies(state, spell.ControllerId, behavior, spell.SourceObjectId)) > 1)
            return false;
        if (HasLegalRemadeExecution(state, spell, execution)
            || HasLegalRemadeExecution(state, spell, execution with { TargetObjectIds = [], TargetGenerations = new Dictionary<string, long>() }))
            return false;
        foreach (var id in RemakeTargetCandidates(state, spell))
        {
            var generations = new Dictionary<string, long>();
            if (state.CardObjects.TryGetValue(id, out var card)) generations[id] = card.ObjectGeneration;
            if (HasLegalRemadeExecution(state, spell, execution with { TargetObjectIds = [id], TargetGenerations = generations }))
                return false;
        }
        return true;
    }

    private static string? ChoiceObjectLabel(MatchState state, string id, string viewer)
    {
        if (ResolutionResult.VisibleObjectIdForViewer(state, id, viewer) == "HIDDEN") return null;
        return state.CardObjects.TryGetValue(id, out var card) ? OfficialCardSourceIdentityGroups.DisplayName(card.CardNo ?? "") + "（" + id + "）" : id;
    }

    private static bool HasDistinctRemadeModes(StackItemState spell, IReadOnlyList<SpellExecutionState> executions)
        => spell.ModeExecutions is null
            ? ValidDistinctRepeatModes(spell with { EffectKind = executions[0].EffectKind, RepeatExecutions = executions })
            : CardBehaviorRegistry.TryGetByCardNo(spell.CardNo!, out var root)
            && root.SpellModes is { } spec && executions.Chunk(spec.RequiredModes).All(group =>
                group.Length == spec.RequiredModes && group.Select(e => e.EffectKind).Distinct(StringComparer.Ordinal).Count() == spec.RequiredModes
                    && group.All(e => spec.Modes.Any(mode => mode.EffectKind == e.EffectKind)));

    private static StackItemState ApplyRemadeExecutions(MatchState state, StackItemState spell, IReadOnlyList<SpellExecutionState> executions)
    {
        if (spell.ModeExecutions is not null && CardBehaviorRegistry.TryGetByCardNo(spell.CardNo!, out var root)
            && root.SpellModes is { } spec)
        {
            var modes = OrderedRemadeModes(spec, executions)
                .Select(mode => new DeclaredSpellMode(mode.Mode, executions[mode.Index])).ToArray();
            var firstGroup = modes.Take(spec.RequiredModes).ToArray();
            return spell with { EffectKind = root.EffectKind, ModeExecutions = modes, CompletedModeExecutions = 0,
                TargetObjectIds = firstGroup.SelectMany(m => m.Execution.TargetObjectIds).ToArray(),
                TargetGenerations = firstGroup.SelectMany(m => m.Execution.TargetGenerations).GroupBy(p => p.Key)
                    .ToDictionary(g => g.Key, g => g.First().Value), RepeatExecutions = null };
        }
        var first = executions[0];
        var chosen = executions.SelectMany(e => e.TargetObjectIds).ToHashSet(StringComparer.Ordinal);
        return spell with { EffectKind = first.EffectKind, DamageAmount = SpellExecutionDamage(spell, first.EffectKind),
            TargetObjectIds = first.TargetObjectIds,
            TargetGenerations = first.TargetGenerations, Destination = first.Destination, MovementDestinations = first.MovementDestinations,
            RepeatExecutions = spell.RepeatExecutions is null ? null : executions.Select(e => e with {
                MovementDeclarationPlayerId = CardBehaviorRegistry.TryGetByEffectKind(e.EffectKind, out var movement)
                    && movement.MovesTargetsToChosenLocation ? spell.ControllerId : null }).ToArray(),
            TargetStackSources = state.StackItems.Where(s => chosen.Contains(s.StackItemId)).ToDictionary(s => s.StackItemId, s => s.SourceObjectId, StringComparer.Ordinal) };
    }
}
