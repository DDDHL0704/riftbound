namespace Riftbound.Engine;

public static class TournamentQueueRules
{
    // Order: accounts, destination room (if any), then this gate. Never acquire accounts or send while holding it.
    private static readonly KeyedOperations pairings = new(key => key);
    internal static ValueTask<IDisposable> BeginPairingAsync(CancellationToken cancellationToken) =>
        pairings.BeginAsync(cancellationToken, "pairing");

    public const string PendingMatchMessage = "你有比赛对局待进行。";

    public static async ValueTask<bool> HasPendingMatchAsync(ITournamentStore tournaments, string handle,
        CancellationToken cancellationToken)
    {
        var pending = await tournaments.FindPendingPlayersAsync([handle], cancellationToken).ConfigureAwait(false);
        return pending.Count != 0;
    }
}
