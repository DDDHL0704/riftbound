using Microsoft.AspNetCore.SignalR;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Api.Hubs;

public sealed partial class GameHub
{
    private static readonly DirectMessageChat DefaultDirectMessageChat = new(TimeProvider.System);

    // Social writes share the rename gate so a request already in flight
    // cannot put the old handle back after the account and its records move.
    public async Task<FriendReceiptDto> RequestFriend(string handle)
    {
        using var operation = await sessions.EnterPlayerOperationAsync(Context.ConnectionAborted);
        if (AccountHandle is not { } owner || socialStore is null)
            return new(false, null, ErrorCodes.AccountRequired, "需要注册账号。");
        var target = PlayerIdentityService.NormalizeHandle(handle);
        if (target == owner) return new(false, target, ErrorCodes.CannotInviteSelf, "不能添加自己。");
        if (playerIdentity is null || !await playerIdentity.IsRegisteredAsync(target, Context.ConnectionAborted))
            return new(false, target, ErrorCodes.UnknownHandle, "找不到该账号。");
        var result = await socialStore.RequestFriendAsync(owner, target, (clock ?? TimeProvider.System).GetUtcNow(), Context.ConnectionAborted);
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
        using var operation = await sessions.EnterPlayerOperationAsync(Context.ConnectionAborted);
        if (AccountHandle is not { } owner || socialStore is null)
            return new(false, null, ErrorCodes.AccountRequired, "需要注册账号。");
        var target = PlayerIdentityService.NormalizeHandle(handle);
        var changed = await socialStore.RespondFriendAsync(owner, target, accept, Context.ConnectionAborted);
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
        using var operation = await sessions.EnterPlayerOperationAsync(Context.ConnectionAborted);
        if (AccountHandle is not { } owner || socialStore is null)
            return new(false, null, ErrorCodes.AccountRequired, "需要注册账号。");
        var target = PlayerIdentityService.NormalizeHandle(handle);
        if (await socialStore.RemoveFriendAsync(owner, target, Context.ConnectionAborted))
        {
            logger?.LogInformation("Friendship removed {PlayerId} {FriendHandle}", owner, target);
            await Clients.Group(SocialLobby.AccountGroup(owner)).FriendRemoved(new(target));
            await Clients.Group(SocialLobby.AccountGroup(target)).FriendRemoved(new(owner));
        }
        return new(true, target, null, null);
    }

    public async Task<FriendListDto> ListFriends()
    {
        if (AccountHandle is not { } owner || socialStore is null) return new([], ErrorCodes.AccountRequired);
        var rows = await socialStore.ListFriendsAsync(owner, Context.ConnectionAborted);
        var statuses = new Dictionary<string, string>(StringComparer.Ordinal);
        if (socialLobby is not null)
        {
            using var lobbyEntry = await socialLobby.EnterAsync(Context.ConnectionAborted);
            foreach (var row in rows) statuses[row.Handle] = socialLobby.Status(row.Handle);
        }
        var handles = rows.Select(row => row.Handle).ToArray();
        var season = LadderRules.SeasonAt((clock ?? TimeProvider.System).GetUtcNow());
        var standings = ladder is null || handles.Length == 0 ? null
            : await ladder.GetStandingsAsync(season.Id, handles, Context.ConnectionAborted);
        var result = new List<FriendDto>(rows.Count);
        foreach (var row in rows)
        {
            var standing = standings?.GetValueOrDefault(row.Handle);
            var rating = standing?.Rating ?? LadderRules.StartingRating;
            result.Add(new(row.Handle, statuses.GetValueOrDefault(row.Handle, "OFFLINE"), standing?.AvatarCardNo,
                LadderRules.Tier(rating, standing?.Rank), rating, row.Unread));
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
        using var operation = await sessions.EnterPlayerOperationAsync(Context.ConnectionAborted);
        if (AccountHandle is not { } owner || socialStore is null)
            return new(false, null, ErrorCodes.AccountRequired, "需要注册账号。");
        var target = PlayerIdentityService.NormalizeHandle(toHandle);
        var (receipt, message) = await (directMessageChat ?? DefaultDirectMessageChat)
            .SendAsync(socialStore, owner, target, clientMessageId, text, Context.ConnectionAborted);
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
        using var operation = await sessions.EnterPlayerOperationAsync(Context.ConnectionAborted);
        if (AccountHandle is not { } owner || socialStore is null)
            return new(false, null, ErrorCodes.AccountRequired, "需要注册账号。");
        var target = PlayerIdentityService.NormalizeHandle(handle);
        if (!await socialStore.AreFriendsAsync(owner, target, Context.ConnectionAborted))
            return new(false, target, ErrorCodes.NotFriends, "只能读取好友私聊。");
        await socialStore.MarkDirectMessagesReadAsync(owner, target, Context.ConnectionAborted);
        return new(true, target, null, null);
    }
}
