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

    // CN 323.11–12, 463.1: the turn player orders combats first, then the remaining non-combat duels.
    private static BattlefieldState[] NextBattlefieldDuels(MatchState state)
    {
        var pending = state.BattlefieldStates.Values
            .Where(field => IsPendingBattlefieldDuel(state, field))
            .OrderBy(field => field.BattlefieldObjectId, StringComparer.Ordinal)
            .ToArray();
        var combats = pending.Where(IsStagedCombat).ToArray();
        return combats.Length > 0 ? combats : pending;
    }

    private static (MatchState State, IReadOnlyList<GameEvent> Events) RequestBattlefieldCombatChoice(
        MatchState state, IReadOnlyList<BattlefieldState> duels)
    {
        var battlefieldIds = duels.Select(battlefield => battlefield.BattlefieldObjectId).ToArray();
        var message = IsStagedCombat(duels[0]) ? BattlefieldCombatChoiceMessage : "选择先在哪一处战场开始法术对决";
        var playerId = state.TurnPlayerId;
        var choiceId = $"{BattlefieldCombatChoiceWindow}:{state.Tick}:{playerId}";
        var next = state with
        {
            ActivePlayerId = playerId,
            PendingCardChoice = new(choiceId, BattlefieldCombatChoiceWindow, playerId, 1, 1,
                battlefieldIds, battlefieldIds, message)
        };
        return (next, [new("CARD_CHOICE_REQUESTED", message, new Dictionary<string, object?>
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
        var battlefield = NextBattlefieldDuels(state).FirstOrDefault(field => field.BattlefieldObjectId == battlefieldId);
        if (battlefield is null)
        {
            return RejectWithCorePrompts(state, "所选战场当前不能开始对决。", ErrorCodes.InvalidTarget);
        }

        var (next, startEvents) = OpenBattlefieldSpellDuel(
            state with { Tick = state.Tick + 1, PendingCardChoice = null }, battlefield);
        var events = new List<GameEvent>
        {
            new("CARD_CHOICE_RESOLVED", IsStagedCombat(battlefield) ? "已选择先开始的战斗" : "已选择先开始的法术对决", new Dictionary<string, object?>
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
