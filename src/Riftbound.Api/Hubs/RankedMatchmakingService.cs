using Microsoft.AspNetCore.SignalR;
using Riftbound.Engine;

namespace Riftbound.Api.Hubs;

internal sealed class RankedMatchmakingService(
    RankedMatchmakingQueue queue, IHubContext<GameHub, IGameClient> hub, TimeProvider clock,
    ILogger<RankedMatchmakingService> logger, SocialLobby lobby, IMatchSessionRegistry sessions, IMatchmakingQueue quick) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    using var operation = await sessions.EnterPlayerOperationAsync(stoppingToken);
                    MatchmakingQueueResult? match;
                    using (await lobby.EnterAsync(stoppingToken))
                        match = await queue.MatchWaitingAsync(stoppingToken);
                    if (match is null) break;
                    await GameHub.ApplyMatchmakingResultAsync(match, ranked: true, quick, queue, lobby, hub.Clients, logger);
                    await hub.Clients.Group(GameHub.MatchmakingPlayerGroup(match.PlayerId, ranked: true))
                        .Matchmaking(GameHub.MatchmakingMessage(match, match.PlayerId));
                    await hub.Clients.Group(GameHub.MatchmakingPlayerGroup(match.OpponentPlayerId!, ranked: true))
                        .Matchmaking(GameHub.MatchmakingMessage(match, match.OpponentPlayerId!));
                }
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Ranked matchmaking failed.");
            }
        }
    }
}
