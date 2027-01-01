using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    // Restricted: it adds nothing a move can be paid with, because the gain is for certain cards or skills only, or is none at all.
    private sealed record ReplacementResourceAction(RuleChoiceOption Choice, GameCommand Command, P4ActivatedAbilityDefinition? Ability = null,
        bool Restricted = false, BorrowedExhaustSpec? Borrowed = null)
    {
        public string SourceId => Choice.ObjectIds![0];
        public bool ConvertsMana => Ability?.AbilityId == P4ActivatedAbilityCatalog.AncientSteleResourceAbilityId
            || Borrowed?.Conversion == "MANA_TO_POWER";
        public bool ConvertsPower => Ability?.AbilityId == P4ActivatedAbilityCatalog.HextechAnomalyResourceAbilityId
            || Borrowed?.Conversion == "POWER_TO_MANA";
    }

    // CN 430.3: reaction resource skills resolve while paying, including a
    // restricted gain that cannot itself pay the instruction being resolved.
    private static IReadOnlyList<ReplacementResourceAction> ReplacementResourceActions(MatchState state, string player)
    {
        var actions = new List<ReplacementResourceAction>();
        var pool = state.RunePools.GetValueOrDefault(player, RunePool.Empty);
        if (pool.HasSupportedAmounts)
        foreach (var id in state.PlayerZones[player].LegendZone.Order(StringComparer.Ordinal))
        foreach (var abilityId in new[] { KaisaLegendAbilityId, OrnnLegendAbilityId, DariusLegendAbilityId, DianaLegendAbilityId, RenektonLegendAbilityId, LegendActionAbilityCatalog.MordekaiserLegendAbilityId })
        {
            if (!TryGetLegendAbility(abilityId, out var legendAbility)
                || !IsLegendAbilityTimingAllowed(state, player, legendAbility)
                || legendAbility.RequiresPlayedAnotherCardThisTurn && !ControllerPlayedAnotherCardThisTurn(state, player)
                || (long)pool.TotalStoredMana + legendAbility.ManaGainAmount > int.MaxValue
                || (long)pool.TotalStoredPower + legendAbility.PowerGainAmount > int.MaxValue
                || !PaymentCostRules.CanPayPowerCost(pool, legendAbility.PowerCost, new Dictionary<string, int>())
                || !state.CardObjects.TryGetValue(id, out var source) || source.ObjectId != id
                || source.IsFaceDown || source.IsExhausted || !SourceObjectControlledByPlayerOrLegacyOwned(source, player)
                || !LegendAbilitySourceHasAbility(state, player, source.CardNo, legendAbility)) continue;
            if (legendAbility.BanishesGraveyardPermanentAsCost)
            {
                foreach (var cost in LegendGraveyardBanishCostRules.Choices(state, player))
                {
                    var card = cost[LegendGraveyardBanishCostRules.Prefix.Length..];
                    actions.Add(new(new($"LEGEND_RESOURCE:{id}:{abilityId}:{cost}",
                        "放逐废牌堆中的单位或装备并横置传奇：获得 1 点单位或装备打出专用符能", [id, card]),
                        new LegendActCommand(id, abilityId, [], [cost]), Restricted: true));
                }
                continue;
            }
            if (abilityId == RenektonLegendAbilityId)
            {
                var options = RenektonPowerSpendChoices(pool);
                foreach (var option in options)
                {
                    var baseId = $"LEGEND_RESOURCE:{id}:{abilityId}";
                    var choiceId = options.Count == 1 ? baseId : baseId + ":" + option;
                    var spent = string.Join("、", option[PlayPowerSpendSelectionRules.ChoicePrefix.Length..].Split(',')
                        .Select(part => part.Split(':')).Select(pair => pair[1] + " 点" + (pair[0] == "A" ? "任意" : RuneTraitLabel(pair[0])) + "符能"));
                    actions.Add(new(new(choiceId, $"支付{spent}并横置传奇：获得 2 点单位专用法力", [id]),
                        new LegendActCommand(id, abilityId, [], [option]), Restricted: true));
                }
                continue;
            }
            var restriction = abilityId == KaisaLegendAbilityId ? "打出法术" : "打出装备或使用装备技能";
            var gain = abilityId == DianaLegendAbilityId ? "1 点仅可在法术对决期间消耗的法力" : legendAbility.ManaGainAmount > 0 ? "1 点法力" : $"1 点仅可用于{restriction}的符能";
            actions.Add(new(new($"LEGEND_RESOURCE:{id}:{abilityId}",
                $"横置传奇：获得 {gain}，之后继续选择", [id]),
                new LegendActCommand(id, abilityId, [], []), Restricted: abilityId != DariusLegendAbilityId
                    && !(abilityId == DianaLegendAbilityId && PaymentCostRules.IsSpellDuel(state))));
        }
        foreach (var id in state.PlayerZones[player].Base.Concat(state.PlayerZones[player].Battlefields).Order(StringComparer.Ordinal))
        foreach (var ability in P4ActivatedAbilityCatalog.AvailableAbilities().Where(a => a.IsResourceSkill && a.ReactionSpeed
            && (string.IsNullOrWhiteSpace(a.ResourceRestriction) || P4ActivatedAbilityCatalog.IsLuxResourceAbility(a.AbilityId))))
        {
            if (P4ActivatedAbilityCatalog.IsLuxResourceAbility(ability.AbilityId))
            {
                if (CanUseLuxSpellOnlyResourceSource(state, player, id)
                    && CanGainSpellOnlyMana(state.RunePools.GetValueOrDefault(player, RunePool.Empty), P4ActivatedAbilityCatalog.LuxGeneratedMana))
                    Add([], "横置：获得 2 点只能用于打出法术的法力", restricted: true);
                continue;
            }
            if ((!IsImmediatePoolResourceAbility(ability.AbilityId) && !P4ActivatedAbilityCatalog.IsSelfDestroyingTokenResource(ability.AbilityId))
                || !IsImmediateResourceSource(state, player, id, ability)) continue;
            if (ability.AbilityId is P4ActivatedAbilityCatalog.AncientSteleResourceAbilityId or P4ActivatedAbilityCatalog.HextechAnomalyResourceAbilityId)
            {
                var stele = ability.AbilityId == P4ActivatedAbilityCatalog.AncientSteleResourceAbilityId;
                if (!ResourceQuantityRules.TryConversionMaximum(pool, ability.AbilityId, out var maximum, state)) continue;
                var prefix = ResourceQuantityRules.ConversionPrefix(ability.AbilityId)!;
                if ((long)maximum + 1 > ResourceQuantityRules.DirectChoiceLimit)
                    Add([prefix + ResourceQuantityRules.ChooseAmountSuffix], $"横置：选择 0–{maximum} 的转换数量");
                else
                    for (var amount = 0; amount <= maximum; amount++)
                        Add([prefix + amount], stele ? $"横置：将 {amount} 法力转为符能" : $"横置：将 {amount} 符能转为法力", restricted: amount == 0);
                if (!stele && ResourceQuantityRules.CanChooseTraits(pool, maximum))
                    Add([prefix + ResourceQuantityRules.ByTrait], "横置：" + ResourceQuantityRules.ByTraitLabel);
            }
            else
            {
                var traits = P4ActivatedAbilityCatalog.GeneratedPowerByTraitForAbility(ability);
                var gain = traits.Count > 0 ? string.Join("、",traits.Select(t=>$"{t.Value} 点{RuneTraitLabel(t.Key)}符能"))
                    : ability.GeneratedPower > 0 ? $"{ability.GeneratedPower} 点任意符能" : $"{ImmediateResourceMana(ability, state.CardObjects[id])} 点法力";
                if (P4ActivatedAbilityCatalog.IsGoldTokenResourceAbility(ability.AbilityId) && RenataGoldBonusActive(state,player)) gain += "和 1 点法力";
                var cost = ability.AbilityId == P4ActivatedAbilityCatalog.ScrapResourceAbilityId ? "横置并摧毁，"
                    : P4ActivatedAbilityCatalog.IsGoldTokenResourceAbility(ability.AbilityId) ? "摧毁并横置：" : "横置：";
                Add([], cost + "获得 " + gain);
                if (P4ActivatedAbilityCatalog.IsHoneyfruitResourceAbility(ability.AbilityId) && state.PlayerExperience.GetValueOrDefault(player) >= 6)
                    Add([P4ActivatedAbilityCatalog.HoneyfruitLevelSixOptionalCostPrefix + id], "横置：获得 1 点法力和 1 点任意符能");
            }
            void Add(string[] costs, string label, bool restricted = false)
            {
                if (!ResourceAbilityAmountsSupported(state, player, ability, costs, id)) return;
                var name = CardBehaviorRegistry.TryGetByCardNo(state.CardObjects[id].CardNo ?? "", out var card) ? card.DisplayName
                    : ability.AbilityId == P4ActivatedAbilityCatalog.ScrapResourceAbilityId ? "废料"
                    : P4ActivatedAbilityCatalog.IsGoldTokenResourceAbility(ability.AbilityId) ? "金币" : state.CardObjects[id].CardNo;
                var key = $"RESOURCE:{id}:{ability.AbilityId}:{string.Join(',',costs)}";
                actions.Add(new(new(key, $"{name}：{label}，之后继续选择支付或放弃", [id]), new ActivateAbilityCommand(id, ability.AbilityId, [], costs), ability, restricted));
            }
        }
        foreach (var source in state.CardObjects.Values.OrderBy(c => c.ObjectId, StringComparer.Ordinal))
        foreach (var borrowed in BorrowedExhaustRules.Abilities(state, player, source).Where(a => a.Spec.Kind == "RESOURCE" && a.Spec.Reaction))
        {
            var spec = borrowed.Spec;
            if (!CanActivateBorrowedExhaust(state, player, spec, source.ObjectId) || !BorrowedResourceGainSupported(state, player, spec, source)
                || PaymentCostRules.AvailableMana(pool, ManaPurposeForActivatedAbility(state, source.ObjectId), state) < spec.Mana
                || !PaymentCostRules.CanPayPowerCost(pool, spec.Power, spec.TypedPower, PowerPurposeForActivatedAbility(source))
                || state.PlayerExperience.GetValueOrDefault(player) < spec.Experience) continue;
            if (spec.BanishesGraveyardPermanentAsCost)
            {
                foreach (var cost in LegendGraveyardBanishCostRules.Choices(state, player)) AddBorrowed([cost]);
                continue;
            }
            if (spec.Conversion.Length > 0)
            {
                if (!ResourceQuantityRules.TryConversionMaximum(pool, spec.Conversion == "MANA_TO_POWER", out var maximum, state)) continue;
                if ((long)maximum + 1 > ResourceQuantityRules.DirectChoiceLimit)
                    AddBorrowed([BorrowedExhaustRules.ConversionChoicePrefix + ResourceQuantityRules.ChooseAmountSuffix]);
                else for (var amount = 0; amount <= maximum; amount++)
                    AddBorrowed([BorrowedExhaustRules.ConversionChoicePrefix + amount.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
                if (spec.Conversion == "POWER_TO_MANA" && ResourceQuantityRules.CanChooseTraits(pool, maximum))
                    AddBorrowed([BorrowedExhaustRules.ConversionChoicePrefix + ResourceQuantityRules.ByTrait]);
                continue;
            }
            AddBorrowed([]);
            void AddBorrowed(string[] choices)
            {
                var suffix = choices.Length == 0 ? "" : ":" + string.Join(',', choices);
                var quantity = spec.Conversion.Length == 0 ? ""
                    : choices[0] == BorrowedExhaustRules.ConversionChoicePrefix + ResourceQuantityRules.ByTrait
                        ? ResourceQuantityRules.ByTraitLabel + "；" : choices[0].EndsWith(ResourceQuantityRules.ChooseAmountSuffix, StringComparison.Ordinal)
                    ? "选择资源转换数量；" : "转换 " + choices[0][BorrowedExhaustRules.ConversionChoicePrefix.Length..] + " 点资源；";
                var costId = spec.BanishesGraveyardPermanentAsCost ? choices[0][LegendGraveyardBanishCostRules.Prefix.Length..] : null;
                var label = costId is null ? quantity + "发动获得的资源技能" : "放逐废牌堆中的单位或装备，获得 1 点单位或装备打出专用符能";
                actions.Add(new(new($"RESOURCE:{source.ObjectId}:{borrowed.Id}{suffix}", "横置：" + label + "，之后继续选择", costId is null ? [source.ObjectId] : [source.ObjectId, costId]),
                    new ActivateAbilityCommand(source.ObjectId, borrowed.Id, [], choices),
                    Restricted: spec.ResourceRestriction.Length > 0 && !(spec.ResourceRestriction == "DUEL" && PaymentCostRules.IsSpellDuel(state))
                        || choices is [BorrowedExhaustRules.ConversionChoicePrefix + "0"],
                    Borrowed: spec));
            }
        }
        return actions;
    }

    // 430.3：保留已接受命令的产费和放弃窗口。装配试付还要判断能否付清。
    private static (bool CanOpen, bool CanPay) CanFundRecall(MatchState state, Dictionary<string, PlayerZones> zones,
        Dictionary<string, CardObjectState> cards, Dictionary<string, RunePool> pools, string player,
        int cost, bool red = false)
    {
        var pool = pools.GetValueOrDefault(player, RunePool.Empty);
        if (!pool.HasSupportedAmounts || pool.PaidPowerThisTurn > long.MaxValue - cost) return default;
        if (!red ? pool.TotalPower >= cost : PaymentCostRules.CanPayPowerCost(pool, 0, PaidRecallPower))
            return (true, true);

        var context = ReplacementResourceContext(state, zones, cards, pools, player);
        var actions = ReplacementResourceActions(context, player);
        // CN 164.2、203.3：没有法力转符能的来源时，横置符文和专用资源都不能凑召回费用。
        var convertsMana = actions.Any(a => a.ConvertsMana);
        var manaToConvert = convertsMana
            ? (long)PaymentCostRules.AvailableMana(pool, ManaPaymentPurpose.Other, context) + TapRuneChoices(context, player).Count() : 0;
        var availablePower = (long)pool.TotalPower + RecycleRunePaymentResourceActionIds(context, player).Count();
        var possible = availablePower + manaToConvert;
        // 能选转换零点不代表能转出红色。也要保留先将其他符能转成法力的付法。
        var colorAvailable = !red || PaidRecallRunes(zones, cards, player).Any() || manaToConvert > 0;
        foreach (var source in actions.GroupBy(action => action.SourceId))
            possible += source.Max(Maximum);
        if (possible < cost) return default;
        if (colorAvailable) return (true, true);
        if (!convertsMana || !actions.Any(a => a.ConvertsPower)) return default;
        // 415.1.b、415.5：两个方向的转换都可用时，还须有两个不同的物体能各横置一次。
        return (true, actions.Where(a => a.ConvertsMana || a.ConvertsPower)
            .Select(a => a.SourceId).Distinct(StringComparer.Ordinal).Skip(1).Any());

        long Maximum(ReplacementResourceAction action)
        {
            // 可转换的法力也受用途限制，尚未发动的资源技能和现有余额口径相同。
            if (action.Restricted) return 0;
            var source = cards[action.SourceId];
            if (action.Borrowed is { } borrowed)
            {
                var spec = EffectiveBorrowedResourceSpec(context, player, source, borrowed);
                var mana = source.IsEmpowered ? spec.EmpoweredMana ?? spec.GeneratedMana : spec.GeneratedMana;
                return Gain(mana, spec.GeneratedPower, spec.GeneratedTraits);
            }
            if (action.Ability is { } ability)
            {
                var mana = ImmediateResourceMana(ability, source);
                if (P4ActivatedAbilityCatalog.IsGoldTokenResourceAbility(ability.AbilityId) && RenataGoldBonusActive(context, player)) mana++;
                if (P4ActivatedAbilityCatalog.IsHoneyfruitResourceAbility(ability.AbilityId) && context.PlayerExperience.GetValueOrDefault(player) >= 6) mana++;
                return Gain(mana, ability.GeneratedPower, P4ActivatedAbilityCatalog.GeneratedPowerByTraitForAbility(ability));
            }
            if (action.Command is not LegendActCommand legend || !TryGetLegendAbility(legend.AbilityId, out var gain)) return 0;
            if (convertsMana && gain.ManaGainAmount > 0) colorAvailable = true;
            return (convertsMana ? (long)gain.ManaGainAmount : 0) + gain.PowerGainAmount;

            long Gain(int mana, int power, IReadOnlyDictionary<string, int> colors)
            {
                if (power > 0 || colors.GetValueOrDefault(RuneTrait.Red) > 0 || convertsMana && mana > 0) colorAvailable = true;
                return (convertsMana ? (long)mana : 0) + power + colors.Values.Sum(v => (long)v);
            }
        }
    }

    private static IReadOnlyList<string> RenektonPowerSpendChoices(RunePool pool)
    {
        var wallet = PaymentCostRules.PowerPoolForPurpose(pool, PowerPaymentPurpose.Other);
        var keys = new[] { "A", "blue", "green", "orange", "purple", "red", "yellow" };
        int Available(string key) => key == "A" ? wallet.Power : wallet.PowerByTrait.GetValueOrDefault(key);
        var result = new List<string>();
        for (var first = 0; first < keys.Length; first++)
        for (var second = first; second < keys.Length; second++)
        {
            if (Available(keys[first]) < (first == second ? 2 : 1) || Available(keys[second]) < 1) continue;
            result.Add(first == second ? $"POWER_SPEND:{keys[first]}:2"
                : $"POWER_SPEND:{keys[first]}:1,{keys[second]}:1");
        }
        return result;
    }

    internal static bool ResourceAbilityAmountsSupported(MatchState state, string player,
        P4ActivatedAbilityDefinition ability, string[] costs, string? sourceId = null)
    {
        var pool = state.RunePools.GetValueOrDefault(player, RunePool.Empty);
        if (!pool.HasSupportedAmounts) return false;
        if (P4ActivatedAbilityCatalog.IsLuxResourceAbility(ability.AbilityId))
            return CanGainSpellOnlyMana(pool, P4ActivatedAbilityCatalog.LuxGeneratedMana);
        long mana = (long)pool.Mana + pool.DuelOnlyMana, power = pool.TotalStoredPower;
        if (ability.AbilityId is P4ActivatedAbilityCatalog.AncientSteleResourceAbilityId or P4ActivatedAbilityCatalog.HextechAnomalyResourceAbilityId)
        {
            var prefix = ResourceQuantityRules.ConversionPrefix(ability.AbilityId)!;
            if (costs.SequenceEqual([prefix + ResourceQuantityRules.ByTrait]))
                return ability.AbilityId == P4ActivatedAbilityCatalog.HextechAnomalyResourceAbilityId
                    && ResourceQuantityRules.TryConversionMaximum(pool, ability.AbilityId, out var limit, state)
                    && ResourceQuantityRules.CanChooseTraits(pool, limit);
            if (costs.SequenceEqual([prefix + ResourceQuantityRules.ChooseAmountSuffix]))
                return ResourceQuantityRules.TryConversionMaximum(pool, ability.AbilityId, out _, state);
            if (!TryReadResourceConversionAmount(ability.AbilityId, costs, out var amount)) return false;
            if (ability.AbilityId == P4ActivatedAbilityCatalog.AncientSteleResourceAbilityId)
            {
                if (amount > PaymentCostRules.AvailableMana(pool, ManaPaymentPurpose.Other, state)) return false;
                mana -= amount; power += amount;
            }
            else
            {
                if (amount > pool.TotalPower) return false;
                power -= amount; mana += amount;
            }
        }
        else if (P4ActivatedAbilityCatalog.IsGoldTokenResourceAbility(ability.AbilityId))
        { power++; if (RenataGoldBonusActive(state, player)) mana++; }
        else
        {
            mana += P4ActivatedAbilityCatalog.IsHoneyfruitResourceAbility(ability.AbilityId)
                ? costs.Length == 1 ? 1 : 0 : ImmediateResourceMana(ability, state.CardObjects.GetValueOrDefault(sourceId ?? ""));
            power += ability.GeneratedPower + P4ActivatedAbilityCatalog.GeneratedPowerByTraitForAbility(ability).Values.Sum(v => (long)v);
        }
        return mana >= 0 && mana + pool.SpellOnlyMana + pool.UnitPlayOrUnitAbilityOnlyMana <= int.MaxValue
            && power is >= 0 and <= int.MaxValue;
    }

    private static MatchState ReplacementResourceContext(MatchState state, Dictionary<string, PlayerZones> zones,
        Dictionary<string, CardObjectState> cards, Dictionary<string, RunePool> pools, string player)
        => state with { PlayerZones = zones, CardObjects = cards, RunePools = pools, PendingRuleChoice = null,
            ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, zones),
            PendingPayment = new("replacement-resource", RuleChoiceWindow, player) };

    private static ResolutionResult ApplyReplacementResourceAction(MatchState context, Dictionary<string, PlayerZones> zones,
        Dictionary<string, CardObjectState> cards, Dictionary<string, RunePool> pools, string player,
        ReplacementResourceAction action, List<GameEvent> events)
    {
        var frame = RuleChoices.Value!;
        var completion = frame.CompletionTick;
        var payingPlayAdditionalCost = frame.PayingPlayAdditionalCost;
        try
        {
            // 资源技能支付自己的费用，不能记到外层打出的额外费用里。
            frame.PayingPlayAdditionalCost = false;
            // A resource is committed on its own answer, even if the outer action later asks another question.
            frame.CompletionTick = frame.AnswerTick;
            context = context with { Tick = frame.StartTick, DeathLedger = frame.ResourceDeathLedger ?? context.DeathLedger };
            var firstDeath = frame.TurnDeaths?.Count ?? 0;
            var beforeMight = CapturePublicMightFrame(context, context.PlayerZones, context.CardObjects);
            var capture = BeginRuleChoiceResourceStep(context, player, action.Choice.Id);
            var intent = new PlayerIntent("replacement-resource", player, action.Command.CmdType);
            var result = action.Command switch
            {
                LegendActCommand legend => ResolveLegendAct(context, intent, legend),
                ActivateAbilityCommand activated when activated.AbilityId.StartsWith("BORROWED:", StringComparison.Ordinal)
                    => ResolveActivateAbility(context, intent, activated),
                ActivateAbilityCommand activated when action.Ability is { } ability
                    => P4ActivatedAbilityCatalog.IsLuxResourceAbility(ability.AbilityId)
                        ? ResolveLuxRestrictedMana(context, intent, activated)
                        : P4ActivatedAbilityCatalog.IsSelfDestroyingTokenResource(ability.AbilityId)
                            ? ResolveTokenResourceSkill(context, intent, activated, ability)
                            : ResolveImmediateResourceSkill(context, intent, activated, ability),
                _ => throw new InvalidOperationException("Invalid generated resource command.")
            };
            if (!result.Accepted) throw new InvalidOperationException("Invalid generated resource choice: " + result.ErrorMessage);
            result = FinalizeTokenDepartures(context, result);
            result = CompleteRuleChoiceResourceEffects(context, result, capture?.ExhaustEventStart ?? 0, beforeMight);
            if (frame.TurnDeaths is { } deaths && deaths.Count > firstDeath)
            {
                result = CommitTurnDeaths(context, result, deaths, firstDeath);
                frame.ResourceDeathLedger = result.State.DeathLedger;
            }
            Replace(zones, result.State.PlayerZones); Replace(cards, result.State.CardObjects); Replace(pools, result.State.RunePools);
            events.AddRange(result.Events);
            frame.NestedTriggers.AddRange(result.State.TriggerQueue.Where(t => !context.TriggerQueue.Any(old => old.TriggerId == t.TriggerId)));
            frame.NestedDestroyedOwners.UnionWith(result.State.DestroyedUnitOwnerIdsThisTurn.Except(context.DestroyedUnitOwnerIdsThisTurn));
            CompleteRuleChoiceResourceStep(capture, result.State, result.Events);
            return result;
        }
        finally
        {
            frame.CompletionTick = completion;
            frame.PayingPlayAdditionalCost = payingPlayAdditionalCost;
        }

        static void Replace<T>(Dictionary<string,T> target, IReadOnlyDictionary<string,T> source)
        {
            if (ReferenceEquals(target, source)) return;
            target.Clear(); foreach (var pair in source) target[pair.Key] = pair.Value;
        }
    }

    private static ResolutionResult ApplyNestedDestructionContinuations(ResolutionResult result)
    {
        var frame = RuleChoices.Value;
        if (!result.Accepted || frame is null || frame.NestedTriggers.Count + frame.NestedDestroyedOwners.Count == 0) return result;
        var next = result.State with { TriggerQueue = result.State.TriggerQueue.Concat(result.State.Status == MatchStatuses.InProgress ? frame.NestedTriggers : []).DistinctBy(t=>t.TriggerId).ToArray(),
            DestroyedUnitOwnerIdsThisTurn = result.State.DestroyedUnitOwnerIdsThisTurn.Concat(frame.NestedDestroyedOwners).Distinct().ToArray() };
        frame.NestedTriggers.Clear(); frame.NestedDestroyedOwners.Clear();
        return result with { State = next };
    }
}
