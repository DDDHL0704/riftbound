using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;

internal static class CopiedDuelInsightOpening
{
    internal static async Task Play(JsonElement row, Func<MatchState> state,
        Func<string, GameCommand, Task> submit, Func<Task> cold)
    {
        await PlayFirstDuel(row, state, submit, cold);
        await submit("P1", new PassFocusCommand());
        await submit("P2", new PassFocusCommand());
        await submit("P1", new EndTurnCommand());
        await cold();
        await submit("P2", GameCommandJsonMapper.Map(row.GetProperty("acceptedCommands").EnumerateArray().Last().GetProperty("rawCommand")));
    }

    internal static async Task PlayFirstDuel(JsonElement row, Func<MatchState> state,
        Func<string, GameCommand, Task> submit, Func<Task>? cold = null)
    {
        // Start a fresh match using the fixture's deck and plays up to Diana's move.
        // The server supplies trigger and payment IDs for this match at the first duel.
        var entries = row.GetProperty("acceptedCommands").EnumerateArray().ToArray();
        for (var i = 0; i < entries.Length; i++)
        {
            var command = GameCommandJsonMapper.Map(entries[i].GetProperty("rawCommand"));
            if (cold is not null && (i == 6 || command is AssembleEquipmentCommand or MoveUnitCommand or PlayCardCommand { CardNo: "UNL-079/219" or "SFD·059/221" }))
                await cold();
            await submit(entries[i].GetProperty("playerId").GetString()!, command);
            if (command is MoveUnitCommand) break;
        }

        var triggers = state().TriggerQueue;
        if (triggers.Count != row.GetProperty("songs").GetInt32() + 1
            || triggers[0].InsightContext?.Origin is not null || triggers.Skip(1).Any(t => t.InsightContext?.Origin is null)
            || triggers.Any(t => t.SourceObjectId != row.GetProperty("host").GetString() || t.InsightContext?.Kind != "DUEL"))
            throw new InvalidOperationException("Expected Diana and each attached Song at the first duel.");
        await submit("P1", new OrderTriggersCommand(OrderedTriggerIds: triggers.Select(t => t.TriggerId).ToArray()));
        foreach (var trigger in triggers.Reverse())
        {
            if (state().PendingPayment is not { PlayerId: "P1", PaymentWindow: "INSIGHT_EFFECT", ManaCost: 1 } payment
                || payment.ResolvingStackItemId != $"ordered-{trigger.TriggerId}")
                throw new InvalidOperationException("Expected a separate Insight payment for each skill.");
            await submit("P1", new PayCostCommand(payment.PaymentId, payment.PaymentWindow, ["DECLINE"]));
        }
    }
}
