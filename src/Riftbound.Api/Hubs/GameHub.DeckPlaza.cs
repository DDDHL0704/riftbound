using Microsoft.Extensions.Logging;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Api.Hubs;

public sealed partial class GameHub
{
    public async Task<PublishDeckResultDto> PublishDeck(string clientId, string deckId, string title, string? description)
    {
        if (DeckAccountHandle is not { } account || accountDeckStore is null || deckPlaza is null)
            return new(false, ErrorCode: ErrorCodes.AccountRequired, Message: "需要注册账号。");

        clientId = clientId?.Trim() ?? string.Empty;
        if (clientId.Length is < 1 or > 64 || clientId.Contains('\0'))
            return new(false, ErrorCode: ErrorCodes.InvalidPayload, Message: "clientId 必须为 1–64 个字符。");

        var cancellationToken = Context.ConnectionAborted;
        using var operation = await PlayerOperations.BeginAsync(cancellationToken, account);
        if (DeckAccountHandle != account)
            return new(false, ErrorCode: ErrorCodes.AccountRequired, Message: "需要注册账号。");

        // A retry must work even after the private deck is modified, deleted, or the publication withdrawn.
        if (await deckPlaza.FindPublicationAsync(account, clientId, cancellationToken) is { } existing)
            return new(true, existing);

        deckId = deckId?.Trim() ?? string.Empty;
        if (deckId.Length is < 1 or > DeckLimits.MaximumIdLength || deckId.Contains('\0'))
            return new(false, ErrorCode: ErrorCodes.DeckIdInvalid, Message: "卡组 id 必须为 1–64 个字符。");
        title = title?.Trim() ?? string.Empty;
        description = description?.Trim() ?? string.Empty;
        if (title.EnumerateRunes().Count() is < 1 or > 30 || description.EnumerateRunes().Count() > 500
            || title.Contains('\0') || description.Contains('\0'))
            return new(false, ErrorCode: ErrorCodes.InvalidPayload, Message: "标题须为 1–30 字，说明最多 500 字。");

        var privateDeck = await accountDeckStore.FindAsync(account, deckId, cancellationToken);
        if (privateDeck is null)
            return new(false, ErrorCode: ErrorCodes.DeckNotFound, Message: "找不到这套卡组。");

        var (snapshot, error) = await ValidateQueuedDeckAsync(new(
            privateDeck.LegendCardNo, privateDeck.ChampionCardNo, privateDeck.MainDeck, privateDeck.RuneDeck,
            privateDeck.Battlefields, privateDeck.AdditionalLegendCardNos, privateDeck.Sideboard), cancellationToken);
        if (snapshot is null)
            return new(false, ErrorCode: ErrorCodes.DeckInvalid, Message: error);

        var catalog = await OfficialCardCatalog.LoadRuntimeAsync(cancellationToken);
        var colors = catalog.Cards.First(card => card.CardNo == snapshot.LegendCardNo).CardColorList.Distinct().ToArray();
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var result = await deckPlaza.PublishAsync(new(account, clientId, title, description, snapshot,
            DeckPlazaRules.Fingerprint(snapshot, catalog), colors,
            DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds())), cancellationToken);
        if (result.Publication is { } publication)
            logger?.LogInformation("Deck published by {PlayerId}: {DeckId} as {PublishedId}", account, deckId, publication.Id);
        return result;
    }

    public async Task<WithdrawDeckResultDto> WithdrawDeck(string publishedId)
    {
        if (DeckAccountHandle is not { } account || deckPlaza is null)
            return new(false, publishedId ?? string.Empty, ErrorCodes.AccountRequired, "需要注册账号。");
        if (!DeckPlazaRules.TryReadId(publishedId, out var id))
            return new(false, publishedId ?? string.Empty, ErrorCodes.InvalidPayload, "发布编号无效。");

        var cancellationToken = Context.ConnectionAborted;
        using var operation = await PlayerOperations.BeginAsync(cancellationToken, account);
        if (DeckAccountHandle != account)
            return new(false, publishedId, ErrorCodes.AccountRequired, "需要注册账号。");

        var outcome = await deckPlaza.WithdrawAsync(id, account, IsAdmin(), cancellationToken);
        if (outcome == DeckWithdrawal.Forbidden)
            return new(false, publishedId, ErrorCodes.DeckWithdrawForbidden, "只有作者或管理员可以撤回卡组。");
        if (outcome == DeckWithdrawal.Withdrawn)
            logger?.LogInformation("Deck publication withdrawn by {PlayerId}: {PublishedId}", account, publishedId);
        return new(true, publishedId);
    }
}
