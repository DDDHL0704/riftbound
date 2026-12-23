using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class MatchSession
{
    internal async ValueTask RestoreRoomMetadataAsync(CancellationToken token)
    {
        var metadata = await playerStore.ReadRoomMetadataAsync(RoomId, token).ConfigureAwait(false);
        PasswordLock = metadata.Lock?.Password;
        if (metadata.CreatedAt is { } created) CreatedAtUtc = created;
    }

    internal bool ReservedSeats => IsReserved(options);
    public Guid? TournamentId => options.TournamentId;

    public bool HasStartedGame
    {
        get
        {
            var current = Volatile.Read(ref state);
            // A skipped game can advance a series without either player having started play.
            return current.Status == MatchStatuses.InProgress
                || current.SeriesState?.Games.Any(game => game.Started) == true;
        }
    }

    private static bool IsReserved(MatchSessionOptions rules) =>
        rules.PrivatePlayerIds is not null || rules.SealedPoolOverridesByPlayer is not null;

    public bool CanJoinFromLobby(string viewer) =>
        CanJoinFromLobby(Volatile.Read(ref state), options, viewer);

    internal static bool CanJoinFromLobby(MatchState current, MatchSessionOptions rules, string viewer) =>
        rules.EffectiveMode is MatchModes.Friend or MatchModes.Sealed
        && current.Status == MatchStatuses.Seating && current.Seats.Count == 1 && !current.Seats.ContainsKey(viewer)
        && rules.PrivatePlayerIds?.Contains(viewer, StringComparer.Ordinal) != false
        && rules.SealedPoolOverridesByPlayer?.ContainsKey(viewer) != false;

    public LobbyMatchDto? LobbyMatch()
    {
        ReadLobbyRoom(out var playing);
        return playing;
    }

    // Both lobby feeds see one committed position, including at the boundary between games.
    public RoomPreviewDto? ReadLobbyRoom(out LobbyMatchDto? playing)
    {
        MatchState current;
        DateTimeOffset? started;
        lock (seatGate)
        {
            current = state;
            started = gameStartedAt;
        }

        var row = DescribeRoom(current, options, CreatedAtUtc, HasPassword);
        playing = row?.Turn is { } turn
            ? new LobbyMatchDto(RoomId, Mode, row.Players.Select(p =>
                new LobbyPlayerDto(p.Handle, p.Score!.Value) { GameWins = p.GameWins }).ToArray(), turn, started?.UtcDateTime)
                { DraftPackCount = row.DraftPackCount, DraftSets = row.DraftSets, AllowSpectators = row.AllowSpectators }
            : null;
        return row;
    }

    internal static RoomPreviewDto? DescribeRoom(MatchState current, MatchSessionOptions rules,
        DateTimeOffset? createdAt, bool hasPassword)
    {
        if (rules.EffectiveMode is not (MatchModes.Friend or MatchModes.Sealed)
            || current.Status is not (MatchStatuses.Seating or MatchStatuses.InProgress)
            || current.Seats.Count is not (1 or 2)) return null;

        var waiting = current.Seats.Count == 1;
        var board = current.Status == MatchStatuses.InProgress ? CoreRuleEngine.VisibleRuleChoiceState(current, null) : null;
        var series = RoomMatchSeries.Current(current);
        var players = ResolutionResult.SnapshotSeats(current).Select(seat => new RoomPlayerDto(
            seat.Key, seat.Value, board?.PlayerScores.GetValueOrDefault(seat.Key),
            rules.MatchBestOf == 3 ? series?.Wins.GetValueOrDefault(seat.Key) ?? 0 : null)).ToArray();
        var format = rules.EffectiveMode == MatchModes.Sealed ? MatchFormats.Sealed : MatchFormats.Constructed;
        return new(current.RoomId, format, 2 - players.Length)
        {
            Status = waiting ? PublicMatchStatuses.Waiting : PublicMatchStatuses.Playing,
            Phase = waiting ? "waiting" : board is not null ? "playing"
                : series?.GameNumber > 1 ? "betweenGames" : "preparing",
            Mode = rules.EffectiveMode, BestOf = rules.MatchBestOf, OpeningRule = CityOpeningRules.Rule(current),
            SetCode = rules.SealedSetCode, SealedPacks = rules.SealedPacks, DraftPackCount = rules.DraftPackCount, DraftSets = rules.DraftSets,
            HostPlayerId = players[0].Handle, Players = players, SeatPolicy = IsReserved(rules) ? "reserved" : "open",
            GameNumber = waiting ? null : series?.GameNumber ?? 1, Turn = board?.TurnNumber,
            CreatedAt = createdAt, HasPassword = hasPassword, AllowSpectators = rules.EffectiveAllowSpectators
        };
    }
}
