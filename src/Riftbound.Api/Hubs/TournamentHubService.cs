using Microsoft.AspNetCore.SignalR;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Api.Hubs;

public sealed class TournamentHubService(
    ITournamentStore store,
    TournamentService tournaments,
    TournamentRoomService rooms,
    IMatchSessionRegistry sessions,
    IMatchResultStore results,
    MatchTournamentAdjudicationService adjudication,
    PlayerConnections connections,
    IHubContext<GameHub, IGameClient> clients,
    TimeProvider clock,
    ILogger<TournamentHubService> logger,
    SocialLobby? lobby = null,
    IMatchmakingQueue? quick = null,
    RankedMatchmakingQueue? ranked = null)
{
    private static readonly TimeSpan ArrivalLimit = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ConstructedPreparationLimit = TimeSpan.FromMinutes(10);
    internal static readonly TimeSpan DisconnectGrace = TimeSpan.FromMinutes(2);

    public async Task<TournamentState> StartAsync(Guid id, string handle, Func<bool> authenticated, CancellationToken cancellationToken)
    {
        TournamentState state;
        using (await sessions.AccountOperations.BeginAsync(cancellationToken, handle))
        {
            RequireIdentity(authenticated);
            var current = await FindAsync(id, cancellationToken);
            if (current.Settings.GameFormat == TournamentGameFormat.Sealed)
                throw new TournamentException(TournamentError.InvalidInput, "现开赛事尚未开放。");
            state = await tournaments.StartAsync(id, handle, cancellationToken);
        }
        await using var sends = new ClientSends(logger);
        await ReleaseWaitingPlayersAsync(state, sends);
        await PublishUpdatedAsync(state);
        await UpdateTablesAsync(id, cancellationToken);
        return await FindAsync(id, cancellationToken);
    }

    public async Task<TournamentState> CancelAsync(Guid id, string handle, Func<bool> authenticated, CancellationToken cancellationToken)
    {
        TournamentState state;
        using (await sessions.AccountOperations.BeginAsync(cancellationToken, handle))
        {
            RequireIdentity(authenticated);
            var current = await FindAsync(id, cancellationToken);
            if (current.Status == TournamentStatus.Cancelled && current.Organizer == handle)
                return current;
            state = await tournaments.CancelAsync(id, handle, cancellationToken);
        }
        await PublishUpdatedAsync(state);
        return state;
    }

    public async Task<TournamentState> WithdrawAsync(Guid id, string handle, Func<bool> authenticated, CancellationToken cancellationToken)
    {
        TournamentState updated;
        var verdicts = new List<ResolutionResult>();
        while (true)
        {
            var before = await FindAsync(id, cancellationToken);
            var entry = before.Entries.LastOrDefault(candidate => candidate.Handle == handle);
            var pending = entry is null ? null : PendingPairing(before, entry.Id);
            var accounts = pending is null ? [handle] : PlayersFor(before, pending);
            using var account = await sessions.AccountOperations.BeginAsync(cancellationToken, accounts);
            RequireIdentity(authenticated);
            var current = await FindAsync(id, cancellationToken);
            var player = current.Entries.LastOrDefault(candidate => candidate.Handle == handle);
            var pairing = player is null ? null : PendingPairing(current, player.Id);
            if (pairing is not null && !PlayersFor(current, pairing).SequenceEqual(accounts)) continue;
            if (pairing is not null && LatestRoom(current, pairing.Id) is { } room)
            {
                using var roomLock = await sessions.RoomOperations.BeginAsync(cancellationToken, room.RoomId);
                if (await sessions.FindAsync(room.RoomId, cancellationToken) is not null || room.OpenedAt is not null)
                {
                    var match = await OpenAsync(current, room, cancellationToken);
                    if (match.IsUnfinished)
                    {
                        // A withdrawal can arrive after the deadline but before the next sweep.
                        // Settle that table first, then apply the drop to any remaining rounds.
                        var progress = match.TournamentProgress();
                        var (loser, reason, both) = DeadlineDecision(WithDisconnectDeadlines(room, progress), progress)
                            ?? (handle, TournamentResultReason.Withdrawal, false);
                        verdicts.Add(await AdjudicateAsync(match, loser, reason, both, cancellationToken));
                    }
                    updated = await SettleAsync(current, pairing, room, match, cancellationToken);
                    // A previously completed table keeps its result. If the next round
                    // has already paired this entrant, acquire that table's accounts first.
                    if (!updated.Entries.Any(item => item.Id == player!.Id && item.WithdrawnAt is not null)
                        && updated.Status != TournamentStatus.Finished)
                    {
                        if (PendingPairing(updated, player!.Id) is not null && updated.CurrentRound != current.CurrentRound)
                            continue;
                        updated = await tournaments.WithdrawAsync(id, handle, cancellationToken);
                    }
                    break;
                }
            }
            updated = await tournaments.WithdrawAsync(id, handle, cancellationToken);
            break;
        }

        await using var sends = new ClientSends(logger);
        await ReleaseWaitingPlayersAsync(updated, sends);
        foreach (var verdict in verdicts) await PublishVerdictAsync(verdict);
        await PublishUpdatedAsync(updated);
        await UpdateTablesAsync(id, cancellationToken);
        return await FindAsync(id, cancellationToken);
    }

    public async ValueTask<TournamentListDto> ListAsync(string? status, Guid? cursor,
        CancellationToken cancellationToken)
    {
        var statuses = string.IsNullOrWhiteSpace(status)
            ? new[] { TournamentStatus.Registration, TournamentStatus.Running, TournamentStatus.Finished }
            : Enum.TryParse<TournamentStatus>(status, true, out var parsed) && Enum.IsDefined(parsed)
                ? [parsed] : throw new TournamentException(TournamentError.InvalidInput, "比赛状态无效。");
        const int pageSize = 20;
        var start = cursor.HasValue ? 1 : 0;
        var rows = await store.ListSummariesAsync(statuses, cursor, start + pageSize + 1, cancellationToken);
        if (cursor.HasValue && rows.FirstOrDefault()?.Id != cursor)
            throw new TournamentException(TournamentError.InvalidInput, "比赛列表游标无效。");
        var page = rows.Skip(start).Take(pageSize).ToArray();
        return new(page, rows.Count > start + page.Length ? page[^1].Id : null);
    }

    public async ValueTask<TournamentDetailDto> GetAsync(Guid id, string handle, CancellationToken cancellationToken,
        SpectatorSubscriptions? spectatorEntries = null)
    {
        var state = await store.FindAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new TournamentException(TournamentError.NotFound, "找不到比赛。");
        var entry = state.Entries.LastOrDefault(candidate => candidate.Handle == handle);
        var pairings = state.Pairings.OrderBy(pair => pair.Id.Round).ThenBy(pair => pair.Id.Table).Select(pair =>
        {
            var first = pair.FirstEntryId is { } firstId ? state.Entries.Single(candidate => candidate.Id == firstId) : null;
            var second = pair.SecondEntryId is { } secondId ? state.Entries.Single(candidate => candidate.Id == secondId) : null;
            var room = LatestRoom(state, pair.Id);
            var result = state.Results.SingleOrDefault(candidate => candidate.PairingId == pair.Id);
            var winner = result?.Decision.WinnerEntryId is { } winnerId
                ? state.Entries.Single(candidate => candidate.Id == winnerId).Handle : null;
            return new TournamentPairingDto(pair.Id.Round, pair.Id.Table, first?.Handle, second?.Handle,
                room?.RoomId, room?.ArrivalDeadline, room?.PreparationDeadline,
                room?.FirstEnteredAt is not null, room?.SecondEnteredAt is not null,
                result?.Decision.Outcome.ToString(), winner, result?.Decision.Reason.ToString(),
                result?.FirstPoints ?? 0, result?.SecondPoints ?? 0, result?.Decision.FirstGameWins ?? 0,
                result?.Decision.SecondGameWins ?? 0, result?.Decision.DrawnGames ?? 0,
                room is not null && pair.Id.Round == state.CurrentRound && result is null
                    && spectatorEntries?.CanOfferTournament(state, room.RoomId, handle) == true);
        }).ToArray();
        TournamentMatchTargetDto? target = null;
        if (entry is { WithdrawnAt: null } && state.Status == TournamentStatus.Running)
        {
            var pairing = state.Pairings.SingleOrDefault(candidate => candidate.Id.Round == state.CurrentRound
                && candidate.Contains(entry.Id) && state.Results.All(result => result.PairingId != candidate.Id));
            var room = pairing is null ? null : state.Rooms.LastOrDefault(candidate => candidate.PairingId == pairing.Id);
            if (pairing is not null && room is { OpenedAt: not null }
                && CanClaim(pairing.FirstEntryId == entry.Id, room, handle, out var disconnectDeadline))
            {
                var opponentId = pairing.FirstEntryId == entry.Id ? pairing.SecondEntryId : pairing.FirstEntryId;
                var opponent = opponentId is { } value ? state.Entries.Single(candidate => candidate.Id == value).Handle : null;
                target = new(id, pairing.Id.Round, pairing.Id.Table, room.Attempt, room.RoomId, opponent,
                    room.ArrivalDeadline, room.PreparationDeadline)
                {
                    DisconnectDeadline = disconnectDeadline?.ToUniversalTime(),
                    // Between games the preparation deadline applies again. Leave unloaded rooms unknown.
                    HasStarted = sessions.FindLobbyRoom(room.RoomId) is { } session
                        ? session.Status == MatchStatuses.InProgress : null
                };
            }
        }
        var standings = TournamentService.Standings(state).Select(standing => new TournamentStandingDto(
            standing.EntryId, state.Entries.Single(candidate => candidate.Id == standing.EntryId).Handle,
            standing.Place, standing.Points, standing.OpponentsMatchWinRate, standing.GameWinRate,
            standing.OpponentsGameWinRate)).ToArray();
        var entrants = state.Entries.Where(candidate => candidate.WithdrawnAt is null)
            .Select(candidate => candidate.Handle).ToArray();
        var canCancel = state.Organizer == handle && state.Status == TournamentStatus.Registration;
        return new(Summary(state), pairings, standings, state.Organizer == handle, entry is { WithdrawnAt: null },
            CanStart: canCancel && entrants.Length >= 4, CanCancel: canCancel, target, entrants);
    }

    internal async ValueTask<TournamentRoom> ResolveTargetAsync(TournamentMatchTargetRequest request, string handle,
        CancellationToken cancellationToken)
    {
        var state = await FindAsync(request.TournamentId, cancellationToken);
        var entry = state.Entries.LastOrDefault(candidate => candidate.Handle == handle && candidate.WithdrawnAt is null);
        var pairing = entry is null ? null : PendingPairing(state, entry.Id);
        if (pairing is null || pairing.Id != new TournamentPairingId(request.Round, request.Table))
            throw new MatchSessionException(ErrorCodes.PlayerNotInRoom, "只有该对阵的选手可以领取席位。");
        var room = LatestRoom(state, pairing.Id);
        if (room is not { OpenedAt: not null } || request.Attempt != room.Attempt
            || room.RoomId != RoomIdentifiers.Normalize(request.RoomId))
            throw new MatchSessionException(ErrorCodes.MatchNotFound, "该赛事房间不可加入。");

        if (!CanClaim(pairing.FirstEntryId == entry!.Id, room, handle, out _))
            throw new MatchSessionException(ErrorCodes.PhaseNotAllowed, "赛事到场或重连期限已过。");
        return room;
    }

    private bool CanClaim(bool first, TournamentRoom room, string handle, out DateTimeOffset? disconnectDeadline)
    {
        disconnectDeadline = null;
        // Rolling back an uncommitted first arrival may leave a presence watch but no actual visit.
        if ((first ? room.FirstEnteredAt : room.SecondEnteredAt) is null)
            return room.ArrivalDeadline > clock.GetUtcNow();
        // Reading the list must not start a new grace period or wait for the next sweep.
        var saved = first ? room.FirstDisconnectDeadline : room.SecondDisconnectDeadline;
        var observed = connections.DisconnectedSince(room.RoomId, handle)?.SinceUtc + DisconnectGrace;
        disconnectDeadline = saved is null || observed < saved ? observed : saved;
        return !(disconnectDeadline <= clock.GetUtcNow());
    }

    private bool MayEnter(bool first, TournamentRoom room) =>
        (first ? room.FirstEnteredAt : room.SecondEnteredAt) is not null || room.ArrivalDeadline > clock.GetUtcNow();

    // Caller holds the authenticated account and the destination room.
    internal async ValueTask<(IMatchSession Session, PlayerSessionDto Seat, TournamentRoom Room)> ClaimAsync(
        TournamentMatchTargetRequest request, string lockedRoomId, string handle, CancellationToken cancellationToken)
    {
        var room = await ResolveTargetAsync(request, handle, cancellationToken);
        if (room.RoomId != lockedRoomId)
            throw new MatchSessionException(ErrorCodes.MatchNotFound, "该赛事房间不可加入。");
        var match = (MatchSession)await rooms.OpenConstructedAsync(request.TournamentId, room.PairingId, room.Attempt, cancellationToken);
        RequireEntryBeforeDeadline(room, match.TournamentProgress(), handle);
        var claimed = await rooms.ClaimAsync(request.TournamentId, room.PairingId, room.Attempt, handle, cancellationToken);
        return (claimed.Session, claimed.Seat, room);
    }

    internal async ValueTask<TournamentState?> RecordArrivalAsync(Guid id, TournamentRoom room, bool first)
    {
        if (!MayEnter(first, room))
            throw new MatchSessionException(ErrorCodes.PhaseNotAllowed, "赛事到场期限已过。");
        var now = clock.GetUtcNow();
        var updated = first
            ? room with { FirstEnteredAt = room.FirstEnteredAt ?? now, FirstDisconnectDeadline = null }
            : room with { SecondEnteredAt = room.SecondEnteredAt ?? now, SecondDisconnectDeadline = null };
        if (updated.FirstEnteredAt is not null && updated.SecondEnteredAt is not null && updated.PreparationDeadline is null)
            updated = updated with { PreparationDeadline = now + ConstructedPreparationLimit };
        return updated == room ? null : await tournaments.SaveRoomAsync(id, updated, CancellationToken.None, room);
    }

    internal async ValueTask<TournamentRoom> RequireReconnectAsync(MatchSession match, string handle, CancellationToken cancellationToken)
    {
        var (room, progress, _) = await PendingRoomForAsync(match, cancellationToken);
        if ((handle == progress.Players[0] ? room.FirstEnteredAt : room.SecondEnteredAt) is null)
            throw new MatchSessionException(ErrorCodes.PhaseNotAllowed, "请从赛事页面领取席位。");
        RequireEntryBeforeDeadline(room, progress, handle);
        return room;
    }

    private void RequireEntryBeforeDeadline(TournamentRoom room, TournamentRoomProgress progress, string handle)
    {
        // A disconnected opponent stops play, but only the worker settles their loss.
        if (!CanClaim(handle == progress.Players[0], room, handle, out _)
            || DeadlineDecision(WithDisconnectDeadlines(room, progress), progress) is { Reason: not TournamentResultReason.Disconnect })
            throw new MatchSessionException(ErrorCodes.PhaseNotAllowed, "赛事期限已过，等待服务端结算。");
    }

    internal async ValueTask<TournamentState?> RequirePlayableAsync(MatchSession match, string connectionId, CancellationToken cancellationToken)
    {
        if (!match.IsUnfinished) return null;
        var (room, progress, state) = await PendingRoomForAsync(match, cancellationToken);
        if (room.FirstEnteredAt is null || room.SecondEnteredAt is null || !connections.IsConnectionInRoom(connectionId, room.RoomId))
            throw new MatchSessionException(ErrorCodes.PhaseNotAllowed, "请从赛事页面进房并等待双方到场。");
        if (DeadlineDecision(WithDisconnectDeadlines(room, progress), progress) is not null)
            throw new MatchSessionException(ErrorCodes.PhaseNotAllowed, "赛事期限已过，等待服务端结算。");
        return state;
    }

    private async ValueTask<(TournamentRoom Room, TournamentRoomProgress Progress, TournamentState State)> PendingRoomForAsync(
        MatchSession match, CancellationToken cancellationToken)
    {
        var progress = match.TournamentProgress();
        var state = await FindAsync(progress.TournamentId!.Value, cancellationToken);
        var room = CurrentRoom(state, match.RoomId);
        if (room is null)
            throw new MatchSessionException(ErrorCodes.PhaseNotAllowed, "该赛事房间已结算。");
        return (room, progress, state);
    }

    // The same table may have several reservations after a draw. Only its latest attempt is live.
    internal static TournamentRoom? CurrentRoom(TournamentState state, string roomId)
    {
        var room = state.Rooms.SingleOrDefault(candidate => candidate.RoomId == roomId);
        if (room is null || LatestRoom(state, room.PairingId) != room) return null;
        var pairing = state.Pairings.SingleOrDefault(pair => pair.Id == room.PairingId);
        return pairing is not null && IsPending(state, pairing) ? room : null;
    }

    internal async Task HandleResolutionAsync(ResolutionResult resolution, CancellationToken cancellationToken)
    {
        if (resolution.State.SessionOptions?.TournamentId is not { } id) return;
        try { await UpdateTablesAsync(id, cancellationToken); }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        { logger.LogWarning(exception, "Could not update tournament {TournamentId} after game completion", id); }
    }

    internal async Task SweepAsync(CancellationToken cancellationToken)
    {
        foreach (var state in await store.ListAsync(TournamentStatus.Running, cancellationToken))
            await UpdateTablesAsync(state.Id, cancellationToken);
    }

    private async Task UpdateTablesAsync(Guid id, CancellationToken cancellationToken)
    {
        var initial = await FindAsync(id, cancellationToken);
        while (initial.Status == TournamentStatus.Running)
        {
            foreach (var pairing in initial.Pairings.Where(pair => IsPending(initial, pair)))
            {
                try { await UpdateTableAsync(initial, pairing, cancellationToken); }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    logger.LogWarning(exception, "Could not process tournament {TournamentId} round {Round} table {Table}",
                        id, pairing.Id.Round, pairing.Id.Table);
                }
            }
            var latest = await FindAsync(id, cancellationToken);
            if (initial.CurrentRound == latest.CurrentRound) break;
            initial = latest;
        }
    }

    private async Task UpdateTableAsync(TournamentState initial, TournamentPairing pairing, CancellationToken cancellationToken)
    {
        var handles = PlayersFor(initial, pairing);
        TournamentState? changed = null;
        TournamentRoom? opened = null;
        ResolutionResult? verdict = null;
        using (var accounts = sessions.AccountOperations.TryBegin(handles))
        {
            if (accounts is null) return;
            var state = await FindAsync(initial.Id, cancellationToken);
            if (!IsPending(state, pairing) || !PlayersFor(state, pairing).SequenceEqual(handles)) return;
            var room = LatestRoom(state, pairing.Id);
            if (room is null)
            {
                room = new(pairing.Id, 1, RoomCodeGenerator.NewRoomId());
                await tournaments.SaveRoomAsync(state.Id, room, cancellationToken);
            }

            using var roomLock = sessions.RoomOperations.TryBegin(room.RoomId);
            if (roomLock is null) return;
            MatchSession? match = null;
            try { match = await OpenAsync(state, room, cancellationToken); }
            catch (MatchSessionException exception) when (exception.Code == ErrorCodes.InvalidPayload && room.OpenedAt is null)
            {
                // Keep the same attempt: this reservation did not open a room or play a game.
                changed = await tournaments.SaveRoomAsync(state.Id, room with { RoomId = RoomCodeGenerator.NewRoomId() }, cancellationToken, room);
            }
            catch (MatchSessionException exception) when (exception.Code == ErrorCodes.RecoveryInconsistent)
            {
                logger.LogWarning(exception, "Could not recover tournament room {RoomId}", room.RoomId);
                changed = await tournaments.RecordResultAsync(state.Id, pairing.Id,
                    new(TournamentOutcome.Interrupted, null, TournamentResultReason.RecoveryIncompatible), cancellationToken);
                connections.StopWatchingRoom(room.RoomId);
            }
            if (match is not null && room.OpenedAt is null)
            {
                var now = clock.GetUtcNow();
                opened = room with { OpenedAt = now, ArrivalDeadline = now + ArrivalLimit };
                changed = await tournaments.SaveRoomAsync(state.Id, opened, cancellationToken, room);
            }
            else if (match is not null)
            {
                if (match.IsUnfinished)
                {
                    var progress = match.TournamentProgress();
                    var observed = WithPreparationDeadline(WithDisconnectDeadlines(room, progress), progress);
                    if (observed != room)
                    {
                        changed = await tournaments.SaveRoomAsync(state.Id, observed, cancellationToken, room);
                        room = observed;
                    }

                    if (DeadlineDecision(room, progress) is { } deadline)
                        verdict = await AdjudicateAsync(match, deadline.Loser, deadline.Reason, deadline.Both, cancellationToken);
                }
                if (!match.IsUnfinished)
                    changed = await SettleAsync(state, pairing, room, match, cancellationToken);
            }
        }

        await using var sends = new ClientSends(logger);
        if (changed is not null && changed.CurrentRound != initial.CurrentRound)
            await ReleaseWaitingPlayersAsync(changed, sends);
        // The result is committed. A slow seat must not delay the detail page's refresh.
        await Task.WhenAll(verdict is null ? Task.CompletedTask : PublishVerdictAsync(verdict),
            changed is null ? Task.CompletedTask : PublishUpdatedAsync(changed));
        if (opened is not null && changed is not null) await PublishReadyAsync(changed, pairing.Id, opened);
    }

    // Wait for in-flight admissions only after releasing the pairing and table locks.
    internal async Task ReleaseWaitingPlayersAsync(TournamentState state, ClientSends sends)
    {
        if (state.Status != TournamentStatus.Running) return;
        foreach (var pairing in state.Pairings.Where(pair => IsPending(state, pair)))
        foreach (var handle in PlayersFor(state, pairing))
        {
            try
            {
                await ReleaseAsync(quick, handle, false);
                await ReleaseAsync(ranked, handle, true);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Could not remove {PlayerId} from matchmaking for tournament {TournamentId}",
                    handle, state.Id);
            }
        }

        async Task ReleaseAsync(IMatchmakingQueue? queue, string handle, bool isRanked)
        {
            if (queue is null || !queue.IsWaitingOrEnqueuing(handle)) return;
            var idle = new MatchmakingQueueResult(MatchmakingStates.Idle, handle);
            using (await sessions.AccountOperations.BeginAsync(CancellationToken.None, handle))
            {
                // Another table may have settled while cleanup was waiting on a previous account.
                if (!queue.IsWaiting(handle)
                    || !await TournamentQueueRules.HasPendingMatchAsync(store, handle, CancellationToken.None)) return;
                queue.ForgetWaiting(handle);
                if (lobby is not null) await lobby.ApplyMatchmakingAsync(idle, isRanked, null);
            }
            GameHub.PublishIdle(idle, isRanked, lobby, clients.Clients, sends);
        }
    }

    private (string Loser, TournamentResultReason Reason, bool Both)? DeadlineDecision(TournamentRoom room, TournamentRoomProgress progress)
    {
        var first = progress.Players[0];
        var second = progress.Players[1];
        var now = clock.GetUtcNow();
        if (room.FirstEnteredAt is null || room.SecondEnteredAt is null)
        {
            if (room.ArrivalDeadline > now) return null;
            return (room.FirstEnteredAt is null ? first : second, TournamentResultReason.NoShow,
                room.FirstEnteredAt is null && room.SecondEnteredAt is null);
        }

        var firstExpired = room.FirstDisconnectDeadline <= now;
        var secondExpired = room.SecondDisconnectDeadline <= now;
        // A single sweep can see both limits expire. A later disconnect must
        // not reverse a preparation loss. Keep the disconnect verdict on a tie.
        if (progress is { Status: MatchStatuses.Seating, PendingPreparationPlayers.Count: > 0 }
            && WithPreparationDeadline(room, progress).PreparationDeadline is { } preparation
            && preparation <= now
            && (!firstExpired || preparation < room.FirstDisconnectDeadline)
            && (!secondExpired || preparation < room.SecondDisconnectDeadline))
        {
            var pending = progress.PendingPreparationPlayers;
            return (pending[0], TournamentResultReason.NoShow, pending.Count == 2);
        }
        if (firstExpired || secondExpired)
        {
            var both = firstExpired && secondExpired && room.FirstDisconnectDeadline == room.SecondDisconnectDeadline;
            var loser = firstExpired && (!secondExpired || room.FirstDisconnectDeadline <= room.SecondDisconnectDeadline) ? first : second;
            return (loser, TournamentResultReason.Disconnect, both);
        }
        return null;
    }

    private TournamentRoom WithPreparationDeadline(TournamentRoom room, TournamentRoomProgress progress)
    {
        if (room.FirstEnteredAt is null || room.SecondEnteredAt is null
            || progress.Status != MatchStatuses.Seating || progress.GameNumber <= room.PreparationGameNumber)
            return room;
        return room with
        {
            PreparationGameNumber = progress.GameNumber,
            PreparationDeadline = (progress.PreparationStartedAt ?? clock.GetUtcNow()) + ConstructedPreparationLimit
        };
    }

    private TournamentRoom WithDisconnectDeadlines(TournamentRoom room, TournamentRoomProgress progress)
    {
        var first = room.FirstEnteredAt is not null;
        var second = room.SecondEnteredAt is not null;
        if (!first && !second) return room;
        var arrived = first && second ? progress.Players : [progress.Players[first ? 0 : 1]];
        // After a cold start both seats get the same observation time. Otherwise
        // the order in which we inspect the seats could decide a double disconnect.
        var startup = new PlayerConnections.Disconnection(clock.GetUtcNow(), clock.GetTimestamp());
        var absent = connections.WatchRoom(room.RoomId, arrived, DisconnectGrace, initialDisconnection: startup).Absent;
        return room with
        {
            FirstDisconnectDeadline = first ? Deadline(progress.Players[0], room.FirstDisconnectDeadline) : null,
            SecondDisconnectDeadline = second ? Deadline(progress.Players[1], room.SecondDisconnectDeadline) : null
        };

        DateTimeOffset? Deadline(string player, DateTimeOffset? saved)
        {
            if (!absent.TryGetValue(player, out var disconnection)) return null;
            var observed = disconnection.SinceUtc + DisconnectGrace;
            return saved < observed ? saved : observed;
        }
    }

    private async ValueTask<ResolutionResult> AdjudicateAsync(MatchSession match, string loser,
        TournamentResultReason reason, bool both, CancellationToken cancellationToken)
    {
        var result = await adjudication.ApplyGameLossAsync(match, $"deadline:{reason}:{loser}:{both}",
            new(match.TournamentProgress().GameNumber, loser, ForfeitReason: reason, BothPlayers: both), cancellationToken);
        if (!result.Accepted) throw new MatchSessionException(result.ErrorCode ?? ErrorCodes.PhaseNotAllowed, result.ErrorMessage!);
        return result;
    }

    private async ValueTask<TournamentState> SettleAsync(TournamentState state, TournamentPairing pairing,
        TournamentRoom room, MatchSession match, CancellationToken cancellationToken)
    {
        var record = await results.GetMatchResultAsync(room.RoomId, cancellationToken);
        if (record is null)
        {
            record = match.GetCommittedTournamentFinish()
                ?? throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, "赛事终局缺少结算事件。");
            await results.RecordFinalMatchResultAsync(record, cancellationToken);
        }
        var progress = match.TournamentProgress();
        var reason = record.FinishReason switch
        {
            TournamentGameLossDecision.NoShowCode => TournamentResultReason.NoShow,
            TournamentGameLossDecision.WithdrawalCode => TournamentResultReason.Withdrawal,
            TournamentGameLossDecision.DisconnectCode => TournamentResultReason.Disconnect,
            _ => TournamentResultReason.Played
        };
        var winningSeat = record.Players.SingleOrDefault(player => player.Won)?.Seat;
        var winner = winningSeat switch { "P1" => pairing.FirstEntryId, "P2" => pairing.SecondEntryId, _ => null };
        if (winner is null && reason == TournamentResultReason.Played && state.Settings.Format == TournamentFormat.SingleElimination)
        {
            connections.StopWatchingRoom(room.RoomId);
            return await tournaments.SaveRoomAsync(state.Id, new(pairing.Id, room.Attempt + 1, RoomCodeGenerator.NewRoomId()),
                cancellationToken);
        }
        var outcome = winner is not null ? TournamentOutcome.Win
            : reason == TournamentResultReason.Played ? TournamentOutcome.Draw : TournamentOutcome.DoubleLoss;
        var firstWins = progress.FirstWins;
        var secondWins = progress.SecondWins;
        var draws = progress.Draws;
        if (state.Settings.GameFormat == TournamentGameFormat.Constructed)
        {
            firstWins = reason == TournamentResultReason.Played && winningSeat == "P1" ? 1 : 0;
            secondWins = reason == TournamentResultReason.Played && winningSeat == "P2" ? 1 : 0;
            draws = outcome == TournamentOutcome.Draw ? 1 : 0;
            draws += room.Attempt - 1;
        }
        var next = await tournaments.RecordResultAsync(state.Id, pairing.Id,
            new(outcome, winner, reason, firstWins, secondWins, draws, room.RoomId, progress.EventSequence), cancellationToken);
        connections.StopWatchingRoom(room.RoomId);
        return next;
    }

    private async ValueTask<MatchSession> OpenAsync(TournamentState state, TournamentRoom room, CancellationToken cancellationToken) =>
        (MatchSession)await rooms.OpenConstructedAsync(state.Id, room.PairingId, room.Attempt, cancellationToken);

    private async ValueTask<TournamentState> FindAsync(Guid id, CancellationToken cancellationToken) =>
        await store.FindAsync(id, cancellationToken)
            ?? throw new TournamentException(TournamentError.NotFound, "找不到比赛。");

    private static bool IsPending(TournamentState state, TournamentPairing pairing) =>
        state.Status == TournamentStatus.Running && state.CurrentRound == pairing.Id.Round
        && pairing.FirstEntryId is not null && pairing.SecondEntryId is not null
        && state.Results.All(result => result.PairingId != pairing.Id);

    private static TournamentPairing? PendingPairing(TournamentState state, Guid entry) =>
        state.Pairings.SingleOrDefault(pairing => pairing.Contains(entry) && IsPending(state, pairing));

    private static TournamentRoom? LatestRoom(TournamentState state, TournamentPairingId pairing) =>
        state.Rooms.LastOrDefault(room => room.PairingId == pairing);

    private static string[] PlayersFor(TournamentState state, TournamentPairing pairing) =>
        [state.Entries.Single(entry => entry.Id == pairing.FirstEntryId).Handle,
         state.Entries.Single(entry => entry.Id == pairing.SecondEntryId).Handle];

    private static void RequireIdentity(Func<bool> authenticated)
    {
        if (!authenticated()) throw new MatchSessionException(ErrorCodes.AccountRequired, "需要注册账号。");
    }

    private async Task PublishVerdictAsync(ResolutionResult verdict)
    {
        if (!verdict.Accepted || verdict.IsDuplicate) return;
        await Task.WhenAll(
            PublishSafelyAsync(() => GameHub.PublishResolutionAsync(clients.Clients, verdict, logger: logger)),
            PublishSafelyAsync(() => GameHub.RefreshRoomPresenceAsync(lobby, clients.Clients, verdict.State.Seats.Keys, logger)));
    }

    internal Task PublishUpdatedAsync(TournamentState state) => PublishSafelyAsync(() =>
        clients.Clients.Group(SocialLobby.AllAccounts).TournamentUpdated(new(Summary(state))));

    private async Task PublishSafelyAsync(Func<Task> publish)
    {
        try { await publish(); }
        catch (Exception exception) { logger.LogWarning(exception, "Could not publish tournament notification"); }
    }

    private async ValueTask PublishReadyAsync(TournamentState state, TournamentPairingId pairingId, TournamentRoom room)
    {
        if (room.ArrivalDeadline is not { } deadline) return;
        var pairing = state.Pairings.SingleOrDefault(candidate => candidate.Id == pairingId);
        if (pairing?.FirstEntryId is not { } firstId || pairing.SecondEntryId is not { } secondId) return;
        var first = state.Entries.Single(entry => entry.Id == firstId);
        var second = state.Entries.Single(entry => entry.Id == secondId);
        var firstEvent = new TournamentMatchReadyDto(state.Id, pairingId.Round, pairingId.Table, room.Attempt,
            room.RoomId, second.Handle, deadline);
        var secondEvent = firstEvent with { Opponent = first.Handle };
        await Task.WhenAll(
            PublishSafelyAsync(() => clients.Clients.Group(SocialLobby.AccountGroup(first.Handle)).TournamentMatchReady(firstEvent)),
            PublishSafelyAsync(() => clients.Clients.Group(SocialLobby.AccountGroup(second.Handle)).TournamentMatchReady(secondEvent)));
    }

    internal static TournamentSummaryDto Summary(TournamentState state) => state.Summary();
}

internal sealed class TournamentDeadlineService(TournamentHubService tournaments, TimeProvider clock,
    ILogger<TournamentDeadlineService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(1), clock, stoppingToken).ConfigureAwait(false);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        do
        {
            try { await tournaments.SweepAsync(stoppingToken).ConfigureAwait(false); }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            { logger.LogWarning(exception, "Tournament deadline scan failed"); }
        } while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}
