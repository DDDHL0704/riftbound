using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    internal const string CombatMightDamageKind = "COMBAT_SOURCE_MIGHT_DAMAGE";
    internal const string CombatKeywordDoubleKind = "COMBAT_KEYWORD_DOUBLE";
    private static readonly string[] CombatMightKinds = ["COMBAT_MIGHT", CombatMightDamageKind, CombatKeywordDoubleKind];
    private static TriggerSpec? CombatMightSpec(string? cardNo, string kind = "COMBAT_MIGHT")
        => SourceUnitPlayedTriggerSpecRules.TriggersForCard(cardNo).FirstOrDefault(t =>
            (t.Timing == TriggerTimings.UnitAttackOrDefend
                || kind == CombatMightDamageKind && t.Timing == TriggerTimings.UnitAttack)
            && (kind == CombatKeywordDoubleKind ? t.Kind == TriggerKinds.UnitAttackOrDefendDoubleFriendlyKeywordHere
                && t.TargetScope == TriggerTargetScopes.FriendlyUnitHere && t.Duration == "UNTIL_END_OF_TURN"
                && t.GrantedKeyword == CardCombatKeywordNames.Steadfast
                : t.TargetScope == TriggerTargetScopes.EnemyUnitHere
            && (kind == CombatMightDamageKind ? IsSupportedCombatSourceDamage(t)
                : t.Kind == TriggerKinds.UnitAttackOrDefendPowerModifier && t.Duration == "UNTIL_END_OF_TURN"
                    && t.PowerDelta is < 0 && t.MinimumPowerAfterModifier is > 0)));

    private static string CombatDamageChoiceReason(string cardNo)
    {
        var damage = CombatMightSpec(cardNo, CombatMightDamageKind) switch
        {
            { DamageSourceKeyword: { } keyword } => $"按来源的{keyword}数值造成伤害",
            { DamageAmount: { } amount } => $"造成{amount}点伤害",
            _ => "按来源当前战力造成伤害"
        };
        return $"选择此处一名敌方单位。确认目标和法盾费用后开放响应，结算时{damage}。";
    }

    private static bool IsSupportedCombatSourceDamage(TriggerSpec spec)
        => spec.Kind switch {
            TriggerKinds.UnitAttackSourceMightDamage => spec.Timing == TriggerTimings.UnitAttack,
            TriggerKinds.UnitAttackOrDefendSourceMightDamage => spec.Timing == TriggerTimings.UnitAttackOrDefend,
            TriggerKinds.UnitAttackSourceKeywordDamage => spec.Timing == TriggerTimings.UnitAttack
                && spec.DamageSourceKeyword is CardCombatKeywordNames.Assault or CardCombatKeywordNames.Steadfast
                && spec.DamageAmount is null && spec.Optional != true,
            TriggerKinds.UnitAttackFixedDamage => spec.Timing == TriggerTimings.UnitAttack
                && spec.DamageAmount is > 0 && spec.DamageSourceKeyword is null && spec.Optional != true,
            _ => false
        };

    private static TriggerQueueItemState[] CaptureCombatMightTriggers(MatchState state, IEnumerable<string> participants,
        string battlefield, string timing, string? returnFocusPlayer = null, IEnumerable<string>? attackers = null)
    {
        var attacking = (attackers ?? []).ToHashSet(StringComparer.Ordinal);
        var queue = new List<TriggerQueueItemState>();
        foreach (var id in participants.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)) {
            if (!state.CardObjects.TryGetValue(id, out var source) || !IsFaceUpNonStandbyUnit(source)) continue;
            foreach (var instance in AttachedRuleTextRules.Instances(state, source)) {
              foreach (var kind in CombatMightKinds) {
                if (CombatMightSpec(instance.CardNo, kind) is not { } spec
                    || spec.Timing == TriggerTimings.UnitAttack && !attacking.Contains(id)) continue;
                var context = new FieldTriggerContext(instance.CardNo, kind, source.ObjectGeneration,
                    battlefield, returnFocusPlayer) {
                    SourceLocation = new(source.ControllerId!, "BATTLEFIELD", battlefield), Origin = instance.Origin,
                    SourceTokenFactoryCardNo = IsTokenObject(source) ? source.TokenFactoryCardNo ?? source.CardNo : null };
                var prefix = kind == CombatKeywordDoubleKind ? "combat-keyword-double"
                    : kind == CombatMightDamageKind ? "combat-might-damage" : "combat-might";
                var triggerId = StackObjectRules.TriggerId(prefix, state.Tick + 1, new { source = id, abilityInstance = instance.Id });
                queue.Add(new(triggerId, source.ControllerId!, id,
                    FieldTriggerEffect, "BATTLE_ROLES_ESTABLISHED", timing) { FieldContext = context });
              }
            }
        }
        queue.AddRange(CaptureAttackAreaDamageTriggers(state, participants, battlefield, timing, returnFocusPlayer, combatRoles: true));
        return queue.ToArray();
    }

    private static ObjectLocationState? CombatMightSourceLocation(MatchState state, string sourceId, long generation)
        => state.CardObjects.TryGetValue(sourceId, out var source) && source.ObjectGeneration == generation
            && IsObjectOnField(state.PlayerZones, sourceId) && state.ObjectLocations.TryGetValue(sourceId, out var location)
            && location.Zone is "BASE" or "BATTLEFIELD" ? location : null;

    private static ObjectLocationState? CombatMightHere(MatchState state, StackItemState item)
        => CombatMightSourceLocation(state, item.SourceObjectId, item.FieldContext!.SourceGeneration);

    private static bool IsCombatMightTargetHere(MatchState state, StackItemState item, string id)
        => IsWhereSourceIs(state, item.SourceObjectId, item.FieldContext!.SourceGeneration, id);

    // CN 359.3.f.2 / 359.3.e.12: "here" is where this same source is when the instruction is carried out;
    // a source that has left the field has no place to refer to.
    private static bool IsWhereSourceIs(MatchState state, string sourceId, long generation, string id)
        => CombatMightSourceLocation(state, sourceId, generation) is { } here
            && state.ObjectLocations.TryGetValue(id, out var at) && at.Zone == here.Zone
            && (here.Zone == "BASE" ? at.PlayerId == here.PlayerId : at.BattlefieldObjectId == here.BattlefieldObjectId);

    private static ResolutionResult RecordCombatMightSourceLocations(MatchState before, ResolutionResult result)
    {
        if (!result.Accepted) return result;
        FieldTriggerContext? Update(string sourceId, FieldTriggerContext? context)
        {
            if (context is not { Kind: "COMBAT_MIGHT" or CombatMightDamageKind or CombatKeywordDoubleKind or "STANDBY_DEFEND" or "ATTACK_DECK_PLAY" or AttackGraveyardBanishKind or AttackAreaDamageKind or EmpoweredAttackDestroyKind or AttackWeaponDamageKind or AttackRallyKind or DisarmKind }) return context;
            var location = CombatMightSourceLocation(result.State, sourceId, context.SourceGeneration)
                ?? CombatMightSourceLocation(before, sourceId, context.SourceGeneration);
            return location is null || location == context.SourceLocation ? context : context with { SourceLocation = location };
        }
        var state = result.State with {
            StackItems = result.State.StackItems.Select(i => i.FieldContext is not { Kind: "COMBAT_MIGHT" or CombatMightDamageKind or CombatKeywordDoubleKind or "STANDBY_DEFEND" or "ATTACK_DECK_PLAY" or AttackGraveyardBanishKind or AttackAreaDamageKind or EmpoweredAttackDestroyKind or AttackWeaponDamageKind or AttackRallyKind or DisarmKind } ? i
                : i with { FieldContext = Update(i.SourceObjectId, i.FieldContext) }).ToArray(),
            TriggerQueue = result.State.TriggerQueue.Select(t => t.FieldContext is not { Kind: "COMBAT_MIGHT" or CombatMightDamageKind or CombatKeywordDoubleKind or "STANDBY_DEFEND" or "ATTACK_DECK_PLAY" or AttackGraveyardBanishKind or AttackAreaDamageKind or EmpoweredAttackDestroyKind or AttackWeaponDamageKind or AttackRallyKind or DisarmKind } ? t
                : t with { FieldContext = Update(t.SourceObjectId, t.FieldContext) }).ToArray() };
        return result with { State = state, Snapshots = ResolutionResult.BuildSnapshots(state), Prompts = BuildCorePrompts(state) };
    }

    internal static bool ValidFieldContextState(MatchState state, FieldTriggerContext context, string sourceId,
        string controller, string effect, string? cardNo = null, ObjectLocationState? resolvedLocation = null)
    {
        if (!ValidFieldContext(context, effect, cardNo)) return false;
        if (context.Kind is "SECOND_DRAW" or "DEFEND")
            return AttachedRuleTextRules.ValidCaptured(state, context.Origin, sourceId, context.SourceGeneration, context.CardNo);
        if (context.Kind == BattlefieldUnitReturnKind)
            return ValidBattlefieldUnitReturnSource(state, context, sourceId, controller);
        if (IsBattlefieldUnitPlayKind(context.Kind))
            return ValidBattlefieldUnitPlayState(state, context, sourceId, controller, effect, cardNo);
        if (context.Kind == BombDestructionKind) return ValidBombDestructionSource(state, context, sourceId, controller);
        if (context.Kind == EquipmentDeathReturnKind) return ValidEquipmentDeathSource(state, context, sourceId, controller);
        if (context.SourceTokenFactoryCardNo is { } factory
            && !state.HadType(sourceId, context.SourceGeneration, factory,
                atTick: context.Disarm?.CapturedTick ?? context.SelfAction?.CapturedTick ?? context.AttackMightDamage?.CapturedTick
                    ?? context.EmpoweredTransition?.CapturedTick ?? context.PaidUnitTrigger?.CapturedTick
                    ?? context.StunObserver?.CapturedTick ?? context.RecycledBoon?.CapturedTick)) return false;
        if (context.Kind == DisarmKind) return ValidDisarmSource(state, context, sourceId, controller);
        if (context.Kind == SelfActionPowerKind) return ValidSelfActionSource(state, context, sourceId, controller);
        if (context.Kind == AttackMightDamageKind) return ValidAttackMightDamageSource(state, context, sourceId, controller);
        if (BattleLimitedMarkers.Kind(context.Kind)) return ValidBattleLimitedContextState(state, context, sourceId, controller, effect, cardNo);
        if (IsStunObserverKind(context.Kind)) return ValidStunObserverSource(state, context, sourceId, controller);
        if (context.Kind == EmpoweredBanishKind) return ValidEmpoweredBanishSource(state, context, sourceId, controller);
        if (IsPaidUnitTriggerKind(context.Kind)) return ValidPaidUnitStunSource(state, context, sourceId, controller);
        if (context.Kind == AttackAreaDamageKind && !ValidAttackAreaCondition(state, context, sourceId, controller)) return false;
        if (context.Kind == EmpoweredAttackDestroyKind && !ValidEmpoweredAttackCondition(state, context, sourceId, controller)) return false;
        if (context.Kind == "RECYCLE_BOON") return ValidRecycledBoonSource(state, context, sourceId, controller);
        if (context.Kind == "ENEMY_ATTACK_MIGHT")
            return ValidEnemyAttackMightState(state, context, sourceId, controller);
        if (context.Kind is not ("COMBAT_MIGHT" or CombatMightDamageKind or CombatKeywordDoubleKind or "STANDBY_DEFEND" or "ATTACK_DECK_PLAY" or AttackGraveyardBanishKind or AttackAreaDamageKind or EmpoweredAttackDestroyKind or AttackWeaponDamageKind or AttackRallyKind or DisarmKind)) return true;
        if (string.IsNullOrWhiteSpace(sourceId) || !state.Seats.ContainsKey(controller)
            || !ValidCapturedFieldSource(state, context, sourceId)
            || context.ReturnFocusPlayerId is not null && !state.Seats.ContainsKey(context.ReturnFocusPlayerId)
            || BattlefieldLocalRules.Battlefield(state, context.BattlefieldId) is null
            || context.SourceLocation is not { } location || !state.Seats.ContainsKey(location.PlayerId)
            || !(location.Zone == "BASE" && location.BattlefieldObjectId is null
                || location.Zone == "BATTLEFIELD" && BattlefieldLocalRules.Battlefield(state, location.BattlefieldObjectId) is not null)
            || !AttachedRuleTextRules.ValidCaptured(state, context.Origin, sourceId, context.SourceGeneration, context.CardNo)) return false;
        return (resolvedLocation ?? CombatMightSourceLocation(state, sourceId, context.SourceGeneration)) is not { } current
            || current == context.SourceLocation;
    }

    private static bool ValidCapturedFieldSource(MatchState state, FieldTriggerContext context, string sourceId)
    {
        if (context.SourceCeasedToExist)
            return !state.CardObjects.ContainsKey(sourceId)
                && TryReadBattleResponseDeclarationContext(state, context.BattlefieldId!, out var battle)
                && battle.CeasedTokens?.TryGetValue(sourceId, out var token) == true
                && token.Generation == context.SourceGeneration && token.FactoryCardNo == context.SourceTokenFactoryCardNo;
        return state.CardObjects.TryGetValue(sourceId, out var source) && source.ObjectGeneration >= context.SourceGeneration
            // A printed trigger keeps its own text if the same unit becomes a copy in response (355.9.c, 479.1.b).
            && (context.Origin is not null || source.ObjectGeneration != context.SourceGeneration
                || CopyFaceTimeline.Valid(state, source) && CopyFaceTimeline.OriginalFace(source) == context.CardNo)
            && (context.SourceTokenFactoryCardNo is null ? !IsTokenObject(source)
                : IsTokenObject(source) && (source.TokenFactoryCardNo ?? source.CardNo) == context.SourceTokenFactoryCardNo);
    }
}
