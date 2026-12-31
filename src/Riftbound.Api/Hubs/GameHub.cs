using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Riftbound.Persistence;

namespace Riftbound.Api.Hubs;

public interface IGameClient
{
    Task Joined(WsServerMessage message);

    Task Snapshot(WsServerMessage message);

    Task Prompt(WsServerMessage message);

    Task Events(WsServerMessage message);

    Task Chat(WsServerMessage message);

    Task Ping(WsServerMessage message);

    Task Error(WsServerMessage message);

    Task Matchmaking(WsServerMessage message);
    Task Rating(RatingChangeDto message);

    Task Presence(PresenceDto message);

    Task PrivacyChanged(PlayerPrivacyDto settings) => Task.CompletedTask;

    Task LobbyChat(LobbyChatMessageDto message);

    Task Invite(InviteDto message);

    Task InviteResult(InviteResultDto message);

    Task Kicked(KickedDto message);

    Task RoomClosed(RoomClosedDto message);

    Task SpectatorCountChanged(SpectatorCountDto message) => Task.CompletedTask;

    Task SpectatorFrame(SpectatorFrameDto message) => Task.CompletedTask;

    Task SpectatorEnded(SpectatorEndedDto message) => Task.CompletedTask;

    Task FriendRequest(FriendRequestEventDto message);

    Task FriendAdded(FriendHandleDto message);

    Task FriendRemoved(FriendHandleDto message);

    Task FriendActivityChanged() => Task.CompletedTask;

    Task DirectMessage(DirectMessageDto message);

    Task TournamentUpdated(TournamentUpdatedDto message) => Task.CompletedTask;

    Task TournamentMatchReady(TournamentMatchReadyDto message) => Task.CompletedTask;

}

public sealed partial class GameHub(
    IMatchSessionRegistry sessions,
    IHostEnvironment? hostEnvironment = null,
    IConfiguration? configuration = null,
    PlayerIdentityService? playerIdentity = null,
    IMatchmakingQueue? matchmakingQueue = null,
    IPublicMatchDirectory? publicMatches = null,
    IMatchResultStore? matchResultStore = null,
    ILadderStore? ladderStore = null,
    PlayerConnections? playerConnections = null,
    IDevelopmentMatchStore? developmentMatchStore = null,
    IPlayerIdentityStore? playerIdentityStore = null,
    IIssueReportStore? issueReports = null,
    ILogger<GameHub>? logger = null,
    RoomChat? roomChat = null,
    RoomPing? roomPing = null,
    RankedMatchmakingQueue? rankedQueue = null,
    TimeProvider? clock = null,
    LobbyChat? lobbyChat = null,
    ILadderStore? ladder = null,
    SocialLobby? socialLobby = null,
    AccountOperations? accountOperations = null,
    ISocialStore? socialStore = null,
    DirectMessageChat? directMessageChat = null,
    IAccountDeckStore? accountDeckStore = null,
    IAnnouncementStore? announcements = null,
    RankedMatchClock? rankedClock = null,
    InMemoryAntiCheatRateLimiter? antiCheatRateLimiter = null,
    IDeckPlazaStore? deckPlaza = null,
    IAdminAuditStore? adminAudit = null,
    ITournamentStore? tournamentStore = null,
    TournamentHubService? tournamentHub = null,
    TournamentService? tournamentService = null,
    LobbyActivity? lobbyActivity = null,
    SpectatorSubscriptions? spectators = null,
    ConnectionDiagnostics? diagnostics = null,
    IHostApplicationLifetime? lifetime = null) : Hub<IGameClient>
{
    private AccountOperations PlayerOperations => accountOperations ?? sessions.AccountOperations;

    private const string AuthenticatedHandleItemKey = "riftbound:authenticatedHandle";
    private const string SignedInItemKey = "riftbound:signedIn";
    private const string JoinedRoomItemKey = "riftbound:joinedRoom";
    private const string DeckAccountItemKey = "riftbound:deckAccount";
    private const string OpponentUnavailable = "OPPONENT_UNAVAILABLE";
    private const string RegisteredAccountItemKey = "riftbound:registeredAccount";
    private static readonly JsonSerializerOptions ReportPromptJsonOptions = CreateReportPromptJsonOptions();
    private static readonly RoomChat DefaultRoomChat = new(TimeProvider.System);
    private static readonly RoomPing DefaultRoomPing = new(TimeProvider.System);
    private sealed record RoomMembership(string RoomId, string PlayerId);

    public bool AmIAdmin() => IsAdmin();

    public async Task<string?> AccountKeySaltHandle(string handle)
    {
        if (playerIdentityStore is null) return null;
        var account = await playerIdentityStore.FindAsync(
            PlayerIdentityService.NormalizeHandle(handle), Context.ConnectionAborted);
        return account?.KeySaltHandle;
    }

    public async Task<PasswordChangeResult> ChangePassword(string oldAccountKey, string newAccountKey)
    {
        if (!IsSignedInConnection(out var handle) || playerIdentity is null)
            return new(false, ErrorCodes.WrongKey);

        using var operation = await PlayerOperations.BeginAsync(Context.ConnectionAborted, handle);
        if (!IsSignedInConnection(out _)) return new(false, ErrorCodes.WrongKey);
        var status = await playerIdentity.ChangeKeyAsync(handle, oldAccountKey, newAccountKey, Context.ConnectionAborted);
        if (status == PlayerIdentityStatus.Verified)
        {
            var disconnected = await ClearQueuesAndRevokeAsync(handle, "password_changed", Context.ConnectionId);
            operation.Dispose();
            await KickConnectionsAsync(handle, "密码已修改，请重新登录。", disconnected);
            await RefreshRoomPresenceAsync(socialLobby, Clients, [handle], logger);
        }
        return new(status == PlayerIdentityStatus.Verified, status.ToString());
    }

    public async Task<AdminResultDto<IReadOnlyList<AdminPlayerDto>>> AdminListPlayers()
    {
        if (!IsAdmin())
        {
            LogAdmin("list-players", "all", ErrorCodes.AdminOnly);
            return new(false, null, ErrorCodes.AdminOnly);
        }

        var connectedPlayers = playerConnections?.ConnectedPlayers() ?? [];
        var records = playerIdentityStore is null
            ? []
            : await playerIdentityStore.ListAsync(connectedPlayers, Context.ConnectionAborted);
        var rooms = await ListActiveRoomsAsync();
        var roomByPlayer = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var room in rooms)
            foreach (var player in room.Players)
                roomByPlayer.TryAdd(player, room.RoomId);

        var players = new List<AdminPlayerDto>(records.Count);
        foreach (var record in records)
        {
            var inMatchRoomId = roomByPlayer.GetValueOrDefault(record.Handle);
            players.Add(new AdminPlayerDto(
                record.Handle,
                record.RegisteredAtUtc,
                playerConnections?.IsConnected(record.Handle) == true,
                record.Banned,
                record.BanReason,
                inMatchRoomId));
        }

        LogAdmin("list-players", "all", "ok");
        return new(true, players);
    }

    public Task<PasswordChangeResult> AdminResetPassword(string handle, string newAccountKey) =>
        AdminKeyChange(handle, newAccountKey);

    public async Task<PasswordChangeResult> AdminRename(string oldHandle, string newHandle)
    {
        var oldName = PlayerIdentityService.NormalizeHandle(oldHandle);
        var newName = PlayerIdentityService.NormalizeHandle(newHandle);
        if (!IsAdmin())
        {
            LogAdmin("rename", oldName, ErrorCodes.AdminOnly);
            return new(false, ErrorCodes.AdminOnly);
        }

        using var operation = await PlayerOperations.BeginRenameAsync(oldName, newName, Context.ConnectionAborted);
        if (!IsAdmin())
        {
            LogAdmin("rename", oldName, ErrorCodes.AdminOnly);
            return new(false, ErrorCodes.AdminOnly);
        }

        if (!PlayerIdentityService.IsAllowedNewHandle(newName) || playerIdentityStore is null)
        {
            LogAdmin("rename", oldName + "->" + newName, PlayerIdentityStatus.InvalidHandle.ToString());
            return new(false, PlayerIdentityStatus.InvalidHandle.ToString());
        }

        if (oldName != newName && await sessions.FindActiveRoomForPlayerAsync(oldName, Context.ConnectionAborted) is not null)
        {
            LogAdmin("rename", oldName, ErrorCodes.PlayerInMatch);
            return new(false, ErrorCodes.PlayerInMatch);
        }

        string[] disconnected = [];
        var status = await playerIdentityStore.RenameAsync(oldName, newName, Context.ConnectionAborted);
        if (status == PlayerIdentityStatus.Verified && oldName != newName)
        {
            // Finish the in-memory stores and revoke old connections before admitting more work.
            await sessions.RenamePlayerAsync(oldName, newName, CancellationToken.None);
            if (matchResultStore is not null)
                await matchResultStore.RenamePlayerAsync(oldName, newName, CancellationToken.None);
            if (ladderStore is not null && !ReferenceEquals(matchResultStore, ladderStore))
                await ladderStore.RenamePlayerAsync(oldName, newName, CancellationToken.None);
            if (issueReports is not null)
                await issueReports.RenameReporterAsync(oldName, newName, CancellationToken.None);
            if (socialStore is not null)
                await socialStore.RenamePlayerAsync(oldName, newName, CancellationToken.None);
            if (accountDeckStore is InMemoryAccountDeckStore memoryDecks)
                memoryDecks.RenameAccount(oldName, newName);
            if (tournamentStore is InMemoryTournamentStore memoryTournaments)
                memoryTournaments.RenameAccount(oldName, newName);
            disconnected = await ClearQueuesAndRevokeAsync(oldName, "admin_rename");
            if (socialLobby is not null) await socialLobby.ForgetFriendAsync(oldName);
        }

        operation.Dispose();
        if (disconnected.Length > 0)
            await KickConnectionsAsync(oldName, "账号已改名，请用新名字重新登录。", disconnected);

        var result = status == PlayerIdentityStatus.PlayerInMatch ? ErrorCodes.PlayerInMatch : status.ToString();
        LogAdmin("rename", oldName + "->" + newName, result);
        return new(status == PlayerIdentityStatus.Verified, result);
    }

    public Task<PasswordChangeResult> AdminBan(string handle, string reason) => SetBan(handle, true, reason, null);

    public Task<PasswordChangeResult> AdminBanPlayer(string handle, string reason, long? untilUnixMs) =>
        SetBan(handle, true, reason, untilUnixMs);

    public Task<PasswordChangeResult> AdminUnban(string handle) => SetBan(handle, false, null, null);

    public Task<PasswordChangeResult> AdminUnbanPlayer(string handle) => SetBan(handle, false, null, null);

    public async Task<AdminResultDto<IReadOnlyList<AdminBanDto>>> AdminListBans()
    {
        if (!IsAdmin() || playerIdentityStore is null)
        {
            LogAdmin("list-bans", "all", ErrorCodes.AdminOnly);
            return new(false, null, ErrorCodes.AdminOnly);
        }
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var bans = (await playerIdentityStore.ListAsync([], Context.ConnectionAborted).ConfigureAwait(false))
            .Where(account => PlayerIdentityService.IsBanActive(account, now))
            .Select(account => new AdminBanDto(account.Handle, true, account.BanReason,
                account.BanUntilUtc?.ToUnixTimeMilliseconds(), account.BanSetBy))
            .ToArray();
        LogAdmin("list-bans", "all", "ok");
        return new(true, bans);
    }

    private async Task<PasswordChangeResult> SetBan(string handle, bool banned, string? reason, long? untilUnixMs)
    {
        var normalizedHandle = PlayerIdentityService.NormalizeHandle(handle);
        var action = banned ? "ban" : "unban";
        if (!IsAdmin())
        {
            LogAdmin(action, normalizedHandle, ErrorCodes.AdminOnly);
            return new(false, ErrorCodes.AdminOnly);
        }

        if (playerIdentityStore is null)
        {
            LogAdmin(action, normalizedHandle, PlayerIdentityStatus.UnknownHandle.ToString());
            return new(false, PlayerIdentityStatus.UnknownHandle.ToString());
        }

        DateTimeOffset? untilUtc = null;
        if (banned && untilUnixMs is { } expiryMs)
        {
            try { untilUtc = DateTimeOffset.FromUnixTimeMilliseconds(expiryMs); }
            catch (ArgumentOutOfRangeException)
            {
                LogAdmin(action, normalizedHandle, ErrorCodes.InvalidPayload);
                return new(false, ErrorCodes.InvalidPayload);
            }
        }
        if (banned && untilUtc is { } expiry && expiry <= (clock ?? TimeProvider.System).GetUtcNow())
        {
            LogAdmin(action, normalizedHandle, ErrorCodes.InvalidPayload);
            return new(false, ErrorCodes.InvalidPayload);
        }

        using var operation = await PlayerOperations.BeginAsync(Context.ConnectionAborted, normalizedHandle);
        if (!IsAdmin())
        {
            LogAdmin(action, normalizedHandle, ErrorCodes.AdminOnly);
            return new(false, ErrorCodes.AdminOnly);
        }

        var actor = (string)Context.Items[AuthenticatedHandleItemKey]!;
        var status = await playerIdentityStore.SetBannedAsync(
            normalizedHandle, banned, banned ? reason : null, Context.ConnectionAborted, banned ? untilUtc : null, actor);
        if (status == PlayerIdentityStatus.Verified && adminAudit is not null && playerIdentityStore is not PostgresPlayerIdentityStore)
        {
            await adminAudit.RecordAsync(action, actor, normalizedHandle,
                banned ? $"{reason ?? string.Empty}; untilUtc={untilUtc?.ToUniversalTime():O}" : "管理员解除封禁",
                CancellationToken.None).ConfigureAwait(false);
        }
        if (status == PlayerIdentityStatus.Verified && banned)
        {
            var disconnected = await ClearQueuesAndRevokeAsync(normalizedHandle, "admin_ban");
            List<(RoomClosedDto Closure, IReadOnlyList<string> Players)> closedRooms;
            try
            {
                closedRooms = await CloseUnstartedRankedRoomsAsync(normalizedHandle);
            }
            finally
            {
                operation.Dispose();
                await KickConnectionsAsync(normalizedHandle, "账号已被封禁。", disconnected);
            }
            foreach (var (closure, players) in closedRooms)
            {
                await PublishRoomClosedAsync(Clients, playerConnections, publicMatches, socialLobby, players, closure,
                    logger, directPlayers: players.Where(player => player != normalizedHandle));
            }
        }
        LogAdmin(action, normalizedHandle, $"{status}; reason={reason ?? string.Empty}; untilUtc={untilUtc?.ToUniversalTime():O}");
        return new(status == PlayerIdentityStatus.Verified, status.ToString());
    }

    // The banned account is still locked, so a pairing or Ready cannot commit for it here.
    private async Task<List<(RoomClosedDto Closure, IReadOnlyList<string> Players)>> CloseUnstartedRankedRoomsAsync(
        string handle)
    {
        var live = await sessions.ListAdminMatchesAsync(CancellationToken.None);
        var waiting = live.Where(room => room is { Mode: MatchModes.Ranked, Status: MatchStatuses.Seating }
                && room.Players.Contains(handle, StringComparer.Ordinal))
            .ToDictionary(room => room.RoomId, room => room.Players, StringComparer.Ordinal);
        if (developmentMatchStore is not null)
        {
            var saved = await developmentMatchStore.ListUnfinishedForPlayerAsync(handle, CancellationToken.None);
            foreach (var room in saved.Where(room => room is { IsRanked: true, Status: MatchStatuses.Seating }))
                waiting.TryAdd(room.RoomId, room.Players.Select(player => player.PlayerId).ToArray());
        }

        var closed = new List<(RoomClosedDto, IReadOnlyList<string>)>();
        foreach (var (roomId, players) in waiting)
        {
            using var room = await sessions.RoomOperations.BeginAsync(CancellationToken.None, roomId);
            if (developmentMatchStore is null
                && await sessions.FindAsync(roomId, CancellationToken.None) is not { Status: MatchStatuses.Seating })
                continue;

            var outcome = await sessions.CloseUnfinishedRoomAsync(roomId,
                token => developmentMatchStore?.CloseUnstartedMatchmakingAsync(roomId, OpponentUnavailable, token)
                    ?? ValueTask.FromResult(true), CancellationToken.None);
            if (outcome != DevelopmentMatchRemoval.Removed) continue;

            rankedClock?.ForgetRoom(roomId);
            LogAdmin("close-unstarted-ranked", roomId, $"player={handle}, reason={OpponentUnavailable}");
            closed.Add((new RoomClosedDto(roomId, "对手无法参加，这场排位已关闭。")
                { ReasonCode = OpponentUnavailable }, players));
        }
        return closed;
    }

    public async Task<AdminResultDto<AdminVoidMatchDto>> AdminVoidMatch(string roomId, string reason)
    {
        var normalizedRoom = (roomId ?? string.Empty).Trim().ToUpperInvariant();
        var normalizedReason = (reason ?? string.Empty).Trim();
        if (!IsAdmin())
        {
            LogAdmin("void-match", normalizedRoom, ErrorCodes.AdminOnly);
            return new(false, null, ErrorCodes.AdminOnly);
        }
        if (normalizedRoom.Length == 0 || normalizedReason.Length is < 1 or > 500 || matchResultStore is null)
        {
            LogAdmin("void-match", normalizedRoom, ErrorCodes.InvalidPayload);
            return new(false, null, ErrorCodes.InvalidPayload);
        }
        var actor = (string)Context.Items[AuthenticatedHandleItemKey]!;
        var voided = await matchResultStore.VoidMatchAsync(normalizedRoom, normalizedReason, actor,
            Context.ConnectionAborted).ConfigureAwait(false);
        if (!voided)
        {
            LogAdmin("void-match", normalizedRoom, ErrorCodes.MatchNotFound);
            return new(false, null, ErrorCodes.MatchNotFound);
        }
        if (adminAudit is not null && matchResultStore is not PostgresMatchResultStore)
            await adminAudit.RecordAsync("void-match", actor, normalizedRoom, normalizedReason, CancellationToken.None)
                .ConfigureAwait(false);
        var record = await matchResultStore.GetMatchResultAsync(normalizedRoom, CancellationToken.None).ConfigureAwait(false);
        var value = record is { Voided: true }
            ? new AdminVoidMatchDto(record.RoomId, record.VoidReason ?? normalizedReason, record.VoidedBy ?? actor,
                record.VoidedAtUtc ?? (clock ?? TimeProvider.System).GetUtcNow())
            : null;
        LogAdmin("void-match", normalizedRoom, $"ok; reason={normalizedReason}");
        return new(value is not null, value, value is null ? ErrorCodes.MatchNotFound : null);
    }

    private async Task<PasswordChangeResult> AdminKeyChange(string handle, string key)
    {
        var normalizedHandle = PlayerIdentityService.NormalizeHandle(handle);
        if (!IsAdmin())
        {
            LogAdmin("reset-password", normalizedHandle, ErrorCodes.AdminOnly);
            return new(false, ErrorCodes.AdminOnly);
        }

        if ((key ?? string.Empty).Trim().Length < PlayerIdentityService.MinimumKeyLength)
        {
            LogAdmin("reset-password", normalizedHandle, PlayerIdentityStatus.WeakKey.ToString());
            return new(false, PlayerIdentityStatus.WeakKey.ToString());
        }

        if (playerIdentityStore is null)
        {
            LogAdmin("reset-password", normalizedHandle, PlayerIdentityStatus.UnknownHandle.ToString());
            return new(false, PlayerIdentityStatus.UnknownHandle.ToString());
        }

        using var operation = await PlayerOperations.BeginAsync(Context.ConnectionAborted, normalizedHandle);
        if (!IsAdmin())
        {
            LogAdmin("reset-password", normalizedHandle, ErrorCodes.AdminOnly);
            return new(false, ErrorCodes.AdminOnly);
        }

        var status = await playerIdentityStore.ResetKeyAsync(
            normalizedHandle, PlayerKeyHasher.Hash(key ?? string.Empty), Context.ConnectionAborted);
        if (status == PlayerIdentityStatus.Verified)
        {
            var disconnected = await ClearQueuesAndRevokeAsync(normalizedHandle, "admin_reset_password");
            operation.Dispose();
            await KickConnectionsAsync(normalizedHandle, "管理员重置了账号密钥，请重新登录。", disconnected);
        }
        LogAdmin("reset-password", normalizedHandle, status.ToString());
        return new(status == PlayerIdentityStatus.Verified, status.ToString());
    }

    private void LogAdmin(string action, string target, string result)
    {
        var actor = Context.Items.TryGetValue(AuthenticatedHandleItemKey, out var value) ? value as string : null;
        logger?.LogInformation("Admin operation {Action} by {Actor} on {Target}: {Result}", action, actor, target, result);
    }

    private bool IsCurrentConnectionAuthenticated(out string handle)
    {
        handle = string.Empty;
        if (!Context.Items.TryGetValue(AuthenticatedHandleItemKey, out var value) || value is not string bound)
            return false;
        if (playerConnections is not null && !playerConnections.IsRegisteredConnection(Context.ConnectionId))
            return false;
        handle = bound;
        return true;
    }

    private bool IsSignedInConnection(out string handle)
    {
        if (!IsCurrentConnectionAuthenticated(out handle)) return false;
        return Context.Items.TryGetValue(SignedInItemKey, out var signedIn) && signedIn is true;
    }

    private bool IsAdmin()
    {
        if (!IsSignedInConnection(out var handle)) return false;
        var configuredHandles = configuration?.GetSection("Riftbound:Admin:Handles").Get<string[]>() ?? [];
        return configuredHandles
            .Select(PlayerIdentityService.NormalizeHandle)
            .Contains(handle, StringComparer.Ordinal);
    }

    public async Task<ReportReceiptDto> ReportIssue(
        string? roomId, string clientReportId, string text, string clientVersion)
    {
        roomId = string.IsNullOrEmpty(roomId) ? null : NormalizeRoomId(roomId);
        if (!IsCurrentConnectionAuthenticated(out var reporter))
            return new(false, null, ErrorCodes.AuthenticationRequired, "请先登录。");
        if (issueReports is null)
            return new(false, null, ErrorCodes.UnsupportedCommand, "问题反馈未配置。");
        using var roomOperation = roomId is null ? null
            : await sessions.RoomOperations.BeginAsync(Context.ConnectionAborted, roomId);
        if (string.IsNullOrWhiteSpace(clientReportId))
            return new(false, null, ErrorCodes.InvalidPayload, "反馈编号不能为空。");
        var previousReport = await issueReports.FindByClientIdAsync(reporter, clientReportId, Context.ConnectionAborted);
        if (previousReport is not null) return new(true, previousReport.Id);
        if (roomId is not null && (!Context.Items.TryGetValue(JoinedRoomItemKey, out var joined)
            || joined is not RoomMembership membership
            || membership.RoomId != roomId
            || membership.PlayerId != reporter))
            return new(false, null, ErrorCodes.PlayerNotInRoom, "只有本房间玩家可以反馈问题。");

        var normalizedText = (text ?? string.Empty).Trim();
        var textLength = normalizedText.EnumerateRunes().Count();
        if (textLength is < 1 or > 500)
            return new(false, null, ErrorCodes.InvalidPayload, "反馈内容长度必须为 1 到 500 字。");

        // The requested scope wins even if this connection still has a room membership.
        long? eventSequence = null;
        string? promptJson = null;
        if (roomId is not null)
        {
            var session = await sessions.FindAsync(roomId, Context.ConnectionAborted);
            var capture = session is null ? null : await session.CaptureIssuePromptAsync(reporter, Context.ConnectionAborted);
            if (capture is not { } projection)
                return new(false, null, ErrorCodes.PlayerNotInRoom, "只有本房间玩家可以反馈问题。");

            eventSequence = projection.EventSequence;
            promptJson = JsonSerializer.Serialize(projection.Prompt, ReportPromptJsonOptions);
        }

        var submission = await issueReports.AddAsync(
            roomId,
            reporter,
            eventSequence,
            promptJson,
            normalizedText,
            (clientVersion ?? string.Empty).Trim(),
            clientReportId,
            DateTimeOffset.UtcNow.AddHours(-1),
            Context.ConnectionAborted);
        if (submission.RateLimited)
            return new(false, null, ErrorCodes.RateLimited, "反馈过于频繁，请稍后再试。");
        return submission.Report is null
            ? new(false, null, ErrorCodes.InvalidPayload, "反馈提交失败。")
            : new(true, submission.Report.Id);
    }

    public Task<AdminResultDto<IReadOnlyList<IssueReportDto>>> AdminListReports(bool onlyOpen) =>
        AdminListReportsPage(onlyOpen, 0, 50);

    public async Task<AdminResultDto<IReadOnlyList<IssueReportDto>>> AdminListReportsPage(bool onlyOpen, int page, int pageSize)
    {
        if (!IsAdmin() || issueReports is null)
        {
            LogAdmin("list-reports", "all", ErrorCodes.AdminOnly);
            return new(false, null, ErrorCodes.AdminOnly);
        }

        var reports = (await issueReports.ListAsync(onlyOpen, page, pageSize, Context.ConnectionAborted))
            .Select(report => ToReport(report))
            .ToArray();
        LogAdmin("list-reports", "all", "ok");
        return new(true, reports);
    }

    public async Task<AdminResultDto<IssueReportDto>> AdminGetReport(long id)
    {
        if (!IsAdmin() || issueReports is null)
        {
            LogAdmin("get-report", id.ToString(), ErrorCodes.AdminOnly);
            return new(false, null, ErrorCodes.AdminOnly);
        }

        var handle = (string)Context.Items[AuthenticatedHandleItemKey]!;
        var report = await issueReports.GetAsync(id, Context.ConnectionAborted);
        // A match can resume in a new room, so check whether both players still share an unfinished match.
        var hidePrompt = report is { PromptJson: not null } && report.Reporter != handle
            && (await ListActiveRoomsAsync()).Any(room =>
                room.Players.Contains(handle) && room.Players.Contains(report.Reporter));
        LogAdmin("get-report", id.ToString(), report is null ? "not-found" : "ok");
        return report is null
            ? new(false, null, ErrorCodes.MatchNotFound)
            : new(true, ToReport(report, includePrompt: !hidePrompt));
    }

    public async Task<PasswordChangeResult> AdminResolveReport(long id, string resolution)
    {
        if (!IsAdmin() || issueReports is null)
        {
            LogAdmin("resolve-report", id.ToString(), ErrorCodes.AdminOnly);
            return new(false, ErrorCodes.AdminOnly);
        }

        if (string.IsNullOrWhiteSpace(resolution))
        {
            LogAdmin("resolve-report", id.ToString(), ErrorCodes.InvalidPayload);
            return new(false, ErrorCodes.InvalidPayload);
        }

        var handle = (string)Context.Items[AuthenticatedHandleItemKey]!;
        var resolved = await issueReports.ResolveAsync(id, handle, resolution.Trim(), Context.ConnectionAborted);
        LogAdmin("resolve-report", id.ToString(), resolved ? "ok" : "not-found");
        return new(resolved, resolved ? "Resolved" : "NotFound");
    }

    private static JsonSerializerOptions CreateReportPromptJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        PromptWireProjection.Configure(options);
        return options;
    }

    private static IssueReportDto ToReport(IssueReportRecord report, bool includePrompt = false)
    {
        JsonElement? prompt = null;
        if (includePrompt && report.PromptJson is { } json)
        {
            using var document = JsonDocument.Parse(json);
            prompt = document.RootElement.Clone();
        }

        return new IssueReportDto(report.Id, report.RoomId, report.Reporter, report.EventSequence, report.Text,
            report.ClientVersion, report.CreatedAtUtc, report.Resolved, report.ResolvedBy, report.Resolution, prompt);
    }

    public async Task<AdminResultDto<IReadOnlyList<AdminMatchDto>>> AdminListMatches()
    {
        if (!IsAdmin())
        {
            LogAdmin("list-matches", "all", ErrorCodes.AdminOnly);
            return new(false, null, ErrorCodes.AdminOnly);
        }

        var matches = await ListActiveRoomsAsync();
        LogAdmin("list-matches", "all", "ok");
        var views = matches.Select(match => new AdminMatchDto(
            match.RoomId, match.Mode, match.Players, match.Status, match.CreatedAtUtc, match.EventSequence)).ToArray();
        return new(true, views);
    }

    private async Task<IReadOnlyList<AdminMatchState>> ListActiveRoomsAsync()
    {
        var live = await sessions.ListAdminMatchesAsync(Context.ConnectionAborted);
        if (developmentMatchStore is null) return live;
        var persisted = await developmentMatchStore.ListActiveRoomsAsync(Context.ConnectionAborted);
        var savedById = persisted.ToDictionary(room => room.RoomId, StringComparer.Ordinal);
        foreach (var room in live)
            savedById[room.RoomId] = savedById.TryGetValue(room.RoomId, out var saved)
                ? room with { CreatedAtUtc = saved.CreatedAtUtc } : room;
        return savedById.Values.OrderByDescending(room => room.CreatedAtUtc).ToArray();
    }

    public async Task<AdminResultDto<AdminStatsDto>> AdminStats()
    {
        if (!IsAdmin())
        {
            LogAdmin("stats", "all", ErrorCodes.AdminOnly);
            return new(false, null, ErrorCodes.AdminOnly);
        }

        var max = Math.Max(0, configuration?.GetValue<int>("Riftbound:Rooms:MaxActive") ?? 0);
        LogAdmin("stats", "all", "ok");
        return new(true, new(sessions.ActiveCount, max, playerConnections?.ConnectedPlayers().Length ?? 0));
    }

    // The caller holds the account lock through credential changes and queue cleanup.
    // OnDisconnected cannot recover the handle after Revoke removes the connection.
    private async ValueTask<string[]> ClearQueuesAndRevokeAsync(string handle, string reason, string? exceptConnectionId = null)
    {
        ForgetQueues(handle, matchmakingQueue, rankedQueue);
        if (socialLobby is not null)
        {
            using var lobby = await EnterSocialLobbyAsync(CancellationToken.None);
            socialLobby.ClearMatchmaking(handle);
        }
        var rooms = playerConnections?.RoomIdsFor(handle) ?? [];
        var disconnected = playerConnections?.Revoke(handle, exceptConnectionId) ?? [];
        foreach (var id in disconnected) diagnostics?.ServerClosing(id, reason);
        // Revoke every private subscription before a slow kick can delay the other tabs.
        foreach (var id in disconnected)
        {
            spectators?.Disconnect(id, revoked: true);
            foreach (var room in rooms)
            {
                await Groups.RemoveFromGroupAsync(id, PlayerGroup(room, handle));
                await Groups.RemoveFromGroupAsync(id, RoomGroup(room));
            }
            await Groups.RemoveFromGroupAsync(id, SocialLobby.AccountGroup(handle));
            await Groups.RemoveFromGroupAsync(id, SocialLobby.AllAccounts);
            await Groups.RemoveFromGroupAsync(id, MatchmakingPlayerGroup(handle, ranked: false));
            await Groups.RemoveFromGroupAsync(id, MatchmakingPlayerGroup(handle, ranked: true));
        }
        return disconnected;
    }

    private Task KickConnectionsAsync(string handle, string reason, string[] connectionIds) =>
        Task.WhenAll(connectionIds.Select(async connectionId =>
        {
            try
            {
                await Clients.Client(connectionId).Kicked(new KickedDto(reason)).WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (Exception exception)
            {
                logger?.LogWarning(exception, "Could not notify connection {CorrelationId} for {PlayerId}", diagnostics?.CorrelationId(connectionId), handle);
            }
            finally
            {
                playerConnections!.Abort(connectionId);
                if (socialLobby is not null)
                    await socialLobby.DisconnectAsync(handle, connectionId, Clients);
            }
        }));

    public async Task<PasswordChangeResult> AdminEndMatch(string roomId)
    {
        roomId = NormalizeRoomId(roomId);
        if (!IsAdmin())
        {
            LogAdmin("end-match", roomId, ErrorCodes.AdminOnly);
            return new(false, ErrorCodes.AdminOnly);
        }

        using var roomOperation = await sessions.RoomOperations.BeginAsync(Context.ConnectionAborted, roomId);
        if (!IsAdmin())
        {
            LogAdmin("end-match", roomId, ErrorCodes.AdminOnly);
            return new(false, ErrorCodes.AdminOnly);
        }
        var activeRooms = await sessions.ListAdminMatchesAsync(Context.ConnectionAborted);
        var live = activeRooms.FirstOrDefault(match => match.RoomId == roomId);
        var saved = developmentMatchStore is null ? null
            : await developmentMatchStore.FindRemovalCandidateAsync(roomId, Context.ConnectionAborted);
        var canonicalRoomId = live?.RoomId ?? saved?.RoomId;
        if (canonicalRoomId is null)
        {
            LogAdmin("end-match", roomId, ErrorCodes.MatchNotFound);
            return new(false, ErrorCodes.MatchNotFound);
        }

        if (live?.Mode == MatchModes.Tournament || saved?.IsTournament == true)
            return new(false, ErrorCodes.PhaseNotAllowed);

        roomId = canonicalRoomId;
        var result = await sessions.CloseUnfinishedRoomAsync(roomId, async token =>
            developmentMatchStore is null
                ? live is not null
                : await developmentMatchStore.DeleteUnfinishedAsync(roomId, null, token)
                    || (saved is null && live is { Players.Count: 0 }),
            Context.ConnectionAborted);
        if (result == DevelopmentMatchRemoval.Removed)
        {
            spectators?.EndRoom(roomId, "closed");
            rankedClock?.ForgetRoom(roomId);
            var closing = PublishRoomClosedAsync(Clients, playerConnections, publicMatches, socialLobby, live?.Players ?? [],
                new RoomClosedDto(roomId, "管理员结束了这局"), logger);
            roomOperation.Dispose();
            await closing;
        }

        LogAdmin("end-match", roomId, result == DevelopmentMatchRemoval.Removed ? "ok" : result.ToString());
        return new(result == DevelopmentMatchRemoval.Removed, result.ToString());
    }

    internal static async Task PublishRoomClosedAsync(IHubClients<IGameClient> clients, PlayerConnections? connections,
        IPublicMatchDirectory? directory, SocialLobby? lobby, IReadOnlyList<string> players, RoomClosedDto closure,
        ILogger? logger = null, IEnumerable<string>? directPlayers = null)
    {
        await using var sends = new ClientSends(logger);
        // Registration can precede SignalR group entry on reconnect. Use one recipient set
        // for both writes so a concurrent group join can neither lose nor duplicate the notice.
        var direct = connections is null || directPlayers is null ? Array.Empty<string>()
            : directPlayers.SelectMany(connections.ConnectionIdsFor).Distinct(StringComparer.Ordinal).ToArray();
        var group = RoomGroup(closure.RoomId);
        if (direct.Length == 0)
            sends.Start(() => clients.Group(group).RoomClosed(closure));
        else
        {
            sends.Start(() => clients.Clients(direct).RoomClosed(closure));
            sends.Start(() => clients.GroupExcept(group, direct).RoomClosed(closure));
        }
        if (connections is not null)
        {
            foreach (var connectionId in connections.ConnectionIdsInRoom(closure.RoomId))
                connections.LeaveRoom(connectionId, closure.RoomId);
        }
        if (directory is not null) await directory.RemoveAsync(closure.RoomId, CancellationToken.None);
        if (lobby is null) return;
        using var entry = await lobby.EnterAsync(CancellationToken.None);
        foreach (var player in players)
        {
            lobby.ClearClosedRoom(player, closure.RoomId);
            lobby.Refresh(player, clients, sends);
        }
    }

    internal static async Task RefreshRoomPresenceAsync(SocialLobby? lobby, IHubClients<IGameClient> clients,
        IEnumerable<string> players, ILogger? logger = null)
    {
        if (lobby is null) return;
        await using var sends = new ClientSends(logger);
        using var entry = await lobby.EnterAsync(CancellationToken.None);
        foreach (var player in players)
            lobby.Refresh(player, clients, sends);
    }

    public Task<AuthResultDto> Authenticate(string handle, string playerKey) =>
        AuthenticateConnectionAsync(handle, (identity, ct) => identity.AuthenticateAsync(handle, playerKey, ct));

    public Task<AuthResultDto> Register(string handle, string accountKey) =>
        AuthenticateAccountAsync(handle, nameof(Register), (identity, ct) => identity.RegisterAsync(handle, accountKey, ct));

    public Task<AuthResultDto> SignIn(string handle, string accountKey) =>
        AuthenticateAccountAsync(handle, nameof(SignIn), (identity, ct) => identity.SignInAsync(handle, accountKey, ct));

    private async Task<AuthResultDto> AuthenticateAccountAsync(
        string handle, string operation, Func<PlayerIdentityService, CancellationToken, ValueTask<PlayerIdentityResult>> authenticate)
    {
        var status = "Error";
        var retryAfterSeconds = 0;
        var normalizedHandle = PlayerIdentityService.NormalizeHandle(handle);
        var ip = AntiCheatHubFilter.ClientIp(Context.GetHttpContext()?.Connection.RemoteIpAddress);
        InMemoryAntiCheatRateLimiter.RegistrationReservation? registration = null;
        try
        {
            if (operation == nameof(Register) && antiCheatRateLimiter is not null)
            {
                registration = antiCheatRateLimiter.ReserveRegistration(ip, out retryAfterSeconds);
                if (registration is null)
                {
                    status = ErrorCodes.RateLimited;
                    return new AuthResultDto(false, status, normalizedHandle)
                    {
                        RetryAfterSeconds = retryAfterSeconds
                    };
                }
            }

            if (operation == nameof(SignIn) && antiCheatRateLimiter is not null)
            {
                retryAfterSeconds = antiCheatRateLimiter.LoginRetryAfterSeconds(normalizedHandle, ip);
                if (retryAfterSeconds > 0)
                {
                    status = ErrorCodes.RateLimited;
                    return new AuthResultDto(false, status, normalizedHandle)
                    {
                        RetryAfterSeconds = retryAfterSeconds
                    };
                }
            }

            var result = await AuthenticateConnectionAsync(handle, authenticate, signIn: true,
                identityResultCompleted: registration is null
                    ? null : identityResult => registration.Complete(identityResult.Authenticated));
            status = result.Status;
            if (operation == nameof(SignIn) && antiCheatRateLimiter is not null
                && result.Status is (nameof(PlayerIdentityStatus.WrongKey) or nameof(PlayerIdentityStatus.UnknownHandle)))
            {
                retryAfterSeconds = antiCheatRateLimiter.RecordLoginFailure(normalizedHandle, ip);
                if (retryAfterSeconds > 0)
                {
                    status = ErrorCodes.RateLimited;
                    return new AuthResultDto(false, status, normalizedHandle)
                    {
                        RetryAfterSeconds = retryAfterSeconds
                    };
                }
            }

            return result;
        }
        finally
        {
            logger?.LogInformation("Account {Operation} for {PlayerId}: {Status}",
                operation, PlayerIdentityService.NormalizeHandle(handle), status);
            registration?.Dispose();
        }
    }

    private async Task<AuthResultDto> AuthenticateConnectionAsync(
        string handle, Func<PlayerIdentityService, CancellationToken, ValueTask<PlayerIdentityResult>> authenticate,
        bool signIn = false, Action<PlayerIdentityResult>? identityResultCompleted = null)
    {
        if (Context.Items.TryGetValue(AuthenticatedHandleItemKey, out var currentHandle)
            && currentHandle is string current
            && current != PlayerIdentityService.NormalizeHandle(handle))
        {
            return new AuthResultDto(false, "IDENTITY_MISMATCH", current);
        }
        if (playerIdentity is null)
        {
            return new AuthResultDto(false, "IDENTITY_NOT_CONFIGURED", PlayerIdentityService.NormalizeHandle(handle));
        }

        using var operation = await PlayerOperations.BeginAsync(Context.ConnectionAborted, handle);
        var result = await authenticate(playerIdentity, Context.ConnectionAborted);
        // A registration slot is committed as soon as the identity store confirms its write.
        identityResultCompleted?.Invoke(result);
        var registered = result.Authenticated && (socialLobby is not null || accountDeckStore is not null)
            && await playerIdentity.IsRegisteredAsync(result.NormalizedHandle, Context.ConnectionAborted);
        if (result.Authenticated)
        {
            Context.Items[AuthenticatedHandleItemKey] = result.NormalizedHandle;
            if (signIn) Context.Items[SignedInItemKey] = true;
            if (registered) Context.Items[DeckAccountItemKey] = result.NormalizedHandle;
            playerConnections?.Register(Context.ConnectionId, result.NormalizedHandle, Context.Abort);
        }

        operation.Dispose();
        if (registered && socialLobby is not null && AccountHandle is null)
            await ConnectToLobbyAsync(result.NormalizedHandle, socialLobby);

        return new AuthResultDto(result.Authenticated, result.Status.ToString(), result.NormalizedHandle)
        {
            BanUntilUnixMs = result.Status == PlayerIdentityStatus.Banned && playerIdentityStore is not null
                ? (await playerIdentityStore.FindAsync(result.NormalizedHandle, Context.ConnectionAborted))?.BanUntilUtc?.ToUnixTimeMilliseconds()
                : null
        };
    }

    private async Task ConnectToLobbyAsync(string account, SocialLobby lobby)
    {
        var cancellationToken = Context.ConnectionAborted;
        await Groups.AddToGroupAsync(Context.ConnectionId, SocialLobby.AllAccounts, cancellationToken);
        await Groups.AddToGroupAsync(Context.ConnectionId, SocialLobby.AccountGroup(account), cancellationToken);

        IMatchSession? room = null;
        await using (var sends = new ClientSends(logger))
        using (var operation = await PlayerOperations.BeginAsync(cancellationToken, account))
        {
            if (!IsCurrentConnectionAuthenticated(out var signedIn) || signedIn != account || AccountHandle is not null)
                return;

            var privacy = await playerIdentity!.GetPrivacyAsync(account, cancellationToken);
            if (privacy is null) return;
            var match = await sessions.FindActiveMatchmakingForReconnectAsync(account, cancellationToken);
            if (match?.RoomId is { } roomId)
                room = await sessions.FindAsync(roomId, cancellationToken);

            using var presence = await lobby.EnterAsync(cancellationToken);
            if (room?.MatchmakingResultFor(account, unclaimedOnly: true) is null)
                room = null;
            Context.Items[RegisteredAccountItemKey] = account;
            var connected = lobby.Connect(account, Context.ConnectionId, privacy, room);
            if (connected) lobby.Refresh(account, Clients, sends);
        }

        // The room and seat can change while presence is being published.
        if (!cancellationToken.IsCancellationRequested && AccountHandle == account
            && room?.MatchmakingResultFor(account, unclaimedOnly: true) is { } currentMatch)
            await Clients.Caller.Matchmaking(MatchmakingMessage(currentMatch, account));
    }

    private string? JoinedRoomId => Context.Items.TryGetValue(JoinedRoomItemKey, out var joined)
        && joined is RoomMembership room ? room.RoomId : null;

    public override Task OnConnectedAsync()
    {
        diagnostics?.Connected(Context);
        return base.OnConnectedAsync();
    }

    public Task ReportDisconnect(string? reason, int durationMs, bool wasHidden, bool wasOffline, int retryCount)
    {
        if (reason is { Length: > 256 } || durationMs is < 0 or > 86_400_000 || retryCount is < 1 or > 30_000
            || !IsCurrentConnectionAuthenticated(out var handle) || diagnostics?.StartReport(Context.ConnectionId) is not { } correlationId)
            return Task.CompletedTask;

        logger?.LogInformation("SignalR client disconnect {CorrelationId} {PlayerId} {RoomId} {CloseReason} duration={DurationMs} ms hidden={WasHidden} offline={WasOffline} retries={RetryCount}",
            correlationId, handle, JoinedRoomId, ConnectionDiagnostics.BrowserReason(reason),
            durationMs, wasHidden, wasOffline, retryCount);
        return Task.CompletedTask;
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        // Read the bound handle even when the transport has already been revoked.
        Context.Items.TryGetValue(AuthenticatedHandleItemKey, out var bound);
        diagnostics?.Disconnected(Context.ConnectionId, bound as string, JoinedRoomId, exception,
            lifetime?.ApplicationStopping.IsCancellationRequested == true, logger);
        if (bound is string handle)
        {
            var registeredHandle = Context.Items.TryGetValue(RegisteredAccountItemKey, out var account) ? account as string : null;
            using (await PlayerOperations.BeginAsync(CancellationToken.None, handle))
                await DisconnectFromQueuesAsync(handle, registeredHandle);

            if (registeredHandle is not null && socialLobby is not null)
            {
                await socialLobby.DisconnectAsync(registeredHandle, Context.ConnectionId, Clients);
            }
        }
        await base.OnDisconnectedAsync(exception);
    }

    // The account lock covers both queue removals before lobby changes or pushes can yield.
    private async ValueTask DisconnectFromQueuesAsync(string handle, string? registeredHandle)
    {
        playerConnections?.Disconnect(Context.ConnectionId);
        spectators?.Disconnect(Context.ConnectionId);
        var lastConnection = playerConnections?.IsConnected(handle) == false;
        var quickIdle = matchmakingQueue?.LeaveWaitingConnection(handle, Context.ConnectionId) == true;
        var rankedIdle = rankedQueue?.LeaveWaitingConnection(handle, Context.ConnectionId) == true;
        if (lastConnection)
            ForgetQueues(handle, matchmakingQueue, rankedQueue);

        if (registeredHandle is null || socialLobby is null) return;
        if (lastConnection)
        {
            using var lobby = await EnterSocialLobbyAsync(CancellationToken.None);
            socialLobby.ClearMatchmaking(registeredHandle);
            return;
        }
        if (quickIdle) await socialLobby.ApplyMatchmakingAsync(new(MatchmakingStates.Idle, handle), false, null);
        if (rankedIdle) await socialLobby.ApplyMatchmakingAsync(new(MatchmakingStates.Idle, handle), true, null);
    }

    public Task LeaveRoom() => LeaveCurrentRoomAsync(closeWaitingRoom: true);

    // Cancelling a return to the table must not close a waiting room hosted in another tab.
    public Task LeaveRoomConnection() => LeaveCurrentRoomAsync(closeWaitingRoom: false);

    private async Task LeaveCurrentRoomAsync(bool closeWaitingRoom)
    {
        if (!Context.Items.TryGetValue(JoinedRoomItemKey, out var joined) || joined is not RoomMembership room
            || !IsCurrentConnectionAuthenticated(out var playerId) || playerId != room.PlayerId)
            return;

        try
        {
            await using var sends = new ClientSends(logger);
            using var roomOperation = playerConnections?.IsConnectionInRoom(Context.ConnectionId, room.RoomId) == false
                ? null : await sessions.RoomOperations.BeginAsync(Context.ConnectionAborted, room.RoomId);
            // Closing a room clears the registry, but only this connection can clear its local seat and groups.
            if (roomOperation is null || playerConnections?.IsConnectionInRoom(Context.ConnectionId, room.RoomId) == false)
            {
                await RemoveRoomGroups();
                return;
            }
            if (closeWaitingRoom)
                await LeavePreviousRoomAsync(room.RoomId, playerId, sends, leaving: true);
            else
                await DetachRoomConnectionAsync(room.RoomId, sends, refresh: true);
        }
        catch (Exception exception) when (exception is MatchSessionException or ArgumentException
            or InvalidOperationException or System.Data.Common.DbException)
        {
            await SendError(room.RoomId, room.PlayerId, 0, exception);
        }
    }

    private async Task LeavePreviousRoomAsync(string currentRoomId, string playerId, ClientSends sends, bool leaving = false)
    {
        var callerIsInRoom = Context.Items.TryGetValue(JoinedRoomItemKey, out var joined)
            && joined is RoomMembership membership && membership.RoomId == currentRoomId && membership.PlayerId == playerId;
        var session = await sessions.FindAsync(currentRoomId, Context.ConnectionAborted);
        var roomConnections = playerConnections?.ConnectionIdsInRoom(currentRoomId) ?? [];
        var removed = false;
        if (session is not null && CanAbandonWaitingRoom(session, playerId))
        {
            var result = await sessions.CloseUnfinishedRoomAsync(currentRoomId, async token =>
            {
                if (!CanAbandonWaitingRoom(session, playerId)) return false;
                return developmentMatchStore is null
                    || await developmentMatchStore.DeleteUnfinishedAsync(currentRoomId, null, token);
            }, Context.ConnectionAborted);
            removed = result == DevelopmentMatchRemoval.Removed;
            if (!removed && !leaving)
                throw new MatchSessionException(ErrorCodes.ServerBusy, "无法关闭当前等待房间，请稍后重试。");
            if (removed)
            {
                if (!leaving)
                {
                    var others = roomConnections.Where(id => id != Context.ConnectionId).ToArray();
                    if (others.Length > 0)
                        sends.Start(() => Clients.Clients(others).RoomClosed(
                            new RoomClosedDto(currentRoomId, "你在另一个页面进了别的房间，这个房间已关闭。")));
                }
                if (AccountHandle is { } closedHandle && socialLobby is not null)
                {
                    using var entry = await EnterSocialLobbyAsync(CancellationToken.None);
                    foreach (var connectionId in roomConnections)
                        socialLobby.ClearRoomIfMatches(closedHandle, connectionId, currentRoomId);
                    if (callerIsInRoom)
                        socialLobby.ClearRoomIfMatches(closedHandle, Context.ConnectionId, currentRoomId);
                    if (leaving) socialLobby.Refresh(closedHandle, Clients, sends);
                }
                if (leaving)
                    sends.Start(() => Clients.Group(RoomGroup(currentRoomId))
                        .RoomClosed(new RoomClosedDto(currentRoomId, "房主放弃了等待中的房间")));
                if (publicMatches is not null)
                    await publicMatches.RemoveAsync(currentRoomId, CancellationToken.None);
            }
        }

        if (removed)
        {
            foreach (var connectionId in roomConnections)
            {
                playerConnections?.LeaveRoom(connectionId, currentRoomId);
                await Groups.RemoveFromGroupAsync(connectionId, RoomGroup(currentRoomId));
                await Groups.RemoveFromGroupAsync(connectionId, PlayerGroup(currentRoomId, playerId));
            }
            if (callerIsInRoom) await RemoveRoomGroups();
        }
        else if (callerIsInRoom)
            await DetachRoomConnectionAsync(currentRoomId, sends, refresh: leaving);
    }

    private async Task DetachRoomConnectionAsync(string roomId, ClientSends sends, bool refresh)
    {
        playerConnections?.LeaveRoom(Context.ConnectionId, roomId);
        await RemoveRoomGroups();
        if (AccountHandle is { } handle && socialLobby is not null)
        {
            using var entry = await EnterSocialLobbyAsync();
            socialLobby.ClearRoomIfMatches(handle, Context.ConnectionId, roomId);
            if (refresh) socialLobby.Refresh(handle, Clients, sends);
        }
    }

    private Task<T> SwitchRoomAsync<T>(string roomId, string playerId, Func<ValueTask<T>> enter,
        Func<ValueTask>? validate = null) =>
        SwitchRoomAsync(roomId, playerId, async leavePreviousRooms =>
        {
            if (validate is not null) await validate();
            await leavePreviousRooms();
            return await enter();
        });

    private delegate ValueTask LeavePreviousRooms(IMatchSession? joinedRoom = null);

    private async Task<T> SwitchRoomAsync<T>(string roomId, string playerId, Func<LeavePreviousRooms, ValueTask<T>> enter)
    {
        await using var sends = new ClientSends(logger);
        IReadOnlyList<string> presencePlayers = [];
        try
        {
            using var account = await PlayerOperations.BeginAsync(Context.ConnectionAborted, playerId);
            using var rooms = await BeginRoomTransitionAsync(roomId, playerId, out var previousRooms);
            if (RoomIdentityError(playerId) is { } error)
                throw new MatchSessionException(error.Code, error.Message);

            return await enter(LeavePreviousRoomsAsync);

            async ValueTask LeavePreviousRoomsAsync(IMatchSession? joinedRoom)
            {
                // Filling the last seat changes the host's presence too. Publish after releasing the room locks.
                if (socialLobby is not null)
                    presencePlayers = joinedRoom?.Players ?? (AccountHandle is { } handle ? [handle] : []);
                foreach (var previousRoom in previousRooms)
                {
                    // Returning to results only vacates a waiting room if this was its last connection.
                    if (joinedRoom?.Status == MatchStatuses.Finished
                        && playerConnections?.ConnectionIdsInRoom(previousRoom).Any(id => id != Context.ConnectionId) == true)
                        continue;

                    // Once a new seat has committed, cleanup cannot turn it into a rejected entry.
                    try { await LeavePreviousRoomAsync(previousRoom, playerId, sends); }
                    catch (Exception ex) when (joinedRoom is not null
                        && ex is InvalidOperationException or System.Data.Common.DbException)
                    {
                        logger?.LogWarning(ex, "Could not close {PreviousRoomId} after joining {RoomId} for {PlayerId}",
                            previousRoom, roomId, playerId);
                    }
                }
            }
        }
        finally
        {
            if (presencePlayers.Count > 0)
                sends.Start(() => RefreshRoomPresenceAsync(socialLobby, Clients, presencePlayers, logger));
        }
    }

    private async Task<bool> JoinDestinationAsync(IMatchSession session, PlayerSessionDto seat, MessageType type,
        bool markEntered = true)
    {
        var roomId = session.RoomId;
        var playerId = seat.PlayerId;
        Task? joined = null;
        await using var sends = new ClientSends(logger);
        using (await sessions.RoomOperations.BeginAsync(Context.ConnectionAborted, roomId))
        {
            // The destination can be closed while the previous room's notification is in flight.
            if (ReferenceEquals(await sessions.FindAsync(roomId, Context.ConnectionAborted), session))
            {
                if (!await JoinRoomGroupsAsync(roomId, playerId)) return false;
                joined = Clients.Caller.Joined(new WsServerMessage(type, roomId, playerId, 0, seat));
                SendRoomJoinedViews(session, roomId, playerId, sends, type);
            }
        }
        if (joined is null)
        {
            await SendClientError(roomId, playerId, ErrorCodes.MatchNotFound, "找不到房间。");
            return false;
        }
        await joined;
        if (markEntered) await session.MarkMatchmakingSeatEnteredAsync(playerId);
        return true;
    }

    public async Task SignOut()
    {
        if (!IsCurrentConnectionAuthenticated(out var handle)) return;

        var registeredHandle = AccountHandle;
        using (await PlayerOperations.BeginAsync(CancellationToken.None, handle))
        {
            if (!IsCurrentConnectionAuthenticated(out _)) return;

            await DisconnectFromQueuesAsync(handle, registeredHandle);
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, MatchmakingPlayerGroup(handle, ranked: false),
                CancellationToken.None);
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, MatchmakingPlayerGroup(handle, ranked: true),
                CancellationToken.None);
            await RemoveRoomGroups();

            Context.Items.Remove(AuthenticatedHandleItemKey);
            Context.Items.Remove(SignedInItemKey);
            Context.Items.Remove(RegisteredAccountItemKey);
            Context.Items.Remove(DeckAccountItemKey);
        }

        if (registeredHandle is not null && socialLobby is not null)
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, SocialLobby.AllAccounts, CancellationToken.None);
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, SocialLobby.AccountGroup(registeredHandle), CancellationToken.None);
            await socialLobby.DisconnectAsync(registeredHandle, Context.ConnectionId, Clients);
        }
    }

    private ValueTask<IDisposable> BeginRoomTransitionAsync(string nextRoomId, string playerId, out string[] previousRooms)
    {
        IEnumerable<string> connectedRooms = playerConnections?.RoomIdsFor(playerId) ?? [];
        if (Context.Items.TryGetValue(JoinedRoomItemKey, out var joined)
            && joined is RoomMembership previous && previous.PlayerId == playerId)
            connectedRooms = connectedRooms.Prepend(previous.RoomId);

        previousRooms = connectedRooms.Where(roomId => roomId != nextRoomId).Distinct(StringComparer.Ordinal).ToArray();
        return sessions.RoomOperations.BeginAsync(Context.ConnectionAborted, previousRooms.Append(nextRoomId).ToArray());
    }

    private static bool CanAbandonWaitingRoom(IMatchSession session, string playerId) =>
        session.IsUnfinished
        && session.Status == MatchStatuses.Seating
        && session.Players.Count == 1
        && session.Players[0] == playerId;

    public async Task<ChatReceiptDto> SendChat(string roomId, string playerId, string clientMessageId, string text)
    {
        roomId = NormalizeRoomId(roomId);
        var normalizedPlayerId = PlayerIdentityService.NormalizeHandle(playerId);
        if (RoomIdentityError(normalizedPlayerId) is { } identityError)
            return new ChatReceiptDto(false, null, identityError.Code, identityError.Message);

        if (!Context.Items.TryGetValue(JoinedRoomItemKey, out var joined)
            || joined is not RoomMembership room || room.RoomId != roomId || room.PlayerId != normalizedPlayerId
            || await sessions.FindAsync(roomId, Context.ConnectionAborted) is not { } session
            || session.TickForSeatedPlayer(normalizedPlayerId) is not { } tick)
        {
            return new ChatReceiptDto(false, null, ErrorCodes.PlayerNotInRoom, "请先入座再发消息。");
        }

        var (receipt, message, length) = (roomChat ?? DefaultRoomChat)
            .Prepare(roomId, normalizedPlayerId, clientMessageId, text);
        if (message is not null)
        {
            logger?.LogInformation("Room chat {RoomId} {PlayerId} {MessageId} {CharacterCount}",
                roomId, normalizedPlayerId, message.MessageId, length);
            await Clients.Group(RoomGroup(roomId)).Chat(new WsServerMessage(
                MessageType.CHAT, roomId, normalizedPlayerId, tick, message));
        }
        return receipt;
    }

    public async Task<PingReceiptDto> SendPing(string roomId, string playerId, string clientPingId, string targetId)
    {
        roomId = NormalizeRoomId(roomId);
        var normalizedPlayerId = PlayerIdentityService.NormalizeHandle(playerId);
        if (RoomIdentityError(normalizedPlayerId) is { } identityError)
            return new PingReceiptDto(false, null, identityError.Code, identityError.Message);

        if (!Context.Items.TryGetValue(JoinedRoomItemKey, out var joined)
            || joined is not RoomMembership room || room.RoomId != roomId || room.PlayerId != normalizedPlayerId
            || await sessions.FindAsync(roomId, Context.ConnectionAborted) is not { } session
            || session.TickForSeatedPlayer(normalizedPlayerId) is null)
        {
            return new PingReceiptDto(false, null, ErrorCodes.PlayerNotInRoom, "请先入座再标记。");
        }

        var (receipt, message) = (roomPing ?? DefaultRoomPing)
            .Prepare(roomId, normalizedPlayerId, clientPingId, targetId, session);
        if (message is not null)
        {
            logger?.LogInformation("Room ping {RoomId} {PlayerId} {PingId} {TargetId}",
                roomId, normalizedPlayerId, receipt.PingId, targetId);
            await Clients.Group(RoomGroup(roomId)).Ping(message);
        }
        return receipt;
    }

    public Task<MatchmakingStatusDto> EnqueueMatchmaking(string playerId, MatchmakingDeckDto? deck) =>
        EnqueueMatchmakingAsync(playerId, deck, matchmakingQueue, ranked: false);

    public Task<MatchmakingStatusDto> EnqueueRankedMatchmaking(string playerId, MatchmakingDeckDto? deck) =>
        EnqueueMatchmakingAsync(playerId, deck, rankedQueue, ranked: true);

    private async Task<MatchmakingStatusDto> EnqueueMatchmakingAsync(string playerId, MatchmakingDeckDto? deck,
        IMatchmakingQueue? queue, bool ranked)
    {
        var normalizedPlayerId = PlayerIdentityService.NormalizeHandle(playerId);
        if (TryRejectUnauthenticatedOrMismatchedIdentity(
                normalizedPlayerId,
                out var rejected,
                out var rejection))
        {
            await rejection;
            return rejected;
        }

        if (queue is null)
        {
            var result = RejectedMatchmakingStatus(
                normalizedPlayerId,
                ErrorCodes.UnsupportedCommand,
                "匹配队列未配置。");
            await SendMatchmakingError(normalizedPlayerId, result);
            return result;
        }

        if (tournamentStore is not null
            && await TournamentQueueRules.HasPendingMatchAsync(tournamentStore, normalizedPlayerId, Context.ConnectionAborted))
        {
            var pending = RejectedMatchmakingStatus(normalizedPlayerId, ErrorCodes.PlayerBusy, TournamentQueueRules.PendingMatchMessage);
            await SendMatchmakingError(normalizedPlayerId, pending);
            return pending;
        }

        var (snapshot, deckError) = await ValidateQueuedDeckAsync(deck, Context.ConnectionAborted);
        if (snapshot is null)
        {
            var result = RejectedMatchmakingStatus(normalizedPlayerId, ErrorCodes.InvalidDeck, deckError!);
            await SendMatchmakingError(normalizedPlayerId, result);
            return result;
        }

        if (ranked && matchResultStore is not null)
        {
            var completed = await matchResultStore.CountCompletedMatchesAsync(normalizedPlayerId, Context.ConnectionAborted);
            var remaining = Math.Max(0, 3 - completed);
            if (remaining > 0)
            {
                var busy = await sessions.FindActiveRoomForPlayerAsync(normalizedPlayerId, Context.ConnectionAborted) is not null;
                var locked = busy
                    ? RejectedMatchmakingStatus(normalizedPlayerId, ErrorCodes.PlayerBusy, "请先离开当前房间。")
                    : RejectedMatchmakingStatus(normalizedPlayerId, ErrorCodes.RankedLocked,
                        $"完成 {remaining} 局对局后即可参加排位。") with { MatchesRemaining = remaining };
                await SendMatchmakingError(normalizedPlayerId, locked);
                return locked;
            }
        }

        await Groups.AddToGroupAsync(
            Context.ConnectionId,
            MatchmakingPlayerGroup(normalizedPlayerId, ranked),
            Context.ConnectionAborted);

        await using var sends = new ClientSends(logger);
        var removed = new List<MatchmakingQueueResult>();
        MatchmakingQueueResult queueResult;
        try
        {
            queueResult = await queue.EnqueueAsync(normalizedPlayerId, Context.ConnectionId, Context.ConnectionAborted,
                (result, room) => ApplyQueueChangeAsync(result, room, ranked, matchmakingQueue, rankedQueue, socialLobby, removed),
                () => IsCurrentConnectionAuthenticated(out var handle) && handle == normalizedPlayerId,
                snapshot);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Data.Common.DbException)
        {
            queueResult = new(MatchmakingStates.Rejected, normalizedPlayerId, ErrorCode: ErrorCodeFor(ex),
                Message: ex is System.Data.Common.DbException ? "服务端暂时无法处理匹配。" : ex.Message);
        }
        finally
        {
            // A later candidate can cancel the admission after an earlier opponent has already left the queue.
            foreach (var idle in removed)
                if (idle.PlayerId != normalizedPlayerId) PublishIdle(idle, ranked, socialLobby, Clients, sends);
        }

        // Both seats are committed. Notify the opponent even if this caller has disconnected.
        if (queueResult is { CreatedMatch: true, OpponentPlayerId: { } matchedOpponent })
        {
            await Clients.Group(MatchmakingPlayerGroup(matchedOpponent, ranked))
                .Matchmaking(MatchmakingMessage(queueResult, matchedOpponent));
        }
        else if (queueResult is { State: MatchmakingStates.Rejected, OpponentPlayerId: { } affectedOpponent })
        {
            await Clients.Group(MatchmakingPlayerGroup(affectedOpponent, ranked))
                .Matchmaking(MatchmakingMessage(queueResult, affectedOpponent));
        }

        if (socialLobby is not null)
            await socialLobby.PublishMatchmakingAsync(queueResult, Clients);

        if (!IsCurrentConnectionAuthenticated(out _))
            return RejectedMatchmakingStatus(normalizedPlayerId, ErrorCodes.AuthenticationRequired, "匹配需要先完成身份认证。");
        if (queueResult.State == MatchmakingStates.Rejected)
        {
            logger?.LogWarning("Rejected {Mode} matchmaking for {PlayerId} in {RoomId} with {ErrorCode}",
                ranked ? "ranked" : "quick", normalizedPlayerId, "(new)", queueResult.ErrorCode ?? ErrorCodes.ServerBusy);
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, MatchmakingPlayerGroup(normalizedPlayerId, ranked), Context.ConnectionAborted);
            var result = RejectedMatchmakingStatus(normalizedPlayerId, queueResult.ErrorCode ?? ErrorCodes.ServerBusy, queueResult.Message ?? RoomCapacity.BusyMessage);
            await SendMatchmakingError(normalizedPlayerId, result);
            return result;
        }

        Task callerPush;
        using (await PlayerOperations.BeginAsync(Context.ConnectionAborted, normalizedPlayerId))
        {
            if (!IsCurrentConnectionAuthenticated(out _))
                return RejectedMatchmakingStatus(normalizedPlayerId, ErrorCodes.AuthenticationRequired, "匹配需要先完成身份认证。");
            var current = queueResult.ReadCurrent();
            // An overtaking match already notified the group. Send IDLE with the final receipt below.
            callerPush = current.State == MatchmakingStates.Idle
                || current.State == MatchmakingStates.Matched && !queueResult.CreatedMatch
                ? Task.CompletedTask
                : Clients.Caller.Matchmaking(MatchmakingMessage(current, normalizedPlayerId));
        }
        await callerPush;
        if (!IsCurrentConnectionAuthenticated(out _))
            return RejectedMatchmakingStatus(normalizedPlayerId, ErrorCodes.AuthenticationRequired, "匹配需要先完成身份认证。");
        // Another page can enter a room during either push and clear the queue without notifying this page.
        var receipt = queueResult.ReadCurrent();
        if (receipt.State == MatchmakingStates.Idle)
            await Clients.Caller.Matchmaking(MatchmakingMessage(receipt, normalizedPlayerId));
        return MatchmakingStatusFor(receipt, normalizedPlayerId);
    }

    public Task<MatchmakingStatusDto> CancelMatchmaking(string playerId) =>
        CancelMatchmakingAsync(playerId, matchmakingQueue, ranked: false);

    public Task<MatchmakingStatusDto> CancelRankedMatchmaking(string playerId) =>
        CancelMatchmakingAsync(playerId, rankedQueue, ranked: true);

    private async Task<MatchmakingStatusDto> CancelMatchmakingAsync(string playerId, IMatchmakingQueue? queue, bool ranked)
    {
        var normalizedPlayerId = PlayerIdentityService.NormalizeHandle(playerId);
        if (TryRejectUnauthenticatedOrMismatchedIdentity(
                normalizedPlayerId,
                out var rejected,
                out var rejection))
        {
            await rejection;
            return rejected;
        }

        if (queue is null)
        {
            var result = RejectedMatchmakingStatus(
                normalizedPlayerId,
                ErrorCodes.UnsupportedCommand,
                "匹配队列未配置。");
            await SendMatchmakingError(normalizedPlayerId, result);
            return result;
        }

        MatchmakingQueueResult queueResult;
        try
        {
            queueResult = await queue.CancelAsync(normalizedPlayerId, Context.ConnectionAborted,
                socialLobby is null ? null : (result, room) => socialLobby.ApplyMatchmakingAsync(result, ranked, room),
                () => IsCurrentConnectionAuthenticated(out var handle) && handle == normalizedPlayerId);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            var result = RejectedMatchmakingStatus(
                normalizedPlayerId,
                ErrorCodeFor(ex),
                ex.Message);
            await SendMatchmakingError(normalizedPlayerId, result);
            return result;
        }

        if (queueResult.State == MatchmakingStates.Rejected)
            return RejectedMatchmakingStatus(normalizedPlayerId, queueResult.ErrorCode!, queueResult.Message!);

        // If pairing won the account lock, its notification still needs this group.
        if (queueResult.State is MatchmakingStates.Matched or MatchmakingStates.Idle)
            return MatchmakingStatusFor(queueResult, normalizedPlayerId);

        await Groups.RemoveFromGroupAsync(
            Context.ConnectionId,
            MatchmakingPlayerGroup(normalizedPlayerId, ranked),
            Context.ConnectionAborted);
        if (socialLobby is not null)
            await socialLobby.PublishMatchmakingAsync(queueResult, Clients);

        var callerStatus = MatchmakingStatusFor(queueResult, normalizedPlayerId);
        await Clients.Caller.Matchmaking(new WsServerMessage(
            MessageType.MATCHMAKING,
            string.Empty,
            normalizedPlayerId,
            0,
            callerStatus));
        return callerStatus;
    }

    // SignalR binds argument counts exactly; C# optional parameters do not make
    // additional wire arguments optional for existing one-argument clients.
    public Task<CreatePublicMatchResultDto?> CreatePublicMatch(string playerId) =>
        CreatePublicMatchWithOptions(playerId, new CreatePublicMatchOptionsDto());

    public async Task<CreatePublicMatchResultDto?> CreatePublicMatchWithOptions(
        string playerId,
        CreatePublicMatchOptionsDto options)
    {
        var normalizedPlayerId = PlayerIdentityService.NormalizeHandle(playerId);
        if (TryRejectPublicMatchIdentity(normalizedPlayerId, out var rejection))
        {
            await rejection;
            return null;
        }

        CreatePublicMatchOptionsDto normalizedOptions;
        RoomPassword? password;
        try
        {
            password = RoomPassword.Create(options);
            // Normalize reconstructs just the format settings. No credentials go to the directory or game.
            normalizedOptions = PublicMatchCreation.Normalize(options);
        }
        catch (ArgumentException exception)
        {
            await SendClientError(
                string.Empty,
                normalizedPlayerId,
                ErrorCodes.InvalidPayload,
                exception.Message);
            return null;
        }

        if (publicMatches is null)
        {
            await SendClientError(
                string.Empty,
                normalizedPlayerId,
                ErrorCodes.UnsupportedCommand,
                "公开对局目录未配置。");
            return null;
        }

        IReadOnlyDictionary<string, SealedPoolGeneration>? poolOverrides = null;
        if (normalizedOptions.ReuseSealedPoolsFromRoomId is { } sourceRoomId)
        {
            if (!MatchResumeConfiguration.IsEnabled(configuration, hostEnvironment))
            {
                await SendClientError(string.Empty, normalizedPlayerId, ErrorCodes.MatchResumeDisabled,
                    "复用旧卡池功能当前未启用。");
                return null;
            }
            if (developmentMatchStore is null)
            {
                await SendClientError(string.Empty, normalizedPlayerId, ErrorCodes.SealedPoolSourceUnavailable,
                    "复用旧卡池需要已配置的 PostgreSQL 存档。");
                return null;
            }

            var source = await developmentMatchStore.FindRoomAsync(sourceRoomId, Context.ConnectionAborted);
            var sourceState = source?.State;
            if (source is null || sourceState?.SessionOptions?.DeckFormat != OfficialDeckFormat.Sealed
                || sourceState.PlayerSealedPools is null)
            {
                await SendClientError(string.Empty, normalizedPlayerId, ErrorCodes.SealedPoolSourceInvalid,
                    "旧房间没有可复用的现开卡池。");
                return null;
            }
            if (!source.HasParticipant(normalizedPlayerId))
            {
                await SendClientError(string.Empty, normalizedPlayerId, ErrorCodes.SealedPoolReuseNotAllowed,
                    "只有旧房间的参与者可以复用卡池。");
                return null;
            }
            if (source.ReusableSealedPools() is not { } sourcePools)
            {
                await SendClientError(string.Empty, normalizedPlayerId, ErrorCodes.SealedPoolSourceInvalid,
                    "旧房间需要保有两位参与者的完整现开卡池。");
                return null;
            }
            var sourceOptions = sourceState.SessionOptions!;
            if (sourceOptions.SealedSetCode != normalizedOptions.SetCode
                || !(sourceOptions.SealedPacks ?? []).SequenceEqual(normalizedOptions.Packs ?? []))
            {
                await SendClientError(string.Empty, normalizedPlayerId, ErrorCodes.SealedPoolSourceInvalid,
                    "新房间的系列和卡包组合必须与旧房间相同。");
                return null;
            }
            poolOverrides = sourcePools;
        }

        var roomId = NormalizeRoomId(RoomCodeGenerator.NewRoomId());
        IMatchSession session;
        PlayerSessionDto playerSession;
        PublicMatchDto match;
        try
        {
            var roomOptions = normalizedOptions.Format == MatchFormats.Sealed
                ? MatchSessionOptions.ForSealed(normalizedOptions.SetCode, normalizedOptions.Packs,
                    normalizedOptions.BestOf, normalizedOptions.TwoPlayerDraft, normalizedOptions.DraftSets, poolOverrides)
                : normalizedOptions.BestOf == 3
                    ? MatchSessionOptions.ForConstructedSeries(normalizedOptions.OpeningRule)
                    : normalizedOptions.Practice || normalizedOptions.OpeningRule != OpeningRules.Standard
                        ? MatchSessionOptions.ForOpeningRule(normalizedOptions.OpeningRule)
                        : sessions.PlayerRoomDefaults;
            roomOptions = roomOptions with
            {
                Mode = normalizedOptions.Practice ? MatchModes.Practice : roomOptions.Mode,
                RewindAllowed = true,
                AllowSpectators = normalizedOptions.AllowSpectators
            };
            (session, playerSession, match) = await SwitchRoomAsync(roomId, normalizedPlayerId, async leavePreviousRooms =>
            {
                // A failed lock write or draft pool check must leave the original room intact.
                var deferLeaving = normalizedOptions.TwoPlayerDraft || password is not null;
                if (!deferLeaving) await leavePreviousRooms();
                if (IsAtRoomLimit())
                    throw new MatchSessionException(ErrorCodes.ServerBusy, RoomCapacity.BusyMessage);
                var (destination, seat) = await sessions.CreatePlayerRoomAsync(
                    roomId, normalizedPlayerId, roomOptions, Context.ConnectionAborted, password);
                if (deferLeaving) await leavePreviousRooms(destination);
                var listing = await publicMatches.CreateAsync(roomId, normalizedPlayerId, normalizedOptions,
                    Context.ConnectionAborted, destination.HasPassword, destination.CreatedAtUtc);
                await ApplyRoomEntryAsync(normalizedPlayerId, destination);
                return (destination, seat, listing);
            });
            if (match.TwoPlayerDraft)
                logger?.LogInformation("Created draft room {RoomId} for {PlayerId} with {PackCount} packs",
                    roomId, normalizedPlayerId, match.DraftPackCount);
            if (normalizedOptions.ReuseSealedPoolsFromRoomId is { } reusedRoom)
                logger?.LogInformation("Created sealed room {RoomId} from pools of room {SourceRoomId} for {PlayerId}",
                    roomId, reusedRoom, normalizedPlayerId);
        }
        catch (Exception ex) when (ex is MatchSessionException or ArgumentException or InvalidOperationException
            or System.Data.Common.DbException)
        {
            await SendError(roomId, normalizedPlayerId, 0, ex);
            return null;
        }

        if (!await JoinDestinationAsync(session, playerSession, MessageType.JOIN, markEntered: false)) return null;
        return new CreatePublicMatchResultDto(match, playerSession);
    }

    public async Task<IReadOnlyList<PublicMatchDto>> ListPublicMatches()
    {
        return publicMatches is null
            ? []
            : await publicMatches.ListOpenAsync(Context.ConnectionAborted);
    }

    public async Task<RoomListDto?> ListPublicMatchesWithOptions(RoomListQueryDto query)
    {
        if (AccountHandle is not { } viewer)
        {
            await SendClientError(string.Empty, string.Empty, ErrorCodes.AccountRequired, "请先登录注册账号。");
            return null;
        }
        try
        {
            if (lobbyActivity is null)
                throw new MatchSessionException(ErrorCodes.ServerBusy, "房间列表暂不可用。");
            return await lobbyActivity.ListRoomsAsync(query, viewer, Context.ConnectionAborted, SpectatorEntries(viewer));
        }
        catch (MatchSessionException error)
        {
            await SendClientError(string.Empty, viewer, error.Code, error.Message);
            return null;
        }
    }

    public async Task<RoomPreviewDto?> PreviewRoom(string roomId)
    {
        if (!IsCurrentConnectionAuthenticated(out var playerId))
        {
            await SendClientError(string.Empty, playerId, ErrorCodes.AuthenticationRequired, "请先连接并完成身份认证。");
            return null;
        }
        try { roomId = NormalizeRoomId(roomId); }
        catch (ArgumentException exception)
        {
            await SendClientError(string.Empty, playerId, ErrorCodes.InvalidPayload, exception.Message);
            return null;
        }

        try
        {
            var row = await sessions.PreviewRoomAsync(roomId, playerId, Context.ConnectionAborted);
            return SpectatorEntries(playerId)?.CanOfferRoom(row, playerId) == true ? row with { CanSpectate = true } : row;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Data.Common.DbException)
        {
            await SendError(roomId, playerId, 0, ex);
            return null;
        }
    }

    public Task JoinRoom(string roomId, string playerId, string? reconnectToken = null) =>
        JoinRoomCoreAsync(roomId, playerId, null);

    public Task JoinRoomWithOptions(string roomId, string playerId, JoinRoomOptionsDto options) =>
        JoinRoomCoreAsync(roomId, playerId, options?.ReadPassword());

    private async Task JoinRoomCoreAsync(string roomId, string playerId, string? password)
    {
        try { roomId = NormalizeRoomId(roomId); }
        catch (ArgumentException exception)
        {
            await SendClientError(string.Empty, NormalizeRoomPlayerId(playerId), ErrorCodes.InvalidPayload, exception.Message);
            return;
        }
        var normalizedPlayerId = NormalizeRoomPlayerId(playerId);
        if (RoomIdentityError(normalizedPlayerId) is { } identityError)
        {
            await SendClientError(roomId, normalizedPlayerId, identityError.Code, identityError.Message);
            return;
        }

        IMatchSession session;
        PlayerSessionDto playerSession;
        try
        {
            var approval = await sessions.PrepareRoomJoinAsync(roomId, normalizedPlayerId, password, Context.ConnectionAborted);
            (session, playerSession) = await SwitchRoomAsync(roomId, normalizedPlayerId, async leavePreviousRooms =>
            {
                using var roomEntry = playerConnections?.BeginRoomEntry(roomId);
                // SwitchRoomAsync rechecks the authenticated handle under the account and room locks.
                var (destination, seat) = await sessions.JoinPlayerRoomAsync(
                    roomId, normalizedPlayerId, Context.ConnectionAborted, approval, identityVerified: true);

                await leavePreviousRooms(destination);
                if (publicMatches is not null)
                    await publicMatches.NotifyPlayerJoinedAsync(roomId, normalizedPlayerId, Context.ConnectionAborted);
                await ApplyRoomEntryAsync(normalizedPlayerId, destination);
                return (destination, seat);
            });
        }
        catch (Exception ex) when (ex is MatchSessionException or ArgumentException or InvalidOperationException
            or System.Data.Common.DbException)
        {
            logger?.LogInformation("Rejected join to room {RoomId} for {PlayerId}: {ErrorCode}",
                roomId, normalizedPlayerId, ErrorCodeFor(ex));
            await SendError(roomId, normalizedPlayerId, 0, ex);
            return;
        }

        if (await JoinDestinationAsync(session, playerSession, MessageType.JOIN))
            logger?.LogInformation("Joined room {RoomId} for {PlayerId}", roomId, normalizedPlayerId);
    }

    public async Task Reconnect(string roomId, string playerId, string reconnectToken)
    {
        try { roomId = NormalizeRoomId(roomId); }
        catch (ArgumentException exception)
        {
            await SendClientError(string.Empty, NormalizeRoomPlayerId(playerId), ErrorCodes.InvalidPayload, exception.Message);
            return;
        }
        var normalizedPlayerId = NormalizeRoomPlayerId(playerId);
        if (RoomIdentityError(normalizedPlayerId) is { } identityError)
        {
            await SendClientError(roomId, normalizedPlayerId, identityError.Code, identityError.Message);
            return;
        }

        IMatchSession session;
        PlayerSessionDto playerSession;
        try
        {
            (session, playerSession) = await SwitchRoomAsync(roomId, normalizedPlayerId, async leavePreviousRooms =>
            {
                using var roomEntry = playerConnections?.BeginRoomEntry(roomId);
                TournamentRoom? tournamentRoom = null;
                var (destination, seat) = await sessions.ReconnectAsync(
                    roomId, normalizedPlayerId, reconnectToken, Context.ConnectionAborted, async (match, token) =>
                    {
                        if (match is MatchSession { Mode: MatchModes.Tournament, IsUnfinished: true } tournamentMatch)
                        {
                            if (tournamentHub is null || AccountHandle != normalizedPlayerId)
                                throw new MatchSessionException(ErrorCodes.AccountRequired, "需要注册账号。");
                            tournamentRoom = await tournamentHub.RequireReconnectAsync(tournamentMatch, normalizedPlayerId, token);
                        }
                        await leavePreviousRooms(match.Status == MatchStatuses.Finished ? match : null);
                    });
                if (await ApplyRoomEntryAsync(normalizedPlayerId, destination)
                    && tournamentRoom is not null && destination is MatchSession entered)
                    await tournamentHub!.RecordArrivalAsync(entered.TournamentProgress().TournamentId!.Value, tournamentRoom, seat.Seat == "P1");
                return (destination, seat);
            });
        }
        catch (Exception ex) when (ex is MatchSessionException or ArgumentException or InvalidOperationException
            or System.Data.Common.DbException)
        {
            await SendError(roomId, normalizedPlayerId, 0, ex);
            return;
        }

        await JoinDestinationAsync(session, playerSession, MessageType.RECONNECT);
    }

    // 离座只解绑当前连接，对局中的玩家席位仍然保留。
    private RoomMembership? CurrentSeat(string roomId, string handle) =>
        Context.Items.TryGetValue(JoinedRoomItemKey, out var joined)
        && joined is RoomMembership room && room.RoomId == roomId
        && PlayerIdentityService.NormalizeHandle(room.PlayerId) == handle
        && playerConnections?.IsConnectionInRoom(Context.ConnectionId, roomId) != false
            ? room : null;

    public async Task RequestSnapshot(string roomId, string playerId)
    {
        roomId = NormalizeRoomId(roomId);
        var normalizedPlayerId = NormalizeRoomPlayerId(playerId);
        if (RoomIdentityError(normalizedPlayerId) is { } identityError)
        {
            await SendClientError(roomId, normalizedPlayerId, identityError.Code, identityError.Message);
            return;
        }

        try
        {
            var session = await sessions.RequirePlayerRoomAsync(roomId, normalizedPlayerId, Context.ConnectionAborted);
            if (CurrentSeat(roomId, PlayerIdentityService.NormalizeHandle(normalizedPlayerId))?.PlayerId != normalizedPlayerId)
            {
                await SendClientError(roomId, normalizedPlayerId, ErrorCodes.PlayerNotInRoom, "请先入座再读取对局画面。");
                return;
            }
            await using var sends = new ClientSends(logger);
            SendSnapshotAndPrompt(session, roomId, normalizedPlayerId, sends);
        }
        catch (Exception ex) when (ex is MatchSessionException or ArgumentException or InvalidOperationException)
        {
            await SendError(roomId, normalizedPlayerId, 0, ex);
        }
    }

    public async Task<EventHistoryPageDto> RequestEventHistory(string roomId, long afterStep, int limit)
    {
        roomId = NormalizeRoomId(roomId);
        if (!IsCurrentConnectionAuthenticated(out var playerId))
            return new(null, 0, null, [], new ErrorDto(ErrorCodes.AuthenticationRequired, "请先连接并完成身份认证。"));
        if (IsSpectating)
            return new(null, 0, null, [], new ErrorDto(ErrorCodes.SpectatorReadOnly, "请先退出观战。"));

        if (CurrentSeat(roomId, playerId) is not { } room
            || await sessions.FindAsync(roomId, Context.ConnectionAborted) is not { } session)
            return new(null, 0, null, [], new ErrorDto(ErrorCodes.PlayerNotInRoom, "请先入座再读取对局记录。"));

        return await session.ReadEventHistoryAsync(room.PlayerId, afterStep, limit, Context.ConnectionAborted);
    }

    public async Task<RewindTargetListDto> RequestRewindTargets(string roomId)
    {
        roomId = NormalizeRoomId(roomId);
        if (!IsCurrentConnectionAuthenticated(out var playerId))
            return new(null, 0, [], new(ErrorCodes.AuthenticationRequired, "请先连接并完成身份认证。"));
        if (IsSpectating)
            return new(null, 0, [], new(ErrorCodes.SpectatorReadOnly, "请先退出观战。"));

        // Only the connection receiving this seat's snapshots may request its private descriptions.
        if (CurrentSeat(roomId, playerId) is not { } room
            || await sessions.FindAsync(roomId, Context.ConnectionAborted) is not { } session)
            return new(null, 0, [], new(ErrorCodes.PlayerNotInRoom, "请先入座再读取回退列表。"));

        return session.ReadRewindTargets(room.PlayerId);
    }

    public async Task<PromptDiagnosticsDto?> RequestPromptDiagnostics(string roomId)
    {
        roomId = NormalizeRoomId(roomId);
        if (!IsCurrentConnectionAuthenticated(out var playerId) || IsSpectating)
            return null;

        var session = await sessions.FindAsync(roomId, Context.ConnectionAborted);
        if (session is null || CurrentSeat(roomId, playerId) is not { } room)
            return null;

        try
        {
            var prompt = session.PromptFor(room.PlayerId);
            return new(prompt.PromptId, prompt.SnapshotTick, prompt.Inspection, prompt.ObjectContexts, prompt.ServerFlow);
        }
        catch (MatchSessionException ex) when (ex.Code == ErrorCodes.PlayerNotInRoom)
        {
            return null;
        }
    }

    private void SendRoomJoinedViews(IMatchSession session, string roomId, string playerId, ClientSends sends,
        MessageType type = MessageType.JOIN)
    {
        diagnostics?.Seated(Context.ConnectionId, playerId, session, type == MessageType.RECONNECT, logger);
        SendSnapshotAndPrompt(session, roomId, playerId, sends);
        sends.Start(() => SendSpectatorCountAsync(session));
        if (type != MessageType.JOIN) return;
        foreach (var other in session.Players.Where(id => id != playerId))
            SendSnapshotAndPrompt(session, roomId, other, sends, Clients.Group(PlayerGroup(roomId, other)));
    }

    private void SendSnapshotAndPrompt(IMatchSession session, string roomId, string playerId, ClientSends sends,
        IGameClient? recipient = null)
    {
        SnapshotDto snapshot;
        if (session is MatchSession match)
        {
            var capture = match.SnapshotForRankedClock(playerId);
            snapshot = capture.Snapshot with
            {
                RankedClock = rankedClock?.ViewFor(session, capture.RankedClock),
                MatchmakingReadyDeadlineUtc = rankedClock?.ReadyDeadlineFor(session, capture.Snapshot)
            };
        }
        else snapshot = session.SnapshotFor(playerId);
        var prompt = session.PromptFor(playerId);
        recipient ??= Clients.Caller;

        sends.Start(() => recipient.Snapshot(new WsServerMessage(MessageType.SNAPSHOT, roomId, playerId, snapshot.Tick, snapshot)));
        sends.Start(() => recipient.Prompt(new WsServerMessage(MessageType.PROMPT, roomId, playerId, snapshot.Tick, prompt)));
    }

    public Task<CommandReceiptDto> Pass(string roomId, string playerId, string clientIntentId)
    {
        return SubmitCommand(
            NormalizeRoomId(roomId),
            playerId,
            clientIntentId,
            new PassCommand(),
            JsonSerializer.SerializeToElement(new { cmdType = "PASS" }));
    }

    public Task<CommandReceiptDto> EndTurn(string roomId, string playerId, string clientIntentId)
    {
        return SubmitCommand(
            NormalizeRoomId(roomId),
            playerId,
            clientIntentId,
            new EndTurnCommand(),
            JsonSerializer.SerializeToElement(new { cmdType = "END_TURN" }));
    }

    public Task<CommandReceiptDto> Ready(string roomId, string playerId, string clientIntentId)
    {
        return SubmitCommand(
            NormalizeRoomId(roomId),
            playerId,
            clientIntentId,
            new ReadyCommand(),
            JsonSerializer.SerializeToElement(new { cmdType = "READY" }));
    }

    public Task<CommandReceiptDto> SubmitIntent(string roomId, string playerId, string clientIntentId, JsonElement cmd)
    {
        return SubmitCommand(NormalizeRoomId(roomId), playerId, clientIntentId, GameCommandJsonMapper.Map(cmd), cmd.Clone());
    }

    public async Task<StopAtEveryWindowReceiptDto> SetStopAtEveryWindow(
        string roomId, string playerId, string clientIntentId, JsonElement request)
    {
        if (request.ValueKind != JsonValueKind.Object || !request.TryGetProperty("enabled", out var value)
            || value.ValueKind is not (JsonValueKind.True or JsonValueKind.False) || request.EnumerateObject().Count() != 1)
            return new(false, clientIntentId, null, ErrorCodes.InvalidPayload, "请指定是否在每个节点停下。");

        var command = new SetStopAtEveryWindowCommand(value.GetBoolean());
        var receipt = await SubmitCommand(roomId, playerId, clientIntentId, command,
            JsonSerializer.SerializeToElement(new { cmdType = command.CmdType, enabled = command.Enabled }));
        return new(receipt.Accepted, clientIntentId, receipt.Accepted ? command.Enabled : null,
            receipt.ErrorCode, receipt.Accepted ? null : receipt.Message);
    }

    public async Task<PlayCostQuoteDto> PreviewPlayCard(string roomId, PlayCostPreviewRequestDto request)
    {
        roomId = NormalizeRoomId(roomId);
        // The caller cannot supply another player's identity. A read must not create a room.
        if (!IsCurrentConnectionAuthenticated(out var playerId))
            return PlayCostQuoteDto.Rejected(request, -1, ErrorCodes.AuthenticationRequired, "请先连接并完成身份认证。");
        if (IsSpectating)
            return PlayCostQuoteDto.Rejected(request, -1, ErrorCodes.SpectatorReadOnly, "请先退出观战。");
        var session = await sessions.FindAsync(roomId, Context.ConnectionAborted);
        if (session is null || CurrentSeat(roomId, playerId) is not { } room)
            return PlayCostQuoteDto.Rejected(request, -1, ErrorCodes.PlayerNotInRoom, "请先进入对局。");
        try { return await session.PreviewPlayCardAsync(room.PlayerId, request, Context.ConnectionAborted); }
        catch (MatchSessionException ex)
        {
            return PlayCostQuoteDto.Rejected(request, -1, ex.Code, ex.Message);
        }
    }

    public async Task<PlayCostQuoteWithRuneTapsDto> PreviewPlayCardWithRuneTaps(
        string roomId, PlayCostPreviewRequestDto request, IReadOnlyList<string>? tapCandidates)
    {
        roomId = NormalizeRoomId(roomId);
        var quote = await PreviewPlayCard(roomId, request);
        if (!quote.IsValid || quote.Cost is not { MissingMana: > 0 } cost || tapCandidates is null)
            return new(quote, []);

        var selected = request.Command.OptionalCosts ?? [];
        var taps = tapCandidates
            .Where(candidate => candidate?.StartsWith("TAP_RUNE:", StringComparison.Ordinal) == true)
            .Except(selected, StringComparer.Ordinal)
            .Take(cost.MissingMana)
            .ToArray();
        if (taps.Length != cost.MissingMana)
            return new(quote, []);

        // Put the added taps before any selected recycle of the same rune.
        // Keep the order of the choices already made by the player.
        var retry = request with { Command = request.Command with { OptionalCosts = [.. taps, .. selected] } };
        var revisedQuote = await PreviewPlayCard(roomId, retry);
        return new(revisedQuote, revisedQuote.IsValid ? taps : []);
    }

    public async Task SeedScenario(string roomId, string playerId, string scenarioId, string clientIntentId)
    {
        roomId = NormalizeRoomId(roomId);
        var normalizedPlayerId = NormalizeRoomPlayerId(playerId);
        if (RoomIdentityError(normalizedPlayerId) is { } identityError)
        {
            await SendClientError(roomId, normalizedPlayerId, identityError.Code, identityError.Message);
            return;
        }

        var allowDevSeedScenarios = configuration?.GetValue<bool>("Riftbound:AllowDevSeedScenarios") == true;
        if (!allowDevSeedScenarios && hostEnvironment is not null && !hostEnvironment.IsDevelopment())
        {
            await Clients.Caller.Error(new WsServerMessage(
                MessageType.ERROR,
                roomId,
                normalizedPlayerId,
                0,
                new ErrorDto(ErrorCodes.UnsupportedCommand, "载入测试状态仅在开发环境可用。")));
            return;
        }

        ResolutionResult result;
        try
        {
            var session = await RequireCommandRoomAsync(roomId, normalizedPlayerId);
            result = await session.SeedScenarioAsync(
                normalizedPlayerId,
                clientIntentId,
                scenarioId,
                JsonSerializer.SerializeToElement(new { cmdType = "DEV_SEED_SCENARIO", scenarioId }),
                Context.ConnectionAborted);
        }
        catch (Exception ex) when (ex is MatchSessionException or ArgumentException or InvalidOperationException)
        {
            await SendError(roomId, normalizedPlayerId, 0, ex);
            return;
        }

        if (result.IsDuplicate) return;
        await SendEvents(result);

        foreach (var (snapshotPlayerId, snapshot) in result.Snapshots)
        {
            await Clients.Group(PlayerGroup(roomId, snapshotPlayerId)).Snapshot(new WsServerMessage(
                MessageType.SNAPSHOT,
                roomId,
                snapshotPlayerId,
                snapshot.Tick,
                snapshot));
        }

        foreach (var (promptPlayerId, prompt) in result.Prompts)
        {
            await Clients.Group(PlayerGroup(roomId, promptPlayerId)).Prompt(new WsServerMessage(
                MessageType.PROMPT,
                roomId,
                promptPlayerId,
                result.ServerTick,
                prompt));
        }
    }

    private async ValueTask<IMatchSession> RequireCommandRoomAsync(string roomId, string playerId)
    {
        roomId = NormalizeRoomId(roomId);
        try
        {
            return await sessions.RequirePlayerRoomAsync(roomId, playerId, Context.ConnectionAborted);
        }
        catch (MatchSessionException exception) when (exception.Code == ErrorCodes.MatchNotFound)
        {
            if (await sessions.IsClosedRoomAsync(roomId, Context.ConnectionAborted).ConfigureAwait(false))
                throw;
            // Commands against a never-used room keep their existing unseated-player error.
            throw new MatchSessionException(ErrorCodes.PlayerNotInRoom, "玩家不在房间中。");
        }
    }

    private async Task<CommandReceiptDto> SubmitCommand(
        string roomId,
        string playerId,
        string clientIntentId,
        GameCommand command,
        JsonElement rawCommand)
    {
        roomId = NormalizeRoomId(roomId);
        var normalizedPlayerId = NormalizeRoomPlayerId(playerId);
        if (RoomIdentityError(normalizedPlayerId) is { } identityError)
        {
            await SendClientError(roomId, normalizedPlayerId, identityError.Code, identityError.Message);
            return CommandReceipt(
                roomId,
                normalizedPlayerId,
                clientIntentId,
                command,
                rawCommand,
                accepted: false,
                serverTick: 0,
                state: "REJECTED",
                message: identityError.Message,
                errorCode: identityError.Code,
                followup: CommandReceiptFollowups.Create(
                    accepted: false,
                    serverTick: 0,
                    eventCount: 0,
                    snapshotCount: 0,
                    promptCount: 0,
                    receiptState: "REJECTED"));
        }

        CommandReceiptDto FailureReceipt(string message, string errorCode, string state) => CommandReceipt(
            roomId,
            normalizedPlayerId,
            clientIntentId,
            command,
            rawCommand,
            accepted: false,
            serverTick: 0,
            state: state,
            message: message,
            errorCode: errorCode,
            followup: CommandReceiptFollowups.Create(
                accepted: false,
                serverTick: 0,
                eventCount: 0,
                snapshotCount: 0,
                promptCount: 0,
                receiptState: state));

        IMatchSession session;
        try
        {
            session = await RequireCommandRoomAsync(roomId, normalizedPlayerId);
            // A retry in a finished room must not hold either player's account while history is replayed.
            if (session is MatchSession match)
                await match.PrepareCommandHistoryAsync(Context.ConnectionAborted);
        }
        catch (Exception ex) when (ex is MatchSessionException or ArgumentException or InvalidOperationException)
        {
            await SendError(roomId, normalizedPlayerId, 0, ex);
            return FailureReceipt("服务端未能接收命令，已返回错误。", ErrorCodeFor(ex), "FAILED");
        }

        await using var sends = new ClientSends(logger);
        using var matchParticipants = await PlayerOperations.BeginAsync(
            Context.ConnectionAborted, session.Players.ToArray());
        if (RoomIdentityError(normalizedPlayerId) is { } currentIdentityError)
        {
            matchParticipants.Dispose();
            await SendClientError(roomId, normalizedPlayerId, currentIdentityError.Code, currentIdentityError.Message);
            return FailureReceipt(currentIdentityError.Message, currentIdentityError.Code, "REJECTED");
        }

        var alreadyFinished = session.Status == MatchStatuses.Finished;
        ResolutionResult result;
        RankedClockDto? clockView = null;
        TournamentState? tournament = null;
        try
        {
            using var tournamentRoom = tournamentHub is not null && session.Mode == MatchModes.Tournament
                ? await sessions.RoomOperations.BeginAsync(Context.ConnectionAborted, roomId)
                : null;
            if (tournamentRoom is not null && session is MatchSession tournamentMatch)
                tournament = await tournamentHub!.RequirePlayableAsync(tournamentMatch, Context.ConnectionId, Context.ConnectionAborted);

            using var clockRoom = rankedClock is not null
                && (session.Mode == MatchModes.Ranked || rankedClock.ReadyDeadlineFor(session) is not null)
                ? await sessions.RoomOperations.BeginAsync(Context.ConnectionAborted, roomId)
                : null;
            if (clockRoom is not null && session is MatchSession match && command is not SetStopAtEveryWindowCommand)
            {
                var check = await rankedClock!.CheckRoomAsync(match, CancellationToken.None).ConfigureAwait(false);
                if (check is not null) sends.Start(() => rankedClock.PublishCheckAsync(check));
                if (check?.Closure is { ReasonCode: RankedMatchClock.ReadyTimeout } closure)
                    return FailureReceipt(closure.Reason, ErrorCodes.MatchNotFound, "REJECTED");
            }

            result = command is ReadyCommand
                ? await session.ReadyAsync(normalizedPlayerId, clientIntentId, rawCommand, Context.ConnectionAborted)
                : command is SubmitDeckCommand submitDeckCommand
                    ? await session.SubmitDeckAsync(normalizedPlayerId, clientIntentId, submitDeckCommand,
                        rawCommand, Context.ConnectionAborted)
                    : await session.SubmitAsync(normalizedPlayerId, clientIntentId, command,
                        rawCommand, Context.ConnectionAborted);
            if (clockRoom is not null && session.Mode == MatchModes.Ranked && result.Accepted
                && !result.IsDuplicate && command is not SetStopAtEveryWindowCommand)
            {
                if (result.State.Status == MatchStatuses.Finished) rankedClock!.ForgetRoom(roomId);
                else clockView = rankedClock!.ViewFor(session, result.CommittedRankedClock);
            }
        }
        catch (Exception ex) when (ex is MatchSessionException or ArgumentException or InvalidOperationException
            or System.Data.Common.DbException)
        {
            matchParticipants.Dispose();
            await SendError(roomId, normalizedPlayerId, 0, ex);
            return FailureReceipt("服务端未能接收命令，已返回错误。", ErrorCodeFor(ex), "FAILED");
        }

        if (!result.Accepted)
        {
            matchParticipants.Dispose();
            var errorCode = result.ErrorCode ?? ErrorCodes.UnsupportedCommand;
            var errorMessage = result.ErrorMessage ?? "当前无法执行这项行动。";
            if (!result.IsDuplicate)
                await Clients.Caller.Error(new WsServerMessage(MessageType.ERROR, roomId, normalizedPlayerId,
                    result.ServerTick, new ErrorDto(errorCode, errorMessage)));
            return CommandReceipt(roomId, normalizedPlayerId, clientIntentId, command, rawCommand,
                accepted: false, serverTick: result.ServerTick, state: "REJECTED", message: errorMessage,
                errorCode: errorCode, followup: CommandReceiptFollowups.Create(
                    accepted: false, serverTick: result.ServerTick, eventCount: 0, snapshotCount: 0,
                    promptCount: 0, receiptState: "REJECTED"));
        }

        if (command is SetStopAtEveryWindowCommand)
        {
            // Send only this seat's live prompt, in submission order across its connections.
            if (!result.IsDuplicate)
            {
                logger?.LogInformation("Window preference updated in room {RoomId} for {PlayerId}", roomId, normalizedPlayerId);
                using var room = await sessions.RoomOperations.BeginAsync(CancellationToken.None, roomId);
                sends.Start(() => Clients.Group(PlayerGroup(roomId, normalizedPlayerId)).Prompt(new WsServerMessage(
                    MessageType.PROMPT, roomId, normalizedPlayerId, result.ServerTick, session.PromptFor(normalizedPlayerId))));
            }
            return CommandReceipt(roomId, normalizedPlayerId, clientIntentId, command, rawCommand,
                true, result.ServerTick, "ACCEPTED", "已保存设置。");
        }

        if (command is DraftPickCommand pick && !result.IsDuplicate && (pick.PickNumber == 1 || result.State.PlayerSealedPools is not null))
            logger?.LogInformation("Draft in room {RoomId} for {PlayerId} reached pick {PickNumber}",
                roomId, normalizedPlayerId, pick.PickNumber);
        // A retry keeps the original caller-visible summary even when its views must not be sent again.
        var receiptBatch = result.EventMessages.FirstOrDefault(message => message.PlayerId == normalizedPlayerId);
        var receiptEvents = receiptBatch?.Payload as IReadOnlyList<GameEvent> ?? Array.Empty<GameEvent>();
        var restored = result.RestoredReceipt;
        var kinds = restored?.EventKinds ?? receiptEvents.Select(e => e.Kind).ToArray();
        MatchResultRecord? rankedResult = null;
        // A restored duplicate can carry the room's current (even finished) state.
        // A pregame pick must never retry settlement of that later result.
        if (matchResultStore is not null && command is not DraftPickCommand)
        {
            var time = clock ?? TimeProvider.System;
            var state = result.State;
            if (state.Status == MatchStatuses.Finished
                && (alreadyFinished || state.SeriesState is not null
                    || result.Events.Any(gameEvent => gameEvent.Kind is "MATCH_WON" or "MATCH_DRAWN")))
            {
                // Settlement may outlive the rule command. Keep the same players
                // reserved through the write and the start of each push.
                if (session.Mode == MatchModes.Tournament)
                    await MatchResultRecords.RecordTournamentFinishAsync(matchResultStore, result, time);
                else if (alreadyFinished || MatchResultRecords.IsFinishedResultRetry(result))
                {
                    // A rename can commit between loading the cold seats and reserving both accounts.
                    await MatchResultRecords.RecordFinishedRetryAsync(matchResultStore, result, time, CancellationToken.None);
                }
                else if (MatchResultRecords.IsRankedFinish(state, result.Events))
                    rankedResult = await MatchResultRecords.RecordRankedFinishAsync(matchResultStore, result, time);
                else if (state.SeriesState is not null)
                    await MatchResultRecords.RecordFinishedSeriesAsync(matchResultStore, result, CancellationToken.None);
                else
                    await matchResultStore.RecordFinalMatchResultAsync(
                        MatchResultRecords.FromFinishedState(state, time.GetUtcNow(), result.Events), CancellationToken.None);
            }
        }

        // Serialize with group entry and the next command only until SignalR owns the writes.
        using (await sessions.RoomOperations.BeginAsync(CancellationToken.None, roomId))
        {
            // Readiness can change without advancing the tick, so even a same-tick view can be stale.
            if (!result.IsDuplicate)
                sends.Start(() => PublishResolutionAsync(Clients, result, clockView, session, result.OnlyFor, logger,
                    rankedClock));
            if (rankedResult is not null) sends.Start(() => PublishRankedResultAsync(Clients, logger, rankedResult));
        }
        matchParticipants.Dispose();
        if (socialLobby is not null && !result.IsDuplicate
            && (result.State.Status == MatchStatuses.Finished || command is RewindCommand))
            sends.Start(() => RefreshRoomPresenceAsync(socialLobby, Clients, result.State.Seats.Keys, logger));
        // Both seats already appeared busy when paired. The public status does not change at kickoff.
        if (socialLobby is not null && !result.IsDuplicate && session.Mode is MatchModes.Quick or MatchModes.Ranked
            && result.Events.Any(e => e.Kind == "MATCH_STARTED"))
        {
            using var lobbyEntry = await EnterSocialLobbyAsync(CancellationToken.None);
            socialLobby.NotifyFriends(result.State.Seats.Keys, Clients, sends);
        }
        // Kickoff changes the live entry without writing the tournament or bumping its version.
        if (tournament is not null && session.AllowSpectators && !result.IsDuplicate
            && result.Events.Any(item => item.Kind == "MATCH_STARTED"))
            _ = tournamentHub!.PublishUpdatedAsync(tournament);
        if (session.Mode == MatchModes.Tournament && tournamentHub is not null
            && (result.State.Status == MatchStatuses.Finished
                || !result.IsDuplicate && result.Events.Any(item => item.Kind == "SERIES_GAME_COMPLETED")))
            await tournamentHub.HandleResolutionAsync(result, CancellationToken.None);

        return CommandReceipt(
            roomId,
            normalizedPlayerId,
            clientIntentId,
            command,
            rawCommand,
            accepted: true,
            serverTick: result.ServerTick,
            state: "ACCEPTED",
            message: "服务端已接受命令，后续以快照和规则事件为准。",
            followup: CommandReceiptFollowups.Create(
                accepted: true,
                serverTick: result.ServerTick,
                eventCount: kinds.Length,
                snapshotCount: restored?.SnapshotCount ?? result.Snapshots.Count,
                promptCount: restored?.PromptCount ?? result.Prompts.Count,
                receiptState: "ACCEPTED",
                eventKinds: kinds,
                eventRefs: CommandReceiptFollowups.EventRefs(kinds, result.ServerTick, restored?.Step ?? receiptBatch?.EventPosition?.Step)));
    }

    private async Task SendEvents(ResolutionResult result)
    {
        foreach (var message in result.EventMessages)
            await Clients.Group(PlayerGroup(message.RoomId, message.PlayerId)).Events(message);
    }

    internal static async Task PublishResolutionAsync(IHubClients<IGameClient> clients, ResolutionResult result,
        RankedClockDto? clockView = null, IMatchSession? session = null, string? onlyTo = null, ILogger? logger = null,
        RankedMatchClock? rankedClock = null)
    {
        await using var sends = new ClientSends(logger);
        var roomId = result.State.RoomId;
        foreach (var message in result.EventMessages)
            sends.Start(() => clients.Group(PlayerGroup(message.RoomId, message.PlayerId)).Events(message));

        foreach (var (player, snapshot) in result.Snapshots.Where(entry => onlyTo is null || entry.Key == onlyTo))
        {
            // Keep wall-clock deadlines out of journalled snapshots and replay hashes.
            var view = snapshot;
            if (session is not null && rankedClock?.ReadyDeadlineFor(session, snapshot) is { } deadline)
                view = snapshot with { MatchmakingReadyDeadlineUtc = deadline };
            else if (clockView is not null)
                view = snapshot with { Clock = result.CommittedRankedClock!.Clock, RankedClock = clockView };
            sends.Start(() => PublishSnapshotAsync(clients, roomId, player, view));
        }

        // An action retry can replay a cached prompt after this seat changed its setting.
        foreach (var (player, prompt) in result.Prompts.Where(entry => onlyTo is null || entry.Key == onlyTo))
            sends.Start(() => clients.Group(PlayerGroup(roomId, player)).Prompt(new WsServerMessage(
                MessageType.PROMPT, roomId, player, result.ServerTick, session?.WithWindowPreference(prompt) ?? prompt)));
    }

    internal static Task PublishSnapshotAsync(IHubClients<IGameClient> clients, string roomId, string player,
        SnapshotDto snapshot) => clients.Group(PlayerGroup(roomId, player)).Snapshot(new WsServerMessage(
            MessageType.SNAPSHOT, roomId, player, snapshot.Tick, snapshot));

    private bool IsAtRoomLimit()
    {
        var max = configuration?.GetValue<int>("Riftbound:Rooms:MaxActive") ?? 0;
        return max > 0 && sessions.ActiveCount >= max;
    }

    private static string NormalizeRoomId(string? roomId) =>
        RoomIdentifiers.Normalize(roomId);

    private string NormalizeRoomPlayerId(string playerId) => playerIdentity is null
        ? playerId?.Trim() ?? string.Empty
        : PlayerIdentityService.NormalizeHandle(playerId);

    private ErrorDto? RoomIdentityError(string playerId)
    {
        if (!IsCurrentConnectionAuthenticated(out var boundHandle))
        {
            return new ErrorDto(ErrorCodes.AuthenticationRequired, "请先连接并完成身份认证。");
        }

        if (IsSpectating) return new ErrorDto(ErrorCodes.SpectatorReadOnly, "请先退出观战。");
        return string.Equals(boundHandle, PlayerIdentityService.NormalizeHandle(playerId), StringComparison.Ordinal)
            ? null
            : new ErrorDto(ErrorCodes.IdentityMismatch, "已认证身份与请求的玩家不一致，已拒绝以他人身份操作。");
    }

    private async Task<bool> JoinRoomGroupsAsync(string roomId, string playerId)
    {
        roomId = NormalizeRoomId(roomId);
        // A connection that moves rooms must stop receiving the previous room's messages.
        var membership = new RoomMembership(roomId, playerId);
        if (Context.Items.TryGetValue(JoinedRoomItemKey, out var joined) && joined is RoomMembership previous
            && previous != membership)
            await RemoveRoomGroups();

        await Groups.AddToGroupAsync(Context.ConnectionId, RoomGroup(roomId), Context.ConnectionAborted);
        await Groups.AddToGroupAsync(Context.ConnectionId, PlayerGroup(roomId, playerId), Context.ConnectionAborted);
        Context.Items[JoinedRoomItemKey] = membership;

        // Revocation can complete while SignalR is adding the connection to its groups.
        if (!Context.ConnectionAborted.IsCancellationRequested && RoomIdentityError(playerId) is null)
            return true;

        await RemoveRoomGroups();
        return false;
    }

    private async Task RemoveRoomGroups()
    {
        if (Context.Items.Remove(JoinedRoomItemKey, out var joined) && joined is RoomMembership room)
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, RoomGroup(room.RoomId));
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, PlayerGroup(room.RoomId, room.PlayerId));
        }
    }

    private static string RoomGroup(string roomId)
    {
        // Keep room IDs containing delimiters out of the private player group namespace.
        return $"room:{Uri.EscapeDataString(NormalizeRoomId(roomId))}";
    }

    internal static string PlayerGroup(string roomId, string playerId)
    {
        return $"{RoomGroup(NormalizeRoomId(roomId))}:player:{Uri.EscapeDataString(playerId)}";
    }

    internal static async Task PublishRankedResultAsync(IHubClients<IGameClient> clients, ILogger? logger, MatchResultRecord result)
    {
        await using var sends = new ClientSends(logger);
        foreach (var player in result.Players)
        {
            if (player.RatingChange is not { } change) continue;
            logger?.LogInformation("Ranked result {RoomId} {PlayerId} {Season}: {Before} -> {After} ({Delta})",
                change.RoomId, change.PlayerId, change.Season, change.Before, change.After, change.Delta);
            sends.Start(() => clients.Group(PlayerGroup(change.RoomId, change.PlayerId)).Rating(change));
        }
    }

    internal static string MatchmakingPlayerGroup(string playerId, bool ranked) =>
        ranked ? $"ranked:player:{playerId}" : $"matchmaking:player:{playerId}";

    internal static WsServerMessage MatchmakingMessage(MatchmakingQueueResult result, string playerId) =>
        new(MessageType.MATCHMAKING, result.RoomId ?? string.Empty, playerId, 0, MatchmakingStatusFor(result, playerId));

    private bool TryRejectUnauthenticatedOrMismatchedIdentity(
        string normalizedPlayerId,
        out MatchmakingStatusDto rejected,
        out Task rejection)
    {
        rejection = Task.CompletedTask;
        rejected = new MatchmakingStatusDto(MatchmakingStates.Rejected, normalizedPlayerId);

        if (!IsCurrentConnectionAuthenticated(out var boundHandle))
        {
            rejected = RejectedMatchmakingStatus(
                normalizedPlayerId,
                ErrorCodes.AuthenticationRequired,
                "匹配需要先完成身份认证。");
            rejection = SendMatchmakingError(normalizedPlayerId, rejected);
            return true;
        }

        if (string.Equals(boundHandle, normalizedPlayerId, StringComparison.Ordinal))
        {
            return false;
        }

        rejected = RejectedMatchmakingStatus(
            normalizedPlayerId,
            ErrorCodes.IdentityMismatch,
            "已认证身份与请求的玩家不一致，已拒绝以他人身份匹配。");
        rejection = SendMatchmakingError(normalizedPlayerId, rejected);
        return true;
    }

    private Task SendMatchmakingError(string playerId, MatchmakingStatusDto result)
    {
        return SendClientError(
            string.Empty,
            playerId,
            result.ErrorCode ?? ErrorCodes.UnsupportedCommand,
            result.Message ?? "匹配请求被拒绝。");
    }

    private bool TryRejectPublicMatchIdentity(string normalizedPlayerId, out Task rejection)
    {
        rejection = Task.CompletedTask;
        if (!IsCurrentConnectionAuthenticated(out var boundHandle))
        {
            rejection = SendClientError(
                string.Empty,
                normalizedPlayerId,
                ErrorCodes.AuthenticationRequired,
                "创建公开对局需要先完成身份认证。");
            return true;
        }

        if (string.Equals(boundHandle, normalizedPlayerId, StringComparison.Ordinal))
        {
            return false;
        }

        rejection = SendClientError(
            string.Empty,
            normalizedPlayerId,
            ErrorCodes.IdentityMismatch,
            "已认证身份与请求的玩家不一致，已拒绝以他人身份创建公开对局。");
        return true;
    }

    private Task SendClientError(string roomId, string playerId, string code, string message)
    {
        return Clients.Caller.Error(new WsServerMessage(
            MessageType.ERROR,
            string.IsNullOrWhiteSpace(roomId) ? string.Empty : NormalizeRoomId(roomId),
            playerId,
            0,
            new ErrorDto(code, message)));
    }

    private static MatchmakingStatusDto RejectedMatchmakingStatus(
        string playerId,
        string errorCode,
        string message)
    {
        return new MatchmakingStatusDto(
            MatchmakingStates.Rejected,
            playerId,
            ErrorCode: errorCode,
            Message: message);
    }

    private static MatchmakingStatusDto MatchmakingStatusFor(
        MatchmakingQueueResult result,
        string playerId)
    {
        var playerSession = string.Equals(result.PlayerId, playerId, StringComparison.Ordinal)
            ? result.PlayerSession
            : result.OpponentSession;
        var opponentPlayerId = string.Equals(result.PlayerId, playerId, StringComparison.Ordinal)
            ? result.OpponentPlayerId
            : result.PlayerId;

        return new MatchmakingStatusDto(
            result.State,
            playerId,
            result.RoomId,
            string.Equals(result.State, MatchmakingStates.Matched, StringComparison.Ordinal)
                ? opponentPlayerId
                : null,
            playerSession,
            ErrorCode: result.ErrorCode,
            Message: result.Message);
    }

    private async Task SendError(string roomId, string playerId, long serverTick, Exception ex)
    {
        var code = ErrorCodeFor(ex);
        if (code == ErrorCodes.RecoveryInconsistent && developmentMatchStore is not null)
        {
            try
            {
                if (await developmentMatchStore.FindRoomAsync(NormalizeRoomId(roomId), Context.ConnectionAborted) is { IsTournament: true })
                    code = ErrorCodes.TournamentRecoveryInconsistent;
            }
            catch (Exception lookup) when (lookup is System.Data.Common.DbException or TimeoutException
                or OperationCanceledException or InvalidOperationException)
            {
                // The optional room-type lookup must not hide the original recovery error.
                logger?.LogDebug("Could not identify the room type for {RoomId} during recovery", roomId);
            }
        }
        if (code == ErrorCodes.ServerBusy)
            logger?.LogWarning("Rejected new room {RoomId} for {PlayerId} with {ErrorCode}", roomId, playerId, code);
        var message = ex switch
        {
            MatchSessionException when code == ErrorCodes.TournamentRecoveryInconsistent => TournamentRecoveryMessage,
            MatchSessionException when code == ErrorCodes.RecoveryInconsistent => "这场对局暂时无法恢复。",
            MatchSessionException => ex.Message,
            ArgumentException => "请求参数无效。",
            _ => "服务端暂时无法处理这项请求。"
        };
        await Clients.Caller.Error(new WsServerMessage(
            MessageType.ERROR,
            NormalizeRoomId(roomId),
            playerId,
            serverTick,
            new ErrorDto(code, message)));
    }

    private static CommandReceiptDto CommandReceipt(
        string roomId,
        string playerId,
        string clientIntentId,
        GameCommand command,
        JsonElement rawCommand,
        bool accepted,
        long serverTick,
        string state,
        string message,
        string? errorCode = null,
        CommandReceiptFollowupDto? followup = null)
    {
        return new CommandReceiptDto(
            NormalizeRoomId(roomId),
            playerId,
            clientIntentId,
            command.CmdType,
            accepted,
            serverTick,
            state,
            message,
            errorCode,
            PromptIdFromRawCommand(rawCommand),
            SnapshotTickFromRawCommand(rawCommand),
            followup);
    }

    private static string ErrorCodeFor(Exception ex)
    {
        return ex switch
        {
            MatchSessionException matchSessionException => matchSessionException.Code,
            TournamentException tournament => tournament.Code switch
            {
                TournamentError.NotFound => ErrorCodes.MatchNotFound,
                TournamentError.NotOrganizer => ErrorCodes.AdminOnly,
                TournamentError.AlreadyEnrolled => ErrorCodes.PlayerBusy,
                TournamentError.Full => ErrorCodes.RoomFull,
                _ => ErrorCodes.InvalidPayload
            },
            System.Data.Common.DbException => ErrorCodes.ServerBusy,
            _ => ErrorCodes.UnsupportedCommand
        };
    }

    private static string? PromptIdFromRawCommand(JsonElement rawCommand)
    {
        return rawCommand.ValueKind == JsonValueKind.Object
            && rawCommand.TryGetProperty("promptId", out var promptId)
            && promptId.ValueKind == JsonValueKind.String
            ? promptId.GetString()
            : null;
    }

    private static long? SnapshotTickFromRawCommand(JsonElement rawCommand)
    {
        if (rawCommand.ValueKind != JsonValueKind.Object
            || !rawCommand.TryGetProperty("snapshotTick", out var snapshotTick))
        {
            return null;
        }

        return snapshotTick.ValueKind == JsonValueKind.Number && snapshotTick.TryGetInt64(out var value)
            ? value
            : null;
    }
}
