using Microsoft.AspNetCore.SignalR;
using Riftbound.Engine;

namespace Riftbound.Api.Hubs;

internal sealed class RankedMatchmakingService(
    RankedMatchmakingQueue queue, IHubContext<GameHub, IGameClient> hub, TimeProvider clock,
    ILogger<RankedMatchmakingService> logger, SocialLobby lobby, IMatchmakingQueue quickQueue) : BackgroundService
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
                    await using var sends = new ClientSends(logger);
                    var removed = new List<MatchmakingQueueResult>();
                    MatchmakingQueueResult? result;
                    try
                    {
                        result = await queue.MatchWaitingAsync(stoppingToken,
                            (status, room) => GameHub.ApplyQueueChangeAsync(status, room, ranked: true, quickQueue, queue, lobby, removed));
                    }
                    finally
                    {
                        foreach (var idle in removed) GameHub.PublishIdle(idle, true, lobby, hub.Clients, sends);
                    }
                    if (result is not { OpponentPlayerId: { } opponent } match) break;
                    await lobby.PublishMatchmakingAsync(match, hub.Clients);
                    await hub.Clients.Group(GameHub.MatchmakingPlayerGroup(match.PlayerId, ranked: true))
                        .Matchmaking(GameHub.MatchmakingMessage(match, match.PlayerId));
                    await hub.Clients.Group(GameHub.MatchmakingPlayerGroup(opponent, ranked: true))
                        .Matchmaking(GameHub.MatchmakingMessage(match, opponent));
                }
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Ranked matchmaking failed.");
            }
        }
    }
}
