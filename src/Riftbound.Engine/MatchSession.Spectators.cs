using System.Threading.Channels;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class MatchSession
{
    private HashSet<SpectatorFeed>? spectatorFeeds;

    public sealed record SpectatorUpdate(long Seq, bool Reset, bool Finished, Lazy<ViewingFrameDto> Frame);

    // Like SnapshotForRankedClock, capture references and the clock under seatGate. Projection
    // runs on the reader, never on the command path. Each committed board has one shared Lazy.
    public sealed class SpectatorFeed : IDisposable
    {
        private readonly MatchSession room;
        private readonly Channel<SpectatorUpdate> pending = Channel.CreateBounded<SpectatorUpdate>(
            new BoundedChannelOptions(4) { SingleWriter = true, AllowSynchronousContinuations = false });
        private long sequence;
        private bool closed;

        internal SpectatorFeed(MatchSession room) => this.room = room;

        public ChannelReader<SpectatorUpdate> Updates => pending.Reader;

        public SpectatorUpdate Capture()
        {
            lock (room.seatGate)
            {
                if (closed || room.removed) throw new MatchSessionException(ErrorCodes.MatchNotFound, "找不到房间。");
                if (room.state.Status == MatchStatuses.Finished)
                    throw new MatchSessionException(ErrorCodes.MatchFinished, "对局已结束。");
                var frame = Board(room.state, [], CurrentGameNumber(room.state), room.ServerTick, room.ReadMatchClock(out _));
                (room.spectatorFeeds ??= []).Add(this);
                DiscardPending();
                return new(sequence, true, false, frame);
            }
        }

        // All writers (including resync and dispose) hold seatGate. An unresponsive client
        // loses its backlog, never the newest full board. The next seq may therefore jump.
        internal void Offer(Lazy<ViewingFrameDto> frame, bool reset, bool finished)
        {
            var update = new SpectatorUpdate(++sequence, reset, finished, frame);
            if (!reset && pending.Writer.TryWrite(update)) return;
            DiscardPending();
            pending.Writer.TryWrite(update with { Reset = true });
        }

        private void DiscardPending()
        {
            while (pending.Reader.TryRead(out _)) { }
        }

        public void Dispose()
        {
            lock (room.seatGate)
            {
                closed = true;
                room.spectatorFeeds?.Remove(this);
                DiscardPending();
                pending.Writer.TryComplete();
            }
        }
    }

    public SpectatorFeed CreateSpectatorFeed() => new(this);

    private static Lazy<ViewingFrameDto> Board(MatchState position, IReadOnlyList<GameEvent> events,
        int game, long tick, MatchClockDto? clock, bool completed = false) =>
        new(() => ResolutionResult.BuildViewingFrame(position, events, game, tick, completed, clock: clock));

    // Called only for accepted commands after journal success, inside the state publication lock.
    private void PublishSpectatorCommit(ResolutionResult result, string commandType, MatchClockDto? clock)
    {
        if (spectatorFeeds is not { Count: > 0 } feeds || result.Events.Count == 0) return;
        var current = result.State;
        var reset = commandType == CommandTypes.AcceptRewind;
        var completed = current.LastCompletedSeriesGame is not null &&
            result.Events.Any(e => e.Kind == "SERIES_GAME_COMPLETED");
        var game = CurrentGameNumber(current);
        var finished = current.Status == MatchStatuses.Finished;
        // Between games neither deck edits nor readiness changes should reveal private activity.
        if (current.Status == MatchStatuses.Seating && !completed && !reset) return;
        if (completed)
        {
            var terminal = Board(current, result.Events, current.LastCompletedSeriesGame!.GameNumber,
                result.ServerTick, clock, completed: true);
            foreach (var feed in feeds) feed.Offer(terminal, false, finished);
            if (finished) return;
        }
        var frame = Board(current, reset || completed ? [] : result.Events, game, result.ServerTick, clock);
        foreach (var feed in feeds) feed.Offer(frame, reset, finished);
    }
}
