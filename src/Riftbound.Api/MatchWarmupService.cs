using System.Diagnostics;
using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Engine;

namespace Riftbound.Api;

internal sealed class MatchWarmupService(
    IHostApplicationLifetime lifetime,
    ILogger<MatchWarmupService> logger,
    Func<CancellationToken, Task<OfficialCardCatalog>> loadCatalog) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Never run the cold path inline on the host's ApplicationStarted callback.
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, lifetime.ApplicationStopping);
        var token = shutdown.Token;
        try
        {
            await started.Task.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            var start = Stopwatch.GetTimestamp();
            logger.LogInformation("Match warmup started");
            var catalog = await loadCatalog(token);
            token.ThrowIfCancellationRequested();
            var state = await MatchSession.CreateWarmupStateAsync(catalog, seed: 1, token);
            WarmViews(state, token);
            logger.LogInformation("Match warmup finished in {ElapsedMs} ms", Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Match warmup failed");
        }
    }

    internal static void WarmViews(MatchState position, CancellationToken token)
    {
        // Follow the unfinished-match read path without touching a store. Check for
        // shutdown between synchronous stages, never gate a real request on this work.
        token.ThrowIfCancellationRequested();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(position, JsonSerializerOptions.Web);
        var state = JsonSerializer.Deserialize<MatchState>(bytes, JsonSerializerOptions.Web)!;
        token.ThrowIfCancellationRequested();
        var snapshots = ResolutionResult.BuildSnapshots(state);
        token.ThrowIfCancellationRequested();
        var prompts = ResolutionResult.BuildPrompts(state);
        token.ThrowIfCancellationRequested();
        var views = state.Seats.Keys.ToDictionary(player => player, player => new RecoveredPlayerView(
            player, state.Tick, 0, snapshots[player], state.Tick, 0, prompts[player]), StringComparer.Ordinal);
        var spectator = MatchReplayRedactor.BuildSpectatorFrame(state.RoomId, state.Tick, 0, [], state);
        token.ThrowIfCancellationRequested();
        var errors = MatchRecoveryValidator.ValidateComponentStateAndViews(state, views, spectator);
        if (errors.Count != 0) throw new InvalidOperationException(string.Join("; ", errors));
    }
}
