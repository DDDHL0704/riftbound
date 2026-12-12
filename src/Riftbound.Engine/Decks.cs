using Riftbound.Contracts;

namespace Riftbound.Engine;

public static class DeckLimits
{
    public const int MaximumDecksPerAccount = 200;
    public const int MaximumBatchSize = 100;
    public const int MaximumIdLength = 64;
    public const int MaximumNameLength = 30;
    public const int MaximumMainDeckCount = 100;
    public const int MaximumRuneDeckCount = 100;
    public const int MaximumBattlefieldCount = 20;
    public const int MaximumSideboardCount = 100;
    public const int MaximumAdditionalLegendCount = 20;
}

public sealed record DeckValidationResult(bool IsValid, IReadOnlyList<string> Errors)
{
    public static DeckValidationResult Valid { get; } = new(true, []);
}

public interface IAccountDeckStore
{
    ValueTask<IReadOnlyList<DeckDto>> ListAsync(string accountHandle, CancellationToken cancellationToken);
    ValueTask<SaveDecksResultDto> SaveAsync(string accountHandle, IReadOnlyList<DeckDto> decks,
        DateTimeOffset updatedAtUtc, CancellationToken cancellationToken);
    ValueTask<DeleteDeckResultDto> DeleteAsync(string accountHandle, string deckId, CancellationToken cancellationToken);
}

public interface IDeckQueueLock
{
    ValueTask<IDisposable?> TryEnterEditAsync(string accountHandle, CancellationToken cancellationToken);
    ValueTask<IDisposable> EnterQueueAsync(string accountHandle, CancellationToken cancellationToken);
}

public sealed class InMemoryDeckQueueLock : IDeckQueueLock
{
    private sealed class State
    {
        public int QueueCount;
        public bool Editing;
        public TaskCompletionSource EditCompleted { get; set; } = CompletedSource();
    }

    private sealed class Lease(Action release) : IDisposable
    {
        private Action? releaseAction = release;
        public void Dispose() => Interlocked.Exchange(ref releaseAction, null)?.Invoke();
    }

    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<string, State> states = new(StringComparer.Ordinal);

    public async ValueTask<IDisposable?> TryEnterEditAsync(string accountHandle, CancellationToken cancellationToken)
    {
        var account = Normalize(accountHandle);
        while (true)
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            Task waitForEdit;
            try
            {
                var state = GetState(account);
                if (state.QueueCount > 0) return null;
                if (!state.Editing)
                {
                    state.Editing = true;
                    state.EditCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    return new Lease(() => EndEdit(account));
                }
                waitForEdit = state.EditCompleted.Task;
            }
            finally { gate.Release(); }
            await waitForEdit.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask<IDisposable> EnterQueueAsync(string accountHandle, CancellationToken cancellationToken)
    {
        var account = Normalize(accountHandle);
        while (true)
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            Task waitForEdit;
            try
            {
                var state = GetState(account);
                if (!state.Editing)
                {
                    state.QueueCount++;
                    return new Lease(() => EndQueue(account));
                }
                waitForEdit = state.EditCompleted.Task;
            }
            finally { gate.Release(); }
            await waitForEdit.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private State GetState(string account) => states.TryGetValue(account, out var state)
        ? state : states[account] = new State();

    private void EndEdit(string account)
    {
        gate.Wait();
        try
        {
            if (!states.TryGetValue(account, out var state) || !state.Editing) return;
            state.Editing = false;
            state.EditCompleted.TrySetResult();
            RemoveIfUnused(account, state);
        }
        finally { gate.Release(); }
    }

    private void EndQueue(string account)
    {
        gate.Wait();
        try
        {
            if (!states.TryGetValue(account, out var state) || state.QueueCount == 0) return;
            state.QueueCount--;
            RemoveIfUnused(account, state);
        }
        finally { gate.Release(); }
    }

    private void RemoveIfUnused(string account, State state)
    {
        if (state.QueueCount == 0 && !state.Editing) states.Remove(account);
    }

    private static TaskCompletionSource CompletedSource()
    {
        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.SetResult();
        return source;
    }

    private static string Normalize(string handle) => PlayerIdentityService.NormalizeHandle(handle);
}

public static class AccountDeckValidation
{
    public static DeckValidationResult Validate(DeckDto deck, IReadOnlySet<string> cardNumbers)
    {
        var errors = new List<string>();
        if (deck is null)
        {
            errors.Add("卡组不能为空。");
            return new(false, errors);
        }

        var id = deck.Id?.Trim() ?? string.Empty;
        if (id.Length == 0 || id.Length > DeckLimits.MaximumIdLength)
            errors.Add($"卡组 id 必须为 1-{DeckLimits.MaximumIdLength} 个字符。");
        var name = deck.Name?.Trim() ?? string.Empty;
        if (CharacterCount(name) is < 1 or > DeckLimits.MaximumNameLength)
            errors.Add($"卡组名称必须为 1-{DeckLimits.MaximumNameLength} 个字符。");

        CheckCards(deck.LegendCardNo, "legendCardNo", cardNumbers, errors);
        CheckCards(deck.ChampionCardNo, "championCardNo", cardNumbers, errors);
        CheckList(deck.Battlefields, "battlefields", DeckLimits.MaximumBattlefieldCount, cardNumbers, errors);
        CheckList(deck.RuneDeck, "runeDeck", DeckLimits.MaximumRuneDeckCount, cardNumbers, errors);
        CheckList(deck.MainDeck, "mainDeck", DeckLimits.MaximumMainDeckCount, cardNumbers, errors);
        CheckList(deck.Sideboard, "sideboard", DeckLimits.MaximumSideboardCount, cardNumbers, errors);
        if (deck.AdditionalLegendCardNos is not null)
            CheckList(deck.AdditionalLegendCardNos, "additionalLegendCardNos", DeckLimits.MaximumAdditionalLegendCount, cardNumbers, errors);
        return errors.Count == 0 ? DeckValidationResult.Valid : new(false, errors);
    }

    public static DeckDto Normalize(DeckDto deck, DateTimeOffset updatedAtUtc) => deck with
    {
        Id = deck.Id.Trim(),
        Name = deck.Name.Trim(),
        LegendCardNo = deck.LegendCardNo?.Trim() ?? string.Empty,
        ChampionCardNo = deck.ChampionCardNo?.Trim() ?? string.Empty,
        Battlefields = NormalizeList(deck.Battlefields),
        RuneDeck = NormalizeList(deck.RuneDeck),
        MainDeck = NormalizeList(deck.MainDeck),
        Sideboard = NormalizeList(deck.Sideboard),
        AdditionalLegendCardNos = deck.AdditionalLegendCardNos is null ? null : NormalizeList(deck.AdditionalLegendCardNos),
        UpdatedAtUtc = updatedAtUtc
    };

    private static void CheckCards(string? cardNo, string field, IReadOnlySet<string> cardNumbers, List<string> errors)
    {
        var value = cardNo?.Trim() ?? string.Empty;
        if (value.Length > 0 && !cardNumbers.Contains(value)) errors.Add($"{field} 中有不在卡牌目录里的牌号。");
    }

    private static void CheckList(IReadOnlyList<string>? cards, string field, int maximum,
        IReadOnlySet<string> cardNumbers, List<string> errors)
    {
        if (cards is null)
        {
            errors.Add($"{field} 不能为空。");
            return;
        }
        if (cards.Count > maximum) errors.Add($"{field} 最多允许 {maximum} 张牌。");
        foreach (var cardNo in cards)
        {
            var value = cardNo?.Trim() ?? string.Empty;
            if (value.Length == 0 || !cardNumbers.Contains(value)) errors.Add($"{field} 中有不在卡牌目录里的牌号。");
        }
    }

    private static IReadOnlyList<string> NormalizeList(IReadOnlyList<string>? values) =>
        values?.Select(value => value?.Trim() ?? string.Empty).ToArray() ?? [];

    private static int CharacterCount(string value) => value.EnumerateRunes().Count();

    public static bool ContentEquals(DeckDto left, DeckDto right) =>
        string.Equals(left.Name, right.Name, StringComparison.Ordinal)
        && string.Equals(left.LegendCardNo, right.LegendCardNo, StringComparison.Ordinal)
        && string.Equals(left.ChampionCardNo, right.ChampionCardNo, StringComparison.Ordinal)
        && SequenceEqual(left.Battlefields, right.Battlefields)
        && SequenceEqual(left.RuneDeck, right.RuneDeck)
        && SequenceEqual(left.MainDeck, right.MainDeck)
        && SequenceEqual(left.Sideboard, right.Sideboard)
        && SequenceEqual(left.AdditionalLegendCardNos, right.AdditionalLegendCardNos);

    private static bool SequenceEqual(IReadOnlyList<string>? left, IReadOnlyList<string>? right) =>
        left is null ? right is null : right is not null && left.SequenceEqual(right, StringComparer.Ordinal);
}

public sealed class InMemoryAccountDeckStore : IAccountDeckStore
{
    private readonly object gate = new();
    private readonly Dictionary<string, Dictionary<string, DeckDto>> decks = new(StringComparer.Ordinal);

    public ValueTask<IReadOnlyList<DeckDto>> ListAsync(string accountHandle, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            var result = decks.GetValueOrDefault(Normalize(accountHandle))?.Values
                .OrderByDescending(deck => deck.UpdatedAtUtc).ThenBy(deck => deck.Id, StringComparer.Ordinal).ToArray() ?? [];
            return ValueTask.FromResult<IReadOnlyList<DeckDto>>(result);
        }
    }

    public ValueTask<SaveDecksResultDto> SaveAsync(string accountHandle, IReadOnlyList<DeckDto> incoming,
        DateTimeOffset updatedAtUtc, CancellationToken cancellationToken)
    {
        var normalizedAccount = Normalize(accountHandle);
        lock (gate)
        {
            if (incoming.Count > DeckLimits.MaximumBatchSize)
                return ValueTask.FromResult(new SaveDecksResultDto(false, [], ErrorCodes.DeckBatchLimit, "一次最多保存 100 套卡组。"));
            var unique = new Dictionary<string, DeckDto>(StringComparer.Ordinal);
            foreach (var deck in incoming)
            {
                var normalized = AccountDeckValidation.Normalize(deck, updatedAtUtc);
                if (!unique.TryAdd(normalized.Id, normalized))
                    unique[normalized.Id] = normalized;
            }
            var owner = decks.GetValueOrDefault(normalizedAccount);
            var newCount = (owner is null ? Enumerable.Empty<string>() : owner.Keys)
                .Union(unique.Keys, StringComparer.Ordinal).Count();
            if (newCount > DeckLimits.MaximumDecksPerAccount)
                return ValueTask.FromResult(new SaveDecksResultDto(false, [], ErrorCodes.DeckLimit, "卡组数量已达到上限。"));
            if (owner is null) decks[normalizedAccount] = owner = new(StringComparer.Ordinal);
            foreach (var entry in unique)
            {
                if (owner.TryGetValue(entry.Key, out var existing) && AccountDeckValidation.ContentEquals(existing, entry.Value))
                    continue;
                owner[entry.Key] = entry.Value;
            }
            return ValueTask.FromResult(new SaveDecksResultDto(true, owner.Values.OrderByDescending(deck => deck.UpdatedAtUtc)
                .ThenBy(deck => deck.Id, StringComparer.Ordinal).ToArray()));
        }
    }

    public ValueTask<DeleteDeckResultDto> DeleteAsync(string accountHandle, string deckId, CancellationToken cancellationToken)
    {
        var id = deckId?.Trim() ?? string.Empty;
        lock (gate)
        {
            if (decks.TryGetValue(Normalize(accountHandle), out var owner)) owner.Remove(id);
            return ValueTask.FromResult(new DeleteDeckResultDto(true, id));
        }
    }

    private static string Normalize(string handle) => PlayerIdentityService.NormalizeHandle(handle);
}
