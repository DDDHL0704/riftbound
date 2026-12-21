namespace Riftbound.Contracts;

public sealed record SpectatorResultDto<T>(T? Data, ErrorDto? Error) where T : class;
public sealed record SpectatorFrameDto(string RoomId, string WatchId, long Seq, bool Reset, ViewingFrameDto Frame);
public sealed record SpectatorLeftDto(string WatchId, bool Left);

// A viewing frame is shared by replay and live spectators. It never carries a
// player session, an action prompt, or the private setup fields of SnapshotDto.
public sealed record ViewingFrameDto(
    int GameNumber,
    string Phase,
    IReadOnlyDictionary<string, int>? Wins,
    ViewingSnapshotDto? Snapshot,
    IReadOnlyList<GameEvent> Events);

public sealed record ViewingSnapshotDto(
    long Tick,
    int TurnNumber,
    string ActivePlayerId,
    IReadOnlyDictionary<string, object?> Players,
    IReadOnlyDictionary<string, object?> Lanes,
    IReadOnlyList<object?> Stack,
    IReadOnlyDictionary<string, object?> Timing,
    string TurnState,
    SnapshotTableDto Table,
    string Format,
    int BestOf,
    string OpeningRule,
    MatchClockDto? Clock);
