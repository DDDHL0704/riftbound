using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Api;

public sealed class LobbyActivity(IMatchSessionRegistry sessions, IPublicMatchDirectory rooms,
    IMatchmakingQueue quick, RankedMatchmakingQueue ranked, ITournamentStore tournaments, TimeProvider clock)
{
    private sealed record Snapshot(LobbyStatsDto Stats, LobbyMatchesDto Matches);
    private readonly SemaphoreSlim gate = new(1, 1);
    private Snapshot? cached;

    public async ValueTask<LobbyStatsDto> GetStatsAsync(CancellationToken ct) =>
        (await ReadAsync(ct)).Stats;

    public async ValueTask<LobbyMatchesDto> GetMatchesAsync(CancellationToken ct) =>
        (await ReadAsync(ct)).Matches;

    // Both polls use the same positions and only one request refreshes an expired snapshot.
    private async ValueTask<Snapshot> ReadAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var now = clock.GetUtcNow().UtcDateTime;
            if (cached is not null && now < cached.Stats.UpdatedAt.AddSeconds(1)) return cached;

            var waiting = await rooms.ListOpenAsync(ct);
            var practice = 0;
            var matches = new List<LobbyMatchDto>();
            foreach (var session in sessions.LiveMatches())
            {
                if (session.Mode == MatchModes.Practice) practice++;
                else if (session.LobbyMatch() is { } match) matches.Add(match);
            }

            int Playing(string mode) => matches.Count(match => match.Mode == mode);
            int Waiting(string format) => waiting.Count(room => room.Mode != MatchModes.Practice && room.Format == format);
            var modes = new LobbyModesDto(
                new(ranked.QueuedCount, Playing(MatchModes.Ranked)),
                new(quick.QueuedCount, Playing(MatchModes.Quick)),
                new(Waiting(MatchFormats.Constructed), Playing(MatchModes.Friend)),
                new(Waiting(MatchFormats.Sealed), Playing(MatchModes.Sealed)),
                new(practice));
            return cached = new(new(modes, new(tournaments.RegisteringCount), now), new(matches, now));
        }
        finally { gate.Release(); }
    }
}
