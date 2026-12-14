namespace Riftbound.Engine;

/// <summary>Connection presence is transport state, never a source of gameplay authority.</summary>
public sealed class PlayerConnections
{
    private readonly object gate = new();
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
            connections[connectionId] = (normalized, room);
            if (abort is not null) abortConnection[connectionId] = abort;
        }
    }

    public bool TryEnterRoom(string connectionId, string playerId, string roomId)
    {
        var normalizedPlayer = PlayerIdentityService.NormalizeHandle(playerId);
        var normalizedRoom = roomId.Trim().ToUpperInvariant();
        lock (gate)
        {
            // A kicked or disconnected connection must never be registered by a room entry.
            if (!connections.TryGetValue(connectionId, out var existing) || existing.PlayerId != normalizedPlayer)
                return false;
            connections[connectionId] = (existing.PlayerId, normalizedRoom);
            return true;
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
                connections[connectionId] = (existing.PlayerId, null);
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
            return connections.Remove(connectionId, out var existing) ? existing.PlayerId : null;
        }
    }

    public string[] Revoke(string playerId, string? exceptConnectionId = null)
    {
        lock (gate)
        {
            var ids = connections.Where(pair => pair.Value.PlayerId == playerId && pair.Key != exceptConnectionId)
                .Select(pair => pair.Key).ToArray();
            foreach (var id in ids) connections.Remove(id);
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

    public bool IsRegisteredConnection(string connectionId)
    {
        lock (gate) return connections.ContainsKey(connectionId);
    }
}
