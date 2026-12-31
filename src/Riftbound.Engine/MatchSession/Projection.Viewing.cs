using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial record ResolutionResult
{
    // selfPlayerId is the server-resolved participant, never a client-chosen seat.
    // Live spectators and public replays always leave it null.
    public static ViewingFrameDto BuildViewingFrame(MatchState room, IReadOnlyList<GameEvent> events,
        int gameNumber, long tick, bool useCompletedSeriesGame = false, string? selfPlayerId = null,
        MatchClockDto? clock = null)
    {
        if (selfPlayerId is not null && (selfPlayerId.Length == 0 || !room.Seats.ContainsKey(selfPlayerId)))
            throw new ArgumentException("Unknown viewing seat.", nameof(selfPlayerId));

        var board = room;
        if (useCompletedSeriesGame)
        {
            // Only the winning batch points at this archive. Later forfeits and
            // intermissions can still carry the previous game's last board.
            if (room.LastCompletedSeriesGame is not { } archive || archive.GameNumber != gameNumber
                || archive.State.Status != MatchStatuses.Finished || archive.State.RoomId != room.RoomId)
                throw new InvalidDataException("Missing completed game board.");
            board = archive.State;
        }
        var wins = room.SeriesState is { } series
            ? room.Seats.Keys.ToDictionary(player => player, player => series.Games.Count(game =>
                game.GameNumber <= gameNumber && game.Completed && game.WinnerPlayerId == player), StringComparer.Ordinal)
            : null;
        if (board.Status == MatchStatuses.Seating)
            return new(gameNumber, "betweenGames", wins, null, []);
        var phase = room.Status == MatchStatuses.Finished ? "matchEnded" : useCompletedSeriesGame ? "gameEnded" : "playing";
        var view = new ViewingBoard(CoreRuleEngine.VisibleRuleChoiceState(board, selfPlayerId), selfPlayerId ?? ProjectionViewers.Spectator);
        var snapshot = view.Snapshot(room, tick, clock);
        return new(gameNumber, phase, wins, snapshot, view.Events(events));
    }

    // Use the same set for object keys, zone lists, lanes, stack, combat and events.
    // Live inspection grants (including terminal disclosure) do not apply here.
    private sealed partial class ViewingBoard(MatchState state, string viewer)
    {
        private readonly HashSet<string> visible = new(StringComparer.Ordinal);
        private readonly BattleState battle = state.BattleState;

        public ViewingSnapshotDto Snapshot(MatchState room, long tick, MatchClockDto? clock)
        {
            var seats = SnapshotSeats(state).Select(entry => Seat(entry.Key, entry.Value)).ToArray();
            foreach (var item in state.StackItems)
                if (state.ObjectLocations.GetValueOrDefault(item.SourceObjectId)?.Zone == "STACK"
                    && state.CardObjects.GetValueOrDefault(item.SourceObjectId)?.IsFaceDown == false)
                    visible.Add(item.SourceObjectId);

            var fields = state.BattlefieldStates;
            var winningScore = EffectiveWinningScore(state);
            var outcomes = CoreRuleEngine.BuildConquestOutcomes(state, fields, winningScore);
            var battlefields = fields.Values.Select((field, index) =>
            {
                var publicOutcomes = outcomes[field.BattlefieldObjectId].ToDictionary(pair => pair.Key,
                    pair => new SnapshotConquestOutcomeDto(pair.Value.Kind,
                        pair.Value.SourceObjectIds?.Where(visible.Contains).ToArray()), StringComparer.Ordinal);
                return BuildTableBattlefieldSnapshotView(state, field, index, viewer, publicOutcomes, visible);
            }).ToArray();
            var table = new SnapshotTableDto("server-snapshot",
                viewer == ProjectionViewers.Spectator ? ProjectionViewers.SpectatorTableId : viewer,
                OfficialDeckValidator.RuneDeckCount, seats, battlefields);
            var laneObjects = seats.SelectMany(seat => seat.Zones.Battlefields.Select(id =>
                new { seat.PlayerId, ObjectId = id })).ToArray();
            var lanes = new Dictionary<string, object?> {
                ["battlefieldObjectIds"] = laneObjects, ["battlefieldCount"] = laneObjects.Length,
                ["battlefields"] = battlefields
            };
            return new(tick, state.TurnNumber, state.ActivePlayerId,
                seats.ToDictionary(seat => seat.PlayerId, seat => (object?)Player(seat), StringComparer.Ordinal),
                lanes, state.StackItems.Select(StackItem).ToArray(), Timing(winningScore), state.TimingState, table,
                room.SessionOptions?.DeckFormat == OfficialDeckFormat.Sealed ? MatchFormats.Sealed : MatchFormats.Constructed,
                room.SessionOptions?.MatchBestOf ?? 1, CityOpeningRules.Rule(room), clock);
        }

        private SnapshotTablePlayerDto Seat(string player, string seat)
        {
            var own = player == viewer;
            var zones = state.PlayerZones.GetValueOrDefault(player, PlayerZones.Empty);
            string[] Show(IReadOnlyList<string> ids) => ids.Where(id =>
            {
                if (!state.CardObjects.TryGetValue(id, out var card))
                    throw new InvalidDataException("Missing card in a viewing zone.");
                if (card.IsFaceDown && (viewer == ProjectionViewers.Spectator || card.ControllerId != viewer))
                    return false;
                if (!visible.Add(id)) throw new InvalidDataException("Duplicate card in viewing zones.");
                return true;
            }).ToArray();

            var hand = own ? Show(zones.Hand) : [];
            var home = Show(zones.Base);
            var runes = BaseRuneObjectIds(state, zones).Where(visible.Contains).ToArray();
            var field = Show(zones.Battlefields);
            return new(player, seat, own ? "self" : viewer == ProjectionViewers.Spectator ? "spectator" : "opponent", own,
                new(zones.MainDeck.Count, zones.RuneDeck.Count, hand, zones.Hand.Count - hand.Length,
                    home, home.Except(runes, StringComparer.Ordinal).ToArray(), runes, field, zones.Battlefields.Count - field.Length,
                    Show(zones.Graveyard), Show(zones.Banished), Show(zones.LegendZone), Show(zones.ChampionZone)));
        }

        private object Player(SnapshotTablePlayerDto seat)
        {
            var player = seat.PlayerId;
            var zones = seat.Zones;
            var objects = zones.Hand.Concat(zones.Base).Concat(zones.Battlefields).Concat(zones.Graveyard)
                .Concat(zones.Banished).Concat(zones.LegendZone).Concat(zones.ChampionZone)
                .ToDictionary(id => id, Card, StringComparer.Ordinal);
            return new
            {
                Id = player, Name = player, seat.Seat, HandSize = zones.Hand.Count + zones.HandHidden,
                Score = state.PlayerScores.GetValueOrDefault(player), Experience = state.PlayerExperience.GetValueOrDefault(player),
                CardsPlayedThisTurn = state.PlayerCardsPlayedThisTurn.GetValueOrDefault(player),
                RunePool = RunePoolView(state.RunePools.GetValueOrDefault(player, RunePool.Empty)),
                Zones = zones, Objects = objects
            };
        }

        private object Card(string id)
        {
            var card = state.CardObjects[id];
            var location = ResolveObjectLocation(state, id);
            return new
            {
                ObjectId = id, card.CardNo, card.OwnerId, card.ControllerId, card.IsExhausted, card.IsFaceDown,
                card.IsAttacking, card.IsDefending, card.Damage, card.Power, card.ManaCost,
                BasePower = ResolveBasePower(card), EffectivePower = SnapshotEffectivePower(state, card, location),
                CombatDamage = SnapshotCombatDamage(state, battle, card),
                card.IsEmpowered, card.EmpowermentCount, BoonCount = BoonRules.Count(card),
                CannotTakeDamage = DamageImmunityRules.CannotTakeDamage(state, card),
                UntilEndOfTurnEffects = location?.Zone is "BASE" or "BATTLEFIELD" && FieldObjectTypeRules.IsVisibleUnit(card)
                    ? card.UntilEndOfTurnEffects.Where(IsPublicDamageEffect).ToArray() : [],
                Tags = card.Tags.Where(tag => tag is CardObjectTags.UnitCard or CardObjectTags.LegendCard
                    or CardObjectTags.EquipmentCard or CardObjectTags.RuneCard or CardObjectTags.SpellCard
                    or CardObjectTags.Standby or CardObjectTags.Ephemeral)
                    // A stun is shown via the tag, not as a damage replacement.
                    .Concat(IsStunnedForBattle(card) ? ["眩晕"] : []).ToArray(),
                AttachedToObjectId = VisibleId(card.AttachedToObjectId),
                Location = location is null ? null : BuildObjectLocationSnapshotView(location, card, true)
            };
        }

        private static bool IsPublicDamageEffect(string effect)
        {
            // Only ordinals and numeric prevention budgets are public. Other markers can embed source IDs.
            var parts = effect.Split(':');
            if (parts[0] is TemporaryReplacementApplications.NextPreventionId or TemporaryReplacementApplications.DoubleId)
                return parts.Length == 1 || parts.Length == 2 && Numeric(parts[1]);
            return parts.Length == 5 && effect.StartsWith(TemporaryUnitEffectRules.DamagePreventionPrefix, StringComparison.Ordinal)
                && parts.Skip(1).All(Numeric);

            static bool Numeric(string value) => value.Length > 0 && value.All(char.IsAsciiDigit);
        }

        private string? VisibleId(string? id) => id is not null && visible.Contains(id) ? id : null;

        private object StackItem(StackItemState item, int index)
        {
            // The authoritative stack ID may embed a private source or payment ID.
            // 回放帧只允许引用该帧已收录的对象，不沿用实时查看权限。
            var source = VisibleId(SkillSourceForViewer(state, item, viewer).ObjectId);
            return new
            {
                StackItemId = $"slot-{index}", item.ControllerId,
                SourceObjectId = source ?? "HIDDEN", SourceVisibility = source is null ? "HIDDEN" : "VISIBLE",
                CardNo = source is null ? null : state.CardObjects[source].CardNo,
                TargetObjectIds = item.TargetObjectIds.Where(visible.Contains).ToArray()
            };
        }

        private Dictionary<string, object?> Timing(int winningScore)
        {
            var duel = state.SpellDuelState;
            return WithPublicChoices(state, new()
            {
                ["phase"] = state.Phase, ["turnStartStep"] = state.TurnStartStep, ["timingState"] = state.TimingState,
                ["turnPlayerId"] = state.TurnPlayerId, ["winnerPlayerId"] = state.WinnerPlayerId,
                ["priorityPlayerId"] = state.PendingRuleChoice is null ? state.PriorityPlayerId : null,
                ["focusPlayerId"] = state.PendingRuleChoice is null ? state.FocusPlayerId : null,
                ["winningScore"] = winningScore, ["roomStatus"] = state.Status,
                ["turnWindow"] = BuildTurnWindowSnapshotView(state.TurnWindow),
                ["resolvingSpell"] = ResolvingSpellView(state, viewingFrame: true),
                ["spellDuel"] = new { duel.IsActive, duel.IsClosed, BattlefieldObjectId = VisibleId(duel.BattlefieldObjectId) },
                ["battle"] = new
                {
                    battle.IsActive, BattlefieldObjectId = VisibleId(battle.BattlefieldObjectId),
                    AttackerObjectIds = battle.AttackerObjectIds.Where(visible.Contains).ToArray(),
                    DefenderObjectIds = battle.DefenderObjectIds.Where(visible.Contains).ToArray()
                }
            });
        }
    }
}
