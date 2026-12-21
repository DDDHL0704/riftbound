using Microsoft.AspNetCore.SignalR;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Api.Hubs;

public sealed partial class GameHub
{
    private static readonly DirectMessageChat DefaultDirectMessageChat = new(TimeProvider.System);

    // Reserve both accounts for writes so a rename cannot leave behind an old endpoint.
    public async Task<FriendReceiptDto> RequestFriend(string handle)
    {
        if (AccountHandle is not { } owner || socialStore is null)
            return new(false, null, ErrorCodes.AccountRequired, "需要注册账号。");
        var target = PlayerIdentityService.NormalizeHandle(handle);
        if (target == owner) return new(false, target, ErrorCodes.CannotInviteSelf, "不能添加自己。");
        IDisposable? operation = null;
        if (socialStore is InMemorySocialStore)
            operation = await PlayerOperations.BeginAsync(Context.ConnectionAborted, owner, target);
        FriendRequestResult result;
        try
        {
            if (!IsCurrentAccount(owner))
                return new(false, null, ErrorCodes.AccountRequired, "需要注册账号。");
            if (playerIdentity is null || !await playerIdentity.IsRegisteredAsync(target, Context.ConnectionAborted))
                return new(false, target, ErrorCodes.UnknownHandle, "找不到该账号。");
            result = await socialStore.RequestFriendAsync(owner, target,
                (clock ?? TimeProvider.System).GetUtcNow(), Context.ConnectionAborted);
        }
        finally
        {
            operation?.Dispose();
        }
        if (result == FriendRequestResult.UnknownHandle) return new(false, target, ErrorCodes.UnknownHandle, "找不到该账号。");
        if (result == FriendRequestResult.BecameFriends)
        {
            logger?.LogInformation("Friendship added {PlayerId} {FriendHandle}", owner, target);
            await Clients.Group(SocialLobby.AccountGroup(owner)).FriendAdded(new(target));
            await Clients.Group(SocialLobby.AccountGroup(target)).FriendAdded(new(owner));
        }
        else if (result == FriendRequestResult.Added)
        {
            await Clients.Group(SocialLobby.AccountGroup(target)).FriendRequest(new(owner));
        }
        return new(true, target, null, null);
    }

    public async Task<FriendReceiptDto> RespondFriend(string handle, bool accept)
    {
        if (AccountHandle is not { } owner || socialStore is null)
            return new(false, null, ErrorCodes.AccountRequired, "需要注册账号。");
        var target = PlayerIdentityService.NormalizeHandle(handle);
        IDisposable? operation = null;
        if (socialStore is InMemorySocialStore)
            operation = await PlayerOperations.BeginAsync(Context.ConnectionAborted, owner, target);
        FriendResponseResult changed;
        try
        {
            if (!IsCurrentAccount(owner))
                return new(false, null, ErrorCodes.AccountRequired, "需要注册账号。");
            changed = await socialStore.RespondFriendAsync(owner, target, accept, Context.ConnectionAborted);
        }
        finally
        {
            operation?.Dispose();
        }
        if (accept && changed == FriendResponseResult.NotFound) return new(false, target, ErrorCodes.UnknownHandle, "找不到该申请。");
        if (changed == FriendResponseResult.Accepted)
        {
            logger?.LogInformation("Friendship added {PlayerId} {FriendHandle}", owner, target);
            await Clients.Group(SocialLobby.AccountGroup(owner)).FriendAdded(new(target));
            await Clients.Group(SocialLobby.AccountGroup(target)).FriendAdded(new(owner));
        }
        return new(true, target, null, null);
    }

    public async Task<FriendReceiptDto> RemoveFriend(string handle)
    {
        if (AccountHandle is not { } owner || socialStore is null)
            return new(false, null, ErrorCodes.AccountRequired, "需要注册账号。");
        var target = PlayerIdentityService.NormalizeHandle(handle);
        IDisposable? operation = null;
        if (socialStore is InMemorySocialStore)
            operation = await PlayerOperations.BeginAsync(Context.ConnectionAborted, owner, target);
        bool removed;
        try
        {
            if (!IsCurrentAccount(owner))
                return new(false, null, ErrorCodes.AccountRequired, "需要注册账号。");
            removed = await socialStore.RemoveFriendAsync(owner, target, Context.ConnectionAborted);
        }
        finally
        {
            operation?.Dispose();
        }
        if (removed)
        {
            if (spectators is not null) await spectators.FriendshipRemovedAsync(owner, target);
            if (socialLobby is not null) await socialLobby.ForgetFriendAsync(owner, target);
            logger?.LogInformation("Friendship removed {PlayerId} {FriendHandle}", owner, target);
            await Clients.Group(SocialLobby.AccountGroup(owner)).FriendRemoved(new(target));
            await Clients.Group(SocialLobby.AccountGroup(target)).FriendRemoved(new(owner));
        }
        return new(true, target, null, null);
    }

    public async Task<FriendListDto> ListFriends()
    {
        if (AccountHandle is not { } owner || socialStore is null) return new([], ErrorCodes.AccountRequired);
        var revision = socialLobby?.FriendRevision;
        var rows = await socialStore.ListFriendsAsync(owner, Context.ConnectionAborted);
        var statuses = new Dictionary<string, string>(StringComparer.Ordinal);
        var entries = SpectatorEntries(owner);
        List<(string Friend, MatchSession Room)>? candidates = entries is null ? null : [];
        if (socialLobby is not null)
        {
            using var lobbyEntry = await socialLobby.EnterAsync(Context.ConnectionAborted);
            socialLobby.FollowFriends(owner, rows, revision);
            foreach (var row in rows) statuses[row.Handle] = socialLobby.FriendStatus(row.Handle, candidates);
        }
        var handles = rows.Select(row => row.Handle).ToArray();
        var (standings, names) = await ReadSocialListAsync(handles);
        var rooms = entries is not null && candidates is { Count: > 0 }
            ? await entries.FriendRoomsAsync(owner, candidates, Context.ConnectionAborted) : null;
        var result = new List<FriendDto>(rows.Count);
        foreach (var row in rows)
        {
            var standing = standings?.GetValueOrDefault(row.Handle);
            var rating = standing?.Rating ?? LadderRules.StartingRating;
            result.Add(new(row.Handle, statuses.GetValueOrDefault(row.Handle, "OFFLINE"), standing?.AvatarCardNo,
                LadderRules.Tier(rating, standing?.Rank), rating, row.Unread, names?.GetValueOrDefault(row.Handle) ?? row.Handle)
                { RoomId = rooms?.GetValueOrDefault(row.Handle) });
        }
        return new(result);
    }

    public async Task<FriendRequestsDto> ListFriendRequests()
    {
        if (AccountHandle is not { } owner || socialStore is null) return new([], [], ErrorCodes.AccountRequired);
        return await socialStore.ListFriendRequestsAsync(owner, Context.ConnectionAborted);
    }

    public async Task<DirectMessageReceiptDto> SendDirectMessage(string toHandle, string clientMessageId, string text)
    {
        if (AccountHandle is not { } owner || socialStore is null)
            return new(false, null, ErrorCodes.AccountRequired, "需要注册账号。");
        var target = PlayerIdentityService.NormalizeHandle(toHandle);
        IDisposable? operation = null;
        if (socialStore is InMemorySocialStore)
            operation = await PlayerOperations.BeginAsync(Context.ConnectionAborted, owner, target);
        DirectMessageReceiptDto receipt;
        DirectMessageDto? message;
        try
        {
            if (!IsCurrentAccount(owner))
                return new(false, null, ErrorCodes.AccountRequired, "需要注册账号。");
            (receipt, message) = await (directMessageChat ?? DefaultDirectMessageChat)
                .SendAsync(socialStore, owner, target, clientMessageId, text, Context.ConnectionAborted);
        }
        finally
        {
            operation?.Dispose();
        }
        if (message is not null)
            await Clients.Groups([SocialLobby.AccountGroup(owner), SocialLobby.AccountGroup(target)]).DirectMessage(message);
        return receipt;
    }

    public async Task<DirectMessagesPageDto> GetDirectMessages(string handle, long? beforeMessageId, int limit)
    {
        if (AccountHandle is not { } owner || socialStore is null)
            return new([], null, ErrorCodes.AccountRequired);
        var target = PlayerIdentityService.NormalizeHandle(handle);
        if (!await socialStore.AreFriendsAsync(owner, target, Context.ConnectionAborted))
            return new([], null, ErrorCodes.NotFriends);
        return await socialStore.GetDirectMessagesAsync(owner, target, beforeMessageId, Math.Clamp(limit, 1, 50), Context.ConnectionAborted);
    }

    public async Task<FriendReceiptDto> MarkDirectMessagesRead(string handle)
    {
        if (AccountHandle is not { } owner || socialStore is null)
            return new(false, null, ErrorCodes.AccountRequired, "需要注册账号。");
        var target = PlayerIdentityService.NormalizeHandle(handle);
        IDisposable? operation = null;
        if (socialStore is InMemorySocialStore)
            operation = await PlayerOperations.BeginAsync(Context.ConnectionAborted, owner, target);
        try
        {
            if (!IsCurrentAccount(owner))
                return new(false, null, ErrorCodes.AccountRequired, "需要注册账号。");
            if (!await socialStore.AreFriendsAsync(owner, target, Context.ConnectionAborted))
                return new(false, target, ErrorCodes.NotFriends, "只能读取好友私聊。");
            await socialStore.MarkDirectMessagesReadAsync(owner, target, Context.ConnectionAborted);
        }
        finally
        {
            operation?.Dispose();
        }
        return new(true, target, null, null);
    }

    private bool IsCurrentAccount(string expectedHandle) =>
        IsCurrentConnectionAuthenticated(out var currentHandle) && currentHandle == expectedHandle;
}
