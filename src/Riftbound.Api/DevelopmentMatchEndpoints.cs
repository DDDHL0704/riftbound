using Riftbound.Engine;
using Riftbound.Contracts;
using Riftbound.Persistence;

namespace Riftbound.Api;

public static class DevelopmentMatchEndpoints
{
    public static IEndpointRouteBuilder MapDevelopmentMatchEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/dev/players/{playerId}/unfinished-matches", ListAsync);
        endpoints.MapPost("/dev/matches/{roomId}/resume", ResumeAsync);
        return endpoints;
    }

    private static async Task<IResult> ListAsync(string playerId, IHostEnvironment environment,
        IServiceProvider services, CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment()) return Results.NotFound();
        var normalizedPlayerId = PlayerIdentityService.NormalizeHandle(playerId);
        if (normalizedPlayerId.Length == 0) return Error(400, "PLAYER_ID_REQUIRED", "请提供玩家名称。");
        var store = services.GetService<PostgresDevelopmentMatchStore>();
        if (store is null) return Error(503, "PERSISTENCE_UNAVAILABLE", "续开列表需要已配置的 PostgreSQL 存档。");
        var matches = await store.ListUnfinishedForPlayerAsync(normalizedPlayerId, cancellationToken).ConfigureAwait(false);
        return Results.Ok(matches.Select(match => new DevelopmentMatchListItem(
            match.RoomId,
            match.Status,
            match.UpdatedAt,
            match.Players,
            match.CanResume(normalizedPlayerId),
            match.ResumeErrorFor(normalizedPlayerId))).ToArray());
    }

    private static async Task<IResult> ResumeAsync(string roomId, ResumeDevelopmentMatchRequest request,
        IHostEnvironment environment, IServiceProvider services, IMatchSessionRegistry sessions, IRuleEngine ruleEngine,
        CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment()) return Results.NotFound();
        var playerId = PlayerIdentityService.NormalizeHandle(request.PlayerId);
        if (playerId.Length == 0) return Error(400, "PLAYER_ID_REQUIRED", "请提供玩家名称。");
        var store = services.GetService<PostgresDevelopmentMatchStore>();
        if (store is null) return Error(503, "PERSISTENCE_UNAVAILABLE", "续开需要已配置的 PostgreSQL 存档。");
        var source = await store.FindUnfinishedAsync(roomId.Trim(), cancellationToken).ConfigureAwait(false);
        if (source is null) return Error(404, "MATCH_NOT_FOUND", "找不到该未结束对局。");
        if (!source.HasParticipant(playerId))
            return Error(403, "NOT_A_PARTICIPANT", "只有原对局参与者可以续开。");
        if (!source.CanResume(playerId))
            return Error(409, source.ResumeError ?? "SNAPSHOT_INCOMPATIBLE", "该对局快照无法由当前版本读取。");

        var newRoomId = RoomCodeGenerator.NewRoomId();
        var state = source.State! with
        {
            RoomId = newRoomId,
            RuleInputs = RuleInputIdentity.Current
        };
        try
        {
            var snapshots = ResolutionResult.BuildSnapshots(state);
            var prompts = ResolutionResult.BuildPrompts(state);
            var views = state.Seats.Keys.ToDictionary(player => player, player => new RecoveredPlayerView(
                player, state.Tick, 0, snapshots[player], state.Tick, 0, prompts[player]), StringComparer.Ordinal);
            var spectator = MatchReplayRedactor.BuildSpectatorFrame(newRoomId, state.Tick, 0, [], state);
            var invalidState = MatchRecoveryValidator.Validate(newRoomId, 0, [], [], views, state, state.Tick, spectator);
            if (invalidState.Count > 0)
                return Error(409, "SNAPSHOT_INCOMPATIBLE", "该对局快照不符合当前版本的状态结构。");
            _ = new MatchSession(state, ruleEngine, NoopMatchJournal.Instance);
            await store.CreateResumeBaselineAsync(state, cancellationToken).ConfigureAwait(false);
            var session = await sessions.CreateDevelopmentResumeAsync(newRoomId, state, cancellationToken).ConfigureAwait(false);
            var playerSession = await session.EnsurePlayerAsync(playerId, cancellationToken).ConfigureAwait(false);
            return Results.Ok(new ResumeDevelopmentMatchResponse(newRoomId, source.RoomId, playerSession));
        }
        catch (MatchSessionException exception)
        {
            return Error(409, exception.Code, exception.Message);
        }
        catch (System.Text.Json.JsonException)
        {
            return Error(409, "SNAPSHOT_INCOMPATIBLE", "该对局快照无法由当前版本读取。");
        }
        catch (ArgumentException)
        {
            return Error(409, "SNAPSHOT_INCOMPATIBLE", "该对局快照不符合当前版本的状态结构。");
        }
    }

    private static IResult Error(int status, string code, string message) =>
        Results.Json(new DevelopmentMatchError(code, message), statusCode: status);
}

public sealed record ResumeDevelopmentMatchRequest(string PlayerId);
public sealed record DevelopmentMatchListItem(string RoomId, string Status, DateTimeOffset UpdatedAt,
    IReadOnlyList<DevelopmentMatchPlayer> Players, bool CanResume, string? ResumeError);
public sealed record ResumeDevelopmentMatchResponse(string RoomId, string SourceRoomId, PlayerSessionDto PlayerSession);
public sealed record DevelopmentMatchError(string ErrorCode, string Message);
