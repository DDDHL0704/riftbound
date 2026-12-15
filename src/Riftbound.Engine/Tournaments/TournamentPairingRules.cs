using System.Security.Cryptography;
using System.Text;

namespace Riftbound.Engine;

internal static class TournamentPairingRules
{
    internal static TournamentEntry[] SeedEntries(IEnumerable<TournamentEntry> entries, long seed)
        => entries.OrderBy(entry => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                FormattableString.Invariant($"{seed}:{entry.Id:N}")))), StringComparer.Ordinal)
            .ThenBy(entry => entry.Id)
            .Select((entry, index) => entry with { Seed = index + 1 }).ToArray();

    internal static TournamentPairing[] Next(TournamentState state, int round)
    {
        var slots = state.Settings.Format == TournamentFormat.Swiss
            ? SwissSlots(state)
            : EliminationSlots(state, round);
        return slots.Chunk(2).Select((players, index) =>
            new TournamentPairing(new(round, index + 1), players[0], players[1])).ToArray();
    }

    private static Guid?[] EliminationSlots(TournamentState state, int round)
    {
        if (round == 1)
        {
            var entrants = state.Entries.Where(entry => entry.Seed is not null).OrderBy(entry => entry.Seed).ToArray();
            var seeds = new[] { 1, 2 };
            for (var size = 4; size <= 1 << state.TotalRounds; size *= 2)
                seeds = seeds.SelectMany(seed => new[] { seed, size + 1 - seed }).ToArray();
            return seeds.Select(seed => seed <= entrants.Length ? (Guid?)entrants[seed - 1].Id : null).ToArray();
        }

        var active = state.Entries.Where(entry => entry.WithdrawnAt is null).Select(entry => entry.Id).ToHashSet();
        return state.Results.Where(result => result.PairingId.Round == round - 1)
            .OrderBy(result => result.PairingId.Table)
            .Select(result => result.Decision.WinnerEntryId is { } winner && active.Contains(winner) ? (Guid?)winner : null)
            .ToArray();
    }

    private static Guid?[] SwissSlots(TournamentState state)
    {
        var active = state.Entries.Where(entry => entry.WithdrawnAt is null).Select(entry => entry.Id).ToHashSet();
        var ranked = SwissStandings(state).Where(standing => active.Contains(standing.EntryId)).ToArray();
        var met = new HashSet<(Guid, Guid)>();
        var hadBye = new HashSet<Guid>();
        var interrupted = state.Results.Where(result => result.Decision.Outcome == TournamentOutcome.Interrupted)
            .Select(result => result.PairingId).ToHashSet();
        foreach (var pairing in state.Pairings)
        {
            if (interrupted.Contains(pairing.Id)) continue;
            if (pairing.FirstEntryId is { } first && pairing.SecondEntryId is { } second)
            {
                met.Add((first, second));
                met.Add((second, first));
            }
            else if ((pairing.FirstEntryId ?? pairing.SecondEntryId) is { } bye)
                hadBye.Add(bye);
        }

        // Memoize each subset. With at most 16 entrants this considers the whole round,
        // so an early pairing cannot force a rematch among the remaining players.
        var solutions = new Dictionary<int, (int Repeats, int PointGap, int Partner)> { [0] = (0, 0, -1) };
        (int Repeats, int PointGap, int Partner) Solve(int mask)
        {
            if (solutions.TryGetValue(mask, out var cached)) return cached;
            var first = System.Numerics.BitOperations.TrailingZeroCount(mask);
            var remaining = mask ^ (1 << first);
            var best = (Repeats: int.MaxValue, PointGap: int.MaxValue, Partner: -1);
            for (var second = first + 1; second < ranked.Length; second++)
            {
                if ((remaining & (1 << second)) == 0) continue;
                var rest = Solve(remaining ^ (1 << second));
                var repeats = rest.Repeats + (met.Contains((ranked[first].EntryId, ranked[second].EntryId)) ? 1 : 0);
                var gap = rest.PointGap + Math.Abs(ranked[first].Points - ranked[second].Points);
                if (repeats < best.Repeats || repeats == best.Repeats && gap < best.PointGap)
                    best = (repeats, gap, second);
            }
            return solutions[mask] = best;
        }

        var available = (1 << ranked.Length) - 1;
        var byeIndex = -1;
        if (ranked.Length % 2 != 0)
        {
            var candidates = Enumerable.Range(0, ranked.Length).Reverse().ToArray();
            var firstByes = candidates.Where(index => !hadBye.Contains(ranked[index].EntryId)).ToArray();
            byeIndex = (firstByes.Length > 0 ? firstByes : candidates)
                .MinBy(index =>
                {
                    var solution = Solve(available ^ (1 << index));
                    return (solution.Repeats, solution.PointGap);
                });
            available ^= 1 << byeIndex;
        }

        var slots = new List<Guid?>();
        while (available != 0)
        {
            var first = System.Numerics.BitOperations.TrailingZeroCount(available);
            var second = Solve(available).Partner;
            slots.Add(ranked[first].EntryId);
            slots.Add(ranked[second].EntryId);
            available ^= (1 << first) | (1 << second);
        }
        if (byeIndex >= 0) slots.AddRange([ranked[byeIndex].EntryId, null]);
        return slots.ToArray();
    }

    internal static TournamentStanding[] SwissStandings(TournamentState state)
    {
        var entrants = state.Entries.Where(entry => entry.Seed is not null).ToArray();
        var statistics = entrants.ToDictionary(entry => entry.Id, _ => new Statistics());
        var pairings = state.Pairings.ToDictionary(pairing => pairing.Id);
        foreach (var result in state.Results)
        {
            var pairing = pairings[result.PairingId];
            if (pairing.FirstEntryId is { } first)
                statistics[first].Record(result, first, pairing.SecondEntryId, firstSeat: true);
            if (pairing.SecondEntryId is { } second)
                statistics[second].Record(result, second, pairing.FirstEntryId, firstSeat: false);
        }

        return entrants.Select(entry =>
            {
                var stats = statistics[entry.Id];
                return new TournamentStanding(entry.Id, 0, stats.Points,
                    stats.OpponentMean(id => statistics[id].MatchWinRate), stats.GameWinRate,
                    stats.OpponentMean(id => statistics[id].GameWinRate));
            })
            .OrderByDescending(standing => standing.Points)
            .ThenByDescending(standing => standing.OpponentsMatchWinRate)
            .ThenByDescending(standing => standing.GameWinRate)
            .ThenByDescending(standing => standing.OpponentsGameWinRate)
            .ThenBy(standing => state.Entries.First(entry => entry.Id == standing.EntryId).Seed)
            .Select((standing, index) => standing with { Place = index + 1 }).ToArray();
    }

    private sealed class Statistics
    {
        private readonly List<Guid> opponents = [];
        private int matchWins;
        private int drawnMatches;
        private long gameWins;
        private long drawnGames;
        private long games;
        public int Points { get; private set; }
        public decimal MatchWinRate => opponents.Count == 0 ? 0 : (matchWins + drawnMatches / 2m) / opponents.Count;
        public decimal GameWinRate => games == 0 ? 0 : (gameWins + drawnGames / 2m) / games;

        public decimal OpponentMean(Func<Guid, decimal> rate)
            => opponents.Count == 0 ? 0 : Math.Round(opponents.Average(rate), 20);

        public void Record(TournamentResult result, Guid entryId, Guid? opponent, bool firstSeat)
        {
            Points += firstSeat ? result.FirstPoints : result.SecondPoints;
            if (opponent is not { } opponentId || result.Decision.Outcome == TournamentOutcome.Interrupted) return;

            opponents.Add(opponentId);
            if (result.Decision.WinnerEntryId == entryId) matchWins++;
            if (result.Decision.Outcome == TournamentOutcome.Draw) drawnMatches++;
            gameWins += firstSeat ? result.Decision.FirstGameWins : result.Decision.SecondGameWins;
            drawnGames += result.Decision.DrawnGames;
            games += (long)result.Decision.FirstGameWins + result.Decision.SecondGameWins + result.Decision.DrawnGames;
        }
    }
}
