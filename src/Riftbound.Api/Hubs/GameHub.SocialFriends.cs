using System.Globalization;
using Microsoft.AspNetCore.SignalR;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Api.Hubs;

public sealed partial class GameHub
{
    private static readonly DirectMessageChat DefaultDirectMessageChat = new(TimeProvider.System);

    public async Task<FriendReceiptDto> RequestFriend(string handle)
    {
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
        var changed = await socialStore.RespondFriendAsync(owner, target, accept, Context.ConnectionAborted);
        if (changed == FriendResponseResult.NotFound) return new(false, target, ErrorCodes.UnknownHandle, "找不到该申请。");
        if (changed == FriendResponseResult.Accepted)
        {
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
        await socialStore.RemoveFriendAsync(owner, target, Context.ConnectionAborted);
        await Clients.Group(SocialLobby.AccountGroup(owner)).FriendRemoved(new(target));
        await Clients.Group(SocialLobby.AccountGroup(target)).FriendRemoved(new(owner));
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
        var result = new List<FriendDto>(rows.Count);
        foreach (var row in rows)
        {
            var profile = await ProfileAsync(row.Handle);
            result.Add(new(row.Handle, statuses.GetValueOrDefault(row.Handle, "OFFLINE"), profile.AvatarCardNo,
                profile.Tier, profile.Rating, row.Unread));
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
        if (!await socialStore.AreFriendsAsync(owner, target, Context.ConnectionAborted))
            return new(false, null, ErrorCodes.NotFriends, "只能给好友发送私聊。");
        var (receipt, isRetry) = (directMessageChat ?? DefaultDirectMessageChat).Prepare(owner, target, clientMessageId, text);
        if (!receipt.Accepted) return new(false, null, receipt.ErrorCode, receipt.ErrorMessage);
        var (message, duplicate, isFriend) = await socialStore.SendDirectMessageAsync(owner, target, clientMessageId, RoomChat.Clean(text),
            (clock ?? TimeProvider.System).GetUtcNow(), Context.ConnectionAborted);
        if (!isFriend) return new(false, null, ErrorCodes.NotFriends, "只能给好友发送私聊。");
        if (message is null) return new(false, null, ErrorCodes.UnsupportedCommand, "私聊发送失败。");
        if (!duplicate && !isRetry)
            await Clients.Groups([SocialLobby.AccountGroup(owner), SocialLobby.AccountGroup(target)]).DirectMessage(message);
        return new(true, message.MessageId, null, null);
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
        if (!await socialStore.AreFriendsAsync(owner, target, Context.ConnectionAborted))
            return new(false, target, ErrorCodes.NotFriends, "只能读取好友私聊。");
        await socialStore.MarkDirectMessagesReadAsync(owner, target, Context.ConnectionAborted);
        return new(true, target, null, null);
    }

    private async Task<(string? AvatarCardNo, string Tier, int Rating)> ProfileAsync(string handle)
    {
        var season = LadderRules.SeasonAt((clock ?? TimeProvider.System).GetUtcNow());
        var standing = ladder is null ? null : (await ladder.GetStandingsAsync(season.Id, [handle], Context.ConnectionAborted)).GetValueOrDefault(handle);
        var rating = standing?.Rating ?? LadderRules.StartingRating;
        return (standing?.AvatarCardNo, LadderRules.Tier(rating, standing?.Rank), rating);
    }
}
