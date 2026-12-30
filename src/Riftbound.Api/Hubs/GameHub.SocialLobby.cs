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

        var handles = online.Select(player => player.Handle).ToArray();
        var (standings, names) = await ReadSocialListAsync(handles);
        var players = online.Select(player =>
        {
            var standing = standings?.GetValueOrDefault(player.Handle);
            var rating = standing?.Rating ?? LadderRules.StartingRating;
            return new OnlinePlayerDto(player.Handle, player.Status, standing?.AvatarCardNo,
                LadderRules.Tier(rating, standing?.Rank), rating, names?.GetValueOrDefault(player.Handle) ?? player.Handle);
        }).ToArray();
        return new(players, players.Length);
    }

    // Both lists already contain only visible accounts. Do the two bulk reads outside the lobby lock.
    private async Task<(IReadOnlyDictionary<string, LadderStanding>? Standings, IReadOnlyDictionary<string, string>? Names)>
        ReadSocialListAsync(string[] handles)
    {
        if (handles.Length == 0) return (null, null);
        var season = LadderRules.SeasonAt((clock ?? TimeProvider.System).GetUtcNow());
        var standings = ladder is null ? null : await ladder.GetStandingsAsync(season.Id, handles, Context.ConnectionAborted);
        var names = playerIdentityStore is null ? null
            : await playerIdentityStore.GetDisplayNamesAsync(handles, Context.ConnectionAborted);
        return (standings, names);
    }

    public async Task<ChatReceiptDto> SendLobbyChat(string clientMessageId, string text)
    {
        if (AccountHandle is not { } handle) return new(false, null, ErrorCodes.AccountRequired, "需要注册账号。");
        using var entry = await EnterSocialLobbyAsync();
        var (receipt, message) = lobbyChat!.Prepare(handle, clientMessageId, text);
        // The receipt acknowledges history insertion. Observe delivery independently of the sender.
        if (message is not null)
            _ = ClientSends.ObserveAsync(() => Clients.Group(SocialLobby.AllAccounts).LobbyChat(message), logger);
        return receipt;
    }

    public LobbyChatHistoryDto GetLobbyChat() => AccountHandle is null
        ? new([], ErrorCodes.AccountRequired) : new(lobbyChat!.Recent());

    public async Task<InviteReceiptDto> InvitePlayer(string targetHandle, InviteOptionsDto options)
    {
        if (AccountHandle is not { } from) return InviteRejected(ErrorCodes.AccountRequired);
        var target = PlayerIdentityService.NormalizeHandle(targetHandle);
        if (target == from) return InviteRejected(ErrorCodes.CannotInviteSelf);
        if (options is null) return InviteRejected(ErrorCodes.InvalidPayload);
        try { options = PublicMatchCreation.InvitedRoom(options).InviteSettings; }
        catch (ArgumentException refused) { return new(false, null, null, ErrorCodes.InvalidPayload, refused.Message); }

        await using var sends = new ClientSends(logger);
        // Keep the recipient's policy stable without holding the lobby lock during a friendship lookup.
        using var operation = await PlayerOperations.BeginAsync(Context.ConnectionAborted, from, target);
        if (AccountHandle != from) return InviteRejected(ErrorCodes.AccountRequired);
        bool friendsOnly;
        using (await EnterSocialLobbyAsync())
            friendsOnly = socialLobby!.RequiresFriendInvite(target);
        if (friendsOnly && (socialStore is null || !await socialStore.AreFriendsAsync(from, target, Context.ConnectionAborted)))
            return new(false, null, null, ErrorCodes.NotFriends, "对方只接受好友的邀请。");

        using var entry = await EnterSocialLobbyAsync();
        operation.Dispose();
        if (CheckInvite(from, target, sends) is { } error) return InviteRejected(error);
        return SendInvite(sends, from, target, options);
    }

    public async Task<InviteReceiptDto> InviteRematch(string roomId)
    {
        if (AccountHandle is not { } from) return InviteRejected(ErrorCodes.AccountRequired);
        roomId = RoomIdentifiers.Canonicalize(roomId);
        InviteDto incoming;
        await using (var sends = new ClientSends(logger))
        using (await EnterSocialLobbyAsync())
        {
            // A history entry or a guessed room number is not a seat at the result screen.
            if (socialLobby!.RoomFor(from, Context.ConnectionId) is not MatchSession room || room.RoomId != roomId
                || playerConnections?.IsConnectionInRoom(Context.ConnectionId, roomId) == false)
                return InviteRejected(ErrorCodes.PlayerNotInRoom);
            var players = room.Players;
            if (room.Status != MatchStatuses.Finished || room.Mode == MatchModes.Practice
                || players.Count != 2 || !players.Contains(from))
                return InviteRejected(ErrorCodes.RematchUnavailable);
            var target = players.Single(player => player != from);
            if (CheckInvite(from, target, sends, rematch: true) is { } error) return InviteRejected(error);
            if (!AtResultScreen(target, roomId)) return InviteRejected(ErrorCodes.RematchUnavailable);

            if (socialLobby.IncomingRematch(target, from, roomId) is not { } reverse)
            {
                var rules = room.RematchOptions();
                var allowSpectators = socialLobby.RematchAllowsSpectators(room, from, target);
                return SendInvite(sends, from, target, room.InviteSettings with { AllowSpectators = allowSpectators },
                    new(roomId, rules.Format, rules.SetCode, rules.Packs, rules.TwoPlayerDraft, rules.DraftSets));
            }
            incoming = reverse;
        }

        // Crossing invitations mean both players agreed. Resolve the original ID through the same
        // reservation as an explicit acceptance, including a concurrent click from another tab.
        var result = await RespondInvite(incoming.InviteId, true);
        return new(result.Outcome == "ACCEPTED", incoming.InviteId, null, result.ErrorCode, result.ErrorMessage)
            { RoomId = result.RoomId };
    }

    private bool AtResultScreen(string handle, string roomId) =>
        socialLobby!.AtFinishedRoom(handle, roomId) && playerConnections?.IsInRoom(handle, roomId) != false;

    private string? CheckInvite(string from, string target, ClientSends sends, bool rematch = false)
    {
        var status = socialLobby!.Status(target);
        if (status == "OFFLINE") return ErrorCodes.PlayerOffline;
        if (!SocialLobby.AvailableForInvite(status, rematch) || !SocialLobby.AvailableForInvite(socialLobby.Status(from), rematch))
            return ErrorCodes.PlayerBusy;
        socialLobby.ExpireInvites(Clients, sends);
        return socialLobby.HasOutgoingInvite(from) ? ErrorCodes.InvitePending : null;
    }

    private InviteReceiptDto SendInvite(ClientSends sends, string from, string target, InviteOptionsDto options,
        RematchDto? rematch = null)
    {
        var invite = socialLobby!.AddInvite(from, target, options, rematch).Message;
        sends.Start(() => Clients.Group(SocialLobby.AccountGroup(target)).Invite(invite));
        return new(true, invite.InviteId, invite.ExpiresAtUtc, null, null);
    }

    public Task<InviteResultDto> RespondInvite(string inviteId, bool accept) =>
        ResolveInviteAsync(inviteId, respond: true, accept);

    public Task<InviteResultDto> CancelInvite(string inviteId) =>
        ResolveInviteAsync(inviteId, respond: false, accept: false);

    private bool CanAcceptInvite(SocialLobby.PendingInvite invite) =>
        SocialLobby.AvailableForInvite(socialLobby!.Status(invite.Message.From), invite.Message.Rematch is not null)
        && SocialLobby.AvailableForInvite(socialLobby.Status(invite.To), invite.Message.Rematch is not null)
        && (invite.Message.Rematch is not { } source
            || AtResultScreen(invite.Message.From, source.RoomId) && AtResultScreen(invite.To, source.RoomId));

    private async Task<InviteResultDto> ResolveInviteAsync(string inviteId, bool respond, bool accept)
    {
        if (AccountHandle is null) return new(inviteId, null, ErrorCode: ErrorCodes.AccountRequired);
        var lobby = socialLobby!;
        await using var sends = new ClientSends(logger);
        SocialLobby.PendingInvite invite;
        IDisposable? operation;
        bool allowSpectators;
        string[] participants;
        var waitingRooms = new List<(string Player, string Room)>();
        string handle;
        using (await EnterSocialLobbyAsync())
        {
            if (!IsCurrentConnectionAuthenticated(out handle))
                return new(inviteId, null, ErrorCode: ErrorCodes.AccountRequired);
            lobby.ExpireInvites(Clients, sends);
            if (lobby.FindInvite(inviteId) is not { Accepting: false } pending
                || handle != (respond ? pending.To : pending.Message.From))
                return new(inviteId, null, ErrorCode: ErrorCodes.InviteNotFound);

            if (!accept)
                return lobby.FinishInvite(pending, respond ? "DECLINED" : "CANCELLED", Clients, sends);

            // Reserve the invite while the seats are persisted outside the lobby lock.
            operation = PlayerOperations.TryBegin(pending.Message.From, pending.To);
            if (operation is null) return new(inviteId, null, ErrorCode: ErrorCodes.PlayerBusy);
            if (!CanAcceptInvite(pending) || playerConnections?.IsConnected(pending.Message.From) == false
                || !IsCurrentConnectionAuthenticated(out _))
            {
                operation.Dispose();
                return new(inviteId, null, ErrorCode: ErrorCodes.PlayerBusy);
            }
            invite = pending;
            participants = [invite.Message.From, invite.To];
            allowSpectators = invite.Message.Options.AllowSpectators;
            // Either player can turn off matching spectators while a rematch invitation is pending.
            if (invite.Message.Rematch is { } source)
            {
                allowSpectators &= lobby.FinishedRoom(handle, source.RoomId) is { } original
                    && lobby.RematchAllowsSpectators(original, invite.Message.From, invite.To);
                foreach (var player in participants)
                    if (lobby.WaitingRoomId(player) is { } waiting) waitingRooms.Add((player, waiting));
            }
            invite.Accepting = true;
        }

        var roomId = RoomCodeGenerator.NewRoomId();
        IMatchSession? session = null;
        try
        {
            var options = PublicMatchCreation.InvitedRoom(invite.Message.Options) with
            {
                RewindAllowed = true, PrivatePlayerIds = participants, AllowSpectators = allowSpectators
            };
            using var roomOperation = await sessions.RoomOperations.BeginAsync(CancellationToken.None,
                waitingRooms.Select(waiting => waiting.Room).Append(roomId).ToArray());
            if (waitingRooms.Count != 0)
            {
                // A third player may have taken the open seat before we got the room locks.
                using var check = await EnterSocialLobbyAsync(CancellationToken.None);
                if (!CanAcceptInvite(invite)) return new(inviteId, null, ErrorCode: ErrorCodes.PlayerBusy);
            }
            var room = await sessions.CreatePairAsync(roomId, options, invite.Message.From, invite.To, CancellationToken.None);
            session = room.Session;
            if (invite.Message.Options.TwoPlayerDraft)
                logger?.LogInformation("Created invited draft {RoomId} from {SourceRoomId} for {FirstPlayer} and {SecondPlayer}",
                    roomId, invite.Message.Rematch?.RoomId, invite.Message.From, invite.To);
            foreach (var (player, waiting) in waitingRooms)
                await LeaveAfterEntryAsync(waiting, player, sends, roomId);
            foreach (var participant in participants)
                ForgetQueues(participant, matchmakingQueue, rankedQueue);
            using var lobbyEntry = await EnterSocialLobbyAsync(CancellationToken.None);
            foreach (var participant in participants)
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
            if (code == ErrorCodes.DraftPoolUnplayable)
                return new(inviteId, null, ErrorCode: code, ErrorMessage: exception.Message);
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
                if (!CanAcceptInvite(invite))
                    lobby.FinishInvite(invite, "CANCELLED", Clients, sends);
            }
        }

        using var acceptedEntry = await EnterSocialLobbyAsync(CancellationToken.None);
        var result = lobby.FinishInvite(invite, "ACCEPTED", Clients, sends, roomId);
        foreach (var participant in participants)
            lobby.Refresh(participant, Clients, sends);
        return result;
    }

    private string? AccountHandle => IsCurrentConnectionAuthenticated(out var handle)
        && Context.Items.ContainsKey(RegisteredAccountItemKey) ? handle : null;

    private async ValueTask<IDisposable?> EnterSocialLobbyAsync(CancellationToken? cancellationToken = null) =>
        socialLobby is null ? null : await socialLobby.EnterAsync(cancellationToken ?? Context.ConnectionAborted);

    private static InviteReceiptDto InviteRejected(string code) => new(false, null, null, code,
        code == ErrorCodes.RematchUnavailable ? "整场结束且双方仍在原房间时才能再约。" : "邀请请求被拒绝。");
}
