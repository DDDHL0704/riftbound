using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;
public sealed partial record ResolutionResult
{

    private static Dictionary<string, object?> BuildTurnWindowSnapshotView(TurnWindowState window)
    {
        return new Dictionary<string, object?>
        {
            ["state"] = window.State,
            ["isSpellDuel"] = window.IsSpellDuel,
            ["isClosed"] = window.IsClosed,
            ["hasStack"] = window.HasStack,
            ["actingPlayerId"] = window.ActingPlayerId
        };
    }

    private static Dictionary<string, object?> BuildSpellDuelSnapshotView(SpellDuelState spellDuel)
    {
        return new Dictionary<string, object?>
        {
            ["isActive"] = spellDuel.IsActive,
            ["isClosed"] = spellDuel.IsClosed,
            ["spellDuelId"] = spellDuel.SpellDuelId,
            ["battlefieldObjectId"] = spellDuel.BattlefieldObjectId,
            ["focusPlayerId"] = spellDuel.FocusPlayerId,
            ["passedFocusPlayerIds"] = spellDuel.PassedFocusPlayerIds,
            ["stackItemIds"] = spellDuel.StackItemIds,
            ["stackControllerIds"] = spellDuel.StackControllerIds
        };
    }

    private static Dictionary<string, object?> BuildBattleSnapshotView(
        MatchState state,
        BattleState battle,
        string viewerPlayerId)
    {
        return new Dictionary<string, object?>
        {
            ["isActive"] = battle.IsActive,
            ["battleId"] = battle.BattleId,
            ["battlefieldObjectId"] = battle.BattlefieldObjectId,
            ["attackerObjectIds"] = VisibleObjectIdsForViewer(state, battle.AttackerObjectIds, viewerPlayerId),
            ["defenderObjectIds"] = VisibleObjectIdsForViewer(state, battle.DefenderObjectIds, viewerPlayerId),
            ["participantControllerIds"] = battle.ParticipantControllerIds,
            ["damageAssignment"] = BuildBattleDamageAssignmentSnapshotView(state, battle, viewerPlayerId)
        };
    }

    private static Dictionary<string, object?> BuildBattleDamageAssignmentSnapshotView(
        MatchState state,
        BattleState battle,
        string viewerPlayerId)
    {
        if (!HasPendingBattleDamageAssignment(state))
        {
            return new Dictionary<string, object?>
            {
                ["isPending"] = false
            };
        }

        return new Dictionary<string, object?>
        {
            ["isPending"] = true,
            ["phase"] = "DAMAGE_ASSIGNMENT",
            ["battleId"] = battle.BattleId,
            ["battlefieldId"] = battle.BattlefieldObjectId,
            ["assigningPlayerId"] = BattleDamageAssigningPlayerId(state),
            ["damagePool"] = BuildVisibleObjectIntMapSnapshotView(state, BattleDamagePoolFor(state, battle), viewerPlayerId),
            ["legalTargets"] = BuildVisibleBattleDamageLegalTargetsSnapshotView(state, battle, viewerPlayerId),
            ["existingDamage"] = BuildVisibleObjectIntMapSnapshotView(state, BattleExistingDamageFor(state, battle), viewerPlayerId),
            ["lethalDamageThreshold"] = BuildVisibleObjectIntMapSnapshotView(state, BattleLethalDamageThresholdFor(state, battle), viewerPlayerId),
            ["requiredAssignments"] = BuildVisibleBattleRequiredAssignmentsSnapshotView(state, battle, viewerPlayerId)
        };
    }

    private static IReadOnlyDictionary<string, int> BuildVisibleObjectIntMapSnapshotView(
        MatchState state,
        IReadOnlyDictionary<string, int> valuesByObjectId,
        string viewerPlayerId)
    {
        var view = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (objectId, value) in valuesByObjectId)
        {
            view[VisibleObjectIdForViewer(state, objectId, viewerPlayerId)] = value;
        }

        return view;
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> BuildVisibleBattleDamageLegalTargetsSnapshotView(
        MatchState state,
        BattleState battle,
        string viewerPlayerId)
    {
        var view = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (sourceObjectId, targetObjectIds) in BattleDamageLegalTargetsFor(state, battle))
        {
            var visibleSourceObjectId = VisibleObjectIdForViewer(state, sourceObjectId, viewerPlayerId);
            if (!view.TryGetValue(visibleSourceObjectId, out var visibleTargetObjectIds))
            {
                visibleTargetObjectIds = [];
                view[visibleSourceObjectId] = visibleTargetObjectIds;
            }

            visibleTargetObjectIds.AddRange(VisibleObjectIdsForViewer(state, targetObjectIds, viewerPlayerId));
        }

        return view.ToDictionary(
            entry => entry.Key,
            entry => (IReadOnlyList<string>)entry.Value.Distinct(StringComparer.Ordinal).ToArray(),
            StringComparer.Ordinal);
    }

    private static IReadOnlyList<IReadOnlyDictionary<string, object?>> BuildVisibleBattleRequiredAssignmentsSnapshotView(
        MatchState state,
        BattleState battle,
        string viewerPlayerId)
    {
        return BattleRequiredAssignmentsFor(state, battle)
            .Select(assignment =>
            {
                var view = new Dictionary<string, object?>(assignment, StringComparer.Ordinal);
                if (view.TryGetValue("sourceObjectId", out var sourceObjectId)
                    && sourceObjectId is string sourceObjectIdValue)
                {
                    view["sourceObjectId"] = VisibleObjectIdForViewer(state, sourceObjectIdValue, viewerPlayerId);
                }

                if (view.TryGetValue("legalTargetObjectIds", out var legalTargetObjectIds)
                    && legalTargetObjectIds is IReadOnlyList<string> targetObjectIds)
                {
                    view["legalTargetObjectIds"] = VisibleObjectIdsForViewer(state, targetObjectIds, viewerPlayerId);
                }

                return (IReadOnlyDictionary<string, object?>)view;
            })
            .ToArray();
    }

    private static Dictionary<string, object?> BuildBattlefieldTaskSnapshotView(
        MatchState state,
        BattlefieldTaskState task,
        string viewerPlayerId)
    {
        var view = new Dictionary<string, object?>
        {
            ["taskId"] = VisibleMetadataIdForViewer(state, task.TaskId, viewerPlayerId),
            ["kind"] = task.Kind,
            ["status"] = task.Status,
            ["reason"] = task.Reason,
            ["battlefieldObjectId"] = task.BattlefieldObjectId,
            ["participantControllerIds"] = task.ParticipantControllerIds,
            ["participantObjectIds"] = VisibleObjectIdsForViewer(state, task.ParticipantObjectIds, viewerPlayerId),
            ["actingPlayerId"] = task.ActingPlayerId,
            ["stackItemIds"] = task.StackItemIds
        };
        if (string.Equals(task.Kind, "START_SPELL_DUEL", StringComparison.Ordinal))
        {
            view["spellDuelId"] = BattleLifecycleIds.SpellDuelIdForBattlefield(task.BattlefieldObjectId);
        }
        else if (string.Equals(task.Kind, "START_BATTLE", StringComparison.Ordinal))
        {
            view["battleId"] = BattleLifecycleIds.BattleIdForBattlefield(task.BattlefieldObjectId);
        }

        return view;
    }

    // 历史绑定只证明当时参与过征服，不能授权查看同一张牌现在的手牌或牌库编号。
    internal static BattlefieldResolutionState VisibleBattlefieldResolution(
        MatchState state, BattlefieldResolutionState resolution, string viewer)
        => resolution with {
            SourceObjectId = resolution.SourceObjectId is { } source
                ? VisiblePublicSkillSourceObjectIdForViewer(state, source, viewer) : null,
            ParticipantObjectIds = resolution.ParticipantObjectIds.Select(id =>
                VisiblePublicSkillSourceObjectIdForViewer(state, id, viewer)).ToArray()
        };

    private static Dictionary<string, object?> BuildBattlefieldResolutionSnapshotView(
        MatchState state,
        BattlefieldResolutionState resolution,
        string viewerPlayerId)
    {
        resolution = VisibleBattlefieldResolution(state, resolution, viewerPlayerId);
        return new Dictionary<string, object?>
        {
            ["resolutionId"] = VisibleMetadataIdForViewer(state, resolution.ResolutionId, viewerPlayerId),
            ["tick"] = resolution.Tick,
            ["kind"] = resolution.Kind,
            ["reason"] = resolution.Reason,
            ["battlefieldObjectId"] = resolution.BattlefieldObjectId,
            ["playerId"] = resolution.PlayerId,
            ["previousControllerId"] = resolution.PreviousControllerId,
            ["controllerId"] = resolution.ControllerId,
            ["sourceObjectId"] = resolution.SourceObjectId ?? string.Empty,
            ["participantObjectIds"] = resolution.ParticipantObjectIds,
            ["relatedEventKinds"] = resolution.RelatedEventKinds
        };
    }

    internal static BattleResolutionState VisibleBattleResolution(
        MatchState state, BattleResolutionState resolution, string viewer)
    {
        // CN 108.7.c, 128.2: the public binding proves participation, not permission to track a card back into a hand.
        string Visible(string id) => VisiblePublicSkillSourceObjectIdForViewer(state, id, viewer);
        var attackers = resolution.AttackerObjectIds.Select(Visible).ToArray();
        var resolutionId = resolution.ResolutionId;
        // Only the last slot in battle-result:<tick>:<kind>:<field>:<attacker> identifies a unit.
        if (resolution.AttackerObjectIds.FirstOrDefault() is { } first && attackers[0] == "HIDDEN"
            && resolutionId.EndsWith(":" + first, StringComparison.Ordinal))
            resolutionId = resolutionId[..^first.Length] + "HIDDEN";
        return resolution with
        {
            ResolutionId = resolutionId,
            AttackerObjectIds = attackers,
            DefenderObjectIds = resolution.DefenderObjectIds.Select(Visible).ToArray(),
            SurvivingAttackerObjectIds = resolution.SurvivingAttackerObjectIds.Select(Visible).ToArray(),
            SurvivingDefenderObjectIds = resolution.SurvivingDefenderObjectIds.Select(Visible).ToArray(),
            DestroyedObjectIds = resolution.DestroyedObjectIds.Select(Visible).ToArray(),
            PublicObjectBindings = resolution.PublicObjectBindings?.Select(b => b with { ObjectId = Visible(b.ObjectId) }).ToArray()
        };
    }

    private static Dictionary<string, object?> BuildBattleResolutionSnapshotView(
        MatchState state,
        BattleResolutionState resolution,
        string viewerPlayerId)
    {
        resolution = VisibleBattleResolution(state, resolution, viewerPlayerId);
        return new Dictionary<string, object?>
        {
            ["resolutionId"] = resolution.ResolutionId,
            ["tick"] = resolution.Tick,
            ["kind"] = resolution.Kind,
            ["reason"] = resolution.Reason,
            ["battlefieldId"] = resolution.BattlefieldId,
            ["attackingPlayerId"] = resolution.AttackingPlayerId,
            ["defendingPlayerId"] = resolution.DefendingPlayerId,
            ["winnerPlayerId"] = resolution.WinnerPlayerId,
            ["attackerObjectIds"] = resolution.AttackerObjectIds,
            ["defenderObjectIds"] = resolution.DefenderObjectIds,
            ["survivingAttackerObjectIds"] = resolution.SurvivingAttackerObjectIds,
            ["survivingDefenderObjectIds"] = resolution.SurvivingDefenderObjectIds,
            ["destroyedObjectIds"] = resolution.DestroyedObjectIds,
            ["relatedEventKinds"] = resolution.RelatedEventKinds
        };
    }

    private static Dictionary<string, object?> BuildPendingTaskQueueSnapshotView(
        MatchState state,
        PendingTaskQueueState queue,
        string viewerPlayerId)
    {
        var activeTask = queue.Tasks.FirstOrDefault(task => string.Equals(task.TaskId, queue.ActiveTaskId, StringComparison.Ordinal));
        return new Dictionary<string, object?>
        {
            ["hasTasks"] = queue.HasTasks,
            ["isBlocking"] = queue.IsBlocking,
            ["phase"] = queue.Phase,
            ["activeTaskId"] = activeTask is null
                ? VisibleMetadataIdForViewer(state, queue.ActiveTaskId, viewerPlayerId)
                : VisibleCleanupTaskId(state, activeTask, viewerPlayerId),
            ["tasks"] = queue.Tasks.Select(task => BuildCleanupTaskSnapshotView(state, task, viewerPlayerId)).ToArray(),
            ["metadata"] = new Dictionary<string, object?>
            {
                ["taskCount"] = queue.Tasks.Count,
                ["stateBasedTaskKinds"] = queue.Tasks
                    .Where(task => IsSnapshotStateBasedCleanupTask(task.Kind))
                    .Select(task => task.Kind)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(kind => kind, StringComparer.Ordinal)
                    .ToArray()
            }
        };
    }

    private static bool IsSnapshotStateBasedCleanupTask(string kind)
    {
        return string.Equals(kind, "DESTROY_LETHAL_UNIT", StringComparison.Ordinal)
            || string.Equals(kind, "DESTROY_ZERO_POWER_UNIT", StringComparison.Ordinal)
            || string.Equals(kind, "REMOVE_ILLEGAL_STANDBY", StringComparison.Ordinal)
            || string.Equals(kind, "RECALL_UNATTACHED_EQUIPMENT", StringComparison.Ordinal);
    }

    private static bool ShouldHideCleanupTaskObjectId(
        MatchState state,
        CleanupTaskState task,
        string viewerPlayerId)
    {
        return string.Equals(task.Kind, "REMOVE_ILLEGAL_STANDBY", StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(task.ObjectId)
            && IsHiddenBattlefieldStandbyForViewer(state, task.ObjectId, viewerPlayerId);
    }

    private static string? VisibleCleanupTaskId(
        MatchState state,
        CleanupTaskState task,
        string viewerPlayerId)
    {
        if (!ShouldHideCleanupTaskObjectId(state, task, viewerPlayerId))
        {
            return VisibleMetadataIdForViewer(state, task.TaskId, viewerPlayerId);
        }

        var ordinal = HiddenStandbyOrdinal(state, task.ObjectId!, task.BattlefieldObjectId, viewerPlayerId);
        return $"cleanup:illegal-standby:{task.BattlefieldObjectId}:hidden-standby-{ordinal}";
    }

    private static int HiddenStandbyOrdinal(
        MatchState state,
        string objectId,
        string? battlefieldObjectId,
        string viewerPlayerId)
    {
        if (string.IsNullOrWhiteSpace(battlefieldObjectId)
            || !state.BattlefieldStates.TryGetValue(battlefieldObjectId, out var battlefield))
        {
            return 1;
        }

        var hiddenIds = battlefield.StandbyObjectIds
            .Where(candidate => IsHiddenBattlefieldStandbyForViewer(state, candidate, viewerPlayerId))
            .OrderBy(candidate => candidate, StringComparer.Ordinal)
            .ToArray();
        var index = Array.IndexOf(hiddenIds, objectId);
        return index < 0 ? 1 : index + 1;
    }

    private static Dictionary<string, object?> BuildCleanupTaskSnapshotView(
        MatchState state,
        CleanupTaskState task,
        string viewerPlayerId)
    {
        var hidesObjectId = ShouldHideCleanupTaskObjectId(state, task, viewerPlayerId);
        var view = new Dictionary<string, object?>
        {
            ["taskId"] = VisibleCleanupTaskId(state, task, viewerPlayerId),
            ["kind"] = task.Kind,
            ["reason"] = task.Reason,
            ["playerId"] = task.PlayerId,
            ["battlefieldObjectId"] = task.BattlefieldObjectId
        };
        if (hidesObjectId)
        {
            view["hiddenObject"] = true;
            view["hiddenObjectKind"] = "BATTLEFIELD_STANDBY";
        }
        else
        {
            view["objectId"] = task.ObjectId;
        }

        return view;
    }

    private static Dictionary<string, object?> BuildPlayerSnapshotView(
        MatchState state,
        HashSet<string> readyPlayers,
        string viewerPlayerId,
        string subjectPlayerId)
    {
        var zones = state.PlayerZones.TryGetValue(subjectPlayerId, out var playerZones)
            ? playerZones
            : PlayerZones.Empty;
        var ownView = string.Equals(viewerPlayerId, subjectPlayerId, StringComparison.Ordinal);

        return new Dictionary<string, object?>
        {
            ["id"] = subjectPlayerId,
            ["name"] = subjectPlayerId,
            ["seat"] = state.Seats[subjectPlayerId],
            ["ready"] = readyPlayers.Contains(subjectPlayerId),
            ["handSize"] = zones.Hand.Count,
            ["score"] = state.PlayerScores.TryGetValue(subjectPlayerId, out var score) ? score : 0,
            ["experience"] = state.PlayerExperience.TryGetValue(subjectPlayerId, out var experience) ? experience : 0,
            ["cardsPlayedThisTurn"] = state.PlayerCardsPlayedThisTurn.TryGetValue(subjectPlayerId, out var cardsPlayedThisTurn)
                ? cardsPlayedThisTurn
                : 0,
            ["deckSubmitted"] = state.PlayerDecklists.ContainsKey(subjectPlayerId),
            ["mulliganCompleted"] = state.MulliganCompletedPlayerIds.Contains(subjectPlayerId, StringComparer.Ordinal),
            ["runePool"] = RunePoolView(state.RunePools.GetValueOrDefault(subjectPlayerId, RunePool.Empty)),
            ["zones"] = BuildZoneSnapshotView(state, zones, ownView, viewerPlayerId),
            ["objects"] = BuildObjectSnapshotView(state, VisibleObjectIds(state, zones, ownView, viewerPlayerId), viewerPlayerId)
        };
    }

    private static Dictionary<string, object?> RunePoolView(RunePool pool)
    {
        var view = new Dictionary<string, object?> { ["mana"] = pool.Mana, ["power"] = pool.TotalPower,
            ["untypedPower"] = pool.Power, ["powerByTrait"] = pool.PowerByTrait };
        if (pool.SpellOnlyMana != 0) view["spellOnlyMana"] = pool.SpellOnlyMana;
        if (pool.DuelOnlyMana != 0) view["duelOnlyMana"] = pool.DuelOnlyMana;
        if (pool.UnitPlayOrUnitAbilityOnlyMana != 0) view["unitPlayOrUnitAbilityOnlyMana"] = pool.UnitPlayOrUnitAbilityOnlyMana;
        if (pool.SpellOnlyPower != 0) view["spellOnlyPower"] = pool.SpellOnlyPower;
        if (pool.EquipmentOnlyPower != 0) view["equipmentOnlyPower"] = pool.EquipmentOnlyPower;
        if (pool.UnitOrEquipmentPlayOnlyPower != 0) view["unitOrEquipmentPlayOnlyPower"] = pool.UnitOrEquipmentPlayOnlyPower;
        return view;
    }

    private static Dictionary<string, object?> BuildZoneSnapshotView(
        MatchState state,
        PlayerZones zones,
        bool ownView,
        string viewerPlayerId)
    {
        var visibleBattlefields = zones.Battlefields
                .Where(objectId => !IsHiddenBattlefieldStandbyForViewer(state, objectId, viewerPlayerId))
                .ToArray();
        var hiddenBattlefieldStandbyCount = zones.Battlefields.Count(objectId =>
            IsHiddenBattlefieldStandbyForViewer(state, objectId, viewerPlayerId));
        var baseRunes = BaseRuneObjectIds(state, zones);
        var baseRuneSet = baseRunes.ToHashSet(StringComparer.Ordinal);
        var baseCards = zones.Base
            .Where(objectId => !baseRuneSet.Contains(objectId))
            .ToArray();

        return new Dictionary<string, object?>
        {
            ["mainDeckCount"] = zones.MainDeck.Count,
            ["runeDeckCount"] = zones.RuneDeck.Count,
            ["hand"] = ownView ? zones.Hand : zones.Hand.Where(id => CoreRuleEngine.IsPubliclyRevealedHandCard(state, id)).Order(StringComparer.Ordinal).ToArray(),
            ["handHidden"] = ownView ? 0 : zones.Hand.Count(id => !CoreRuleEngine.IsPubliclyRevealedHandCard(state, id)),
            ["base"] = zones.Base,
            ["baseCards"] = baseCards,
            ["baseRunes"] = baseRunes,
            ["battlefields"] = visibleBattlefields,
            ["battlefieldHiddenStandbyCount"] = hiddenBattlefieldStandbyCount,
            ["graveyard"] = zones.Graveyard,
            ["banished"] = zones.Banished,
            ["legendZone"] = zones.LegendZone,
            ["championZone"] = zones.ChampionZone
        };
    }

    private static IReadOnlyList<string> BaseRuneObjectIds(MatchState state, PlayerZones zones)
    {
        return zones.Base
            .Where(objectId =>
                state.CardObjects.TryGetValue(objectId, out var cardObject)
                && cardObject.Tags.Contains(CardObjectTags.RuneCard, StringComparer.Ordinal))
            .ToArray();
    }

    private static Dictionary<string, object?> BuildLaneSnapshotView(MatchState state, string viewerPlayerId)
    {
        var battlefieldObjectIds = state.PlayerZones
            .OrderBy(entry => state.Seats.TryGetValue(entry.Key, out var seat) ? seat : entry.Key, StringComparer.Ordinal)
            .SelectMany(entry => entry.Value.Battlefields
                .Where(objectId => !IsHiddenBattlefieldStandbyForViewer(state, objectId, viewerPlayerId))
                .Select(objectId => new Dictionary<string, object?>
                {
                    ["playerId"] = entry.Key,
                    ["objectId"] = objectId
                }))
            .ToArray();

        return new Dictionary<string, object?>
        {
            ["battlefieldObjectIds"] = battlefieldObjectIds,
            ["battlefieldCount"] = battlefieldObjectIds.Length,
            ["battlefields"] = BuildBattlefieldStateSnapshotView(state, viewerPlayerId)
        };
    }

    private static IReadOnlyList<Dictionary<string, object?>> BuildBattlefieldStateSnapshotView(
        MatchState state,
        string viewerPlayerId)
    {
        return state.BattlefieldStates.Values
            .Select(entry => BuildSingleBattlefieldStateSnapshotView(state, entry, viewerPlayerId))
            .ToArray();
    }

    private static Dictionary<string, object?> BuildSingleBattlefieldStateSnapshotView(
        MatchState state,
        BattlefieldState battlefield,
        string viewerPlayerId)
    {
        var pendingTaskKinds = state.PendingCleanupTasks
            .Where(task => string.Equals(task.BattlefieldObjectId, battlefield.BattlefieldObjectId, StringComparison.Ordinal))
            .Select(task => task.Kind)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(kind => kind, StringComparer.Ordinal)
            .ToArray();
        var visibleStandbyObjectIds = battlefield.StandbyObjectIds
            .Where(objectId => !IsHiddenBattlefieldStandbyForViewer(state, objectId, viewerPlayerId))
            .ToArray();
        var standbySlots = battlefield.StandbyObjectIds
            .Select((objectId, index) => BuildStandbySlotSnapshotView(state, battlefield, objectId, index, viewerPlayerId))
            .ToArray();
        var unitsBySide = battlefield.OccupantObjectIds
            .Where(objectId => state.CardObjects.ContainsKey(objectId))
            .GroupBy(
                objectId => EffectiveFieldControllerId(state, objectId, state.CardObjects[objectId]),
                StringComparer.Ordinal)
            .Where(group => !string.IsNullOrWhiteSpace(group.Key))
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<string>)VisibleObjectIdsForViewer(
                    state,
                    group.OrderBy(objectId => objectId, StringComparer.Ordinal),
                    viewerPlayerId),
                StringComparer.Ordinal);
        var scoredByPlayerIds = BattlefieldScoredThisTurnByPlayers(state, battlefield.BattlefieldObjectId);

        return new Dictionary<string, object?>
        {
            ["battlefieldObjectId"] = battlefield.BattlefieldObjectId,
            ["zonePlayerId"] = battlefield.ZonePlayerId,
            ["cardNo"] = battlefield.CardNo,
            ["controllerId"] = battlefield.ControllerId,
            ["status"] = battlefield.Status,
            ["contested"] = battlefield.Contested,
            ["occupantObjectIds"] = VisibleObjectIdsForViewer(state, battlefield.OccupantObjectIds, viewerPlayerId),
            ["occupantControllerIds"] = battlefield.OccupantControllerIds,
            ["unitsBySide"] = unitsBySide,
            ["standbyObjectIds"] = visibleStandbyObjectIds,
            ["standbySlots"] = standbySlots,
            ["standbySlotCount"] = battlefield.StandbyObjectIds.Count,
            ["faceDownStandbyCount"] = battlefield.FaceDownStandbyCount,
            ["hiddenStandbyCount"] = battlefield.StandbyObjectIds.Count - visibleStandbyObjectIds.Length,
            ["scoredThisTurn"] = scoredByPlayerIds.Count > 0,
            ["scoredThisTurnPlayerIds"] = scoredByPlayerIds,
            ["pendingTaskKinds"] = pendingTaskKinds
        };
    }

    private static bool IsBattlefieldCardSnapshotObject(MatchState state, string objectId)
    {
        return state.CardObjects.TryGetValue(objectId, out var cardObject)
            && cardObject.Tags.Contains(P6TokenFactoryCatalog.BattlefieldCardTag, StringComparer.Ordinal);
    }

    private static Dictionary<string, object?> BuildStandbySlotSnapshotView(
        MatchState state,
        BattlefieldState battlefield,
        string objectId,
        int index,
        string viewerPlayerId)
    {
        state.CardObjects.TryGetValue(objectId, out var cardObject);
        state.ObjectLocations.TryGetValue(objectId, out var location);
        var visible = !IsHiddenBattlefieldStandbyForViewer(state, objectId, viewerPlayerId);
        var controllerId = cardObject is null
            ? location?.PlayerId
            : EffectiveFieldControllerId(state, objectId, cardObject);
        var view = new Dictionary<string, object?>
        {
            ["slotId"] = $"{battlefield.BattlefieldObjectId}:standby:{index + 1}",
            ["battlefieldObjectId"] = battlefield.BattlefieldObjectId,
            ["sidePlayerId"] = location?.PlayerId ?? controllerId,
            ["controllerId"] = controllerId,
            ["visible"] = visible,
            ["state"] = visible ? "VISIBLE" : "HIDDEN",
            ["isFaceDown"] = cardObject?.IsFaceDown ?? false
        };
        if (visible)
        {
            view["objectId"] = objectId;
        }

        return view;
    }

    private static IReadOnlyList<string> BattlefieldScoredThisTurnByPlayers(MatchState state, string battlefieldObjectId)
    {
        return state.UntilEndOfTurnEffects
            .Select(effectId => TryParseBattlefieldScoreGainedMarker(effectId, out var markerBattlefieldObjectId, out var playerId)
                && string.Equals(markerBattlefieldObjectId, battlefieldObjectId, StringComparison.Ordinal)
                    ? playerId
                    : null)
            .Where(playerId => !string.IsNullOrWhiteSpace(playerId))
            .Cast<string>()
            .Distinct(StringComparer.Ordinal)
            .OrderBy(playerId => playerId, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool TryParseBattlefieldScoreGainedMarker(
        string effectId,
        out string battlefieldObjectId,
        out string playerId)
    {
        battlefieldObjectId = string.Empty;
        playerId = string.Empty;
        if (!effectId.StartsWith(BattlefieldTaskMarkers.ScoreGainedThisTurnPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var marker = effectId[BattlefieldTaskMarkers.ScoreGainedThisTurnPrefix.Length..];
        var separator = marker.LastIndexOf(':');
        if (separator <= 0 || separator == marker.Length - 1)
        {
            return false;
        }

        battlefieldObjectId = marker[..separator];
        playerId = marker[(separator + 1)..];
        return !string.IsNullOrWhiteSpace(battlefieldObjectId)
            && !string.IsNullOrWhiteSpace(playerId);
    }

    private static bool IsHiddenBattlefieldStandbyForViewer(
        MatchState state,
        string objectId,
        string viewerPlayerId)
    {
        if (!state.CardObjects.TryGetValue(objectId, out var cardObject)
            || !cardObject.IsFaceDown
            || !state.ObjectLocations.TryGetValue(objectId, out var location)
            || !string.Equals(location.Zone, "BATTLEFIELD", StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(location.BattlefieldObjectId))
        {
            return false;
        }

        if (CoreRuleEngine.CanInspectFaceDown(state, objectId, viewerPlayerId))
        {
            return false;
        }

        return true;
    }

    // A public captured skill must not disclose a source's later deck object,
    // including to its owner. An active observation/reveal retains its normal
    // viewer-specific permission; no deck position is inferred from the skill.
    internal static string VisiblePublicSkillSourceObjectIdForViewer(MatchState state, string objectId, string viewer)
        => state.PlayerZones.Values.Any(zones => zones.MainDeck.Contains(objectId, StringComparer.Ordinal)
                || zones.RuneDeck.Contains(objectId, StringComparer.Ordinal))
            && !CoreRuleEngine.CanViewObservedDeckCard(state, objectId, viewer)
            && !CoreRuleEngine.IsPubliclyRevealedDeckCard(state, objectId)
            ? "HIDDEN" : VisibleObjectIdForViewer(state, objectId, viewer);

    internal static string VisibleObjectIdForViewer(
        MatchState state,
        string? objectId,
        string viewerPlayerId)
    {
        if (string.IsNullOrWhiteSpace(objectId))
        {
            return string.Empty;
        }

        return IsHiddenObjectIdForViewer(state, objectId, viewerPlayerId)
            ? "HIDDEN"
            : objectId;
    }

    internal static DamageDestructionContext PublicDamageDestruction(
        MatchState state, DamageDestructionContext context, string viewer)
    {
        ObjectBinding Visible(ObjectBinding binding) => binding with
            { ObjectId = VisiblePublicSkillSourceObjectIdForViewer(state, binding.ObjectId, viewer) };
        var source = Visible(context.Source);
        return context with
        {
            Source = source,
            CardNo = source.ObjectId == "HIDDEN" ? "HIDDEN" : context.CardNo,
            CreationStackId = source.ObjectId == "HIDDEN" ? "HIDDEN" : context.CreationStackId,
            InstanceId = source.ObjectId == "HIDDEN" ? "HIDDEN" : context.InstanceId,
            Unit = context.Unit is { } unit ? Visible(unit) : null,
            DamagedUnit = context.DamagedUnit is { } damaged ? Visible(damaged) : null
        };
    }

    internal static GraveyardPlayContext PublicGraveyardPlay(
        MatchState state, GraveyardPlayContext context, string viewer)
    {
        var source = VisiblePublicSkillSourceObjectIdForViewer(state, context.Source.ObjectId, viewer);
        var destroyed = VisiblePublicSkillSourceObjectIdForViewer(state, context.Destroyed.ObjectId, viewer);
        var cause = context.Attribution;
        var spell = VisiblePublicSkillSourceObjectIdForViewer(state, cause.Source.ObjectId, viewer);
        return context with
        {
            Source = context.Source with { ObjectId = source },
            CardNo = source == "HIDDEN" ? "HIDDEN" : context.CardNo,
            Destroyed = context.Destroyed with { ObjectId = destroyed },
            Attribution = spell == "HIDDEN" ? cause with { Source = cause.Source with { ObjectId = spell },
                CardNo = "HIDDEN", InstanceId = "HIDDEN", CapturedSource = null } : cause
        };
    }

    internal static DelayedDestructionContext PublicDelayedDestruction(
        MatchState state, DelayedDestructionContext context, string viewer)
    {
        var source = VisiblePublicSkillSourceObjectIdForViewer(state, context.Source.ObjectId, viewer);
        var unit = VisiblePublicSkillSourceObjectIdForViewer(state, context.Unit.ObjectId, viewer);
        return context with
        {
            Source = context.Source with { ObjectId = source },
            CardNo = source == "HIDDEN" ? "HIDDEN" : context.CardNo,
            Unit = context.Unit with { ObjectId = unit },
            Destroyed = context.Destroyed is { } fact ? fact with { ObjectId = unit } : null
        };
    }

    internal static TurnUnitPlayBoonContext? PublicTurnUnitPlayBoonContext(
        MatchState state,
        TurnUnitPlayBoonContext? context,
        string viewerPlayerId)
    {
        if (context is null) return null;

        var unitObjectId = VisiblePublicSkillSourceObjectIdForViewer(state, context.Unit.ObjectId, viewerPlayerId);
        var sourceObjectId = VisiblePublicSkillSourceObjectIdForViewer(state, context.Grant.Source.ObjectId, viewerPlayerId);
        var sourceIsHidden = sourceObjectId == "HIDDEN";
        var grant = context.Grant with
        {
            Source = context.Grant.Source with { ObjectId = sourceObjectId },
            CardNo = sourceIsHidden ? "HIDDEN" : context.Grant.CardNo,
            StackItemId = sourceIsHidden ? "HIDDEN" : VisibleMetadataIdForViewer(state, context.Grant.StackItemId, viewerPlayerId) ?? context.Grant.StackItemId,
            Marker = context.Grant.UnitEventOrigin is not null ? "TURN_UNIT_PLAY_GRANT_HASH:" + MatchStateHasher.HashValue(context.Grant)
                : sourceIsHidden ? "HIDDEN" : context.Grant.Marker,
            UnitEventOrigin = null
        };
        return context with
        {
            Grant = grant,
            Unit = context.Unit with { ObjectId = unitObjectId, Generation = unitObjectId == "HIDDEN" ? -1 : context.Unit.Generation },
            UnitCardNo = unitObjectId == "HIDDEN" ? "HIDDEN" : context.UnitCardNo
        };
    }

    private static IReadOnlyList<string> VisibleObjectIdsForViewer(
        MatchState state,
        IEnumerable<string> objectIds,
        string viewerPlayerId)
    {
        return objectIds
            .Select(objectId => VisibleObjectIdForViewer(state, objectId, viewerPlayerId))
            .ToArray();
    }

    internal static string? VisibleMetadataIdForViewer(
        MatchState state,
        string? metadataId,
        string viewerPlayerId)
    {
        if (string.IsNullOrWhiteSpace(metadataId))
        {
            return metadataId;
        }

        var visibleId = metadataId;
        foreach (var hiddenObjectId in HiddenObjectIdsForViewer(state, viewerPlayerId)
            .OrderByDescending(objectId => objectId.Length)
            .ThenBy(objectId => objectId, StringComparer.Ordinal))
        {
            visibleId = ReplaceObjectId(state, visibleId, hiddenObjectId, "HIDDEN");
        }

        return visibleId;
    }

    internal static string ReplaceObjectId(MatchState state, string text, string id, string replacement)
    {
        if (text == id) return replacement;
        var cursor = 0;
        while (cursor < text.Length)
        {
            var start = IndexOfObjectId(state, text, id, cursor);
            if (start < 0) break;
            text = string.Concat(text.AsSpan(0, start), replacement.AsSpan(), text.AsSpan(start + id.Length));
            cursor = start + replacement.Length;
        }
        return text;
    }

    internal static int IndexOfObjectId(MatchState state, string text, string id, int cursor = 0)
    {
        while (id.Length > 0 && cursor < text.Length)
        {
            var start = text.IndexOf(id, cursor, StringComparison.Ordinal);
            if (start < 0) break;
            var end = start + id.Length;
            if ((start == 0 || !char.IsAsciiLetterOrDigit(text[start - 1]))
                && (end == text.Length || !char.IsAsciiLetterOrDigit(text[end]))
                && !InsideLongerObjectId(state.CardObjects.Keys, text, start, id)
                && !IsIssuedTokenPrefix(state, text, end, id)
                && (state.DepartedTokensThisTurn is null || !InsideLongerObjectId(state.DepartedTokensThisTurn.Keys, text, start, id)))
                return start;
            cursor = end;
        }
        return -1;
    }

    // 换回合清空离场记录后，已发出的指示物序号仍能区分公开指示物与同前缀的手牌。
    private static bool IsIssuedTokenPrefix(MatchState state, string text, int end, string id)
    {
        const string marker = "-TOKEN-";
        if (!text.AsSpan(end).StartsWith(marker, StringComparison.Ordinal)
            || state.LastTokenNumbers is null || !state.LastTokenNumbers.TryGetValue(id, out var last)) return false;
        var digits = end + marker.Length;
        var next = digits;
        while (next < text.Length && char.IsAsciiDigit(text[next])) next++;
        return next - digits >= 3 && int.TryParse(text.AsSpan(digits, next - digits), out var number)
            && number > 0 && number <= last;
    }

    // 连字符既分隔 STACK 等复合编号，也连接公开指示物的来源编号和 TOKEN 序号。
    private static bool InsideLongerObjectId(IEnumerable<string> ids, string text, int start, string id)
    {
        foreach (var other in ids)
        {
            if (other.Length <= id.Length || other.Length > text.Length) continue;
            for (var offset = other.IndexOf(id, StringComparison.Ordinal);
                 offset >= 0 && offset <= start;
                 offset = other.IndexOf(id, offset + 1, StringComparison.Ordinal))
                if (text.AsSpan(start - offset).StartsWith(other, StringComparison.Ordinal))
                    return true;
        }
        return false;
    }

    private static IReadOnlyList<string> HiddenObjectIdsForViewer(
        MatchState state,
        string viewerPlayerId)
    {
        var hiddenObjectIds = new List<string>();
        foreach (var (playerId, zones) in state.PlayerZones)
        {
            if (!string.Equals(playerId, viewerPlayerId, StringComparison.Ordinal))
            {
                hiddenObjectIds.AddRange(zones.Hand);
                hiddenObjectIds.AddRange(zones.MainDeck);
                hiddenObjectIds.AddRange(zones.RuneDeck);
            }

            hiddenObjectIds.AddRange(zones.Battlefields.Where(objectId =>
                IsHiddenBattlefieldStandbyForViewer(state, objectId, viewerPlayerId)));
        }

        return hiddenObjectIds
            .Where(objectId => !string.IsNullOrWhiteSpace(objectId))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private static bool IsHiddenObjectIdForViewer(
        MatchState state,
        string objectId,
        string viewerPlayerId)
    {
        if (string.IsNullOrWhiteSpace(objectId))
        {
            return false;
        }

        if (CoreRuleEngine.CanViewObservedDeckCard(state,objectId,viewerPlayerId) || CoreRuleEngine.IsPubliclyRevealedHandCard(state, objectId) || CoreRuleEngine.IsPubliclyRevealedDeckCard(state, objectId)) return false;
        if (IsHiddenBattlefieldStandbyForViewer(state, objectId, viewerPlayerId))
        {
            return true;
        }

        foreach (var (playerId, zones) in state.PlayerZones)
        {
            if (string.Equals(playerId, viewerPlayerId, StringComparison.Ordinal))
            {
                continue;
            }

            if (zones.Hand.Contains(objectId, StringComparer.Ordinal)
                || zones.MainDeck.Contains(objectId, StringComparer.Ordinal)
                || zones.RuneDeck.Contains(objectId, StringComparer.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string EffectiveFieldControllerId(
        MatchState state,
        string objectId,
        CardObjectState cardObject)
    {
        if (!string.IsNullOrWhiteSpace(cardObject.ControllerId))
        {
            return cardObject.ControllerId;
        }

        if (!string.IsNullOrWhiteSpace(cardObject.OwnerId))
        {
            return cardObject.OwnerId;
        }

        return state.ObjectLocations.TryGetValue(objectId, out var location)
            ? location.PlayerId
            : string.Empty;
    }

    private static IReadOnlyList<string> VisibleObjectIds(
        MatchState state,
        PlayerZones zones,
        bool ownView,
        string viewerPlayerId)
    {
        var ids = new List<string>();
        if (ownView)
        {
            ids.AddRange(zones.Hand);
        }

        if (!ownView) ids.AddRange(zones.Hand.Where(id => CoreRuleEngine.IsPubliclyRevealedHandCard(state, id)).Order(StringComparer.Ordinal));
        ids.AddRange(zones.MainDeck.Where(id => CoreRuleEngine.CanViewObservedDeckCard(state,id,viewerPlayerId) || CoreRuleEngine.IsPubliclyRevealedDeckCard(state, id)));
        ids.AddRange(zones.RuneDeck.Where(id => CoreRuleEngine.CanViewObservedDeckCard(state,id,viewerPlayerId)));
        ids.AddRange(zones.Base);
        ids.AddRange(zones.Battlefields.Where(objectId =>
            !IsHiddenBattlefieldStandbyForViewer(state, objectId, viewerPlayerId)));
        ids.AddRange(zones.Graveyard);
        ids.AddRange(zones.Banished);
        ids.AddRange(zones.LegendZone);
        ids.AddRange(zones.ChampionZone);
        return ids
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private static Dictionary<string, object?> BuildObjectSnapshotView(
        MatchState state,
        IReadOnlyList<string> visibleObjectIds,
        string viewerPlayerId)
    {
        var battle = state.BattleState;
        return visibleObjectIds
            .Where(objectId => state.CardObjects.ContainsKey(objectId))
            .ToDictionary(
                objectId => objectId,
                objectId => (object?)BuildCardObjectSnapshotView(state, battle, objectId, viewerPlayerId),
                StringComparer.Ordinal);
    }

    private static int ResolveBasePower(CardObjectState cardObject)
    {
        return TemporaryUnitEffectRules.BaseMight(cardObject);
    }

    internal static int SnapshotEffectivePower(MatchState state, CardObjectState card, ObjectLocationState? location)
    {
        // A retained boon does not give non-unit equipment a Might characteristic.
        if (!FieldObjectTypeRules.HasUnitType(card)) return 0;
        if (card.IsFaceDown
            || location?.Zone is not ("BASE" or "BATTLEFIELD")) return card.Power;
        return CoreRuleEngine.ResolveCurrentFieldUnitPower(state, card);
    }

    private static int? SnapshotCombatDamage(MatchState state, BattleState battle, CardObjectState card)
    {
        if (!battle.IsActive || card.IsFaceDown
            || !battle.AttackerObjectIds.Contains(card.ObjectId) && !battle.DefenderObjectIds.Contains(card.ObjectId))
            return null;

        return BattleDamageContribution(state, battle, card.ObjectId);
    }

    // CN 467.2: a participant can contribute zero damage while keeping its full Might.
    private static int BattleDamageContribution(MatchState state, BattleState battle, string objectId)
        => Math.Max(0, CoreRuleEngine.ResolveAssignmentBattleCombatPower(state, battle, objectId, out _, out _));

    private static Dictionary<string, object?> BuildObjectLocationSnapshotView(
        ObjectLocationState location,
        CardObjectState cardObject,
        bool includeObjectClassHints)
    {
        var (zoneKind, zoneLabel) = ObjectLocationSnapshotZones.Describe(location, cardObject, includeObjectClassHints);
        var view = new Dictionary<string, object?>
        {
            ["playerId"] = location.PlayerId,
            ["zone"] = location.Zone,
            ["zoneKind"] = zoneKind,
            ["zoneLabel"] = zoneLabel
        };
        if (!string.IsNullOrWhiteSpace(location.BattlefieldObjectId))
        {
            view["battlefieldObjectId"] = location.BattlefieldObjectId;
        }

        return view;
    }

    internal static ObjectLocationState? ResolveObjectLocation(MatchState state, string objectId)
    {
        if (state.ObjectLocations.TryGetValue(objectId, out var location))
        {
            return location;
        }

        foreach (var (playerId, zones) in state.PlayerZones)
        {
            if (zones.MainDeck.Contains(objectId, StringComparer.Ordinal))
            {
                return new ObjectLocationState(playerId, "MAIN_DECK");
            }
            if (zones.RuneDeck.Contains(objectId, StringComparer.Ordinal))
            {
                return new ObjectLocationState(playerId, "RUNE_DECK");
            }
            if (zones.Hand.Contains(objectId, StringComparer.Ordinal))
            {
                return new ObjectLocationState(playerId, "HAND");
            }
            if (zones.Base.Contains(objectId, StringComparer.Ordinal))
            {
                return new ObjectLocationState(playerId, "BASE");
            }
            if (zones.Battlefields.Contains(objectId, StringComparer.Ordinal))
            {
                return new ObjectLocationState(playerId, "BATTLEFIELD");
            }
            if (zones.Graveyard.Contains(objectId, StringComparer.Ordinal))
            {
                return new ObjectLocationState(playerId, "GRAVEYARD");
            }
            if (zones.Banished.Contains(objectId, StringComparer.Ordinal))
            {
                return new ObjectLocationState(playerId, "BANISHED");
            }
            if (zones.LegendZone.Contains(objectId, StringComparer.Ordinal))
            {
                return new ObjectLocationState(playerId, "LEGEND");
            }
            if (zones.ChampionZone.Contains(objectId, StringComparer.Ordinal))
            {
                return new ObjectLocationState(playerId, "CHAMPION");
            }
        }

        return null;
    }

    public static IReadOnlyDictionary<string, ActionPromptDto> BuildPrompts(MatchState state)
        => DeferredResolutionViews.Build(state, BuildPromptsCore);

    private static IReadOnlyDictionary<string, ActionPromptDto> BuildPromptsCore(MatchState state)
    {
        using var cacheScope = new ActionPromptBuilder.PromptBuildCacheScope(state);
        if (state.Draft is { } draft && state.Seats.Count == 2) return DraftRoom.Prompts(state, draft);
        if (RoomMatchSeries.ChoosingPrompts(state) is { } seriesPrompts) return seriesPrompts;
        if (state.PendingRuleChoice is not null) return CoreRuleEngine.BuildRuleChoicePrompts(state);
        if (state.Status != MatchStatuses.InProgress)
        {
            if (ConstructedSeriesDecks.Enabled(state) && state.Status == MatchStatuses.Seating)
                return state.Seats.Keys.ToDictionary(player => player, player =>
                {
                    if (!state.PlayerDecklists.ContainsKey(player))
                        return ActionPromptBuilder.Build(state, player, true, "登记本场比赛的卡组", [CommandTypes.SubmitDeck]);
                    if (state.ReadyPlayerIds.Contains(player))
                        return ActionPromptBuilder.Build(state, player, true, "已准备，等待对手", [CommandTypes.Unready]);
                    if (ConstructedSeriesDecks.Selected(state, player) is null)
                        return ActionPromptBuilder.Build(state, player, true, "私下选择本局战场", [CommandTypes.ChooseSeriesBattlefield]);
                    if (!CityOpeningRules.MaySideboardInSeries(state))
                        return ActionPromptBuilder.Build(state, player, true, "确认本局战场后准备", [CommandTypes.Ready]);
                    return ConstructedSeriesDecks.BothSelected(state)
                        ? ActionPromptBuilder.Build(state, player, true, "更换备牌后准备", [CommandTypes.SubmitDeck, CommandTypes.Ready])
                        : ActionPromptBuilder.Build(state, player, false, "等待对手选定战场", ["WAIT"]);
                }, StringComparer.Ordinal);
            if (CityOpeningRules.Enabled(state) && state.Status != MatchStatuses.Finished)
                return state.Seats.Keys.ToDictionary(player => player, player =>
                {
                    var ready = state.ReadyPlayerIds.Contains(player, StringComparer.Ordinal);
                    var sideboarding = state.CityOpening?.FirstPlayerId is not null;
                    return ActionPromptBuilder.Build(state, player, true,
                        ready ? "已确认备牌，等待对手" : sideboarding ? "私下查看己方战场，更换备牌后准备" : "登记卡组与备牌，等待确定先后手和随机战场",
                        ready ? [CommandTypes.Unready] : sideboarding ? [CommandTypes.SubmitDeck, CommandTypes.Ready] : [CommandTypes.SubmitDeck]);
                });
            var readyPlayers = state.ReadyPlayerIds.ToHashSet(StringComparer.Ordinal);
            return state.Seats.Keys.ToDictionary(playerId => playerId, playerId =>
            {
                var ready = readyPlayers.Contains(playerId);
                var deckSubmitted = state.PlayerDecklists.ContainsKey(playerId);
                return ActionPromptBuilder.Build(
                    state,
                    playerId,
                    state.Status != MatchStatuses.Finished,
                    ready
                        ? "已准备，等待对手"
                        : deckSubmitted
                            ? "等待玩家准备"
                            : "等待提交合法卡组",
                    ready ? state.Status == MatchStatuses.Finished ? ["WAIT"] : [CommandTypes.Unready]
                        : state.SessionOptions?.MatchmakingDecks?.ContainsKey(playerId) == true ? [CommandTypes.Ready]
                        : deckSubmitted ? [CommandTypes.SubmitDeck, CommandTypes.Ready] : [CommandTypes.SubmitDeck]);
            });
        }

        if (string.Equals(state.Phase, MatchPhases.Mulligan, StringComparison.Ordinal))
        {
            var mulliganPlayerId = OpeningMulliganPlayerId(state);
            return state.Seats.Keys.ToDictionary(playerId => playerId, playerId => ActionPromptBuilder.Build(
                state,
                playerId,
                string.Equals(playerId, mulliganPlayerId, StringComparison.Ordinal),
                string.Equals(playerId, mulliganPlayerId, StringComparison.Ordinal)
                    ? "请选择 0 到 2 张起手牌进行调度"
                    : "等待对手完成起手调度",
                string.Equals(playerId, mulliganPlayerId, StringComparison.Ordinal)
                    ? WithSurrender("MULLIGAN")
                    : WithSurrender("WAIT")));
        }

        if (state.PendingEffectPlay is not null) return CoreRuleEngine.BuildEffectPlayPrompts(state);

        if (state.PendingPayment is not null)
        {
            var payment = CoreRuleEngine.CurrentTriggerPayment(state, state.PendingPayment);
            if (payment != state.PendingPayment) state = state with { PendingPayment = payment };
            return state.Seats.Keys.ToDictionary(playerId => playerId, playerId => ActionPromptBuilder.Build(
                state,
                playerId,
                string.Equals(playerId, state.PendingPayment.PlayerId, StringComparison.Ordinal),
                string.Equals(playerId, state.PendingPayment.PlayerId, StringComparison.Ordinal)
                    ? "请选择服务端允许的支付项"
                    : "等待对手支付费用",
                string.Equals(playerId, state.PendingPayment.PlayerId, StringComparison.Ordinal)
                    ? WithSurrender(CommandTypes.PayCost, CommandTypes.LegendAct, CommandTypes.ActivateAbility, CommandTypes.TapRune, CommandTypes.RecycleRune)
                    : WithSurrender("WAIT")));
        }

        if (state.PendingHandChoice is not null)
        {
            return state.Seats.Keys.ToDictionary(playerId => playerId, playerId => ActionPromptBuilder.Build(
                state,
                playerId,
                string.Equals(playerId, state.PendingHandChoice.PlayerId, StringComparison.Ordinal),
                string.Equals(playerId, state.PendingHandChoice.PlayerId, StringComparison.Ordinal)
                    ? "请选择要弃置的手牌"
                    : "等待对手选择手牌",
                string.Equals(playerId, state.PendingHandChoice.PlayerId, StringComparison.Ordinal)
                    ? WithSurrender(CommandTypes.ChooseHandCards)
                    : WithSurrender("WAIT")));
        }

        if (state.PendingCardChoice is { } cardChoice)
        {
            var battlefieldCombatChoice = cardChoice.ChoiceWindow == CoreRuleEngine.BattlefieldCombatChoiceWindow;
            var waiting = !battlefieldCombatChoice ? "等待对手选择卡牌"
                : cardChoice.Reason == CoreRuleEngine.BattlefieldCombatChoiceMessage
                    ? "等待回合玩家选择先开始的战斗" : "等待回合玩家选择先开始的法术对决";
            return state.Seats.Keys.ToDictionary(playerId => playerId, playerId => ActionPromptBuilder.Build(
                state,
                playerId,
                string.Equals(playerId, cardChoice.PlayerId, StringComparison.Ordinal),
                string.Equals(playerId, cardChoice.PlayerId, StringComparison.Ordinal)
                    ? battlefieldCombatChoice ? cardChoice.Reason : "请选择要处理的卡牌"
                    : waiting,
                string.Equals(playerId, cardChoice.PlayerId, StringComparison.Ordinal)
                    ? cardChoice.ChoiceWindow == CoreRuleEngine.EffectDamageWindow
                        ? WithSurrender(CommandTypes.AssignEffectDamage)
                        : cardChoice.ChoiceWindow == "TRIGGER_CONFIRMATION"
                        ? WithSurrender(CommandTypes.ChooseCards, CommandTypes.LegendAct, CommandTypes.ActivateAbility, CommandTypes.TapRune, CommandTypes.RecycleRune)
                        : WithSurrender(CommandTypes.ChooseCards)
                    : WithSurrender("WAIT")));
        }

        if (HasOpenStackPriority(state) || HasOpenBattleResponsePriority(state))
        {
            return state.Seats.Keys.ToDictionary(playerId => playerId, playerId => ActionPromptBuilder.Build(
                state,
                playerId,
                string.Equals(playerId, state.PriorityPlayerId, StringComparison.Ordinal),
                string.Equals(playerId, state.PriorityPlayerId, StringComparison.Ordinal)
                    ? "当前玩家可让过优先行动权"
                    : "等待对手优先行动",
                string.Equals(playerId, state.PriorityPlayerId, StringComparison.Ordinal)
                    ? WithSurrender(ActionPromptBuilder.StackPriorityActions(state, playerId))
                    : WithSurrender("WAIT")));
        }

        if (HasOpenSpellDuelFocus(state))
        {
            return state.Seats.Keys.ToDictionary(playerId => playerId, playerId => ActionPromptBuilder.Build(
                state,
                playerId,
                string.Equals(playerId, state.FocusPlayerId, StringComparison.Ordinal),
                string.Equals(playerId, state.FocusPlayerId, StringComparison.Ordinal)
                    ? "当前玩家可让过焦点"
                    : "等待对手焦点行动",
                string.Equals(playerId, state.FocusPlayerId, StringComparison.Ordinal)
                    ? WithSurrender(ActionPromptBuilder.SpellDuelFocusActions(state, playerId))
                    : WithSurrender("WAIT")));
        }

        if (HasOpenOrderTriggersWindow(state))
        {
            var orderingPlayerId = OrderTriggersOrderingPlayerId(state);
            return state.Seats.Keys.ToDictionary(playerId => playerId, playerId =>
            {
                var canOrderTriggers = string.Equals(playerId, orderingPlayerId, StringComparison.Ordinal);
                return ActionPromptBuilder.Build(
                    state,
                    playerId,
                    canOrderTriggers,
                    canOrderTriggers
                        ? "请提交触发能力的结算顺序"
                        : "等待对手排序触发能力",
                    canOrderTriggers
                        ? WithSurrender(CommandTypes.OrderTriggers)
                        : WithSurrender("WAIT"));
            });
        }

        if (ResolutionResult.HasOpenBattleDamageAssignmentWindow(state))
        {
            var assigningPlayerId = BattleDamageAssigningPlayerId(state);
            return state.Seats.Keys.ToDictionary(playerId => playerId, playerId =>
            {
                var canAssignDamage = string.Equals(playerId, assigningPlayerId, StringComparison.Ordinal);
                return ActionPromptBuilder.Build(
                    state,
                    playerId,
                    canAssignDamage,
                    canAssignDamage
                        ? "请提交战斗伤害分配"
                        : "等待对手提交战斗伤害分配",
                    canAssignDamage
                        ? WithSurrender(CommandTypes.AssignCombatDamage)
                        : WithSurrender("WAIT"));
            });
        }

        if (ActiveStartBattleTask(state) is not null)
        {
            return state.Seats.Keys.ToDictionary(playerId => playerId, playerId =>
            {
                var canDeclareBattle = string.Equals(playerId, state.ActivePlayerId, StringComparison.Ordinal)
                    && ActionPromptBuilder.CanDeclareBattleForActiveTask(state, playerId);
                return ActionPromptBuilder.Build(
                    state,
                    playerId,
                    canDeclareBattle,
                    canDeclareBattle
                        ? "请为争夺战场声明战斗"
                        : "等待对手处理争夺战场战斗任务",
                    canDeclareBattle ? WithSurrender("DECLARE_BATTLE") : WithSurrender("WAIT"));
            });
        }

        if (HasBlockingPendingTaskQueue(state))
        {
            var reason = BlockingPendingTaskQueueReason(state);
            return state.Seats.Keys.ToDictionary(playerId => playerId, playerId => ActionPromptBuilder.Build(
                state,
                playerId,
                false,
                reason,
                WithSurrender("WAIT")));
        }

        return state.Seats.Keys.ToDictionary(playerId => playerId, playerId =>
        {
            var active = playerId == state.ActivePlayerId;
            var prompt = ActionPromptBuilder.Build(state, playerId, active,
                active ? "当前玩家普通开环行动" : "等待对手行动",
                active ? WithSurrender("PLAY_CARD", "ACTIVATE_ABILITY", "ASSEMBLE_EQUIPMENT", "MOVE_UNIT",
                    "DECLARE_BATTLE", "HIDE_CARD", "REVEAL_CARD", "TAP_RUNE", "RECYCLE_RUNE", "LEGEND_ACT", "END_TURN")
                    : WithSurrender("WAIT"));
            // The wire contract exposes candidates with Enabled and a reason. Preserve
            // that same shape for initial, accepted, rejected and recovered positions.
            return prompt;
        });
    }

    private static IReadOnlyList<string> WithSurrender(params string[] actions)
    {
        return WithSurrender((IReadOnlyList<string>)actions);
    }

    private static IReadOnlyList<string> WithSurrender(IReadOnlyList<string> actions)
    {
        return actions.Contains("SURRENDER", StringComparer.Ordinal)
            ? actions
            : actions.Concat(["SURRENDER"]).ToArray();
    }

    private static bool HasOpenStackPriority(MatchState state)
    {
        return state.StackItems.Count > 0 && !string.IsNullOrWhiteSpace(state.PriorityPlayerId);
    }

    private static bool HasOpenBattleResponsePriority(MatchState state)
    {
        return string.Equals(state.Status, MatchStatuses.InProgress, StringComparison.Ordinal)
            && state.StackItems.Count == 0
            && state.PendingPayment is null
            && state.PendingHandChoice is null
            && state.PendingCardChoice is null
            && CoreRuleEngine.IsBattlefieldTaskPhase(state)
            && string.Equals(state.TimingState, TimingStates.NeutralClosed, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(state.PriorityPlayerId)
            && state.BattleState.IsActive
            && !string.IsNullOrWhiteSpace(state.BattleState.BattlefieldObjectId);
    }

    private static bool HasOpenSpellDuelFocus(MatchState state)
    {
        return string.Equals(state.TimingState, TimingStates.SpellDuelOpen, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(state.FocusPlayerId);
    }

    public static string? OpeningMulliganPlayerId(MatchState state)
    {
        var completed = state.MulliganCompletedPlayerIds.ToHashSet(StringComparer.Ordinal);
        return OpeningMulliganOrder(state)
            .FirstOrDefault(playerId => !completed.Contains(playerId));
    }

    private static IReadOnlyList<string> OpeningMulliganOrder(MatchState state)
    {
        var ordered = new List<string>();
        if (!string.IsNullOrWhiteSpace(state.ActivePlayerId)
            && state.Seats.ContainsKey(state.ActivePlayerId))
        {
            ordered.Add(state.ActivePlayerId);
        }

        if (!string.IsNullOrWhiteSpace(state.OpeningSecondActionPlayerId)
            && state.Seats.ContainsKey(state.OpeningSecondActionPlayerId)
            && !ordered.Contains(state.OpeningSecondActionPlayerId, StringComparer.Ordinal))
        {
            ordered.Add(state.OpeningSecondActionPlayerId);
        }

        ordered.AddRange(state.Seats
            .OrderBy(entry => entry.Value, StringComparer.Ordinal)
            .Select(entry => entry.Key)
            .Where(playerId => !ordered.Contains(playerId, StringComparer.Ordinal)));
        return ordered;
    }
}
