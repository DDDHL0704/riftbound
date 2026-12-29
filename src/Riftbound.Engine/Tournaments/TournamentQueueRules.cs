namespace Riftbound.Engine;

public static class TournamentQueueRules
{
    public const string PendingMatchMessage = "你有比赛对局待进行。";

    public static async ValueTask<bool> HasPendingMatchAsync(ITournamentStore tournaments, string handle,
        CancellationToken cancellationToken)
    {
        var pending = await tournaments.FindPendingPlayersAsync([handle], cancellationToken).ConfigureAwait(false);
        return pending.Count != 0;
    }
}
