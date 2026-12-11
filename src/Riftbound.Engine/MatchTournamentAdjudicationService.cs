namespace Riftbound.Engine;

// Trusted application entry point. The per-session adjudicator is the state
// transition used by replay; this service also completes public result storage.
public sealed class MatchTournamentAdjudicationService(IMatchResultStore results, TimeProvider? clock = null,
    Func<MatchResultRecord, Task>? notifyRankedResult = null)
{
    public async ValueTask<ResolutionResult> ApplyGameLossAsync(
        IMatchTournamentAdjudicator match, string decisionId, TournamentGameLossDecision decision,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(match);
        var result = await match.ApplyGameLossAsync(decisionId, decision, cancellationToken).ConfigureAwait(false);
        if (result.Accepted && MatchResultRecords.IsRankedFinish(result.State, result.Events))
        {
            var ranked = await MatchResultRecords.RecordRankedFinishAsync(results, result, clock ?? TimeProvider.System)
                .ConfigureAwait(false);
            if (!result.IsDuplicate && notifyRankedResult is not null)
                await notifyRankedResult(ranked).ConfigureAwait(false);
        }
        else
            await MatchResultRecords.RecordFinishedSeriesAsync(results, result, cancellationToken).ConfigureAwait(false);
        return result;
    }
}
