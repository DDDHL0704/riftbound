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
            var rankedPlaying = 0;
            var quickPlaying = 0;
            var practice = 0;
            var matches = new List<LobbyMatchDto>();
            foreach (var session in sessions.LiveMatches())
            {
                // Only player-created rooms have public rows. Count queue games without reading their seats.
                switch (session.Mode)
                {
                    case MatchModes.Ranked: rankedPlaying++; break;
                    case MatchModes.Quick: quickPlaying++; break;
                    case MatchModes.Practice: practice++; break;
                    case MatchModes.Friend or MatchModes.Sealed:
                        if (session.LobbyMatch() is { } match) matches.Add(match);
                        break;
                }
            }

            int Playing(string mode) => matches.Count(match => match.Mode == mode);
            int Waiting(string format) => waiting.Count(room => room.Mode != MatchModes.Practice && room.Format == format);
            var modes = new LobbyModesDto(
                new(ranked.QueuedCount, rankedPlaying),
                new(quick.QueuedCount, quickPlaying),
                new(Waiting(MatchFormats.Constructed), Playing(MatchModes.Friend)),
                new(Waiting(MatchFormats.Sealed), Playing(MatchModes.Sealed)),
                new(practice));
            return cached = new(new(modes, new(tournaments.RegisteringCount), now), new(matches, now));
        }
        finally { gate.Release(); }
    }
}
