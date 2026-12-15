namespace Riftbound.Engine;

public sealed record TournamentRoomProgress(Guid? TournamentId, string Status, long EventSequence, int GameNumber,
    IReadOnlyList<string> Players, IReadOnlyList<string> PendingPreparationPlayers,
    DateTimeOffset? PreparationStartedAt, int FirstWins, int SecondWins, int Draws);
