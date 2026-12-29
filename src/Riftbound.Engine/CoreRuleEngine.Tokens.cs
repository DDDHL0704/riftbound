using System.Text.Json.Serialization;
using Riftbound.Contracts;

namespace Riftbound.Engine;

// CN 186.1, 355.9.c. Only the last known identity survives, never a targetable object.
public sealed record TurnTokenDeparture(long Generation, string TokenFactoryCardNo, string CardNo,
    int TurnNumber, long DepartedTick, IReadOnlyList<CopyFaceTransition>? FaceTransitions, bool WasUnit, bool WasEquipment)
{
    internal bool Valid(MatchState state, string id)
        => !string.IsNullOrWhiteSpace(id) && !state.CardObjects.ContainsKey(id)
            && TurnNumber == state.TurnNumber && DepartedTick > 0 && DepartedTick <= state.Tick && Generation >= 0
            && P6TokenFactoryCatalog.IsTokenFactory(TokenFactoryCardNo)
            && CopyFaceTimeline.Valid(DepartedTick, Generation, TokenFactoryCardNo, CardNo, FaceTransitions);
}

public sealed partial record MatchState
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, int>? LastTokenNumbers { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, TurnTokenDeparture>? DepartedTokensThisTurn { get; init; }

    private TurnTokenDeparture? Departure(string id, long? generation, string? factory)
        => DepartedTokensThisTurn?.GetValueOrDefault(id) is { } token && token.Valid(this, id)
            && (factory is null || factory == token.TokenFactoryCardNo)
            && (generation is null || generation == token.Generation) ? token : null;

    internal TurnTokenDeparture? FindTokenDeparture(string id, string? face, long? generation, string? factory)
        => Departure(id, generation, factory) is { } token
            && (token.CardNo == face || token.FaceTransitions?.Any(change => change.FromCardNo == face) == true)
            ? token : null;

    // CN 178.2–3, 479.1–2. The factory identifies the token. Its effective types include later transformations.
    internal bool TokenHadType(string id, long generation, string factory, string type = CardObjectTags.UnitCard)
    {
        // Only validate an existing binding here. A response can replace the unit face after selection;
        // target legality at resolution still requires the current type (CN 359.3.e.12).
        static bool EarlierUnitFace(IReadOnlyList<CopyFaceTransition>? changes)
            => changes?.Any(change => change is not null && CopyCharacteristics.IsUnitFace(change.FromCardNo)) == true;

        if (CardObjects.TryGetValue(id, out var card))
            return card.ObjectGeneration == generation && TokenObjectRules.IsToken(card)
                && (card.TokenFactoryCardNo ?? card.CardNo) == factory
                && (card.Tags.Contains(type) || type == CardObjectTags.UnitCard && EarlierUnitFace(card.CopyFaceTransitions));
        return Departure(id, generation, factory) is { } token && type switch {
            CardObjectTags.UnitCard => token.WasUnit || EarlierUnitFace(token.FaceTransitions),
            CardObjectTags.EquipmentCard => token.WasEquipment,
            _ => P6TokenFactoryCatalog.TryGetByCardNo(factory, out var definition) && definition.Tags.Contains(type)
        };
    }

    internal bool MatchesUnitTarget(string id, long generation, string? factory)
        => factory is not null ? TokenHadType(id, generation, factory)
            : CardObjects.TryGetValue(id, out var target) && generation <= target.ObjectGeneration
                && (generation != target.ObjectGeneration || !TokenObjectRules.IsToken(target));

    internal bool WasUnitToken(string id, string? face, long? generation = null, string? factory = null, long? departedTick = null)
        => FindTokenDeparture(id, face, generation, factory) is { } token
            // A copied unit skill can outlive a subsequent change of face.
            && (token.WasUnit || token.CardNo != face && CopyCharacteristics.IsUnitFace(face))
            && (departedTick is null || token.DepartedTick == departedTick);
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
        var history = result.State.DepartedTokensThisTurn?.ToDictionary() ?? new(StringComparer.Ordinal);
        if (before.TurnNumber == result.State.TurnNumber)
            foreach (var id in departed)
            {
                var token = before.CardObjects[id];
                history.TryAdd(id, new(token.ObjectGeneration, CopyFaceTimeline.OriginalFace(token)!,
                    AttachedRuleTextRules.Face(token)!, before.TurnNumber, result.State.Tick, token.CopyFaceTransitions,
                    token.Tags.Contains(CardObjectTags.UnitCard), token.Tags.Contains(CardObjectTags.EquipmentCard)));
            }
        var state = result.State with {
            DepartedTokensThisTurn = history.Count == 0 ? null : history,
            ObjectLocations = result.State.ObjectLocations
            .Where(e => !departed.Contains(e.Key)).ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal),
            StackItems = result.State.StackItems.Select(i => BindSimpleSource(i with {
                StandbyObserver = MarkCeasedStandbyUnit(before, result.State, departed, i.StandbyObserver),
                FieldContext = Invalidate(i.SourceObjectId, i.FieldContext),
                HeldContext = MarkCeasedUnitHeld(before, departed, i.SourceObjectId, i.HeldContext) })).ToArray(),
            PendingEffectPlay = result.State.PendingEffectPlay is { } pending
                ? pending with { Parent = BindSimpleSource(pending.Parent) } : null,
            TriggerQueue = result.State.TriggerQueue.Select(t => t with {
                StandbyObserver = MarkCeasedStandbyUnit(before, result.State, departed, t.StandbyObserver),
                FieldContext = Invalidate(t.SourceObjectId, t.FieldContext),
                HeldContext = MarkCeasedUnitHeld(before, departed, t.SourceObjectId, t.HeldContext) }).ToArray() };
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
