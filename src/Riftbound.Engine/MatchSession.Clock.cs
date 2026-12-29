using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed record RankedClockSample(MatchClockDto Clock, long Timestamp,
    IReadOnlyDictionary<string, long> PlayerElapsedTicks, IReadOnlyDictionary<string, long> IdleElapsedTicks);

public sealed partial class MatchSession
{
    // The live API injects a clock. Rules-only sessions can run with deterministic projections.
    private readonly TimeProvider? timeProvider;
    private TimeProvider JournalTime => timeProvider ?? TimeProvider.System;

    private sealed record ClockPosition(MatchClockDto Checkpoint, long MatchAnchor, long PlayerAnchor,
        IReadOnlyDictionary<string, long>? RankedPlayerElapsedTicks, long? LongestIdleTicksAtAnchor);

    // The snapshot reads this position together with the published rules state under seatGate.
    private ClockPosition? matchClock;
    private long? clockCommandStartedAt;
    private readonly Dictionary<string, long> idleStartedAtPlayerTicks = new(StringComparer.Ordinal);
    private bool replayingClock;
    private MatchClockDto? replayClock;
    private IReadOnlyDictionary<string, long>? replayRankedPlayerElapsedTicks;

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

    internal void SetReplayClock(RecoveredCommand command)
    {
        replayingClock = true;
        replayClock = command.Clock;
        replayRankedPlayerElapsedTicks = command.RankedPlayerElapsedTicks;
    }

    private static MatchClockDto EmptyClock(MatchState state, DateTimeOffset now) =>
        new(state.Seats.Keys.ToDictionary(id => id, _ => 0L, StringComparer.Ordinal), [], 0, false, now);

    private void RestoreClock(MatchClockDto? checkpoint, IReadOnlyDictionary<string, long>? rankedPlayerElapsedTicks)
    {
        if (checkpoint is null) return;
        // Restart from the durable totals and grant a fresh wait to each pending action.
        var now = JournalTime.GetTimestamp();
        PublishClock(checkpoint, rankedPlayerElapsedTicks, now, now, actor: null);
    }

    private void PublishClock(MatchClockDto? checkpoint, IReadOnlyDictionary<string, long>? rankedPlayerElapsedTicks,
        long matchAnchor, long playerAnchor, string? actor)
    {
        long? longestIdle = null;
        if (checkpoint is not null && Mode == MatchModes.Ranked)
        {
            // Older journal entries have only the public millisecond totals.
            rankedPlayerElapsedTicks ??= ToPlayerTicks(checkpoint);
            foreach (var player in checkpoint.RunningPlayerIds)
            {
                // An accepted command resets only its actor and players becoming actionable.
                if (actor is null || player == actor || matchClock?.Checkpoint.RunningPlayerIds.Contains(player) != true)
                    idleStartedAtPlayerTicks[player] = rankedPlayerElapsedTicks[player];
                var idle = rankedPlayerElapsedTicks[player] - idleStartedAtPlayerTicks[player];
                longestIdle = Math.Max(longestIdle ?? 0, idle);
            }
        }
        Volatile.Write(ref matchClock, checkpoint is null
            ? null
            : new(checkpoint, matchAnchor, playerAnchor, rankedPlayerElapsedTicks, longestIdle));
        clockCommandStartedAt = null;
    }

    // This read only selects work. The worker takes its locks and samples again before deciding.
    public bool HasExpiredRankedActionDeadline(TimeSpan total, TimeSpan idle)
    {
        if (Volatile.Read(ref matchClock) is not
            { Checkpoint.MatchRunning: true, RankedPlayerElapsedTicks: { } playerTicks } position)
            return false;

        var elapsed = JournalTime.GetElapsedTime(position.PlayerAnchor, JournalTime.GetTimestamp()).Ticks;
        if (position.LongestIdleTicksAtAnchor is { } longestIdle && longestIdle + elapsed >= idle.Ticks)
            return true;

        foreach (var (player, charged) in playerTicks)
        {
            var accumulated = position.Checkpoint.RunningPlayerIds.Contains(player) ? charged + elapsed : charged;
            if (accumulated >= total.Ticks) return true;
        }
        return false;
    }

    private (MatchClockDto? Clock, IReadOnlyDictionary<string, long>? RankedPlayerElapsedTicks)
        CompleteClockCommand(ResolutionResult result, long completedAt, DateTimeOffset recordedAt)
    {
        if (replayingClock) return (replayClock, replayRankedPlayerElapsedTicks);
        if (timeProvider is null) return default;
        var running = result.State.Status == MatchStatuses.InProgress;
        var previous = matchClock;
        if (previous?.Checkpoint.MatchRunning != true)
        {
            // Keep a private look private: only a public action starts a paused room for both players.
            if (!running || result.OnlyFor is not null)
                return (previous?.Checkpoint, previous?.RankedPlayerElapsedTicks);
            var start = previous?.Checkpoint;
            if (state.Status != MatchStatuses.InProgress || start is null)
            {
                if (result.State.Phase != MatchPhases.Mulligan) return default;
                start = EmptyClock(result.State, recordedAt);
            }
            return (start with { RunningPlayerIds = ClockPlayers(result.Prompts), MatchRunning = true, AsOfUtc = recordedAt }, null);
        }

        var playersAt = result.OnlyFor is null ? clockCommandStartedAt ?? completedAt : completedAt;
        var (clock, playerTicks) = AdvanceClock(previous, completedAt, playersAt, recordedAt);
        return (clock with
        {
            RunningPlayerIds = running ? ClockPlayers(result.Prompts) : [],
            MatchRunning = running
        }, playerTicks);
    }

    public RankedClockSample? ReadRankedClock()
    {
        lock (seatGate)
        {
            ReadMatchClock(out var sample);
            return sample;
        }
    }

    private MatchClockDto? ReadMatchClock(out RankedClockSample? rankedClock)
    {
        rankedClock = null;
        if (matchClock is not { } position) return null;
        if (replayingClock || !position.Checkpoint.MatchRunning) return position.Checkpoint;

        var now = JournalTime.GetTimestamp();
        var (projection, playerTicks) = AdvanceClock(position, now, clockCommandStartedAt ?? now, JournalTime.GetUtcNow());
        // The rules may resolve for a while before publishing the next decision.
        if (clockCommandStartedAt is not null) projection = projection with { RunningPlayerIds = [] };
        if (playerTicks is not null && IsUnfinished)
            rankedClock = new(projection, now, playerTicks, projection.RunningPlayerIds.ToDictionary(player => player,
                player => playerTicks[player] - idleStartedAtPlayerTicks[player], StringComparer.Ordinal));
        return projection;
    }

    private (MatchClockDto Clock, IReadOnlyDictionary<string, long>? RankedPlayerElapsedTicks)
        AdvanceClock(ClockPosition position, long matchAt, long playersAt, DateTimeOffset asOfUtc)
    {
        var checkpoint = position.Checkpoint;
        var playerDelta = JournalTime.GetElapsedTime(position.PlayerAnchor, playersAt).Ticks;
        var playerTicks = position.RankedPlayerElapsedTicks;
        var playerMs = checkpoint.PlayerElapsedMs;
        if (playerDelta != 0 && checkpoint.RunningPlayerIds.Count > 0)
        {
            if (playerTicks is not null)
            {
                playerTicks = playerTicks.ToDictionary(pair => pair.Key,
                    pair => pair.Value + (checkpoint.RunningPlayerIds.Contains(pair.Key) ? playerDelta : 0),
                    StringComparer.Ordinal);
                playerMs = playerTicks.ToDictionary(pair => pair.Key,
                    pair => pair.Value / TimeSpan.TicksPerMillisecond, StringComparer.Ordinal);
            }
            else
            {
                var deltaMs = playerDelta / TimeSpan.TicksPerMillisecond;
                if (deltaMs != 0)
                    playerMs = playerMs.ToDictionary(pair => pair.Key,
                        pair => pair.Value + (checkpoint.RunningPlayerIds.Contains(pair.Key) ? deltaMs : 0),
                        StringComparer.Ordinal);
            }
        }

        return (checkpoint with
        {
            PlayerElapsedMs = playerMs,
            MatchElapsedMs = checkpoint.MatchElapsedMs
                + JournalTime.GetElapsedTime(position.MatchAnchor, matchAt).Ticks / TimeSpan.TicksPerMillisecond,
            AsOfUtc = asOfUtc
        }, playerTicks);
    }

    private static IReadOnlyDictionary<string, long> ToPlayerTicks(MatchClockDto checkpoint) =>
        checkpoint.PlayerElapsedMs.ToDictionary(pair => pair.Key,
            pair => pair.Value * TimeSpan.TicksPerMillisecond, StringComparer.Ordinal);

    private static string[] ClockPlayers(IReadOnlyDictionary<string, ActionPromptDto> prompts)
        => prompts.Values.Where(prompt => prompt.Actionable).Select(prompt => prompt.PlayerId)
            .Order(StringComparer.Ordinal).ToArray();

    private static IReadOnlyDictionary<string, SnapshotDto> WithClock(
        IReadOnlyDictionary<string, SnapshotDto> snapshots, MatchClockDto? clock)
        => clock is null ? snapshots : snapshots.ToDictionary(pair => pair.Key,
            pair => pair.Value with { Clock = clock }, StringComparer.Ordinal);
}
