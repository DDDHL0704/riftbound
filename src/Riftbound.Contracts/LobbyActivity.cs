using System.Text.Json.Serialization;

namespace Riftbound.Contracts;

public sealed record LobbyQueueDto(int Queued, int Playing);
public sealed record LobbyRoomsDto(int Waiting, int Playing);
public sealed record LobbyPracticeDto(int Playing);
public sealed record LobbyModesDto(LobbyQueueDto Ranked, LobbyQueueDto Quick,
    LobbyRoomsDto Friend, LobbyRoomsDto Sealed, LobbyPracticeDto Practice);
public sealed record LobbyTournamentDto(int Registering);
public sealed record LobbyStatsDto(LobbyModesDto Modes, LobbyTournamentDto Tournament, DateTime UpdatedAt);

public sealed record LobbyPlayerDto(string Handle, int Score)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? GameWins { get; init; }
}

public sealed record LobbyMatchDto(string RoomId, string Mode, IReadOnlyList<LobbyPlayerDto> Players,
    int Turn, DateTime? StartedAt)
{
    public bool AllowSpectators { get; init; } = true;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? DraftSets { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DraftPackCount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TwoPlayerDraft => DraftPackCount.HasValue;
}
public sealed record LobbyMatchesDto(IReadOnlyList<LobbyMatchDto> Matches, DateTime UpdatedAt);

public sealed record RoomListQueryDto(string? Mode = null, bool? TwoPlayerDraft = null, string? Status = null,
    int Limit = 30, string? Cursor = null);

public sealed record RoomListDto(IReadOnlyList<RoomPreviewDto> Matches, DateTime UpdatedAt, string? NextCursor);

public sealed record RoomPlayerDto(string Handle, string Seat, int? Score,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? GameWins);
