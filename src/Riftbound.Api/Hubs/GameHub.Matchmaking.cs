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

    // The caller owns the account while forgetting the queues and updating room presence.
    private async ValueTask ApplyRoomEntryAsync(string playerId, IMatchSession session)
    {
        if (playerConnections?.TryEnterRoom(Context.ConnectionId, playerId, session.RoomId) == false)
            return;

        ForgetQueues(playerId, matchmakingQueue, rankedQueue);
        if (socialLobby is not null && AccountHandle is { } handle)
        {
            using var entry = await EnterSocialLobbyAsync(CancellationToken.None);
            socialLobby.ClearMatchmaking(handle);
            socialLobby.SetRoom(handle, Context.ConnectionId, session);
        }
    }

    private static void ForgetQueues(string playerId, IMatchmakingQueue? quick, RankedMatchmakingQueue? ranked)
    {
        quick?.ForgetWaiting(playerId);
        ranked?.ForgetWaiting(playerId);
    }

    internal static async ValueTask ApplyQueueChangeAsync(MatchmakingQueueResult result, IMatchSession? room,
        bool ranked, IMatchmakingQueue? quick, RankedMatchmakingQueue? rankedQueue, SocialLobby? lobby)
    {
        // The queue still owns both accounts. Removing an entry here also updates its pending receipt.
        if (result.OpponentPlayerId is { } opponent)
        {
            ForgetQueues(result.PlayerId, quick, rankedQueue);
            ForgetQueues(opponent, quick, rankedQueue);
        }
        if (lobby is not null)
            await lobby.ApplyMatchmakingAsync(result, ranked, room);
    }
}
