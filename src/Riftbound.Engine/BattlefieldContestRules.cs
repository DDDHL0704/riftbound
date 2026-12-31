using Riftbound.Contracts;

namespace Riftbound.Engine;

/// <summary>CN 190.3 and 464.2.c: the player whose units caused the contest attacks.</summary>
internal static class BattlefieldContestRules
{
    internal const string InitiatorPrefix = "BATTLEFIELD_CONTEST_INITIATOR:";

    /// <summary>
    /// Test/recovery fixtures can import a board that is already contested at
    /// tick zero.  Such a position has no contest-causing command to resume;
    /// creating the normal cleanup/duel tasks would incorrectly block the
    /// first command against the imported state.  A contest created by the
    /// engine records its initiator, so it remains eligible for task creation.
    /// </summary>
    internal static bool IsInitialStaticContest(
        MatchState state,
        BattlefieldState battlefield,
        bool hasStateBasedCleanup)
    {
        if (state.Tick != 0
            || !string.Equals(state.Status, MatchStatuses.InProgress, StringComparison.Ordinal)
            || !string.Equals(state.Phase, MatchPhases.Main, StringComparison.Ordinal)
            || !string.Equals(state.TimingState, TimingStates.NeutralOpen, StringComparison.Ordinal)
            || state.StackItems.Count > 0
            || !string.IsNullOrWhiteSpace(state.PriorityPlayerId)
            || !string.IsNullOrWhiteSpace(state.FocusPlayerId)
            || state.TriggerQueue.Count > 0
            || state.PendingPayment is not null
            || state.PendingHandChoice is not null
            || state.PendingCardChoice is not null
            || state.PendingEffectPlay is not null
            || state.BattleState.IsActive
            || hasStateBasedCleanup)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(battlefield.ControllerId)
            && !string.Equals(battlefield.ControllerId, battlefield.ZonePlayerId, StringComparison.Ordinal))
        {
            return false;
        }

        var prefix = MarkerPrefix(battlefield.BattlefieldObjectId);
        return !state.UntilEndOfTurnEffects.Any(effect => effect.StartsWith(prefix, StringComparison.Ordinal));
    }

    public static string Initiator(MatchState state, BattlefieldState battlefield)
    {
        if (CoreRuleEngine.IsInitialBattleDuel(state, out var captured)
            && captured.BattlefieldId == battlefield.BattlefieldObjectId)
            return captured.InitialAttackingPlayerId!;
        return Recorded(state, battlefield.BattlefieldObjectId) ?? Presumed(state, battlefield);
    }

    private static string? Recorded(MatchState state, string battlefieldId)
    {
        var prefix = MarkerPrefix(battlefieldId);
        return state.UntilEndOfTurnEffects.FirstOrDefault(effect => effect.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
    }

    private static string Presumed(MatchState state, BattlefieldState battlefield)
    {
        // Imported positions may predate contest provenance. A controller's opponent
        // is the contester; ownership of the physical battlefield is irrelevant.
        var opposing = battlefield.OccupantControllerIds
            .Where(player => player != battlefield.ControllerId).ToArray();
        if (opposing.Length == 1) return opposing[0];
        return battlefield.OccupantControllerIds.Contains(state.TurnPlayerId, StringComparer.Ordinal)
            ? state.TurnPlayerId : battlefield.OccupantControllerIds.FirstOrDefault() ?? string.Empty;
    }

    public static MatchState RecordNewContests(MatchState state, MatchState? previous, string causingPlayerId,
        IReadOnlyList<GameEvent> events)
    {
        if (previous is null) return state;
        var markers = state.UntilEndOfTurnEffects.ToHashSet(StringComparer.Ordinal);
        var changed = false;
        var before = previous.BattlefieldStates;
        foreach (var battlefield in state.BattlefieldStates.Values.Where(field => field.Contested && !IsFoughtOver(state, field.BattlefieldObjectId)))
        {
            before.TryGetValue(battlefield.BattlefieldObjectId, out var old);
            var recorded = Recorded(state, battlefield.BattlefieldObjectId);
            // CN 323.10, 468.5.a: that player may have no unit left there, or control the battlefield since. The other one contests it anew.
            if (old?.Contested == true && (recorded is null || recorded != battlefield.ControllerId
                && battlefield.OccupantControllerIds.Contains(recorded, StringComparer.Ordinal)))
                continue;
            var opposing = battlefield.OccupantControllerIds.Where(player => player != battlefield.ControllerId).ToArray();
            var entrants = battlefield.OccupantControllerIds
                .Except(old?.OccupantControllerIds ?? [], StringComparer.Ordinal).ToArray();
            var initiator = opposing.Length == 1 ? opposing[0] : entrants.Length == 1 ? entrants[0]
                : FirstEntrant(battlefield, events, previous, state)
                    ?? (battlefield.OccupantControllerIds.Contains(causingPlayerId, StringComparer.Ordinal)
                        ? causingPlayerId : Presumed(state, battlefield));
            if (string.IsNullOrWhiteSpace(initiator) || initiator == recorded) continue;
            var prefix = MarkerPrefix(battlefield.BattlefieldObjectId);
            markers.RemoveWhere(effect => effect.StartsWith(prefix, StringComparison.Ordinal));
            markers.Add(prefix + initiator);
            changed = true;
        }
        return changed ? state with { UntilEndOfTurnEffects = markers.Order(StringComparer.Ordinal).ToArray() } : state;
    }

    // CN 190.3.a.1–2: the first unit to enter or change sides starts the
    // contest here. One spell (including its repeats) can contest several fields.
    private static string? FirstEntrant(BattlefieldState field, IReadOnlyList<GameEvent> events,
        MatchState previous, MatchState state)
    {
        foreach (var entry in events)
        {
            var data = entry.Payload;
            var destination = entry.Kind switch
            {
                "UNIT_MOVED_TO_BATTLEFIELD" => data.GetValueOrDefault("battlefieldObjectId") as string
                    ?? (data.GetValueOrDefault("targetObjectId") is string mover
                        ? state.ObjectLocations.GetValueOrDefault(mover)?.BattlefieldObjectId : null),
                "UNIT_PLAYED_TO_BATTLEFIELD" when data.GetValueOrDefault("destination") is string zone
                    && zone.StartsWith("BATTLEFIELD:", StringComparison.Ordinal) => zone["BATTLEFIELD:".Length..],
                "UNIT_TOKEN_CREATED" => data.GetValueOrDefault("battlefieldId") as string
                    ?? data.GetValueOrDefault("battlefieldObjectId") as string,
                "UNIT_CONTROL_GAINED" or "UNIT_CONTROL_RETURNED" when data.GetValueOrDefault("destinationZone") is not "BASE"
                    && data.GetValueOrDefault("targetObjectId") is string unit
                    => previous.ObjectLocations.GetValueOrDefault(unit)?.BattlefieldObjectId
                        ?? state.ObjectLocations.GetValueOrDefault(unit)?.BattlefieldObjectId,
                _ => null
            };
            if (destination != field.BattlefieldObjectId) continue;
            var controller = data.GetValueOrDefault("controllerId") as string ?? data.GetValueOrDefault("playerId") as string;
            if (controller is not null && controller != field.ControllerId) return controller;
        }
        return null;
    }

    // CN 190.3.b: a battlefield stays contested by the same player for as long as a duel or a battle goes on there.
    internal static bool IsFoughtOver(MatchState state, string battlefieldId)
        => BattlefieldTaskMarkers.ActiveSpellDuelBattlefieldId(state) == battlefieldId
            || state.BattleState.IsActive && state.BattleState.BattlefieldObjectId == battlefieldId
            || state.PendingBattleResult?.BattlefieldId == battlefieldId
            || CoreRuleEngine.IsInitialBattleDuel(state, out var battle) && battle.BattlefieldId == battlefieldId;

    private static string MarkerPrefix(string battlefieldId) => InitiatorPrefix + battlefieldId + ":";
}
