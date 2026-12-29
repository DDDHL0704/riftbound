namespace Riftbound.Engine;

/// <summary>Connection presence is transport state, never a source of gameplay authority.</summary>
public sealed class PlayerConnections(TimeProvider? timeProvider = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private readonly object gate = new();
    private readonly Dictionary<string, RoomWatch> watchedRooms = new(StringComparer.Ordinal);

    public sealed record Disconnection(DateTimeOffset SinceUtc, long Timestamp);

    private sealed class RoomWatch(TimeSpan grace)
    {
        public readonly Dictionary<string, Disconnection?> Players = new(StringComparer.Ordinal);
        public bool Changed { get; set; }
        public TimeSpan Grace { get; } = grace;
    }

    public (IReadOnlyDictionary<string, Disconnection> Absent, bool Changed) WatchRoom(
        string roomId, IReadOnlyList<string> players, TimeSpan grace, bool consumeChange = false,
        Disconnection? initialDisconnection = null)
    {
        roomId = roomId.Trim().ToUpperInvariant();
        lock (gate)
        {
            var watch = GetOrAddRoomWatch(roomId, grace);
            foreach (var player in players)
            {
                var added = watch.Players.TryAdd(player, null);
                // Startup recovery can race with a reconnect and a later disconnect.
                if (initialDisconnection is { } startup && watch.Players[player] is null
                    && !connections.Values.Any(connection => connection == (player, roomId)))
                {
                    watch.Players[player] = startup;
                    watch.Changed = true;
                }
                else if (added)
                    UpdateRoomPresence(roomId, player);
            }

            var changed = watch.Changed;
            if (consumeChange) watch.Changed = false;
            return (watch.Players.Where(pair => pair.Value is not null)
                .ToDictionary(pair => pair.Key, pair => pair.Value!, StringComparer.Ordinal), changed);
        }
    }

    public Disconnection? DisconnectedSince(string roomId, string playerId)
    {
        lock (gate)
            return watchedRooms.GetValueOrDefault(roomId.Trim().ToUpperInvariant())?.Players.GetValueOrDefault(playerId);
    }

    private RoomWatch GetOrAddRoomWatch(string roomId, TimeSpan grace)
    {
        if (!watchedRooms.TryGetValue(roomId, out var watch))
            watchedRooms.Add(roomId, watch = new RoomWatch(grace));
        return watch;
    }

    public bool NeedsRankedRoomCheck(string roomId, long nowTimestamp)
    {
        roomId = roomId.Trim().ToUpperInvariant();
        lock (gate)
        {
            // A new room needs its initial watch. Leave pending notices for the worker to consume.
            if (!watchedRooms.TryGetValue(roomId, out var watch) || watch.Changed) return true;
            foreach (var absent in watch.Players.Values)
                if (absent is not null && clock.GetElapsedTime(absent.Timestamp, nowTimestamp) >= watch.Grace)
                    return true;
            return false;
        }
    }

    public void StopWatchingRoom(string roomId)
    {
        lock (gate) watchedRooms.Remove(roomId.Trim().ToUpperInvariant());
    }

    private void UpdateRoomPresence(string? roomId, string playerId)
    {
        if (roomId is null || !watchedRooms.TryGetValue(roomId, out var watch)
            || !watch.Players.TryGetValue(playerId, out var absent)) return;
        var connected = connections.Values.Any(connection => connection == (playerId, roomId));
        if (!connected && absent is null)
            watch.Players[playerId] = new(clock.GetUtcNow(), clock.GetTimestamp());
        // A late reconnect cannot erase an expired grace period between worker ticks.
        else if (connected && absent is not null && clock.GetElapsedTime(absent.Timestamp) < watch.Grace)
            watch.Players[playerId] = null;
        else
            return;
        watch.Changed = true;
    }

    private void SetConnection(string connectionId, string playerId, string? roomId)
    {
        connections.TryGetValue(connectionId, out var previous);
        connections[connectionId] = (playerId, roomId);
        if (previous.RoomId != roomId || (roomId is not null && previous.PlayerId != playerId))
        {
            UpdateRoomPresence(previous.RoomId, previous.PlayerId);
            UpdateRoomPresence(roomId, playerId);
        }
    }

    private string? RemoveConnection(string connectionId)
    {
        if (!connections.Remove(connectionId, out var existing)) return null;
        UpdateRoomPresence(existing.RoomId, existing.PlayerId);
        return existing.PlayerId;
    }
    private readonly Dictionary<string, (string PlayerId, string? RoomId)> connections = new(StringComparer.Ordinal);

    private readonly Dictionary<string, Action> abortConnection = new(StringComparer.Ordinal);

    private readonly Dictionary<string, int> joiningRooms = new(StringComparer.Ordinal);

    // Reserve the room until the join/reconnect has committed and recorded its live connection.
    public IDisposable BeginRoomEntry(string roomId)
    {
        var normalized = roomId.Trim().ToUpperInvariant();
        lock (gate)
            joiningRooms[normalized] = joiningRooms.GetValueOrDefault(normalized) + 1;
        return new RoomEntry(this, normalized);
    }

    public bool IsRoomInUse(string roomId)
    {
        var normalized = roomId.Trim().ToUpperInvariant();
        lock (gate)
            return joiningRooms.ContainsKey(normalized)
                || connections.Values.Any(connection => connection.RoomId == normalized);
    }

    private void EndRoomEntry(string roomId)
    {
        lock (gate)
        {
            if (joiningRooms[roomId] == 1) joiningRooms.Remove(roomId);
            else joiningRooms[roomId]--;
        }
    }

    private sealed class RoomEntry(PlayerConnections owner, string roomId) : IDisposable
    {
        public void Dispose() => owner.EndRoomEntry(roomId);
    }

    public void Register(string connectionId, string playerId, Action? abort = null)
    {
        lock (gate)
        {
            var normalized = PlayerIdentityService.NormalizeHandle(playerId);
            var room = connections.TryGetValue(connectionId, out var existing) && existing.PlayerId == normalized
                ? existing.RoomId : null;
            SetConnection(connectionId, normalized, room);
            if (abort is not null) abortConnection[connectionId] = abort;
        }
    }

    public bool TryEnterRoom(string connectionId, string playerId, string roomId, TimeSpan? watchGrace = null)
    {
        var normalizedPlayer = PlayerIdentityService.NormalizeHandle(playerId);
        var normalizedRoom = roomId.Trim().ToUpperInvariant();
        lock (gate)
        {
            // A kicked or disconnected connection cannot be re-added during room entry.
            if (!connections.TryGetValue(connectionId, out var existing) || existing.PlayerId != normalizedPlayer)
                return false;
            SetConnection(connectionId, existing.PlayerId, normalizedRoom);
            // Start or reset tracking atomically with an entry admitted by the tournament.
            if (watchGrace is { } grace)
                GetOrAddRoomWatch(normalizedRoom, grace).Players[existing.PlayerId] = null;
            return true;
        }
    }

    public void EnterRoom(string connectionId, string playerId, string roomId)
    {
        lock (gate)
        {
            SetConnection(connectionId, PlayerIdentityService.NormalizeHandle(playerId),
                roomId.Trim().ToUpperInvariant());
        }
    }

    public bool LeaveRoom(string connectionId, string expectedRoomId)
    {
        lock (gate)
        {
            // Keep the connection registered so the player can still use the lobby.
            if (connections.TryGetValue(connectionId, out var existing) && existing.RoomId is not null
                && existing.RoomId == expectedRoomId.Trim().ToUpperInvariant())
            {
                SetConnection(connectionId, existing.PlayerId, null);
                return true;
            }
            return false;
        }
    }

    public string? Disconnect(string connectionId)
    {
        lock (gate)
        {
            abortConnection.Remove(connectionId);
            return RemoveConnection(connectionId);
        }
    }

    public string[] Revoke(string playerId, string? exceptConnectionId = null)
    {
        lock (gate)
        {
            var ids = connections.Where(pair => pair.Value.PlayerId == playerId && pair.Key != exceptConnectionId)
                .Select(pair => pair.Key).ToArray();
            foreach (var id in ids) RemoveConnection(id);
            return ids;
        }
    }

    public void Abort(string connectionId)
    {
        Action? abort;
        lock (gate)
        {
            abortConnection.Remove(connectionId, out abort);
        }

        abort?.Invoke();
    }

    public bool IsConnected(string playerId)
    {
        lock (gate)
        {
            return connections.Values.Any(connection => connection.PlayerId == playerId);
        }
    }

    public bool IsInRoom(string playerId, string roomId)
    {
        lock (gate)
        {
            return connections.Values.Any(connection => connection.PlayerId == playerId && connection.RoomId == roomId);
        }
    }

    internal HashSet<(string PlayerId, string RoomId)> ConnectedRoomSeats()
    {
        lock (gate)
            return connections.Values.Where(c => c.RoomId is not null)
                .Select(c => (c.PlayerId, c.RoomId!)).ToHashSet();
    }

    public bool IsLobbyConnection(string connectionId, string playerId)
    {
        lock (gate)
            return connections.TryGetValue(connectionId, out var connection)
                && connection.PlayerId == playerId && connection.RoomId is null;
    }

    public bool IsConnectionInRoom(string connectionId, string roomId)
    {
        lock (gate)
            return connections.TryGetValue(connectionId, out var connection) && connection.RoomId == roomId;
    }
    public string[] ConnectedPlayers()
    {
        lock (gate) return connections.Values.Select(value => value.PlayerId).Distinct(StringComparer.Ordinal).ToArray();
    }

    public string[] ConnectionIdsFor(string playerId)
    {
        lock (gate) return connections.Where(pair => pair.Value.PlayerId == PlayerIdentityService.NormalizeHandle(playerId)).Select(pair => pair.Key).ToArray();
    }

    public string[] ConnectionIdsInRoom(string roomId)
    {
        var normalized = roomId.Trim().ToUpperInvariant();
        lock (gate) return connections.Where(pair => pair.Value.RoomId == normalized).Select(pair => pair.Key).ToArray();
    }

    public string[] RoomIdsFor(string playerId)
    {
        var normalized = PlayerIdentityService.NormalizeHandle(playerId);
        lock (gate)
            return connections.Values.Where(connection => connection.PlayerId == normalized)
                .Select(connection => connection.RoomId).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
    }

    public bool IsRegisteredConnection(string connectionId)
    {
        lock (gate) return connections.ContainsKey(connectionId);
    }
}
