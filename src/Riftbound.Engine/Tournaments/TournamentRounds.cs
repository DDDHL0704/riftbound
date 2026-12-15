using System.Collections.Immutable;
using System.Numerics;

namespace Riftbound.Engine;

internal static class TournamentRounds
{
    internal static TournamentState Start(TournamentState state, long seed, DateTimeOffset now)
    {
        if (state.Status != TournamentStatus.Registration) return state;
        var active = state.Entries.Where(entry => entry.WithdrawnAt is null).ToArray();
        if (active.Length < 4)
            throw new TournamentException(TournamentError.TooFewPlayers, "至少四人报名才能开赛。");

        var assigned = TournamentPairingRules.SeedEntries(active, seed).ToDictionary(entry => entry.Id);
        state = state with
        {
            Status = TournamentStatus.Running,
            Seed = seed,
            TotalRounds = BitOperations.Log2((uint)(active.Length - 1)) + 1,
            Entries = state.Entries.Select(entry => assigned.GetValueOrDefault(entry.Id, entry)).ToImmutableArray()
        };
        return Advance(AddRound(state, 1, now), now);
    }

    internal static TournamentState Record(TournamentState state, TournamentPairingId id, TournamentDecision decision, DateTimeOffset now)
    {
        var previous = state.Results.SingleOrDefault(result => result.PairingId == id);
        if (previous is not null)
        {
            if (previous.Decision != decision)
                throw new TournamentException(TournamentError.ConflictingResult, "该对阵已有不同的结算结果。");
            return state;
        }

        var pairing = RequireOpenPairing(state, id);
        ValidateDecision(state, pairing, decision);
        var result = Score(pairing, decision, now);
        if (decision.Outcome == TournamentOutcome.DoubleLoss || decision.Reason == TournamentResultReason.Withdrawal)
        {
            var dropped = state.Entries.Select(entry => pairing.Contains(entry.Id)
                && entry.Id != decision.WinnerEntryId && entry.WithdrawnAt is null
                ? entry with { WithdrawnAt = now } : entry);
            state = state with { Entries = dropped.ToImmutableArray() };
        }
        return Advance(state with { Results = state.Results.Add(result).OrderBy(item => item.PairingId.Round)
            .ThenBy(item => item.PairingId.Table).ToImmutableArray() }, now);
    }

    internal static TournamentPairing RequireOpenPairing(TournamentState state, TournamentPairingId id)
    {
        if (state.Status != TournamentStatus.Running || id.Round != state.CurrentRound
            || state.Results.Any(result => result.PairingId == id)
            || state.Pairings.SingleOrDefault(pairing => pairing.Id == id) is not { } pairing)
            throw new TournamentException(TournamentError.InvalidRound, "该对阵不在当前待完成的轮次。");
        return pairing;
    }

    private static void ValidateDecision(TournamentState state, TournamentPairing pairing, TournamentDecision decision)
    {
        var valid = decision.Outcome switch
        {
            TournamentOutcome.Win => decision.WinnerEntryId is { } winner && pairing.Contains(winner)
                && decision.Reason is TournamentResultReason.Played or TournamentResultReason.NoShow
                    or TournamentResultReason.Withdrawal or TournamentResultReason.Disconnect,
            TournamentOutcome.Draw => decision.WinnerEntryId is null && decision.Reason == TournamentResultReason.Played
                && decision.FirstGameWins == decision.SecondGameWins
                && state.Settings.Format == TournamentFormat.Swiss,
            TournamentOutcome.DoubleLoss => decision.WinnerEntryId is null
                && decision.Reason is TournamentResultReason.NoShow or TournamentResultReason.Disconnect,
            TournamentOutcome.Interrupted => decision.WinnerEntryId is null
                && decision.Reason == TournamentResultReason.RecoveryIncompatible,
            _ => false
        };
        if (!valid || pairing.FirstEntryId is null || pairing.SecondEntryId is null
            || decision.FirstGameWins < 0 || decision.SecondGameWins < 0 || decision.DrawnGames < 0
            || (decision.RoomId is null) != (decision.EventSequence is null) || decision.EventSequence < 0
            || decision.RoomId is { } roomId && !state.Rooms.Any(room => room.PairingId == pairing.Id && room.RoomId == roomId))
            throw new TournamentException(TournamentError.InvalidInput, "对阵结算信息无效。");
        if (decision is { Outcome: TournamentOutcome.Win, Reason: TournamentResultReason.Played })
        {
            var winnerScore = decision.WinnerEntryId == pairing.FirstEntryId ? decision.FirstGameWins : decision.SecondGameWins;
            var loserScore = decision.WinnerEntryId == pairing.FirstEntryId ? decision.SecondGameWins : decision.FirstGameWins;
            if (winnerScore <= loserScore)
                throw new TournamentException(TournamentError.InvalidInput, "已打完的对局比分与胜者不符。");
        }
    }

    private static TournamentState Advance(TournamentState state, DateTimeOffset now)
    {
        while (state.Pairings.Count(pairing => pairing.Id.Round == state.CurrentRound)
            == state.Results.Count(result => result.PairingId.Round == state.CurrentRound))
        {
            var current = state.Rounds[^1] with { FinishedAt = now };
            state = state with { Rounds = state.Rounds.SetItem(state.Rounds.Length - 1, current) };
            if (state.CurrentRound == state.TotalRounds)
            {
                var standings = TournamentService.Standings(state).ToDictionary(standing => standing.EntryId);
                return state with
                {
                    Status = TournamentStatus.Finished,
                    FinishedAt = now,
                    Entries = state.Entries.Select(entry => entry with
                        { FinalPlace = standings.GetValueOrDefault(entry.Id)?.Place }).ToImmutableArray()
                };
            }
            state = AddRound(state, state.CurrentRound + 1, now);
        }
        return state;
    }

    private static TournamentState AddRound(TournamentState state, int round, DateTimeOffset now)
    {
        var pairings = TournamentPairingRules.Next(state, round);
        var automatic = pairings.Where(pairing => pairing.FirstEntryId is null || pairing.SecondEntryId is null)
            .Select(pairing =>
            {
                var recipient = pairing.FirstEntryId ?? pairing.SecondEntryId;
                var decision = recipient is null
                    ? new TournamentDecision(TournamentOutcome.Vacant, null, TournamentResultReason.Vacant)
                    : new TournamentDecision(TournamentOutcome.Bye, recipient, TournamentResultReason.Bye);
                return Score(pairing, decision, now);
            });
        return state with
        {
            Rounds = state.Rounds.Add(new(round, now)),
            Pairings = state.Pairings.AddRange(pairings),
            Results = state.Results.AddRange(automatic)
        };
    }

    private static TournamentResult Score(TournamentPairing pairing, TournamentDecision decision, DateTimeOffset now)
    {
        if (decision.Outcome == TournamentOutcome.Draw) return new(pairing.Id, decision, 1, 1, now);
        var winner = decision.WinnerEntryId;
        return new(pairing.Id, decision, winner is not null && winner == pairing.FirstEntryId ? 3 : 0,
            winner is not null && winner == pairing.SecondEntryId ? 3 : 0, now);
    }

    internal static TournamentStanding[] EliminationStandings(TournamentState state)
    {
        var pairings = state.Pairings.ToDictionary(pairing => pairing.Id);
        var places = new Dictionary<Guid, int>();
        foreach (var result in state.Results)
        {
            var pairing = pairings[result.PairingId];
            var place = (1 << (state.TotalRounds - pairing.Id.Round)) + 1;
            foreach (var entrant in new[] { pairing.FirstEntryId, pairing.SecondEntryId }.OfType<Guid>())
            {
                if (result.Decision.WinnerEntryId != entrant)
                    places[entrant] = place;
                else if (pairing.Id.Round == state.TotalRounds)
                    places[entrant] = 1;
                else if (state.Entries.Any(entry => entry.Id == entrant && entry.WithdrawnAt is not null)
                    && !state.Pairings.Any(later => later.Id.Round > pairing.Id.Round && later.Contains(entrant)))
                    places[entrant] = place;
            }
        }
        return state.Entries.Where(entry => entry.Seed is not null)
            .Select(entry => new TournamentStanding(entry.Id, places.GetValueOrDefault(entry.Id), 0, 0, 0, 0))
            .OrderBy(standing => standing.Place).ToArray();
    }
}
