using System.Net.Http.Headers;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Api;

public static class PlayerProfileEndpoints
{
    private const int RecentMatchLimit = 20;
    private const int LadderLimit = 50;
    private const int LegacyLeaderboardLimit = 100;

    public static async Task<PlayerProfileDto> GetPlayerProfileAsync(
        string handle, IMatchResultStore matchResults, ILadderStore ladder, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var playerId = PlayerIdentityService.NormalizeHandle(handle);
        var season = LadderRules.SeasonAt(clock.GetUtcNow());
        var profileData = await ladder.GetPlayerProfileDataAsync(season.Id, playerId, matchResults, cancellationToken)
            .ConfigureAwait(false);
        var stats = profileData.MatchStats;
        var standing = profileData.Standing;
        return new(playerId, stats.TotalMatches, stats.Wins, stats.Losses, stats.WinRate, standing.AvatarCardNo,
            standing.Rating, LadderRules.Tier(standing.Rating, standing.Rank), standing.Rank,
            new(season.Id, standing.Wins, standing.Losses, standing.Games == 0 ? 0 : (double)standing.Wins / standing.Games),
            profileData.Streak, profileData.Modes, profileData.RatingHistory);
    }

    public static async Task<LadderDto> GetLadderAsync(
        int? limit, string? me, ILadderStore ladder, TimeProvider clock, CancellationToken cancellationToken)
    {
        var season = LadderRules.SeasonAt(clock.GetUtcNow());
        var playerId = PlayerIdentityService.NormalizeHandle(me);
        return await ladder.GetLadderAsync(season, Math.Clamp(limit ?? LadderLimit, 1, LadderLimit),
            playerId.Length == 0 ? null : playerId, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<IReadOnlyList<PlayerMatchDto>> GetPlayerMatchesAsync(
        string handle, int? limit, IMatchResultStore matchResults, CancellationToken cancellationToken)
    {
        var playerId = PlayerIdentityService.NormalizeHandle(handle);
        var results = await matchResults.ListMatchResultsForPlayerAsync(playerId, Math.Clamp(limit ?? RecentMatchLimit, 1, RecentMatchLimit),
                cancellationToken)
            .ConfigureAwait(false);
        return results.Select(result => ToDto(result, playerId)).ToArray();
    }

    public static async Task<IReadOnlyList<PlayerLegendDto>> GetPlayerLegendsAsync(
        string handle, IMatchResultStore matchResults, CancellationToken cancellationToken) =>
        await matchResults.ListPlayerLegendsAsync(PlayerIdentityService.NormalizeHandle(handle), cancellationToken)
            .ConfigureAwait(false);

    public static async Task<IResult> SetPlayerAvatarAsync(string handle, PlayerAvatarDto avatar, HttpRequest request,
        PlayerIdentityService identity, ILadderStore ladder, AccountOperations accountOperations, CancellationToken cancellationToken)
    {
        var playerId = PlayerIdentityService.NormalizeHandle(handle);
        if (playerId.Length == 0
            || !AuthenticationHeaderValue.TryParse(request.Headers.Authorization.ToString(), out var authorization)
            || !string.Equals(authorization.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            || !PlayerIdentityService.HasValidKey(authorization.Parameter))
            return Results.Unauthorized();

        string? cardNo = null;
        if (avatar.CardNo is not null)
        {
            var catalog = await OfficialCardCatalog.LoadRuntimeAsync(cancellationToken).ConfigureAwait(false);
            var requested = avatar.CardNo.Trim();
            var card = catalog.Cards.FirstOrDefault(card =>
                string.Equals(card.CardNo, requested, StringComparison.OrdinalIgnoreCase));
            if (card is null || card.CardNo.StartsWith("LGC", StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new ErrorDto(ErrorCodes.InvalidPayload, "请选择正式卡牌作为头像。"));
            cardNo = card.CardNo;
        }
        using var operation = await accountOperations.BeginAsync(cancellationToken, playerId).ConfigureAwait(false);
        return await ladder.TrySetAccountAvatarAsync(playerId, cardNo, authorization.Parameter!, identity, cancellationToken)
            .ConfigureAwait(false) ? Results.NoContent() : Results.Unauthorized();
    }

    public static async Task<IReadOnlyList<LeaderboardEntryDto>> GetLeaderboardAsync(
        int? limit,
        IMatchResultStore matchResults,
        CancellationToken cancellationToken)
    {
        var entries = await matchResults.ListLeaderboardAsync(Math.Clamp(limit ?? RecentMatchLimit, 1, LegacyLeaderboardLimit),
                cancellationToken).ConfigureAwait(false);
        return entries
            .Select((entry, index) => new LeaderboardEntryDto(
                index + 1, entry.PlayerId, entry.TotalMatches, entry.Wins, entry.Losses, entry.WinRate))
            .ToArray();
    }

    private static PlayerMatchDto ToDto(MatchResultRecord result, string playerId)
    {
        var player = result.Players.First(entry => entry.PlayerId == playerId);
        var opponent = result.Players.FirstOrDefault(entry => entry.PlayerId != playerId);
        // An early tournament forfeit may decide the match without a complete series score.
        var (winner, loser) = player.Won ? (player, opponent) : (opponent, player);
        var hasGameWins = result is { BestOf: 3, Voided: false, Players.Count: 2 }
            && winner is { Score: 2, Won: true } && winner.PlayerId == result.WinnerPlayerId
            && loser is { Score: 0 or 1, Won: false };
        return new(result.RoomId, result.FinishedAtUtc, result.Mode, opponent?.PlayerId,
            player.LegendCardNo, opponent?.LegendCardNo, player.Won, player.RatingChange?.Delta)
        {
            MyGameWins = hasGameWins ? player.Score : null,
            OpponentGameWins = hasGameWins ? opponent?.Score : null,
            RatingSuppressedReason = result.Voided ? "MATCH_VOIDED"
                : player.RatingChange?.SuppressedReason ?? result.RatingSuppressedReason,
            RatingDelta = result.Voided ? 0 : player.RatingChange?.Delta,
            Voided = result.Voided,
            FinishReason = result.FinishReason
        };
    }
}
