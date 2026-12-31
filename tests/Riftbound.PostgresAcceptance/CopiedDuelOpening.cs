using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;

internal static class CopiedDuelOpening
{
    // Keep the recorded choices, but obtain this game's opaque trigger and payment IDs.
    // The printed ability resolves first, so its copies are confirmed first (CN 337.1.b, 383.3.d).
    internal static async Task DeclineFirstDuel(JsonElement[] entries, int index, int songs, MatchState state,
        ActionPromptDto prompt, Func<GameCommand, Task<MatchState>> submit)
    {
        var candidate = prompt.Candidates!.Single(c => c.Enabled && c.Action == CommandTypes.OrderTriggers);
        var ids = JsonSerializer.SerializeToElement(candidate.Metadata).GetProperty("triggerIds").Deserialize<string[]>()!;
        var triggers = state.TriggerQueue;
        if (entries[index].GetProperty("playerId").GetString() != "P1" || ids.Length != songs + 1
            || !ids.SequenceEqual(triggers.Select(t => t.TriggerId))
            || triggers[0].InsightContext is not { Kind: "DUEL", Origin: null }
            || triggers.Skip(1).Any(t => t.InsightContext is not { Kind: "DUEL", Origin: not null }))
            throw new InvalidOperationException("Expected the original Duel and each attached copy in the ordering prompt.");

        state = await submit(new OrderTriggersCommand(OrderedTriggerIds: ids));
        foreach (var trigger in triggers.Reverse())
        {
            var entry = entries[++index];
            if (entry.GetProperty("playerId").GetString() != "P1"
                || GameCommandJsonMapper.Map(entry.GetProperty("rawCommand")) is not PayCostCommand
                    { PaymentWindow: "INSIGHT_EFFECT", PaymentChoiceIds: ["DECLINE"] } decision
                || state.PendingPayment is not { PlayerId: "P1", PaymentWindow: "INSIGHT_EFFECT", ManaCost: 1 } payment
                || state.StackItems.Single(i => i.StackItemId == payment.ResolvingStackItemId).InsightContext != trigger.InsightContext)
                throw new InvalidOperationException("Confirm each Duel skill once in insertion order for its own one-mana cost.");
            state = await submit(new PayCostCommand(payment.PaymentId, payment.PaymentWindow, decision.PaymentChoiceIds));
        }
    }
}
