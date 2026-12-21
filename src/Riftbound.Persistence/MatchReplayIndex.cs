using System.Text.Json;
using Microsoft.Extensions.Logging;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Persistence;

// Only journal metadata is needed here. Never load command inputs, player views or rule identities.
internal readonly record struct ReplayCommandSpan(string CommandType, bool Accepted, long CompletedTick,
    long StartedEventSequence, long CompletedEventSequence);

internal readonly record struct ReplayEventHeader(long Sequence, string Kind, int? GameNumber = null,
    long? TargetStep = null, bool? Skipped = null, string? WinnerPlayerId = null);

internal sealed record ReplayBaseline(long Tick, bool InProgress, IReadOnlyList<MatchSeriesGameState> Games);

internal enum ReplayStartKind { Opening, Resumed, Skipped, Unavailable }

// Use the original (CompletedTick, CompletedEventSequence) snapshot key, even after a rewind.
// The event interval is (StartedEventSequence, CompletedEventSequence]. Only a resume has an empty one.
internal readonly record struct ReplayFramePosition(long CompletedTick, long StartedEventSequence,
    long CompletedEventSequence, bool UseCompletedSeriesGame = false);

internal sealed record ReplayGameIndex(int GameNumber, ReplayStartKind StartKind, string? WinnerPlayerId,
    IReadOnlyList<ReplayFramePosition> Frames);

internal sealed class MatchReplayIndex
{
    private sealed record FrameNode(ReplayFramePosition Position, FrameNode? Previous);

    private readonly List<ReplayGameIndex> games = [];
    private readonly Dictionary<long, FrameNode?> before = [];
    private readonly long lastEventSequence;
    private FrameNode? tail;
    private long sequence;
    private bool finished;
    private ReplayCommandSpan command;
    private ReplayBatch batch;

    internal static ReplayReadResult<IReadOnlyList<ReplayGameIndex>> Read(string roomId, ILogger logger,
        IEnumerable<ReplayCommandSpan> commands, IEnumerable<ReplayEventHeader> events,
        long lastEventSequence, ReplayBaseline? baseline = null) =>
        ReplayRead.Capture(roomId, logger, () =>
        {
            var index = new MatchReplayIndex(lastEventSequence, baseline);
            using var rows = events.GetEnumerator();
            foreach (var command in commands)
            {
                index.Begin(command);
                if (!command.Accepted) continue;
                for (var i = command.StartedEventSequence; i < command.CompletedEventSequence; i++)
                {
                    if (!rows.MoveNext()) throw new InvalidDataException("Missing replay event.");
                    index.Append(rows.Current);
                }
            }
            if (rows.MoveNext()) throw new InvalidDataException("Unexpected replay event.");
            return index.Complete();
        });

    internal MatchReplayIndex(long lastEventSequence, ReplayBaseline? baseline)
    {
        this.lastEventSequence = lastEventSequence;
        if (baseline is not null)
        {
            foreach (var prior in baseline.Games.Where(game => game.Completed))
                games.Add(new(prior.GameNumber, prior.Skipped ? ReplayStartKind.Skipped : ReplayStartKind.Unavailable,
                    prior.WinnerPlayerId, []));
            if (baseline.InProgress)
                tail = new(new(baseline.Tick, 0, 0), null);
        }
    }

    // Read one command and its event headers at a time. Keep only branch
    // links and the markers needed by the current command.
    internal void Begin(ReplayCommandSpan span)
    {
        if (!span.Accepted || span.StartedEventSequence == span.CompletedEventSequence) return;
        if (finished || command.CompletedEventSequence != sequence || span.StartedEventSequence != sequence
            || span.CompletedEventSequence <= sequence || span.CompletedEventSequence > lastEventSequence)
            throw new InvalidDataException("Non-contiguous replay command spans.");
        command = span;
        batch = default;
    }

    internal void Append(ReplayEventHeader item)
    {
        if (item.Sequence != sequence + 1 || item.Sequence > command.CompletedEventSequence)
            throw new InvalidDataException("Non-contiguous replay event stream.");
        sequence = item.Sequence;
        var gameNumber = games.Count + 1;
        if (string.IsNullOrEmpty(item.Kind)) throw new JsonException("Missing event kind.");
        switch (item.Kind)
        {
            case "MATCH_STARTED":
                batch.Opened = true;
                break;
            case "MATCH_REWOUND":
                if (item.GameNumber is { } targetGame && targetGame != gameNumber)
                    throw new InvalidDataException("Replay rewind belongs to another game.");
                batch.TargetStep = item.TargetStep ?? throw new JsonException("Missing rewind targetStep.");
                break;
            case "GAME_LOSS_AWARDED":
                batch.Skipped = item.Skipped ?? throw new JsonException("Missing game loss skipped flag.");
                break;
            case "SERIES_GAME_COMPLETED":
                if (item.GameNumber is null) throw new JsonException("Missing series gameNumber.");
                if (item.GameNumber != gameNumber)
                    throw new InvalidDataException("Replay game numbers are not contiguous.");
                batch.SeriesGameEnded = true;
                batch.WinnerPlayerId = item.WinnerPlayerId;
                break;
            case "MATCH_WON":
            case "MATCH_DRAWN":
                batch.MatchEnded = true;
                batch.WinnerPlayerId = item.WinnerPlayerId;
                break;
        }

        if (sequence != command.CompletedEventSequence) return;
        var step = command.StartedEventSequence + 1;
        // The target is the position BEFORE the action. Keep the old tail, including at
        // an accepted rewind, so undoing that rewind can restore the discarded branch.
        if (tail is not null || batch.Opened)
            before.Add(step, tail);
        if (batch.TargetStep.HasValue != (command.CommandType == CommandTypes.AcceptRewind))
            throw new InvalidDataException("Replay rewind command and event disagree.");
        if (command.CommandType == CommandTypes.AcceptRewind)
        {
            if (batch.TargetStep is not { } target || target >= step || !before.TryGetValue(target, out tail))
                throw new InvalidDataException("Missing replay rewind target in this game.");
            return;
        }
        if (command.CommandType is CommandTypes.RequestRewind or CommandTypes.RejectRewind or CommandTypes.CancelRewind)
            return;

        if (batch.Opened && tail is not null)
            throw new InvalidDataException("Overlapping replay games.");
        if (batch.Opened || tail is not null)
            tail = new(new(command.CompletedTick, command.StartedEventSequence, sequence, batch.SeriesGameEnded), tail);

        if (!batch.SeriesGameEnded && !batch.MatchEnded) return;
        finished = batch.MatchEnded;
        // A whole-match forfeit between games has no new board. A skipped game, in
        // contrast, is a numbered result and must not renumber subsequent games.
        if (batch.Skipped)
        {
            if (tail is not null || !batch.SeriesGameEnded)
                throw new InvalidDataException("Skipped replay game has a playing position.");
            games.Add(new(gameNumber, ReplayStartKind.Skipped, batch.WinnerPlayerId, []));
        }
        else if (tail is not null)
        {
            var frames = new List<ReplayFramePosition>();
            for (var node = tail; node is not null; node = node.Previous)
                frames.Add(node.Position);
            frames.Reverse();
            var start = frames[0].CompletedEventSequence == 0 ? ReplayStartKind.Resumed : ReplayStartKind.Opening;
            games.Add(new(gameNumber, start, batch.WinnerPlayerId, frames.ToArray()));
        }
        else if (batch.SeriesGameEnded || command.CommandType != TournamentGameLossDecision.CommandType)
            throw new InvalidDataException("Missing replay opening.");

        tail = null;
        before.Clear();
    }

    internal IReadOnlyList<ReplayGameIndex> Complete()
    {
        if (!finished || sequence != lastEventSequence || tail is not null)
            throw new InvalidDataException("Incomplete finished replay journal.");
        return games.ToArray();
    }

    private struct ReplayBatch
    {
        internal bool Opened;
        internal bool SeriesGameEnded;
        internal bool MatchEnded;
        internal bool Skipped;
        internal long? TargetStep;
        internal string? WinnerPlayerId;
    }
}
