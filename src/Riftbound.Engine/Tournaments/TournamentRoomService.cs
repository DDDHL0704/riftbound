using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed class TournamentRoomService(ITournamentStore tournaments, IMatchSessionRegistry sessions)
{
    public async ValueTask<IMatchSession> OpenConstructedAsync(Guid tournamentId, TournamentPairingId pairingId,
        int attempt, CancellationToken cancellationToken)
    {
        var tournament = await tournaments.FindAsync(tournamentId, cancellationToken).ConfigureAwait(false)
            ?? throw new TournamentException(TournamentError.NotFound, "找不到比赛。");
        var pairing = TournamentRounds.RequireOpenPairing(tournament, pairingId);
        var room = tournament.Rooms.LastOrDefault(candidate => candidate.PairingId == pairingId);
        if (room is null || room.Attempt != attempt || pairing.FirstEntryId is not { } firstId
            || pairing.SecondEntryId is not { } secondId)
            throw new TournamentException(TournamentError.InvalidRound, "该对阵没有预留房间。");

        var first = tournament.Entries.Single(entry => entry.Id == firstId);
        var second = tournament.Entries.Single(entry => entry.Id == secondId);
        var options = tournament.Settings.GameFormat switch
        {
            TournamentGameFormat.Constructed => MatchSessionOptions.ForOpeningRule(OpeningRules.Standard),
            TournamentGameFormat.ConstructedBestOfThree => MatchSessionOptions.ForConstructedSeries(),
            _ => throw new TournamentException(TournamentError.InvalidInput, "该对阵不是构筑比赛。")
        };
        options = options with
        {
            Mode = MatchModes.Tournament,
            TournamentId = tournamentId,
            PrivatePlayerIds = [first.Handle, second.Handle],
            MatchmakingDecks = new Dictionary<string, MatchmakingDeckDto>(StringComparer.Ordinal)
            {
                [first.Handle] = RegisteredDeck(first),
                [second.Handle] = RegisteredDeck(second)
            }
        };

        return await sessions.OpenTournamentPairAsync(room.RoomId, options, first.Handle, second.Handle, cancellationToken)
            .ConfigureAwait(false);
    }

    private static MatchmakingDeckDto RegisteredDeck(TournamentEntry entry)
    {
        var deck = entry.Deck ?? throw new TournamentException(TournamentError.InvalidInput, "缺少比赛报名卡组。");
        return new(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck, deck.RuneDeck,
            deck.Battlefields, deck.AdditionalLegendCardNos, deck.Sideboard);
    }
}
