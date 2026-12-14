using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Api.Hubs;

public sealed partial class GameHub
{
    private string? DeckAccountHandle => IsCurrentConnectionAuthenticated(out var account)
        && Context.Items.TryGetValue(DeckAccountItemKey, out var marker) && object.Equals(marker, account)
            ? account : null;

    private bool IsDeckEditLocked(string account) =>
        matchmakingQueue?.IsWaiting(account) == true || rankedQueue?.IsWaiting(account) == true;

    public async Task<MyDecksDto> ListMyDecks()
    {
        if (DeckAccountHandle is not { } account || accountDeckStore is null)
            return new([], ErrorCodes.AccountRequired, "需要注册账号。");
        using var operation = await PlayerOperations.BeginAsync(Context.ConnectionAborted, account);
        if (DeckAccountHandle != account)
            return new([], ErrorCodes.AccountRequired, "需要注册账号。");
        return new(await accountDeckStore.ListAsync(account, Context.ConnectionAborted).ConfigureAwait(false));
    }

    public async Task<SaveDecksResultDto> SaveDecks(IReadOnlyList<DeckDto> decks)
    {
        if (DeckAccountHandle is not { } account || accountDeckStore is null)
            return new(false, [], ErrorCodes.AccountRequired, "需要注册账号。");
        using (await PlayerOperations.BeginAsync(Context.ConnectionAborted, account))
        {
            if (DeckAccountHandle != account)
                return new(false, [], ErrorCodes.AccountRequired, "需要注册账号。");
            if (IsDeckEditLocked(account))
                return new(false, [], ErrorCodes.DeckLocked, "匹配排队中不能修改卡组，请先取消排队。");
        }
        if (decks is null || decks.Count > DeckLimits.MaximumBatchSize)
            return new(false, [], ErrorCodes.DeckBatchLimit, "一次最多保存 100 套卡组。");

        var catalog = await OfficialCardCatalog.LoadRuntimeAsync(Context.ConnectionAborted).ConfigureAwait(false);
        var cardNumbers = catalog.Cards.Select(card => card.CardNo).Where(cardNo => !string.IsNullOrWhiteSpace(cardNo))
            .ToHashSet(StringComparer.Ordinal);
        var normalized = new List<DeckDto>(decks.Count);
        foreach (var deck in decks)
        {
            var validation = AccountDeckValidation.Validate(deck, cardNumbers);
            if (!validation.IsValid)
                return new(false, [], ErrorCodes.DeckInvalid, string.Join(" ", validation.Errors));
            normalized.Add(AccountDeckValidation.Normalize(deck, default));
        }
        using var operation = await PlayerOperations.BeginAsync(Context.ConnectionAborted, account);
        if (DeckAccountHandle != account)
            return new(false, [], ErrorCodes.AccountRequired, "需要注册账号。");
        // Queue membership and the storage write share the same account operation.
        if (IsDeckEditLocked(account))
            return new(false, [], ErrorCodes.DeckLocked, "匹配排队中不能修改卡组，请先取消排队。");
        var updatedAtUtc = (clock ?? TimeProvider.System).GetUtcNow();
        var snapshot = normalized.Select(deck => deck with { UpdatedAtUtc = updatedAtUtc }).ToArray();
        return await accountDeckStore.SaveAsync(account, snapshot, updatedAtUtc, Context.ConnectionAborted)
            .ConfigureAwait(false);
    }

    public async Task<DeleteDeckResultDto> DeleteDeck(string id)
    {
        if (DeckAccountHandle is not { } account || accountDeckStore is null)
            return new(false, id ?? string.Empty, ErrorCodes.AccountRequired, "需要注册账号。");
        using var operation = await PlayerOperations.BeginAsync(Context.ConnectionAborted, account);
        if (DeckAccountHandle != account)
            return new(false, id ?? string.Empty, ErrorCodes.AccountRequired, "需要注册账号。");
        // Queue membership and the storage write share the same account operation.
        if (IsDeckEditLocked(account))
            return new(false, id?.Trim() ?? string.Empty, ErrorCodes.DeckLocked, "匹配排队中不能修改卡组，请先取消排队。");
        if (string.IsNullOrWhiteSpace(id) || id.Trim().Length > DeckLimits.MaximumIdLength)
            return new(false, id?.Trim() ?? string.Empty, ErrorCodes.DeckIdInvalid, "卡组 id 必须为 1-64 个字符。");
        var result = await accountDeckStore.DeleteAsync(account, id, Context.ConnectionAborted).ConfigureAwait(false);
        if (result.Accepted) logger?.LogInformation("Deck deleted for {PlayerId}: {DeckId}", account, result.Id);
        return result;
    }
}
