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
        try
        {
            await InitializeAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Could not load ranked matches during startup; the worker will retry.");
        }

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
                var failedRooms = false;
                foreach (var roomId in roomIds)
                {
                    try
                    {
                        var match = await sessions.GetOrCreateAsync(roomId, cancellationToken).ConfigureAwait(false);
                        connections.WatchRoom(match.RoomId, match.Players, limits.DisconnectGrace);
                    }
                    catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                    {
                        failedRooms = true;
                        logger.LogWarning(exception, "Could not restore ranked room {RoomId} for clock checks", roomId);
                    }
                }
                initialized = !failedRooms;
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
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        var checks = new List<RankedMatchCheck>();
        foreach (var session in sessions.LiveRankedMatches().ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                // Locks cover only the authoritative deadline check and its durable transition.
                using var accounts = sessions.AccountOperations.TryBegin(session.Players.ToArray());
                if (accounts is null) continue;
                using var room = sessions.RoomOperations.TryBegin(session.RoomId);
                if (room is null) continue;
                if (await CheckRoomAsync(session, cancellationToken, publishPresence: true).ConfigureAwait(false) is { } check)
                    checks.Add(check);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Could not check ranked clock in room {RoomId}", session.RoomId);
            }
        }

        if (awaitNotifications)
        {
            await Task.WhenAll(checks.Select(PublishSafelyAsync)).ConfigureAwait(false);
            return;
        }

        // Notifications run after every room has had its deadline checked, so a slow client cannot hold up another room.
        foreach (var check in checks) _ = Task.Run(() => PublishSafelyAsync(check), CancellationToken.None);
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
        if (expiredDisconnects.Length == players.Count)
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

        var total = sample.Clock.PlayerElapsedMs.Where(pair => pair.Value >= limits.Total.TotalMilliseconds)
            .Select(pair => (Player: pair.Key, Reason: RankedFinishReasons.Timeout,
                Deadline: sample.Clock.AsOfUtc.AddMilliseconds(limits.Total.TotalMilliseconds - pair.Value)));
        var idle = sample.IdleElapsedMs.Where(pair => pair.Value >= limits.Idle.TotalMilliseconds)
            .Select(pair => (Player: pair.Key, Reason: RankedFinishReasons.Idle,
                Deadline: sample.Clock.AsOfUtc.AddMilliseconds(limits.Idle.TotalMilliseconds - pair.Value)));
        var disconnect = expiredDisconnects.Select(pair => (Player: pair.Key, Reason: RankedFinishReasons.Abandoned,
            Deadline: pair.Value.SinceUtc.Add(limits.DisconnectGrace)));

        // Compare absolute expiry times so an earlier disconnect keeps priority if a second player drops later.
        var expired = total.Concat(idle).Concat(disconnect)
            .OrderBy(candidate => candidate.Deadline)
            .ThenBy(candidate => candidate.Player, StringComparer.Ordinal)
            .FirstOrDefault();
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
