using System.Text.Json;
using System.Text.Json.Serialization;

namespace Riftbound.Contracts;

public static class ProtocolDefaults
{
    public const int ProtocolVersion = 1;
    public const int SchemaVersion = 1;
}

public enum MessageType
{
    JOIN,
    RECONNECT,
    START,
    READY,
    ACT,
    REACT,
    PASS,
    END_TURN,
    PROMPT,
    SNAPSHOT,
    EVENTS,
    ERROR,
    MATCHMAKING,
    PING,
    PONG,
    CHAT,
    TABLE_PING
}

public sealed record WsClientMessage(
    MessageType Type,
    string RoomId,
    string PlayerId,
    string? ClientIntentId = null,
    string? ReconnectToken = null,
    JsonElement? Cmd = null,
    int ProtocolVersion = ProtocolDefaults.ProtocolVersion,
    int SchemaVersion = ProtocolDefaults.SchemaVersion);

public sealed record WsServerMessage(
    MessageType Type,
    string RoomId,
    string PlayerId,
    long ServerTick,
    object? Payload,
    int ProtocolVersion = ProtocolDefaults.ProtocolVersion,
    int SchemaVersion = ProtocolDefaults.SchemaVersion)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EventPositionDto? EventPosition { get; init; }
}

public sealed record EventPositionDto(
    int GameNumber,
    long Step,
    long PreviousStep,
    int TurnNumber,
    string TurnPlayerId,
    int NextTurnNumber,
    string NextTurnPlayerId);

public sealed record EventHistoryPageDto(
    int? GameNumber,
    long HeadStep,
    long? NextAfterStep,
    IReadOnlyList<WsServerMessage> Batches,
    ErrorDto? Error = null);

public sealed record ChatMessageDto(string MessageId, string PlayerId, string Text, DateTimeOffset SentAt);

public sealed record ChatReceiptDto(bool Accepted, string? MessageId, string? ErrorCode, string? ErrorMessage);

public sealed record PresenceDto(string Handle, string Status);
public sealed record OnlinePlayerDto(string Handle, string Status, string? AvatarCardNo, string Tier, int Rating,
    string DisplayName);
public sealed record OnlinePlayersDto(IReadOnlyList<OnlinePlayerDto> Players, int Count, string? ErrorCode = null);
// The room settings of CreatePublicMatchOptionsDto. Without a format this is a constructed room.
public sealed record InviteOptionsDto(string OpeningRule = OpeningRules.Standard, int BestOf = 1,
    bool AllowSpectators = true, string Format = MatchFormats.Constructed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SetCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<SealedPackChoiceDto>? Packs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool TwoPlayerDraft = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? DraftSets = null);
public sealed record RematchDto(string RoomId, string Format,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SetCode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<SealedPackChoiceDto>? Packs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool TwoPlayerDraft = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? DraftSets = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DraftPackCount => DraftSets?.Count * 2;
}
public sealed record InviteDto(string InviteId, string From, InviteOptionsDto Options, DateTimeOffset ExpiresAtUtc)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RematchDto? Rematch { get; init; }
}
public sealed record InviteResultDto(string InviteId, string? Outcome, string? RoomId = null, string? ErrorCode = null, string? ErrorMessage = null);
public sealed record InviteReceiptDto(bool Accepted, string? InviteId, DateTimeOffset? ExpiresAtUtc, string? ErrorCode, string? ErrorMessage)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RoomId { get; init; }
}
public sealed record LobbyChatMessageDto(string MessageId, string PlayerId, string Text, DateTimeOffset SentAtUtc);
public sealed record LobbyChatHistoryDto(IReadOnlyList<LobbyChatMessageDto> Messages, string? ErrorCode = null);
public sealed record FriendDto(string Handle, string Status, string? AvatarCardNo, string Tier, int Rating, int Unread,
    string DisplayName)
{
    public string? RoomId { get; init; }
    public bool CanSpectate => RoomId is not null;
}
public sealed record FriendRequestDto(string Handle, DateTimeOffset CreatedAtUtc);
public sealed record FriendRequestEventDto(string From);
public sealed record FriendHandleDto(string Handle);
public sealed record FriendRequestsDto(IReadOnlyList<FriendRequestDto> Incoming, IReadOnlyList<FriendRequestDto> Outgoing, string? ErrorCode = null);
public sealed record FriendListDto(IReadOnlyList<FriendDto> Friends, string? ErrorCode = null);
public sealed record FriendReceiptDto(bool Accepted, string? Handle, string? ErrorCode, string? ErrorMessage);
public sealed record DirectMessageDto(long MessageId, string From, string To, string Text, DateTimeOffset SentAtUtc);
public sealed record DirectMessageReceiptDto(bool Accepted, long? MessageId, string? ErrorCode, string? ErrorMessage);
public sealed record DirectMessagesPageDto(IReadOnlyList<DirectMessageDto> Messages, long? NextBeforeMessageId, string? ErrorCode = null);

public sealed record PingMessageDto(string PingId, string PlayerId, string TargetId, DateTimeOffset SentAt);

public sealed record PingReceiptDto(bool Accepted, string? PingId, string? ErrorCode, string? ErrorMessage);

public sealed record SpectatorCountDto(string RoomId, int Count, long Revision);
public sealed record SpectatorEndedDto(string RoomId, string WatchId, string Reason);

public static class ErrorCodes
{
    public const string PlayerIdRequired = "PLAYER_ID_REQUIRED";
    public const string PlayerNotInRoom = "PLAYER_NOT_IN_ROOM";
    public const string AuthenticationRequired = "AUTHENTICATION_REQUIRED";
    public const string IdentityMismatch = "IDENTITY_MISMATCH";
    public const string RoomFull = "ROOM_FULL";
    public const string RoomPasswordRequired = "ROOM_PASSWORD_REQUIRED";
    public const string RoomPasswordInvalid = "ROOM_PASSWORD_INVALID";
    public const string RoomPasswordRateLimited = "ROOM_PASSWORD_RATE_LIMITED";
    public const string InvalidReconnectToken = "INVALID_RECONNECT_TOKEN";
    public const string ClientIntentIdRequired = "CLIENT_INTENT_ID_REQUIRED";
    public const string ClientIntentConflict = "CLIENT_INTENT_CONFLICT";
    public const string MatchNotStarted = "MATCH_NOT_STARTED";
    public const string MatchNotFound = "MATCH_NOT_FOUND";
    public const string MatchInUse = "MATCH_IN_USE";
    public const string MatchFinished = "MATCH_FINISHED";
    public const string UnsupportedCommand = "UNSUPPORTED_COMMAND";
    public const string PhaseNotAllowed = "PHASE_NOT_ALLOWED";
    public const string InsufficientCost = "INSUFFICIENT_COST";
    public const string InvalidTarget = "INVALID_TARGET";
    public const string DisplayNameTaken = "DISPLAY_NAME_TAKEN";
    public const string InvalidPayload = "INVALID_PAYLOAD";
    public const string ChatRateLimited = "CHAT_RATE_LIMITED";
    public const string AccountRequired = "ACCOUNT_REQUIRED";
    public const string DeckLimit = "DECK_LIMIT";
    public const string DeckBatchLimit = "DECK_BATCH_LIMIT";
    public const string DeckInvalid = "DECK_INVALID";
    public const string DeckLocked = "DECK_LOCKED";
    public const string DeckIdInvalid = "DECK_ID_INVALID";
    public const string DeckNotFound = "DECK_NOT_FOUND";
    public const string DeckWithdrawForbidden = "DECK_WITHDRAW_FORBIDDEN";
    public const string PlayerOffline = "PLAYER_OFFLINE";
    public const string PlayerBusy = "PLAYER_BUSY";
    public const string InvitePending = "INVITE_PENDING";
    public const string InviteNotFound = "INVITE_NOT_FOUND";
    public const string RematchUnavailable = "REMATCH_UNAVAILABLE";
    public const string CannotInviteSelf = "CANNOT_INVITE_SELF";
    public const string UnknownHandle = "UNKNOWN_HANDLE";
    public const string NotFriends = "NOT_FRIENDS";
    public const string PingRateLimited = "PING_RATE_LIMITED";
    public const string CardNotInHand = "CARD_NOT_IN_HAND";
    public const string InvalidDeck = "INVALID_DECK";
    public const string MatchmakingFailed = "MATCHMAKING_FAILED";
    public const string UnsupportedCardBehavior = "UNSUPPORTED_CARD_BEHAVIOR";
    public const string TournamentRecoveryInconsistent = "TOURNAMENT_RECOVERY_INCONSISTENT";
    public const string RecoveryInconsistent = "RECOVERY_INCONSISTENT";
    public const string PromptExpired = "PROMPT_EXPIRED";
    public const string SealedPoolSourceInvalid = "SEALED_POOL_SOURCE_INVALID";
    public const string DraftPoolUnplayable = "DRAFT_POOL_UNPLAYABLE";
    public const string SealedPoolReuseNotAllowed = "SEALED_POOL_REUSE_NOT_ALLOWED";
    public const string SealedPoolReuseDevelopmentOnly = "SEALED_POOL_REUSE_DEVELOPMENT_ONLY";
    public const string MatchResumeDisabled = "MATCH_RESUME_DISABLED";
    public const string SealedPoolSourceUnavailable = "SEALED_POOL_SOURCE_UNAVAILABLE";
    public const string AdminOnly = "ADMIN_ONLY";
    public const string WrongKey = "WrongKey";
    public const string RateLimited = "RATE_LIMITED";
    public const string ServerBusy = "SERVER_BUSY";
    public const string PlayerInMatch = "PLAYER_IN_MATCH";
    public const string SpectatingDisabled = "SPECTATING_DISABLED";
    public const string SpectatingUnsupported = "SPECTATING_UNSUPPORTED";
    public const string SpectatorReadOnly = "SPECTATOR_READ_ONLY";
    public const string SpectatorNotJoined = "SPECTATOR_NOT_JOINED";
    public const string RankedLocked = "RANKED_LOCKED";
    public const string MatchVoided = "MATCH_VOIDED";
}

public static class CommandTypes
{
    public const string Ready = "READY";
    public const string Unready = "UNREADY";
    public const string SetStopAtEveryWindow = "SET_STOP_AT_EVERY_WINDOW";
    public const string SubmitDeck = "SUBMIT_DECK";
    public const string DraftPick = "DRAFT_PICK";
    public const string ChoosePlayOrder = "CHOOSE_PLAY_ORDER";
    public const string ChooseSeriesBattlefield = "CHOOSE_SERIES_BATTLEFIELD";
    public const string Mulligan = "MULLIGAN";
    public const string PassPriority = "PASS_PRIORITY";
    public const string PassFocus = "PASS_FOCUS";
    public const string Pass = "PASS";
    public const string EndTurn = "END_TURN";
    public const string Surrender = "SURRENDER";
    public const string PlayCard = "PLAY_CARD";
    public const string RefusePlayPayment = "REFUSE_PLAY_PAYMENT";
    public const string ActivateAbility = "ACTIVATE_ABILITY";
    public const string LegendAct = "LEGEND_ACT";
    public const string HideCard = "HIDE_CARD";
    public const string TapRune = "TAP_RUNE";
    public const string RecycleRune = "RECYCLE_RUNE";
    public const string RevealCard = "REVEAL_CARD";
    public const string MoveUnit = "MOVE_UNIT";
    public const string AssembleEquipment = "ASSEMBLE_EQUIPMENT";
    public const string DeclareBattle = "DECLARE_BATTLE";
    public const string PayCost = "PAY_COST";
    public const string AssignCombatDamage = "ASSIGN_COMBAT_DAMAGE";
    public const string AssignEffectDamage = "ASSIGN_EFFECT_DAMAGE";
    public const string OrderTriggers = "ORDER_TRIGGERS";
    public const string ChooseHandCards = "CHOOSE_HAND_CARDS";
    public const string ChooseCards = "CHOOSE_CARDS";
    public const string RequestRewind = "REQUEST_REWIND";
    public const string AcceptRewind = "ACCEPT_REWIND";
    public const string RejectRewind = "REJECT_REWIND";
    public const string CancelRewind = "CANCEL_REWIND";
}

public sealed record ErrorDto(
    string Code,
    string Message);

public sealed record PlayerSessionDto(
    string PlayerId,
    string Seat,
    string ReconnectToken);

public sealed record AuthResultDto(
    bool Authenticated,
    string Status,
    string Handle)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BanReason { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? BanUntilUnixMs { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RetryAfterSeconds { get; init; }
}

public sealed record KickedDto(string Reason);
public sealed record RoomClosedDto(string RoomId, string Reason)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReasonCode { get; init; }
}

public sealed record AdminPlayerDto(string Handle, DateTimeOffset RegisteredAtUtc, bool Online, bool Banned, string? BanReason, string? InMatchRoomId);
public sealed record AdminMatchDto(string RoomId, string Mode, IReadOnlyList<string> Players, string Status, DateTimeOffset CreatedAtUtc, long EventSequence);
public sealed record AdminStatsDto(int ActiveMatches, int MaxActiveMatches, int OnlinePlayers);
public sealed record AdminBanDto(string Handle, bool Banned, string? Reason, long? UntilUnixMs, string? BannedBy);
public sealed record AdminVoidMatchDto(string RoomId, string Reason, string? VoidedBy, DateTimeOffset VoidedAtUtc);
public sealed record AdminResultDto<T>(bool Success, T? Value, string? ErrorCode = null);
public sealed record PasswordChangeResult(bool Accepted, string Status);
public sealed record ReportReceiptDto(bool Accepted, long? ReportId, string? ErrorCode = null, string? Message = null);
public sealed record IssueReportDto(long Id, string? RoomId, string Reporter, long? EventSequence, string Text,
    string ClientVersion, DateTimeOffset CreatedAtUtc, bool Resolved, string? ResolvedBy, string? Resolution,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Prompt = null);

public sealed record MatchmakingStatusDto(
    string State,
    string PlayerId,
    string? RoomId = null,
    string? OpponentPlayerId = null,
    PlayerSessionDto? PlayerSession = null,
    string? ErrorCode = null,
    string? Message = null,
    int? MatchesRemaining = null);

public sealed record RoomPreviewDto(string RoomId, string RoomType, int OpenSeats)
{
    public string? Status { get; init; }
    public string? Phase { get; init; }
    public string? Mode { get; init; }
    public string? Format => RoomType is MatchFormats.Constructed or MatchFormats.Sealed ? RoomType : null;
    public int? BestOf { get; init; }
    public string? OpeningRule { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SetCode { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<SealedPackChoiceDto>? SealedPacks { get; init; }
    public string? HostPlayerId { get; init; }
    public IReadOnlyList<RoomPlayerDto> Players { get; init; } = [];
    public int SeatCount => Capacity - OpenSeats;
    public int Capacity => 2;
    public string? SeatPolicy { get; init; }
    public int? GameNumber { get; init; }
    public int? Turn { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }
    public bool HasPassword { get; init; }
    public bool CanJoin { get; init; }
    public bool RequiresJoinPassword => CanJoin && HasPassword;
    public bool AllowSpectators { get; init; } = true;
    public bool CanSpectate { get; init; }
    public bool RequiresSpectatorPassword => CanSpectate && HasPassword;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? DraftSets { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DraftPackCount { get; init; }
    public bool TwoPlayerDraft => DraftPackCount.HasValue;
}

public sealed record PublicMatchDto(
    string RoomId,
    string HostPlayerId,
    int SeatCount,
    int Capacity,
    string Status,
    DateTimeOffset CreatedAt,
    string Format = MatchFormats.Constructed,
    string? SetCode = null,
    int BestOf = 1,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<SealedPackChoiceDto>? SealedPacks = null,
    string OpeningRule = OpeningRules.Standard)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Mode { get; init; }
    public bool HasPassword { get; init; }
    public bool AllowSpectators { get; init; } = true;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? DraftSets { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DraftPackCount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TwoPlayerDraft => DraftPackCount.HasValue;
}

public sealed record CreatePublicMatchResultDto(
    PublicMatchDto Match,
    PlayerSessionDto PlayerSession);

public sealed record LadderSeasonDto(string Id, DateTimeOffset EndsAtUtc);

public sealed record LadderEntryDto(
    int Rank, string PlayerId, int Rating, string Tier, int Wins, int Losses, string? AvatarCardNo)
{
    public string DisplayName { get; init; } = PlayerId;
}

public sealed record LadderDto(LadderSeasonDto Season, IReadOnlyList<LadderEntryDto> Entries, LadderEntryDto? Me);

public sealed record RatingChangeDto(
    string RoomId, string PlayerId, int Before, int After, int Delta, string TierBefore, string TierAfter, string Season)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SuppressedReason { get; init; }
}

public sealed record PlayerSeasonDto(string Id, int Wins, int Losses, double WinRate);

public sealed record PlayerNameDto(string Handle, string DisplayName);
public sealed record SetDisplayNameDto(string? DisplayName);

public sealed record PlayerProfileDto(
    string Handle,
    string DisplayName,
    int TotalMatches,
    int Wins,
    int Losses,
    double WinRate,
    string? AvatarCardNo,
    int Rating,
    string Tier,
    int? Rank,
    PlayerSeasonDto Season,
    PlayerStreakDto? Streak,
    IReadOnlyList<PlayerModeStatsDto> Modes,
    IReadOnlyList<PlayerRatingPointDto> RatingHistory);

public sealed record PlayerStreakDto(bool Won, int Count);
public sealed record PlayerModeStatsDto(string Mode, int Matches, int Wins);
public sealed record PlayerRatingPointDto(DateTimeOffset AtUtc, int Rating);

public sealed record PlayerHistoryDto(IReadOnlyList<PlayerMatchDto> Items, string? NextCursor, long Total);

public sealed record PlayerMatchDto(
    string RoomId,
    DateTimeOffset FinishedAtUtc,
    string? Mode,
    string? Opponent,
    string? MyLegendCardNo,
    string? OpponentLegendCardNo,
    bool Won,
    int? RatingDelta)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MyGameWins { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? OpponentGameWins { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FinishReason { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RatingSuppressedReason { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Voided { get; init; }

    // Only /history publishes these viewer-specific fields. /matches stays unchanged.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ReplayAvailable { get; init; }

    // Ready to send in InvitePlayer again. Only in the player's own history.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InviteOptionsDto? Settings { get; init; }
}

public sealed record PlayerLegendDto(string LegendCardNo, int Matches, int Wins, double WinRate);

public sealed record PlayerAvatarDto([property: JsonRequired] string? CardNo);

public sealed record LeaderboardEntryDto(
    int Rank,
    string Handle,
    int TotalMatches,
    int Wins,
    int Losses,
    double WinRate);

public abstract record GameCommand(string CmdType);

public sealed record ReadyCommand() : GameCommand("READY");

public sealed record UnreadyCommand() : GameCommand(CommandTypes.Unready);

public sealed record SetStopAtEveryWindowCommand(bool Enabled) : GameCommand(CommandTypes.SetStopAtEveryWindow);

public sealed record StopAtEveryWindowReceiptDto(
    bool Accepted, string ClientIntentId, bool? StopAtEveryWindow, string? ErrorCode, string? Message);

public sealed record DraftPickCommand(int PickNumber, string CopyId) : GameCommand(CommandTypes.DraftPick)
{
    public static DraftPickCommand? Read(JsonElement cmd)
    {
        if (cmd.ValueKind != JsonValueKind.Object || cmd.EnumerateObject().Count() != 5
            || !cmd.TryGetProperty("cmdType", out var type) || type.ValueKind != JsonValueKind.String || !type.ValueEquals(CommandTypes.DraftPick)
            || !cmd.TryGetProperty("promptId", out var prompt) || prompt.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(prompt.GetString())
            || !cmd.TryGetProperty("snapshotTick", out var tick) || tick.ValueKind != JsonValueKind.Number
            || !tick.TryGetInt64(out var value) || value < 0
            || !cmd.TryGetProperty("pickNumber", out var number) || number.ValueKind != JsonValueKind.Number
            || !number.TryGetInt32(out var pick) || pick < 1
            || !cmd.TryGetProperty("copyId", out var id) || id.ValueKind != JsonValueKind.String
            || id.GetString() is not { Length: > 0 } copyId || copyId != copyId.Trim())
            return null;
        return new(pick, copyId);
    }
}

public sealed record ChoosePlayOrderCommand(bool GoFirst) : GameCommand(CommandTypes.ChoosePlayOrder);

public sealed record ChooseSeriesBattlefieldCommand(string CardNo) : GameCommand(CommandTypes.ChooseSeriesBattlefield);

public sealed record SubmitDeckCommand(
    string LegendCardNo,
    string ChampionCardNo,
    IReadOnlyList<string> MainDeck,
    IReadOnlyList<string> RuneDeck,
    IReadOnlyList<string> Battlefields,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? AdditionalLegendCardNos = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? Sideboard = null) : GameCommand("SUBMIT_DECK");

public sealed record MulliganCommand(
    IReadOnlyList<string> HandObjectIds) : GameCommand("MULLIGAN");

public sealed record PassPriorityCommand() : GameCommand("PASS_PRIORITY");

public sealed record PassFocusCommand() : GameCommand("PASS_FOCUS");

public sealed record PassCommand() : GameCommand("PASS");

public sealed record EndTurnCommand() : GameCommand("END_TURN");

public sealed record SurrenderCommand() : GameCommand("SURRENDER");

public sealed record SpellRepeatChoice(string Mode, IReadOnlyList<string> TargetObjectIds, IReadOnlyList<string>? MovementDestinations = null, string? Destination = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<SpellModeChoice>? ModeChoices = null);

public sealed record PlayCardCommand(
    string SourceObjectId,
    string CardNo,
    IReadOnlyList<string> TargetObjectIds,
    string Mode = "",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? OptionalCosts = null,
    string Destination = "",
    IReadOnlyList<SpellRepeatChoice>? RepeatChoices = null,
    IReadOnlyList<string>? MovementDestinations = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<SpellModeChoice>? ModeChoices = null) : GameCommand("PLAY_CARD");

public sealed record ActivateAbilityCommand(
    string SourceObjectId,
    string AbilityId,
    IReadOnlyList<string> TargetObjectIds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? OptionalCosts = null) : GameCommand("ACTIVATE_ABILITY")
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? AbilityInstanceId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? RepeatTargetObjectIds { get; init; }

    // Rebuilt by the engine from OptionalCosts on every submission and replay.
    // This field is never accepted from or emitted to the wire.
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<string, int>? ServerManaSourceSelection { get; init; }
}

public sealed record LegendActCommand(
    string SourceObjectId,
    string AbilityId,
    IReadOnlyList<string> TargetObjectIds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? OptionalCosts = null) : GameCommand("LEGEND_ACT");

public sealed record HideCardCommand(
    string SourceObjectId,
    string CardNo,
    string Destination = "",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? OptionalCosts = null) : GameCommand("HIDE_CARD");

public sealed record TapRuneCommand(
    string SourceObjectId,
    IReadOnlyList<string>? SourceObjectIds = null) : GameCommand("TAP_RUNE");

public sealed record RecycleRuneCommand(
    string SourceObjectId,
    IReadOnlyList<string>? SourceObjectIds = null) : GameCommand("RECYCLE_RUNE");

public sealed record RevealCardCommand(
    string SourceObjectId,
    string CardNo,
    IReadOnlyList<string> TargetObjectIds,
    string Mode = "",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? OptionalCosts = null,
    string Destination = "") : GameCommand("REVEAL_CARD");

public sealed record MoveUnitCommand(
    string SourceObjectId,
    string Origin = "",
    string Destination = "",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? OptionalCosts = null,
    IReadOnlyList<string>? SourceObjectIds = null) : GameCommand("MOVE_UNIT");

public sealed record AssembleEquipmentCommand(
    string SourceObjectId,
    string TargetObjectId = "",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? OptionalCosts = null) : GameCommand("ASSEMBLE_EQUIPMENT");

public sealed record DeclareBattleCommand(
    string BattlefieldId = "",
    IReadOnlyList<string>? AttackerObjectIds = null,
    IReadOnlyList<string>? DefenderObjectIds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? OptionalCosts = null) : GameCommand("DECLARE_BATTLE");

public sealed record PayCostCommand(
    string? PaymentId = null,
    string PaymentWindow = "",
    IReadOnlyList<string>? PaymentChoiceIds = null) : GameCommand(CommandTypes.PayCost);

public sealed record CombatDamageAssignmentDto(
    string SourceObjectId,
    string TargetObjectId,
    int Damage);

public sealed record AssignCombatDamageCommand(
    string BattleId = "",
    string BattlefieldId = "",
    IReadOnlyList<CombatDamageAssignmentDto>? Assignments = null) : GameCommand(CommandTypes.AssignCombatDamage);

public sealed record AssignEffectDamageCommand(
    string StackItemId = "",
    IReadOnlyList<CombatDamageAssignmentDto>? Assignments = null) : GameCommand(CommandTypes.AssignEffectDamage);

public sealed record OrderTriggersCommand(
    IReadOnlyList<string>? TriggerIds = null,
    IReadOnlyList<string>? OrderedTriggerIds = null) : GameCommand(CommandTypes.OrderTriggers);

public sealed record ChooseHandCardsCommand(
    string ChoiceId = "",
    string ChoiceWindow = "",
    IReadOnlyList<string>? ChosenObjectIds = null) : GameCommand(CommandTypes.ChooseHandCards);

public sealed record ChooseCardsCommand(
    string ChoiceId = "",
    string ChoiceWindow = "",
    IReadOnlyList<string>? ChosenObjectIds = null) : GameCommand(CommandTypes.ChooseCards);

public sealed record UnsupportedCommand(string RawCmdType, JsonElement? Payload = null)
    : GameCommand(RawCmdType);

public sealed record PlayerIntent(
    string IntentId,
    string PlayerId,
    string CommandType)
{
    // Server input captured with a declaration, including when a rule choice resumes it.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? StopAtEveryWindowSeats { get; init; }
}

public sealed record GameEventObjectRef(
    string ObjectId,
    string Role,
    string? CardNo = null,
    string? OwnerId = null,
    string? ControllerId = null,
    string? Zone = null,
    string? BattlefieldObjectId = null,
    bool IsFaceDown = false,
    bool IsHidden = false);

public sealed record GameEvent(
    string Kind,
    string Description,
    IReadOnlyDictionary<string, object?> Payload,
    IReadOnlyList<GameEventObjectRef>? ObjectRefs = null);

public sealed record SnapshotTableStandbySlotDto(
    string SlotId,
    string BattlefieldObjectId,
    string? SidePlayerId,
    string? ControllerId,
    bool Visible,
    string State,
    bool IsFaceDown,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ObjectId = null);

public sealed record SnapshotConquestOutcomeDto(
    string Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? SourceObjectIds = null);

public sealed record SnapshotTableBattlefieldDto(
    int Index,
    string BattlefieldObjectId,
    string ZonePlayerId,
    string? CardNo,
    string? ControllerId,
    string Status,
    bool Contested,
    IReadOnlyList<string> OccupantObjectIds,
    IReadOnlyList<string> OccupantControllerIds,
    IReadOnlyDictionary<string, IReadOnlyList<string>> UnitsBySide,
    IReadOnlyList<string> StandbyObjectIds,
    IReadOnlyList<SnapshotTableStandbySlotDto> StandbySlots,
    int StandbySlotCount,
    int FaceDownStandbyCount,
    int HiddenStandbyCount,
    bool ScoredThisTurn,
    IReadOnlyList<string> ScoredThisTurnPlayerIds,
    IReadOnlyList<string> PendingTaskKinds,
    IReadOnlyDictionary<string, SnapshotConquestOutcomeDto> ConquestOutcomeByPlayer);

public sealed record SnapshotTablePlayerZonesDto(
    int MainDeckCount,
    int RuneDeckCount,
    IReadOnlyList<string> Hand,
    int HandHidden,
    IReadOnlyList<string> Base,
    IReadOnlyList<string> BaseCards,
    IReadOnlyList<string> BaseRunes,
    IReadOnlyList<string> Battlefields,
    int BattlefieldHiddenStandbyCount,
    IReadOnlyList<string> Graveyard,
    IReadOnlyList<string> Banished,
    IReadOnlyList<string> LegendZone,
    IReadOnlyList<string> ChampionZone);

public sealed record SnapshotTablePlayerDto(
    string PlayerId,
    string Seat,
    string Perspective,
    bool IsViewer,
    SnapshotTablePlayerZonesDto Zones);

public sealed record SnapshotTableDto(
    string Source,
    string ViewerPlayerId,
    int RuneDeckSize,
    IReadOnlyList<SnapshotTablePlayerDto> Players,
    IReadOnlyList<SnapshotTableBattlefieldDto> Battlefields);

public sealed record MatchClockDto(
    IReadOnlyDictionary<string, long> PlayerElapsedMs,
    IReadOnlyList<string> RunningPlayerIds,
    long MatchElapsedMs,
    bool MatchRunning,
    DateTimeOffset AsOfUtc);

public sealed record GamePlayerStatsDto(
    long CardsPlayed,
    long BattlefieldsConquered,
    long BattlefieldsHeld,
    long CardsDrawn);

public sealed record GameSummaryDto(
    int GameNumber,
    int TurnCount,
    IReadOnlyDictionary<string, GamePlayerStatsDto> Players);

public static class RankedFinishReasons
{
    public const string Timeout = "TIMEOUT";
    public const string Idle = "IDLE";
    public const string Abandoned = "ABANDONED";
    public const string BothDisconnected = "BOTH_DISCONNECTED";
    public const string SimultaneousDeadline = "SIMULTANEOUS_DEADLINE";

    public static bool IsGameLoss(string? reason) => reason is Timeout or Idle or Abandoned;
}

public sealed record RankedClockDto(
    DateTimeOffset AsOfUtc,
    IReadOnlyDictionary<string, long> TotalRemainingMs,
    IReadOnlyDictionary<string, long> IdleRemainingMs,
    IReadOnlyDictionary<string, DateTimeOffset> DisconnectedSinceUtc,
    long DisconnectGraceMs);

public sealed record SnapshotDto(
    long Tick,
    int TurnNumber,
    string ActivePlayerId,
    IReadOnlyDictionary<string, object?> Players,
    IReadOnlyDictionary<string, object?> Lanes,
    IReadOnlyList<object?> Stack,
    IReadOnlyDictionary<string, object?> Timing,
    string TurnState,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SnapshotTableDto? Table = null,
    string Format = MatchFormats.Constructed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SetCode = null,
    int BestOf = 1,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MatchSeriesDto? Series = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SealedPoolDto? SealedPool = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, int>? SideboardCounts = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<SealedPackChoiceDto>? SealedPacks = null,
    string OpeningRule = OpeningRules.Standard,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] OpeningSetupDto? OpeningSetup = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MatchClockDto? Clock { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? DraftSets { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DraftDto? Draft { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TwoPlayerDraft { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<GameSummaryDto>? GameSummaries { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RankedClockDto? RankedClock { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? MatchmakingReadyDeadlineUtc { get; init; }

    public bool RewindAllowed { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Ranked { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Mode { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MatchmakingDeckDto? QueuedDeck { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RewindTargetCount { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? LastRewindTargetStep { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RewindRequestDto? RewindRequest { get; init; }
}

public static class PromptTypes
{
    public const string RoomSetup = "ROOM_SETUP";
    public const string Mulligan = "MULLIGAN";
    public const string MainAction = "MAIN_ACTION";
    public const string StackPriority = "STACK_PRIORITY";
    public const string SpellDuelFocus = "SPELL_DUEL_FOCUS";
    public const string SpellDuelAction = "SPELL_DUEL_ACTION";
    public const string BattleDeclaration = "BATTLE_DECLARATION";
    public const string AssignCombatDamage = "ASSIGN_COMBAT_DAMAGE";
    public const string PayCost = "PAY_COST";
    public const string OrderTriggers = "ORDER_TRIGGERS";
    public const string HandChoice = "HAND_CHOICE";
    public const string CardChoice = "CARD_CHOICE";
    public const string TaskQueue = "TASK_QUEUE";
    public const string Wait = "WAIT";
    public const string MatchResult = "MATCH_RESULT";
}

public sealed record ActionPromptContractDto(
    string PromptKind,
    string CandidateAction,
    IReadOnlyList<string> RequiredPayload,
    IReadOnlyList<string> LegalChoices,
    IReadOnlyList<string> ValidationErrors,
    IReadOnlyList<string> VisibleMetadata,
    IReadOnlyList<string> HiddenMetadata);

public static class ActionPromptContracts
{
    public static ActionPromptContractDto PayCost { get; } = new(
        PromptTypes.PayCost,
        CommandTypes.PayCost,
        ["paymentId", "paymentWindow", "paymentChoiceIds"],
        ["candidate.metadata.paymentChoices", "candidate.metadata.paymentResourceChoices"],
        [ErrorCodes.InvalidPayload, ErrorCodes.PhaseNotAllowed, ErrorCodes.InsufficientCost],
        ["paymentId", "paymentWindow", "cost", "paymentChoices", "paymentResourceChoices"],
        ["serverPaymentState", "resourceLedgerBeforePayment"]);

    public static ActionPromptContractDto AssignCombatDamage { get; } = new(
        PromptTypes.AssignCombatDamage,
        CommandTypes.AssignCombatDamage,
        ["battleId", "battlefieldId", "assignments[].sourceObjectId", "assignments[].targetObjectId", "assignments[].damage"],
        ["candidate.metadata.assignmentChoices", "candidate.metadata.legalTargets", "candidate.metadata.battleParticipants"],
        [ErrorCodes.InvalidPayload, ErrorCodes.PhaseNotAllowed, ErrorCodes.InvalidTarget],
        ["battleId", "battlefieldId", "assigningPlayerId", "damagePool", "legalTargets", "existingDamage", "lethalDamageThreshold", "requiredAssignments", "assignmentChoices", "battleParticipants"],
        ["battleState", "participantControllerIds", "damageLedger"]);

    public static ActionPromptContractDto OrderTriggers { get; } = new(
        PromptTypes.OrderTriggers,
        CommandTypes.OrderTriggers,
        ["orderedTriggerIds"],
        ["candidate.metadata.triggerChoices", "candidate.metadata.orderedTriggerIds"],
        [ErrorCodes.InvalidPayload, ErrorCodes.PhaseNotAllowed, ErrorCodes.InvalidTarget],
        ["orderingPlayerId", "triggerIds", "triggers", "triggerChoices", "legalOrderingConstraints", "triggeredByEventKind"],
        ["triggerQueue"]);

    public static ActionPromptContractDto HandChoice { get; } = new(
        PromptTypes.HandChoice,
        CommandTypes.ChooseHandCards,
        ["choiceId", "choiceWindow", "chosenObjectIds"],
        ["candidate.metadata.handChoices"],
        [ErrorCodes.InvalidPayload, ErrorCodes.PhaseNotAllowed, ErrorCodes.InvalidTarget, ErrorCodes.PromptExpired],
        ["choiceId", "choiceWindow", "choosingPlayerId", "requiredCount", "maxCount", "handChoices", "reason", "effectKind"],
        ["serverHandChoiceState", "legalObjectIds"]);

    public static ActionPromptContractDto CardChoice { get; } = new(
        PromptTypes.CardChoice,
        CommandTypes.ChooseCards,
        ["choiceId", "choiceWindow", "chosenObjectIds"],
        ["candidate.metadata.cardChoices"],
        [ErrorCodes.InvalidPayload, ErrorCodes.PhaseNotAllowed, ErrorCodes.InvalidTarget, ErrorCodes.PromptExpired],
        ["choiceId", "choiceWindow", "choosingPlayerId", "requiredCount", "maxCount", "cardChoices", "reason", "effectKind"],
        ["serverCardChoiceState", "legalObjectIds", "contextObjectIds"]);

    public static IReadOnlyDictionary<string, ActionPromptContractDto> ByPromptKind { get; } =
        new Dictionary<string, ActionPromptContractDto>(StringComparer.Ordinal)
        {
            [PayCost.PromptKind] = PayCost,
            [AssignCombatDamage.PromptKind] = AssignCombatDamage,
            [OrderTriggers.PromptKind] = OrderTriggers,
            [HandChoice.PromptKind] = HandChoice,
            [CardChoice.PromptKind] = CardChoice
        };
}

public sealed record PromptViewDto(
    string Type,
    string Title,
    string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RelatedBattlefieldId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RelatedStackItemId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RelatedBattleId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RelatedSpellDuelId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MinSelection = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MaxSelection = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, object?>? Metadata = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PromptResponsibilityDto? Responsibility = null);

public sealed record PromptResponsibilityDto(
    string PromptType,
    string PromptPlayerId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ResponsiblePlayerId,
    bool IsResponsiblePlayer,
    bool ActionableForPromptPlayer,
    string State,
    string NextStep,
    IReadOnlyDictionary<string, int> QueueCounts,
    IReadOnlyList<string> RelatedObjectIds);

public sealed record ActionPromptServerFlowLaneDto(
    string Key,
    string Label,
    int Count,
    string State,
    string Headline);

public sealed record ActionPromptServerFlowStepDto(
    string Key,
    string Label,
    string State,
    string StateLabel,
    string Value,
    string Detail,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Role = null);

public sealed record ActionPromptServerFlowObjectRefDto(
    string ObjectId,
    string Role,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? CandidateRoles = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? EnabledCandidateCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? DisabledCandidateCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CandidateSource = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CandidateBoundary = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ActionPromptObjectCandidateStepDto>? CandidateSteps = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? CandidateActions = null);

public sealed record ActionPromptServerFlowDto(
    string State,
    string StateLabel,
    string Tone,
    string PrimaryLabel,
    string Summary,
    string NextStep,
    string Reason,
    string PromptType,
    string PromptPlayerId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ResponsiblePlayerId,
    bool IsResponsiblePlayer,
    bool ActionableForPromptPlayer,
    int CandidateCount,
    int EnabledCandidateCount,
    int DisabledCandidateCount,
    IReadOnlyDictionary<string, int> QueueCounts,
    IReadOnlyList<ActionPromptServerFlowLaneDto> Lanes,
    IReadOnlyList<ActionPromptServerFlowStepDto> Steps,
    IReadOnlyList<string> RelatedObjectIds,
    IReadOnlyList<ActionPromptServerFlowObjectRefDto> RelatedObjects,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TopStackItemId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RelatedBattlefieldId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RelatedSpellDuelId = null);

public sealed record ActionPromptDto(
    string PlayerId,
    bool Actionable,
    string Reason,
    IReadOnlyList<string> Actions,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PromptId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? SnapshotTick = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ActionPromptCandidateDto>? Candidates = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PromptViewDto? View = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ActionPromptContractDto? Contract = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ActionPromptObjectContextDto>? ObjectContexts = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ActionPromptInspectionDto? Inspection = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ActionPromptServerFlowDto? ServerFlow = null)
{
    // Only the live chooser's hub prompt opts in. Saved prompts and exports omit the draft.
    [JsonIgnore]
    public SpellChoiceRemakeDto? SpellChoiceRemake { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RewindCandidateDto>? RewindCandidates { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool StopAtEveryWindow { get; init; }
}

public sealed record SpellChoiceRemakeDto(string StackItemId, IReadOnlyList<SpellChoiceExecutionDto> Executions,
    IReadOnlyDictionary<string, SpellChoiceRemakeOptionDto> OptionsById);

public sealed record SpellChoiceExecutionDto(string EffectKind, int ResolutionOrder, IReadOnlyList<string?> TargetObjectIds,
    IReadOnlyList<bool> TargetLegal, string Destination, bool DestinationLegal,
    IReadOnlyList<string> MovementDestinations, IReadOnlyList<bool> MovementDestinationLegal);

// All indices are zero-based. A destination position identifies a sequential move.
public sealed record SpellChoiceRemakeOptionDto(string Kind, int? ExecutionIndex = null,
    int? Position = null, string? ValueId = null);

public sealed record ActionPromptInspectionDto(
    string Source,
    string Boundary,
    IReadOnlyList<ActionPromptInspectionRowDto> SummaryRows,
    IReadOnlyList<ActionPromptInspectionGroupDto> Groups);

public sealed record ActionPromptInspectionGroupDto(
    string Key,
    string Title,
    IReadOnlyList<ActionPromptInspectionRowDto> Rows,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EmptyLabel = null);

public sealed record ActionPromptInspectionRowDto(
    string Key,
    string Label,
    string Value,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tone = null);

public sealed record ActionPromptObjectContextDto(
    string ObjectId,
    int EnabledCandidateCount,
    int DisabledCandidateCount,
    IReadOnlyList<ActionPromptObjectCandidateDto> Candidates,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ActionPromptObjectInspectionDto? Inspection = null,
    string Source = ActionPromptContextSources.ServerActionPrompt,
    string Boundary = ActionPromptContextSources.ObjectContextBoundary);

public static class ActionPromptContextSources
{
    public const string ServerActionPrompt = "server-action-prompt";
    public const string ObjectContextBoundary = "服务端对象上下文只公开当前行动提示中的对象候选、选择步骤和命令字段；隐藏 metadata、隐藏区内容和未公开卡牌身份不进入对象上下文。";
}

public sealed record ActionPromptObjectInspectionDto(
    string Source,
    string Boundary,
    IReadOnlyList<ActionPromptObjectInspectionRowDto> SummaryRows,
    IReadOnlyList<ActionPromptObjectInspectionGroupDto> Groups);

public sealed record ActionPromptObjectInspectionGroupDto(
    string Key,
    string Title,
    IReadOnlyList<ActionPromptObjectInspectionRowDto> Rows,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EmptyLabel = null);

public sealed record ActionPromptObjectInspectionRowDto(
    string Key,
    string Label,
    string Value,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tone = null);

public sealed record ActionPromptObjectCandidateStepDto(
    string Role,
    string Label,
    bool Required,
    int ChoiceCount,
    int ObjectChoiceCount,
    int Index);

public sealed record ActionPromptObjectCandidateDto(
    string Action,
    string Label,
    bool Enabled,
    string Reason,
    IReadOnlyList<string> Roles,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CommandType = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? RequiredCommandFields = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? CommandFields = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ActionPromptComposerDto? Composer = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ActionPromptObjectCandidateStepDto>? SelectionSteps = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ActionPromptCandidatePresentationDto? Presentation = null);

public sealed record ActionPromptSelectionChoiceDto(
    string Id,
    string Label,
    IReadOnlyList<string> ObjectIds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null);

public sealed record ActionPromptSelectionStepDto(
    string Role,
    string Label,
    bool Required,
    IReadOnlyList<ActionPromptSelectionChoiceDto> Choices)
{
    // When present, only the IDs under the immediately preceding selection are available.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string[]>? ChoiceIdsByPreviousChoiceId { get; init; }
}

public sealed record ActionPromptCommandTemplateDto(
    string CmdType,
    IReadOnlyList<ActionPromptCommandBindingDto> Bindings);

public sealed record ActionPromptComposerDto(
    bool Supported,
    string Reason,
    IReadOnlyList<string> SelectionRoles,
    IReadOnlyList<string> RequiredSelectionRoles,
    IReadOnlyList<string> CommandFields);

public sealed record ActionPromptCandidatePresentationDto(
    string Category,
    string Intent,
    string UiHint,
    int Priority);

public sealed record ActionPromptCommandBindingDto(
    string Field,
    string Source,
    bool Required = false,
    bool AsArray = false,
    bool OmitEmpty = true,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MetadataKey = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? MetadataKeys = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Label = null);

public sealed record ActionPromptCandidateDto(
    string Action,
    string Label,
    bool Enabled,
    string Reason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ActionPromptChoiceDto>? Sources = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ActionPromptChoiceDto>? Targets = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ActionPromptChoiceDto>? Destinations = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ActionPromptChoiceDto>? Modes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ActionPromptChoiceDto>? OptionalCosts = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, object?>? Metadata = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ActionPromptSelectionStepDto>? SelectionSteps = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ActionPromptCommandTemplateDto? CommandTemplate = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ActionPromptComposerDto? Composer = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ActionPromptCandidatePresentationDto? Presentation = null);

public sealed record ActionPromptChoiceDto(
    string Id,
    string Label,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? ObjectIds = null);

public sealed record ClientIntentDto(
    string RoomId,
    string PlayerId,
    string ClientIntentId,
    JsonElement Cmd);

// A tick can have more than one batch of events. Step is the one of their message (EventPositionDto).
public sealed record CommandReceiptEventRefDto(
    long ServerTick,
    int Order,
    string Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Step = null);

public sealed record CommandReceiptFollowupDto(
    long ServerTick,
    int EventCount,
    int SnapshotCount,
    int PromptCount,
    string State,
    string Summary,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? EventKinds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CommandReceiptEventRefDto>? EventRefs = null);

public sealed record CommandReceiptDto(
    string RoomId,
    string PlayerId,
    string ClientIntentId,
    string CmdType,
    bool Accepted,
    long ServerTick,
    string State,
    string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ErrorCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PromptId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? SnapshotTick = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CommandReceiptFollowupDto? Followup = null);
