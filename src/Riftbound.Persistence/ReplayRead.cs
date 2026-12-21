using System.Text.Json;
using Microsoft.Extensions.Logging;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public sealed record ReplayReadResult<T>(T? Value, string? ErrorCode = null, string? Message = null,
    int? RetryAfterSeconds = null, int? GameNumber = null, int? FrameIndex = null) where T : class;

// The rule tick in State can move backwards. These are the actual row keys
// from state_snapshots, not values copied from the requested index position.
internal sealed record ReplayCheckpoint(long Tick, long LastEventSequence, MatchState State);

internal static class ReplayRead
{
    internal static ReplayReadResult<ViewingFrameDto> Frame(string roomId, ILogger logger, ReplayGameIndex game,
        int frameIndex, ReplayCheckpoint? checkpoint, IReadOnlyList<GameEvent> events,
        string? selfPlayerId = null, MatchClockDto? clock = null)
    {
        if (selfPlayerId is not null && (selfPlayerId.Length == 0 || checkpoint?.State.Seats.ContainsKey(selfPlayerId) == false))
            return new(null, "REPLAY_VIEW_FORBIDDEN", "不能查看该视角");

        return Capture(roomId, logger, () =>
        {
            if ((uint)frameIndex >= game.Frames.Count || checkpoint is null || checkpoint.State.RoomId != roomId)
                throw new InvalidDataException("Missing replay checkpoint.");
            var step = game.Frames[frameIndex];
            if (checkpoint.Tick != step.CompletedTick || checkpoint.LastEventSequence != step.CompletedEventSequence)
                throw new InvalidDataException("Wrong replay checkpoint.");
            if (!step.UseCompletedSeriesGame && (checkpoint.State.Status is not (MatchStatuses.InProgress or MatchStatuses.Finished)
                || (checkpoint.State.SeriesState?.Games.LastOrDefault()?.GameNumber ?? 1) != game.GameNumber))
                throw new InvalidDataException("Wrong replay game.");
            if (events.Count != step.CompletedEventSequence - step.StartedEventSequence)
                throw new InvalidDataException("Incomplete replay event batch.");
            return ResolutionResult.BuildViewingFrame(checkpoint.State, events, game.GameNumber, step.CompletedTick,
                step.UseCompletedSeriesGame, selfPlayerId, clock);
        }, game.GameNumber, frameIndex);
    }

    // Do not log the exception itself. JSON errors can include card identities,
    // payload text or private dictionary keys. Cancellation and store failures
    // are not evidence of an incompatible or incomplete game.
    internal static ReplayReadResult<T> Capture<T>(string roomId, ILogger logger, Func<T> read,
        int? gameNumber = null, int? frameIndex = null) where T : class
    {
        try
        {
            return new(read());
        }
        catch (Exception error) when (error is InvalidDataException or JsonException)
        {
            return Failure<T>(roomId, logger, error, gameNumber, frameIndex);
        }
    }

    internal static ReplayReadResult<T> Failure<T>(string roomId, ILogger logger, Exception error,
        int? gameNumber = null, int? frameIndex = null) where T : class
    {
        var code = error is JsonException ? "REPLAY_INCOMPATIBLE" : "REPLAY_INCONSISTENT";
        logger.LogWarning("Replay unavailable in room {RoomId} at {Stage}, game {GameNumber}, frame {FrameIndex}: {ErrorCode}",
            roomId, frameIndex is null ? "index" : "frame", gameNumber, frameIndex, code);
        return new(null, code, error is JsonException ? "版本不兼容" : "这场回放不可用",
            GameNumber: gameNumber, FrameIndex: frameIndex);
    }
}
