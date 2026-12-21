using Riftbound.Contracts;

namespace Riftbound.Engine;

public interface ILegendStatsStore
{
    ValueTask<LegendStatsDto> GetLegendStatsAsync(LadderSeasonWindow season, CancellationToken cancellationToken);
    ValueTask<IReadOnlyList<LegendMatchDto>> ListLegendMatchesAsync(LadderSeasonWindow season, string[] cards, int limit,
        CancellationToken cancellationToken);
}

public sealed partial class InMemoryMatchResultStore
{
    private readonly Dictionary<string, HashSet<string>> rankedRoomsBySeason = new(StringComparer.Ordinal);

    private readonly Dictionary<string, HashSet<string>> roomsByPlayer = new(StringComparer.Ordinal);

    // Save, overwrite and rename update both room indexes under the ladder lock.
    private void SaveResult(MatchResultRecord result)
    {
        if (resultsByRoom.TryGetValue(result.RoomId, out var previous))
        {
            if (previous.Mode == MatchModes.Ranked)
                rankedRoomsBySeason[LadderRules.SeasonAt(previous.FinishedAtUtc).Id].Remove(result.RoomId);
            foreach (var player in previous.Players)
            {
                var ids = roomsByPlayer[player.PlayerId];
                ids.Remove(result.RoomId);
                if (ids.Count == 0) roomsByPlayer.Remove(player.PlayerId);
            }
        }
        foreach (var player in result.Players)
        {
            if (!roomsByPlayer.TryGetValue(player.PlayerId, out var ids))
                roomsByPlayer.Add(player.PlayerId, ids = new(StringComparer.Ordinal));
            ids.Add(result.RoomId);
        }

        if (result.Mode == MatchModes.Ranked)
        {
            var season = LadderRules.SeasonAt(result.FinishedAtUtc).Id;
            if (!rankedRoomsBySeason.TryGetValue(season, out var rooms))
                rankedRoomsBySeason.Add(season, rooms = new(StringComparer.Ordinal));
            rooms.Add(result.RoomId);
        }

        resultsByRoom[result.RoomId] = result;
    }

    private MatchResultRecord[] RankedSeasonResults(LadderSeasonWindow season, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (ladderGate)
            return rankedRoomsBySeason.TryGetValue(season.Id, out var rooms)
                ? rooms.Select(room => resultsByRoom[room]).Where(result => !result.Voided).ToArray() : [];
    }

    public ValueTask<LegendStatsDto> GetLegendStatsAsync(LadderSeasonWindow season, CancellationToken cancellationToken)
    {
        var results = RankedSeasonResults(season, cancellationToken);
        // Each seat contributes one play, including both seats when the same legend faces itself.
        var legends = results.SelectMany(result => result.Players)
            .Where(player => player.LegendCardNo is not null)
            .GroupBy(player => player.LegendCardNo!, StringComparer.Ordinal)
            .Select(group =>
            {
                var matches = group.Count();
                var wins = group.Count(player => player.Won);
                return new PlayerLegendDto(group.Key, matches, wins, (double)wins / matches);
            })
            .OrderByDescending(legend => legend.Matches)
            .ThenBy(legend => legend.LegendCardNo, StringComparer.Ordinal)
            .ToArray();
        return ValueTask.FromResult(new LegendStatsDto(season.Id, results.Length, legends));
    }

    public ValueTask<IReadOnlyList<LegendMatchDto>> ListLegendMatchesAsync(LadderSeasonWindow season, string[] cards, int limit,
        CancellationToken cancellationToken)
    {
        var requested = cards.ToHashSet(StringComparer.Ordinal);
        var matches = RankedSeasonResults(season, cancellationToken)
            .Where(result => result.Players.Any(player => player.LegendCardNo is { } card && requested.Contains(card)))
            .OrderByDescending(result => result.FinishedAtUtc)
            .ThenBy(result => result.RoomId, StringComparer.Ordinal)
            .Take(limit)
            .Select(result => new LegendMatchDto(result.RoomId, result.FinishedAtUtc,
                result.Players.Select(player => new LegendMatchPlayerDto(
                    player.PlayerId, player.LegendCardNo, player.Won, player.RatingChange?.Delta)).ToArray()))
            .ToArray();
        return ValueTask.FromResult<IReadOnlyList<LegendMatchDto>>(matches);
    }
}
