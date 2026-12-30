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
        var mainCount = input.MainDeck?.Count ?? 0;
        var sideboardCount = input.Sideboard?.Count ?? 0;
        var additionalLegendCount = input.AdditionalLegendCardNos?.Count ?? 0;
        var errors = new List<string>();
        if (mainCount > DeckLimits.MaximumMainDeckCount)
            errors.Add(MaximumCountError("主牌", mainCount, DeckLimits.MaximumMainDeckCount));
        if (additionalLegendCount > DeckLimits.MaximumAdditionalLegendCount)
            errors.Add(MaximumCountError("额外传奇", additionalLegendCount, DeckLimits.MaximumAdditionalLegendCount));
        if (sideboardCount > CityOpeningRules.MaximumRegisteredSideboardCount)
            errors.Add(MaximumCountError("备牌", sideboardCount, CityOpeningRules.MaximumRegisteredSideboardCount));

        if (string.IsNullOrWhiteSpace(input.LegendCardNo)) errors.Add("还差 1 张传奇牌");
        if (string.IsNullOrWhiteSpace(input.ChampionCardNo)) errors.Add("还差 1 张英雄牌");
        AddExactCountError(errors, "战场", input.Battlefields, OfficialDeckValidator.BattlefieldCount);
        AddExactCountError(errors, "符文", input.RuneDeck, OfficialDeckValidator.RuneDeckCount);
        if (mainCount <= DeckLimits.MaximumMainDeckCount)
        {
            var actual = input.MainDeck?.Count(card => !string.IsNullOrWhiteSpace(card)) ?? 0;
            var minimum = OfficialDeckValidator.MinimumMainDeckCount;
            if (actual < minimum)
                errors.Add($"主牌 {actual} 张，还差 {minimum - actual} 张");
            else if (sideboardCount > 0 && actual > minimum)
                errors.Add($"有备牌时主牌要 {minimum} 张，现在 {actual} 张");
        }
        if (errors.Count != 0) return (null, string.Join("；", errors));

        var deck = OfficialDeckValidator.Normalize(new OfficialDecklist(input.LegendCardNo, input.ChampionCardNo,
            input.MainDeck ?? [], input.RuneDeck, input.Battlefields, input.AdditionalLegendCardNos));
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync(cancellationToken);
        var validation = OfficialDeckValidator.Validate(deck, catalog, OfficialDeckFormat.ChinaStandard20260724);
        if (!validation.IsValid) return (null, string.Join("；", validation.Errors));

        // Queues play one game. Keep the registered sideboard for the deck's identity.
        var sideboard = input.Sideboard?.Select(card => card?.Trim() ?? "").ToArray() ?? [];
        if (sideboard.Length > 0)
        {
            if (sideboard.Any(string.IsNullOrEmpty)) return (null, "备牌必须提供牌号。");
            var sideboardErrors = CityOpeningRules.RegisteredSideboardErrors(deck, sideboard, catalog, OfficialDeckFormat.ChinaStandard20260724);
            if (sideboardErrors.Count > 0) return (null, string.Join("；", sideboardErrors));
        }
        return (new(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck, deck.RuneDeck, deck.Battlefields,
            deck.AdditionalLegendCardNos, sideboard), null);
    }

    private static void AddExactCountError(List<string> errors, string zone, IReadOnlyList<string>? cards, int required)
    {
        var count = cards?.Count ?? 0;
        if (count == required)
            count = cards!.Count(card => !string.IsNullOrWhiteSpace(card));
        if (count != required)
            errors.Add($"{zone}要 {required} 张，现在 {count} 张");
    }

    private static string MaximumCountError(string zone, int actual, int maximum) =>
        $"{zone}最多 {maximum} 张，现在 {actual} 张，多了 {actual - maximum} 张";

    // A finished series only needs its result screen attached to this connection.
    private static bool ReturnsToResults(IMatchSession session) =>
        session is { Status: MatchStatuses.Finished, Mode: not MatchModes.Tournament };

    // The caller owns the account while forgetting the queues and updating room presence.
    private async ValueTask<bool> ApplyRoomEntryAsync(string playerId, IMatchSession session, bool resultsOnly = false)
    {
        var watchGrace = session is { Mode: MatchModes.Tournament, IsUnfinished: true }
            ? (TimeSpan?)TournamentHubService.DisconnectGrace : null;
        if (playerConnections?.TryEnterRoom(Context.ConnectionId, playerId, session.RoomId, watchGrace) == false)
            return false;

        if (publicMatches is not null && session is MatchSession { Status: MatchStatuses.Seating } room)
            await publicMatches.RestoreWaitingAsync(room, playerId, CancellationToken.None);

        if (!resultsOnly) ForgetQueues(playerId, matchmakingQueue, rankedQueue);
        if (socialLobby is not null && AccountHandle is { } handle)
        {
            using var entry = await EnterSocialLobbyAsync(CancellationToken.None);
            socialLobby.SetRoom(handle, Context.ConnectionId, session, resultsOnly);
        }
        return true;
    }

    private static void ForgetQueues(string playerId, IMatchmakingQueue? quick, RankedMatchmakingQueue? ranked)
    {
        quick?.ForgetWaiting(playerId);
        ranked?.ForgetWaiting(playerId);
    }

    internal static async ValueTask ApplyQueueChangeAsync(MatchmakingQueueResult result, IMatchSession? room,
        bool ranked, IMatchmakingQueue? quick, RankedMatchmakingQueue? rankedQueue, SocialLobby? lobby,
        List<MatchmakingQueueResult>? removed = null)
    {
        // The queue still owns both accounts. Removing an entry here also updates its pending receipt.
        if (result.OpponentPlayerId is { } opponent)
        {
            ForgetQueues(result.PlayerId, quick, rankedQueue);
            ForgetQueues(opponent, quick, rankedQueue);
        }
        if (lobby is not null)
            await lobby.ApplyMatchmakingAsync(result, ranked, room);
        // The final check can remove a waiting opponent before tournament cleanup gets the account.
        if (result.State == MatchmakingStates.Idle) removed?.Add(result);
    }

    internal static void PublishIdle(MatchmakingQueueResult idle, bool ranked, SocialLobby? lobby,
        IHubClients<IGameClient> clients, ClientSends sends)
    {
        sends.Start(() => clients.Group(MatchmakingPlayerGroup(idle.PlayerId, ranked))
            .Matchmaking(MatchmakingMessage(idle, idle.PlayerId)));
        if (lobby is not null) sends.Start(() => lobby.PublishMatchmakingAsync(idle, clients));
    }
}
