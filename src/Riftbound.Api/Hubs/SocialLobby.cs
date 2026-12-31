using Microsoft.AspNetCore.SignalR;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Api.Hubs;

public sealed class SocialLobby(TimeProvider clock, ILogger<SocialLobby>? logger = null)
{
    internal const string AllAccounts = "accounts:authenticated";
    internal const string Lobby = "LOBBY";
    private const string Offline = "OFFLINE";
    private const string Matchmaking = "MATCHMAKING";
    private const string Busy = "BUSY";
    private const string Waiting = "WAITING";
    private const string InMatch = "IN_MATCH";
    private static readonly TimeSpan InviteLifetime = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<string, Account> accounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PendingInvite> invites = new(StringComparer.Ordinal);

    // Serialize in-memory presence and invite changes across tabs and background matchmaking.
    internal async ValueTask<IDisposable> EnterAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        return new LobbyLock(gate);
    }

    private sealed class LobbyLock(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }

    internal static string AccountGroup(string handle) => $"account:{Uri.EscapeDataString(handle)}";

    internal int OnlineCount { get; private set; }

    // This subscription only routes empty refresh hints. Never use it for disclosure or admission.
    private readonly Dictionary<string, HashSet<string>> followers = new(StringComparer.Ordinal);
    private long friendRevision;
    internal long FriendRevision => Volatile.Read(ref friendRevision);

    internal void FollowFriends(string owner, IReadOnlyList<FriendRecord> friends, long? revision)
    {
        if (revision != FriendRevision || !accounts.TryGetValue(owner, out var account)) return;
        var current = friends.Select(f => f.Handle).ToHashSet(StringComparer.Ordinal);
        foreach (var previous in account.Following)
            if (!current.Contains(previous)) Unfollow(owner, previous);
        foreach (var friend in current)
        {
            if (!followers.TryGetValue(friend, out var audience))
                followers.Add(friend, audience = new(StringComparer.Ordinal));
            audience.Add(owner);
        }
        account.Following = current;
    }

    private void Unfollow(string owner, string friend)
    {
        if (followers.TryGetValue(friend, out var audience) && audience.Remove(owner) && audience.Count == 0)
            followers.Remove(friend);
    }

    internal async Task ForgetFriendAsync(string handle, string? other = null)
    {
        using var entry = await EnterAsync(CancellationToken.None);
        // Don't let an older in-flight ListFriends restore a removed or renamed handle.
        Interlocked.Increment(ref friendRevision);
        if (other is null)
        {
            if (followers.Remove(handle, out var audience))
                foreach (var viewer in audience) accounts[viewer].Following.Remove(handle);
        }
        else
        {
            accounts.GetValueOrDefault(handle)?.Following.Remove(other);
            accounts.GetValueOrDefault(other)?.Following.Remove(handle);
            Unfollow(handle, other);
            Unfollow(other, handle);
        }
    }

    internal void NotifyFriends(IEnumerable<string> changed, IHubClients<IGameClient> clients, ClientSends sends)
    {
        var audience = new HashSet<string>(StringComparer.Ordinal);
        foreach (var player in changed)
            if (followers.TryGetValue(player, out var viewers)) audience.UnionWith(viewers);
        if (audience.Count == 0) return;
        var groups = audience.Select(AccountGroup).ToArray();
        sends.Start(() => clients.Groups(groups).FriendActivityChanged());
    }

    internal IReadOnlyList<PresenceDto> OnlinePlayers() =>
        accounts.Where(entry => entry.Value.Privacy.ShowInOnlineList).OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => new PresenceDto(entry.Key, entry.Value.Presence.PublicStatus)).ToArray();

    internal string Status(string handle) => accounts.TryGetValue(handle, out var account) ? account.Presence.Status : Offline;

    internal string FriendStatus(string handle, List<(string Friend, MatchSession Room)>? candidates)
    {
        if (!accounts.TryGetValue(handle, out var account)) return Offline;
        var status = account.Presence.Status;
        if (status == InMatch && candidates is not null)
        {
            // A second tab may be waiting at a different table. Include the assigned seat before the player enters.
            foreach (var room in account.Tables)
                candidates.Add((handle, room));
        }
        return status;
    }

    internal IMatchSession? RoomFor(string handle, string connection) =>
        accounts.GetValueOrDefault(handle)?.Rooms.GetValueOrDefault(connection);

    internal IMatchSession? FinishedRoom(string handle, string roomId) =>
        accounts.GetValueOrDefault(handle)?.Rooms.Values.FirstOrDefault(
            room => room is { Status: MatchStatuses.Finished } && room.RoomId == roomId);

    internal bool AtFinishedRoom(string handle, string roomId) => FinishedRoom(handle, roomId) is not null;

    internal bool RequiresFriendInvite(string handle) =>
        accounts.GetValueOrDefault(handle)?.Privacy.InvitesFrom == InvitePolicies.Friends;

    internal bool RematchAllowsSpectators(IMatchSession source, string first, string second) =>
        source.Mode is MatchModes.Quick or MatchModes.Ranked
            ? accounts.GetValueOrDefault(first)?.Privacy.FriendsMaySpectate == true
                && accounts.GetValueOrDefault(second)?.Privacy.FriendsMaySpectate == true
            : source.AllowSpectators;

    internal async Task ApplyPrivacyAsync(string handle, PlayerPrivacyDto privacy, IHubClients<IGameClient> clients, ClientSends sends)
    {
        using var entry = await EnterAsync(CancellationToken.None);
        if (accounts.TryGetValue(handle, out var account))
        {
            var changed = account.Privacy.FriendsMaySpectate != privacy.FriendsMaySpectate;
            account.Privacy = privacy;
            Refresh(handle, clients, sends);
            if (!changed) return;
        }
        // Either seat can disable the table, including a disconnected player editing their settings.
        var players = accounts.Values.SelectMany(a => a.Tables)
            .Where(r => r.Mode is MatchModes.Quick or MatchModes.Ranked && r.IsUnfinished && r.HasStartedGame)
            .Distinct().Select(r => r.Players).Where(seats => seats.Contains(handle)).SelectMany(seats => seats);
        NotifyFriends(players, clients, sends);
    }

    internal bool Connect(string handle, string connection, PlayerPrivacyDto privacy, IMatchSession? assignedRoom = null)
    {
        if (!accounts.TryGetValue(handle, out var account))
            accounts.Add(handle, account = new Account(privacy));
        if (!account.Rooms.TryAdd(connection, null)) return false;
        if (assignedRoom is not null) account.AssignedRoom = assignedRoom;
        return true;
    }

    internal async Task ConnectAsync(string handle, string connection, IHubClients<IGameClient> clients)
    {
        await using var sends = new ClientSends(logger);
        using var entry = await EnterAsync(CancellationToken.None);
        if (Connect(handle, connection, new())) Refresh(handle, clients, sends);
    }

    internal async Task DisconnectAsync(string handle, string connection, IHubClients<IGameClient> clients)
    {
        await using var sends = new ClientSends(logger);
        using var entry = await EnterAsync(CancellationToken.None);
        if (!accounts.TryGetValue(handle, out var account) || !account.Rooms.Remove(connection)) return;
        if (account.Rooms.Count > 0)
        {
            Refresh(handle, clients, sends);
            return;
        }
        accounts.Remove(handle);
        foreach (var friend in account.Following) Unfollow(handle, friend);
        NotifyFriends([handle], clients, sends);
        if (account.PublishedStatus is not null)
        {
            OnlineCount--;
            sends.Start(() => clients.Group(AllAccounts).Presence(new(handle, Offline)));
        }
        EndInvites(handle, "OFFLINE", clients, sends);
    }

    internal void SetRoom(string handle, string connection, IMatchSession? session)
    {
        if (!accounts.TryGetValue(handle, out var account) || !account.Rooms.ContainsKey(connection)) return;
        account.Rooms[connection] = session;
        if (session is { Status: not MatchStatuses.Finished }) account.AssignedRoom = null;
    }

    internal bool ClearRoomIfMatches(string handle, string connection, string roomId)
    {
        if (!accounts.TryGetValue(handle, out var account)
            || !account.Rooms.TryGetValue(connection, out var session)
            || session is null
            || !string.Equals(session.RoomId, roomId, StringComparison.Ordinal))
            return false;

        SetRoom(handle, connection, null);
        return true;
    }

    internal void ClearClosedRoom(string handle, string roomId)
    {
        if (!accounts.TryGetValue(handle, out var account)) return;
        // A tab may stay in the lobby indefinitely, or have already switched to a new table.
        if (account.AssignedRoom?.RoomId == roomId) account.AssignedRoom = null;
        foreach (var (connection, room) in account.Rooms)
            if (room?.RoomId == roomId) account.Rooms[connection] = null;
    }

    internal async ValueTask ApplyMatchmakingAsync(MatchmakingQueueResult result, bool ranked, IMatchSession? session)
    {
        // The queue calls this before releasing either account. A delayed push cannot change these flags.
        using var entry = await EnterAsync(CancellationToken.None);
        if (result.OpponentPlayerId is { } opponent)
        {
            ClearMatchmaking(result.PlayerId);
            ClearMatchmaking(opponent);
            if (session is not null)
            {
                AssignRoom(result.PlayerId, session);
                AssignRoom(opponent, session);
            }
        }
        else
        {
            SetQueue(result.PlayerId, ranked, result.State == MatchmakingStates.Queued);
        }
    }

    internal async Task PublishMatchmakingAsync(MatchmakingQueueResult result, IHubClients<IGameClient> clients)
    {
        await using var sends = new ClientSends(logger);
        using var entry = await EnterAsync(CancellationToken.None);
        if (result.OpponentPlayerId is { } opponent) Refresh(opponent, clients, sends);
        Refresh(result.PlayerId, clients, sends);
    }

    internal void ClearMatchmaking(string handle)
    {
        SetQueue(handle, ranked: false, queued: false);
        SetQueue(handle, ranked: true, queued: false);
    }

    private void SetQueue(string handle, bool ranked, bool queued)
    {
        if (!accounts.TryGetValue(handle, out var account)) return;
        if (ranked) account.Ranked = queued;
        else account.Quick = queued;
    }

    internal void AssignRoom(string handle, IMatchSession? session)
    {
        if (accounts.TryGetValue(handle, out var account)) account.AssignedRoom = session;
    }

    internal void Refresh(string handle, IHubClients<IGameClient> clients, ClientSends sends)
    {
        if (!accounts.TryGetValue(handle, out var account)) return;
        var (status, publicStatus, roomId) = account.Presence;
        if (account.FriendPresence != (status, roomId))
        {
            account.FriendPresence = (status, roomId);
            NotifyFriends([handle], clients, sends);
        }
        // Leaving the result screen keeps LOBBY status. Only the last tab at that table ends a rematch.
        if (status == Lobby && invites.Count != 0) EndInvites(handle, "CANCELLED", clients, sends, leftRoomOnly: true);
        // Withdraw a previously visible row once. Hidden accounts still leave invitations when busy.
        var visible = account.Privacy.ShowInOnlineList ? publicStatus : null;
        if (visible != account.PublishedStatus)
        {
            if (visible is null) OnlineCount--;
            else if (account.PublishedStatus is null) OnlineCount++;
            account.PublishedStatus = visible;
            if (visible is not null && roomId is not null)
                logger?.LogInformation("Lobby presence {Status} in room {RoomId} for {PlayerId}", visible, roomId, handle);
            sends.Start(() => clients.Group(AllAccounts).Presence(new(handle, visible ?? Offline)));
        }
        if (status != Lobby && invites.Count != 0) EndInvites(handle, "CANCELLED", clients, sends);
    }

    internal PendingInvite AddInvite(string from, string to, InviteOptionsDto options, RematchDto? rematch = null)
    {
        var invite = new PendingInvite(new(Guid.NewGuid().ToString("N"), from, options, clock.GetUtcNow() + InviteLifetime)
            { Rematch = rematch }, to);
        invites.Add(invite.Message.InviteId, invite);
        logger?.LogInformation("Invite started {From} {To} {InviteId} from room {SourceRoomId}",
            from, to, invite.Message.InviteId, rematch?.RoomId);
        return invite;
    }

    internal bool HasOutgoingInvite(string handle) => invites.Values.Any(invite => invite.Message.From == handle);

    internal PendingInvite? FindInvite(string? inviteId) => inviteId is null ? null : invites.GetValueOrDefault(inviteId);

    internal InviteDto? IncomingRematch(string from, string to, string roomId) =>
        invites.Values.FirstOrDefault(invite => invite.To == to && invite.Message.From == from
            && invite.Message.Rematch?.RoomId == roomId)?.Message;

    internal void ExpireInvites(IHubClients<IGameClient> clients, ClientSends sends)
    {
        var now = clock.GetUtcNow();
        foreach (var invite in invites.Values.Where(invite => !invite.Accepting && invite.Message.ExpiresAtUtc <= now).ToArray())
            FinishInvite(invite, "EXPIRED", clients, sends);
    }

    private void EndInvites(string handle, string outcome, IHubClients<IGameClient> clients, ClientSends sends, bool leftRoomOnly = false)
    {
        var now = clock.GetUtcNow();
        foreach (var invite in invites.Values.Where(invite => !invite.Accepting && (invite.Message.From == handle || invite.To == handle)).ToArray())
        {
            if (leftRoomOnly && (invite.Message.Rematch is not { } source || AtFinishedRoom(handle, source.RoomId))) continue;
            FinishInvite(invite, invite.Message.ExpiresAtUtc <= now ? "EXPIRED" : outcome, clients, sends);
        }
    }

    internal InviteResultDto FinishInvite(PendingInvite invite, string outcome,
        IHubClients<IGameClient> clients, ClientSends sends, string? roomId = null)
    {
        invites.Remove(invite.Message.InviteId);
        logger?.LogInformation("Invite ended {From} {To} {InviteId} {Outcome} {RoomId}",
            invite.Message.From, invite.To, invite.Message.InviteId, outcome, roomId);
        var result = new InviteResultDto(invite.Message.InviteId, outcome, roomId);
        string[] groups = [AccountGroup(invite.Message.From), AccountGroup(invite.To)];
        sends.Start(() => clients.Groups(groups).InviteResult(result));
        return result;
    }

    internal sealed record PendingInvite(InviteDto Message, string To)
    {
        public bool Accepting { get; set; }
    }

    private sealed class Account(PlayerPrivacyDto privacy)
    {
        public PlayerPrivacyDto Privacy { get; set; } = privacy;
        public Dictionary<string, IMatchSession?> Rooms { get; } = new(StringComparer.Ordinal);
        public IMatchSession? AssignedRoom { get; set; }
        public IEnumerable<MatchSession> Tables => Rooms.Values.Prepend(AssignedRoom).OfType<MatchSession>().Distinct();
        public HashSet<string> Following { get; set; } = new(StringComparer.Ordinal);
        public (string? Status, string? RoomId) FriendPresence { get; set; }
        public bool Quick { get; set; }
        public bool Ranked { get; set; }
        public string? PublishedStatus { get; set; }

        // Invitations and friends use Status. Public lists and broadcasts share the same reduced view.
        public (string Status, string PublicStatus, string? RoomId) Presence
        {
            get
            {
                // Matchmaking and accepted invitations reserve both seats before either player joins.
                if (AssignedRoom is { IsUnfinished: true } assigned) return Playing(assigned);

                string? waitingRoom = null;
                foreach (var room in Rooms.Values)
                {
                    if (room is not { IsUnfinished: true }) continue;
                    // Practice waits for a bot. A match on another tab takes priority over a solo room.
                    if (room is { Mode: MatchModes.Friend or MatchModes.Sealed, Status: MatchStatuses.Seating, Players.Count: 1 })
                        waitingRoom = room.RoomId;
                    else
                        return Playing(room);
                }
                if (waitingRoom is not null) return (Waiting, Waiting, waitingRoom);
                return Quick || Ranked ? (Matchmaking, Busy, null) : (Lobby, Lobby, null);

                static (string, string, string) Playing(IMatchSession room) =>
                    (InMatch, room.Mode is MatchModes.Friend or MatchModes.Sealed ? InMatch : Busy, room.RoomId);
            }
        }
    }
}

internal sealed class InviteExpiryService(SocialLobby lobby, IHubContext<GameHub, IGameClient> hub, TimeProvider clock,
    ILogger<InviteExpiryService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var sends = new ClientSends(logger);
                using var entry = await lobby.EnterAsync(stoppingToken);
                lobby.ExpireInvites(hub.Clients, sends);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Invite expiry failed.");
            }
        }
    }
}
