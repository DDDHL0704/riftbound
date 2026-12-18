using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial record MatchState
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, GamePlayerStatsDto>? CurrentGameStats { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<GameSummaryDto>? GameSummaries { get; init; }
}

internal static class GameSummaryRules
{
    private static readonly GamePlayerStatsDto EmptyStats = new(0, 0, 0, 0);

    internal static ResolutionResult Record(MatchState before, ResolutionResult result)
    {
        if (!result.Accepted) return result;

        // Count the accepted batch once, including committed resource steps
        // during a rule choice. Its origin and preview can predate those steps.
        Dictionary<string, GamePlayerStatsDto>? updated = null;
        foreach (var item in result.Events)
        {
            if (item.Kind is not ("CARD_PLAYED" or "BATTLEFIELD_CONQUERED" or "BATTLEFIELD_HELD" or "CARD_DRAWN")
                || item.Payload.GetValueOrDefault("playerId") is not string playerId
                || !result.State.Seats.ContainsKey(playerId))
                continue;

            updated ??= before.CurrentGameStats is { } stats ? new(stats, StringComparer.Ordinal) : new(StringComparer.Ordinal);
            var player = updated.GetValueOrDefault(playerId, EmptyStats);
            updated[playerId] = item.Kind switch
            {
                "CARD_PLAYED" => player with { CardsPlayed = player.CardsPlayed + 1 },
                "BATTLEFIELD_CONQUERED" => player with { BattlefieldsConquered = player.BattlefieldsConquered + 1 },
                "BATTLEFIELD_HELD" => player with { BattlefieldsHeld = player.BattlefieldsHeld + 1 },
                _ => player with { CardsDrawn = player.CardsDrawn + 1 }
            };
        }

        var counted = (IReadOnlyDictionary<string, GamePlayerStatsDto>?)updated ?? before.CurrentGameStats;
        var state = ReferenceEquals(counted, result.State.CurrentGameStats)
            ? result.State : result.State with { CurrentGameStats = counted };
        if (state.Status != MatchStatuses.Finished || before.Status == MatchStatuses.Finished)
            return ReferenceEquals(state, result.State) ? result : result with { State = state };

        var gameNumber = state.SeriesState?.Games[^1].GameNumber ?? 1;
        var players = new ReadOnlyDictionary<string, GamePlayerStatsDto>(ResolutionResult.SnapshotSeats(state)
            .ToDictionary(seat => seat.Key, seat => counted?.GetValueOrDefault(seat.Key) ?? EmptyStats, StringComparer.Ordinal));
        var turnCount = before.Status == MatchStatuses.Seating ? 0 : state.TurnNumber;
        var summaries = Array.AsReadOnly<GameSummaryDto>([.. before.GameSummaries ?? [], new(gameNumber, turnCount, players)]);
        var finished = state with { GameSummaries = summaries, UnitedOpening = null };
        var summaryView = ViewFor(finished);
        return result with
        {
            State = finished,
            Snapshots = result.Snapshots.ToDictionary(entry => entry.Key,
                entry => entry.Value with { GameSummaries = summaryView }, StringComparer.Ordinal)
        };
    }

    internal static IReadOnlyList<GameSummaryDto>? ViewFor(MatchState state)
    {
        // JSONB can reorder the saved player maps. Use seat order for every view.
        return state.GameSummaries?.Select(summary => summary with
        {
            Players = new ReadOnlyDictionary<string, GamePlayerStatsDto>(summary.Players
                .OrderBy(player => state.Seats.GetValueOrDefault(player.Key), StringComparer.Ordinal)
                .ThenBy(player => player.Key, StringComparer.Ordinal)
                .ToDictionary(player => player.Key, player => player.Value, StringComparer.Ordinal))
        }).ToArray();
    }

    internal static bool SnapshotMatches(SnapshotDto snapshot, MatchState authoritativeState)
        => snapshot.GameSummaries is null && authoritativeState.GameSummaries is null
            || MatchStateHasher.HashValue(snapshot.GameSummaries) == MatchStateHasher.HashValue(authoritativeState.GameSummaries);
}
