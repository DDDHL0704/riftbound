using Riftbound.Contracts;

namespace Riftbound.Engine;

public static class PublicMatchStatuses
{
    public const string Waiting = "WAITING";
    public const string Playing = "PLAYING";
}

public static class RoomIdentifiers
{
    public static string Canonicalize(string? roomId) =>
        (roomId ?? string.Empty).Trim().ToUpperInvariant();

    public static string Normalize(string? roomId)
    {
        var normalized = Canonicalize(roomId);
        if (normalized.Length == 0 || normalized.Any(character =>
                !(character is >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_' or ':')))
            throw new ArgumentException("房间号不能为空，且只能包含字母、数字、连字符、下划线或冒号。", nameof(roomId));
        return normalized;
    }
}

public static class PublicMatchCreation
{
    // An invitation accepts and rejects the same settings as a new room.
    public static MatchSessionOptions InvitedRoom(InviteOptionsDto invite)
    {
        var room = Normalize(new(invite.Format, invite.SetCode, invite.BestOf, invite.Packs, invite.OpeningRule,
            TwoPlayerDraft: invite.TwoPlayerDraft, AllowSpectators: invite.AllowSpectators, DraftSets: invite.DraftSets));
        var options = room.Format == MatchFormats.Sealed
            ? MatchSessionOptions.ForSealed(room.SetCode, room.Packs, room.BestOf, room.TwoPlayerDraft, room.DraftSets)
            : (room.BestOf == 3 ? MatchSessionOptions.ForConstructedSeries(room.OpeningRule)
                : MatchSessionOptions.ForOpeningRule(room.OpeningRule)) with { Mode = MatchModes.Friend };
        return options with { AllowSpectators = room.AllowSpectators };
    }

    public static CreatePublicMatchOptionsDto Normalize(CreatePublicMatchOptionsDto? options)
    {
        var openingRule = options is null ? OpeningRules.Standard : options.OpeningRule;
        if (!OpeningRules.IsValid(openingRule)) throw new ArgumentException("未知的开局规则。");
        var format = (options?.Format ?? MatchFormats.Constructed).Trim().ToLowerInvariant();
        var practice = options?.Practice == true;
        if (practice && format != MatchFormats.Constructed)
            throw new ArgumentException("人机练习仅支持构筑房间。");
        var reuseRoomId = options?.ReuseSealedPoolsFromRoomId;
        var reusePoolsFrom = string.IsNullOrWhiteSpace(reuseRoomId) ? null : RoomIdentifiers.Normalize(reuseRoomId);
        if (reusePoolsFrom is not null && format != MatchFormats.Sealed)
            throw new ArgumentException("只有现开房间可以复用旧卡池。");
        if (options?.DraftSets is not null && !options.TwoPlayerDraft)
            throw new ArgumentException("仅轮抽支持按顺序指定四包。");
        if (options?.TwoPlayerDraft == true && (format != MatchFormats.Sealed || reusePoolsFrom is not null))
            throw new ArgumentException("两人轮抽只支持全新卡池的现开房间。");
        var bestOf = options?.BestOf ?? 1;
        if (format == MatchFormats.Constructed && string.IsNullOrWhiteSpace(options?.SetCode)
            && options?.Packs is null)
        {
            if (bestOf is not (1 or 3))
                throw new ArgumentException("构筑比赛只支持单局制或三局两胜。");
            return new(BestOf: bestOf, OpeningRule: openingRule, Practice: practice,
                AllowSpectators: options?.AllowSpectators ?? true);
        }
        if (openingRule != OpeningRules.Standard)
            throw new ArgumentException("城市挑战赛测试开局只支持构筑房间。");
        if (format == MatchFormats.Sealed && options is not null
            && (options.DraftSets is not null || options.Packs is not null || !string.IsNullOrWhiteSpace(options.SetCode)))
        {
            var room = MatchSessionOptions.ForSealed(options.SetCode, options.Packs, bestOf, options.TwoPlayerDraft, options.DraftSets);
            return new(MatchFormats.Sealed, room.SealedSetCode, room.SealedBestOf, room.SealedPacks,
                OpeningRule: openingRule, ReuseSealedPoolsFromRoomId: reusePoolsFrom, TwoPlayerDraft: options.TwoPlayerDraft,
                AllowSpectators: options.AllowSpectators, DraftSets: options.DraftSets is null ? null : room.DraftSets);
        }
        throw new ArgumentException("建房参数无效：构筑赛不接受现开系列或卡包组合，现开赛须指定已开放系列或卡包组合。");
    }
}

public interface IPublicMatchDirectory
{
    ValueTask<PublicMatchDto> CreateAsync(
        string roomId,
        string hostPlayerId,
        CancellationToken cancellationToken);

    ValueTask<PublicMatchDto> CreateAsync(string roomId, string hostPlayerId, CreatePublicMatchOptionsDto options,
        CancellationToken cancellationToken, bool hasPassword = false, DateTimeOffset? createdAt = null) =>
        throw new NotSupportedException("This directory does not support room format options.");

    ValueTask<IReadOnlyList<PublicMatchDto>> ListOpenAsync(CancellationToken cancellationToken);
    ValueTask<IReadOnlySet<string>> WaitingRoomIdsAsync(CancellationToken cancellationToken);
    ValueTask RestoreWaitingAsync(MatchSession room, string playerId, CancellationToken cancellationToken);

    ValueTask NotifyPlayerJoinedAsync(
        string roomId,
        string playerId,
        CancellationToken cancellationToken);

    ValueTask RemoveAsync(string roomId, CancellationToken cancellationToken) => ValueTask.CompletedTask;
}

public sealed class InMemoryPublicMatchDirectory : IPublicMatchDirectory
{
    private readonly Func<DateTimeOffset> clock;
    private readonly PlayerConnections? connections;
    private readonly Dictionary<string, PublicMatchEntry> matches = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim gate = new(1, 1);

    public InMemoryPublicMatchDirectory()
        : this(() => DateTimeOffset.UtcNow)
    {
    }

    public InMemoryPublicMatchDirectory(Func<DateTimeOffset> clock, PlayerConnections? connections = null)
    {
        this.clock = clock;
        this.connections = connections;
    }

    public ValueTask<PublicMatchDto> CreateAsync(
        string roomId,
        string hostPlayerId,
        CancellationToken cancellationToken) => CreateAsync(roomId, hostPlayerId, new(), cancellationToken);

    public async ValueTask<PublicMatchDto> CreateAsync(string roomId, string hostPlayerId, CreatePublicMatchOptionsDto options,
        CancellationToken cancellationToken, bool hasPassword = false, DateTimeOffset? createdAt = null)
    {
        var normalizedOptions = PublicMatchCreation.Normalize(options);
        var normalizedRoomId = RoomIdentifiers.Normalize(roomId);
        var normalizedHostPlayerId = NormalizePlayerId(hostPlayerId);
        var entry = new PublicMatchEntry(normalizedRoomId, normalizedHostPlayerId, createdAt ?? clock(),
            normalizedOptions, hasPassword, normalizedOptions.ReuseSealedPoolsFromRoomId is not null);

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var previous in matches.Values.Where(item => item.HostPlayerId == normalizedHostPlayerId).ToArray())
            {
                matches.Remove(previous.RoomId);
            }
            matches[normalizedRoomId] = entry;
            return entry.ToDto();
        }
        finally
        {
            gate.Release();
        }
    }

    public async ValueTask RestoreWaitingAsync(MatchSession room, string playerId, CancellationToken cancellationToken)
    {
        if (room.Mode is not (MatchModes.Friend or MatchModes.Sealed)) return;
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (matches.ContainsKey(room.RoomId) || room.Status != MatchStatuses.Seating
                || room.Players is not [var host] || host != playerId) return;
            matches.Add(room.RoomId, new(room.RoomId, host, room.CreatedAtUtc,
                room.RematchOptions(), room.HasPassword, room.ReservedSeats));
        }
        finally { gate.Release(); }
    }

    // The authenticated list also shows reserved seats. The old directory still means open recruitment.
    public async ValueTask<IReadOnlySet<string>> WaitingRoomIdsAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return Waiting().Select(m => m.RoomId).ToHashSet(StringComparer.Ordinal); }
        finally { gate.Release(); }
    }

    private IEnumerable<PublicMatchEntry> Waiting()
    {
        var seated = connections?.ConnectedRoomSeats();
        return matches.Values.Where(m => !m.Options.Practice && (seated is null || seated.Contains((m.HostPlayerId, m.RoomId))));
    }

    public async ValueTask<IReadOnlyList<PublicMatchDto>> ListOpenAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return Waiting()
                .Where(match => !match.Reserved)
                .OrderBy(match => match.CreatedAt)
                .ThenBy(match => match.RoomId, StringComparer.Ordinal)
                .Select(match => match.ToDto())
                .ToArray();
        }
        finally
        {
            gate.Release();
        }
    }

    public async ValueTask NotifyPlayerJoinedAsync(
        string roomId,
        string playerId,
        CancellationToken cancellationToken)
    {
        var normalizedRoomId = RoomIdentifiers.Normalize(roomId);
        var normalizedPlayerId = NormalizePlayerId(playerId);

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (matches.TryGetValue(normalizedRoomId, out var match)
                && !string.Equals(match.HostPlayerId, normalizedPlayerId, StringComparison.Ordinal))
            {
                matches.Remove(normalizedRoomId);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public async ValueTask RemoveAsync(string roomId, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { matches.Remove(RoomIdentifiers.Normalize(roomId)); }
        finally { gate.Release(); }
    }

    private static string NormalizePlayerId(string playerId)
    {
        var normalized = PlayerIdentityService.NormalizeHandle(playerId);
        if (normalized.Length == 0)
        {
            throw new ArgumentException("Player id is required.", nameof(playerId));
        }

        return normalized;
    }

    private sealed record PublicMatchEntry(
        string RoomId,
        string HostPlayerId,
        DateTimeOffset CreatedAt,
        CreatePublicMatchOptionsDto Options,
        bool HasPassword,
        bool Reserved)
    {
        private IReadOnlyList<string>? DraftSets { get; } = Options.DraftSets
            ?? (Options.TwoPlayerDraft ? Enumerable.Repeat(Options.SetCode!, PassDraft.Rounds).ToArray() : null);

        public PublicMatchDto ToDto()
        {
            return new PublicMatchDto(
                RoomId,
                HostPlayerId,
                SeatCount: 1,
                Capacity: 2,
                PublicMatchStatuses.Waiting,
                CreatedAt,
                Options.Format, Options.SetCode, Options.BestOf, Options.Packs, Options.OpeningRule)
            {
                AllowSpectators = Options.AllowSpectators,
                HasPassword = HasPassword,
                Mode = Options.Practice ? MatchModes.Practice : Options.TwoPlayerDraft ? MatchModes.Sealed : null,
                DraftPackCount = Options.TwoPlayerDraft ? PassDraft.Rounds * PassDraft.Seats : null,
                DraftSets = DraftSets
            };
        }
    }
}
