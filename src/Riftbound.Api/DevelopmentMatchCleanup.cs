using Riftbound.Api.Hubs;
using Riftbound.Engine;
using Riftbound.Persistence;

namespace Riftbound.Api;

internal sealed class DevelopmentMatchCleanup(
    IDevelopmentMatchStore store, IMatchSessionRegistry sessions, PlayerConnections connections,
    ILogger<DevelopmentMatchCleanup> logger, SpectatorSubscriptions? spectators = null)
{
    // Give a prospective opponent time to join an empty room.
    internal static readonly TimeSpan EmptyRoomAge = TimeSpan.FromHours(1);
    // Keep recent saves available across a few days of playtesting.
    internal static readonly TimeSpan StaleMatchAge = TimeSpan.FromDays(3);

    internal async Task CleanAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var emptyBefore = now - EmptyRoomAge;
        var staleBefore = now - StaleMatchAge;
        var candidates = await store.ListCleanupCandidatesAsync(emptyBefore, staleBefore, cancellationToken)
            .ConfigureAwait(false);
        var removed = 0;
        var inUse = 0;
        var failed = 0;
        foreach (var candidate in candidates)
        {
            var reason = CleanupReason(candidate, emptyBefore, staleBefore);
            if (reason is null) continue;

            try
            {
                switch (await RemoveAsync(candidate, reason, cancellationToken).ConfigureAwait(false))
                {
                    case DevelopmentMatchRemoval.Removed: removed++; break;
                    case DevelopmentMatchRemoval.InUse: inUse++; break;
                }
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                failed++;
                logger.LogWarning(exception, "Could not remove development room {RoomId} ({Reason})", candidate.RoomId, reason);
            }
        }

        logger.LogInformation(
            "Development match cleanup checked {Candidates} candidates, removed {Removed}, skipped {InUse} in use, failed {Failed}",
            candidates.Count, removed, inUse, failed);
    }

    private static string? CleanupReason(DevelopmentMatchCandidate candidate, DateTimeOffset emptyBefore,
        DateTimeOffset staleBefore)
    {
        if (candidate.Status == MatchStatuses.Finished || candidate.IsTournament) return null;
        if (candidate.UpdatedAt < staleBefore) return "stale";
        if (candidate.Status == MatchStatuses.Seating && candidate.Players.Count <= 1
            && candidate.UpdatedAt < emptyBefore) return "empty";
        if (!candidate.UsesCurrentRuleInputs && candidate.Players.Count > 0
            && candidate.Players.All(player => candidate.ResumeErrorFor(player.PlayerId)
                is "SNAPSHOT_MISSING" or "SNAPSHOT_INCOMPATIBLE")
            && !candidate.HasReusableSealedPools()) return "unreadable";
        return null;
    }

    internal async ValueTask<DevelopmentMatchRemoval> RemoveAsync(DevelopmentMatchCandidate match, string reason,
        CancellationToken cancellationToken)
    {
        var result = await sessions.RemoveDevelopmentMatchAsync(match.RoomId, connections,
            token => store.DeleteUnfinishedAsync(match.RoomId, reason == "manual" ? null : match.UpdatedAt, token),
            cancellationToken).ConfigureAwait(false);
        if (result == DevelopmentMatchRemoval.Removed)
        {
            spectators?.EndRoom(match.RoomId, "closed");
            logger.LogInformation(
                "Removed development room {RoomId} ({Reason}), status {Status}, players {Players}",
                match.RoomId, reason, match.Status, string.Join(", ", match.Players.Select(player => player.PlayerId)));
        }
        return result;
    }

    internal async Task RemoveResumedSourceAsync(DevelopmentMatchCandidate source)
    {
        try
        {
            // The new room is already persisted and usable, even if the HTTP caller disconnects.
            var result = await RemoveAsync(source, "resumed", CancellationToken.None).ConfigureAwait(false);
            if (result != DevelopmentMatchRemoval.Removed)
                logger.LogWarning("Could not remove development room {RoomId} after resume ({Result})", source.RoomId, result);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not remove development room {RoomId} after resume", source.RoomId);
        }
    }
}

internal sealed class DevelopmentMatchCleanupService(
    DevelopmentMatchCleanup cleanup, IHostApplicationLifetime lifetime,
    ILogger<DevelopmentMatchCleanupService> logger) : BackgroundService
{
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await started.Task.WaitAsync(stoppingToken).ConfigureAwait(false);

        using var timer = new PeriodicTimer(CleanupInterval);
        do
        {
            try
            {
                await cleanup.CleanAsync(DateTimeOffset.UtcNow, stoppingToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Development match cleanup failed before it could finish");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}
