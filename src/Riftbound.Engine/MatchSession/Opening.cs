using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;
public sealed partial class MatchSession
{

    private static MatchState RestoreState(MatchRecoveryFrame recovery)
    {
        if (recovery.AuthoritativeState is not null)
        {
            return recovery.AuthoritativeState.SessionOptions?.RewindAllowed == true
                ? recovery.AuthoritativeState
                : recovery.AuthoritativeState with { Tick = recovery.CurrentTick };
        }

        throw new MatchSessionException(ErrorCodes.RecoveryInconsistent,
            "match recovery requires authoritative state with recorded rule input identity");
    }

    private string NextOpenSeat()
    {
        return seats.ContainsValue("P1") ? "P2" : "P1";
    }

    private static IReadOnlyDictionary<string, RunePool> RunePoolsForSeats(
        IReadOnlyDictionary<string, RunePool> current,
        IEnumerable<string> playerIds)
    {
        return playerIds.ToDictionary(
            playerId => playerId,
            playerId => current.TryGetValue(playerId, out var runePool) ? runePool : RunePool.Empty,
            StringComparer.Ordinal);
    }

    private static IReadOnlyDictionary<string, PlayerZones> PlayerZonesForSeats(
        IReadOnlyDictionary<string, PlayerZones> current,
        IEnumerable<string> playerIds)
    {
        return playerIds.ToDictionary(
            playerId => playerId,
            playerId => current.TryGetValue(playerId, out var zones) ? zones : PlayerZones.Empty,
            StringComparer.Ordinal);
    }

    private static IReadOnlyDictionary<string, int> PlayerScoresForSeats(
        IReadOnlyDictionary<string, int> current,
        IEnumerable<string> playerIds)
    {
        return playerIds.ToDictionary(
            playerId => playerId,
            playerId => current.TryGetValue(playerId, out var score) ? score : 0,
            StringComparer.Ordinal);
    }

    private static IReadOnlyDictionary<string, int> PlayerExperienceForSeats(
        IReadOnlyDictionary<string, int> current,
        IEnumerable<string> playerIds)
    {
        return playerIds.ToDictionary(
            playerId => playerId,
            playerId => current.TryGetValue(playerId, out var experience) ? experience : 0,
            StringComparer.Ordinal);
    }

    private static IReadOnlyDictionary<string, int> PlayerCardsPlayedThisTurnForSeats(
        IReadOnlyDictionary<string, int> current,
        IEnumerable<string> playerIds)
    {
        return playerIds
            .Where(playerId => current.TryGetValue(playerId, out var count) && count > 0)
            .ToDictionary(
                playerId => playerId,
                playerId => current[playerId],
                StringComparer.Ordinal);
    }

    private static IReadOnlyDictionary<string, OfficialDecklist> PlayerDecklistsForSeats(
        IReadOnlyDictionary<string, OfficialDecklist> current,
        IEnumerable<string> playerIds)
    {
        var seatSet = playerIds.ToHashSet(StringComparer.Ordinal);
        return current
            .Where(entry => seatSet.Contains(entry.Key))
            .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
    }

    private PlayerSessionDto PlayerSessionFor(string playerId)
    {
        if (!reconnectTokens.TryGetValue(playerId, out var reconnectToken)
            || string.IsNullOrWhiteSpace(reconnectToken))
        {
            reconnectToken = NewReconnectToken();
            reconnectTokens[playerId] = reconnectToken;
        }

        return new PlayerSessionDto(playerId, seats[playerId], reconnectToken);
    }

    // A cold room verifies the persisted token before restoring the session.
    internal async ValueTask<PlayerSessionDto> RotateVerifiedReconnectTokenAsync(
        string playerId,
        CancellationToken cancellationToken)
    {
        PlayerSessionDto playerSession;
        lock (seatGate)
            playerSession = new(playerId, seats[playerId], NewReconnectToken());

        await PersistPlayerSessionAsync(playerSession, cancellationToken).ConfigureAwait(false);
        lock (seatGate)
            reconnectTokens[playerId] = playerSession.ReconnectToken;
        return playerSession;
    }

    private ValueTask PersistPlayerSessionAsync(
        PlayerSessionDto playerSession,
        CancellationToken cancellationToken)
    {
        return playerStore.SavePlayerSessionAsync(
            RoomId,
            playerSession.PlayerId,
            playerSession.Seat,
            ReconnectTokenHasher.Hash(playerSession.ReconnectToken),
            cancellationToken,
            openingSeed);
    }

    private static async ValueTask<OfficialCardCatalog> LoadOfficialCatalogAsync(CancellationToken cancellationToken)
    {
        if (officialCatalog is not null)
        {
            return officialCatalog;
        }

        await OfficialCatalogGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            officialCatalog ??= await OfficialCardCatalog.LoadRuntimeAsync(cancellationToken)
                .ConfigureAwait(false);
            return officialCatalog;
        }
        finally
        {
            OfficialCatalogGate.Release();
        }
    }

    private static bool HasOfficialDecklistsForAllSeats(MatchState state)
    {
        return state.Seats.Count == 2
            && state.Seats.Keys.All(playerId => state.PlayerDecklists.ContainsKey(playerId));
    }

    internal static bool OfficialDecklistsEqual(OfficialDecklist left, OfficialDecklist right)
    {
        return string.Equals(left.LegendCardNo, right.LegendCardNo, StringComparison.Ordinal)
            && string.Equals(left.ChampionCardNo, right.ChampionCardNo, StringComparison.Ordinal)
            && left.MainDeck.SequenceEqual(right.MainDeck, StringComparer.Ordinal)
            && left.RuneDeck.SequenceEqual(right.RuneDeck, StringComparer.Ordinal)
            && left.Battlefields.SequenceEqual(right.Battlefields, StringComparer.Ordinal)
            && (left.AdditionalLegendCardNos ?? []).SequenceEqual(right.AdditionalLegendCardNos ?? [], StringComparer.Ordinal);
    }

    private static OfficialOpeningBuildResult BuildOfficialOpeningState(
        MatchState readyState,
        OfficialCardCatalog catalog)
    {
        var seed = readyState.Seed;
        var rngCursor = readyState.RngCursor;
        var seatOrder = readyState.Seats
            .OrderBy(entry => entry.Value, StringComparer.Ordinal)
            .Select(entry => entry.Key)
            .ToArray();
        var firstPlayer = readyState.CityOpening?.FirstPlayerId ?? RoomMatchSeries.Current(readyState)?.FirstPlayerId;
        var turnOrder = firstPlayer is null ? RandomizeStable(seatOrder, seed, rngCursor, "TURN_ORDER")
            : new[] { firstPlayer }.Concat(seatOrder.Where(player => player != firstPlayer)).ToArray();
        if (firstPlayer is null && seatOrder.Length > 1)
        {
            rngCursor++;
        }

        var activePlayerId = turnOrder[0];
        var secondActionPlayerId = turnOrder.Count > 1 ? turnOrder[1] : null;
        var playerZones = new Dictionary<string, PlayerZones>(StringComparer.Ordinal);
        var cardObjects = new Dictionary<string, CardObjectState>(StringComparer.Ordinal);
        var objectLocations = new Dictionary<string, ObjectLocationState>(StringComparer.Ordinal);
        var events = new List<GameEvent>
        {
            new(
                "OFFICIAL_OPENING_STARTED",
                "正式 1v1 开局流程开始",
                new Dictionary<string, object?>
                {
                    ["activePlayerId"] = activePlayerId,
                    ["secondActionPlayerId"] = secondActionPlayerId,
                    ["openingHandCount"] = OfficialDeckValidator.OpeningHandCount
                })
        };

        var cardsByNo = catalog.Cards.ToDictionary(card => card.CardNo, StringComparer.Ordinal);
        if (readyState.SessionOptions?.DeckFormat == OfficialDeckFormat.Sealed)
            cardsByNo[SealedDeckRules.BlankBattlefieldCardNo] = SealedDeckRules.BlankBattlefield;
        var selectedBattlefields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var playerId in seatOrder)
        {
            var decklist = readyState.PlayerDecklists[playerId];
            var playerOpening = BuildOfficialPlayerOpening(
                playerId,
                decklist,
                cardsByNo,
                seed,
                rngCursor,
                readyState.CityOpening?.Battlefields?.GetValueOrDefault(playerId)
                    ?? ConstructedSeriesDecks.Selected(readyState, playerId)
                    ?? SealedSeriesDecks.ForcedBattlefield(readyState, playerId), CityOpeningRules.Enabled(readyState),
                ConstructedSeriesDecks.Enabled(readyState));
            rngCursor = playerOpening.RngCursor;
            selectedBattlefields[playerId] = playerOpening.SelectedBattlefieldCardNo;
            playerZones[playerId] = playerOpening.Zones;
            foreach (var (objectId, cardObject) in playerOpening.CardObjects)
            {
                cardObjects[objectId] = cardObject;
            }
            foreach (var (objectId, location) in playerOpening.ObjectLocations)
            {
                objectLocations[objectId] = location;
            }

            events.AddRange(playerOpening.Events);
        }

        var runePools = seatOrder.ToDictionary(playerId => playerId, _ => RunePool.Empty, StringComparer.Ordinal);
        var playerScores = seatOrder.ToDictionary(playerId => playerId, _ => 0, StringComparer.Ordinal);
        if (CityOpeningRules.Rule(readyState) == OpeningRules.S5CityMode3 && secondActionPlayerId is not null)
            playerScores[secondActionPlayerId] = 1;
        if (CityOpeningRules.Enabled(readyState))
        {
            var selectionEvents = events.Where(e => e.Kind == "OFFICIAL_BATTLEFIELD_SELECTED").ToArray();
            var handEvents = events.Where(e => e.Kind == "OPENING_HAND_DRAWN").ToArray();
            events = [events[0], new("S5_BATTLEFIELDS_REVEALED", ConstructedSeriesDecks.Enabled(readyState) ? "双方展示本局选定的战场" : "备牌更换结束，双方展示战场",
                new Dictionary<string, object?> { ["openingRule"] = CityOpeningRules.Rule(readyState) }), .. selectionEvents, .. handEvents];
        }
        else if (ConstructedSeriesDecks.Enabled(readyState))
        {
            // Both choices enter the same journal row, before either opening hand.
            var selectionEvents = events.Where(e => e.Kind == "OFFICIAL_BATTLEFIELD_SELECTED");
            var handEvents = events.Where(e => e.Kind == "OPENING_HAND_DRAWN");
            events = [events[0], .. selectionEvents, .. handEvents];
        }
        var playerExperience = seatOrder.ToDictionary(playerId => playerId, _ => 0, StringComparer.Ordinal);
        var nextState = readyState with
        {
            ActivePlayerId = activePlayerId,
            TurnPlayerId = activePlayerId,
            TurnNumber = 1,
            PlayerTurnsStarted = null,
            Status = MatchStatuses.InProgress,
            Phase = MatchPhases.Mulligan,
            TimingState = TimingStates.Mulligan,
            RunePools = runePools,
            PlayerZones = playerZones,
            ObjectLocations = objectLocations,
            PlayerScores = playerScores,
            PlayerExperience = playerExperience,
            PlayerCardsPlayedThisTurn = new Dictionary<string, int>(StringComparer.Ordinal),
            CardObjects = cardObjects,
            PriorityPlayerId = null,
            PassedPriorityPlayerIds = [],
            StackItems = [],
            FocusPlayerId = null,
            PassedFocusPlayerIds = [],
            WinnerPlayerId = null,
            DestroyedUnitOwnerIdsThisTurn = [],
            Seed = seed,
            RngCursor = rngCursor,
            UntilEndOfTurnEffects = [],
            ExtraTurnPlayerId = null,
            ExtraTurnTail = null,
            ResumeTurnPlayerId = null,
            MulliganCompletedPlayerIds = [],
            OpeningSecondActionPlayerId = secondActionPlayerId,
            OpeningRoleDrawPendingPlayerIds = seatOrder.Where(playerId =>
                string.IsNullOrEmpty(readyState.PlayerDecklists[playerId].LegendCardNo)
                || string.IsNullOrEmpty(readyState.PlayerDecklists[playerId].ChampionCardNo)).ToArray() is { Length: > 0 } pending
                    ? pending : null
        };

        nextState = ConstructedSeriesDecks.RecordOpening(nextState, selectedBattlefields);
        nextState = SealedSeriesDecks.RecordOpening(nextState, selectedBattlefields).InCommandOrder();
        // READY can be saved before either mulligan. Printed keywords must already agree with recovery (CN 831.3).
        return new OfficialOpeningBuildResult(CoreRuleEngine.RecomputeRuleDerivedKeywords(nextState), events);
    }

    private static OfficialPlayerOpeningBuildResult BuildOfficialPlayerOpening(
        string playerId,
        OfficialDecklist decklist,
        IReadOnlyDictionary<string, OfficialCard> cardsByNo,
        long seed,
        long rngCursor,
        string? forcedBattlefieldCardNo = null, bool cityOpening = false, bool constructedSeries = false)
    {
        var cardObjects = new Dictionary<string, CardObjectState>(StringComparer.Ordinal);
        var objectLocations = new Dictionary<string, ObjectLocationState>(StringComparer.Ordinal);
        var mainCardNos = decklist.MainDeck.ToList();
        var championIndex = mainCardNos.FindIndex(cardNo => string.Equals(cardNo, decklist.ChampionCardNo, StringComparison.Ordinal));
        if (championIndex >= 0)
        {
            mainCardNos.RemoveAt(championIndex);
        }

        string? AddRole(string cardNo, string zone)
        {
            if (string.IsNullOrEmpty(cardNo)) return null;
            var objectId = OfficialObjectId(playerId, zone, cardNo, 1);
            cardObjects[objectId] = OfficialCardObject(objectId, playerId, cardsByNo[cardNo]);
            objectLocations[objectId] = new ObjectLocationState(playerId, zone);
            return objectId;
        }
        var legendObjectId = AddRole(decklist.LegendCardNo, "LEGEND");
        var championObjectId = AddRole(decklist.ChampionCardNo, "CHAMPION");

        var mainObjectIds = new List<string>();
        for (var index = 0; index < mainCardNos.Count; index++)
        {
            var cardNo = mainCardNos[index];
            var objectId = OfficialObjectId(playerId, "MAIN", cardNo, index + 1);
            mainObjectIds.Add(objectId);
            cardObjects[objectId] = OfficialCardObject(objectId, playerId, cardsByNo[cardNo]);
        }

        var shuffledMain = RandomizeStable(mainObjectIds, seed, rngCursor, $"{playerId}:MAIN_DECK");
        if (mainObjectIds.Count > 1)
        {
            rngCursor++;
        }

        var hand = shuffledMain.Take(OfficialDeckValidator.OpeningHandCount).ToArray();
        var remainingMain = shuffledMain.Skip(hand.Length).ToArray();

        var runeObjectIds = new List<string>();
        for (var index = 0; index < decklist.RuneDeck.Count; index++)
        {
            var cardNo = decklist.RuneDeck[index];
            var objectId = OfficialObjectId(playerId, "RUNE", cardNo, index + 1);
            runeObjectIds.Add(objectId);
            cardObjects[objectId] = OfficialCardObject(objectId, playerId, cardsByNo[cardNo]);
        }

        var shuffledRunes = RandomizeStable(runeObjectIds, seed, rngCursor, $"{playerId}:RUNE_DECK");
        if (runeObjectIds.Count > 1)
        {
            rngCursor++;
        }

        var battlefieldCardNos = forcedBattlefieldCardNo is null
            ? RandomizeStable(decklist.Battlefields, seed, rngCursor, $"{playerId}:BATTLEFIELDS")
            : new[] { forcedBattlefieldCardNo };
        if (forcedBattlefieldCardNo is null && decklist.Battlefields.Count > 1)
        {
            rngCursor++;
        }

        var selectedBattlefieldCardNo = battlefieldCardNos[0];
        var battlefieldObjectId = OfficialObjectId(playerId, "BATTLEFIELD", selectedBattlefieldCardNo, 1);
        cardObjects[battlefieldObjectId] = OfficialCardObject(
            battlefieldObjectId,
            playerId,
            cardsByNo[selectedBattlefieldCardNo]);
        objectLocations[battlefieldObjectId] = new ObjectLocationState(
            playerId,
            "BATTLEFIELD",
            battlefieldObjectId);
        foreach (var objectId in remainingMain)
        {
            objectLocations[objectId] = new ObjectLocationState(playerId, "MAIN_DECK");
        }
        foreach (var objectId in hand)
        {
            objectLocations[objectId] = new ObjectLocationState(playerId, "HAND");
        }
        foreach (var objectId in shuffledRunes)
        {
            objectLocations[objectId] = new ObjectLocationState(playerId, "RUNE_DECK");
        }

        var zones = new PlayerZones(
            remainingMain,
            shuffledRunes,
            hand,
            [],
            [battlefieldObjectId],
            [],
            [],
            legendObjectId is null ? [] : [legendObjectId],
            championObjectId is null ? [] : [championObjectId]);

        var events = new List<GameEvent>
        {
            new(
                "OFFICIAL_BATTLEFIELD_SELECTED",
                constructedSeries ? $"{playerId} 展示本局选定的战场"
                    : cityOpening ? $"{playerId} 展示备牌更换前已随机选定的战场"
                    : forcedBattlefieldCardNo is not null ? $"{playerId} 沿用上一局的战场"
                    : decklist.Battlefields.Count == 1 ? $"{playerId} 选定 1 张战场进入本局"
                    : $"{playerId} 随机选择 1 张战场进入本局",
                new Dictionary<string, object?>
                {
                    ["playerId"] = playerId,
                    ["battlefieldObjectId"] = battlefieldObjectId,
                    ["removedBattlefieldCount"] = Math.Max(0, decklist.Battlefields.Count - 1)
                }),
            new(
                "OPENING_HAND_DRAWN",
                $"{playerId} 抽取起手牌",
                new Dictionary<string, object?>
                {
                    ["playerId"] = playerId,
                    ["drawCount"] = hand.Length
                })
        };

        return new OfficialPlayerOpeningBuildResult(zones, cardObjects, objectLocations, events, rngCursor, selectedBattlefieldCardNo);
    }

    private static CardObjectState OfficialCardObject(string objectId, string playerId, OfficialCard card)
        => PrintedCardFactory.Create(objectId, playerId, card);

    private static string OfficialObjectId(string playerId, string zone, string cardNo, int index)
    {
        var normalized = new string(cardNo
            .Select(ch => char.IsLetterOrDigit(ch) ? ch : '-')
            .ToArray())
            .Trim('-');
        return $"{playerId}-{zone}-{normalized}-{index:00}";
    }

    private static IReadOnlyList<T> RandomizeStable<T>(IReadOnlyList<T> values, long seed, long rngCursor, string scope)
        => DeterministicShuffle.Shuffle(values, seed, rngCursor, "opening-v1", scope);

    private static long CreatePrivateOpeningSeed()
    {
        long seed;
        do { seed = BinaryPrimitives.ReadInt64BigEndian(RandomNumberGenerator.GetBytes(sizeof(long))); }
        while (seed == 0);
        return seed;
    }
}
