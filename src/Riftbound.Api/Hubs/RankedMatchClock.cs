using Microsoft.AspNetCore.SignalR;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;

namespace Riftbound.Api.Hubs;

internal sealed record RankedClockLimits(TimeSpan Total, TimeSpan Idle, TimeSpan DisconnectGrace);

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
        // One second keeps the visible deadline and the verdict close without polling storage.
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await CheckAsync(stoppingToken);
    }

    internal async Task CheckAsync(CancellationToken cancellationToken)
    {
        foreach (var session in sessions.LiveRankedMatches())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                // Match commands and room entry use the same locks. Recheck after claiming them.
                using var accounts = sessions.AccountOperations.TryBegin(session.Players.ToArray());
                if (accounts is null) continue;
                using var room = sessions.RoomOperations.TryBegin(session.RoomId);
                if (room is not null) await CheckRoomAsync(session, cancellationToken, publishPresence: true);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Could not check ranked clock in room {RoomId}", session.RoomId);
            }
        }
    }

    internal RankedClockDto? ViewFor(IMatchSession session)
    {
        if (session is not MatchSession match || match.ReadRankedClock() is not { } sample) return null;
        var presence = connections.WatchRoom(match.RoomId, match.Players, limits.DisconnectGrace);
        // A concurrent terminal command can close the watch between the clock read and registration.
        if (!match.IsUnfinished)
        {
            ForgetRoom(match.RoomId);
            return null;
        }
        return BuildView(sample, presence.Absent);
    }

    internal void ForgetRoom(string roomId) => connections.StopWatchingRoom(roomId);

    // Called under the account and room locks, including just before a player command.
    internal async Task<bool> CheckRoomAsync(MatchSession session, CancellationToken cancellationToken,
        bool publishPresence = false)
    {
        if (session.ReadRankedClock() is not { } sample) return false;
        var roomId = session.RoomId;
        var players = session.Players;
        var presence = connections.WatchRoom(roomId, players, limits.DisconnectGrace, publishPresence);
        var now = clock.GetTimestamp();
        var expiredDisconnects = presence.Absent
            .Where(pair => clock.GetElapsedTime(pair.Value.Timestamp, now) >= limits.DisconnectGrace).ToArray();
        if (expiredDisconnects.Length == players.Count)
        {
            var closed = await sessions.CloseUnfinishedRoomAsync(roomId,
                token => store?.VoidUnfinishedRankedAsync(roomId, token) ?? ValueTask.FromResult(true),
                cancellationToken);
            if (closed != DevelopmentMatchRemoval.Removed) return false;
            ForgetRoom(roomId);
            logger.LogInformation("Ranked room {RoomId} closed for {Players}: {Reason}",
                roomId, string.Join(", ", players), RankedFinishReasons.BothDisconnected);
            await GameHub.PublishRoomClosedAsync(clients, connections, publicMatches, lobby, players,
                new RoomClosedDto(roomId, "双方掉线，本局作废")
                {
                    ReasonCode = RankedFinishReasons.BothDisconnected
                });
            return true;
        }

        var total = sample.Clock.PlayerElapsedMs.Where(pair => pair.Value >= limits.Total.TotalMilliseconds)
            .Select(pair => (Player: pair.Key, Reason: RankedFinishReasons.Timeout,
                OverdueMs: pair.Value - limits.Total.TotalMilliseconds));
        var idle = sample.IdleElapsedMs.Where(pair => pair.Value >= limits.Idle.TotalMilliseconds)
            .Select(pair => (Player: pair.Key, Reason: RankedFinishReasons.Idle,
                OverdueMs: pair.Value - limits.Idle.TotalMilliseconds));
        // If both players are away, let the second grace period resolve before awarding a disconnect loss.
        var disconnect = expiredDisconnects.Where(_ => presence.Absent.Count < players.Count)
            .Select(pair => (Player: pair.Key, Reason: RankedFinishReasons.Abandoned,
                OverdueMs: (clock.GetElapsedTime(pair.Value.Timestamp, now) - limits.DisconnectGrace).TotalMilliseconds));

        // If the same check sees more than one deadline, award the earliest expiry.
        var expired = total.Concat(idle).Concat(disconnect)
            .OrderByDescending(candidate => candidate.OverdueMs)
            .ThenBy(candidate => candidate.Player, StringComparer.Ordinal)
            .FirstOrDefault();
        if (expired.Player is not null)
        {
            var result = await adjudication.ApplyGameLossAsync(session,
                $"{TournamentGameLossDecision.RankedClockIdPrefix}{roomId}:{expired.Player}:{expired.Reason}",
                new TournamentGameLossDecision(1, expired.Player, expired.Reason), cancellationToken);
            if (!result.Accepted) return false;
            ForgetRoom(roomId);
            if (!result.IsDuplicate)
            {
                logger.LogInformation("Ranked room {RoomId} awarded a loss to {PlayerId}: {Reason}",
                    roomId, expired.Player, expired.Reason);
                await GameHub.PublishResolutionAsync(clients, result);
                await GameHub.RefreshRoomPresenceAsync(lobby, clients, players);
            }
            return true;
        }

        if (publishPresence && presence.Changed)
        {
            var view = BuildView(sample, presence.Absent);
            foreach (var player in players)
                await GameHub.PublishSnapshotAsync(clients, roomId, player,
                    session.SnapshotFor(player) with { RankedClock = view });
        }
        return false;
    }

    private RankedClockDto BuildView(
        (MatchClockDto Clock, IReadOnlyDictionary<string, long> IdleElapsedMs) sample,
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
