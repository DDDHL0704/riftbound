using System.Text.Json.Serialization;

namespace Riftbound.Contracts;

public sealed record TournamentCreateRequest(string Title, string Format, string GameFormat, int Capacity,
    bool AllowSpectators = true);

public sealed record TournamentSummaryDto(Guid Id, string Title, string Organizer, string Format,
    string GameFormat, string Status, int Capacity, int Entrants,
    int CurrentRound, int TotalRounds, DateTimeOffset CreatedAt, DateTimeOffset? FinishedAt, long Version,
    bool AllowSpectators = true);

public sealed record TournamentListDto(IReadOnlyList<TournamentSummaryDto> Tournaments, Guid? NextCursor)
{
    public bool HasMore => NextCursor is not null;
}

public sealed record TournamentPairingDto(int Round, int Table, string? FirstPlayer, string? SecondPlayer,
    string? RoomId, DateTimeOffset? ArrivalDeadline, DateTimeOffset? PreparationDeadline,
    bool FirstEntered, bool SecondEntered,
    string? Outcome, string? Winner, string? Reason, int FirstPoints, int SecondPoints,
    int FirstGameWins, int SecondGameWins, int DrawnGames, bool CanSpectate = false);

public sealed record TournamentStandingDto(Guid EntryId, string Player, int Place, int Points,
    decimal OpponentsMatchWinRate, decimal GameWinRate, decimal OpponentsGameWinRate);

public sealed record TournamentMatchTargetDto(Guid TournamentId, int Round, int Table, int Attempt,
    string RoomId, string? Opponent, DateTimeOffset? ArrivalDeadline, DateTimeOffset? PreparationDeadline)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? DisconnectDeadline { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? HasStarted { get; init; }
}

public sealed record TournamentDetailDto(TournamentSummaryDto Tournament, IReadOnlyList<TournamentPairingDto> Pairings,
    IReadOnlyList<TournamentStandingDto> Standings, bool IsOrganizer, bool IsRegistered, bool CanStart, bool CanCancel,
    TournamentMatchTargetDto? MyMatch, IReadOnlyList<string> Entrants);

public sealed record TournamentUpdatedDto(TournamentSummaryDto Tournament);

public sealed record TournamentMatchReadyDto(Guid TournamentId, int Round, int Table, int Attempt, string RoomId,
    string Opponent, DateTimeOffset ArrivalDeadline);

public sealed record TournamentMatchTargetRequest(Guid TournamentId, int Round, int Table, int Attempt, string RoomId);
