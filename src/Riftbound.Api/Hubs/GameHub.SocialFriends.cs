using System.Globalization;
using Microsoft.AspNetCore.SignalR;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Api.Hubs;

public sealed partial class GameHub
{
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
            var ownerFriend = await BuildFriendAsync(owner, target);
            var targetFriend = await BuildFriendAsync(target, owner);
            await Clients.Group(SocialLobby.AccountGroup(owner)).FriendAdded(ownerFriend);
            await Clients.Group(SocialLobby.AccountGroup(target)).FriendAdded(targetFriend);
        }
        else if (result == FriendRequestResult.Added)
        {
            await Clients.Group(SocialLobby.AccountGroup(target)).FriendRequest(new(owner, (clock ?? TimeProvider.System).GetUtcNow()));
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
            var ownerFriend = await BuildFriendAsync(owner, target);
            var targetFriend = await BuildFriendAsync(target, owner);
            await Clients.Group(SocialLobby.AccountGroup(owner)).FriendAdded(ownerFriend);
            await Clients.Group(SocialLobby.AccountGroup(target)).FriendAdded(targetFriend);
        }
        return new(true, target, null, null);
    }

    public async Task<FriendReceiptDto> RemoveFriend(string handle)
    {
        if (AccountHandle is not { } owner || socialStore is null)
            return new(false, null, ErrorCodes.AccountRequired, "需要注册账号。");
        var target = PlayerIdentityService.NormalizeHandle(handle);
        await socialStore.RemoveFriendAsync(owner, target, Context.ConnectionAborted);
        var removed = new FriendDto(owner, "OFFLINE", null, "", 0, 0);
        await Clients.Group(SocialLobby.AccountGroup(owner)).FriendRemoved(removed with { Handle = target });
        await Clients.Group(SocialLobby.AccountGroup(target)).FriendRemoved(removed with { Handle = owner });
        return new(true, target, null, null);
    }

    public async Task<IReadOnlyList<FriendDto>> ListFriends()
    {
        if (AccountHandle is not { } owner || socialStore is null) return [];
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
        return result;
    }

    public async Task<FriendRequestsDto> ListFriendRequests()
    {
        if (AccountHandle is not { } owner || socialStore is null) return new([], []);
        return await socialStore.ListFriendRequestsAsync(owner, Context.ConnectionAborted);
    }

    public async Task<DirectMessageReceiptDto> SendDirectMessage(string toHandle, string clientMessageId, string text)
    {
        if (AccountHandle is not { } owner || socialStore is null)
            return new(false, null, ErrorCodes.AccountRequired, "需要注册账号。");
        var target = PlayerIdentityService.NormalizeHandle(toHandle);
        if (!await socialStore.AreFriendsAsync(owner, target, Context.ConnectionAborted))
            return new(false, null, ErrorCodes.NotFriends, "只能给好友发送私聊。");
        if (string.IsNullOrWhiteSpace(clientMessageId)) return new(false, null, ErrorCodes.InvalidPayload, "缺少消息编号。");
        var cleaned = RoomChat.Clean(text);
        if (new StringInfo(cleaned).LengthInTextElements is < 1 or > 40)
            return new(false, null, ErrorCodes.InvalidPayload, "消息须为 1 到 40 个字。");
        var (message, duplicate) = await socialStore.SendDirectMessageAsync(owner, target, clientMessageId, cleaned,
            (clock ?? TimeProvider.System).GetUtcNow(), Context.ConnectionAborted);
        if (message is null) return new(false, null, ErrorCodes.UnsupportedCommand, "私聊发送失败。");
        if (!duplicate)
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

    private async Task<FriendDto> BuildFriendAsync(string owner, string friend)
    {
        var profile = await ProfileAsync(friend);
        var unread = (await socialStore!.ListFriendsAsync(owner, Context.ConnectionAborted)).FirstOrDefault(row => row.Handle == friend)?.Unread ?? 0;
        return new(friend, socialLobby?.Status(friend) ?? "OFFLINE", profile.AvatarCardNo, profile.Tier, profile.Rating, unread);
    }

    private async Task<(string? AvatarCardNo, string Tier, int Rating)> ProfileAsync(string handle)
    {
        var season = LadderRules.SeasonAt((clock ?? TimeProvider.System).GetUtcNow());
        var standing = ladder is null ? null : (await ladder.GetStandingsAsync(season.Id, [handle], Context.ConnectionAborted)).GetValueOrDefault(handle);
        var rating = standing?.Rating ?? LadderRules.StartingRating;
        return (standing?.AvatarCardNo, LadderRules.Tier(rating, standing?.Rank), rating);
    }
}
