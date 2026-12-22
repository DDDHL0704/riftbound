using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    private readonly record struct BattlefieldScoreModifiers(
        int TurnOrdinal, string? DrawSourceObjectId, string[] PreventingPointSources);

    private readonly record struct BattlefieldScoreOutcome(
        string Kind, IReadOnlyList<string>? SourceObjectIds = null);

    internal static IReadOnlyDictionary<string, IReadOnlyDictionary<string, SnapshotConquestOutcomeDto>> BuildConquestOutcomes(
        MatchState state, IReadOnlyDictionary<string, BattlefieldState> battlefields, int winningScore)
    {
        if (battlefields.Count == 0)
            return new Dictionary<string, IReadOnlyDictionary<string, SnapshotConquestOutcomeDto>>();

        var playerIds = SeatPlayerIds(state);
        var modifiersByPlayer = playerIds.ToDictionary(id => id, id => ReadBattlefieldScoreModifiers(state, id), StringComparer.Ordinal);
        var victoryByPlayer = playerIds.ToDictionary(id => id,
            id => WinningPlayerId(ScoresAfterBattlefieldPoint(state.PlayerZones, state.PlayerScores, id), winningScore) == id,
            StringComparer.Ordinal);
        return battlefields.Keys.ToDictionary(battlefieldId => battlefieldId,
            battlefieldId => (IReadOnlyDictionary<string, SnapshotConquestOutcomeDto>)playerIds.ToDictionary(playerId => playerId,
                playerId =>
                {
                    var outcome = EvaluateBattlefieldScore(state, playerId, battlefieldId, true, winningScore, modifiersByPlayer[playerId]);
                    return new SnapshotConquestOutcomeDto(
                        outcome.Kind == "SCORE" && victoryByPlayer[playerId] ? "WIN" : outcome.Kind, outcome.SourceObjectIds);
                }, StringComparer.Ordinal),
            StringComparer.Ordinal);
    }

    private static BattlefieldScoreModifiers ReadBattlefieldScoreModifiers(MatchState state, string playerId)
    {
        // Global effects come from face-up field objects. Read them once per
        // player for all battlefields in a snapshot.
        var turnOrdinal = PlayerTurnOrdinal(state, playerId);
        return new(turnOrdinal, EarlyBattlefieldScoreDrawSource(state, playerId, turnOrdinal),
            PointGainPreventingSources(state, playerId));
    }

    private static BattlefieldScoreOutcome EvaluateBattlefieldScore(
        MatchState state, string playerId, string battlefieldId, bool conquest, int winningScore, BattlefieldScoreModifiers modifiers)
    {
        if (BattlefieldScoredThisTurn(state.UntilEndOfTurnEffects, battlefieldId, playerId))
            return new("SCORED");

        if (BattlefieldScoreDelayReleaseTurn(state, battlefieldId, modifiers.TurnOrdinal) is not null)
            return new("PREVENTED", [battlefieldId]);

        if (modifiers.DrawSourceObjectId is { } drawSourceObjectId)
            return new("DRAW_CARD", [drawSourceObjectId]);

        // CN 473.1.b counts this scoring action toward the final point.
        if (conquest && state.PlayerScores.GetValueOrDefault(playerId) >= winningScore - 1
            && state.PlayerZones.Values.SelectMany(zones => zones.Battlefields).Any(id =>
                id != battlefieldId && state.CardObjects.TryGetValue(id, out var card)
                && !card.IsFaceDown && IsBattlefieldCardObject(card)
                && !BattlefieldScoredThisTurn(state.UntilEndOfTurnEffects, id, playerId)))
            return new("DRAW_CARD");

        // Point prevention applies after replacement and still consumes the
        // scoring action. A delay above prevents the action itself.
        return modifiers.PreventingPointSources.Length > 0
            ? new("PREVENTED", modifiers.PreventingPointSources)
            : new("SCORE");
    }

    private static Dictionary<string, int> ScoresAfterBattlefieldPoint(
        IReadOnlyDictionary<string, PlayerZones> playerZones, IReadOnlyDictionary<string, int> scores, string playerId)
    {
        var next = playerZones.Keys.ToDictionary(id => id, id => scores.GetValueOrDefault(id), StringComparer.Ordinal);
        next[playerId] = next.GetValueOrDefault(playerId) + 1;
        return next;
    }

    private static int? BattlefieldScoreDelayReleaseTurn(MatchState state, string battlefieldId, int turnOrdinal)
        => turnOrdinal >= 0
            && state.CardObjects.TryGetValue(battlefieldId, out var card) && !card.IsFaceDown && IsBattlefieldCardObject(card)
            && state.PlayerZones.Values.Any(zones => zones.Battlefields.Contains(battlefieldId, StringComparer.Ordinal))
            && BattlefieldStaticAbilitySpecRules.TryGetAbility(
                card.CardNo, BattlefieldStaticAbilitySpecRules.IsBattlefieldScoreDelayUntilTurnAbility, out var ability)
            && ability.Amount > turnOrdinal
                ? ability.Amount : null;

    private static bool TryBuildBattlefieldScorePreventedEvent(
        MatchState state, string playerId, string preventedReason, IReadOnlyList<string> scoreSourceObjectIds,
        out GameEvent? scorePreventedEvent)
    {
        var turnOrdinal = PlayerTurnOrdinal(state, playerId);
        var sources = scoreSourceObjectIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(id => (Id: id, Release: BattlefieldScoreDelayReleaseTurn(state, id, turnOrdinal)))
            .Where(source => source.Release.HasValue).ToArray();
        scorePreventedEvent = sources.Length == 0 ? null
            : BuildBattlefieldScoreDelayedEvent(playerId, preventedReason, scoreSourceObjectIds,
                sources.Select(source => source.Id).ToArray(), turnOrdinal, sources.Min(source => source.Release!.Value));
        return scorePreventedEvent is not null;
    }

    // Core 470.3 and 471.1: conquering is the scoring action itself. Where a player cannot score yet they take control
    // without conquering, so nothing that waits for a conquest triggers.
    private static bool ConquestPrevented(MatchState state, string playerId, string battlefieldId, List<GameEvent> events)
    {
        if (!TryBuildBattlefieldScorePreventedEvent(state, playerId, "BATTLEFIELD_CONQUERED_SCORE", [battlefieldId], out var prevented))
            return false;
        events.Add(prevented!);
        return true;
    }

    private static GameEvent BuildBattlefieldScoreDelayedEvent(
        string playerId, string preventedReason, IReadOnlyList<string> scoreSourceObjectIds,
        IReadOnlyList<string> sourceObjectIds, int turnOrdinal, int releasedTurnOrdinal)
        => new("BATTLEFIELD_SCORE_PREVENTED",
            $"{playerId} 尚未进入第 {releasedTurnOrdinal} 回合，遗忘丰碑阻止其从此处得分",
            new Dictionary<string, object?>
            {
                ["playerId"] = playerId,
                ["trigger"] = "BATTLEFIELD_SCORE_DELAY_UNTIL_THIRD_TURN",
                ["sourceObjectIds"] = sourceObjectIds.ToArray(),
                ["preventedReason"] = preventedReason,
                ["scoreSourceObjectIds"] = scoreSourceObjectIds.ToArray(),
                ["turnOrdinal"] = turnOrdinal,
                ["releasedTurnOrdinal"] = releasedTurnOrdinal
            });
}
