using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    // CN 319–323, 323.5–6.a. Collect only the events of this cleanup, without
    // re-entering the turn sequence that is waiting for it to finish.
    private static ResolutionResult ClearUnoccupiedBattlefieldControl(
        MatchState before, ResolutionResult result, int eventOffset = 0)
    {
        // Between combat tasks the response window still says closed. Under
        // 309.2 the chain itself decides whether cleanup can run there.
        while (result.Accepted && result.State.Status == MatchStatuses.InProgress
            && (result.State.TimingState is TimingStates.NeutralOpen or TimingStates.SpellDuelOpen
                || result.State.PendingBattleResult is not null)
            && !IsChainUnfinished(result.State))
        {
            var state = result.State;
            // Only a prearranged test position can already lack a guard in
            // settled play. A chain can end several commands before combat does.
            var settled = before.TimingState is TimingStates.NeutralOpen or TimingStates.SpellDuelOpen
                && !IsChainUnfinished(before) && !IsResolvingBattlefield(before);
            var lost = state.BattlefieldStates.Values.Where(field => field.ControllerId is { } controller
                && !field.OccupantControllerIds.Contains(controller)
                && !BattlefieldContestRules.IsFoughtOver(state, field.BattlefieldObjectId)
                && !(settled && before.BattlefieldStates.TryGetValue(field.BattlefieldObjectId, out var prior)
                    && prior.ControllerId == controller && !prior.OccupantControllerIds.Contains(controller)))
                .OrderBy(field => field.BattlefieldObjectId, StringComparer.Ordinal).ToArray();
            if (lost.Length == 0) break;

            var cards = state.CardObjects.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
            var events = new List<GameEvent>();
            foreach (var field in lost)
            {
                cards[field.BattlefieldObjectId] = cards[field.BattlefieldObjectId] with { ControllerId = null };
                events.Add(new("BATTLEFIELD_CONTROL_LOST", "未留有己方单位，失去战场控制权",
                    new Dictionary<string, object?> {
                        ["playerId"] = field.ControllerId, ["battlefieldObjectId"] = field.BattlefieldObjectId,
                        ["previousControllerId"] = field.ControllerId, ["reason"] = "OPEN_CLEANUP_NO_CONTROLLED_UNITS" }));
            }
            var zones = NormalizeZonesForSeats(state);
            var locations = state.ObjectLocations.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
            events.AddRange(ApplyIllegalStandbyCleanup(zones, cards, locations).Events);
            var next = state with { CardObjects = cards, PlayerZones = zones,
                ObjectLocations = ReconcileObjectLocations(locations, zones) };
            var cleanup = result with { State = next, Events = events,
                Snapshots = ResolutionResult.BuildSnapshots(next), Prompts = BuildCorePrompts(next) };
            var collected = CollectResolutionEffects(state, cleanup, eventOffset + result.Events.Count);
            var addition = FinishResolutionEffects(state, collected, ConfirmCollectedTriggers(state, collected));
            result = addition with { Events = [.. result.Events, .. addition.Events] };
            before = state;
        }
        return result;
    }
}
