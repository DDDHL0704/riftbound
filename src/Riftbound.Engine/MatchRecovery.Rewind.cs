using System.Text.Json;
using Riftbound.Contracts;
using static Riftbound.Engine.MatchRecoveryValidator;

namespace Riftbound.Engine;

// The append-only journal uses transport ticks. The retained gameplay branch
// uses the original rule ticks for provenance checks, including IDs that embed them.
internal static class RewindRecoveryHistory
{
    private sealed record ActionNode(RecoveredCommand Command, ActionNode? Previous);
    private sealed record Point(long RuleTick, ActionNode? Previous);

    internal static (long TickOffset, IReadOnlyList<RecoveredCommand> Commands, IReadOnlyList<RecoveredEvent> Events)
        RetainedBranch(IReadOnlyList<RecoveredCommand> commands, IReadOnlyList<RecoveredEvent> events, List<string> errors,
            RuleChoiceContinuation? initialChoice = null)
    {
        // Preferences belong to the seat across branches. Only the full command replay needs them.
        if (commands.Any(c => c.CommandType == CommandTypes.SetStopAtEveryWindow))
            commands = commands.Where(c => c.CommandType != CommandTypes.SetStopAtEveryWindow).ToArray();
        if (!commands.Any(command => command.Accepted && MatchSession.IsRewindCommandType(command.CommandType))
            && !events.Any(e => e.Event.Kind is CoreRuleEngine.AssemblyCancelled or CoreRuleEngine.AmbushCancelled))
            return (0, commands, events);

        var points = new Dictionary<long, Point>();
        var eventsBySequence = events.ToLookup(record => record.Sequence);
        ActionNode? tail = null;
        long offset = 0;
        foreach (var command in commands.OrderBy(command => command.StartedEventSequence)
            .ThenBy(command => command.CompletedEventSequence))
        {
            if (!command.Accepted) continue;
            var step = command.StartedEventSequence + 1;
            var before = command.StartedTick - offset;
            if (command.CompletedEventSequence >= step)
                points.TryAdd(step, new Point(before, tail));

            if (MatchSession.IsRewindCommandType(command.CommandType))
            {
                var after = before;
                if (command.CommandType == CommandTypes.AcceptRewind)
                {
                    var rewind = eventsBySequence[step].FirstOrDefault()?.Event;
                    if (rewind is not { Kind: "MATCH_REWOUND", Payload: { } payload }
                        || !payload.TryGetValue("targetStep", out var value)
                        || !TryReadStep(value, out var targetStep) || targetStep >= step
                        || !points.TryGetValue(targetStep, out var target))
                    {
                        errors.Add($"accepted rewind at step {step} has no earlier target");
                        continue;
                    }
                    tail = target.Previous;
                    after = target.RuleTick;
                }
                offset = command.CompletedTick - after;
                continue;
            }

            var translated = command with { StartedTick = before, CompletedTick = command.CompletedTick - offset };
            tail = new ActionNode(translated, tail);
            if (eventsBySequence[step].FirstOrDefault()?.Event is { Kind: CoreRuleEngine.AssemblyCancelled or CoreRuleEngine.AmbushCancelled } cancelled)
            {
                // 358.5 restores the position but advances the rule tick. Only player rewinds change the transport offset.
                if (command.CompletedEventSequence == step && BeforePayment(tail, cancelled, eventsBySequence, initialChoice, out var prior))
                    tail = prior;
                else
                    errors.Add(cancelled.Kind == CoreRuleEngine.AssemblyCancelled
                        ? "cancelled assembly lacks its original command and replacement answers"
                        : "cancelled ambush lacks its original command and replacement answers");
            }
        }

        var retainedCommands = new List<RecoveredCommand>();
        for (var node = tail; node is not null; node = node.Previous)
            retainedCommands.Add(node.Command);
        retainedCommands.Reverse();

        var retainedEvents = new List<RecoveredEvent>();
        var currentCommand = 0;
        foreach (var record in events.OrderBy(record => record.Sequence))
        {
            while (currentCommand < retainedCommands.Count
                && record.Sequence > retainedCommands[currentCommand].CompletedEventSequence)
                currentCommand++;
            if (currentCommand == retainedCommands.Count) break;
            var command = retainedCommands[currentCommand];
            if (record.Sequence > command.StartedEventSequence)
                retainedEvents.Add(record with { Tick = command.CompletedTick });
        }
        return (offset, retainedCommands, retainedEvents);
    }

    private static bool BeforePayment(ActionNode tail, GameEvent cancelled, ILookup<long, RecoveredEvent> events,
        RuleChoiceContinuation? initialChoice, out ActionNode? prior)
    {
        prior = null;
        var ambush = cancelled.Kind == CoreRuleEngine.AmbushCancelled;
        var expected = ambush ? CommandTypes.PlayCard : CommandTypes.AssembleEquipment;
        // Walk the retained choices, since rewind votes can leave gaps in event numbers.
        while (tail.Command.CommandType == CommandTypes.PayCost)
        {
            var answer = tail.Command;
            if ((answer.RawCommand ?? answer.TypedCommand?.Value) is not { } input
                || !TryReadObjectString(input, "paymentWindow", out var window) || window != CoreRuleEngine.RuleChoiceWindow
                || !TryReadObjectString(input, "paymentId", out var id) || string.IsNullOrWhiteSpace(id))
                return false;
            // A resumed journal can start with the answer. Its opening checkpoint holds the original activation.
            if (tail.Previous is not { } previous)
                return initialChoice is { Intent: not null, Request: not null } && initialChoice.Intent.CommandType == expected
                    && initialChoice.Request.Id == id && initialChoice.Request.PlayerId == answer.PlayerId
                    && TryReadObjectString(initialChoice.Command, "cmdType", out var type) && type == expected
                    && Matches(initialChoice.Intent.PlayerId, initialChoice.Command);
            if (events[previous.Command.CompletedEventSequence].FirstOrDefault()?.Event is not { Kind: "RULE_CHOICE_REQUESTED" } request
                || !TryReadObjectString(request.Payload, "playerId", out var player) || player != answer.PlayerId
                || !TryReadObjectString(request.Payload, "choiceId", out var choice) || choice != id)
                return false;
            tail = previous;
        }
        var command = tail.Command;
        prior = tail.Previous;
        return command.CommandType == expected
            && (command.RawCommand ?? command.TypedCommand?.Value) is { } original
            && Matches(command.PlayerId, original);

        bool Matches(string player, JsonElement input)
        {
            if (!TryReadObjectString(cancelled.Payload, "playerId", out var actor) || actor != player) return false;
            // A cancelled play returns to hand, so its public event identifies only the declared battlefield.
            if (ambush)
                return TryReadObjectString(cancelled.Payload, "destination", out var field)
                    && TryReadObjectString(input, "destination", out var destination) && field == destination;
            return TryReadObjectString(cancelled.Payload, "sourceObjectId", out var source)
                && TryReadObjectString(input, "sourceObjectId", out var equipment) && source == equipment
                && TryReadObjectString(cancelled.Payload, "targetObjectId", out var target)
                && TryReadObjectString(input, "targetObjectId", out var host) && target == host;
        }
    }

    private static bool TryReadStep(object? value, out long step)
    {
        step = 0;
        if (value is long number)
        {
            step = number;
            return true;
        }
        return value is JsonElement { ValueKind: JsonValueKind.Number } element && element.TryGetInt64(out step);
    }
}
