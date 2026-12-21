using System.Text.Json;
using Microsoft.Extensions.Logging;
using Npgsql;
using Riftbound.Contracts;
using Riftbound.Engine;

namespace Riftbound.Persistence;

public sealed record ReplayPlayer(string Seat, string PlayerId, string DisplayName);
public sealed record ReplayGame(int GameNumber, int FrameCount, string StartKind, string? WinnerSeat);
public sealed record ReplayDirectory(string RoomId, string ReplayId, string Mode, string Format, int BestOf,
    IReadOnlyList<ReplayPlayer> Players, string SelfSeat, IReadOnlyList<ReplayGame> Games);
public sealed record ReplayPageEntry(int Index, JsonElement Frame);
public sealed record ReplayPage(string RoomId, string ReplayId, int GameNumber, int From,
    IReadOnlyList<ReplayPageEntry> Frames, int? NextFrom)
{
    public string View => "self";
}

// Called with the authenticated account, never a player ID from the replay URL.
public sealed class MatchReplayReader(ILogger<MatchReplayReader> logger, NpgsqlDataSource? source = null,
    TimeProvider? clock = null)
{
    private readonly ReplayCache cache = new(clock ?? TimeProvider.System);
    private readonly ReplayRateLimit quota = new(clock ?? TimeProvider.System);
    private readonly SemaphoreSlim slot = new(1, 1);

    public Task<ReplayReadResult<ReplayDirectory>> DirectoryAsync(string roomId, string verifiedHandle,
        CancellationToken cancellationToken) =>
        ReadAsync<ReplayDirectory>(roomId, verifiedHandle, null, (_, room, index, _) =>
        {
            var games = index.Games.Select(g => new ReplayGame(g.GameNumber, g.Frames.Count,
                g.StartKind.ToString().ToLowerInvariant(),
                room.Players.FirstOrDefault(p => p.PlayerId == g.WinnerPlayerId)?.Seat)).ToArray();
            var directory = new ReplayDirectory(roomId, room.Owner.ReplayId, room.Mode, index.Format, index.BestOf,
                room.Players, room.Owner.Seat, games);
            return Task.FromResult(new ReplayReadResult<ReplayDirectory>(directory));
        }, cancellationToken);

    public Task<ReplayReadResult<ReplayPage>> PageAsync(string roomId, string verifiedHandle, string replayId,
        int gameNumber, int from, int limit = 4, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(replayId) || gameNumber < 1 || from < 0 || limit is < 1 or > 8)
            return Task.FromResult(new ReplayReadResult<ReplayPage>(null, ErrorCodes.InvalidPayload, "回放范围无效"));
        return ReadAsync<ReplayPage>(roomId, verifiedHandle, replayId, async (connection, room, index, token) =>
        {
            var game = index.Games.FirstOrDefault(game => game.GameNumber == gameNumber);
            if (game is null || from >= game.Frames.Count)
                return new(null, ErrorCodes.InvalidPayload, "回放范围无效");
            var page = new ReplayPageReader(roomId, room.Owner, game, from, limit, cache, logger);
            return await page.ReadAsync(connection, token);
        }, cancellationToken);
    }

    private async Task<ReplayReadResult<T>> ReadAsync<T>(string roomId, string verifiedHandle,
        string? replayId,
        Func<NpgsqlConnection, ReplayRoom, ReplayIndexData, CancellationToken, Task<ReplayReadResult<T>>> read,
        CancellationToken cancellationToken) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        var account = PlayerIdentityService.NormalizeHandle(verifiedHandle);
        if (account.Length == 0) return new(null, ErrorCodes.AuthenticationRequired, "请先登录");
        var retry = quota.RetryAfterSeconds(account);
        if (retry > 0) return new(null, ErrorCodes.RateLimited, "回放请求过于频繁", retry);
        if (source is null) return new(null, "REPLAY_UNAVAILABLE", "没有可播放的记录");

        // Never queue replay work behind a live match or occupy more than one
        // database connection. Keep this gate separate from every room lock.
        var memory = GC.GetGCMemoryInfo();
        if (memory.HighMemoryLoadThresholdBytes > 0 && memory.MemoryLoadBytes >= memory.HighMemoryLoadThresholdBytes)
            return Busy();
        if (!slot.Wait(0, cancellationToken)) return Busy();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var token = timeout.Token;
            await using var connection = await source.OpenConnectionAsync(token);
            // Recheck removal, result and seat ownership even on a cache hit.
            var access = await PostgresReplayStore.RoomAsync(connection, roomId, account, token);
            if (access.Value is not { } room) return new(null, access.ErrorCode, access.Message);
            if (replayId is not null && replayId != room.Owner.ReplayId)
                return new(null, "REPLAY_EXPIRED", "回放目录已更新");
            var index = cache.Index(room.Owner);
            if (index is null)
            {
                index = await PostgresReplayStore.IndexAsync(connection, room, token);
                if (!index.Games.Any(game => game.Frames.Count > 0))
                    return new(null, "REPLAY_UNAVAILABLE", "没有可播放的记录");
                cache.StoreIndex(room.Owner, index);
            }
            return await read(connection, room, index, token);
        }
        catch (Exception error) when (error is InvalidDataException or JsonException)
        {
            return ReplayRead.Failure<T>(roomId, logger, error);
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            logger.LogWarning("Replay read in room {RoomId} failed: {ErrorCode}", roomId, ErrorCodes.ServerBusy);
            return Busy();
        }
        finally
        {
            slot.Release();
        }

        static ReplayReadResult<T> Busy() => new(null, ErrorCodes.ServerBusy, "服务器繁忙，请稍后重试", 2);
    }
}
