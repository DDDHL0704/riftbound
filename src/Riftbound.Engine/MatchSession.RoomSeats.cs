using System.Text.Json;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class MatchSession
{
    public const string RoomSeatCommandType = "ROOM_SEAT";
    internal RoomPassword? PasswordLock { get; set; }
    public bool HasPassword => PasswordLock is not null;

    // Keep this on the room seat so leaving or changing tabs cannot clear it.
    private HashSet<string>? enteredMatchmakingSeats;

    private static string RoomSeatIntentId(string seat) => "room-seat:" + seat;

    internal async ValueTask<PlayerSessionDto> ClaimTournamentSeatAsync(string playerId, CancellationToken cancellationToken)
    {
        await EnterSessionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (MatchMode != MatchModes.Tournament || !IsUnfinished)
                throw new MatchSessionException(ErrorCodes.PhaseNotAllowed, "该赛事房间已结束。");
            RequirePlayer(playerId);
            lock (seatGate)
                if (reconnectTokens.GetValueOrDefault(playerId) is { } token)
                    return new(playerId, seats[playerId], token);
            return await RotateVerifiedReconnectTokenAsync(playerId, cancellationToken).ConfigureAwait(false);
        }
        finally { serialGate.Release(); }
    }

    internal bool IsTournamentPair(MatchSessionOptions expected, string firstPlayer, string secondPlayer)
    {
        var current = Volatile.Read(ref state);
        return MatchMode == MatchModes.Tournament && options.TournamentId == expected.TournamentId
            && options.DeckFormat == expected.DeckFormat && options.MatchBestOf == expected.MatchBestOf
            && AllowSpectators == expected.EffectiveAllowSpectators
            && current.Seats.Count == 2
            && current.Seats.OrderBy(entry => entry.Value, StringComparer.Ordinal)
                .Select(entry => renamedHandles.GetValueOrDefault(entry.Key, entry.Key))
                .SequenceEqual([firstPlayer, secondPlayer], StringComparer.Ordinal);
    }

    public async ValueTask MarkMatchmakingSeatEnteredAsync(string playerId, CancellationToken cancellationToken = default)
    {
        if (MatchMode is MatchModes.Quick or MatchModes.Ranked)
        {
            await EnterSessionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                lock (seatGate)
                    if (enteredMatchmakingSeats?.Contains(playerId) == true) return;
                await playerStore.MarkMatchmakingSeatEnteredAsync(RoomId, playerId, cancellationToken).ConfigureAwait(false);
                lock (seatGate)
                    (enteredMatchmakingSeats ??= new(StringComparer.Ordinal)).Add(playerId);
            }
            finally { serialGate.Release(); }
        }
    }

    private bool HasUnenteredMatchmakingSeat(string playerId) =>
        IsUnfinished && seats.Count == 2 && seats.ContainsKey(playerId)
        && enteredMatchmakingSeats?.Contains(playerId) != true;

    internal bool CanReplayMatchmakingSeat(string playerId)
    {
        lock (seatGate)
            return HasUnenteredMatchmakingSeat(playerId);
    }

    internal async ValueTask<MatchmakingQueueResult?> ReplayMatchmakingSeatAsync(
        string playerId, CancellationToken cancellationToken)
    {
        await EnterSessionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (seatGate)
            {
                if (!HasUnenteredMatchmakingSeat(playerId))
                    return null;
                if (reconnectTokens.GetValueOrDefault(playerId) is not null)
                    return MatchmakingResultFor(playerId, unclaimedOnly: true);
            }

            // A restored room retains the seat and the old token hash. Issue a new
            // token for the authenticated account if it has yet to enter the room.
            await RotateVerifiedReconnectTokenAsync(playerId, cancellationToken).ConfigureAwait(false);
            return MatchmakingResultFor(playerId, unclaimedOnly: true);
        }
        finally { serialGate.Release(); }
    }

    public MatchmakingQueueResult? MatchmakingResultFor(string playerId, bool unclaimedOnly = false)
    {
        lock (seatGate)
        {
            if (!IsUnfinished || seats.Count != 2 || (unclaimedOnly && enteredMatchmakingSeats?.Contains(playerId) == true)
                || !seats.TryGetValue(playerId, out var seat)
                || !reconnectTokens.TryGetValue(playerId, out var token) || token is null)
                return null;

            var opponent = seats.Keys.First(id => id != playerId);
            return new(MatchmakingStates.Matched, playerId, RoomId, opponent, new(playerId, seat, token));
        }
    }

    internal async ValueTask<PlayerSessionDto> SeatHostAsync(string playerId, RoomPassword? password, CancellationToken token) =>
        (await RegisterPlayerAsync(playerId, token, hostPassword: password).ConfigureAwait(false)).Player;

    internal async ValueTask<PlayerSessionDto> JoinSeatAsync(
        string playerId, RoomJoinApproval? approval, bool identityVerified, CancellationToken token) =>
        (await RegisterPlayerAsync(playerId, token, approval, identityVerified: identityVerified).ConfigureAwait(false)).Player;

    internal RoomPassword? PasswordForNewSeat(string playerId)
    {
        lock (seatGate)
        {
            if (seats.ContainsKey(playerId)) return null;
            RequireAvailableSeat(seats.Count, state.Status, options.SealedPoolOverridesByPlayer?.ContainsKey(playerId) != false);
            return PasswordLock;
        }
    }

    internal static void RequireSeatCapacity(int count)
    {
        if (count >= 2) throw new MatchSessionException(ErrorCodes.RoomFull, "房间已有两名玩家。");
    }

    internal static void RequireAvailableSeat(int count, string status, bool eligibleForPools)
    {
        RequireSeatCapacity(count);
        if (status is not (MatchStatuses.Empty or MatchStatuses.Seating))
            throw new MatchSessionException(ErrorCodes.PhaseNotAllowed, "对局开始后不能新增玩家席位。");
        if (!eligibleForPools)
            throw new MatchSessionException(ErrorCodes.SealedPoolReuseNotAllowed,
                "复用卡池的房间仅供旧房间参与者加入。");
    }

    internal static string RequireRosterMember(MatchSessionOptions options, string playerId)
    {
        var normalizedPlayerId = NormalizePlayerId(playerId);
        if (options.RankedPlayerIds is { } roster && !roster.Contains(normalizedPlayerId, StringComparer.Ordinal))
            throw new MatchSessionException(ErrorCodes.PlayerNotInRoom, "排位房间只允许配对的玩家加入。");
        if (options.PrivatePlayerIds is { } participants && !participants.Contains(normalizedPlayerId, StringComparer.Ordinal))
            throw new MatchSessionException(ErrorCodes.PlayerNotInRoom, options.Mode == MatchModes.Tournament
                ? "赛事房间只允许该对阵的玩家入座。" : "邀请房间只允许受邀双方加入。");
        return normalizedPlayerId;
    }

    private async ValueTask<(PlayerSessionDto Player, ResolutionResult? Transition)> RegisterPlayerAsync(
        string playerId, CancellationToken cancellationToken, RoomJoinApproval? approval = null,
        RoomPassword? hostPassword = null, bool identityVerified = false)
    {
        var normalizedPlayerId = RequireRosterMember(options, playerId);
        await EnterSessionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            PlayerSessionDto? player;
            MatchState? nextState = null;
            lock (seatGate)
            {
                if (seats.ContainsKey(normalizedPlayerId))
                {
                    player = string.IsNullOrWhiteSpace(reconnectTokens.GetValueOrDefault(normalizedPlayerId))
                        ? null : PlayerSessionFor(normalizedPlayerId);
                }
                else
                {
                    RequireAvailableSeat(seats.Count, state.Status,
                        options.SealedPoolOverridesByPlayer?.ContainsKey(normalizedPlayerId) != false);
                    if (PasswordLock is { } password && approval?.Consume(RoomId, normalizedPlayerId, password) != true)
                        throw RoomPasswordChecks.Required();
                    var seat = NextOpenSeat();
                    player = new PlayerSessionDto(normalizedPlayerId, seat, NewReconnectToken());
                    var nextSeats = new Dictionary<string, string>(seats, StringComparer.Ordinal) { [normalizedPlayerId] = seat };
                    nextState = StateWithRoomSeats(state, nextSeats, normalizedPlayerId) with { Tick = state.Tick + 1 };
                }
            }

            if (player is null)
            {
                // Recovery keeps only the hash. A player name alone cannot authorize a replacement.
                if (!identityVerified && !allowFreshReconnectTokens)
                    throw new MatchSessionException(ErrorCodes.InvalidReconnectToken, "已有玩家重连需要提供重连令牌。");
                return (await RotateVerifiedReconnectTokenAsync(normalizedPlayerId, cancellationToken).ConfigureAwait(false), null);
            }

            if (nextState is null)
            {
                await PersistPlayerSessionAsync(player, cancellationToken).ConfigureAwait(false);
                return (player, null);
            }

            var result = await BuildSeatResultAsync(nextState, player, cancellationToken).ConfigureAwait(false);
            var write = BuildSeatWrite(player, result, state.Tick, lastEventSequence);
            if (hostPassword is not null)
            {
                await playerStore.CommitLockedHostAsync(write.Entry, write.ReconnectTokenHash, hostPassword, journal, cancellationToken)
                    .ConfigureAwait(false);
                PasswordLock = hostPassword;
            }
            else
                await playerStore.CommitRoomSeatAsync(write.Entry, write.ReconnectTokenHash, journal, cancellationToken)
                    .ConfigureAwait(false);

            lock (seatGate) InstallSeat(player, result, write.Entry);
            return (player, result);
        }
        finally { serialGate.Release(); }
    }

    // Only the registry calls this, before making the new session visible.
    internal async ValueTask<(PlayerSessionDto First, PlayerSessionDto Second)> SeatNewPairAsync(
        string firstPlayerId, string secondPlayerId, CancellationToken cancellationToken)
    {
        if (firstPlayerId == secondPlayerId)
            throw new ArgumentException("匹配房间需要两名不同玩家。");

        var first = new PlayerSessionDto(firstPlayerId, "P1", NewReconnectToken());
        var second = new PlayerSessionDto(secondPlayerId, "P2", NewReconnectToken());
        var roomSeats = new Dictionary<string, string>(StringComparer.Ordinal) { [first.PlayerId] = first.Seat };
        var firstState = StateWithRoomSeats(state, roomSeats, first.PlayerId) with { Tick = state.Tick + 1 };
        var firstResult = await BuildSeatResultAsync(firstState, first, cancellationToken).ConfigureAwait(false);
        roomSeats.Add(second.PlayerId, second.Seat);
        var secondState = StateWithRoomSeats(firstResult.State, roomSeats, second.PlayerId) with { Tick = firstState.Tick + 1 };
        var secondResult = await BuildSeatResultAsync(secondState, second, cancellationToken).ConfigureAwait(false);
        var firstWrite = BuildSeatWrite(first, firstResult, state.Tick, lastEventSequence);
        var secondWrite = BuildSeatWrite(second, secondResult, firstState.Tick, lastEventSequence + 1);

        try
        {
            await playerStore.CommitRoomSeatsAsync([firstWrite, secondWrite], journal, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            throw new PairedSeatWriteException(exception);
        }

        InstallSeat(first, firstResult, firstWrite.Entry);
        InstallSeat(second, secondResult, secondWrite.Entry);
        return (first, second);
    }

    private async ValueTask<ResolutionResult> BuildSeatResultAsync(MatchState nextState, PlayerSessionDto player,
        CancellationToken cancellationToken)
    {
        if (options.DeckFormat == OfficialDeckFormat.Sealed)
        {
            var catalog = await LoadOfficialCatalogAsync(cancellationToken).ConfigureAwait(false);
            nextState = options.TwoPlayerDraftVersion is null
                ? SealedRoomPools.AddPlayer(nextState, player.PlayerId, catalog)
                : DraftRoom.Seat(nextState, catalog);
        }
        if (options.MatchmakingDecks?.GetValueOrDefault(player.PlayerId) is { } lockedDeck)
        {
            var decklists = nextState.PlayerDecklists.ToDictionary();
            decklists.Add(player.PlayerId, new OfficialDecklist(lockedDeck.LegendCardNo, lockedDeck.ChampionCardNo,
                lockedDeck.MainDeck, lockedDeck.RuneDeck, lockedDeck.Battlefields, lockedDeck.AdditionalLegendCardNos));
            nextState = nextState with { PlayerDecklists = decklists };
        }
        nextState = RoomMatchSeries.SeatPlayers(nextState);

        var payload = new Dictionary<string, object?> { ["playerId"] = player.PlayerId, ["seat"] = player.Seat };
        if (CityOpeningRules.Enabled(nextState))
            payload["openingRule"] = CityOpeningRules.Rule(nextState);
        var events = new List<GameEvent> { new("PLAYER_SEATED", "玩家加入房间", payload) };
        if (ConstructedSeriesDecks.Enabled(nextState) && options.MatchmakingDecks?.GetValueOrDefault(player.PlayerId) is { } registered)
            nextState = RecordConstructedRegistration(nextState, player.PlayerId, nextState.PlayerDecklists[player.PlayerId],
                registered.Sideboard ?? [], events);
        return new ResolutionResult(true, null, nextState, events,
            ResolutionResult.BuildSnapshots(nextState), ResolutionResult.BuildPrompts(nextState));
    }

    private RoomSeatWrite BuildSeatWrite(PlayerSessionDto player, ResolutionResult result, long tick, long eventSequence)
    {
        var raw = JsonSerializer.SerializeToElement(new { cmdType = RoomSeatCommandType, playerId = player.PlayerId, seat = player.Seat });
        var entry = new MatchJournalEntry(RoomId, player.PlayerId, RoomSeatIntentId(player.Seat), RoomSeatCommandType, raw,
            tick, result.State.Tick, eventSequence, eventSequence + 1, true, null,
            result.State, result.Events, result.Snapshots, result.Prompts, JournalTime.GetUtcNow())
        {
            OpeningSeed = openingSeed,
            ErrorCode = result.ErrorCode
        };
        return new(entry, ReconnectTokenHasher.Hash(player.ReconnectToken));
    }

    private void InstallSeat(PlayerSessionDto player, ResolutionResult result, MatchJournalEntry entry)
    {
        // Keep the first seat's timestamp at the same microsecond precision as matches.created_at.
        if (lastEventSequence == 0)
            CreatedAtUtc = entry.RecordedAt.AddTicks(-(entry.RecordedAt.Ticks % TimeSpan.TicksPerMicrosecond));
        seats.Add(player.PlayerId, player.Seat);
        reconnectTokens.Add(player.PlayerId, player.ReconnectToken);
        state = result.State;
        NoteOwnStep(RoomSeatCommandType, player.PlayerId, entry.CompletedTick);
        if (rewindFrame is { } frame)
            Volatile.Write(ref rewindFrame, frame with { State = state });
        lastEventSequence++;
        intentCache[$"{player.PlayerId}:{entry.ClientIntentId}"] =
            new CachedResolution(RoomSeatCommandType, InputFingerprint(entry.RawCommand, null), result);
    }

    internal async ValueTask<ResolutionResult> ReplayRoomSeatAsync(RecoveredCommand command, CancellationToken cancellationToken)
    {
        if (command.RawCommand is not { ValueKind: JsonValueKind.Object } raw
            || raw.EnumerateObject().Count() != 3
            || !raw.TryGetProperty("cmdType", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() != RoomSeatCommandType
            || !raw.TryGetProperty("playerId", out var player) || player.ValueKind != JsonValueKind.String || player.GetString() != command.PlayerId
            || !raw.TryGetProperty("seat", out var seat) || seat.ValueKind != JsonValueKind.String
            || seat.GetString() != NextOpenSeat() || command.ClientIntentId != RoomSeatIntentId(seat.GetString()!)
            || seats.ContainsKey(command.PlayerId) || !command.Accepted || command.ErrorMessage is not null
            || command.CompletedTick != command.StartedTick + 1 || command.CompletedEventSequence != command.StartedEventSequence + 1)
            throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, "recorded room seat input is invalid");
        var registered = await RegisterPlayerAsync(command.PlayerId, cancellationToken).ConfigureAwait(false);
        return registered.Transition ?? throw new MatchSessionException(ErrorCodes.RecoveryInconsistent, "recorded room seat was already installed");
    }

    private static MatchState StateWithRoomSeats(MatchState current, IReadOnlyDictionary<string, string> roomSeats, string addedPlayerId)
    {
        var active = roomSeats.ContainsKey(current.ActivePlayerId) ? current.ActivePlayerId : addedPlayerId;
        var seated = current with
        {
            ActivePlayerId = active,
            TurnPlayerId = roomSeats.ContainsKey(current.TurnPlayerId) ? current.TurnPlayerId : addedPlayerId,
            Seats = new Dictionary<string, string>(roomSeats, StringComparer.Ordinal),
            Status = current.Status == MatchStatuses.InProgress ? MatchStatuses.InProgress : MatchStatuses.Seating,
            Phase = current.Status == MatchStatuses.InProgress ? current.Phase : MatchPhases.Room,
            TimingState = current.Status == MatchStatuses.InProgress ? current.TimingState : TimingStates.Room,
            ReadyPlayerIds = current.ReadyPlayerIds.Where(roomSeats.ContainsKey).OrderBy(id => id, StringComparer.Ordinal).ToArray(),
            RunePools = RunePoolsForSeats(current.RunePools, roomSeats.Keys),
            PlayerZones = PlayerZonesForSeats(current.PlayerZones, roomSeats.Keys),
            PlayerScores = PlayerScoresForSeats(current.PlayerScores, roomSeats.Keys),
            PlayerExperience = PlayerExperienceForSeats(current.PlayerExperience, roomSeats.Keys),
            PlayerCardsPlayedThisTurn = PlayerCardsPlayedThisTurnForSeats(current.PlayerCardsPlayedThisTurn, roomSeats.Keys),
            PlayerDecklists = PlayerDecklistsForSeats(current.PlayerDecklists, roomSeats.Keys),
            MulliganCompletedPlayerIds = current.MulliganCompletedPlayerIds.Where(roomSeats.ContainsKey).OrderBy(id => id, StringComparer.Ordinal).ToArray()
        };
        return seated.InCommandOrder();
    }
}
