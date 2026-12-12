using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Api.Hubs;

public sealed partial class GameHub
{
    public async Task<OnlinePlayersDto> ListOnlinePlayers()
    {
        if (AccountHandle is null) return new([], 0, ErrorCodes.AccountRequired);
        IReadOnlyList<PresenceDto> online;
        using (await EnterSocialLobbyAsync())
            online = socialLobby!.OnlinePlayers();

        var season = LadderRules.SeasonAt((clock ?? TimeProvider.System).GetUtcNow());
        var handles = online.Select(player => player.Handle).ToArray();
        var standings = ladder is null ? null : await ladder.GetStandingsAsync(season.Id, handles, Context.ConnectionAborted);
        var players = online.Select(player =>
        {
            var standing = standings?.GetValueOrDefault(player.Handle);
            var rating = standing?.Rating ?? LadderRules.StartingRating;
            return new OnlinePlayerDto(player.Handle, player.Status, standing?.AvatarCardNo,
                LadderRules.Tier(rating, standing?.Rank), rating);
        }).ToArray();
        return new(players, players.Length);
    }

    public async Task<ChatReceiptDto> SendLobbyChat(string clientMessageId, string text)
    {
        if (AccountHandle is not { } handle) return new(false, null, ErrorCodes.AccountRequired, "需要注册账号。");
        using var entry = await EnterSocialLobbyAsync();
        var (receipt, message) = lobbyChat!.Prepare(handle, clientMessageId, text);
        if (message is not null) await Clients.Group(SocialLobby.AllAccounts).LobbyChat(message);
        return receipt;
    }

    public LobbyChatHistoryDto GetLobbyChat() => AccountHandle is null
        ? new([], ErrorCodes.AccountRequired) : new(lobbyChat!.Recent());

    public async Task<InviteReceiptDto> InvitePlayer(string targetHandle, InviteOptionsDto options)
    {
        if (AccountHandle is not { } from) return InviteRejected(ErrorCodes.AccountRequired);
        var target = PlayerIdentityService.NormalizeHandle(targetHandle);
        if (target == from) return InviteRejected(ErrorCodes.CannotInviteSelf);
        if (options is null || !OpeningRules.IsValid(options.OpeningRule) || options.BestOf is not (1 or 3))
            return InviteRejected(ErrorCodes.InvalidPayload);

        using var operation = await sessions.EnterPlayerOperationAsync(Context.ConnectionAborted);
        using var entry = await EnterSocialLobbyAsync();
        var status = socialLobby!.Status(target);
        if (status == "OFFLINE") return InviteRejected(ErrorCodes.PlayerOffline);
        if (status != SocialLobby.Lobby || socialLobby.Status(from) != SocialLobby.Lobby)
            return InviteRejected(ErrorCodes.PlayerBusy);
        await socialLobby.ExpireInvitesAsync(Clients);
        if (socialLobby.HasOutgoingInvite(from)) return InviteRejected(ErrorCodes.InvitePending);

        var invite = socialLobby.AddInvite(from, target, options).Message;
        await Clients.Group(SocialLobby.AccountGroup(target)).Invite(invite);
        return new(true, invite.InviteId, invite.ExpiresAtUtc, null, null);
    }

    public Task<InviteResultDto> RespondInvite(string inviteId, bool accept) =>
        ResolveInviteAsync(inviteId, respond: true, accept);

    public Task<InviteResultDto> CancelInvite(string inviteId) =>
        ResolveInviteAsync(inviteId, respond: false, accept: false);

    private async Task<InviteResultDto> ResolveInviteAsync(string inviteId, bool respond, bool accept)
    {
        if (AccountHandle is not { } handle) return new(inviteId, null, ErrorCode: ErrorCodes.AccountRequired);
        using var operation = await sessions.EnterPlayerOperationAsync(Context.ConnectionAborted);
        var lobby = socialLobby!;
        SocialLobby.PendingInvite invite;
        using (await EnterSocialLobbyAsync())
        {
            await lobby.ExpireInvitesAsync(Clients);
            if (lobby.FindInvite(inviteId) is not { } found || handle != (respond ? found.To : found.Message.From))
                return new(inviteId, null, ErrorCode: ErrorCodes.InviteNotFound);
            invite = found;
            if (!accept)
                return await lobby.FinishInviteAsync(invite, respond ? "DECLINED" : "CANCELLED", Clients);
            invite.Accepting = true;
        }

        var roomId = RoomCodeGenerator.NewRoomId();
        var requested = invite.Message.Options;
        var options = (requested.BestOf == 3
            ? MatchSessionOptions.ForConstructedSeries(requested.OpeningRule)
            : MatchSessionOptions.ForOpeningRule(requested.OpeningRule)) with
        {
            Mode = MatchModes.Friend,
            RewindAllowed = true,
            PrivatePlayerIds = [invite.Message.From, invite.To]
        };
        PairedRoom room;
        try
        {
            // The invitation remains reserved until both seats commit.
            room = await sessions.CreatePairAsync(roomId, options, invite.Message.From, invite.To, CancellationToken.None);
        }
        catch (Exception exception)
        {
            using var entry = await EnterSocialLobbyAsync(CancellationToken.None);
            invite.Accepting = false;
            return new(inviteId, null, ErrorCode: exception is PairedSeatWriteException
                ? ErrorCodes.MatchmakingFailed : ErrorCodeFor(exception), ErrorMessage: "好友房创建失败。");
        }

        foreach (var participant in options.PrivatePlayerIds)
            await ClearQueuesAsync(participant, matchmakingQueue, rankedQueue);

        using (await EnterSocialLobbyAsync(CancellationToken.None))
        {
            foreach (var participant in options.PrivatePlayerIds)
                lobby.AssignRoom(participant, room.Session);
            var result = await lobby.FinishInviteAsync(invite, "ACCEPTED", Clients, roomId);
            foreach (var participant in options.PrivatePlayerIds)
                await lobby.RefreshAsync(participant, Clients);
            return result;
        }
    }

    private string? AccountHandle => Context.Items.TryGetValue(RegisteredAccountItemKey, out var handle)
        ? handle as string : null;

    private async ValueTask<IDisposable?> EnterSocialLobbyAsync(CancellationToken? cancellationToken = null) =>
        socialLobby is null ? null : await socialLobby.EnterAsync(cancellationToken ?? Context.ConnectionAborted);

    private static InviteReceiptDto InviteRejected(string code) => new(false, null, null, code, "邀请请求被拒绝。");
}
