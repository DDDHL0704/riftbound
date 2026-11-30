using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    internal const string BattlefieldCombatChoiceWindow = "BATTLEFIELD_COMBAT_ORDER";
    internal const string BattlefieldCombatChoiceMessage = "选择先在哪一处战场开始战斗";

    private static bool IsPendingBattlefieldDuel(MatchState state, BattlefieldState battlefield)
        => battlefield.Contested
            && !state.UntilEndOfTurnEffects.Contains(
                BattlefieldTaskMarkers.SpellDuelCompleted(battlefield.BattlefieldObjectId), StringComparer.Ordinal)
            && !state.UntilEndOfTurnEffects.Contains(
                BattlefieldTaskMarkers.BattleSkipped(battlefield.BattlefieldObjectId), StringComparer.Ordinal);

    private static bool IsStagedCombat(BattlefieldState battlefield)
        => battlefield.OccupantControllerIds.Count == 2;

    private static (MatchState State, IReadOnlyList<GameEvent> Events) RequestBattlefieldCombatChoice(
        MatchState state, IReadOnlyList<BattlefieldState> stagedCombats)
    {
        var battlefieldIds = stagedCombats.Select(battlefield => battlefield.BattlefieldObjectId).ToArray();
        var playerId = state.TurnPlayerId;
        var choiceId = $"{BattlefieldCombatChoiceWindow}:{state.Tick}:{playerId}";
        var next = state with
        {
            ActivePlayerId = playerId,
            PendingCardChoice = new(choiceId, BattlefieldCombatChoiceWindow, playerId, 1, 1,
                battlefieldIds, battlefieldIds, BattlefieldCombatChoiceMessage)
        };
        return (next, [new("CARD_CHOICE_REQUESTED", BattlefieldCombatChoiceMessage, new Dictionary<string, object?>
        {
            ["choiceId"] = choiceId,
            ["choiceWindow"] = BattlefieldCombatChoiceWindow,
            ["playerId"] = playerId,
            ["battlefieldObjectIds"] = battlefieldIds,
            ["tick"] = state.Tick
        })]);
    }

    private static ResolutionResult ResolveBattlefieldCombatChoice(
        MatchState state, string playerId, PendingCardChoiceState choice, IReadOnlyList<string> selectedObjectIds)
    {
        var battlefieldId = selectedObjectIds.Single();
        if (!state.BattlefieldStates.TryGetValue(battlefieldId, out var battlefield)
            || !IsPendingBattlefieldDuel(state, battlefield) || !IsStagedCombat(battlefield))
        {
            return RejectWithCorePrompts(state, "所选战场没有待发生的战斗。", ErrorCodes.InvalidTarget);
        }

        var (next, startEvents) = OpenBattlefieldSpellDuel(
            state with { Tick = state.Tick + 1, PendingCardChoice = null }, battlefield, playerId);
        var events = new List<GameEvent>
        {
            new("CARD_CHOICE_RESOLVED", "已选择先开始的战斗", new Dictionary<string, object?>
            {
                ["choiceId"] = choice.ChoiceId,
                ["choiceWindow"] = choice.ChoiceWindow,
                ["playerId"] = playerId,
                ["battlefieldObjectId"] = battlefieldId,
                ["tick"] = next.Tick
            })
        };
        events.AddRange(startEvents);
        return new(true, null, next, events, ResolutionResult.BuildSnapshots(next), BuildCorePrompts(next));
    }
}
