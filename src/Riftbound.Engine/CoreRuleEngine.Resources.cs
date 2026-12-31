using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    internal static bool CanStartMalzaharResourceCost(MatchState state, string player, string sourceId, string targetId)
        => CanStartDestructionResourceGain(state, player, sourceId, targetId,
            P4ActivatedAbilityCatalog.MalzaharResourceGeneratedPower, P4ActivatedAbilityCatalog.MalzaharResourceAbilityEffectKind);

    internal static bool CanStartDestructionResourceGain(MatchState state, string player, string sourceId,
        string targetId, int generatedPower, string effectKind)
    {
        var pool = state.RunePools.GetValueOrDefault(player, RunePool.Empty);
        if (!pool.HasSupportedAmounts) return false;
        if ((long)pool.TotalStoredPower + generatedPower <= int.MaxValue) return true;

        // The destruction cost may pause before the gain. A replacement can
        // spend power, or its resource window can convert power first. Read the
        // same options without applying them or borrowing the active frame.
        var zones = NormalizeZonesForSeats(state);
        var cards = state.CardObjects.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        cards[sourceId] = cards[sourceId] with { IsExhausted = true };
        var pools = state.RunePools.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        var cause = new StackItemState(StackObjectRules.ActivationId(state.Tick + 1, sourceId, "COST"), player, sourceId,
            effectKind, cards[sourceId].CardNo, [targetId]);
        var options = DestructionOptions(state, zones, cards, pools, targetId, player, cause, null,
            state.ObjectLocations, false, out var optionalAvailable, out _, new HashSet<string>(StringComparer.Ordinal));
        // DestructionOptions exposes paid replacements only for units. A pure
        // equipment's nested recall/banish choices cannot release power; keep
        // mixed unit/equipment destruction routes conservative.
        if (options.Any(o => (o.Kind is "GEAR" or "ATTACHED_GEAR")
            && cards[o.Source].Tags.Contains(CardObjectTags.UnitCard))) return true;

        // Only a debit from the existing pool frees capacity for the gain.
        long released = options.Select(option => option.Kind == "SETT"
                && !option.Payment.StartsWith("RUNE:", StringComparison.Ordinal) ? 1 : option.GenericPowerCost)
            .DefaultIfEmpty().Max();
        if (optionalAvailable.CanOpen
            && ReplacementResourceActions(ReplacementResourceContext(state, zones, cards, pools, player), player)
                .Any(action => action.Ability?.AbilityId == P4ActivatedAbilityCatalog.HextechAnomalyResourceAbilityId))
        {
            // Existing resource windows only exchange power/mana or add
            // resources. Conversion can release at most the joint mana room;
            // a legal zero conversion releases nothing.
            released += Math.Min((long)pool.TotalPower,
                (long)int.MaxValue - pool.TotalStoredMana);
        }
        return (long)pool.TotalStoredPower + generatedPower - released <= int.MaxValue;
    }

    private static ResolutionResult ResolveMalzaharResourceSkill(MatchState state, PlayerIntent intent,
        ActivateAbilityCommand command, P4ActivatedAbilityDefinition ability)
    {
        if (!CanActivateSwiftAbility(state, intent.PlayerId))
            return RejectWithCorePrompts(state, "该迅捷资源技能需要开放主阶段或法术对决焦点。", ErrorCodes.PhaseNotAllowed);
        if (command.TargetObjectIds.Count != 1 || (command.OptionalCosts?.Count ?? 0) != 0)
            return RejectWithCorePrompts(state, "请选择一个友方单位或装备作为摧毁费用。", ErrorCodes.InvalidTarget);
        var costId = command.TargetObjectIds[0];
        if (!IsPlayerControlledFieldUnitObject(state, intent.PlayerId, command.SourceObjectId)
            || !IsFriendlyDestructionChoice(state, intent.PlayerId, costId)
            || !state.CardObjects.TryGetValue(command.SourceObjectId, out var source) || source.IsExhausted
            || !source.Tags.Contains(CardObjectTags.UnitCard)
            || !P4ActivatedAbilityCatalog.IsSourceCardNoForAbility(ability, source.CardNo))
            return RejectWithCorePrompts(state, "技能来源或摧毁费用不合法。", ErrorCodes.InvalidTarget);
        if (!CanStartMalzaharResourceCost(state, intent.PlayerId, command.SourceObjectId, costId))
            return RejectWithCorePrompts(state, "资源数量超出服务端支持范围，未获取资源或支付费用。", ErrorCodes.UnsupportedCardBehavior);

        var zones = NormalizeZonesForSeats(state);
        var cards = state.CardObjects.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        // The card says a friendly unit, not another unit. Exhaust first so the
        // source can itself pay the destruction cost without being resurrected.
        cards[command.SourceObjectId] = ExhaustForInstruction(state.PlayerZones, cards, source);
        var cost = new StackItemState(StackObjectRules.ActivationId(state.Tick + 1, command.SourceObjectId, "COST"), intent.PlayerId,
            command.SourceObjectId, ability.EffectKind, source.CardNo, [costId]);
        var destroyed = ResolveFieldDestructions(state, zones, cards, cost,
            state.DestroyedUnitOwnerIdsThisTurn.ToHashSet(StringComparer.Ordinal), state.RunePools,
            objectLocations: state.ObjectLocations, explicitDestroyObjectIds: new HashSet<string> { costId });
        if (destroyed.Events.Count == 0)
            return RejectWithCorePrompts(state, "无法支付摧毁费用。", ErrorCodes.InvalidTarget);
        var pools = destroyed.RunePools.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        var pool = pools.GetValueOrDefault(intent.PlayerId, RunePool.Empty);
        pools[intent.PlayerId] = pool with { Power = pool.Power + 2 };
        var next = state with { Tick = state.Tick + 1, PlayerZones = zones, CardObjects = cards,
            ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, zones), RunePools = pools,
            TriggerQueue = state.TriggerQueue.Concat(destroyed.TriggerQueue).ToArray(),
            DestroyedUnitOwnerIdsThisTurn = MergeDestroyedUnitOwnerIds(state.DestroyedUnitOwnerIdsThisTurn, destroyed.DestroyedUnitOwnerIds) };
        var payload = new Dictionary<string, object?> { ["playerId"] = intent.PlayerId,
            ["sourceObjectId"] = command.SourceObjectId, ["abilityId"] = ability.AbilityId,
            ["destroyedCostObjectId"] = costId, ["generatedPower"] = 2, ["resourceLifecycle"] = "rune-pool" };
        var events = new List<GameEvent> { new("ABILITY_ACTIVATED", "激活资源技能", payload),
            new("UNIT_EXHAUSTED", "支付横置费用", payload) };
        events.AddRange(destroyed.Events);
        events.Add(new("POWER_GAINED", "获得 2 点任意特性符能", payload));
        return new(true, null, next, events, ResolutionResult.BuildSnapshots(next), BuildCorePrompts(next));
    }

    private static bool IsImmediateResourceTrigger(TriggerQueueItemState trigger)
        => IsImmediateMovementResourceTrigger(trigger)
            || trigger.ConquestSource?.Kind == TriggerKinds.UnitConquestGainResources;

    private static ResolutionResult ResolveImmediateResourceTriggers(MatchState before, ResolutionResult result)
    {
        if (!result.Accepted) return result;
        var triggers = result.State.TriggerQueue.Where(IsImmediateResourceTrigger).ToArray();
        if (triggers.Length == 0) return result;
        var pools = result.State.RunePools.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        var events = result.Events.ToList();
        foreach (var trigger in triggers)
        {
            // The trigger has already captured its controller and source. Moving again,
            // leaving play, or changing controller cannot cancel an earned resource.
            var pool = pools.GetValueOrDefault(trigger.ControllerId, RunePool.Empty);
            var movementSpec = trigger.MovementObserver is { Kind: TriggerKinds.UnitOrdinalMovementGainResources } movement
                ? UnitMovedTriggerSpecRules.MovementTriggers(movement.CardNo).Single(t => t.Kind == movement.Kind) : null;
            var conquestSpec = trigger.ConquestSource is { } conquest ? ConquestSourceSpec(conquest.CardNo) : null;
            var mana = movementSpec?.ManaDelta ?? conquestSpec?.ManaDelta ?? 1;
            var power = movementSpec?.GeneratedPower ?? conquestSpec?.GeneratedPower ?? 1;
            if (!pool.HasSupportedAmounts || (long)pool.TotalStoredMana + mana > int.MaxValue
                || (long)pool.TotalStoredPower + power > int.MaxValue)
                return RejectWithCorePrompts(before, "资源技能获得的费用资源超出支持范围。", ErrorCodes.UnsupportedCardBehavior);
            pools[trigger.ControllerId] = pool with { Mana = pool.Mana + mana, Power = pool.Power + power };
            var payload = new Dictionary<string, object?>
            {
                ["playerId"] = trigger.ControllerId, ["sourceObjectId"] = trigger.SourceObjectId,
                ["triggerId"] = trigger.TriggerId, ["generatedMana"] = mana, ["generatedPower"] = power,
                ["resourceLifecycle"] = "rune-pool", ["resourceSkill"] = true
            };
            events.Add(BuildTriggerResolvedEvent(trigger));
            if (mana > 0)
                events.Add(new("MANA_GAINED", movementSpec is not null ? $"移动触发：获得 {mana} 点法力" : "资源技能获得法力", payload));
            if (power > 0)
                events.Add(new("POWER_GAINED", movementSpec is not null ? $"移动触发：获得 {power} 点任意特性符能" : "资源技能获得任意特性符能", payload));
        }
        var state = result.State with { RunePools = pools,
            TriggerQueue = result.State.TriggerQueue.Where(t => !IsImmediateResourceTrigger(t)).ToArray() };
        return result with { State = state, Events = events,
            Snapshots = ResolutionResult.BuildSnapshots(state), Prompts = BuildCorePrompts(state) };
    }

    private static bool IsImmediateMovementResourceTrigger(TriggerQueueItemState trigger)
        => IsJhinMovementResourceTrigger(trigger) || trigger.EffectKind == MovementObserverEffect
            && trigger.MovementObserver is { Kind: TriggerKinds.UnitOrdinalMovementGainResources } movement
            && ValidMovementObserver(movement, trigger.EffectKind, trigger.ControllerId, trigger.SourceObjectId, trigger.SourceCardNo);

    private static bool IsImmediatePoolResourceAbility(string id)
        => id == P4ActivatedAbilityCatalog.DragonSoulSageResourceAbilityId
            || P4ActivatedAbilityCatalog.IsHoneyfruitResourceAbility(id)
            || id == P4ActivatedAbilityCatalog.WandererSigilAbilityId
            || P4ActivatedAbilityCatalog.IsSigilTypedResourceAbility(id)
            || P4ActivatedAbilityCatalog.IsResourceConversionEquipmentAbility(id)
            || P4ActivatedAbilityCatalog.TryGetByAbilityId(id, out var ability) && ability.GeneratedManaIfSourceEmpowered.HasValue;

    private static bool IsImmediateResourceSource(MatchState state, string player, string id, P4ActivatedAbilityDefinition ability)
    {
        var location = FindFieldObjectLocation(state.PlayerZones, id);
        return location is not null && location.Value.PlayerId == player
            && state.CardObjects.TryGetValue(id, out var source) && source.ObjectId == id
            && state.ObjectLocations.TryGetValue(id, out var precise) && precise.PlayerId == player && precise.Zone == location.Value.Zone
            && source.ControllerId == player && !source.IsFaceDown && !source.IsExhausted && !source.IsFaceDown
            && (ability.AbilityId != P4ActivatedAbilityCatalog.ScrapResourceAbilityId || source.TokenFactoryCardNo == source.CardNo)
            && P4ActivatedAbilityCatalog.IsSourceCardNoForAbility(ability, source.CardNo)
            && source.Tags.Contains(ability.RequiresBaseEquipmentSource ? CardObjectTags.EquipmentCard : CardObjectTags.UnitCard);
    }

    private static ResolutionResult ResolveImmediateResourceSkill(MatchState state, PlayerIntent intent,
        ActivateAbilityCommand command, P4ActivatedAbilityDefinition ability)
    {
        if (!CanActivateReactionResourceSkill(state, intent.PlayerId))
            return RejectWithCorePrompts(state, "当前没有使用资源技能的行动权。", ErrorCodes.PhaseNotAllowed);
        if (!IsImmediateResourceSource(state, intent.PlayerId, command.SourceObjectId, ability)
            || command.TargetObjectIds.Count != 0)
            return RejectWithCorePrompts(state, "请选择你控制的、具有此技能的活跃场上物体。", ErrorCodes.InvalidTarget);

        var source = state.CardObjects[command.SourceObjectId];
        var choices = command.OptionalCosts ?? [];
        var pool = state.RunePools.TryGetValue(intent.PlayerId, out var available) ? available : RunePool.Empty;
        if (ResourceQuantityRules.ConversionPrefix(ability.AbilityId) is { } conversionPrefix
            && choices.SequenceEqual([conversionPrefix + ResourceQuantityRules.ChooseAmountSuffix]))
        {
            if (!ResourceQuantityRules.TryConversionMaximum(pool, ability.AbilityId, out var maximum, state))
                return RejectWithCorePrompts(state, "资源数量超出支持范围。", ErrorCodes.UnsupportedCardBehavior);
            if ((long)maximum + 1 <= ResourceQuantityRules.DirectChoiceLimit)
                return RejectWithCorePrompts(state, "该数量范围应直接选择精确数字。", ErrorCodes.InvalidTarget);
            var selected = ChooseBoundedQuantity(state, intent.PlayerId, command.SourceObjectId, ability.AbilityId,
                "RESOURCE_CONVERSION", 0, maximum, ResourceConversionAmountKind, "选择此次资源转换的数量（包含 0）；确认前不横置或支付资源。");
            choices = [conversionPrefix + selected.ToString(System.Globalization.CultureInfo.InvariantCulture)];
        }
        var mana = ImmediateResourceMana(ability, source);
        var power = ability.GeneratedPower;
        var traits = P4ActivatedAbilityCatalog.GeneratedPowerByTraitForAbility(ability);
        if (P4ActivatedAbilityCatalog.IsHoneyfruitResourceAbility(ability.AbilityId))
        {
            if (choices.Count > 1 || choices.Count == 1
                && (choices[0] != P4ActivatedAbilityCatalog.HoneyfruitLevelSixOptionalCostPrefix + command.SourceObjectId
                    || state.PlayerExperience.GetValueOrDefault(intent.PlayerId) < 6))
                return RejectWithCorePrompts(state, "蜜糖果实的强化技能需要至少 6 点经验及合法的分支选择。", ErrorCodes.InvalidTarget);
            mana = choices.Count == 1 ? 1 : 0;
        }
        else if (P4ActivatedAbilityCatalog.IsResourceConversionEquipmentAbility(ability.AbilityId))
        {
            FixedPowerAllocation? allocation = null;
            int amount;
            if (ability.AbilityId == P4ActivatedAbilityCatalog.HextechAnomalyResourceAbilityId
                && choices.SequenceEqual([P4ActivatedAbilityCatalog.HextechAnomalyConversionOptionalCostPrefix + ResourceQuantityRules.ByTrait])
                && ResourceQuantityRules.TryConversionMaximum(pool, ability.AbilityId, out var limit, state)
                && ResourceQuantityRules.CanChooseTraits(pool, limit))
            {
                allocation = ChooseConversionPower(state, intent.PlayerId, source.ObjectId, ability.AbilityId, pool, limit);
                amount = allocation.Wildcard + allocation.PowerByTrait.Values.Sum();
            }
            else if (!TryReadResourceConversionAmount(ability.AbilityId, choices, out amount))
                return RejectWithCorePrompts(state, "请选择合法的资源转换数量。", ErrorCodes.InvalidTarget);
            if (ability.AbilityId == P4ActivatedAbilityCatalog.AncientSteleResourceAbilityId)
            {
                if (PaymentCostRules.AvailableMana(pool, ManaPaymentPurpose.Other, state) < amount)
                    return RejectWithCorePrompts(state, "法力不足。", ErrorCodes.InsufficientCost);
                pool = PaymentCostRules.SpendMana(pool, amount, state: state);
                power = amount;
            }
            else if (ability.AbilityId == P4ActivatedAbilityCatalog.HextechAnomalyResourceAbilityId)
            {
                var plan = new PaymentCostRules.PaymentPlan(
                    PaymentCostRules.BuildPaymentId(state.Tick + 1, "RESOURCE_CONVERSION", intent.PlayerId,
                        command.SourceObjectId, ability.AbilityId),
                    "RESOURCE_CONVERSION", intent.PlayerId, genericPowerCost: allocation?.Wildcard ?? amount,
                    powerCostByTrait: allocation?.PowerByTrait, totalPowerCost: amount,
                    sourceObjectId: command.SourceObjectId, abilityId: ability.AbilityId,
                    powerPurpose: PowerPaymentPurpose.Other);
                var paid = PaymentCostRules.TryCommitPayment(plan, state.RunePools, state: state);
                if (!paid.Accepted) return RejectWithCorePrompts(state, "符能不足。", ErrorCodes.InsufficientCost);
                pool = paid.RunePools[intent.PlayerId];
                mana = amount;
            }
        }
        else if (choices.Count != 0)
            return RejectWithCorePrompts(state, "此资源技能不接受额外选项。", ErrorCodes.InvalidTarget);

        var generatedTraits = pool.PowerByTrait.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        foreach (var (trait, amount) in traits) generatedTraits[trait] = generatedTraits.GetValueOrDefault(trait) + amount;
        var pools = state.RunePools.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        pools[intent.PlayerId] = pool with { Mana = pool.Mana + mana, Power = pool.Power + power, PowerByTrait = generatedTraits };
        if (!pools[intent.PlayerId].HasSupportedAmounts)
            return RejectWithCorePrompts(state, "资源数量超出支持范围，未获取资源或支付费用。", ErrorCodes.UnsupportedCardBehavior);
        var cards = state.CardObjects.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        cards[command.SourceObjectId] = ExhaustForInstruction(state.PlayerZones, cards, source);
        var next = state with { Tick = state.Tick + 1, CardObjects = cards, RunePools = pools };
        var payload = new Dictionary<string, object?>
        {
            ["playerId"] = intent.PlayerId, ["sourceObjectId"] = command.SourceObjectId,
            ["targetObjectId"] = command.SourceObjectId, ["abilityId"] = command.AbilityId,
            ["cardNo"] = source.CardNo, ["resourceSkill"] = true, ["reactionSpeed"] = true,
            ["generatedMana"] = mana, ["generatedPower"] = power, ["generatedPowerByTrait"] = traits,
            ["isExhausted"] = true, ["stackPolicy"] = "no-ordinary-stack-item",
            ["timingContext"] = state.TimingState, ["resourceLifecycle"] = "rune-pool"
        };
        var events = new List<GameEvent>
        {
            new("ABILITY_ACTIVATED", "激活资源技能", payload),
            new(source.Tags.Contains(CardObjectTags.UnitCard) ? "UNIT_EXHAUSTED" : "EQUIPMENT_EXHAUSTED", "横置以支付资源技能费用", payload),
            new("RESOURCE_SKILL_RESOLVED", "资源加入符文池，行动权保持不变", payload)
        };
        if (mana > 0) events.Add(new("MANA_GAINED", $"获得 {mana} 点法力", payload));
        if (power + traits.Values.Sum() > 0) events.Add(new("POWER_GAINED", $"获得 {power + traits.Values.Sum()} 点符能", payload));
        return new(true, null, next, events, ResolutionResult.BuildSnapshots(next), BuildCorePrompts(next));
    }

    internal static int ImmediateResourceMana(P4ActivatedAbilityDefinition ability, CardObjectState? source)
        => source?.IsEmpowered == true ? ability.GeneratedManaIfSourceEmpowered ?? ability.GeneratedMana : ability.GeneratedMana;

    // CN 135.2.e.5.b, 166-168, 429: Gold produces ordinary wildcard power.
    // Its resource ability resolves immediately without passing focus/priority.
    internal static bool RenataGoldBonusActive(MatchState state, string player) =>
        state.PlayerZones.TryGetValue(player, out var zones)
        && zones.LegendZone.Any(id => state.CardObjects.TryGetValue(id, out var legend)
            && !legend.IsFaceDown && legend.ControllerId == player
            && LegendCardHasIdentity(legend.CardNo, RenataLegendIdentityId))
        && PlayerWithinWinningScoreDistance(state.PlayerScores, EffectiveWinningScore(state), player, RenataGoldBonusWinningScoreDistance);

    private static ResolutionResult ResolveTokenResourceSkill(MatchState state, PlayerIntent intent,
        ActivateAbilityCommand command, P4ActivatedAbilityDefinition ability)
    {
        var scrap = ability.AbilityId == P4ActivatedAbilityCatalog.ScrapResourceAbilityId;
        var name = scrap ? "废料" : "金币";
        if (!CanActivateReactionResourceSkill(state, intent.PlayerId))
            return RejectWithCorePrompts(state, "当前没有使用资源技能的行动权。", ErrorCodes.PhaseNotAllowed);
        if (command.TargetObjectIds.Count != 0 || (command.OptionalCosts?.Count ?? 0) != 0)
            return RejectWithCorePrompts(state, $"{name}技能不需要目标或额外选项。", ErrorCodes.InvalidTarget);
        if (!IsImmediateResourceSource(state, intent.PlayerId, command.SourceObjectId, ability))
            return RejectWithCorePrompts(state, $"请选择你控制的活跃{name}。休眠{name}不能支付横置费用。", ErrorCodes.InvalidTarget);

        var source = state.CardObjects[command.SourceObjectId];
        var zones = NormalizeZonesForSeats(state);
        var cards = state.CardObjects.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        cards[command.SourceObjectId] = ExhaustForInstruction(state.PlayerZones, cards, source);
        var cost = new StackItemState(StackObjectRules.ActivationId(state.Tick + 1, command.SourceObjectId,
            scrap ? "SCRAP-COST" : "GOLD-COST"), intent.PlayerId,
            command.SourceObjectId, ability.EffectKind, source.CardNo, []);
        var destroyed = ResolveFieldDestructions(state, zones, cards, cost,
            state.DestroyedUnitOwnerIdsThisTurn.ToHashSet(StringComparer.Ordinal), state.RunePools,
            objectLocations: state.ObjectLocations, explicitDestroyObjectIds: new HashSet<string> { command.SourceObjectId });
        // CN 203.2 / 357.2.a: a replaced destruction can still pay the cost.
        if (destroyed.Events.Count == 0)
            return RejectWithCorePrompts(state, $"无法支付{name}的摧毁费用。", ErrorCodes.InvalidTarget);
        var pools = destroyed.RunePools.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        var pool = pools.GetValueOrDefault(intent.PlayerId, RunePool.Empty);
        var mana = scrap ? ability.GeneratedMana : RenataGoldBonusActive(state, intent.PlayerId) ? 1 : 0;
        pools[intent.PlayerId] = pool with { Power = pool.Power + ability.GeneratedPower, Mana = pool.Mana + mana };
        var next = state with { Tick = state.Tick + 1, PlayerZones = zones, CardObjects = cards,
            ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, zones), RunePools = pools,
            TriggerQueue = state.TriggerQueue.Concat(destroyed.TriggerQueue).ToArray(),
            DestroyedUnitOwnerIdsThisTurn = MergeDestroyedUnitOwnerIds(state.DestroyedUnitOwnerIdsThisTurn, destroyed.DestroyedUnitOwnerIds) };
        var payload = new Dictionary<string, object?>
        {
            ["playerId"] = intent.PlayerId, ["sourceObjectId"] = command.SourceObjectId,
            ["targetObjectId"] = command.SourceObjectId, ["abilityId"] = command.AbilityId,
            ["cardNo"] = source.CardNo, ["resourceSkill"] = true, ["reactionSpeed"] = true,
            ["generatedPower"] = ability.GeneratedPower, ["generatedMana"] = mana,
            ["stackPolicy"] = "no-ordinary-stack-item", ["timingContext"] = state.TimingState
        };
        var events = new List<GameEvent>
        {
            new("ABILITY_ACTIVATED", $"横置并摧毁{name}以支付技能费用", payload),
            new("EQUIPMENT_EXHAUSTED", $"支付{name}横置费用", payload)
        };
        events.AddRange(destroyed.Events);
        events.Add(new("RESOURCE_SKILL_RESOLVED", scrap ? "废料获得 1 点法力" : "金币获得任意特性符能", payload));
        if (ability.GeneratedPower > 0) events.Add(new("POWER_GAINED", "获得 1 点任意特性符能", payload));
        if (mana > 0) events.Add(new("MANA_GAINED", scrap ? "获得 1 点法力" : "金币额外获得法力", payload));
        return new(true, null, next, events, ResolutionResult.BuildSnapshots(next), BuildCorePrompts(next));
    }
}
