using Riftbound.Contracts;

namespace Riftbound.Engine;

// One physical death can qualify as unit, gear and token at the same time.
// The command's starting tick and occurrence distinguish repeated deaths even
// when a later token reuses an id. No transport event exposes this ledger.
internal sealed record PermanentDeath(long OriginTick, int Ordinal, ObjectBinding Permanent,
    string ControllerId, bool WasUnit, bool WasEquipment, bool WasToken);

internal sealed class TurnDeathScope : IDisposable
{
    internal const string FriendlyTokenEnd = "EACH_END_FRIENDLY_TOKEN_DIED";
    private static readonly AsyncLocal<TurnDeathScope?> Active = new();
    private readonly TurnDeathScope? previous = Active.Value;
    private readonly Dictionary<string, UnitEventAbilitySpec> skills;
    internal static TurnDeathScope? Current => Active.Value;

    internal TurnDeathScope(params (string CardNo, UnitEventAbilitySpec Skill)[] definitions)
    {
        skills = definitions.Where(d => d.Skill.Timing == FriendlyTokenEnd && d.Skill.SourceInLegendZone)
            .ToDictionary(d => d.CardNo, d => d.Skill, StringComparer.Ordinal);
        Active.Value = skills.Count == 0 ? null : this;
    }

    public void Dispose() => Active.Value = previous;

    internal UnitEventAbilitySpec? Find(string cardNo) => skills.GetValueOrDefault(cardNo);
}

public sealed partial class CoreRuleEngine
{
    internal static IEnumerable<PermanentDeath> FriendlyDeathsThisTurn(MatchState state, string player)
        => state.DeathLedger.TurnNumber == state.TurnNumber && state.DeathLedger.Permanents is { } deaths
            ? deaths.Where(d => d.ControllerId == player) : [];

    internal static int FriendlyEquipmentDeathsThisTurn(MatchState state, string player)
        => FriendlyDeathsThisTurn(state, player).Count(d => d.WasEquipment);

    // Rebuild from the original checkpoint, never from an outer action's
    // preview. A completed payment can commit its own slice before that action.
    private static ResolutionResult CommitTurnDeaths(MatchState before, ResolutionResult result,
        List<(int Turn, PermanentDeath Death)> pending, int start = 0)
    {
        var state = result.State;
        var prior = before.DeathLedger.TurnNumber == state.TurnNumber ? before.DeathLedger.Permanents : null;
        var deaths = (prior ?? []).Concat(pending.Skip(start).Where(d => d.Turn == state.TurnNumber)
            .Select(d => d.Death)).DistinctBy(d => (d.OriginTick, d.Ordinal)).ToArray();
        if (deaths.Length == 0) return result;
        return result with { State = state with { DeathLedger = state.DeathLedger with {
            TurnNumber = state.TurnNumber, Permanents = deaths } } };
    }

    // LGC 205/252: check the legend controller on either player's end step.
    private static IEnumerable<TriggerQueueItemState> CaptureTokenDeathEndAbilities(MatchState state, TurnDeathScope scope)
    {
        var ordinal = 0;
        foreach (var (player, zones) in state.PlayerZones.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!FriendlyDeathsThisTurn(state, player).Any(d => d.WasToken)) continue;
            foreach (var id in zones.LegendZone)
            {
                if (!state.CardObjects.TryGetValue(id, out var source) || source.IsFaceDown
                    || source.CardNo is not { } no || scope.Find(no) is null) continue;
                var context = new UnitEventContext(no, source.ObjectGeneration, source.CopyFaceTransitions?.Count ?? 0,
                    0, TurnDeathScope.FriendlyTokenEnd);
                yield return UnitEventTrigger(new(id, player, context), state.Tick + 1, ordinal++,
                    "TURN_END_STEP_STARTED", TimingStates.NeutralClosed);
            }
        }
    }
}
