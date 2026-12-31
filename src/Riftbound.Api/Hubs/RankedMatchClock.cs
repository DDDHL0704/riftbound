using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.AspNetCore.SignalR;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;

namespace Riftbound.Api.Hubs;

internal sealed record RankedClockLimits(TimeSpan Total, TimeSpan Idle, TimeSpan DisconnectGrace,
    int? MatchmakingReadySeconds = null)
{
    public TimeSpan MatchmakingReady { get; } = TimeSpan.FromSeconds(Math.Max(1, MatchmakingReadySeconds ?? 180));
}

internal sealed record RankedMatchCheck(
    string RoomId,
    IReadOnlyList<string> Players,
    ResolutionResult? Resolution = null,
    RoomClosedDto? Closure = null,
    IReadOnlyDictionary<string, SnapshotDto>? Snapshots = null);

public sealed class RankedMatchClock : BackgroundService
{
    internal const string ReadyTimeout = "MATCHMAKING_READY_TIMEOUT";
    private readonly IMatchSessionRegistry sessions;
    private readonly PlayerConnections connections;
    private readonly TimeProvider clock;
    private readonly RankedClockLimits limits;
    private readonly MatchTournamentAdjudicationService adjudication;
    private readonly IHubClients<IGameClient> clients;
    private readonly ILogger<RankedMatchClock> logger;
    private readonly SocialLobby? lobby;
    private readonly IPublicMatchDirectory? publicMatches;
    private readonly IDevelopmentMatchStore? store;
    private readonly SpectatorSubscriptions? spectators;
    private readonly SemaphoreSlim initializationGate = new(1, 1);
    private readonly ConcurrentDictionary<string, byte> checksInFlight = new(StringComparer.Ordinal);
    private bool initialized;

    internal RankedMatchClock(IMatchSessionRegistry sessions, PlayerConnections connections, TimeProvider clock,
        RankedClockLimits limits, MatchTournamentAdjudicationService adjudication, IHubClients<IGameClient> clients,
        ILogger<RankedMatchClock> logger, SocialLobby? lobby = null, IPublicMatchDirectory? publicMatches = null,
        IDevelopmentMatchStore? store = null, SpectatorSubscriptions? spectators = null)
    {
        this.sessions = sessions;
        this.connections = connections;
        this.clock = clock;
        this.limits = limits;
        this.adjudication = adjudication;
        this.clients = clients;
        this.logger = logger;
        this.lobby = lobby;
        this.publicMatches = publicMatches;
        this.store = store;
        this.spectators = spectators;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _ = RestoreWithBackoffAsync(stoppingToken);

        // One second keeps the visible deadline and the verdict close without polling storage.
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await CheckAsync(stoppingToken, awaitNotifications: false).ConfigureAwait(false);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Could not check matchmaking clocks.");
            }
        }
    }

    private async Task RestoreWithBackoffAsync(CancellationToken cancellationToken)
    {
        var delay = TimeSpan.FromSeconds(1);
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await InitializeAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Could not load matchmaking clocks; retrying in {DelaySeconds} seconds",
                    delay.TotalSeconds);
                try
                {
                    await Task.Delay(delay, clock, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                delay = NextRestoreDelay(delay);
            }
        }
    }

    internal async Task InitializeAsync(CancellationToken cancellationToken)
    {
        if (initialized) return;
        await initializationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (initialized) return;
            if (store is not null)
            {
                // Only the initial scan queries the room index. Retries keep individual room IDs.
                var roomIds = await store.ListMatchmakingClockRoomIdsAsync(cancellationToken).ConfigureAwait(false);
                await RestoreRoomsAsync(roomIds, cancellationToken).ConfigureAwait(false);
            }
            initialized = true;
        }
        finally
        {
            initializationGate.Release();
        }
    }

    private async Task RestoreRoomsAsync(IReadOnlyList<string> remaining, CancellationToken cancellationToken)
    {
        // Keep a common grace-period origin even if a room needs another database read.
        var initialDisconnection = new PlayerConnections.Disconnection(clock.GetUtcNow(), clock.GetTimestamp());
        var delay = TimeSpan.FromSeconds(1);
        while (remaining.Count > 0)
        {
            var retryRooms = new List<string>();
            foreach (var roomId in remaining)
            {
                try
                {
                    var match = await sessions.GetOrCreateAsync(roomId, cancellationToken).ConfigureAwait(false);
                    if (match is { Mode: MatchModes.Ranked, Status: MatchStatuses.InProgress, IsUnfinished: true })
                        connections.WatchRoom(match.RoomId, match.Players, limits.DisconnectGrace,
                            initialDisconnection: initialDisconnection);
                }
                catch (DbException exception) when (exception.IsTransient && !cancellationToken.IsCancellationRequested)
                {
                    retryRooms.Add(roomId);
                    logger.LogWarning(exception, "Could not restore room {RoomId}; retrying in {DelaySeconds} seconds",
                        roomId, delay.TotalSeconds);
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    logger.LogWarning(exception, "Could not restore room {RoomId} for clock checks", roomId);
                }
            }

            remaining = retryRooms;
            if (remaining.Count > 0)
            {
                await Task.Delay(delay, clock, cancellationToken).ConfigureAwait(false);
                delay = NextRestoreDelay(delay);
            }
        }
    }

    private static TimeSpan NextRestoreDelay(TimeSpan delay) =>
        TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 30));

    internal async Task CheckAsync(CancellationToken cancellationToken, bool awaitNotifications = true)
    {
        var roomChecks = new List<Task>();
        foreach (var session in sessions.LiveMatchmakingClocks())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!NeedsCheck(session) || !checksInFlight.TryAdd(session.RoomId, 0)) continue;

            // Start each room independently so an asynchronous journal or result write cannot hold up later rooms.
            var roomCheck = Task.Run(() => CheckRoomAndPublishAsync(session, cancellationToken), CancellationToken.None);
            if (awaitNotifications) roomChecks.Add(roomCheck);
        }

        if (awaitNotifications) await Task.WhenAll(roomChecks).ConfigureAwait(false);
    }

    // The first paired seat supplies matches.created_at, including after a restart.
    // Readiness changes and reconnects never move that origin.
    internal DateTimeOffset? ReadyDeadlineFor(IMatchSession session, SnapshotDto? snapshot = null)
    {
        if (session.Mode is not (MatchModes.Quick or MatchModes.Ranked)) return null;
        // Projection can outlive the captured room phase. Only the origin and mode are immutable.
        var preparing = snapshot is null
            ? session is MatchSession { Status: MatchStatuses.Seating, HasStartedGame: false, IsUnfinished: true }
            : snapshot.Timing.GetValueOrDefault("roomStatus") is MatchStatuses.Seating
                && snapshot.Series is null or { GameNumber: 1 };
        return preparing ? session.CreatedAtUtc + limits.MatchmakingReady : null;
    }

    internal bool NeedsCheck(MatchSession session) =>
        ReadyDeadlineFor(session) is { } deadline
            ? clock.GetUtcNow() >= deadline
            : connections.NeedsRankedRoomCheck(session.RoomId, clock.GetTimestamp())
              || session.HasExpiredRankedActionDeadline(limits.Total, limits.Idle);

    private async Task CheckRoomAndPublishAsync(MatchSession session, CancellationToken cancellationToken)
    {
        Task? publishing = null;
        try
        {
            using (var accounts = sessions.AccountOperations.TryBegin(session.Players.ToArray()))
            {
                if (accounts is null) return;
                using var room = sessions.RoomOperations.TryBegin(session.RoomId);
                if (room is null) return;
                var check = await CheckRoomAsync(session, cancellationToken, publishPresence: true).ConfigureAwait(false);
                if (check is not null) publishing = PublishSafelyAsync(check);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not check clock in room {RoomId}", session.RoomId);
        }
        finally
        {
            checksInFlight.TryRemove(session.RoomId, out _);
        }

        // A persisted verdict owns the room state. Slow client or lobby pushes must not hold its check slot.
        if (publishing is not null) await publishing.ConfigureAwait(false);
    }

    internal RankedClockDto? ViewFor(IMatchSession session) =>
        session is MatchSession match ? ViewFor(session, match.ReadRankedClock()) : null;

    internal RankedClockDto? ViewFor(IMatchSession session, RankedClockSample? sample)
    {
        if (session is not MatchSession match || sample is null) return null;
        var presence = connections.WatchRoom(match.RoomId, match.Players, limits.DisconnectGrace);
        if (!match.IsUnfinished)
        {
            ForgetRoom(match.RoomId);
            return null;
        }
        return BuildView(sample, presence.Absent);
    }

    internal void ForgetRoom(string roomId) => connections.StopWatchingRoom(roomId);

    // The caller starts the writes in decision order and releases both locks before awaiting delivery.
    internal async Task<RankedMatchCheck?> CheckRoomAsync(MatchSession session, CancellationToken cancellationToken,
        bool publishPresence = false)
    {
        var roomId = session.RoomId;
        // Both the timer and Hub commands recheck under the same room lock. A final READY
        // that already started play has retired this deadline, even if the scan saw it due.
        if (ReadyDeadlineFor(session) is { } deadline)
        {
            if (clock.GetUtcNow() < deadline) return null;
            return await CloseWithoutResultAsync(roomId, session.Players, ReadyTimeout,
                "准备时间已到，仍有玩家未准备。房间已关闭，不计胜负，不影响排位分。",
                token => store?.CloseUnstartedMatchmakingAsync(roomId, ReadyTimeout, token) ?? ValueTask.FromResult(true),
                cancellationToken).ConfigureAwait(false)
                ?? throw new MatchSessionException(ErrorCodes.ServerBusy, "准备时间已到，正在确认房间关闭。");
        }
        if (session.ReadRankedClock() is not { } sample) return null;
        var players = session.Players;
        var presence = connections.WatchRoom(roomId, players, limits.DisconnectGrace, publishPresence);
        // Compare all three limits at the same monotonic instant. Signed remaining
        // ticks put the earliest deadline first even when several deadlines have passed.
        var total = sample.PlayerElapsedTicks.Where(pair => pair.Value >= limits.Total.Ticks)
            .Select(pair => (Player: pair.Key, Reason: RankedFinishReasons.Timeout,
                Deadline: limits.Total.Ticks - pair.Value));
        var idle = sample.IdleElapsedTicks.Where(pair => pair.Value >= limits.Idle.Ticks)
            .Select(pair => (Player: pair.Key, Reason: RankedFinishReasons.Idle,
                Deadline: limits.Idle.Ticks - pair.Value));
        var disconnect = presence.Absent.Select(pair =>
            (Player: pair.Key, Reason: RankedFinishReasons.Abandoned,
                Deadline: limits.DisconnectGrace.Ticks - clock.GetElapsedTime(pair.Value.Timestamp, sample.Timestamp).Ticks))
            .Where(candidate => candidate.Deadline <= 0).ToArray();

        var expired = total.Concat(idle).Concat(disconnect).ToArray();
        if (expired.Length > 0)
        {
            var earliestDeadline = expired.Min(candidate => candidate.Deadline);
            var earliestCandidates = expired.Where(candidate => candidate.Deadline == earliestDeadline).ToArray();
            var earliestPlayers = earliestCandidates.Select(candidate => candidate.Player)
                .Distinct(StringComparer.Ordinal).ToArray();
            if (earliestPlayers.Length > 1)
            {
                var bothDisconnectedAtDeadline = players.All(player => disconnect.Any(candidate =>
                    candidate.Player == player && candidate.Deadline == earliestDeadline));
                var reasonCode = bothDisconnectedAtDeadline
                    ? RankedFinishReasons.BothDisconnected
                    : RankedFinishReasons.SimultaneousDeadline;
                var reason = bothDisconnectedAtDeadline ? "双方掉线，本局作废" : "双方期限同时到达，本局作废";
                return await CloseWithoutResultAsync(roomId, players, reasonCode, reason,
                    token => store?.VoidUnfinishedRankedAsync(roomId, reasonCode, token) ?? ValueTask.FromResult(true),
                    cancellationToken).ConfigureAwait(false);
            }

            // A single player may have two equal deadlines. Pick its reason deterministically without
            // using player-name order to break ties between different players.
            var loser = earliestCandidates.OrderBy(candidate => candidate.Reason, StringComparer.Ordinal).First();
            var result = await adjudication.ApplyGameLossAsync(session,
                $"{TournamentGameLossDecision.RankedClockIdPrefix}{roomId}:{loser.Player}:{loser.Reason}",
                new TournamentGameLossDecision(1, loser.Player, loser.Reason), cancellationToken,
                publishResult: false).ConfigureAwait(false);
            if (!result.Accepted) return null;
            ForgetRoom(roomId);
            if (!result.IsDuplicate)
                logger.LogInformation("Ranked room {RoomId} awarded a loss to {PlayerId}: {Reason}",
                    roomId, loser.Player, loser.Reason);
            return result.IsDuplicate ? null : new(roomId, players, Resolution: result);
        }

        if (publishPresence && presence.Changed)
        {
            var snapshots = players.ToDictionary(player => player, player =>
            {
                var capture = session.SnapshotForRankedClock(player);
                return capture.Snapshot with
                {
                    RankedClock = BuildView(capture.RankedClock ?? sample, presence.Absent)
                };
            }, StringComparer.Ordinal);
            return new(roomId, players, Snapshots: snapshots);
        }
        return null;
    }

    private async Task<RankedMatchCheck?> CloseWithoutResultAsync(string roomId,
        IReadOnlyList<string> players, string reasonCode, string reason, Func<CancellationToken, ValueTask<bool>> close,
        CancellationToken cancellationToken)
    {
        var closed = await sessions.CloseUnfinishedRoomAsync(roomId, close, cancellationToken).ConfigureAwait(false);
        if (closed != DevelopmentMatchRemoval.Removed) return null;
        spectators?.EndRoom(roomId, "closed");
        ForgetRoom(roomId);
        logger.LogInformation("Matchmaking room {RoomId} closed for {Players}: {ReasonCode}",
            roomId, string.Join(", ", players), reasonCode);
        return new(roomId, players, Closure: new RoomClosedDto(roomId, reason)
        {
            ReasonCode = reasonCode
        });
    }

    private async Task PublishSafelyAsync(RankedMatchCheck check)
    {
        try
        {
            if (check.Closure is { } closure)
                await GameHub.PublishRoomClosedAsync(clients, connections, publicMatches, lobby, check.Players, closure,
                    logger, directPlayers: closure.ReasonCode == ReadyTimeout ? check.Players : null)
                    .ConfigureAwait(false);
            else if (check.Resolution is { } resolution)
            {
                await Task.WhenAll(
                    GameHub.PublishResolutionAsync(clients, resolution, logger: logger),
                    adjudication.PublishRankedResultAsync(check.RoomId),
                    GameHub.RefreshRoomPresenceAsync(lobby, clients, check.Players, logger)).ConfigureAwait(false);
            }
            else if (check.Snapshots is { } snapshots)
            {
                await using var sends = new ClientSends(logger);
                foreach (var (player, snapshot) in snapshots)
                    sends.Start(() => GameHub.PublishSnapshotAsync(clients, check.RoomId, player, snapshot));
            }
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not publish ranked clock update for room {RoomId}", check.RoomId);
        }
    }

    internal Task PublishCheckAsync(RankedMatchCheck check) => PublishSafelyAsync(check);

    private RankedClockDto BuildView(
        RankedClockSample sample,
        IReadOnlyDictionary<string, PlayerConnections.Disconnection> absent) =>
        new(sample.Clock.AsOfUtc,
            Remaining(sample.PlayerElapsedTicks, limits.Total),
            Remaining(sample.IdleElapsedTicks, limits.Idle),
            absent.ToDictionary(pair => pair.Key, pair => pair.Value.SinceUtc, StringComparer.Ordinal),
            (long)limits.DisconnectGrace.TotalMilliseconds);

    private static IReadOnlyDictionary<string, long> Remaining(IReadOnlyDictionary<string, long> elapsed, TimeSpan limit) =>
        elapsed.ToDictionary(pair => pair.Key,
            pair => Math.Max(0, (long)Math.Ceiling((limit.Ticks - pair.Value) / (double)TimeSpan.TicksPerMillisecond)),
            StringComparer.Ordinal);
}
