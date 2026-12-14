using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed record RankedClockSample(MatchClockDto Clock, IReadOnlyDictionary<string, long> IdleElapsedMs);

public sealed partial class MatchSession
{
    // The live API injects a clock. Rules-only sessions can run with deterministic projections.
    private readonly TimeProvider? timeProvider;
    private TimeProvider JournalTime => timeProvider ?? TimeProvider.System;

    private sealed record ClockPosition(MatchClockDto Checkpoint, long MatchAnchor, long PlayerAnchor);

    // The snapshot reads this position together with the published rules state under seatGate.
    private ClockPosition? matchClock;
    private long? clockCommandStartedAt;
    private readonly Dictionary<string, long> idleStartedAtPlayerMs = new(StringComparer.Ordinal);
    private bool replayingClock;
    private MatchClockDto? replayClock;

    private void BeginClockCommand()
    {
        if (timeProvider is null) return;
        lock (seatGate)
            clockCommandStartedAt = timeProvider.GetTimestamp();
    }

    private void EndClockCommand()
    {
        if (timeProvider is null) return;
        lock (seatGate)
            clockCommandStartedAt = null;
    }

    internal void SetReplayClock(MatchClockDto? checkpoint)
    {
        replayingClock = true;
        replayClock = checkpoint;
    }

    private void RestoreClock(MatchClockDto? checkpoint)
    {
        if (checkpoint is null) return;
        // A process-local timestamp starts a fresh interval at the last durable totals.
        var now = JournalTime.GetTimestamp();
        matchClock = new(checkpoint, now, now);
        // A recovery keeps the total clock but grants a fresh wait for each pending action.
        foreach (var player in checkpoint.RunningPlayerIds)
            idleStartedAtPlayerMs[player] = checkpoint.PlayerElapsedMs[player];
    }

    private void PublishClock(MatchClockDto? checkpoint, long completedAt, string actor)
    {
        if (checkpoint is not null && Mode == MatchModes.Ranked)
        {
            foreach (var player in checkpoint.RunningPlayerIds)
            {
                // One player's command cannot reset the other's simultaneous wait.
                if (player == actor || matchClock?.Checkpoint.RunningPlayerIds.Contains(player) != true)
                    idleStartedAtPlayerMs[player] = checkpoint.PlayerElapsedMs[player];
            }
        }
        // A player can respond to the new position once the command has committed.
        matchClock = checkpoint is null ? null : new(checkpoint, completedAt, JournalTime.GetTimestamp());
        clockCommandStartedAt = null;
    }

    private MatchClockDto? CompleteClockCommand(ResolutionResult result, long completedAt, DateTimeOffset recordedAt)
    {
        if (replayingClock) return replayClock;
        if (timeProvider is null) return null;
        var running = result.State.Status == MatchStatuses.InProgress;
        var previous = matchClock?.Checkpoint;
        if (previous?.MatchRunning != true)
        {
            if (!running || result.State.Phase != MatchPhases.Mulligan) return previous;
            // Each game in a series starts a new clock when its mulligan opens.
            return new(result.State.Seats.Keys.ToDictionary(id => id, _ => 0L, StringComparer.Ordinal),
                ClockPlayers(result.Prompts), 0, true, recordedAt);
        }

        return AdvanceClock(matchClock!, completedAt, clockCommandStartedAt ?? completedAt, recordedAt) with
        {
            RunningPlayerIds = running ? ClockPlayers(result.Prompts) : [],
            MatchRunning = running
        };
    }

    public RankedClockSample? ReadRankedClock()
    {
        lock (seatGate)
        {
            return RankedClockSampleFor(ReadMatchClock());
        }
    }

    private RankedClockSample? RankedClockSampleFor(MatchClockDto? clock)
    {
        if (Mode != MatchModes.Ranked || !IsUnfinished || clock is not { MatchRunning: true }) return null;
        return new(clock, clock.RunningPlayerIds.ToDictionary(player => player,
            player => clock.PlayerElapsedMs[player] - idleStartedAtPlayerMs.GetValueOrDefault(player),
            StringComparer.Ordinal));
    }

    internal RankedClockSample? RankedClockSampleForSnapshot(MatchClockDto? clock) => RankedClockSampleFor(clock);

    private MatchClockDto? ReadMatchClock()
    {
        if (matchClock is not { } position) return null;
        if (replayingClock || !position.Checkpoint.MatchRunning) return position.Checkpoint;

        var now = JournalTime.GetTimestamp();
        var projection = AdvanceClock(position, now, clockCommandStartedAt ?? now, JournalTime.GetUtcNow());
        // The rules may resolve for a while before publishing the next decision.
        return clockCommandStartedAt is null ? projection : projection with { RunningPlayerIds = [] };
    }

    private MatchClockDto AdvanceClock(ClockPosition position, long matchAt, long playersAt, DateTimeOffset asOfUtc)
    {
        var checkpoint = position.Checkpoint;
        var playerDelta = JournalTime.GetElapsedTime(position.PlayerAnchor, playersAt).Ticks / TimeSpan.TicksPerMillisecond;
        var matchDelta = JournalTime.GetElapsedTime(position.MatchAnchor, matchAt).Ticks / TimeSpan.TicksPerMillisecond;
        return checkpoint with
        {
            PlayerElapsedMs = playerDelta == 0 || checkpoint.RunningPlayerIds.Count == 0
                ? checkpoint.PlayerElapsedMs
                : checkpoint.PlayerElapsedMs.ToDictionary(pair => pair.Key,
                    pair => pair.Value + (checkpoint.RunningPlayerIds.Contains(pair.Key) ? playerDelta : 0),
                    StringComparer.Ordinal),
            MatchElapsedMs = checkpoint.MatchElapsedMs + matchDelta,
            AsOfUtc = asOfUtc
        };
    }

    private static string[] ClockPlayers(IReadOnlyDictionary<string, ActionPromptDto> prompts)
        => prompts.Values.Where(prompt => prompt.Actionable).Select(prompt => prompt.PlayerId)
            .Order(StringComparer.Ordinal).ToArray();

    private static IReadOnlyDictionary<string, SnapshotDto> WithClock(
        IReadOnlyDictionary<string, SnapshotDto> snapshots, MatchClockDto? clock)
        => clock is null ? snapshots : snapshots.ToDictionary(pair => pair.Key,
            pair => pair.Value with { Clock = clock }, StringComparer.Ordinal);
}
