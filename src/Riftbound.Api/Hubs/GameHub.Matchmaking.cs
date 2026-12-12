using Microsoft.AspNetCore.SignalR;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Api.Hubs;

public sealed partial class GameHub
{
    private static async ValueTask<(MatchmakingDeckDto? Deck, string? Error)> ValidateQueuedDeckAsync(
        MatchmakingDeckDto? input, CancellationToken cancellationToken)
    {
        if (input is null) return (null, "请提交入队时使用的卡组。");
        if (input.MainDeck is null || input.MainDeck.Count > DeckLimits.MaximumMainDeckCount
            || input.Battlefields?.Count != OfficialDeckValidator.BattlefieldCount
            || input.RuneDeck?.Count != OfficialDeckValidator.RuneDeckCount
            || input.AdditionalLegendCardNos?.Count > DeckLimits.MaximumAdditionalLegendCount
            || input.Sideboard?.Count > 10)
            return (null, "卡组各区张数无效。");

        var deck = OfficialDeckValidator.Normalize(new OfficialDecklist(input.LegendCardNo, input.ChampionCardNo,
            input.MainDeck, input.RuneDeck, input.Battlefields, input.AdditionalLegendCardNos));
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync(cancellationToken);
        var validation = OfficialDeckValidator.Validate(deck, catalog, OfficialDeckFormat.ChinaStandard20260724);
        if (!validation.IsValid) return (null, string.Join("；", validation.Errors));

        // Queues play one game. Keep the registered sideboard for the deck's identity.
        var sideboard = input.Sideboard?.Select(card => card?.Trim() ?? "").ToArray() ?? [];
        if (sideboard.Length > 0)
        {
            if (sideboard.Any(string.IsNullOrEmpty)) return (null, "备牌必须提供牌号。");
            var errors = CityOpeningRules.RegisteredSideboardErrors(deck, sideboard, catalog, OfficialDeckFormat.ChinaStandard20260724);
            if (errors.Count > 0) return (null, string.Join("；", errors));
        }
        return (new(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck, deck.RuneDeck, deck.Battlefields,
            deck.AdditionalLegendCardNos, sideboard), null);
    }

    private async Task CompleteRoomEntryAsync(string playerId, IMatchSession session)
    {
        await ClearQueuesAsync(playerId, matchmakingQueue, rankedQueue);
        playerConnections?.EnterRoom(Context.ConnectionId, playerId, session.RoomId);
        if (socialLobby is not null && AccountHandle is { } handle)
        {
            using var entry = await EnterSocialLobbyAsync(CancellationToken.None);
            socialLobby.SetRoom(handle, Context.ConnectionId, session);
            await socialLobby.RefreshAsync(handle, Clients);
        }
    }

    private static async Task ClearQueuesAsync(string playerId, IMatchmakingQueue? quick, RankedMatchmakingQueue? ranked)
    {
        if (quick is not null) await quick.CancelAsync(playerId, CancellationToken.None);
        if (ranked is not null) await ranked.CancelAsync(playerId, CancellationToken.None);
    }

    // The operation gate is still held. Finish both queues before publishing the new presence.
    internal static async Task ApplyMatchmakingResultAsync(MatchmakingQueueResult result, bool ranked,
        IMatchmakingQueue? quick, RankedMatchmakingQueue? rankedQueue, SocialLobby? lobby, IHubClients<IGameClient> clients,
        ILogger? logger)
    {
        if (result.OpponentPlayerId is { } opponent)
        {
            await ClearQueuesAsync(result.PlayerId, quick, rankedQueue);
            await ClearQueuesAsync(opponent, quick, rankedQueue);
            if (result.SeatFailure is not null)
                logger?.LogWarning("Paired seat write failed for {PlayerId} and {OpponentPlayerId} ({ErrorType}).",
                    result.PlayerId, opponent, result.SeatFailure.InnerException?.GetType().Name);
        }
        if (lobby is not null)
        {
            using var entry = await lobby.EnterAsync(CancellationToken.None);
            await lobby.MatchmakingAsync(result, ranked, clients);
        }
    }
}
