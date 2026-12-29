using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed record MatchResultPlayerRecord(
    string PlayerId,
    string Seat,
    int Score,
    bool Won,
    string? LegendCardNo = null,
    RatingChangeDto? RatingChange = null);

public sealed record MatchResultRecord(
    string RoomId,
    IReadOnlyList<MatchResultPlayerRecord> Players,
    string? WinnerPlayerId,
    DateTimeOffset FinishedAtUtc,
    string? Mode = null,
    string? FinishReason = null,
    string? RatingSuppressedReason = null,
    bool Voided = false,
    string? VoidReason = null,
    string? VoidedBy = null,
    DateTimeOffset? VoidedAtUtc = null)
{
    // Used only by the first result write. Public results contain no private deck lists.
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<string, MatchmakingDeckDto>? DecksBySeat { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool? TournamentGameCompleted { get; init; }

    // Scores in a single constructed game are battlefield points, even when they look like 2–1.
    [System.Text.Json.Serialization.JsonIgnore]
    public int? BestOf { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public InviteOptionsDto? Settings { get; init; }

    // Draft still uses sealed gameplay and the existing sealed result category.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool TwoPlayerDraft { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string? HistoryMode => TwoPlayerDraft ? PlayerHistoryQuery.Draft : Mode;
}

public static class MatchResultRecords
{
    private static readonly ConditionalWeakTable<IMatchResultStore, SemaphoreSlim> FinalWriteGates = new();

    public static bool IsFinishedResultRetry(ResolutionResult result) =>
        result is { Accepted: true, IsDuplicate: true, State.Status: MatchStatuses.Finished }
        && (result.State.SeriesState is not null || HasMatchOutcome(result.Events));

    private static bool HasMatchOutcome(IReadOnlyList<GameEvent> events) =>
        events.Any(gameEvent => gameEvent.Kind is "MATCH_WON" or "MATCH_DRAWN");

    // A saved result may have newer account handles than the replay state. Preserve
    // the saved attribution and ratings, and allow a retry to repair a missing write.
    // Return true if a seat changed names after the recovered frame was read.
    public static async ValueTask<bool> RecordFinishedRetryAsync(
        IMatchResultStore results, ResolutionResult result, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (await results.GetMatchResultAsync(result.State.RoomId, cancellationToken).ConfigureAwait(false) is { } saved)
            return saved.Players.Any(player => result.State.Seats.GetValueOrDefault(player.PlayerId) != player.Seat);
        // A cold non-rewind receipt has the final view but no outcome event. Only compare seats in this case.
        if (result.State.SeriesState is null && !HasMatchOutcome(result.Events)) return false;
        var finishedAt = result.Snapshots.Values.FirstOrDefault()?.Clock?.AsOfUtc ?? clock.GetUtcNow();
        await results.RecordFinalMatchResultAsync(FromFinishedState(result.State, finishedAt, result.Events), cancellationToken)
            .ConfigureAwait(false);
        return false;
    }

    public static async ValueTask RecordFinishedSeriesAsync(
        IMatchResultStore results, ResolutionResult result, CancellationToken cancellationToken)
    {
        // Restored duplicate receipts contain the current final state but no
        // events. The ledger remains authoritative when repairing a result
        // write interrupted by a store failure or a process restart.
        if (!result.Accepted || result.State.Status != MatchStatuses.Finished
            || RoomMatchSeries.Current(result.State) is not { Phase: MatchSeriesPhase.Finished })
            return;
        await results.RecordFinalMatchResultAsync(FromFinishedState(result.State, DateTimeOffset.UtcNow, result.Events),
            cancellationToken).ConfigureAwait(false);
    }

    public static async ValueTask RecordTournamentFinishAsync(IMatchResultStore results, ResolutionResult result,
        TimeProvider clock)
    {
        if (IsFinishedResultRetry(result))
            await RecordFinishedRetryAsync(results, result, clock, CancellationToken.None).ConfigureAwait(false);
        else if (result.Accepted && IsTournamentFinish(result.State, result.Events))
            await results.RecordFinalMatchResultAsync(FromFinishedState(result.State, clock.GetUtcNow(), result.Events),
                CancellationToken.None).ConfigureAwait(false);
    }

    // Compatibility for injected stores. Production stores implement atomic
    // admission in their own storage; adapters sharing one store serialize here.
    internal static async ValueTask RecordFinalWithGateAsync(
        IMatchResultStore results, MatchResultRecord record, CancellationToken cancellationToken)
    {
        var gate = FinalWriteGates.GetValue(results, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var existing = await results.GetMatchResultAsync(record.RoomId, cancellationToken).ConfigureAwait(false);
            if (existing is null)
                await results.RecordMatchResultAsync(record, cancellationToken).ConfigureAwait(false);
            else RequireSameFinalResult(existing, PreserveSavedPlayerNames(existing, record));
        }
        finally { gate.Release(); }
    }

    public static void RequireSameFinalResult(MatchResultRecord existing, MatchResultRecord record)
    {
        // Seat is the stable identity for one room. A player handle can change after
        // a match ends, while a retry still carries the handle from its saved receipt.
        if (existing.RoomId != record.RoomId || WinnerSeat(existing) != WinnerSeat(record)
            || existing.FinishReason != record.FinishReason
            || existing.TournamentGameCompleted is { } completed
                && record.TournamentGameCompleted is { } incoming && completed != incoming
            || FinalScores(existing).SequenceEqual(FinalScores(record)) is false)
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, "已保存的比赛战绩与最终比赛小分不一致。");
    }

    public static MatchResultRecord PreserveSavedPlayerNames(MatchResultRecord existing, MatchResultRecord record)
    {
        var namesBySeat = existing.Players.ToDictionary(player => player.Seat, player => player.PlayerId, StringComparer.Ordinal);
        if (record.Players.Any(player => !namesBySeat.ContainsKey(player.Seat))) return record;
        var incomingWinner = record.Players.FirstOrDefault(player => player.PlayerId == record.WinnerPlayerId);
        var winner = incomingWinner is null ? null : namesBySeat[incomingWinner.Seat];
        return record with
        {
            WinnerPlayerId = winner,
            Players = record.Players.Select(player => player with
            {
                PlayerId = namesBySeat[player.Seat],
                RatingChange = player.RatingChange is { } change
                    ? change with { PlayerId = namesBySeat[player.Seat] }
                    : null
            }).ToArray()
        };
    }

    private static string? WinnerSeat(MatchResultRecord result) =>
        result.WinnerPlayerId is null ? null : result.Players.FirstOrDefault(player => player.PlayerId == result.WinnerPlayerId)?.Seat;

    private static IEnumerable<(string Seat, int Score, bool Won)> FinalScores(MatchResultRecord result) =>
        result.Players.OrderBy(player => player.Seat, StringComparer.Ordinal)
            .Select(player => (player.Seat, player.Score, player.Won));

    public static void RequireRankedPlayers(MatchResultRecord result)
    {
        if (result.Players.Count != 2 || result.Players[0].PlayerId == result.Players[1].PlayerId
            || result.WinnerPlayerId is not null && !result.Players.Any(player => player.PlayerId == result.WinnerPlayerId))
            throw new ArgumentException("A ranked result requires two distinct players and a valid outcome.", nameof(result));
    }

    public static async ValueTask<MatchResultRecord> RecordRankedFinishAsync(
        IMatchResultStore results, ResolutionResult resolution, TimeProvider clock)
    {
        var finishedAt = resolution.Snapshots.Values.FirstOrDefault()?.Clock?.AsOfUtc ?? clock.GetUtcNow();
        // The command has committed. A departing caller must not cancel its settlement.
        await results.RecordFinalMatchResultAsync(FromFinishedState(resolution.State, finishedAt, resolution.Events), CancellationToken.None)
            .ConfigureAwait(false);
        return (await results.GetMatchResultAsync(resolution.State.RoomId, CancellationToken.None).ConfigureAwait(false))!;
    }

    // The end of the whole match. A game inside an unfinished series reports GAME_WON instead.
    public static bool IsMatchFinish(MatchState state, IReadOnlyList<GameEvent> events) =>
        state.Status == MatchStatuses.Finished && HasMatchOutcome(events);

    public static bool IsRankedFinish(MatchState state, IReadOnlyList<GameEvent> events) =>
        state.SessionOptions?.Mode == MatchModes.Ranked && IsMatchFinish(state, events);

    public static bool IsTournamentFinish(MatchState state, IReadOnlyList<GameEvent> events) =>
        state.SessionOptions?.Mode == MatchModes.Tournament && IsMatchFinish(state, events);

    public static MatchResultRecord FromFinishedState(MatchState state, DateTimeOffset finishedAtUtc,
        IReadOnlyList<GameEvent>? events = null)
    {
        if (state.Status != MatchStatuses.Finished)
            throw new InvalidOperationException("Cannot record a match result without a finished match.");
        var winner = state.WinnerPlayerId;
        var series = RoomMatchSeries.ViewFor(state);
        var players = state.Seats.Select(entry => new MatchResultPlayerRecord(entry.Key, entry.Value,
                series is not null ? series.Wins.GetValueOrDefault(entry.Key) : state.PlayerScores.GetValueOrDefault(entry.Key),
                string.Equals(entry.Key, winner, StringComparison.Ordinal),
                state.PlayerDecklists.GetValueOrDefault(entry.Key)?.LegendCardNo))
            .OrderBy(player => player.Seat == "P1" ? "0" : player.Seat == "P2" ? "1" : $"2:{player.Seat}", StringComparer.Ordinal)
            .ThenBy(player => player.PlayerId, StringComparer.Ordinal).ToArray();
        var mode = state.SessionOptions switch
        {
            { Mode: MatchModes.Tournament } => MatchModes.Tournament,
            { DeckFormat: OfficialDeckFormat.Sealed } => MatchModes.Sealed,
            { Mode: { } explicitMode } => explicitMode,
            _ => MatchModes.Friend
        };
        var reason = events?.FirstOrDefault(gameEvent => gameEvent.Kind is "MATCH_WON" or "MATCH_DRAWN")
            ?.Payload.GetValueOrDefault("reason") switch
        {
            string text => text,
            System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.String } json => json.GetString(),
            _ => null
        };
        var result = new MatchResultRecord(state.RoomId, players, winner, finishedAtUtc, mode,
            RankedFinishReasons.IsGameLoss(reason) || mode == MatchModes.Tournament
                && TournamentGameLossDecision.IsForfeitCode(reason) ? reason : null)
        {
            BestOf = series?.BestOf ?? 1,
            Settings = state.SessionOptions?.InviteSettings,
            TwoPlayerDraft = mode == MatchModes.Sealed && state.SessionOptions?.TwoPlayerDraftVersion is not null
        };
        if (mode == MatchModes.Tournament)
        {
            var gameCompleted = state.SeriesState is { } seriesState
                ? seriesState.Games.Any(game => game is { Completed: true, Skipped: false })
                : HasMatchOutcome(events ?? []) && !TournamentGameLossDecision.IsForfeitCode(reason)
                    && reason != "GAME_LOSS";
            return result with { TournamentGameCompleted = gameCompleted };
        }
        if (mode is not (MatchModes.Quick or MatchModes.Ranked) || state.SeriesState is not null)
            return result;

        // Sideboards stay in the queued lists. Key by seat so a later rename does not change attribution.
        var decks = new Dictionary<string, MatchmakingDeckDto>(StringComparer.Ordinal);
        foreach (var player in players)
        {
            if (!state.PlayerDecklists.TryGetValue(player.PlayerId, out var deck)) continue;
            var sideboard = state.SessionOptions?.MatchmakingDecks?.GetValueOrDefault(player.PlayerId)?.Sideboard
                ?? state.CityOpening?.Sideboards.GetValueOrDefault(player.PlayerId);
            decks.Add(player.Seat, new(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck, deck.RuneDeck,
                deck.Battlefields, deck.AdditionalLegendCardNos, sideboard));
        }
        return decks.Count == 0 ? result : result with { DecksBySeat = decks };
    }
}

public sealed record PlayerMatchStatsRecord(
    string PlayerId,
    int TotalMatches,
    int Wins,
    int Losses,
    double WinRate);

public sealed record PlayerLeaderboardEntryRecord(
    string PlayerId,
    int TotalMatches,
    int Wins,
    int Losses,
    double WinRate);

public interface IMatchResultStore
{
    ValueTask RecordMatchResultAsync(MatchResultRecord result, CancellationToken cancellationToken);

    // First final result wins. Equal retries preserve it; conflicting retries fail.
    ValueTask RecordFinalMatchResultAsync(MatchResultRecord result, CancellationToken cancellationToken) =>
        MatchResultRecords.RecordFinalWithGateAsync(this, result, cancellationToken);

    ValueTask<MatchResultRecord?> GetMatchResultAsync(string roomId, CancellationToken cancellationToken);

    ValueTask<PlayerMatchStatsRecord> GetPlayerMatchStatsAsync(string playerId, CancellationToken cancellationToken);

    async ValueTask<int> CountCompletedMatchesAsync(string playerId, CancellationToken cancellationToken) =>
        (await GetPlayerMatchStatsAsync(playerId, cancellationToken).ConfigureAwait(false)).TotalMatches;

    ValueTask<IReadOnlyList<PlayerLeaderboardEntryRecord>> ListLeaderboardAsync(
        int limit,
        CancellationToken cancellationToken);

    ValueTask<IReadOnlyList<PlayerLegendDto>> ListPlayerLegendsAsync(string playerId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    ValueTask<IReadOnlyList<MatchResultRecord>> ListMatchResultsForPlayerAsync(
        string playerId,
        int limit,
        CancellationToken cancellationToken);

    ValueTask RenamePlayerAsync(string oldPlayerId, string newPlayerId, CancellationToken cancellationToken) => ValueTask.CompletedTask;

    ValueTask<bool> VoidMatchAsync(string roomId, string reason, string actor, CancellationToken cancellationToken) =>
        ValueTask.FromResult(false);
}

public sealed partial class InMemoryMatchResultStore : IMatchResultStore, ILadderStore, ILegendStatsStore
{
    private readonly ConcurrentDictionary<string, MatchResultRecord> resultsByRoom = new(StringComparer.Ordinal);

    public async ValueTask RecordFinalMatchResultAsync(MatchResultRecord result, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalized = NormalizeResult(result);
        var usage = await DeckPlazaRules.CountedDecksAsync(normalized, cancellationToken).ConfigureAwait(false);
        lock (ladderGate)
        {
            if (resultsByRoom.TryGetValue(normalized.RoomId, out var existing))
                MatchResultRecords.RequireSameFinalResult(existing, MatchResultRecords.PreserveSavedPlayerNames(existing, normalized));
            else
            {
                var saved = normalized with { DecksBySeat = null };
                SaveResult(saved.Mode == MatchModes.Ranked ? SettleRanked(saved) : saved);
                AddDeckUsage(usage);
            }
        }
    }

    public ValueTask RecordMatchResultAsync(MatchResultRecord result, CancellationToken cancellationToken)
    {
        if (result.Mode == MatchModes.Ranked || result.DecksBySeat is not null && result.Mode == MatchModes.Quick)
            return RecordFinalMatchResultAsync(result, cancellationToken);
        var normalized = NormalizeResult(result);
        lock (ladderGate)
        {
            if (resultsByRoom.TryGetValue(normalized.RoomId, out var existing))
            {
                normalized = MatchResultRecords.PreserveSavedPlayerNames(existing, normalized);
                if (existing.Mode == MatchModes.Ranked)
                    MatchResultRecords.RequireSameFinalResult(existing, normalized);
            }
            SaveResult(normalized);
        }
        return ValueTask.CompletedTask;
    }

    private MatchResultRecord[] PlayerResults(string playerId)
    {
        lock (ladderGate)
            return roomsByPlayer.TryGetValue(playerId, out var rooms)
                ? rooms.Select(room => resultsByRoom[room]).ToArray() : [];
    }

    public ValueTask<IReadOnlyList<PlayerLegendDto>> ListPlayerLegendsAsync(string playerId, CancellationToken cancellationToken)
    {
        var normalized = NormalizeRequired(playerId, nameof(playerId));
        var entries = PlayerResults(normalized).Where(result => !result.Voided)
            .SelectMany(result => result.Players)
            .Where(player => player.PlayerId == normalized && !string.IsNullOrWhiteSpace(player.LegendCardNo))
            .GroupBy(player => player.LegendCardNo!, StringComparer.Ordinal)
            .Select(group => new PlayerLegendDto(group.Key, group.Count(), group.Count(player => player.Won),
                (double)group.Count(player => player.Won) / group.Count()))
            .OrderByDescending(entry => entry.Matches).ThenBy(entry => entry.LegendCardNo, StringComparer.Ordinal)
            .ToArray();
        return ValueTask.FromResult<IReadOnlyList<PlayerLegendDto>>(entries);
    }

    public ValueTask<MatchResultRecord?> GetMatchResultAsync(string roomId, CancellationToken cancellationToken)
    {
        return ValueTask.FromResult(resultsByRoom.TryGetValue(NormalizeRequired(roomId, nameof(roomId)), out var result)
            ? result
            : null);
    }

    public ValueTask<PlayerMatchStatsRecord> GetPlayerMatchStatsAsync(
        string playerId,
        CancellationToken cancellationToken)
    {
        var normalizedPlayerId = NormalizeRequired(playerId, nameof(playerId));
        var playerResults = PlayerResults(normalizedPlayerId).Where(result => !result.Voided)
            .SelectMany(result => result.Players)
            .Where(player => string.Equals(player.PlayerId, normalizedPlayerId, StringComparison.Ordinal))
            .ToArray();
        var totalMatches = playerResults.Length;
        var wins = playerResults.Count(player => player.Won);
        var losses = totalMatches - wins;
        return ValueTask.FromResult(new PlayerMatchStatsRecord(
            normalizedPlayerId,
            totalMatches,
            wins,
            losses,
            totalMatches == 0 ? 0 : (double)wins / totalMatches));
    }

    public ValueTask<int> CountCompletedMatchesAsync(string playerId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var handle = NormalizeRequired(playerId, nameof(playerId));
        return ValueTask.FromResult(resultsByRoom.Values.Count(result => !result.Voided
            && (result.Mode != MatchModes.Tournament
                || (result.TournamentGameCompleted ?? !TournamentGameLossDecision.IsForfeitCode(result.FinishReason)))
            && result.Players.Any(player => player.PlayerId == handle)));
    }

    public ValueTask<IReadOnlyList<PlayerLeaderboardEntryRecord>> ListLeaderboardAsync(
        int limit,
        CancellationToken cancellationToken)
    {
        var safeLimit = Math.Clamp(limit, 1, 100);
        var entries = resultsByRoom.Values.Where(result => !result.Voided)
            .SelectMany(result => result.Players)
            .GroupBy(player => player.PlayerId, StringComparer.Ordinal)
            .Select(group =>
            {
                var totalMatches = group.Count();
                var wins = group.Count(player => player.Won);
                var losses = totalMatches - wins;
                return new PlayerLeaderboardEntryRecord(
                    group.Key,
                    totalMatches,
                    wins,
                    losses,
                    totalMatches == 0 ? 0 : (double)wins / totalMatches);
            })
            .OrderByDescending(entry => entry.Wins)
            .ThenByDescending(entry => entry.WinRate)
            .ThenByDescending(entry => entry.TotalMatches)
            .ThenBy(entry => entry.PlayerId, StringComparer.Ordinal)
            .Take(safeLimit)
            .ToArray();
        return ValueTask.FromResult<IReadOnlyList<PlayerLeaderboardEntryRecord>>(entries);
    }

    public ValueTask<IReadOnlyList<MatchResultRecord>> ListMatchResultsForPlayerAsync(
        string playerId,
        int limit,
        CancellationToken cancellationToken)
    {
        var normalizedPlayerId = NormalizeRequired(playerId, nameof(playerId));
        var safeLimit = Math.Clamp(limit, 1, 100);
        var results = PlayerResults(normalizedPlayerId)
            .OrderByDescending(result => result.FinishedAtUtc)
            .ThenBy(result => result.RoomId, StringComparer.Ordinal)
            .Take(safeLimit)
            .ToArray();
        return ValueTask.FromResult<IReadOnlyList<MatchResultRecord>>(results);
    }

    public ValueTask RenamePlayerAsync(string oldPlayerId, string newPlayerId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (ladderGate)
        {
            foreach (var pair in resultsByRoom.ToArray())
            {
                var result = pair.Value;
                if (!result.Players.Any(player => player.PlayerId == oldPlayerId)) continue;
                var updated = result with
                {
                    WinnerPlayerId = result.WinnerPlayerId == oldPlayerId ? newPlayerId : result.WinnerPlayerId,
                    Players = result.Players.Select(player => player.PlayerId == oldPlayerId
                        ? player with
                        {
                            PlayerId = newPlayerId,
                            RatingChange = player.RatingChange is { } change ? change with { PlayerId = newPlayerId } : null
                        }
                        : player).ToArray()
                };
                SaveResult(updated);
            }
            foreach (var pair in standings.Where(pair => pair.Key.PlayerId == oldPlayerId).ToArray())
            {
                standings.Remove(pair.Key);
                standings[(pair.Key.Season, newPlayerId)] = pair.Value with { PlayerId = newPlayerId };
            }
            if (avatars.Remove(oldPlayerId, out var cardNo)) avatars[newPlayerId] = cardNo;
            RenamePublications(oldPlayerId, newPlayerId);
            Interlocked.Increment(ref pairingRevision);
        }
        return ValueTask.CompletedTask;
    }

    private long pairingRevision;
    public long PairingRevision => Volatile.Read(ref pairingRevision);

    public ValueTask<bool> VoidMatchAsync(string roomId, string reason, string actor, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (ladderGate)
        {
            roomId = NormalizeRequired(roomId, nameof(roomId));
            if (!resultsByRoom.TryGetValue(roomId, out var result) || result.Mode != MatchModes.Ranked)
                return ValueTask.FromResult(false);
            if (result.Voided) return ValueTask.FromResult(true);
            foreach (var player in result.Players)
            {
                if (player.RatingChange is not { } change) continue;
                var season = change.Season;
                var standing = FindStanding(season, player.PlayerId);
                standings[(season, player.PlayerId)] = standing with
                {
                    Rating = standing.Rating - change.Delta,
                    Games = Math.Max(0, standing.Games - 1),
                    Wins = Math.Max(0, standing.Wins - (player.Won ? 1 : 0)),
                    Losses = Math.Max(0, standing.Losses - (result.WinnerPlayerId is not null && !player.Won ? 1 : 0))
                };
            }
            resultsByRoom[roomId] = result with
            {
                Voided = true,
                VoidReason = reason,
                VoidedBy = actor,
                VoidedAtUtc = DateTimeOffset.UtcNow,
                RatingSuppressedReason = "MATCH_VOIDED",
            };
            Interlocked.Increment(ref pairingRevision);
            return ValueTask.FromResult(true);
        }
    }

    private static MatchResultRecord NormalizeResult(MatchResultRecord result)
    {
        var roomId = NormalizeRequired(result.RoomId, nameof(result.RoomId));
        var winnerPlayerId = result.WinnerPlayerId?.Trim();
        var players = result.Players
            .Select(player => player with
            {
                PlayerId = NormalizeRequired(player.PlayerId, nameof(player.PlayerId)),
                Seat = NormalizeRequired(player.Seat, nameof(player.Seat)),
                Score = Math.Max(0, player.Score)
            })
            .GroupBy(player => player.PlayerId, StringComparer.Ordinal)
            .Select(group => group.Last())
            .OrderBy(player => SeatSortKey(player.Seat), StringComparer.Ordinal)
            .ThenBy(player => player.PlayerId, StringComparer.Ordinal)
            .ToArray();
        if (winnerPlayerId is not null && !players.Any(player => player.PlayerId == winnerPlayerId))
        {
            throw new ArgumentException("Match result winner must be one of the recorded players.", nameof(result));
        }

        return result with
        {
            RoomId = roomId,
            Players = players,
            WinnerPlayerId = winnerPlayerId,
            FinishedAtUtc = result.FinishedAtUtc == default ? DateTimeOffset.UtcNow : result.FinishedAtUtc.ToUniversalTime()
        };
    }

    private static string NormalizeRequired(string? value, string name)
    {
        var normalized = (value ?? string.Empty).Trim();
        if (normalized.Length == 0)
        {
            throw new ArgumentException($"{name} is required.", name);
        }

        return normalized;
    }

    private static string SeatSortKey(string seat)
    {
        return string.Equals(seat, "P1", StringComparison.Ordinal)
            ? "0"
            : string.Equals(seat, "P2", StringComparison.Ordinal)
                ? "1"
                : $"2:{seat}";
    }
}
