using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

// Run on committed commands only. A duel may begin in the command that removes
// the last item, and the new attacking skills may already be on the next chain.
public sealed class BattlefieldWalkChecks
{
    public int Games { get; private set; }
    public int Steps { get; private set; }
    public int OpenChecks { get; private set; }
    public int Duels { get; private set; }

    public void Step(int game, MatchState before, string player, GameCommand command, ResolutionResult result)
    {
        Assert.True(result.Accepted);
        Steps++;
        Games = game;
        var state = result.State;
        if (state.TimingState is TimingStates.NeutralOpen or TimingStates.SpellDuelOpen
            && !CoreRuleEngine.IsChainUnfinished(state))
        {
            // Walks start from real decks. Once settled, no field is exempt.
            var settled = !state.SpellDuelState.IsActive && !state.BattleState.IsActive && state.PendingBattleResult is null;
            if (settled) OpenChecks++;
            foreach (var field in state.BattlefieldStates.Values)
                if (field.ControllerId is { } owner && (settled || !BattlefieldContestRules.IsFoughtOver(state, field.BattlefieldObjectId)))
                    Assert.True(field.OccupantControllerIds.Contains(owner),
                        $"Game {game} step {Steps} {command.CmdType}: empty controlled field {field.BattlefieldObjectId}");
        }

        if (!result.Events.Any(e => e.Kind == "SPELL_DUEL_STARTED"))
        {
            if (state.SpellDuelState.IsActive && !before.SpellDuelState.IsActive)
                Assert.Fail($"Game {game} step {Steps}: duel opened without an event");
            return;
        }

        var stack = before.StackItems.Select(i => i.StackItemId).ToHashSet();
        var waiting = before.TriggerQueue.Where(CoreRuleEngine.IsImmediateTrigger).Select(t => t.TriggerId).ToHashSet();
        var withdrawn = 0;
        foreach (var e in result.Events)
        {
            string? Id(string key) => e.Payload.GetValueOrDefault(key) as string;
            switch (e.Kind)
            {
                case "TRIGGER_QUEUED" when Id("triggerId") is { } id:
                    if (!state.TriggerQueue.Any(t => t.TriggerId == id && !CoreRuleEngine.IsImmediateTrigger(t)))
                        waiting.Add(id);
                    break;
                case "TRIGGER_EXPIRED" or "TRIGGER_RESOLVED" or "TRIGGER_PAYMENT_DECLINED":
                    waiting.Remove(Id("triggerId")!);
                    break;
                case "TRIGGERS_MOVED_TO_STACK":
                    if (e.Payload.GetValueOrDefault("orderedTriggerIds") is IEnumerable<string> order) waiting.ExceptWith(order);
                    if (e.Payload.GetValueOrDefault("stackItemIds") is IEnumerable<string> items) stack.UnionWith(items);
                    break;
                case "STACK_ITEM_ADDED": stack.Add(Id("stackItemId")!); break;
                case "STACK_ITEM_RESOLVED" or "PERMANENT_CONFIRMED": stack.Remove(Id("stackItemId")!); break;
                case "STACK_ITEM_COUNTERED": stack.Remove(Id("targetStackItemId")!); break;
                case "TRIGGER_NOT_CONFIRMED": withdrawn++; break; // No private item ID in this event.
                case "SPELL_DUEL_STARTED":
                    Duels++;
                    Assert.True(stack.Count == withdrawn && waiting.Count == 0,
                        $"Game {game} step {Steps} {command.CmdType}: duel with {stack.Count - withdrawn} items, {waiting.Count} triggers");
                    break;
            }
        }
    }
}
