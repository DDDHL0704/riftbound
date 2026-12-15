namespace Riftbound.Engine;

// Trusted application entry point. The per-session adjudicator is the state
// transition used by replay; this service also completes public result storage.
public sealed class MatchTournamentAdjudicationService(IMatchResultStore results, TimeProvider? clock = null,
    Func<MatchResultRecord, Task>? notifyRankedResult = null)
{
    public async ValueTask<ResolutionResult> ApplyGameLossAsync(
        IMatchTournamentAdjudicator match, string decisionId, TournamentGameLossDecision decision,
        CancellationToken cancellationToken, bool publishResult = true)
    {
        ArgumentNullException.ThrowIfNull(match);
        var result = await match.ApplyGameLossAsync(decisionId, decision, cancellationToken).ConfigureAwait(false);
        if (result.Accepted && MatchResultRecords.IsRankedFinish(result.State, result.Events))
        {
            var ranked = await MatchResultRecords.RecordRankedFinishAsync(results, result, clock ?? TimeProvider.System)
                .ConfigureAwait(false);
            if (publishResult && !result.IsDuplicate && notifyRankedResult is not null)
                await notifyRankedResult(ranked).ConfigureAwait(false);
        }
        else if (result.State.SessionOptions?.Mode == MatchModes.Tournament)
            await MatchResultRecords.RecordTournamentFinishAsync(results, result, clock ?? TimeProvider.System).ConfigureAwait(false);
        else
            await MatchResultRecords.RecordFinishedSeriesAsync(results, result, cancellationToken).ConfigureAwait(false);
        return result;
    }

    public async Task PublishRankedResultAsync(string roomId)
    {
        if (notifyRankedResult is null) return;
        if (await results.GetMatchResultAsync(roomId, CancellationToken.None).ConfigureAwait(false) is { } result)
            await notifyRankedResult(result).ConfigureAwait(false);
    }
}
