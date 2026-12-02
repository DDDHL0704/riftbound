namespace Riftbound.Engine;

/// <summary>Connection presence is transport state, never a source of gameplay authority.</summary>
public sealed class PlayerConnections
{
    private readonly object gate = new();
    private readonly Dictionary<string, (string PlayerId, string? RoomId)> connections = new(StringComparer.Ordinal);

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

    public void Register(string connectionId, string playerId)
    {
        lock (gate)
        {
            var normalized = PlayerIdentityService.NormalizeHandle(playerId);
            var room = connections.TryGetValue(connectionId, out var existing) && existing.PlayerId == normalized
                ? existing.RoomId : null;
            connections[connectionId] = (normalized, room);
        }
    }

    public void EnterRoom(string connectionId, string playerId, string roomId)
    {
        lock (gate)
        {
            connections[connectionId] = (PlayerIdentityService.NormalizeHandle(playerId), roomId.Trim().ToUpperInvariant());
        }
    }

    public void LeaveRoom(string connectionId)
    {
        lock (gate)
        {
            // Keep the connection registered so the player can still use the lobby.
            if (connections.TryGetValue(connectionId, out var existing) && existing.RoomId is not null)
                connections[connectionId] = (existing.PlayerId, null);
        }
    }

    public string? Disconnect(string connectionId)
    {
        lock (gate)
        {
            return connections.Remove(connectionId, out var existing) ? existing.PlayerId : null;
        }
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
}
