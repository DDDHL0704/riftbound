namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    // CN 355.8, 357.2: a chosen object can leave while paying for the very spell or skill targeting it.
    private static Dictionary<string, long> CaptureTargetGenerations(MatchState state, IEnumerable<string> targets)
        => targets.Distinct(StringComparer.Ordinal).Where(state.CardObjects.ContainsKey)
            .ToDictionary(id => id, id => state.CardObjects[id].ObjectGeneration, StringComparer.Ordinal);

    // Record each crossing at the shared discard/draw step. Comparing only the
    // command's initial and final zones misses discard -> burnout -> redraw.
    private static void AdvanceNonFieldObjectIdentity(Dictionary<string, CardObjectState> cards, string objectId)
    {
        if (cards.TryGetValue(objectId, out var card))
            cards[objectId] = card with { ObjectGeneration = checked(card.ObjectGeneration + 1),
                CopyFaceTransitions = null, GrantedTags = null, UnitControl = null };
    }

    // CN 124: movement within the field preserves the object. Crossing into or
    // out of a nonfield zone starts a new game object, even for the same card ID.
    private static ResolutionResult ApplyObjectContinuity(MatchState before, ResolutionResult result)
    {
        if (!result.Accepted) return result;
        var after = result.State;
        var previousLocations = IdentityLocations(before);
        var nextLocations = IdentityLocations(after);
        var cards = after.CardObjects.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        var changed = false;
        foreach (var (id, card) in after.CardObjects)
        {
            if (!before.CardObjects.TryGetValue(id, out var previous)) continue;
            // CN 358.5: withdrawal already restored the original object, so the temporary move to the chain never happened.
            if (card.ObjectGeneration < previous.ObjectGeneration && before.StackItems.Any(item =>
                item.SourceObjectId == id && item.DeckPlayPendingCard?.Kind == EffectPermanentQueue)) continue;
            var crossedZone = previousLocations.TryGetValue(id, out var oldLocation)
                && nextLocations.TryGetValue(id, out var newLocation)
                && oldLocation != newLocation
                // CN108.1/124: the chain is one common zone. Transferring
                // control of a spell does not move its physical card.
                && !(oldLocation.Zone == "STACK" && newLocation.Zone == "STACK")
                && (!IsIdentityFieldZone(oldLocation.Zone) || !IsIdentityFieldZone(newLocation.Zone));
            var generation = Math.Max(card.ObjectGeneration, checked(previous.ObjectGeneration + (crossedZone ? 1 : 0)));
            // Entering may already have placed counters on the new incarnation.
            // Moving between field locations keeps the same object.
            var counters = card.MightCounterCount;
            if (counters != 0 && (!IsObjectOnField(after.PlayerZones, id)
                || previous.ObjectGeneration != generation && IsObjectOnField(before.PlayerZones, id)))
                counters = 0;
            var movementCount = nextLocations.TryGetValue(id, out var nextLocation) && nextLocation.Zone is "BASE" or "BATTLEFIELD"
                ? card.MovementCountThisTurn : 0;
            var damageMarkers = crossedZone || card.Damage == 0 || !IsObjectOnField(after.PlayerZones, id)
                ? null : card.DamageMarkedByPlayerIds;
            var grantedTags = crossedZone || !IsObjectOnField(after.PlayerZones, id) ? null : card.GrantedTags;
            var unitControl = crossedZone || !IsObjectOnField(after.PlayerZones, id) ? null : card.UnitControl;
            var placement = card.IsFaceDown && nextLocations.GetValueOrDefault(id)?.Zone == "BATTLEFIELD" ? card.StandbyPlacement : null;
            var lastStandby = card.LastStandbyPlay?.SourceGeneration + 1 == generation ? card.LastStandbyPlay : null;
            if ((!crossedZone || card.CopyFaceTransitions is null) && card.GrantedTags == grantedTags && card.UnitControl == unitControl
                && card.ObjectGeneration == generation && card.MovementCountThisTurn == movementCount && card.MightCounterCount == counters
                && card.DamageMarkedByPlayerIds == damageMarkers && card.StandbyPlacement == placement && card.LastStandbyPlay == lastStandby) continue;
            cards[id] = card with { CopyFaceTransitions = crossedZone ? null : card.CopyFaceTransitions, UnitControl = unitControl,
                MightCounterCount = counters,
                StandbyPlacement = placement, LastStandbyPlay = lastStandby, GrantedTags = grantedTags, ObjectGeneration = generation, MovementCountThisTurn = movementCount, DamageMarkedByPlayerIds = damageMarkers };
            changed = true;
        }

        // Ending an attachment removes its granted text. Reattaching preserves
        // the equipment object but creates a fresh text revision at the event.
        foreach (var gear in cards.Values.Where(c => c.AttachedRuleText is not null || c.AttachmentRevision > 0).ToArray())
        {
            var copy = gear.AttachedRuleText;
            if (copy is not null && cards.TryGetValue(copy.Unit.ObjectId, out var host)
                && before.CardObjects.TryGetValue(host.ObjectId, out var oldHost)
                && copy.Unit.Generation == oldHost.ObjectGeneration && host.ObjectGeneration != oldHost.ObjectGeneration
                && !AttachedRuleTextRules.Field(before, host.ObjectId) && AttachedRuleTextRules.Field(after, host.ObjectId))
                copy = copy with { Unit = copy.Unit with { Generation = host.ObjectGeneration } };
            var revised = gear with { AttachedRuleText = copy,
                AttachmentRevision = AttachedRuleTextRules.Field(after, gear.ObjectId) ? gear.AttachmentRevision : 0 };
            if (copy is not null && !AttachedRuleTextRules.Bound(after with { CardObjects = cards }, revised))
                revised = revised with { AttachedRuleText = null };
            if (revised == gear) continue;
            cards[gear.ObjectId] = revised; changed = true;
        }

        var previousItems = before.StackItems.ToDictionary(item => item.StackItemId, StringComparer.Ordinal);
        var stack = after.StackItems.Select(item =>
        {
            if (item.PermanentPlaySource is { } playSource && !previousItems.ContainsKey(item.StackItemId)
                && cards.TryGetValue(playSource.ObjectId, out var playEntered)
                && playEntered.ObjectGeneration != playSource.Generation) {
                item = item with { PermanentPlaySource = playSource with { Generation = playEntered.ObjectGeneration } }; changed = true;
            }
            if (item.SelfCopySource is { } source && !previousItems.ContainsKey(item.StackItemId)
                && before.CardObjects.TryGetValue(source.ObjectId, out var oldSource)
                && source.Generation == oldSource.ObjectGeneration && cards.TryGetValue(source.ObjectId, out var entered)
                && !IsObjectOnField(before.PlayerZones, source.ObjectId) && IsObjectOnField(after.PlayerZones, source.ObjectId)
                && entered.ObjectGeneration != source.Generation) {
                item = item with { SelfCopySource = source with { Generation = entered.ObjectGeneration } }; changed = true;
            }
            if (item.PermanentPlayTargetsPending || item.UnitPlayMight is not null) return item;
            if (previousItems.TryGetValue(item.StackItemId, out var previousItem)
                && previousItem.TargetObjectIds.SequenceEqual(item.TargetObjectIds, StringComparer.Ordinal)) return item;
            // Preserve pre-payment bindings, including a missing token alongside surviving targets.
            if (previousItem is null && item.TargetGenerations is not null) return item;
            var bindings = item.TargetObjectIds.Distinct(StringComparer.Ordinal)
                .Where(id => cards.ContainsKey(id))
                .ToDictionary(id => id, id => before.CardObjects.TryGetValue(id, out var previous)
                    ? previous.ObjectGeneration : cards[id].ObjectGeneration, StringComparer.Ordinal);
            if (bindings.Count == 0) return item;
            changed = true;
            return item with { TargetGenerations = bindings };
        }).ToArray();
        if (!changed) return RetireDepartedScheduledUnitEvents(result);
        after = after with { CardObjects = cards, StackItems = stack };
        // Generations are private; movement counts are public for visible units.
        return RetireDepartedScheduledUnitEvents(result with { State = after,
            Snapshots = ResolutionResult.BuildSnapshots(after), Prompts = BuildCorePrompts(after) });
    }

    private static Dictionary<string, ObjectLocationState> IdentityLocations(MatchState state)
    {
        var locations = ReconcileObjectLocations(new Dictionary<string, ObjectLocationState>(), state.PlayerZones);
        foreach (var item in state.StackItems)
            if (!string.IsNullOrWhiteSpace(item.SourceObjectId) && state.CardObjects.ContainsKey(item.SourceObjectId)
                && !locations.ContainsKey(item.SourceObjectId))
                locations[item.SourceObjectId] = new(item.ControllerId, "STACK");
        return locations;
    }

    private static bool IsIdentityFieldZone(string zone) => zone is "BASE" or "BATTLEFIELD" or "LEGEND";

    private static StackItemState MaskTargetsFromPreviousGenerations(MatchState state, StackItemState item)
    {
        if (item.TargetGenerations is null) return item;
        return item with
        {
            TargetObjectIds = item.TargetObjectIds.Select(id =>
                item.TargetGenerations.TryGetValue(id, out var generation)
                && (!state.CardObjects.TryGetValue(id, out var current) || current.ObjectGeneration != generation)
                    ? string.Empty : id).ToArray()
        };
    }

    private static StackItemState MaskTargetsNoLongerLegal(MatchState state, StackItemState item, CardBehaviorDefinition behavior)
    {
        var scope = IsStandbyReactionStackItem(behavior, item) && !string.IsNullOrWhiteSpace(behavior.StandbyReactionTargetScope)
            ? behavior.StandbyReactionTargetScope : PlayCardTargetScopeForBehavior(behavior);
        // Preserve target positions: "first friendly, second enemy" must not
        // silently shift when one target becomes illegal. Independent draw and
        // other untargeted instructions still resolve (CN 359.3.e.5-8).
        return item with { TargetObjectIds = item.TargetObjectIds.Select((id, index) =>
            IsLegalChosenCardTarget(state, item.ControllerId, id, index, item.TargetObjectIds, scope, behavior, allowUnavailableReference: true)
                && PermanentPlayHereTargetAllowed(state, item, behavior, id)
                ? id : string.Empty).ToArray() };
    }

    internal static IReadOnlyList<bool> CurrentTargetValidity(MatchState state, StackItemState item)
    {
        var effective = MaskTargetsFromPreviousGenerations(state, item);
        // Elder Dragon's targets belong to its play skill, which chooses by location and not by the scope of a card.
        if (item.LocationDamage is null && CardBehaviorRegistry.TryGetByEffectKind(item.EffectKind, out var behavior))
        {
            behavior = OptionalExperienceTargetDefinition(StandbyDefinition(behavior, item), item.OptionalCosts);
            effective = MaskTargetsNoLongerLegal(state, effective, behavior);
            // 355.11.b：单独就超限的目标不可能保留，其余目标仍由玩家在结算时取舍。
            if (behavior.MaxTotalTargetPower > 0)
                effective = effective with { TargetObjectIds = effective.TargetObjectIds.Select(id =>
                    id.Length > 0 && HasValidTotalTargetPower(state, behavior, [id]) ? id : string.Empty).ToArray() };
        }
        else if (item.TargetGenerations is not null && item.TargetObjectIds.Count > 0)
            effective = MaskSkillTargetsNoLongerLegal(state, item, effective);

        return item.TargetObjectIds.Select((objectId, index) =>
            !string.IsNullOrWhiteSpace(objectId)
            && string.Equals(effective.TargetObjectIds[index], objectId, StringComparison.Ordinal)).ToArray();
    }

    // CN 359.3.e.2: a skill checks its targets again when it resolves, so the chain marks the ones it would now ignore.
    // A damaged save is drawn as well before its errors are reported. There a skill that nobody controls, or whose
    // definition cannot be found, has no legal target.
    private static StackItemState MaskSkillTargetsNoLongerLegal(MatchState state, StackItemState item, StackItemState masked)
    {
        var confirmed = state.PlayerZones.ContainsKey(item.ControllerId) ? ConfirmedSkillTargets(state, item) : [];
        return masked with { TargetObjectIds = masked.TargetObjectIds.Select((id, index) => id.Length > 0
            && (confirmed?.Contains(id, StringComparer.Ordinal) ?? ActivatedTargetStillLegal(state, item, index)) ? id : string.Empty).ToArray() };
    }

    // An activated skill resolves with the check it was activated with. Any other item only needs the same object.
    private static bool ActivatedTargetStillLegal(MatchState state, StackItemState item, int index)
    {
        var (player, id) = (item.ControllerId, item.TargetObjectIds[index]);
        if (item.DestroyDeckPlay is not null) return IsDestroyDeckPlayTarget(state, item, id);
        if (item.BorrowedExhaust is { } borrowed)
            return BorrowedExhaustRules.Spec(state, borrowed) is { } spec
                && IsBorrowedExhaustTarget(state, player, id, spec, item.SourceObjectId, index);
        if (item.SimpleActivation?.LinkedAttribute is { } attribute) return IsLinkedAttributeTarget(state, player, id, attribute);
        if (item.EffectKind == P4ActivatedAbilityCatalog.ShadowStunAbilityEffectKind)
            return IsLegalShadowStunTarget(state, player, item.SourceObjectId, id, out _);
        if (item.EffectKind == P4ActivatedAbilityCatalog.GatekeeperMaduliMoveAbilityEffectKind)
            return IsSameMoveSource(state, item) && IsLegalGatekeeperMaduliMoveTarget(state, player, item.SourceObjectId, id);
        if (item.EffectKind == P4ActivatedAbilityCatalog.AzirSwiftSwapAbilityEffectKind)
            return ValidAzirMovement(state, item)
                && (index == 0 ? CanExecuteAzirMovement(state, item) : CanExecuteAzirAttachment(state, item));
        if (P4ActivatedAbilityCatalog.TryGetByEffectKind(item.EffectKind, out var ability))
            return item.SimpleActivation is not null ? IsSimpleAbilityTarget(state, player, item.SourceObjectId, id, ability)
                : item.TargetedPowerAbility is null || IsPowerAbilityTarget(state, player, id);
        return !TryGetLegendAbility(item.LegendFieldEffect?.AbilityId ?? item.LegendUnitEffect?.AbilityId
                ?? item.LegendUnitKeyword?.AbilityId ?? item.LegendAttachment?.AbilityId ?? item.LegendDuelMovement?.AbilityId
                ?? item.LegendEquipmentReady?.AbilityId ?? string.Empty, out var legend)
            || (index == 1 && legend.RequiresArmamentSecondTarget
                    ? IsValidLegendArmamentSecondTarget(state, player, item.TargetObjectIds[0], id, legend)
                : legend.RequiresAnyEquipmentTarget ? IsLegendEquipmentReadyTarget(state, player, id)
                : IsLegendFieldEffect(legend.EffectKind) ? IsLegendFieldTarget(state, player, id, legend)
                : legend.RequiresAnyUnitTarget ? IsLegendUnitEffectTarget(state, player, id, legend.RequiresBattlefieldTarget)
                : !legend.RequiresFriendlyUnitTarget || IsValidLegendAbilityTarget(state, player, id, legend));
    }

    private static bool IsLegalChosenCardTarget(MatchState state, string playerId, string objectId, int index,
        IReadOnlyList<string> targets, string scope, CardBehaviorDefinition behavior, bool allowUnavailableReference = false)
        => !string.IsNullOrWhiteSpace(objectId)
            && StandbyTargetAllowed(state, behavior, objectId, index)
            && IsTargetObjectInScope(state, playerId, objectId, scope, index, behavior.CanCounterAbilities)
            && IsSelectedBattlefieldTargetRelationAllowed(state, behavior, targets, index)
            && IsTargetPowerComparisonAllowed(state, playerId, behavior, targets, index)
            && IsArmamentTargetConditionAllowed(state, behavior, objectId, index)
            && IsTargetReferencedMovementRelationAllowed(state, playerId, behavior, targets, index, allowUnavailableReference)
            && IsMovementEquipmentRelationAllowed(state, playerId, behavior, targets, index)
            && TargetProtectionRules.IsLegalPlayCardSpellOrSkillTarget(state, playerId, behavior, objectId)
            && TemporaryUnitEffectRules.ThreatAllowsTarget(state, playerId, objectId, behavior)
            && IsVisibleFieldUnitPrimitiveTargetAllowed(state, behavior, objectId)
            && IsMainDeckLookTargetAllowed(state, playerId, objectId, index, behavior)
            && IsMainDeckTargetTagAllowed(state, objectId, index, behavior)
            && IsTargetRequiredTagAllowed(state, objectId, behavior)
            && IsTargetTagAllowed(state, objectId, behavior)
            && (!behavior.MovesFriendlyEquipmentToChosenBattlefield
                || index != 0 || IsFriendlyEquipmentMovementCandidate(state, playerId, objectId))
            && IsTargetManaCostAllowed(state, playerId, objectId, behavior)
            && EffectPlayPermanentTargetAllowed(state, objectId, behavior)
            && IsStackItemTargetConditionAllowed(state, playerId, objectId, index, targets, behavior)
            && IsTargetPowerAllowed(state, objectId, behavior)
            && (!behavior.RequiresMovementThisTurn
                || state.CardObjects.TryGetValue(objectId, out var moved) && moved.MovementCountThisTurn > 0);
}
