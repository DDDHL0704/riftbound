using System.Net.Http.Headers;
using System.Text.Json.Serialization;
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
        endpoints.MapPost("/dev/matches/{roomId}/remove", RemoveAsync);
        return endpoints;
    }

    internal static async Task<IResult> ListAsync(string playerId, HttpRequest request, IHostEnvironment environment,
        IConfiguration configuration,
        PlayerIdentityService identity, IServiceProvider services, IMatchSessionRegistry sessions, CancellationToken cancellationToken)
    {
        if (!MatchResumeConfiguration.IsEnabled(configuration, environment)) return Results.NotFound();
        var normalizedPlayerId = PlayerIdentityService.NormalizeHandle(playerId);
        if (normalizedPlayerId.Length == 0) return Error(400, "PLAYER_ID_REQUIRED", "请提供玩家名称。");
        if (!await HasVerifiedIdentityAsync(identity, normalizedPlayerId, request, cancellationToken).ConfigureAwait(false))
            return Error(401, ErrorCodes.AuthenticationRequired, "请使用已注册的玩家凭证。");
        var store = services.GetService<IDevelopmentMatchStore>();
        if (store is null) return Error(503, "PERSISTENCE_UNAVAILABLE", "续开列表需要已配置的 PostgreSQL 存档。");
        var matches = await store.ListUnfinishedForPlayerAsync(normalizedPlayerId, cancellationToken).ConfigureAwait(false);
        var entries = new List<DevelopmentMatchListItem>(matches.Count);
        foreach (var match in matches)
        {
            // Tournament seats are claimed from the tournament page, never from the lobby's unfinished list.
            if (match.IsTournament) continue;

            var canRecoverDirectly = await CanRecoverDirectlyAsync(match, normalizedPlayerId, sessions, cancellationToken)
                .ConfigureAwait(false);
            entries.Add(new DevelopmentMatchListItem(match.RoomId, match.Status, match.UpdatedAt, match.Players,
                match.CanResume(normalizedPlayerId), match.ResumeErrorFor(normalizedPlayerId), canRecoverDirectly,
                match.State?.SessionOptions?.TwoPlayerDraftVersion is not null, match.State?.SessionOptions?.AllowSpectators ?? true));
        }
        return Results.Ok(entries);
    }

    internal static async Task<IResult> ResumeAsync(string roomId, ResumeDevelopmentMatchRequest request,
        HttpRequest httpRequest, IHostEnvironment environment, IConfiguration configuration, PlayerIdentityService identity,
        IServiceProvider services, IMatchSessionRegistry sessions, IRuleEngine ruleEngine,
        CancellationToken cancellationToken)
    {
        try { roomId = NormalizeRoomId(roomId); }
        catch (ArgumentException exception) { return Error(400, ErrorCodes.InvalidPayload, exception.Message); }
        if (!MatchResumeConfiguration.IsEnabled(configuration, environment)) return Results.NotFound();
        var playerId = PlayerIdentityService.NormalizeHandle(request.PlayerId);
        if (playerId.Length == 0) return Error(400, "PLAYER_ID_REQUIRED", "请提供玩家名称。");
        using var operation = await sessions.AccountOperations.BeginAsync(cancellationToken, playerId).ConfigureAwait(false);
        if (!await HasVerifiedIdentityAsync(identity, playerId, httpRequest, cancellationToken).ConfigureAwait(false))
            return Error(401, ErrorCodes.AuthenticationRequired, "请使用已注册的玩家凭证。");
        var store = services.GetService<IDevelopmentMatchStore>();
        if (store is null) return Error(503, "PERSISTENCE_UNAVAILABLE", "续开需要已配置的 PostgreSQL 存档。");
        try
        {
            DevelopmentMatchCandidate source;
            string newRoomId;
            PlayerSessionDto playerSession;
            using (await sessions.RoomOperations.BeginAsync(cancellationToken, roomId).ConfigureAwait(false))
            {
                var resumedRoomId = await store.FindResumedRoomAsync(roomId, cancellationToken).ConfigureAwait(false);
                if (resumedRoomId is not null)
                {
                    var existing = await sessions.GetOrCreateAsync(resumedRoomId, cancellationToken).ConfigureAwait(false);
                    if (!existing.Players.Contains(playerId, StringComparer.Ordinal))
                        return Error(403, "NOT_A_PARTICIPANT", "只有原对局参与者可以续开。");
                    var existingPlayerSession = await existing.EnsurePlayerAsync(playerId, cancellationToken).ConfigureAwait(false);
                    return Results.Ok(new ResumeDevelopmentMatchResponse(resumedRoomId, roomId, existingPlayerSession,
                        existing.DraftPackCount.HasValue, existing.AllowSpectators));
                }

                var candidate = await store.FindUnfinishedAsync(roomId, cancellationToken).ConfigureAwait(false);
                if (candidate is null) return MatchNotFound();
                source = candidate;
                if (!source.HasParticipant(playerId))
                    return Error(403, "NOT_A_PARTICIPANT", "只有原对局参与者可以续开。");
                if (source.ResumeErrorFor(playerId) is { } resumeError)
                    return Error(409, resumeError, resumeError switch
                    {
                        "RANKED_ROOM" => "排位对局不能续开，请按排位规则处理未结束的对局。",
                        "TOURNAMENT_ROOM" => "赛事对局请回到原房间。",
                        _ => "该对局快照无法续开。"
                    });

                newRoomId = RoomCodeGenerator.NewRoomId();
                var state = source.State! with
                {
                    RoomId = newRoomId,
                    RuleInputs = RuleInputIdentity.Current,
                    LastCompletedSeriesGame = source.State.LastCompletedSeriesGame is { } completed
                        ? completed with { State = completed.State with { RoomId = newRoomId, RuleInputs = RuleInputIdentity.Current } }
                        : null
                };
                if (state.PendingRuleChoice is { } pending)
                {
                    var origin = pending.Origin with { RoomId = newRoomId };
                    var preview = pending.Request.Preview is { } pendingPreview
                        ? pendingPreview with { RoomId = newRoomId }
                        : null;
                    state = state with
                    {
                        PendingRuleChoice = pending with
                        {
                            Origin = origin,
                            Request = pending.Request with { Preview = preview }
                        }
                    };
                }

                var snapshots = ResolutionResult.BuildSnapshots(state);
                var prompts = ResolutionResult.BuildPrompts(state);
                var views = state.Seats.Keys.ToDictionary(player => player, player => new RecoveredPlayerView(
                    player, state.Tick, 0, snapshots[player], state.Tick, 0, prompts[player]), StringComparer.Ordinal);
                var spectator = MatchReplayRedactor.BuildSpectatorFrame(newRoomId, state.Tick, 0, [], state);
                var invalidState = MatchRecoveryValidator.ValidateComponentStateAndViews(state, views, spectator);
                if (invalidState.Count > 0)
                    return Error(409, "SNAPSHOT_INCOMPATIBLE", "该对局快照不符合当前版本的状态结构。");
                _ = new MatchSession(state, ruleEngine, NoopMatchJournal.Instance);
                var session = await sessions.CreateDevelopmentResumeAsync(newRoomId, state,
                    token => store.CreateResumeBaselineAsync(source.RoomId, state, token), cancellationToken)
                    .ConfigureAwait(false);
                playerSession = await session.EnsurePlayerAsync(playerId, cancellationToken).ConfigureAwait(false);
            }

            await services.GetRequiredService<DevelopmentMatchCleanup>().RemoveResumedSourceAsync(source)
                .ConfigureAwait(false);
            return Results.Ok(new ResumeDevelopmentMatchResponse(newRoomId, source.RoomId, playerSession,
                source.State!.SessionOptions?.TwoPlayerDraftVersion is not null, source.State.SessionOptions?.AllowSpectators ?? true));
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

    internal static async Task<IResult> RemoveAsync(string roomId, RemoveDevelopmentMatchRequest request,
        HttpRequest httpRequest, IHostEnvironment environment, IConfiguration configuration, PlayerIdentityService identity,
        IServiceProvider services, IMatchSessionRegistry sessions, CancellationToken cancellationToken)
    {
        try { roomId = NormalizeRoomId(roomId); }
        catch (ArgumentException exception) { return Error(400, ErrorCodes.InvalidPayload, exception.Message); }
        if (!MatchResumeConfiguration.IsEnabled(configuration, environment)) return Results.NotFound();
        var playerId = PlayerIdentityService.NormalizeHandle(request.PlayerId);
        using var roomOperation = await sessions.RoomOperations.BeginAsync(cancellationToken, roomId).ConfigureAwait(false);
        if (!await HasVerifiedIdentityAsync(identity, playerId, httpRequest, cancellationToken).ConfigureAwait(false))
            return Error(401, ErrorCodes.AuthenticationRequired, "请使用已注册的玩家凭证。");
        var store = services.GetService<IDevelopmentMatchStore>();
        if (store is null) return MatchNotFound();
        var match = await store.FindRemovalCandidateAsync(roomId.Trim(), cancellationToken).ConfigureAwait(false);
        if (match is null) return MatchNotFound();
        if (!match.HasParticipant(playerId))
            return Error(403, "NOT_A_PARTICIPANT", "只有原对局参与者可以移除。");
        if (match.IsRanked)
            return Error(409, "RANKED_ROOM", "排位对局不能手动移除，请按排位规则处理未结束的对局。");
        if (match.IsTournament)
            return Error(409, "TOURNAMENT_ROOM", "赛事对局由比赛流程管理。");

        var result = await services.GetRequiredService<DevelopmentMatchCleanup>()
            .RemoveAsync(match, "manual", cancellationToken).ConfigureAwait(false);
        return result switch
        {
            DevelopmentMatchRemoval.Removed => Results.NoContent(),
            DevelopmentMatchRemoval.InUse => Error(409, ErrorCodes.MatchInUse, "仍有玩家连接到该房间。"),
            _ => MatchNotFound()
        };
    }

    private static IResult MatchNotFound() => Error(404, ErrorCodes.MatchNotFound, "找不到该未结束对局。");

    private static string NormalizeRoomId(string? roomId) =>
        RoomIdentifiers.Normalize(roomId);

    private static ValueTask<bool> HasVerifiedIdentityAsync(PlayerIdentityService identity, string playerId,
        HttpRequest request, CancellationToken cancellationToken)
    {
        if (!AuthenticationHeaderValue.TryParse(request.Headers.Authorization.ToString(), out var header)
            || !header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase))
            return ValueTask.FromResult(false);
        return identity.VerifyAsync(playerId, header.Parameter, cancellationToken);
    }

    private static async ValueTask<bool> CanRecoverDirectlyAsync(DevelopmentMatchCandidate match, string playerId,
        IMatchSessionRegistry sessions, CancellationToken cancellationToken)
    {
        // Skip replay for fingerprints already known to be incompatible.
        if (!match.UsesCurrentRuleInputs || match.State?.Seats.ContainsKey(playerId) != true) return false;
        try
        {
            await sessions.RequirePlayerRoomAsync(match.RoomId, playerId, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (MatchSessionException exception) when (exception.Code is ErrorCodes.RecoveryInconsistent or ErrorCodes.MatchNotFound or ErrorCodes.PlayerNotInRoom)
        {
            return false;
        }
    }

    private static IResult Error(int status, string code, string message) =>
        Results.Json(new DevelopmentMatchError(code, message), statusCode: status);
}

public sealed record RemoveDevelopmentMatchRequest(string PlayerId);
public sealed record ResumeDevelopmentMatchRequest(string PlayerId);
public sealed record DevelopmentMatchListItem(string RoomId, string Status, DateTimeOffset UpdatedAt,
    IReadOnlyList<DevelopmentMatchPlayer> Players, bool CanResume, string? ResumeError, bool CanRecoverDirectly,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool TwoPlayerDraft = false,
    bool AllowSpectators = true);
public sealed record ResumeDevelopmentMatchResponse(string RoomId, string SourceRoomId, PlayerSessionDto PlayerSession,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool TwoPlayerDraft = false,
    bool AllowSpectators = true);
public sealed record DevelopmentMatchError(string ErrorCode, string Message);
