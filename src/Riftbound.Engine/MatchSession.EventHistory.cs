using Riftbound.Contracts;

namespace Riftbound.Engine;

internal sealed class FinishedMatchHistory(Func<Task<MatchSession>> replay)
{
    private Task<MatchSession>? current;

    internal Task<MatchSession> LoadAsync()
    {
        // A disconnected reader only stops waiting. Retry only if the shared replay itself failed.
        lock (this)
        {
            if (current is null or { IsFaulted: true } or { IsCanceled: true })
                current = Task.Run(replay);
            return current;
        }
    }
}

public sealed partial class MatchSession
{
    private Dictionary<string, List<WsServerMessage>> eventHistory = new(StringComparer.Ordinal);

    private FinishedMatchHistory? finishedHistory;

    public ValueTask PrepareCommandHistoryAsync(CancellationToken token) =>
        Volatile.Read(ref finishedHistory) is { } pending
            ? RestoreFinishedHistoryAsync(pending, token) : ValueTask.CompletedTask;

    private async ValueTask EnterCommandAsync(CancellationToken token)
    {
        await PrepareCommandHistoryAsync(token).ConfigureAwait(false);
        await EnterSessionAsync(token).ConfigureAwait(false);
    }

    private async ValueTask RestoreFinishedHistoryAsync(FinishedMatchHistory pending, CancellationToken token)
    {
        // Events and duplicate receipts need their original visibility. Do not block seats during replay.
        var verified = await pending.LoadAsync().WaitAsync(token).ConfigureAwait(false);
        await serialGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (removed || finishedHistory is null) return;
            eventHistory = verified.eventHistory;
            foreach (var (key, value) in verified.intentCache) intentCache[key] = value;
            foreach (var (key, value) in verified.tournamentDecisions) tournamentDecisions[key] = value;
            Volatile.Write(ref finishedHistory, null);
        }
        finally { serialGate.Release(); }
    }

    public async ValueTask<EventHistoryPageDto> ReadEventHistoryAsync(string playerId, long afterStep, int limit,
        CancellationToken cancellationToken)
    {
        playerId = NormalizePlayerId(playerId);
        if (Volatile.Read(ref finishedHistory) is { } pending && afterStep >= 0 && limit is >= 1 and <= 100
            && !Volatile.Read(ref removed) && state.Seats.ContainsKey(playerId))
            await RestoreFinishedHistoryAsync(pending, cancellationToken).ConfigureAwait(false);
        await serialGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (removed || !state.Seats.ContainsKey(playerId))
                return new(null, 0, null, [], new ErrorDto(ErrorCodes.PlayerNotInRoom, "请先入座再读取对局记录。"));

            if (afterStep < 0 || limit is < 1 or > 100)
                return new(null, 0, null, [], new ErrorDto(ErrorCodes.InvalidPayload, "步号必须非负，每页须为 1 到 100 批事件。"));

            var gameNumber = CurrentGameNumber(state);
            if (!eventHistory.TryGetValue(playerId, out var history))
                return new(gameNumber, 0, null, []);

            var head = history[^1].EventPosition!.Step;
            if (afterStep >= head)
                return new(gameNumber, head, null, []);

            var start = FindEventBatch(history, afterStep + 1);
            var count = Math.Min(limit, history.Count - start);
            var page = new WsServerMessage[count];
            history.CopyTo(start, page, 0, count);
            var next = start + count < history.Count ? page[^1].EventPosition!.Step : (long?)null;
            return new(gameNumber, head, next, page);
        }
        finally { serialGate.Release(); }
    }

    private IReadOnlyList<WsServerMessage> BuildEventMessages(string commandType, ResolutionResult result, long step)
    {
        if (!result.Accepted || result.Events.Count == 0) return [];

        var type = commandType != CommandTypes.Ready ? MessageType.EVENTS
            : result.Events.Any(gameEvent => gameEvent.Kind == "MATCH_STARTED") ? MessageType.START : MessageType.READY;
        var gameNumber = CurrentGameNumber(state);
        var after = CurrentGameNumber(result.State) != gameNumber ? RoomMatchSeries.EventState(result.State) : result.State;
        var targetStep = commandType == CommandTypes.AcceptRewind ? rewindFrame?.Request?.TargetStep : null;

        return result.State.Seats.Keys.Select(viewer =>
        {
            var previousStep = 0L;
            if (eventHistory.TryGetValue(viewer, out var history))
            {
                // The rewind restores the position just before the target command ran.
                // Its chronological predecessor also works when the target is an earlier rewind.
                var index = targetStep is { } target ? FindEventBatch(history, target) : history.Count;
                if (index > 0) previousStep = history[index - 1].EventPosition!.Step;
            }
            return new WsServerMessage(type, RoomId, viewer, result.ServerTick,
                GameEventObjectRefProjector.ProjectEvents(result.Events, result.State, viewer))
            {
                EventPosition = new(gameNumber, step, previousStep,
                    state.TurnNumber, state.TurnPlayerId, after.TurnNumber, after.TurnPlayerId)
            };
        }).ToArray();
    }

    private void RecordEventMessages(IReadOnlyList<WsServerMessage> messages, MatchState nextState)
    {
        // The finishing batch still goes out live for its own game.
        if (CurrentGameNumber(nextState) != CurrentGameNumber(state))
        {
            eventHistory.Clear();
            return;
        }
        foreach (var message in messages)
        {
            if (!eventHistory.TryGetValue(message.PlayerId, out var history))
                eventHistory.Add(message.PlayerId, history = []);
            history.Add(ForHistory(message));
        }
    }

    // CN 108.7.c, 425.1.a.3: the live reveal ends before a later reconnect. Retain faces only.
    internal static WsServerMessage ForHistory(WsServerMessage message)
    {
        static bool TemporaryReveal(GameEvent item) => item.Kind is "HAND_REVEALED" or "CARDS_REVEALED";
        return message.Payload is IReadOnlyList<GameEvent> batch && batch.Any(TemporaryReveal)
            ? message with { Payload = batch.Select(item => TemporaryReveal(item) ? RevealedFaces(item) : item).ToArray() }
            : message;
    }

    private static GameEvent RevealedFaces(GameEvent item)
    {
        var shown = GameEventObjectRefProjector.PublicReveals(item);
        var refs = item.ObjectRefs ?? [];
        var faces = refs.Where(r => r.Role == "展示").Select(r => new { cardNo = r.CardNo }).ToArray();
        var payload = new Dictionary<string, object?>(item.Payload) { ["cards"] = faces };
        payload.Remove("cardIds");
        payload.Remove("revealedObjectIds");
        return item with {
            Payload = payload,
            ObjectRefs = refs.Where(r => !shown.Contains(r.ObjectId)).ToArray() };
    }

    // Find the first batch with a step greater than or equal to the requested step.
    private static int FindEventBatch(List<WsServerMessage> history, long step)
    {
        var start = 0;
        var end = history.Count;
        while (start < end)
        {
            var middle = start + (end - start) / 2;
            if (history[middle].EventPosition!.Step < step)
                start = middle + 1;
            else
                end = middle;
        }
        return start;
    }
}
