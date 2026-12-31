using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Riftbound.Engine;

namespace Riftbound.Api;

internal sealed class FinishedSessionEvictionService(
    IMatchSessionRegistry sessions,
    TimeProvider clock,
    ILogger<FinishedSessionEvictionService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        do
        {
            try
            {
                await sessions.EvictExpiredFinishedSessionsAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Could not evict retained finished match sessions.");
            }

            try
            {
                await sessions.ReleasePersistedRoomIdsAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Could not release persisted closed room IDs.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}
