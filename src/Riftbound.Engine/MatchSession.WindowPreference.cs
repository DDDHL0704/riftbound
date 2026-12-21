using System.Collections.Immutable;
using System.Text.Json;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class MatchSession
{
    // Seat preferences span games and survive rewinds. A new room starts with neither seat opted in.
    private volatile ImmutableHashSet<string> stopSeats = ImmutableHashSet<string>.Empty;

    private void SetWindowPreference(string playerId, bool enabled)
    {
        var seat = state.Seats[playerId];
        stopSeats = enabled ? stopSeats.Add(seat) : stopSeats.Remove(seat);
    }

    public ActionPromptDto WithWindowPreference(ActionPromptDto prompt)
    {
        var enabled = state.Seats.TryGetValue(prompt.PlayerId, out var seat) && stopSeats.Contains(seat);
        return prompt.StopAtEveryWindow == enabled ? prompt : prompt with { StopAtEveryWindow = enabled };
    }

    private async ValueTask<ResolutionResult> RecordWindowPreferenceAsync(string playerId, string intentId,
        SetStopAtEveryWindowCommand command, JsonElement? raw, TypedCommandInput typed, CancellationToken cancellationToken)
    {
        // Under the same serial gate as declarations. Do not advance the timeline, reset a
        // clock or replace a pending rewind request just because a player changed a setting.
        var tick = ServerTick;
        var result = new ResolutionResult(true, null, state, [], new Dictionary<string, SnapshotDto>(),
            new Dictionary<string, ActionPromptDto>()) { TimelineTick = tick };
        await journal.RecordAsync(new MatchJournalEntry(RoomId, playerId, intentId, command.CmdType, raw,
            tick, tick, lastEventSequence, lastEventSequence, true, null, state, [], result.Snapshots,
            result.Prompts, JournalTime.GetUtcNow())
        {
            OpeningSeed = openingSeed,
            TypedCommand = raw is null ? typed : null,
            ErrorCode = null
        }, cancellationToken).ConfigureAwait(false);
        SetWindowPreference(playerId, command.Enabled);
        return result;
    }
}
