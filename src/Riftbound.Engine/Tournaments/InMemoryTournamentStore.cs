using System.Collections.Immutable;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed class InMemoryTournamentStore : ITournamentStore
{
    private readonly object gate = new();
    private readonly Dictionary<Guid, TournamentState> tournaments = [];

    public int RegisteringCount
    {
        get { lock (gate) return tournaments.Values.Count(t => t.Status == TournamentStatus.Registration); }
    }

    public ValueTask<TournamentState> CreateAsync(TournamentState state, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            tournaments.Add(state.Id, state);
            return ValueTask.FromResult(state);
        }
    }

    public ValueTask<TournamentState?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(tournaments.GetValueOrDefault(id));
        }
    }

    public ValueTask<IReadOnlyList<TournamentState>> ListAsync(TournamentStatus status, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IReadOnlyList<TournamentState>>(tournaments.Values
                .Where(state => state.Status == status).OrderByDescending(state => state.CreatedAt).ThenBy(state => state.Id).ToArray());
        }
    }

    public ValueTask<IReadOnlyList<TournamentSummaryDto>> ListSummariesAsync(TournamentStatus[] statuses,
        Guid? cursor, int limit, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IReadOnlyList<TournamentSummaryDto>>(tournaments.Values
                .Where(state => statuses.Contains(state.Status)).OrderByDescending(state => state.CreatedAt).ThenBy(state => state.Id)
                .SkipWhile(state => cursor is not null && state.Id != cursor).Take(limit).Select(state => state.Summary()).ToArray());
        }
    }

    public ValueTask<IReadOnlySet<string>> FindPendingPlayersAsync(string[] handles, CancellationToken cancellationToken)
    {
        var requested = handles.Select(PlayerIdentityService.NormalizeHandle).ToHashSet(StringComparer.Ordinal);
        var pending = new HashSet<string>(StringComparer.Ordinal);
        lock (gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var state in tournaments.Values)
            {
                if (state.Status != TournamentStatus.Running) continue;
                foreach (var entry in state.Entries)
                {
                    if (entry.WithdrawnAt is not null || !requested.Contains(entry.Handle)) continue;
                    if (state.Pairings.Any(pair => pair.Id.Round == state.CurrentRound && pair.Contains(entry.Id)
                        && pair.FirstEntryId is not null && pair.SecondEntryId is not null
                        && state.Results.All(result => result.PairingId != pair.Id)))
                        pending.Add(entry.Handle);
                }
            }
        }
        return ValueTask.FromResult<IReadOnlySet<string>>(pending);
    }

    public ValueTask<Guid?> FindActiveTournamentAsync(string handle, CancellationToken cancellationToken)
    {
        handle = PlayerIdentityService.NormalizeHandle(handle);
        lock (gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(tournaments.Values.SingleOrDefault(state => state.HasActiveEntry(handle))?.Id);
        }
    }

    public ValueTask<TournamentState> UpdateAsync(Guid id, Func<TournamentState, TournamentState> transition,
        CancellationToken cancellationToken, string? registeringHandle = null)
    {
        lock (gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var original = tournaments.GetValueOrDefault(id)
                ?? throw new TournamentException(TournamentError.NotFound, "找不到比赛。");
            var next = transition(original);
            if (ReferenceEquals(original, next)) return ValueTask.FromResult(original);
            if (registeringHandle is not null && tournaments.Values.Any(state => state.Id != id && state.HasActiveEntry(registeringHandle)))
                throw new TournamentException(TournamentError.AlreadyEnrolled, "你已报名另一场未结束的比赛。");

            var newRooms = next.Rooms.Select(room => room.RoomId).Except(original.Rooms.Select(room => room.RoomId)).ToHashSet();
            if (tournaments.Values.Any(state => state.Id != id && state.Rooms.Any(room => newRooms.Contains(room.RoomId))))
                throw new TournamentException(TournamentError.RoomAlreadyReserved, "该房号已由另一场比赛预留。");

            next = next with { Version = original.Version + 1 };
            tournaments[id] = next;
            return ValueTask.FromResult(next);
        }
    }

    public void RenameAccount(string oldHandle, string newHandle)
    {
        lock (gate)
        {
            foreach (var state in tournaments.Values.Where(state =>
                         state.Organizer == oldHandle || state.Entries.Any(entry => entry.Handle == oldHandle)).ToArray())
            {
                tournaments[state.Id] = state with
                {
                    Organizer = state.Organizer == oldHandle ? newHandle : state.Organizer,
                    Entries = state.Entries.Select(entry => entry.Handle == oldHandle
                        ? entry with { Handle = newHandle } : entry).ToImmutableArray()
                };
            }
        }
    }
}
