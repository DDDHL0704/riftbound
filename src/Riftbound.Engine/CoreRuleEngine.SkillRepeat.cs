namespace Riftbound.Engine;

// LGC 223: only reviewed activated skills opt in. Resource and triggered skills await clarification.
internal sealed class UnitedRepeatScope : IDisposable
{
    private static readonly AsyncLocal<UnitedRepeatScope?> Active = new();
    private readonly UnitedRepeatScope? previous = Active.Value;
    private readonly UnitedScope united;
    internal const string Legend = "LGC·223/239";
    private readonly HashSet<string> skills;
    private const string Condition = "UNITED";

    internal UnitedRepeatScope(params string[] skills)
    {
        this.skills = [.. skills];
        united = new((Legend, Condition));
        Active.Value = this;
    }

    public void Dispose()
    {
        Active.Value = previous;
        united.Dispose();
    }

    internal static bool Enabled => Active.Value is not null;

    internal static EchoCostRules.Cost? Available(MatchState state, string player)
    {
        if (!Enabled
            || !state.SpellDuelState.IsActive || state.UnitedOpening?.BattlefieldId != state.SpellDuelState.BattlefieldObjectId
            || !UnitedScope.MetAtOpening(state, player, Legend, Condition)) return null;
        foreach (var id in state.PlayerZones[player].LegendZone)
            if (state.CardObjects.TryGetValue(id, out var card) && card.CardNo == Legend
                && card.ControllerId == player && !card.IsFaceDown && card.Tags.Contains(CardObjectTags.LegendCard))
                return new($"ECHO:SOURCE:{id}", 2, 1, new Dictionary<string, int>(), SourceName: "德玛西亚之光");
        return null;
    }

    internal static EchoCostRules.Cost? ForSkill(MatchState state, string player, string abilityId)
        => Active.Value is { } scope && scope.skills.Contains(abilityId)
            && P4ActivatedAbilityCatalog.TryGetByAbilityId(abilityId, out var ability)
            && ability is { SimpleEffect: not null, IsResourceSkill: false, SwiftSpeed: true }
                ? Available(state, player) : null;

    internal static EchoCostRules.Cost? QuoteSkill(MatchState state, string player, string abilityId)
        => ForSkill(state, player, abilityId) is { } cost
            ? cost with { Mana = EchoCostRules.ManaAfterReduction(cost.Mana, EchoCostRules.Reduction(state, player)) }
            : null;
}

public sealed partial class CoreRuleEngine
{
    internal static string SkillRepeatHash(StackItemState item, EchoCostRules.Cost cost)
        => MatchStateHasher.HashValue(new { item.StackItemId, item.ControllerId, item.RepeatExecutions, cost.Id, cost.Mana, cost.GenericPower });

    private static StackItemState WithSkillRepeat(MatchState state, StackItemState item,
        EchoCostRules.Cost cost, IReadOnlyList<string> targets)
    {
        SpellExecutionState Capture(IReadOnlyList<string> ids) => new(item.EffectKind, ids,
            ids.ToDictionary(id => id, id => state.CardObjects[id].ObjectGeneration));
        return item with { OptionalCosts = [cost.Id], EffectRepeatCount = 2,
            RepeatExecutions = [Capture(item.TargetObjectIds), Capture(targets)] };
    }

    // Each execution uses its own captured targets but the same paid source
    // and cost references. The ordinary resolver rechecks legality on its turn.
    private static StackItemState SkillExecution(StackItemState original, SpellExecutionState execution)
    {
        var context = original.SimpleActivation!;
        if (context.TargetTokenFactories is { } tokens)
        {
            var selected = tokens.Where(p => execution.TargetObjectIds.Contains(p.Key)).ToDictionary();
            context = context with { TargetTokenFactories = selected.Count == 0 ? null : selected };
        }
        return original with { SimpleActivation = context, TargetObjectIds = execution.TargetObjectIds,
            TargetGenerations = execution.TargetGenerations, OptionalCosts = [], EffectRepeatCount = 1, RepeatExecutions = null };
    }

    private static bool ValidSkillRepeat(MatchState state, StackItemState item)
    {
        if (UnitedRepeatScope.ForSkill(state, item.ControllerId, item.SimpleActivation!.AbilityId) is not { } cost
            || item.OptionalCosts is not [var paid] || paid != cost.Id || item.EffectRepeatCount != 2
            || item.RepeatExecutions is not [{ } first, { } second] || first.TargetObjectIds is null
            || !first.TargetObjectIds.SequenceEqual(item.TargetObjectIds)
            || MatchStateHasher.HashValue(first.TargetGenerations) != MatchStateHasher.HashValue(item.TargetGenerations)
            || item.SimpleActivation.TargetTokenFactories?.Keys.Any(id => !first.TargetObjectIds.Contains(id)
                && second.TargetObjectIds?.Contains(id) != true) == true) return false;
        return item.RepeatExecutions.All(e => e.EffectKind == item.EffectKind && e.TargetObjectIds is not null
            && e.TargetGenerations is not null && e.MovementDestinations is null && e.Destination == ""
            && e.MovementDeclarationPlayerId is null && ValidSimpleActivation(state, SkillExecution(item, e)));
    }
}

public static partial class MatchRecoveryValidator
{
    private static void ValidateSkillRepeatHistory(MatchState state, IReadOnlyList<RecoveredEvent> events, List<string> errors)
    {
        if (!UnitedRepeatScope.Enabled) return;
        foreach (var item in state.StackItems)
        {
            if (item.SimpleActivation is not { } activation) continue;
            var payment = events.FirstOrDefault(row => row.Tick == activation.AcquiredTick && row.Event.Kind == "COST_PAID"
                && TryReadObjectString(row.Event.Payload, "sourceObjectId", out var source) && source == item.SourceObjectId
                && TryReadObjectString(row.Event.Payload, "abilityId", out var id) && id == activation.AbilityId);
            string? receipt = null;
            if (payment is not null) TryReadObjectString(payment.Event.Payload, "skillRepeatHash", out receipt);
            if (receipt is null && item.RepeatExecutions is null) continue;
            if (item.RepeatExecutions is null
                || UnitedRepeatScope.ForSkill(state, item.ControllerId, activation.AbilityId) is not { } cost
                || payment is null || !TryReadObjectString(payment.Event.Payload, "repeatCostId", out var costId) || costId != cost.Id
                // 战场控制权可能已变，收据绑定付款时的回响费用。
                || !TryReadObjectInt(payment.Event.Payload, "repeatMana", out var mana) || mana < 0 || mana > cost.Mana
                || receipt != CoreRuleEngine.SkillRepeatHash(item, cost with { Mana = mana })
                || !TryReadObjectInt(payment.Event.Payload, "repeatPower", out var power) || power != cost.GenericPower
                || !TryReadObjectStringList(payment.Event.Payload, "optionalCosts", out var choices)
                || choices.Count(c => c == cost.Id) != 1
                || !TryReadObjectInt(payment.Event.Payload, "baseManaCost", out var baseMana)
                || !TryReadObjectInt(payment.Event.Payload, "totalManaCost", out var totalMana) || totalMana != baseMana + mana
                || !TryReadObjectInt(payment.Event.Payload, "genericPower", out var generic) || generic < power
                || !TryReadObjectInt(payment.Event.Payload, "totalPowerCost", out var totalPower) || totalPower < generic)
                errors.Add("skill repeat differs from accepted payment");
        }
    }
}
