using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public enum TournamentFormat { Swiss, SingleElimination }
public enum TournamentGameFormat { Constructed, ConstructedBestOfThree, Sealed }
public enum TournamentStatus { Registration, Running, Finished, Cancelled }
public enum TournamentOutcome { Win, Draw, DoubleLoss, Bye, Vacant, Interrupted }
public enum TournamentResultReason { Played, NoShow, Withdrawal, Disconnect, Bye, Vacant, RecoveryIncompatible }
public enum TournamentError
{
    NotFound, InvalidInput, NotOrganizer, RegistrationClosed, Full, AlreadyEnrolled, TooFewPlayers,
    InvalidRound, ConflictingResult, RoomAlreadyReserved
}

public sealed class TournamentException(TournamentError code, string message) : InvalidOperationException(message)
{
    public TournamentError Code { get; } = code;
}

public sealed record TournamentSettings(
    string Title, TournamentFormat Format, TournamentGameFormat GameFormat, int Capacity, string? SealedSetCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? AllowSpectators = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? SealedConfigurationVersion = null);

// Server-side records. Deck and pool contents belong only in the entrant's private view.
public sealed record TournamentEntry(
    Guid Id, string Handle, DateTimeOffset RegisteredAt, DeckDto? Deck,
    DateTimeOffset? WithdrawnAt = null, int? Seed = null, int? FinalPlace = null, SealedPoolGeneration? Pool = null);

public readonly record struct TournamentPairingId(int Round, int Table);

public sealed record TournamentRound(int Number, DateTimeOffset CreatedAt, DateTimeOffset? FinishedAt = null);

public sealed record TournamentPairing(TournamentPairingId Id, Guid? FirstEntryId, Guid? SecondEntryId)
{
    public bool Contains(Guid entryId) => FirstEntryId == entryId || SecondEntryId == entryId;
}

public sealed record TournamentRoom(
    TournamentPairingId PairingId, int Attempt, string RoomId, DateTimeOffset? OpenedAt = null,
    DateTimeOffset? FirstEnteredAt = null, DateTimeOffset? SecondEnteredAt = null,
    DateTimeOffset? ArrivalDeadline = null, DateTimeOffset? PreparationDeadline = null,
    DateTimeOffset? FirstDisconnectDeadline = null, DateTimeOffset? SecondDisconnectDeadline = null,
    int PreparationGameNumber = 1);

public sealed record TournamentDecision(
    TournamentOutcome Outcome, Guid? WinnerEntryId, TournamentResultReason Reason = TournamentResultReason.Played,
    int FirstGameWins = 0, int SecondGameWins = 0, int DrawnGames = 0, string? RoomId = null, long? EventSequence = null);

public sealed record TournamentResult(
    TournamentPairingId PairingId, TournamentDecision Decision, int FirstPoints, int SecondPoints, DateTimeOffset RecordedAt);

public sealed record TournamentStanding(
    Guid EntryId, int Place, int Points, decimal OpponentsMatchWinRate, decimal GameWinRate, decimal OpponentsGameWinRate);

public sealed record TournamentState(
    Guid Id, string Organizer, TournamentSettings Settings, DateTimeOffset CreatedAt, TournamentStatus Status,
    long Version, long? Seed, int TotalRounds, DateTimeOffset? FinishedAt,
    ImmutableArray<TournamentEntry> Entries, ImmutableArray<TournamentRound> Rounds,
    ImmutableArray<TournamentPairing> Pairings, ImmutableArray<TournamentRoom> Rooms, ImmutableArray<TournamentResult> Results)
{
    public int CurrentRound => Rounds.IsEmpty ? 0 : Rounds[^1].Number;

    public bool IsActive => Status is TournamentStatus.Registration or TournamentStatus.Running;

    public TournamentSummaryDto Summary() =>
        new(Id, Settings.Title, Organizer, Settings.Format.ToString(), Settings.GameFormat.ToString(), Status.ToString(),
            Settings.Capacity, Entries.Count(entry => entry.WithdrawnAt is null), CurrentRound, TotalRounds,
            CreatedAt, FinishedAt, Version, Settings.AllowSpectators ?? true);

    public bool HasActiveEntry(string handle) => IsActive
        && Entries.Any(entry => entry.Handle == handle && entry.WithdrawnAt is null);
}

public interface ITournamentStore
{
    int RegisteringCount { get; }
    ValueTask<TournamentState> CreateAsync(TournamentState state, CancellationToken cancellationToken);
    ValueTask<TournamentState?> FindAsync(Guid id, CancellationToken cancellationToken);
    ValueTask<IReadOnlyList<TournamentState>> ListAsync(TournamentStatus status, CancellationToken cancellationToken);
    // Include the cursor itself to distinguish a stale cursor from the end of a valid list.
    ValueTask<IReadOnlyList<TournamentSummaryDto>> ListSummariesAsync(TournamentStatus[] statuses, Guid? cursor,
        int limit, CancellationToken cancellationToken);
    ValueTask<IReadOnlySet<string>> FindPendingPlayersAsync(string[] handles, CancellationToken cancellationToken);
    ValueTask<Guid?> FindActiveTournamentAsync(string handle, CancellationToken cancellationToken);

    // Runs under the tournament's write lock. Registration also acquires the account lock first.
    ValueTask<TournamentState> UpdateAsync(Guid id, Func<TournamentState, TournamentState> transition,
        CancellationToken cancellationToken, string? registeringHandle = null);
}
