using System.Text.Json.Serialization;
using Riftbound.Contracts;

namespace Riftbound.Engine;

// No live card registers these timings. Keep the reviewed definitions local to
// the async preview, including its recovery and command replay.
internal sealed record PlayFinalizationAbility(string CardNo, string AbilityId, UnitEventAbilitySpec Skill);

internal sealed class PlayFinalizationScope : IDisposable
{
    internal const string Card = "CARD_FINALIZED";
    internal const string Spell = "SPELL_FINALIZED";
    private static readonly AsyncLocal<PlayFinalizationScope?> Active = new();
    private readonly PlayFinalizationScope? previous = Active.Value;
    private readonly Dictionary<(string, string), UnitEventAbilitySpec> skills;
    internal static PlayFinalizationScope? Current => Active.Value;

    internal PlayFinalizationScope(params PlayFinalizationAbility[] definitions)
    {
        skills = definitions.Where(d => d.Skill.Timing is Card or Spell)
            .ToDictionary(d => (d.CardNo, d.AbilityId), d => d.Skill);
        Active.Value = this;
    }

    public void Dispose() => Active.Value = previous;

    internal UnitEventAbilitySpec? Find(UnitEventContext context, string abilityId)
        => skills.TryGetValue((context.CardNo, abilityId), out var skill) && skill.Timing == context.Timing
            ? skill : null;

    internal IEnumerable<(string Id, string Timing)> Matching(string cardNo, int types)
    {
        foreach (var ((no, id), skill) in skills)
            if (no == cardNo && (skill.Timing == Card || (types & 4) != 0))
                yield return (id, skill.Timing);
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FinalizedPlayTrigger(string PlayId, string AbilityId, int? PrintedMana, int? PaidMana);

public sealed partial record UnitEventContext
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FinalizedPlayTrigger? FinalizedPlay { get; init; }
}

public sealed partial class CoreRuleEngine
{
    private sealed record FinalizationObserver(UnitEventObservation Observer, string InstanceId, string AbilityId, int? PaidMana);

    // CARD_PLAYED is prepared before additional costs. Take the snapshot only
    // after those costs and the last legality check, before permanent entry.
    private static void CapturePaidPlay(PlayFinalizationScope scope, List<GameEvent> events,
        MatchState state, string playId, int paidMana)
    {
        for (var i = 0; i < events.Count; ++i)
        {
            var ev = events[i];
            if (ev.Payload.GetValueOrDefault(CardPlayHistoryObservationKey) is not CardPlayHistoryObservation observation
                || observation.Entry.PlayId != playId) continue;
            var entry = observation.Entry;
            var observers = CapturePlayFinalization(scope, state.PlayerZones, state.CardObjects,
                entry.PlayerId, entry.Source.ObjectId, entry.Types, paidMana);
            events[i] = ev with { Payload = new Dictionary<string, object?>(ev.Payload) {
                [CardPlayHistoryObservationKey] = observation with { FinalizationObservers = observers } } };
            return;
        }
    }

    // Capture before entry, responses or cleanup can change the active text.
    // Limited plays have only a completion observation. Their entering object
    // was not already present to observe its own finalization.
    private static FinalizationObserver[] CapturePlayFinalization(PlayFinalizationScope scope,
        IReadOnlyDictionary<string, PlayerZones> zones, IReadOnlyDictionary<string, CardObjectState> cards,
        string player, string playedId, int types, int? paidMana)
    {
        var observers = new List<FinalizationObserver>();
        var own = zones[player];
        foreach (var id in own.Base.Concat(own.Battlefields).Concat(own.LegendZone).Distinct().Order(StringComparer.Ordinal))
        {
            if (id == playedId || !cards.TryGetValue(id, out var source) || source.IsFaceDown
                || EffectiveFieldControllerId(zones, id, source) != player) continue;
            foreach (var instance in AttachedRuleTextRules.Instances(zones, cards, source))
            foreach (var (ability, timing) in scope.Matching(instance.CardNo, types))
            {
                var context = new UnitEventContext(instance.CardNo, source.ObjectGeneration,
                    source.CopyFaceTransitions?.Count ?? 0, 0, timing, source.TokenFactoryCardNo, instance.Origin);
                observers.Add(new(new(id, player, context), instance.Id, ability, paidMana));
            }
        }
        return observers.ToArray();
    }

    // Called only on the first insertion of this PlayId into Finalized.
    // Printed and copied instances each earn their own respondable trigger.
    private static void QueuePlayFinalization(MatchState state, CardPlayHistoryEntry entry,
        FinalizationObserver[] captured, List<TriggerQueueItemState> queue, List<GameEvent> events)
    {
        var printed = PrintedManaCost(entry.CardNo);
        foreach (var candidate in captured.DistinctBy(c => (c.InstanceId, c.AbilityId)))
        {
            var observer = candidate.Observer;
            var fact = new FinalizedPlayTrigger(entry.PlayId, candidate.AbilityId, printed, entry.PaidMana ?? candidate.PaidMana);
            observer = observer with { Context = observer.Context with { FinalizedPlay = fact } };
            var trigger = UnitEventTrigger(observer, state.Tick, queue.Count, "CARD_PLAYED");
            queue.Add(trigger);
            events.Add(RedactQueuedUnitEventSource(state, trigger, BuildTriggerQueuedEvent(trigger)));
        }
    }

    private static bool ValidFinalizedPlay(MatchState state, UnitEventContext context, string? controller)
        => context.FinalizedPlay is { } fact && fact.PaidMana is not < 0
            && state.CardPlays.Finalized.Any(play => play.PlayId == fact.PlayId
                && (controller is null || play.PlayerId == controller) && play.Tick <= context.CapturedTick
                && (context.Timing == PlayFinalizationScope.Card || (play.Types & 4) != 0)
                && fact.PrintedMana == PrintedManaCost(play.CardNo)
                && (play.PaidMana is null || fact.PaidMana == play.PaidMana));
}
