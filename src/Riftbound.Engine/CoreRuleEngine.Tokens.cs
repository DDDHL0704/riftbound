using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial record MatchState
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, int>? LastTokenNumbers { get; init; }
}

public sealed partial class CoreRuleEngine
{
    private static bool IsTokenObject(CardObjectState card) =>
        TokenObjectRules.IsToken(card);

    private static ResolutionResult FinalizeTokenDepartures(MatchState before, ResolutionResult result)
    {
        if (!result.Accepted) return result;
        result = RetireTurnBattleWinRewardsForTokenDeparture(before, result);
        var departed = before.CardObjects.Where(e => IsTokenObject(e.Value)
            && !result.State.CardObjects.ContainsKey(e.Key)).Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
        if (departed.Count == 0) return result;
        StackItemState BindSimpleSource(StackItemState item)
        {
            if (item.SimpleActivation is not { CeasedSource: null } activation
                || !departed.Contains(activation.Source.ObjectId)
                || before.CardObjects[activation.Source.ObjectId] is not { } source
                || source.ObjectGeneration != activation.Source.Generation
                // Costs or cleanup can remove a token during the command that
                // confirms its skill. Its prior object is still the witness,
                // but that new skill must be checked at its confirmation tick.
                || !ValidSimpleActivation(before with { Tick = result.State.Tick }, item)) return item;
            return item with { SimpleActivation = activation with {
                CeasedSource = new(source.TokenFactoryCardNo ?? source.CardNo!, result.State.Tick) {
                    SourceFaceRevision = activation.SourceFaceRevision } } };
        }
        CeasedRecycledBoonSource CaptureBoonSource(string sourceId, FieldTriggerContext context, RecycledCardBoonOrigin boon)
        {
            var source = before.CardObjects[sourceId];
            var revision = context.Origin?.FaceRevision ?? boon.FaceRevision;
            var capturedTick = context.Origin?.CapturedTick ?? boon.CapturedTick;
            return new(new(sourceId, context.SourceGeneration), context.SourceTokenFactoryCardNo!, result.State.Tick,
                CopyFaceTimeline.FaceAt(source, revision, capturedTick) ?? string.Empty, revision, capturedTick);
        }
        FieldTriggerContext? Invalidate(string sourceId, FieldTriggerContext? context) =>
            context is { Kind: EquipmentDeathReturnKind, EquipmentDestruction: { } equipmentDeath }
                && departed.Contains(sourceId) && before.CardObjects[sourceId].ObjectGeneration == context.SourceGeneration
                && context.SourceTokenFactoryCardNo == before.CardObjects[sourceId].TokenFactoryCardNo
                ? context with { SourceCeasedToExist = true, EquipmentDestruction = equipmentDeath with {
                    CeasedSource = new(result.State.Tick, context.Origin?.CardNo
                        ?? CopyFaceTimeline.FaceAt(before.CardObjects[sourceId], equipmentDeath.SourceFaceRevision, equipmentDeath.CapturedTick) ?? string.Empty) } }
                :
            context is { Kind: PaidUnitStunKind or PaidUnitDestroyKind, PaidUnitTrigger: { } paid }
                && departed.Contains(sourceId) && before.CardObjects[sourceId].ObjectGeneration == context.SourceGeneration
                && context.SourceTokenFactoryCardNo == before.CardObjects[sourceId].TokenFactoryCardNo
                ? context with { SourceCeasedToExist = true, PaidUnitTrigger = paid with {
                    CeasedSource = new(result.State.Tick, context.Origin?.CardNo
                        ?? CopyFaceTimeline.FaceAt(before.CardObjects[sourceId], paid.FaceRevision, paid.CapturedTick) ?? string.Empty) } }
                : context is { StunObserver: { } stun }
                && IsStunObserverKind(context.Kind) && departed.Contains(sourceId)
                && before.CardObjects[sourceId].ObjectGeneration == context.SourceGeneration
                && context.SourceTokenFactoryCardNo == before.CardObjects[sourceId].TokenFactoryCardNo
                ? context with { SourceCeasedToExist = true, StunObserver = stun with {
                    CeasedSource = new(result.State.Tick, context.Origin?.CardNo
                        ?? CopyFaceTimeline.FaceAt(before.CardObjects[sourceId], stun.SourceFaceRevision, stun.CapturedTick) ?? string.Empty) } }
                : context is { Kind: SelfActionPowerKind, SelfAction: { } action }
                && departed.Contains(sourceId) && before.CardObjects[sourceId].ObjectGeneration == context.SourceGeneration
                && context.SourceTokenFactoryCardNo == before.CardObjects[sourceId].TokenFactoryCardNo
                ? context with { SourceCeasedToExist = true, SelfAction = action with {
                    CeasedSource = new(result.State.Tick, context.Origin?.CardNo
                        ?? CopyFaceTimeline.FaceAt(before.CardObjects[sourceId], action.FaceRevision, action.CapturedTick) ?? string.Empty) } }
                : context is { Kind: AttackMightDamageKind, AttackMightDamage: { } attack }
                && departed.Contains(sourceId) && before.CardObjects[sourceId].ObjectGeneration == context.SourceGeneration
                && context.SourceTokenFactoryCardNo == before.CardObjects[sourceId].TokenFactoryCardNo
                ? context with { SourceCeasedToExist = true, AttackMightDamage = attack with {
                    CeasedSource = new(result.State.Tick, context.Origin?.CardNo
                        ?? CopyFaceTimeline.FaceAt(before.CardObjects[sourceId], attack.FaceRevision, attack.CapturedTick) ?? string.Empty) } }
                : context is { Kind: EmpoweredBanishKind, EmpoweredTransition: { } birth }
                && departed.Contains(sourceId) && before.CardObjects[sourceId].ObjectGeneration == context.SourceGeneration
                && context.SourceTokenFactoryCardNo == before.CardObjects[sourceId].TokenFactoryCardNo
                ? context with { SourceCeasedToExist = true, EmpoweredTransition = birth with {
                    CeasedSource = new(result.State.Tick, context.Origin?.CardNo
                        ?? CopyFaceTimeline.FaceAt(before.CardObjects[sourceId], birth.FaceRevision, birth.CapturedTick) ?? string.Empty) } }
                : context is { Kind: "RECYCLE_BOON", RecycledBoon: { } origin }
                && departed.Contains(sourceId) && before.CardObjects[sourceId].ObjectGeneration == context.SourceGeneration
                && context.SourceTokenFactoryCardNo == before.CardObjects[sourceId].TokenFactoryCardNo
                ? context with { SourceCeasedToExist = true, RecycledBoon = origin with {
                    CeasedSource = CaptureBoonSource(sourceId, context, origin) } }
                : context is { Kind: "COMBAT_MIGHT" or CombatMightDamageKind or CombatKeywordDoubleKind or "STANDBY_DEFEND" or "ATTACK_DECK_PLAY" or AttackGraveyardBanishKind or AttackAreaDamageKind or EmpoweredAttackDestroyKind or AttackWeaponDamageKind or AttackRallyKind or DisarmKind or BattleLimitedMarkers.DoubleAttack or BattleLimitedMarkers.DoubleDefend }
                && departed.Contains(sourceId) && before.CardObjects[sourceId].ObjectGeneration == context.SourceGeneration
                && context.SourceTokenFactoryCardNo == (before.CardObjects[sourceId].TokenFactoryCardNo ?? before.CardObjects[sourceId].CardNo)
                ? context with { SourceCeasedToExist = true }
                : context is { Kind: "ENEMY_ATTACK_MIGHT", AffectedUnit: { } affected }
                && departed.Contains(affected.ObjectId) && before.CardObjects[affected.ObjectId].ObjectGeneration == affected.Generation
                ? context with { AffectedUnitCeasedToExist = true } : context;
        // CN 186.1, 355.9.c: the token disappears. Capture its last identity at departure
        // for both pending movement skills and modifiers that have already resolved.
        CeasedSelfAbilitySource? DepartingSource(string id, string cardNo)
        {
            var source = before.CardObjects[id];
            var factory = source.TokenFactoryCardNo ?? source.CardNo;
            return P6TokenFactoryCatalog.IsUnitTokenFactory(factory)
                ? new(new(id, source.ObjectGeneration), cardNo, source.CopyFaceTransitions?.Count ?? 0,
                    result.State.Tick, factory!, result.State.Tick) : null;
        }
        MovementObserverContext? BindMovement(string id, MovementObserverContext? movement)
            => movement is { Kind: TriggerKinds.UnitMovedOtherFriendlyPowerModifier, CeasedSource: null }
                && departed.Contains(id) && before.CardObjects[id].ObjectGeneration == movement.SourceGeneration
                ? movement with { CeasedSource = DepartingSource(id, movement.CardNo) } : movement;
        var state = result.State with { ObjectLocations = result.State.ObjectLocations
            .Where(e => !departed.Contains(e.Key)).ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal),
            StackItems = result.State.StackItems.Select(i => BindSimpleSource(i with {
                StandbyObserver = MarkCeasedStandbyUnit(before, result.State, departed, i.StandbyObserver),
                MovementObserver = BindMovement(i.SourceObjectId, i.MovementObserver),
                FieldContext = Invalidate(i.SourceObjectId, i.FieldContext),
                HeldContext = MarkCeasedUnitHeld(before, departed, i.SourceObjectId, i.HeldContext) })).ToArray(),
            PendingEffectPlay = result.State.PendingEffectPlay is { } pending
                ? pending with { Parent = BindSimpleSource(pending.Parent) } : null,
            TriggerQueue = result.State.TriggerQueue.Select(t => t with {
                StandbyObserver = MarkCeasedStandbyUnit(before, result.State, departed, t.StandbyObserver),
                MovementObserver = BindMovement(t.SourceObjectId, t.MovementObserver),
                FieldContext = Invalidate(t.SourceObjectId, t.FieldContext),
                HeldContext = MarkCeasedUnitHeld(before, departed, t.SourceObjectId, t.HeldContext) }).ToArray() };
        bool NeedsReceipt(PowerModifierLedgerEntry modifier)
            => modifier.CeasedSource is null && modifier.SourceObjectId is { } id && modifier.SourceCardNo is not null
                && departed.Contains(id) && modifier.TokenSourceGeneration == before.CardObjects[id].ObjectGeneration;

        Dictionary<string, CardObjectState>? updated = null;
        foreach (var (target, card) in state.CardObjects)
        {
            var modifiers = card.UntilEndOfTurnPowerModifiers;
            if (modifiers.Count == 0 || !modifiers.Any(NeedsReceipt)) continue;
            updated ??= state.CardObjects.ToDictionary();
            updated[target] = card with { UntilEndOfTurnPowerModifiers = modifiers.Select(m =>
                NeedsReceipt(m) ? m with { CeasedSource = DepartingSource(m.SourceObjectId!, m.SourceCardNo!) } : m).ToArray() };
        }
        if (updated is not null) state = state with { CardObjects = updated };
        // Preserve the originally declared participant identities. The current
        // resolution's before-state proves these missing objects were tokens;
        // recovery never invents a live unit to replace a ceased participant.
        var participants = new Dictionary<string, CardObjectState>(state.CardObjects);
        foreach (var id in departed) participants[id] = before.CardObjects[id];
        if (TryReadBattleResponseDeclarationContext(state with { CardObjects = participants }, string.Empty, out var context)) {
            var ceased = context.CeasedTokens?.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal)
                ?? new Dictionary<string, CeasedBattleToken>(StringComparer.Ordinal);
            foreach (var id in departed.Order(StringComparer.Ordinal))
                if (context.AttackerObjectIds.Concat(context.DefenderObjectIds).Contains(id, StringComparer.Ordinal))
                    ceased[id] = new(before.CardObjects[id].TokenFactoryCardNo ?? before.CardObjects[id].CardNo!, before.CardObjects[id].ObjectGeneration);
            if (ceased.Count > 0)
                state = state with { UntilEndOfTurnEffects = SetBattleResponseDeclarationContextMarker(state.UntilEndOfTurnEffects,
                    BuildBattleResponseDeclarationContextMarker(context.BattlefieldId, context.AttackerObjectIds, context.DefenderObjectIds,
                        context.OptionalCosts, context.InitialFocusPlayerId, context.InitialAttackingPlayerId,
                        context.CombatStarted, context.InitialRolesEstablished, ceased, context.PublicObjectBindings)) };
        }
        state = RecordCeasedShowcaseTokens(before, state, departed);
        state = RecordCeasedSourceBoonMight(before, state, departed);
        state = RecordCeasedSelfAbilitySources(before, state, departed);
        state = RecordCeasedDisarmContributions(before, state, departed);
        var events = result.Events.ToList();
        foreach (var id in departed.Order(StringComparer.Ordinal))
            if (!events.Any(e => e.Kind == "TOKEN_CEASED_TO_EXIST"
                && e.Payload.TryGetValue("targetObjectId", out var target) && Equals(target, id)))
                events.Add(new("TOKEN_CEASED_TO_EXIST", "离场指示物消失", new Dictionary<string, object?>
                    { ["targetObjectId"] = id, ["cardNo"] = before.CardObjects[id].CardNo }));
        return result with { State = state, Events = events,
            Snapshots = ResolutionResult.BuildSnapshots(state), Prompts = BuildCorePrompts(state) };
    }
}
