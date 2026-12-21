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
    int Turn, DateTime? StartedAt);
public sealed record LobbyMatchesDto(IReadOnlyList<LobbyMatchDto> Matches, DateTime UpdatedAt);
