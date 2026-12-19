using Riftbound.Contracts;

namespace Riftbound.Engine;

internal static class MightCounterRules
{
    internal const string PutOnSelf = "PUT_MIGHT_COUNTERS_ON_SELF";
    internal const string PutOnFriendly = "PUT_MIGHT_COUNTERS_ON_FRIENDLY";

    internal static bool PublicUnit(CardObjectState card, ObjectLocationState? location)
        => !card.IsFaceDown && location?.Zone is "BASE" or "BATTLEFIELD" && card.Tags.Contains(CardObjectTags.UnitCard);

    // LGC 095/171/029. Keep these separate from boons and printed Might.
    // The shared field power calculation includes them once, also in combat.
    internal static CardObjectState Put(CardObjectState unit, int amount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
        return unit with { MightCounterCount = checked(unit.MightCounterCount + amount) };
    }
}

public sealed partial record UnitEventAbilitySpec
{
    internal int GainPointOnPlayNumber { get; init; }
}

// No live card registers this timing.
internal sealed class BattlefieldSurvivalScope : IDisposable
{
    internal const string Timing = "SURVIVED_DAMAGE_AT_BATTLEFIELD";
    private static readonly AsyncLocal<BattlefieldSurvivalScope?> Active = new();
    private readonly BattlefieldSurvivalScope? previous = Active.Value;
    private readonly Dictionary<string, UnitEventAbilitySpec> skills;
    internal static BattlefieldSurvivalScope? Current => Active.Value;

    internal BattlefieldSurvivalScope(params (string CardNo, UnitEventAbilitySpec Skill)[] definitions)
    {
        skills = definitions.Where(d => d.Skill.Timing == Timing)
            .ToDictionary(d => d.CardNo, d => d.Skill, StringComparer.Ordinal);
        TracksPlays = skills.Values.Any(skill => skill.GainPointOnPlayNumber > 0);
        Active.Value = this;
    }

    public void Dispose() => Active.Value = previous;

    internal bool TracksPlays { get; }
    internal UnitEventAbilitySpec? Find(string cardNo) => skills.GetValueOrDefault(cardNo);
}

public sealed partial class CoreRuleEngine
{
    // Capture actual damage after replacement, before pooled combat damage is
    // split into per-source log entries. Check survival after destruction.
    private static void CaptureBattlefieldDamage(MatchState state, CardObjectState unit, BattlefieldSurvivalScope scope)
    {
        if (unit.CardNo is not { } no || scope.Find(no) is null || !IsFaceUpNonStandbyUnit(unit)
            || state.ObjectLocations.GetValueOrDefault(unit.ObjectId) is not { Zone: "BATTLEFIELD" } here) return;
        RuleChoices.Value?.InstructionUnitEvents.Add(new(unit.ObjectId, here.PlayerId,
            new(no, unit.ObjectGeneration, unit.CopyFaceTransitions?.Count ?? 0, 0,
                BattlefieldSurvivalScope.Timing, unit.TokenFactoryCardNo), "DAMAGE_APPLIED"));
    }

    private static StackResolutionResult ResolveMightCounters(MatchState state, StackItemState item, UnitEventAbilitySpec spec)
    {
        var id = item.SourceObjectId;
        if (spec.Effect == MightCounterRules.PutOnFriendly)
        {
            if (item.TargetObjectIds.SingleOrDefault() is not { } target
                || !StackObjectRules.ReferencesCurrentObject(state, item, target)
                || !UnitEventTargets(state, item).Contains(target)) return NoopStackResolutionResult(state);
            id = target;
        }
        else if (CombatMightSourceLocation(state, id, item.UnitEvent!.SourceGeneration) is null
            || !IsFaceUpNonStandbyUnit(state.CardObjects[id])) return NoopStackResolutionResult(state);
        var cards = state.CardObjects.ToDictionary();
        var events = new List<GameEvent>();
        using (new MightInstructionScope(state, state.PlayerZones, cards, events))
        {
            var unit = cards[id] = MightCounterRules.Put(cards[id], spec.Amount);
            events.Add(new("MIGHT_COUNTERS_PLACED", "放置 +1 战力指示物", new Dictionary<string, object?> {
                ["sourceObjectId"] = item.SourceObjectId, ["targetObjectId"] = id, ["amount"] = spec.Amount,
                ["mightCounterCount"] = unit.MightCounterCount }));
        }
        if (spec.GainPointOnPlayNumber > 0 && IsNumberedAbilityPlay(state, item, spec.GainPointOnPlayNumber))
        {
            var score = ResolveUnitEventPointGain(state with { CardObjects = cards }, item, 1);
            return score with { Events = [.. events, .. score.Events] };
        }
        return NoopStackResolutionResult(state) with { CardObjects = cards, Events = events };
    }
}
