namespace Riftbound.Engine;

public sealed record TournamentRoomProgress(Guid? TournamentId, string Status, long EventSequence, int GameNumber,
    IReadOnlyList<string> ReadyPlayers, IReadOnlyList<string> Players, int FirstWins, int SecondWins, int Draws);
