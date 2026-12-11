using Riftbound.Contracts;

namespace Riftbound.Engine;

public enum FriendRequestResult
{
    Added,
    AlreadyExists,
    BecameFriends,
    UnknownHandle
}

public enum FriendResponseResult
{
    Accepted,
    Declined,
    NotFound
}

public sealed record FriendRecord(string Handle, int Unread);
public sealed record FriendRequestRecord(string From, string To, DateTimeOffset CreatedAtUtc);

public interface ISocialStore
{
    ValueTask<bool> IsRegisteredAsync(string handle, CancellationToken cancellationToken);
    ValueTask<FriendRequestResult> RequestFriendAsync(string from, string to, DateTimeOffset createdAtUtc, CancellationToken cancellationToken);
    ValueTask<FriendResponseResult> RespondFriendAsync(string owner, string requester, bool accept, CancellationToken cancellationToken);
    ValueTask<bool> RemoveFriendAsync(string owner, string other, CancellationToken cancellationToken);
    ValueTask<bool> AreFriendsAsync(string owner, string other, CancellationToken cancellationToken);
    ValueTask<IReadOnlyList<FriendRecord>> ListFriendsAsync(string owner, CancellationToken cancellationToken);
    ValueTask<FriendRequestsDto> ListFriendRequestsAsync(string owner, CancellationToken cancellationToken);
    ValueTask<(DirectMessageDto? Message, bool Duplicate)> SendDirectMessageAsync(string from, string to, string clientMessageId, string text, DateTimeOffset sentAtUtc, CancellationToken cancellationToken);
    ValueTask<DirectMessagesPageDto> GetDirectMessagesAsync(string owner, string other, long? beforeMessageId, int limit, CancellationToken cancellationToken);
    ValueTask MarkDirectMessagesReadAsync(string owner, string other, CancellationToken cancellationToken);
}

public sealed class InMemorySocialStore : ISocialStore
{
    private readonly object gate = new();
    private readonly HashSet<string> registered = new(StringComparer.Ordinal);
    private readonly HashSet<(string A, string B)> friends = new();
    private readonly Dictionary<(string From, string To), DateTimeOffset> requests = new();
    private readonly List<StoredMessage> messages = [];
    private long nextMessageId;

    public void Register(string handle)
    {
        lock (gate) registered.Add(Normalize(handle));
    }

    public ValueTask<bool> IsRegisteredAsync(string handle, CancellationToken cancellationToken)
    {
        lock (gate) return ValueTask.FromResult(registered.Contains(Normalize(handle)));
    }

    public ValueTask<FriendRequestResult> RequestFriendAsync(string from, string to, DateTimeOffset createdAtUtc, CancellationToken cancellationToken)
    {
        from = Normalize(from); to = Normalize(to);
        lock (gate)
        {
            if (registered.Count > 0 && !registered.Contains(to)) return ValueTask.FromResult(FriendRequestResult.UnknownHandle);
            var pair = Pair(from, to);
            if (friends.Contains(pair)) return ValueTask.FromResult(FriendRequestResult.AlreadyExists);
            if (requests.Remove((to, from)))
            {
                friends.Add(pair);
                return ValueTask.FromResult(FriendRequestResult.BecameFriends);
            }
            requests.TryAdd((from, to), createdAtUtc);
            return ValueTask.FromResult(FriendRequestResult.Added);
        }
    }

    public ValueTask<FriendResponseResult> RespondFriendAsync(string owner, string requester, bool accept, CancellationToken cancellationToken)
    {
        owner = Normalize(owner); requester = Normalize(requester);
        lock (gate)
        {
            if (!requests.Remove((requester, owner)))
                return ValueTask.FromResult(FriendResponseResult.NotFound);
            if (accept) friends.Add(Pair(owner, requester));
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
            var result = friends.Where(pair => pair.A == owner || pair.B == owner)
                .Select(pair => pair.A == owner ? pair.B : pair.A)
                .Select(handle => new FriendRecord(handle, messages.Count(message => message.To == owner && message.From == handle && !message.Read)))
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

    public ValueTask<(DirectMessageDto? Message, bool Duplicate)> SendDirectMessageAsync(string from, string to, string clientMessageId, string text, DateTimeOffset sentAtUtc, CancellationToken cancellationToken)
    {
        from = Normalize(from); to = Normalize(to);
        lock (gate)
        {
            var existing = messages.FirstOrDefault(message => message.From == from && message.To == to && message.ClientMessageId == clientMessageId);
            if (existing is not null) return ValueTask.FromResult<(DirectMessageDto?, bool)>((existing.ToDto(), true));
            var stored = new StoredMessage(++nextMessageId, from, to, clientMessageId, text, sentAtUtc);
            messages.Add(stored);
            var pair = Pair(from, to);
            var pairMessages = messages.Where(message => Pair(message.From, message.To) == pair).OrderBy(message => message.Id).ToArray();
            foreach (var old in pairMessages.Take(Math.Max(0, pairMessages.Length - 200))) messages.Remove(old);
            return ValueTask.FromResult<(DirectMessageDto?, bool)>((stored.ToDto(), false));
        }
    }

    public ValueTask<DirectMessagesPageDto> GetDirectMessagesAsync(string owner, string other, long? beforeMessageId, int limit, CancellationToken cancellationToken)
    {
        owner = Normalize(owner); other = Normalize(other); limit = Math.Clamp(limit, 1, 50);
        lock (gate)
        {
            var query = messages.Where(message => Pair(message.From, message.To) == Pair(owner, other));
            if (beforeMessageId is { } before) query = query.Where(message => message.Id < before);
            var selected = query.OrderByDescending(message => message.Id).Take(limit).Select(message => message.ToDto()).ToArray();
            return ValueTask.FromResult(new DirectMessagesPageDto(selected, selected.Length == limit ? selected[^1].MessageId : null));
        }
    }

    public ValueTask MarkDirectMessagesReadAsync(string owner, string other, CancellationToken cancellationToken)
    {
        owner = Normalize(owner); other = Normalize(other);
        lock (gate)
        {
            foreach (var message in messages.Where(message => message.From == other && message.To == owner)) message.Read = true;
        }
        return ValueTask.CompletedTask;
    }

    private static string Normalize(string handle) => PlayerIdentityService.NormalizeHandle(handle);
    private static (string A, string B) Pair(string first, string second) => string.CompareOrdinal(first, second) < 0 ? (first, second) : (second, first);

    private sealed class StoredMessage(long id, string from, string to, string clientMessageId, string text, DateTimeOffset sentAtUtc)
    {
        public long Id { get; } = id;
        public string From { get; } = from;
        public string To { get; } = to;
        public string ClientMessageId { get; } = clientMessageId;
        public string Text { get; } = text;
        public DateTimeOffset SentAtUtc { get; } = sentAtUtc;
        public bool Read { get; set; }
        public DirectMessageDto ToDto() => new(Id, From, To, Text, SentAtUtc);
    }
}
