using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;

namespace Riftbound.Api.Hubs;

internal sealed record RankedClockLimits(TimeSpan Total, TimeSpan Idle, TimeSpan DisconnectGrace);

internal sealed record RankedMatchCheck(
    string RoomId,
    IReadOnlyList<string> Players,
    ResolutionResult? Resolution = null,
    RoomClosedDto? Closure = null,
    IReadOnlyDictionary<string, SnapshotDto>? Snapshots = null);

public sealed class RankedMatchClock : BackgroundService
{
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
    private readonly SemaphoreSlim initializationGate = new(1, 1);
    private readonly ConcurrentDictionary<string, byte> checksInFlight = new(StringComparer.Ordinal);
    private bool initialized;

    internal RankedMatchClock(IMatchSessionRegistry sessions, PlayerConnections connections, TimeProvider clock,
        RankedClockLimits limits, MatchTournamentAdjudicationService adjudication, IHubClients<IGameClient> clients,
        ILogger<RankedMatchClock> logger, SocialLobby? lobby = null, IPublicMatchDirectory? publicMatches = null,
        IDevelopmentMatchStore? store = null)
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
                logger.LogWarning(exception, "Could not initialize or check active ranked matches.");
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
                logger.LogWarning(exception, "Could not load unfinished ranked rooms; retrying in {DelaySeconds} seconds",
                    delay.TotalSeconds);
                try
                {
                    await Task.Delay(delay, clock, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 30));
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
            // A cold process has no in-memory index. Hydrate only the unfinished ranked rooms once.
            if (store is not null)
            {
                var roomIds = await store.ListUnfinishedRankedRoomIdsAsync(cancellationToken).ConfigureAwait(false);
                foreach (var roomId in roomIds)
                {
                    try
                    {
                        var match = await sessions.GetOrCreateAsync(roomId, cancellationToken).ConfigureAwait(false);
                        connections.WatchRoom(match.RoomId, match.Players, limits.DisconnectGrace);
                    }
                    catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                    {
                        logger.LogWarning(exception, "Could not restore ranked room {RoomId} for clock checks", roomId);
                    }
                }
                // A broken saved room is logged and skipped. The successful index query is not repeated.
                initialized = true;
            }
            else initialized = true;
        }
        finally
        {
            initializationGate.Release();
        }
    }

    internal async Task CheckAsync(CancellationToken cancellationToken, bool awaitNotifications = true)
    {
        var roomChecks = new List<Task>();
        foreach (var session in sessions.LiveRankedMatches().ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!checksInFlight.TryAdd(session.RoomId, 0)) continue;

            // Start each room independently so an asynchronous journal or result write cannot hold up later rooms.
            var roomCheck = Task.Run(() => CheckRoomAndPublishAsync(session, cancellationToken), CancellationToken.None);
            if (awaitNotifications) roomChecks.Add(roomCheck);
        }

        if (awaitNotifications) await Task.WhenAll(roomChecks).ConfigureAwait(false);
    }

    private async Task CheckRoomAndPublishAsync(MatchSession session, CancellationToken cancellationToken)
    {
        try
        {
            RankedMatchCheck? check;
            using (var accounts = sessions.AccountOperations.TryBegin(session.Players.ToArray()))
            {
                if (accounts is null) return;
                using var room = sessions.RoomOperations.TryBegin(session.RoomId);
                if (room is null) return;
                // Locks cover only the deadline decision and its durable state transition.
                check = await CheckRoomAsync(session, cancellationToken, publishPresence: true).ConfigureAwait(false);
            }

            if (check is not null) await PublishSafelyAsync(check).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not check ranked clock in room {RoomId}", session.RoomId);
        }
        finally
        {
            checksInFlight.TryRemove(session.RoomId, out _);
        }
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

    // The caller holds the affected accounts and room locks. Returned messages are sent only after releasing them.
    internal async Task<RankedMatchCheck?> CheckRoomAsync(MatchSession session, CancellationToken cancellationToken,
        bool publishPresence = false)
    {
        if (session.ReadRankedClock() is not { } sample) return null;
        var roomId = session.RoomId;
        var players = session.Players;
        var presence = connections.WatchRoom(roomId, players, limits.DisconnectGrace, publishPresence);
        var nowTimestamp = clock.GetTimestamp();
        var expiredDisconnects = presence.Absent
            .Where(pair => clock.GetElapsedTime(pair.Value.Timestamp, nowTimestamp) >= limits.DisconnectGrace).ToArray();
        var total = sample.Clock.PlayerElapsedMs.Where(pair => pair.Value >= limits.Total.TotalMilliseconds)
            .Select(pair => (Player: pair.Key, Reason: RankedFinishReasons.Timeout,
                Deadline: sample.Clock.AsOfUtc.AddMilliseconds(limits.Total.TotalMilliseconds - pair.Value)));
        var idle = sample.IdleElapsedMs.Where(pair => pair.Value >= limits.Idle.TotalMilliseconds)
            .Select(pair => (Player: pair.Key, Reason: RankedFinishReasons.Idle,
                Deadline: sample.Clock.AsOfUtc.AddMilliseconds(limits.Idle.TotalMilliseconds - pair.Value)));
        var disconnect = expiredDisconnects.Select(pair => (Player: pair.Key, Reason: RankedFinishReasons.Abandoned,
            Deadline: pair.Value.SinceUtc.Add(limits.DisconnectGrace)));

        var expired = total.Concat(idle).Concat(disconnect)
            .OrderBy(candidate => candidate.Deadline)
            .ThenBy(candidate => candidate.Player, StringComparer.Ordinal)
            .FirstOrDefault();
        if (expiredDisconnects.Length == players.Count)
        {
            var disconnectDeadlines = expiredDisconnects.Select(pair => pair.Value.SinceUtc.Add(limits.DisconnectGrace))
                .Order().ToArray();
            var bothExpiredTogether = disconnectDeadlines[0] == disconnectDeadlines[1];
            var earlierGameDeadline = total.Concat(idle).Any(candidate => candidate.Deadline < disconnectDeadlines[0]);
            if (bothExpiredTogether && !earlierGameDeadline)
                return await CloseForBothDisconnectedAsync(roomId, players, cancellationToken).ConfigureAwait(false);
        }

        if (expired.Player is not null)
        {
            var result = await adjudication.ApplyGameLossAsync(session,
                $"{TournamentGameLossDecision.RankedClockIdPrefix}{roomId}:{expired.Player}:{expired.Reason}",
                new TournamentGameLossDecision(1, expired.Player, expired.Reason), cancellationToken,
                publishResult: false).ConfigureAwait(false);
            if (!result.Accepted) return null;
            ForgetRoom(roomId);
            if (!result.IsDuplicate)
                logger.LogInformation("Ranked room {RoomId} awarded a loss to {PlayerId}: {Reason}",
                    roomId, expired.Player, expired.Reason);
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

    private async Task<RankedMatchCheck?> CloseForBothDisconnectedAsync(string roomId,
        IReadOnlyList<string> players, CancellationToken cancellationToken)
    {
        var closed = await sessions.CloseUnfinishedRoomAsync(roomId,
            token => store?.VoidUnfinishedRankedAsync(roomId, token) ?? ValueTask.FromResult(true),
            cancellationToken).ConfigureAwait(false);
        if (closed != DevelopmentMatchRemoval.Removed) return null;
        ForgetRoom(roomId);
        logger.LogInformation("Ranked room {RoomId} closed for {Players}: {Reason}",
            roomId, string.Join(", ", players), RankedFinishReasons.BothDisconnected);
        return new(roomId, players, Closure: new RoomClosedDto(roomId, "双方掉线，本局作废")
        {
            ReasonCode = RankedFinishReasons.BothDisconnected
        });
    }

    private async Task PublishSafelyAsync(RankedMatchCheck check)
    {
        try
        {
            if (check.Closure is { } closure)
                await GameHub.PublishRoomClosedAsync(clients, connections, publicMatches, lobby, check.Players, closure)
                    .ConfigureAwait(false);
            else if (check.Resolution is { } resolution)
            {
                await GameHub.PublishResolutionAsync(clients, resolution).ConfigureAwait(false);
                await adjudication.PublishRankedResultAsync(check.RoomId).ConfigureAwait(false);
                await GameHub.RefreshRoomPresenceAsync(lobby, clients, check.Players).ConfigureAwait(false);
            }
            else if (check.Snapshots is { } snapshots)
            {
                foreach (var (player, snapshot) in snapshots)
                    await GameHub.PublishSnapshotAsync(clients, check.RoomId, player, snapshot).ConfigureAwait(false);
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
            Remaining(sample.Clock.PlayerElapsedMs, limits.Total),
            Remaining(sample.IdleElapsedMs, limits.Idle),
            absent.ToDictionary(pair => pair.Key, pair => pair.Value.SinceUtc, StringComparer.Ordinal),
            (long)limits.DisconnectGrace.TotalMilliseconds);

    private static IReadOnlyDictionary<string, long> Remaining(IReadOnlyDictionary<string, long> elapsed, TimeSpan limit) =>
        elapsed.ToDictionary(pair => pair.Key, pair => Math.Max(0, (long)limit.TotalMilliseconds - pair.Value),
            StringComparer.Ordinal);
}
