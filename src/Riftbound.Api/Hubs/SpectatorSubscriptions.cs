using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.SignalR;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Api.Hubs;

// Internal only. Never serialize the session, account, or transport binding into a receipt.
internal sealed class SpectatorWatch(string connectionId, string viewer, MatchSession room)
{
    internal string Id { get; } = Guid.NewGuid().ToString("N");
    internal string ConnectionId => connectionId;
    internal string Viewer => viewer;
    internal MatchSession Room => room;
    internal MatchSession.SpectatorFeed Feed { get; } = room.CreateSpectatorFeed();
    internal long Baseline { get; set; }
}

public sealed class SpectatorSubscriptions(
    IMatchSessionRegistry sessions, PlayerConnections connections, IPlayerIdentityStore identities, ISocialStore social,
    IHubContext<GameHub, IGameClient> hub, ILogger<SpectatorSubscriptions> logger, ITournamentStore? tournaments = null)
{
    private readonly object gate = new();
    private readonly Dictionary<string, SpectatorWatch> byConnection = new(StringComparer.Ordinal);
    // Zero is also a revision. Retain it across an empty room, without pinning evicted sessions.
    private readonly ConditionalWeakTable<IMatchSession, Audience> audiences = new();
    private sealed class Audience
    {
        public readonly Dictionary<string, int> Tabs = new(StringComparer.Ordinal);
        public long Revision;
    }

    // Serialize a friend's permission read + registration with post-commit rechecks for either
    // player. These locks are private to spectators, never the ones used to resolve commands.
    private readonly KeyedOperations permissions = new(PlayerIdentityService.NormalizeHandle);

    internal bool IsWatching(string connectionId)
    {
        lock (gate) return byConnection.ContainsKey(connectionId);
    }

    internal SpectatorCountDto Count(IMatchSession room)
    {
        lock (gate)
            return audiences.TryGetValue(room, out var audience)
                ? new(room.RoomId, audience.Tabs.Count, audience.Revision) : new(room.RoomId, 0, 0);
    }

    internal async Task<SpectatorFrameDto> JoinAsync(string connectionId, string viewer, string roomId, string? password,
        CancellationToken token)
    {
        // FindAsync only looks at live sessions. Watching must never load a save or claim a seat.
        if (await sessions.FindAsync(RoomIdentifiers.Normalize(roomId), token) is not MatchSession room)
            throw new MatchSessionException(ErrorCodes.MatchNotFound, "找不到房间。");
        RequireEligible(room, viewer);
        if (room.HasPassword)
            await sessions.VerifySpectatorPasswordAsync(room, viewer, password, token);
        return Start(await AdmitAsync(connectionId, viewer, room, null, token));
    }

    internal async Task<SpectatorFrameDto> SyncAsync(string connectionId, string viewer, string watchId, CancellationToken token)
    {
        SpectatorWatch watch;
        lock (gate)
        {
            if (!byConnection.TryGetValue(connectionId, out var current) || current.Id != watchId || current.Viewer != viewer)
                throw NotJoined();
            watch = current;
        }
        // Only this existing subscription to the same live session has already passed its password check.
        try { return Start(await AdmitAsync(connectionId, viewer, watch.Room, watch, token)); }
        // A committed terminal frame may still be on its way. Let its sender finish the subscription.
        catch (MatchSessionException ex) when (ex.Code != ErrorCodes.MatchFinished)
        {
            Remove(connectionId, watchId, "revoked");
            throw;
        }
    }

    private sealed record Admission(SpectatorWatch Watch, MatchSession.SpectatorUpdate Position, bool Created);

    private async Task<Admission> AdmitAsync(string connectionId, string viewer, MatchSession room,
        SpectatorWatch? expected, CancellationToken token)
    {
        var players = room.Players.ToArray();
        using var permission = IsMatchmade(room) ? await permissions.BeginAsync(token, players) : null;
        TournamentState? tournament = null;
        try
        {
            if (permission is not null &&
                !await AllowsMatchmadeAsync(viewer, players, await identities.ReadPrivacyAsync(players, token), token))
                throw Disabled();
            // Never claim a seat, record arrival or restore a saved room to watch a tournament.
            if (room.Mode == MatchModes.Tournament && tournaments is not null && room.TournamentId is { } id)
                tournament = await tournaments.FindAsync(id, token);
        }
        catch (Exception ex) when (ex is DbException or TimeoutException)
        {
            logger.LogWarning("Spectator access unavailable in room {RoomId} ({ErrorType})", room.RoomId, ex.GetType().Name);
            throw new MatchSessionException(ErrorCodes.ServerBusy, "暂时无法确认观战权限。");
        }

        var changes = new Changes();
        Admission admission;
        // Use the same viewer lock as seat entry and sign-out only for the final role change.
        using (await sessions.AccountOperations.BeginAsync(token, viewer))
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (!connections.IsLobbyConnection(connectionId, viewer)) throw NotJoined();
            RequireEligible(room, viewer, resuming: expected is not null);
            if (room.Mode == MatchModes.Tournament && !IsLiveTable(tournament, room)) throw Disabled();
            byConnection.TryGetValue(connectionId, out var previous);
            if (expected is not null && previous != expected) throw NotJoined();
            var reuse = previous?.Room == room && previous.Viewer == viewer;
            var watch = reuse ? previous! : new SpectatorWatch(connectionId, viewer, room);
            // Attach at exactly the position returned to the caller. A failed join keeps the old subscription.
            var position = watch.Feed.Capture();
            watch.Baseline = position.Seq;
            admission = new(watch, position, !reuse);
            if (!reuse)
            {
                if (previous is not null) Detach(previous, "replaced", changes);
                byConnection.Add(connectionId, watch);
                var audience = audiences.GetOrCreateValue(room);
                var tabs = audience.Tabs.GetValueOrDefault(viewer);
                audience.Tabs[viewer] = tabs + 1;
                if (tabs == 0) changes.CountChanged(room, audience);
            }
        }
        Publish(changes);
        return admission;
    }

    private SpectatorFrameDto Start(Admission admission)
    {
        var (watch, position, created) = admission;
        SpectatorFrameDto baseline;
        try { baseline = Project(watch, position); }
        catch (Exception ex)
        {
            logger.LogWarning("Could not project initial spectator frame in room {RoomId} ({ErrorType})",
                watch.Room.RoomId, ex.GetType().Name);
            Remove(watch.ConnectionId, watch.Id, "interrupted");
            throw new MatchSessionException(ErrorCodes.ServerBusy, "暂时无法加载观战画面。");
        }
        lock (gate)
            if (byConnection.GetValueOrDefault(watch.ConnectionId) != watch) throw NotJoined();
        if (created) _ = SendFramesAsync(watch);
        return baseline;
    }

    private static SpectatorFrameDto Project(SpectatorWatch watch, MatchSession.SpectatorUpdate position)
    {
        var frame = position.Frame.Value;
        // A reset replaces all animations, including events from a skipped backlog.
        if (position.Reset && frame.Events.Count != 0) frame = frame with { Events = [] };
        return new(watch.Room.RoomId, watch.Id, position.Seq, position.Reset, frame);
    }

    private async Task SendFramesAsync(SpectatorWatch watch)
    {
        var reason = "interrupted";
        try
        {
            await foreach (var update in watch.Feed.Updates.ReadAllAsync())
            {
                var message = Project(watch, update);
                lock (gate)
                {
                    if (byConnection.GetValueOrDefault(watch.ConnectionId) != watch) return;
                    if (update.Seq <= watch.Baseline) continue;
                }
                // One sender per connection. Only this spectator waits for transport backpressure.
                await hub.Clients.Client(watch.ConnectionId).SpectatorFrame(message).WaitAsync(TimeSpan.FromSeconds(10));
                if (update.Finished)
                {
                    reason = "finished";
                    break;
                }
            }
        }
        catch (TimeoutException) { reason = "slowClient"; }
        catch (Exception ex)
        {
            logger.LogWarning("Spectator stream interrupted in room {RoomId} ({ErrorType})",
                watch.Room.RoomId, ex.GetType().Name);
        }
        finally { Remove(watch.ConnectionId, watch.Id, reason); }
    }

    // The list can offer a password challenge. Only JoinAsync verifies it and creates a subscription.
    internal bool CanOfferRoom(RoomPreviewDto row, string viewer) =>
        row.Mode is MatchModes.Friend or MatchModes.Sealed && row.Phase is "playing" or "betweenGames"
        && sessions.FindLobbyRoom(row.RoomId) is { } room && room.Mode == row.Mode
        && EligibilityError(room, viewer) is null;

    internal bool CanOfferTournament(TournamentState state, string roomId, string viewer) =>
        sessions.FindLobbyRoom(roomId) is { Mode: MatchModes.Tournament } room
        && EligibilityError(room, viewer) is null && IsLiveTable(state, room);

    private bool IsLiveTable(TournamentState? state, MatchSession room) =>
        state is not null && state.Id == room.TournamentId && state.Settings.AllowSpectators != false
        && sessions.FindLobbyRoom(room.RoomId) == room && room.HasStartedGame
        && TournamentHubService.CurrentRoom(state, room.RoomId) is
            { OpenedAt: not null, FirstEnteredAt: not null, SecondEnteredAt: not null };

    internal async Task<Dictionary<string, string>> FriendRoomsAsync(string viewer,
        List<(string Friend, MatchSession Room)> candidates, CancellationToken token)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var matches = candidates.Where(c => IsMatchmade(c.Room) && EligibilityError(c.Room, viewer) is null)
            .GroupBy(c => c.Room).ToArray();
        if (matches.Length == 0) return result;

        IReadOnlyDictionary<string, PlayerPrivacyDto> settings;
        try
        {
            var handles = matches.SelectMany(group => group.Key.Players).Distinct(StringComparer.Ordinal).ToArray();
            settings = await identities.ReadPrivacyAsync(handles, token);
        }
        catch (Exception ex) when (ex is DbException or TimeoutException)
        {
            logger.LogWarning("Friend spectator settings unavailable ({ErrorType})", ex.GetType().Name);
            return result;
        }
        foreach (var group in matches)
        {
            var room = group.Key;
            if (sessions.FindLobbyRoom(room.RoomId) != room || EligibilityError(room, viewer) is not null) continue;
            var players = room.Players;
            foreach (var (friend, _) in group)
                if (await AllowsMatchmadeAsync(viewer, players, settings, token, friend))
                    result.TryAdd(friend, room.RoomId);
        }
        return result;
    }

    private static void RequireEligible(MatchSession room, string viewer, bool resuming = false)
    {
        if (EligibilityError(room, viewer, resuming) is { } error)
            throw new MatchSessionException(error.Code, error.Message);
    }

    private static ErrorDto? EligibilityError(MatchSession room, string viewer, bool resuming = false)
    {
        if (room.Mode is not (MatchModes.Friend or MatchModes.Sealed or MatchModes.Quick or MatchModes.Ranked or MatchModes.Tournament))
            return new(ErrorCodes.SpectatingUnsupported, "该模式暂不支持观战。");
        if (room.Status == MatchStatuses.Finished)
            return new(ErrorCodes.MatchFinished, "对局已结束。");
        if (!room.IsUnfinished) return new(ErrorCodes.MatchNotFound, "找不到房间。");
        var players = room.Players;
        if (players.Contains(viewer)) return new(ErrorCodes.PlayerInMatch, "请回到自己的席位。");
        if (players.Count != 2 || !resuming && !room.HasStartedGame)
            return new(ErrorCodes.MatchNotStarted, "对局尚未开始。");
        if (!IsMatchmade(room) && !room.AllowSpectators) return new(ErrorCodes.SpectatingDisabled, "当前不能观战。");
        return null;
    }

    private static bool IsMatchmade(MatchSession room) => room.Mode is MatchModes.Quick or MatchModes.Ranked;
    private static MatchSessionException Disabled() => new(ErrorCodes.SpectatingDisabled, "当前不能观战。");
    private static MatchSessionException NotJoined() => new(ErrorCodes.SpectatorNotJoined, "请重新进入观战。");

    private static bool BothAllow(IReadOnlyList<string> players, IReadOnlyDictionary<string, PlayerPrivacyDto> settings) =>
        players.Count == 2 && players.All(player => settings.GetValueOrDefault(player)?.FriendsMaySpectate == true);

    // ListFriendsAsync already confirmed the relation. Admission and sync always read it afresh.
    private async ValueTask<bool> AllowsMatchmadeAsync(string viewer, IReadOnlyList<string> players,
        IReadOnlyDictionary<string, PlayerPrivacyDto> settings, CancellationToken token, string? confirmedFriend = null) =>
        BothAllow(players, settings) && (confirmedFriend is not null
            ? players.Contains(confirmedFriend) : await IsFriendAsync(viewer, players, token));

    private async Task<bool> IsFriendAsync(string viewer, IReadOnlyList<string> players, CancellationToken token) =>
        await social.AreFriendsAsync(viewer, players[0], token) || await social.AreFriendsAsync(viewer, players[1], token);

    internal Task RecheckFriendSpectatorsAsync(string player) => RecheckAsync(player, null);

    internal Task FriendshipRemovedAsync(string first, string second) => RecheckAsync(first, second);

    private async Task RecheckAsync(string first, string? second)
    {
        using var permission = await permissions.BeginAsync(default, second is null ? [first] : [first, second]);
        SpectatorWatch[] affected;
        lock (gate)
            affected = byConnection.Values.Where(w => IsMatchmade(w.Room) &&
                (second is null ? w.Room.Players.Contains(first)
                    : w.Viewer == second && w.Room.Players.Contains(first)
                        || w.Viewer == first && w.Room.Players.Contains(second))).ToArray();
        if (affected.Length == 0) return;

        // Setting changes affect the whole table. On a deletion the viewer may still be a
        // friend of the other player. Check that relation only once across all of their tabs.
        var revoked = new List<SpectatorWatch>();
        try
        {
            var players = affected.SelectMany(w => w.Room.Players).Distinct().ToArray();
            var settings = await identities.ReadPrivacyAsync(players, default);
            foreach (var group in affected.GroupBy(w => w.Room))
            {
                var seats = group.Key.Players;
                if (!BothAllow(seats, settings)
                    || second is not null && !await IsFriendAsync(group.First().Viewer, seats, default))
                    revoked.AddRange(group);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning("Spectator permission recheck failed ({ErrorType}), revoking affected subscriptions",
                ex.GetType().Name);
            revoked = [.. affected];
        }
        var changes = new Changes();
        lock (gate)
            foreach (var watch in revoked)
                if (byConnection.GetValueOrDefault(watch.ConnectionId) == watch)
                    Detach(watch, "revoked", changes);
        Publish(changes);
    }

    internal void Leave(string connectionId, string watchId) => Remove(connectionId, watchId, null);
    internal void Disconnect(string connectionId, bool revoked = false) => Remove(connectionId, null, revoked ? "revoked" : null);

    private void Remove(string connectionId, string? watchId, string? reason)
    {
        Changes changes;
        lock (gate)
        {
            if (!byConnection.TryGetValue(connectionId, out var watch) || watchId is not null && watch.Id != watchId) return;
            changes = new();
            Detach(watch, reason, changes);
        }
        Publish(changes);
    }

    internal void EndRoom(string roomId, string reason)
    {
        var changes = new Changes();
        lock (gate)
        {
            foreach (var watch in byConnection.Values.Where(w => w.Room.RoomId == roomId).ToArray())
                Detach(watch, reason, changes);
        }
        Publish(changes);
    }

    private void Detach(SpectatorWatch watch, string? reason, Changes changes)
    {
        byConnection.Remove(watch.ConnectionId);
        watch.Feed.Dispose();
        var audience = audiences.GetOrCreateValue(watch.Room);
        if (--audience.Tabs[watch.Viewer] == 0)
        {
            audience.Tabs.Remove(watch.Viewer);
            changes.CountChanged(watch.Room, audience);
        }
        if (reason is not null) changes.Ended.Add((watch, reason));
    }

    private sealed class Changes
    {
        public readonly Dictionary<MatchSession, SpectatorCountDto> Counts = [];
        public readonly List<(SpectatorWatch Watch, string Reason)> Ended = [];

        public void CountChanged(MatchSession room, Audience audience) =>
            Counts[room] = new(room.RoomId, audience.Tabs.Count, ++audience.Revision);
    }

    // Remove access synchronously. Delivery runs outside the lock and a slow connection
    // cannot hold up a command, account revocation or a room close.
    private void Publish(Changes changes)
    {
        foreach (var (room, count) in changes.Counts)
            _ = NotifyAsync(room.RoomId, () => hub.Clients.Groups(
                room.Players.Select(p => GameHub.PlayerGroup(room.RoomId, p)).ToArray()).SpectatorCountChanged(count));
        foreach (var (watch, reason) in changes.Ended)
            _ = NotifyAsync(watch.Room.RoomId, () => hub.Clients.Client(watch.ConnectionId)
                .SpectatorEnded(new(watch.Room.RoomId, watch.Id, reason)));
    }

    private async Task NotifyAsync(string roomId, Func<Task> send)
    {
        try { await send(); }
        catch (Exception ex)
        {
            logger.LogWarning("Could not send spectator notification in room {RoomId} ({ErrorType})", roomId, ex.GetType().Name);
        }
    }
}
