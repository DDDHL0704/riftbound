using System.Text;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public enum FriendRequestResult
{
    Added,
    AlreadyExists,
    AlreadyPending,
    BecameFriends,
    UnknownHandle
}

public enum FriendResponseResult
{
    Accepted,
    AlreadyFriends,
    Declined,
    NotFound
}

public sealed record FriendRecord(string Handle, int Unread);
public sealed record DirectMessageWriteResult(long? MessageId = null, DirectMessageDto? Message = null, bool NotFriends = false);

public static class SocialPair
{
    public static string[] OrderForLocks(IEnumerable<string> handles) => handles
        .Distinct(StringComparer.Ordinal)
        .OrderBy(handle => Encoding.UTF8.GetBytes(handle), Utf8Comparer.Instance)
        .ToArray();

    // PostgreSQL COLLATE "C" compares UTF-8 bytes. UTF-16 ordinal comparison
    // differs for supplementary characters next to high BMP characters.
    public static (string First, string Second) Ordered(string first, string second) =>
        Encoding.UTF8.GetBytes(first).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(second)) < 0
            ? (first, second) : (second, first);

    private sealed class Utf8Comparer : IComparer<byte[]>
    {
        public static Utf8Comparer Instance { get; } = new();

        public int Compare(byte[]? left, byte[]? right) =>
            (left ?? []).AsSpan().SequenceCompareTo(right ?? []);
    }
}

public interface ISocialStore
{
    ValueTask<FriendRequestResult> RequestFriendAsync(string from, string to, DateTimeOffset createdAtUtc, CancellationToken cancellationToken);
    ValueTask<FriendResponseResult> RespondFriendAsync(string owner, string requester, bool accept, CancellationToken cancellationToken);
    ValueTask<bool> RemoveFriendAsync(string owner, string other, CancellationToken cancellationToken);
    ValueTask<bool> AreFriendsAsync(string owner, string other, CancellationToken cancellationToken);
    ValueTask<IReadOnlyList<FriendRecord>> ListFriendsAsync(string owner, CancellationToken cancellationToken);
    ValueTask<FriendRequestsDto> ListFriendRequestsAsync(string owner, CancellationToken cancellationToken);
    // Prepare runs only for a new send between friends. Returning null skips the write.
    ValueTask<DirectMessageWriteResult> SendDirectMessageAsync(string from, string to, string clientMessageId,
        Func<string?> prepareText, DateTimeOffset sentAtUtc, CancellationToken cancellationToken);
    ValueTask<DirectMessagesPageDto> GetDirectMessagesAsync(string owner, string other, long? beforeMessageId, int limit, CancellationToken cancellationToken);
    ValueTask MarkDirectMessagesReadAsync(string owner, string other, CancellationToken cancellationToken);

    // The PostgreSQL identity store renames these rows in its account transaction.
    ValueTask RenamePlayerAsync(string oldHandle, string newHandle, CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;
}

public sealed class InMemorySocialStore : ISocialStore
{
    private readonly object gate = new();
    private readonly HashSet<(string First, string Second)> friends = new();
    private readonly Dictionary<(string From, string To), DateTimeOffset> requests = new();
    private readonly Dictionary<(string First, string Second), List<StoredMessage>> conversations = new();
    private readonly Dictionary<(string From, string To, string ClientId), long> receiptIds = new();
    private long nextMessageId;

    public ValueTask<FriendRequestResult> RequestFriendAsync(string from, string to, DateTimeOffset createdAtUtc, CancellationToken cancellationToken)
    {
        from = Normalize(from); to = Normalize(to);
        lock (gate)
        {
            var pair = Pair(from, to);
            if (friends.Contains(pair)) return ValueTask.FromResult(FriendRequestResult.AlreadyExists);
            if (requests.Remove((to, from)))
            {
                friends.Add(pair);
                return ValueTask.FromResult(FriendRequestResult.BecameFriends);
            }
            return ValueTask.FromResult(requests.TryAdd((from, to), createdAtUtc)
                ? FriendRequestResult.Added : FriendRequestResult.AlreadyPending);
        }
    }

    public ValueTask<FriendResponseResult> RespondFriendAsync(string owner, string requester, bool accept, CancellationToken cancellationToken)
    {
        owner = Normalize(owner); requester = Normalize(requester);
        lock (gate)
        {
            var pair = Pair(owner, requester);
            if (!requests.Remove((requester, owner)))
                return ValueTask.FromResult(accept && friends.Contains(pair)
                    ? FriendResponseResult.AlreadyFriends : FriendResponseResult.NotFound);
            if (accept) friends.Add(pair);
            return ValueTask.FromResult(accept ? FriendResponseResult.Accepted : FriendResponseResult.Declined);
        }
    }

    public ValueTask<bool> RemoveFriendAsync(string owner, string other, CancellationToken cancellationToken)
    {
        lock (gate) return ValueTask.FromResult(friends.Remove(Pair(Normalize(owner), Normalize(other))));
    }

    public ValueTask<bool> AreFriendsAsync(string owner, string other, CancellationToken cancellationToken)
    {
        lock (gate) return ValueTask.FromResult(friends.Contains(Pair(Normalize(owner), Normalize(other))));
    }

    public ValueTask<IReadOnlyList<FriendRecord>> ListFriendsAsync(string owner, CancellationToken cancellationToken)
    {
        owner = Normalize(owner);
        lock (gate)
        {
            var result = friends.Where(pair => pair.First == owner || pair.Second == owner)
                .Select(pair => pair.First == owner ? pair.Second : pair.First)
                .Select(handle => new FriendRecord(handle, conversations.GetValueOrDefault(Pair(owner, handle))
                    ?.Count(message => message.Message.To == owner && !message.Read) ?? 0))
                .OrderBy(friend => friend.Handle, StringComparer.Ordinal).ToArray();
            return ValueTask.FromResult<IReadOnlyList<FriendRecord>>(result);
        }
    }

    public ValueTask<FriendRequestsDto> ListFriendRequestsAsync(string owner, CancellationToken cancellationToken)
    {
        owner = Normalize(owner);
        lock (gate)
        {
            var incoming = requests.Where(request => request.Key.To == owner)
                .OrderBy(request => request.Value).Select(request => new FriendRequestDto(request.Key.From, request.Value)).ToArray();
            var outgoing = requests.Where(request => request.Key.From == owner)
                .OrderBy(request => request.Value).Select(request => new FriendRequestDto(request.Key.To, request.Value)).ToArray();
            return ValueTask.FromResult(new FriendRequestsDto(incoming, outgoing));
        }
    }

    public ValueTask<DirectMessageWriteResult> SendDirectMessageAsync(string from, string to, string clientMessageId,
        Func<string?> prepareText, DateTimeOffset sentAtUtc, CancellationToken cancellationToken)
    {
        from = Normalize(from);
        to = Normalize(to);
        lock (gate)
        {
            var receiptKey = (from, to, clientMessageId);
            if (receiptIds.TryGetValue(receiptKey, out var receiptId))
                return ValueTask.FromResult(new DirectMessageWriteResult(receiptId));

            var pair = Pair(from, to);
            if (!friends.Contains(pair))
                return ValueTask.FromResult(new DirectMessageWriteResult(NotFriends: true));

            var text = prepareText();
            if (text is null) return ValueTask.FromResult(new DirectMessageWriteResult());

            var message = new DirectMessageDto(++nextMessageId, from, to, text, sentAtUtc);
            if (!conversations.TryGetValue(pair, out var messages)) conversations.Add(pair, messages = []);
            messages.Add(new StoredMessage(message));
            receiptIds.Add(receiptKey, message.MessageId);
            if (messages.Count > 200) messages.RemoveAt(0);
            return ValueTask.FromResult(new DirectMessageWriteResult(message.MessageId, message));
        }
    }

    public ValueTask<DirectMessagesPageDto> GetDirectMessagesAsync(string owner, string other, long? beforeMessageId, int limit, CancellationToken cancellationToken)
    {
        owner = Normalize(owner); other = Normalize(other); limit = Math.Clamp(limit, 1, 50);
        lock (gate)
        {
            if (!conversations.TryGetValue(Pair(owner, other), out var messages))
                return ValueTask.FromResult(new DirectMessagesPageDto([], null));
            var selected = Enumerable.Reverse(messages).Select(stored => stored.Message)
                .Where(message => beforeMessageId is null || message.MessageId < beforeMessageId)
                .Take(limit).ToArray();
            return ValueTask.FromResult(new DirectMessagesPageDto(selected, selected.Length == limit ? selected[^1].MessageId : null));
        }
    }

    public ValueTask MarkDirectMessagesReadAsync(string owner, string other, CancellationToken cancellationToken)
    {
        owner = Normalize(owner); other = Normalize(other);
        lock (gate)
        {
            if (conversations.TryGetValue(Pair(owner, other), out var messages))
                foreach (var message in messages.Where(message => message.Message.To == owner)) message.Read = true;
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask RenamePlayerAsync(string oldHandle, string newHandle, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            foreach (var pair in friends.Where(pair => IncludesPlayer(pair)).ToArray())
            {
                friends.Remove(pair);
                friends.Add(Pair(Rename(pair.First), Rename(pair.Second)));
            }

            foreach (var (pair, createdAt) in requests.Where(entry => IncludesPlayer(entry.Key)).ToArray())
            {
                requests.Remove(pair);
                requests.Add((Rename(pair.From), Rename(pair.To)), createdAt);
            }

            foreach (var (pair, messages) in conversations.Where(entry => IncludesPlayer(entry.Key)).ToArray())
            {
                conversations.Remove(pair);
                foreach (var stored in messages)
                {
                    var message = stored.Message;
                    stored.Message = message with { From = Rename(message.From), To = Rename(message.To) };
                }
                conversations.Add(Pair(Rename(pair.First), Rename(pair.Second)), messages);
            }

            // Keep receipts even when older message bodies have been trimmed.
            foreach (var (key, id) in receiptIds.Where(entry => IncludesPlayer((entry.Key.From, entry.Key.To))).ToArray())
            {
                receiptIds.Remove(key);
                receiptIds.Add((Rename(key.From), Rename(key.To), key.ClientId), id);
            }
        }
        return ValueTask.CompletedTask;

        bool IncludesPlayer((string First, string Second) pair) => pair.First == oldHandle || pair.Second == oldHandle;
        string Rename(string handle) => handle == oldHandle ? newHandle : handle;
    }

    private static string Normalize(string handle) => PlayerIdentityService.NormalizeHandle(handle);
    private static (string First, string Second) Pair(string first, string second) => SocialPair.Ordered(first, second);

    private sealed class StoredMessage(DirectMessageDto message)
    {
        public DirectMessageDto Message { get; set; } = message;
        public bool Read { get; set; }
    }
}
