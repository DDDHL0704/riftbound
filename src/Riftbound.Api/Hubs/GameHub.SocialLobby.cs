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
        if (AccountHandle is null) return new(inviteId, null, ErrorCode: ErrorCodes.AccountRequired);
        var lobby = socialLobby!;
        SocialLobby.PendingInvite invite;
        IDisposable? operation;
        string handle;
        using (await EnterSocialLobbyAsync())
        {
            if (!IsCurrentConnectionAuthenticated(out handle))
                return new(inviteId, null, ErrorCode: ErrorCodes.AccountRequired);
            await lobby.ExpireInvitesAsync(Clients);
            if (lobby.FindInvite(inviteId) is not { Accepting: false } pending
                || handle != (respond ? pending.To : pending.Message.From))
                return new(inviteId, null, ErrorCode: ErrorCodes.InviteNotFound);

            if (!accept)
                return await lobby.FinishInviteAsync(pending, respond ? "DECLINED" : "CANCELLED", Clients);

            // Reserve the invite while the seats are persisted outside the lobby lock.
            operation = PlayerOperations.TryBegin(pending.Message.From, pending.To);
            if (operation is null || playerConnections?.IsConnected(pending.Message.From) == false
                || !IsCurrentConnectionAuthenticated(out _))
            {
                operation?.Dispose();
                return new(inviteId, null, ErrorCode: ErrorCodes.PlayerBusy);
            }
            invite = pending;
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
        IMatchSession? session = null;
        try
        {
            using var roomOperation = await sessions.RoomOperations.BeginAsync(CancellationToken.None, roomId);
            var room = await sessions.CreatePairAsync(roomId, options, invite.Message.From, invite.To, CancellationToken.None);
            session = room.Session;
            foreach (var participant in options.PrivatePlayerIds)
                ForgetQueues(participant, matchmakingQueue, rankedQueue);
            using var lobbyEntry = await EnterSocialLobbyAsync(CancellationToken.None);
            foreach (var participant in options.PrivatePlayerIds)
            {
                lobby.ClearMatchmaking(participant);
                lobby.AssignRoom(participant, session);
            }
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or PairedSeatWriteException)
        {
            var code = exception is PairedSeatWriteException ? ErrorCodes.MatchmakingFailed : ErrorCodeFor(exception);
            if (code == ErrorCodes.ServerBusy)
                logger?.LogWarning("Rejected new room {RoomId} for {PlayerId} with {ErrorCode}", roomId, handle, code);
            return new(inviteId, null, ErrorCode: code,
                ErrorMessage: code == ErrorCodes.ServerBusy ? RoomCapacity.BusyMessage : "好友房创建失败。");
        }
        finally
        {
            operation.Dispose();
            if (session is null)
            {
                using var entry = await EnterSocialLobbyAsync(CancellationToken.None);
                invite.Accepting = false;
                if (lobby.Status(invite.Message.From) != SocialLobby.Lobby || lobby.Status(invite.To) != SocialLobby.Lobby)
                    await lobby.FinishInviteAsync(invite, "CANCELLED", Clients);
            }
        }

        using var acceptedEntry = await EnterSocialLobbyAsync(CancellationToken.None);
        var result = await lobby.FinishInviteAsync(invite, "ACCEPTED", Clients, roomId);
        foreach (var participant in options.PrivatePlayerIds)
            await lobby.RefreshAsync(participant, Clients);
        return result;
    }

    private string? AccountHandle => IsCurrentConnectionAuthenticated(out var handle)
        && Context.Items.ContainsKey(RegisteredAccountItemKey) ? handle : null;

    private async ValueTask<IDisposable?> EnterSocialLobbyAsync(CancellationToken? cancellationToken = null) =>
        socialLobby is null ? null : await socialLobby.EnterAsync(cancellationToken ?? Context.ConnectionAborted);

    private static InviteReceiptDto InviteRejected(string code) => new(false, null, null, code, "邀请请求被拒绝。");
}
