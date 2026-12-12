using Microsoft.AspNetCore.SignalR;
using Riftbound.Engine;

namespace Riftbound.Api.Hubs;

internal sealed class RankedMatchmakingService(
    RankedMatchmakingQueue queue, IHubContext<GameHub, IGameClient> hub, TimeProvider clock,
    ILogger<RankedMatchmakingService> logger, SocialLobby lobby, IMatchSessionRegistry sessions) : BackgroundService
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
                    if (await queue.MatchWaitingAsync(stoppingToken) is not
                        { RoomId: { } roomId, OpponentPlayerId: { } opponent } match) break;
                    var room = await sessions.FindAsync(roomId, stoppingToken);
                    using (await lobby.EnterAsync(stoppingToken))
                        await lobby.MatchmakingAsync(match, ranked: true, room, hub.Clients);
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
