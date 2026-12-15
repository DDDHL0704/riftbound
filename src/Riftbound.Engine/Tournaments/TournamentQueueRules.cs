namespace Riftbound.Engine;

public static class TournamentQueueRules
{
    public const string PendingMatchMessage = "你有比赛对局待进行。";

    public static async ValueTask<bool> HasPendingMatchAsync(ITournamentStore tournaments, string handle,
        CancellationToken cancellationToken)
    {
        var id = await tournaments.FindActiveTournamentAsync(handle, cancellationToken).ConfigureAwait(false);
        if (id is null) return false;
        var state = await tournaments.FindAsync(id.Value, cancellationToken).ConfigureAwait(false);
        if (state is not { Status: TournamentStatus.Running }) return false;
        var entry = state.Entries.FirstOrDefault(candidate => candidate.Handle == PlayerIdentityService.NormalizeHandle(handle)
            && candidate.WithdrawnAt is null);
        return entry is not null && state.Pairings.Any(pairing => pairing.Id.Round == state.CurrentRound
            && pairing.Contains(entry.Id) && pairing.FirstEntryId is not null && pairing.SecondEntryId is not null
            && state.Results.All(result => result.PairingId != pairing.Id));
    }
}
