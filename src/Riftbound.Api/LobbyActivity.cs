using System.Globalization;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Api;

public sealed class LobbyActivity(IMatchSessionRegistry sessions, IPublicMatchDirectory rooms,
    IMatchmakingQueue quick, RankedMatchmakingQueue ranked, ITournamentStore tournaments, TimeProvider clock)
{
    private sealed record Snapshot(LobbyStatsDto Stats, LobbyMatchesDto Matches, RoomPreviewDto[] Rooms);
    private readonly SemaphoreSlim gate = new(1, 1);
    private Snapshot? cached;

    public async ValueTask<LobbyStatsDto> GetStatsAsync(CancellationToken ct) =>
        (await ReadAsync(ct)).Stats;

    public async ValueTask<LobbyMatchesDto> GetMatchesAsync(CancellationToken ct) =>
        (await ReadAsync(ct)).Matches;

    public async ValueTask<RoomListDto> ListRoomsAsync(RoomListQueryDto query, string viewer, CancellationToken ct,
        SpectatorSubscriptions? spectators = null)
    {
        if (query is null || query.Limit is < 1 or > 100
            || query.Mode is not (null or MatchModes.Friend or MatchModes.Sealed)
            || query.Status is not (null or PublicMatchStatuses.Waiting or PublicMatchStatuses.Playing)
            || query.Mode == MatchModes.Friend && query.TwoPlayerDraft.HasValue)
            throw new MatchSessionException(ErrorCodes.InvalidPayload, "房间列表筛选条件或每页数量无效。");

        SortKey? after = query.Cursor is null ? null : ReadCursor(query);
        var snapshot = await ReadAsync(ct);
        var page = new List<RoomPreviewDto>(query.Limit);
        string? next = null;
        foreach (var room in snapshot.Rooms)
        {
            if (query.Mode is not null && query.Mode != room.Mode
                || query.Status is not null && query.Status != room.Status
                || query.TwoPlayerDraft.HasValue && query.TwoPlayerDraft != room.TwoPlayerDraft
                || after is { } key && Compare(Key(room), key) <= 0) continue;
            if (page.Count == query.Limit)
            {
                var last = Key(page[^1]);
                next = FormattableString.Invariant($"{Filter(query)}|{last.Group}|{last.Ticks}|{last.Id}");
                break;
            }
            // Compute viewer permissions only for this page, never on the shared snapshot.
            if (room.Status == PublicMatchStatuses.Waiting)
                page.Add(sessions.FindLobbyRoom(room.RoomId)?.CanJoinFromLobby(viewer) == true
                    ? room with { CanJoin = true } : room);
            else
                page.Add(spectators?.CanOfferRoom(room, viewer) == true ? room with { CanSpectate = true } : room);
        }
        return new(page, snapshot.Stats.UpdatedAt, next);
    }

    private readonly record struct SortKey(int Group, long Ticks, string Id);

    private static SortKey Key(RoomPreviewDto row) =>
        new(row.Status == PublicMatchStatuses.Waiting ? 0 : 1, row.CreatedAt!.Value.UtcTicks, row.RoomId);

    private static int Compare(SortKey a, SortKey b)
    {
        var group = a.Group.CompareTo(b.Group);
        if (group != 0) return group;
        var time = a.Ticks.CompareTo(b.Ticks);
        return time != 0 ? time : string.CompareOrdinal(a.Id, b.Id);
    }

    private static string Filter(RoomListQueryDto query) => $"{query.Mode}/{query.TwoPlayerDraft}/{query.Status}";

    private static SortKey ReadCursor(RoomListQueryDto query)
    {
        if (query.Cursor!.Length > 256 || query.Cursor.Split('|') is not [var filter, var group, var time, var id]
            || filter != Filter(query) || group is not ("0" or "1") || string.IsNullOrWhiteSpace(id)
            || id != RoomIdentifiers.Canonicalize(id)
            || query.Status is not null && (group == "0") != (query.Status == PublicMatchStatuses.Waiting)
            || !long.TryParse(time, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks > DateTimeOffset.MaxValue.UtcTicks)
            throw new MatchSessionException(ErrorCodes.InvalidPayload, "房间列表游标无效，请从第一页刷新。");
        return new(group == "0" ? 0 : 1, ticks, id);
    }

    // All three polls share committed positions. Only one request rebuilds an expired snapshot.
    private async ValueTask<Snapshot> ReadAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var now = clock.GetUtcNow().UtcDateTime;
            if (cached is not null && now < cached.Stats.UpdatedAt.AddSeconds(1)) return cached;

            var waiting = await rooms.WaitingRoomIdsAsync(ct);
            var rankedPlaying = 0;
            var quickPlaying = 0;
            var practice = 0;
            var matches = new List<LobbyMatchDto>();
            var rows = new List<RoomPreviewDto>();
            foreach (var session in sessions.LobbySessions())
            {
                // Only player-created rooms have public rows. Count queue games without reading their seats.
                switch (session.Mode)
                {
                    case MatchModes.Ranked when session.Status == MatchStatuses.InProgress: rankedPlaying++; break;
                    case MatchModes.Quick when session.Status == MatchStatuses.InProgress: quickPlaying++; break;
                    case MatchModes.Practice when session.Status == MatchStatuses.InProgress: practice++; break;
                    case MatchModes.Friend or MatchModes.Sealed:
                        var row = session.ReadLobbyRoom(out var match);
                        if (row is null || row.Status == PublicMatchStatuses.Waiting && !waiting.Contains(row.RoomId)) break;
                        rows.Add(row);
                        if (match is not null) matches.Add(match);
                        break;
                }
            }

            int Playing(string mode) => matches.Count(match => match.Mode == mode);
            int Waiting(string format) => rows.Count(room => room.Status == PublicMatchStatuses.Waiting
                && room.SeatPolicy == "open" && room.Format == format);
            var modes = new LobbyModesDto(
                new(ranked.QueuedCount, rankedPlaying),
                new(quick.QueuedCount, quickPlaying),
                new(Waiting(MatchFormats.Constructed), Playing(MatchModes.Friend)),
                new(Waiting(MatchFormats.Sealed), Playing(MatchModes.Sealed)),
                new(practice));
            var ordered = rows.OrderBy(Key, Comparer<SortKey>.Create(Compare)).ToArray();
            return cached = new(new(modes, new(tournaments.RegisteringCount), now), new(matches, now), ordered);
        }
        finally { gate.Release(); }
    }
}
