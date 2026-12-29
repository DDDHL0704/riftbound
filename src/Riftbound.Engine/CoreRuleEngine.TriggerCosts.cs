using System.Text.Json.Serialization;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed record TriggerCostReceipt(ObjectBinding Source, ObjectBinding? Discarded = null, int Power = 0, int Mana = 0,
    ObjectBinding? DestructionTarget = null, ObjectBinding? Banished = null, bool SourceWasBanished = false,
    IReadOnlyList<ObjectBinding>? DestroyedPermanents = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SourceWasRecycled { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObjectBinding? ConsumedBoon { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObjectBinding? ReturnedUnit { get; init; }
}

public sealed partial class CoreRuleEngine
{
    internal const string TriggerCostWindow = "TRIGGER_COST_CONFIRMATION";
    internal const string OptionalTriggerWindow = "TRIGGER_OPTIONAL_CONFIRMATION";
    private sealed record LeadingCost(bool Exhaust = false, bool Discard = false, int Power = 0, int Mana = 0, bool DestroyLocalUnit = false, string? PowerTrait = null, bool BanishSelf = false,
        int DestroyPermanents = 0, bool BanishGraveyardCard = false, bool ConsumeBoon = false, bool DestroySelf = false, bool RecycleOtherUnit = false,
        string? DestroyPermanentsRequiredTag = null, bool ConsumeBoonFromUnitsOnly = false,
        bool RecycleSelf = false);

    private static bool HasFieldSourceExhaustCost(StackItemState item)
        => HasMovedEnemyStunCost(item) || HasDeathObserverExhaustCost(item)
            || item.UnitEvent is { } context && SelectedUnitEventSpec(context)?.LeadingSourceExhaust == true;

    // CN 204.1.c: leading instruction costs are paid while confirming a trigger,
    // before responses. A paid receipt follows the captured stack item, not its live source.
    private static bool HasPlayGraveyardBanishCost(StackItemState item) => item.SourceConfirmed
        && CardBehaviorRegistry.TryGetByCardNo(item.CardNo, out var behavior) && behavior.PlayTriggerBanishesGraveyardCardAsCost
        && item.EffectKind == behavior.EffectKind && TargetEffectAdditionalCostPaid(behavior, item.OptionalCosts);

    private static bool HasGraveyardConquestDiscardCost(StackItemState item)
        => item.UnitConquestReturn is { OriginZone: TriggerZones.Graveyard } context
            && UnitConquestReturnSpec(context.CardNo) is { } spec
            && UnitConquestTriggerSpecRules.IsGraveyardConquestDiscardReturnSelfTrigger(spec);

    private static LeadingCost? LeadingTriggerCost(StackItemState item)
        => BattlefieldConquestManaCost(item) is > 0 and var conquestMana ? new(Mana: conquestMana)
        : IsOptionalConquestDiscard(item) || IsOptionalDeckReveal(item) ? new()
        : HasRecycleOtherUnitCost(item) ? new(RecycleOtherUnit: true)
        : BattlefieldConquestReturnsUnitAsCost(item) ? new(Mana: BattlefieldConquestSpec(item.CardNo)?.ManaCost ?? 0)
        : item.FieldContext is { Kind: BattlefieldUnitReturnKind } returned
            && BattlefieldUnitReturnSpec(returned.CardNo)?.ManaCost is > 0 and var returnMana ? new(Mana: returnMana)
        : item.FieldContext?.Kind == BattlefieldEntryBoonKind ? new(Mana: 1) : item.FieldContext?.Kind == StunMoveSourceKind ? new() : HasLastBreathSourceRecycleCost(item) ? new(RecycleSelf: true) : HasGraveyardConquestDiscardCost(item) ? new(Discard: true) : HasDeathObserverExhaustCost(item) ? new(Exhaust: true) : HasMovedEnemyStunCost(item) ? new(Exhaust: true) : item.BattlefieldConquestConsumeBoon is { } boon && BattlefieldConquestConsumeBoonDefinition(boon.CardNo) is not null ? new(ConsumeBoon: true) : item.UnitConquestReturn is { } unitReturn && UnitConquestReturnSpec(unitReturn.CardNo) is { } returnSpec ? new(Mana: returnSpec.ManaCost ?? 0) : item.FieldContext?.Kind == EquipmentDeathReturnKind ? new(Mana: EquipmentDeathReturnSpecs.Value[item.FieldContext.CardNo].ManaCost ?? 0) : HasPlayGraveyardBanishCost(item) ? new(BanishGraveyardCard: true) : item.UnitEvent is { } boonEvent && SelectedUnitEventSpec(boonEvent) is { LeadingConsumeBoon: true } ? new(ConsumeBoon: true, ConsumeBoonFromUnitsOnly: true) : item.UnitEvent is { } optional && (IsOptionalUnitEventDraw(optional) || IsOptionalArmamentPlayEvent(optional) || IsOptionalBoonConsumption(optional)) ? new() : item.UnitEvent is { } exhausting && SelectedUnitEventSpec(exhausting) is { LeadingSourceExhaust: true } exhaustSpec ? new(Exhaust: true,
            Power: exhaustSpec.LeadingPowerCost, Mana: exhaustSpec.LeadingManaCost, PowerTrait: exhaustSpec.LeadingPowerTrait) : item.UnitEvent is { } sacrifice && SelectedUnitEventSpec(sacrifice) is { LeadingDestroyOtherFriendlyPermanents: > 0 } sacrificeSpec ? new(DestroyPermanents: sacrificeSpec.LeadingDestroyOtherFriendlyPermanents, DestroyPermanentsRequiredTag: sacrificeSpec.LeadingDestroyOtherFriendlyPermanentsRequiredTag) : item.UnitEvent is { } self && SelectedUnitEventSpec(self)?.LeadingSelfBanish == true ? new(BanishSelf: true) : item.UnitEvent is { } unitEvent && SelectedUnitEventSpec(unitEvent) is { } eventSpec && (eventSpec.LeadingPowerCost > 0 || eventSpec.LeadingManaCost > 0) ? new(Power: eventSpec.LeadingPowerCost, Mana: eventSpec.LeadingManaCost, PowerTrait: eventSpec.LeadingPowerTrait) : item.GraveyardPlay is { } graveyard && GraveyardPlaySpec(graveyard.CardNo) is { } graveyardSpec ? new(Power: graveyardSpec.PowerCost!.Value, Mana: graveyardSpec.ManaCost!.Value, PowerTrait: graveyardSpec.PowerCostTrait) : CreatedTokenReadyHasPayment(item) ? new(Power: 1, PowerTrait: CardBehaviorRegistry.TryGetByCardNo(item.CreatedTokenReady!.CardNo, out var ready) ? ready.CreatedTokenReadyPowerTrait : null) : item.SivirRuneRecycle is not null ? new(Exhaust: true) : item.BattlefieldConquestMight is { } conquestMight ? new(Mana: BattlefieldConquestMightDefinition(conquestMight.CardNo)?.ManaCost ?? 0) : item.AttachmentObserver is { } attached && AttachmentDrawSpec(attached.CardNo) is { } drawSpec ? new(Mana: drawSpec.ManaCost ?? 0) : item.BattlefieldStart is { DrawCount: > 0 } ? new(DestroyLocalUnit: true) : item.LegendConquest?.Kind switch {
        "PAY_READY_SELF" => new(Mana: LegendConquestDefinition(item.LegendConquest.CardNo)?.Spec.ManaCost ?? 0),
        "EXHAUST_READY_UNIT" or "EXHAUST_DECK_PLAY" => new(Exhaust: true),
        _ => item.HeldContext?.Kind switch {
        LinkedExileHeldKind => new(DestroySelf: true),
        "LEBLANC_DISCARD" => new(Exhaust: true, Discard: true),
        "VEX" or "RENATA" or "IVERN" => new(Exhaust: true),
        "BRUSH_RETURN" or "CHANNEL_OPTIONAL" => new(),
        "PAY_POWER_SCORE" => new(Power: 4),
        _ => null
        }
    };
    internal static bool NeedsTriggerCostConfirmation(StackItemState item) => LeadingTriggerCost(item) is not null && item.TriggerCost is null;

    // "你可以选择支付 X，以此让一名单位…": the target, its ward tax and this price are one declaration
    // (CN 355.10.c.1, 405.2). Until the price is paid the target is only staged; declining declares nothing.
    private static bool StagesTargetsForCost(StackItemState item)
        => item is { UnitEvent: not null, TargetGenerations: not null, TriggerCost: null }
            && LeadingTriggerCost(item) is { } cost && cost.Power + cost.Mana > 0;

    private static bool ValidLeadingCostContext(StackItemState item)
        => BattlefieldConquestManaCost(item) > 0
        ? item.BattlefieldConquest is { Source: { } field } captured && field.ObjectId == item.SourceObjectId
            && captured.CardNo == item.CardNo && captured.ControllerId == item.ControllerId && item.TargetObjectIds.Count == 0
        : item.BattlefieldConquestDiscardDraw is { } discard
        ? IsOptionalConquestDiscard(item) && ValidBattlefieldConquestDiscardDrawFrame(discard)
            && discard.Source.ObjectId == item.SourceObjectId && discard.CardNo == item.CardNo
            && discard.ControllerId == item.ControllerId
        : BattlefieldConquestReturnsUnitAsCost(item)
        ? item.BattlefieldConquest!.Source.ObjectId == item.SourceObjectId
            && item.BattlefieldConquest.CardNo == item.CardNo && item.BattlefieldConquest.ControllerId == item.ControllerId
            && BattlefieldConquestSpec(item.CardNo)?.Kind == item.EffectKind
        : item.FieldContext is { Kind: "ATTACK_DECK_PLAY" } attack ? ValidFieldContext(attack, item.EffectKind, item.CardNo)
        : HasRecycleOtherUnitCost(item) ? ValidRecastContext(item.RecastContext!, item.EffectKind, item.CardNo)
        : item.FieldContext is { Kind: BattlefieldUnitReturnKind } returned
        ? ValidBattlefieldUnitReturnStack(item, returned)
        : item.FieldContext is { Kind: BattlefieldEntryBoonKind } battlefield
        ? ValidBattlefieldUnitPlayShape(battlefield, item.EffectKind, item.CardNo)
            && battlefield.BattlefieldId == item.SourceObjectId && battlefield.BattlefieldUnitPlay!.PlayerId == item.ControllerId
            && item.TargetObjectIds.Count == 0 && item.TargetGenerations is null
            && item.OptionalCosts.Count == 0 && item.DamageAmount == 0 && item.EffectRepeatCount == 1 && item.Destination.Length == 0
        : item.FieldContext?.Kind == StunMoveSourceKind ? ValidStunSourceMovementStack(item) : HasLastBreathSourceRecycleCost(item) ? true : HasDeathObserverExhaustCost(item) ? ValidDeathObserver(item.DeathObserver!, item.EffectKind, item.ControllerId, item.SourceObjectId, item.CardNo) : HasMovedEnemyStunCost(item) ? ValidMovedEnemyStunStack(item) : item.BattlefieldConquestConsumeBoon is { } boon ? ValidBattlefieldConquestConsumeBoonCostShape(item, boon) : item.UnitConquestReturn is { } unitReturn ? ValidUnitConquestReturnCostShape(item, unitReturn) : item.FieldContext is { Kind: EquipmentDeathReturnKind } equipment ? ValidEquipmentDeathShape(equipment, item.EffectKind, item.CardNo) && ValidEquipmentDeathStack(item) : HasPlayGraveyardBanishCost(item) ? item.PermanentPlaySource is { Generation: >= 0 } source && source.ObjectId == item.SourceObjectId : item.UnitEvent is { } unitEvent ? item.EffectKind == UnitEventEffect && item.CardNo == unitEvent.CardNo && SelectedUnitEventSpec(unitEvent) is { } spec && (spec.LeadingPowerCost > 0 || spec.LeadingManaCost > 0 || spec.LeadingSelfBanish || spec.LeadingDestroyOtherFriendlyPermanents > 0 || spec.LeadingSourceExhaust || spec.LeadingConsumeBoon || spec.Optional && spec.Effect == "DRAW" || IsOptionalArmamentPlayEvent(unitEvent) || IsOptionalBoonConsumption(unitEvent))
            && (spec.LeadingDestroyOtherFriendlyPermanentsRequiredTag is null
                || spec.LeadingDestroyOtherFriendlyPermanents > 0 && spec.LeadingDestroyOtherFriendlyPermanentsRequiredTag == CardObjectTags.EquipmentCard)
            : item.GraveyardPlay is { } graveyard ? item.EffectKind == GraveyardPlayEffect && item.CardNo == graveyard.CardNo && item.ControllerId == graveyard.ControllerId && item.SourceObjectId == graveyard.Source.ObjectId && GraveyardPlaySpec(graveyard.CardNo) is not null : item.CreatedTokenReady is not null ? CreatedTokenReadyHasPayment(item) && item.EffectKind == CreatedTokenReadyEffect && item.CardNo == item.CreatedTokenReady.CardNo : item.SivirRuneRecycle is { } sivir ? ValidSivirRuneContext(sivir, item.EffectKind) : item.BattlefieldConquestMight is { } conquestMight ? ValidBattlefieldConquestMightFrame(conquestMight) && item.CardNo == conquestMight.CardNo && item.SourceObjectId == conquestMight.Source.ObjectId && item.ControllerId == conquestMight.ControllerId && ValidCapturedConquestDrawKind(conquestMight, item.EffectKind)  : item.AttachmentObserver is not null ? ValidAttachmentObserver(item.AttachmentObserver, item.EffectKind, item.ControllerId, item.SourceObjectId, item.CardNo) : item.BattlefieldStart is { DrawCount: > 0 } start ? ValidBattlefieldStartDefinition(start, item.EffectKind, item.CardNo) : item.LegendConquest is { } conquest ? LeadingTriggerCost(item) is not null && ValidLegendConquest(conquest, item.EffectKind, item.CardNo)
        : item.HeldContext is { } held
        && LeadingTriggerCost(item) is not null && item.CardNo == held.CardNo
        && (HeldDefinition(held.CardNo) is { } definition && definition.Kind == held.Kind && definition.Amount == held.Amount
            || held.Kind == "BRUSH_RETURN" && P6TokenFactoryCatalog.IsBrushBattlefieldToken(held.CardNo) && held.Amount == 0)
        && item.EffectKind == "HOLD_" + held.Kind && held.SourceGeneration >= 0;

    private static bool ValidBattlefieldConquestConsumeBoonCostShape(StackItemState item, BattlefieldConquestConsumeBoonContext context)
        => context.Source is { Generation: >= 0 } source && !string.IsNullOrWhiteSpace(source.ObjectId)
            && source.ObjectId == item.SourceObjectId && context.CardNo == item.CardNo
            && context.ControllerId == item.ControllerId && !string.IsNullOrWhiteSpace(context.ControllerId)
            && !string.IsNullOrWhiteSpace(context.ConquestSourceObjectId) && context.ConquestTick >= 0
            && BattlefieldConquestConsumeBoonDefinition(context.CardNo) is { } spec && spec.Kind == item.EffectKind;

    private static bool ValidUnitConquestReturnCostShape(StackItemState item, UnitConquestReturnContext context)
        => context.Source is { Generation: >= 0 } source && !string.IsNullOrWhiteSpace(source.ObjectId)
            && source.ObjectId == item.SourceObjectId && context.CardNo == item.CardNo
            && context.ControllerId == item.ControllerId && !string.IsNullOrWhiteSpace(context.ControllerId)
            && !string.IsNullOrWhiteSpace(context.BattlefieldObjectId)
            && context.ConquestTick >= 0 && context.Occurrence >= 0 && context.FaceRevision >= 0
            && UnitConquestReturnSpec(context.CardNo) is { } spec
            && RuntimeTriggerEffectKind(spec) == item.EffectKind
            && (context.OriginZone ?? TriggerZones.Battlefield) == spec.ReturnOriginZone
            && (spec.ManaCost is > 0 || HasGraveyardConquestDiscardCost(item));

    private static string[] TriggerCostChoices(MatchState state, StackItemState item)
    {
        if (LeadingTriggerCost(item) is { RecycleSelf: true })
            return LastBreathSourceRecycleChoices(state, item);
        // CN 403.2 and 405.1: the graveyard unit is named before this cost is paid.
        if (HasRecycleOtherUnitCost(item))
            return item.TriggerCost is null && item.TargetGenerations is not null && ValidLeadingCostContext(item)
                ? RecyclingChoices(state, item) : [];
        if (item.FieldContext is { Kind: StunMoveSourceKind } movement)
            return item.TriggerCost is null && ValidLeadingCostContext(item)
                && ValidFieldContextState(state, movement, item.SourceObjectId, item.ControllerId, item.EffectKind, item.CardNo)
                    ? [item.SourceObjectId] : [];
        if (LeadingTriggerCost(item) is { ConsumeBoon: true } boonCost)
            return ValidLeadingCostContext(item) && item.TriggerCost is null
                ? ConsumableBoonObjects(state, item.ControllerId, boonCost.ConsumeBoonFromUnitsOnly) : [];
        if (LeadingTriggerCost(item) is { DestroyPermanents: > 0 } destroyCost)
            return ValidLeadingCostContext(item) && item.TriggerCost is null
                ? FriendlyDestructionChoices(state, item.ControllerId, requiredTag: destroyCost.DestroyPermanentsRequiredTag,
                    excludedObjectId: item.SourceObjectId)
                    .Select(card => card.ObjectId).ToArray() : [];
        if (LeadingTriggerCost(item) is { DestroySelf: true })
            return ValidLeadingCostContext(item) && item.TriggerCost is null
                && state.CardObjects.TryGetValue(item.SourceObjectId, out var destroyedSelf)
                && destroyedSelf.ObjectGeneration == TriggerCostSourceGeneration(item)
                && !destroyedSelf.IsFaceDown && IsObjectOnField(state.PlayerZones, destroyedSelf.ObjectId)
                && EffectiveFieldControllerId(state.PlayerZones, destroyedSelf.ObjectId, destroyedSelf) == item.ControllerId
                    ? [destroyedSelf.ObjectId] : [];
        if (LeadingTriggerCost(item) is { BanishSelf: true })
            return ValidLeadingCostContext(item) && item.TriggerCost is null
                && state.CardObjects.TryGetValue(item.SourceObjectId, out var self) && self.ObjectGeneration == TriggerCostSourceGeneration(item)
                && !self.IsFaceDown && IsObjectOnField(state.PlayerZones, self.ObjectId)
                && EffectiveFieldControllerId(state.PlayerZones, self.ObjectId, self) == item.ControllerId ? [self.ObjectId] : [];
        if (LeadingTriggerCost(item) is { BanishGraveyardCard: true })
            return ValidLeadingCostContext(item) && item.TriggerCost is null
                ? state.PlayerZones.Values.SelectMany(z => z.Graveyard).Where(id => state.CardObjects.TryGetValue(id, out var card)
                    && !TokenObjectRules.IsToken(card)).Order(StringComparer.Ordinal).ToArray() : [];
        if (LeadingTriggerCost(item) is { DestroyLocalUnit: true })
            return ValidLeadingCostContext(item) && item.TriggerCost is null
                ? HeldUnitsAt(state, item.BattlefieldStart!.BattlefieldObjectId, item.ControllerId)
                    .Where(id => IsFieldObjectControlledByZonePlayer(state.PlayerZones, state.CardObjects, id)).ToArray() : [];
        if (item.UnitEvent is { } optionalPlay && (IsOptionalArmamentPlayEvent(optionalPlay) || IsOptionalBoonConsumption(optionalPlay)))
            return ValidLeadingCostContext(item) && item.TriggerCost is null ? [item.SourceObjectId] : [];
        if (item.UnitEvent is { } optional && IsOptionalUnitEventDraw(optional))
            return ValidLeadingCostContext(item) && item.TriggerCost is null && !UnitEventOnceUsed(state, item.SourceObjectId, optional)
                ? [item.SourceObjectId] : [];
        if (item.HeldContext?.Kind == "CHANNEL_OPTIONAL" || IsOptionalConquestDiscard(item) || IsOptionalDeckReveal(item))
            return ValidLeadingCostContext(item) && item.TriggerCost is null ? [item.SourceObjectId] : [];
        if (item.HeldContext?.Kind == "BRUSH_RETURN")
            return ValidLeadingCostContext(item) && item.TriggerCost is null && CanReturnBattlefield(state, item) ? [item.SourceObjectId] : [];
        if (HasFieldSourceExhaustCost(item))
            return ValidLeadingCostContext(item) && item.TriggerCost is null
                && state.CardObjects.TryGetValue(item.SourceObjectId, out var permanent)
                && permanent.ObjectGeneration == TriggerCostSourceGeneration(item)
                && !permanent.IsFaceDown && !permanent.IsExhausted
                && (IsObjectOnField(state.PlayerZones, permanent.ObjectId)
                    || state.PlayerZones[item.ControllerId].LegendZone.Contains(permanent.ObjectId))
                && EffectiveFieldControllerId(state.PlayerZones, permanent.ObjectId, permanent) == item.ControllerId
                ? [permanent.ObjectId] : [];
        if (LeadingTriggerCost(item) is { Discard: true, Exhaust: false })
            return ValidLeadingCostContext(item) && item.TriggerCost is null
                && state.PlayerZones.TryGetValue(item.ControllerId, out var handOwner)
                ? handOwner.Hand.Where(id => IsPrivateZoneObjectControlledByPlayerOrLegacyOwned(state,
                    item.ControllerId, id)).ToArray() : [];
        if (!ValidLeadingCostContext(item) || item.TriggerCost is not null || LeadingTriggerCost(item) is not { Exhaust: true } cost
            || !state.PlayerZones.TryGetValue(item.ControllerId, out var zones)
            || !state.CardObjects.TryGetValue(item.SourceObjectId, out var source)
            || source.ObjectGeneration != TriggerCostSourceGeneration(item) || source.ControllerId != item.ControllerId
            || source.IsExhausted || source.IsFaceDown || !zones.LegendZone.Contains(source.ObjectId)) return [];
        return cost.Discard ? zones.Hand.Where(id => state.CardObjects.TryGetValue(id, out var card)
            && card.ControllerId == item.ControllerId).ToArray() : [source.ObjectId];
    }

    private static string[] ConsumableBoonObjects(MatchState state, string player, bool unitsOnly)
        => state.CardObjects.Values.Where(card => CanPayWithBoons(state, player, card, 1) && (!unitsOnly || IsFaceUpNonStandbyUnit(card)))
            .Select(card => card.ObjectId).Order(StringComparer.Ordinal).ToArray();

    private static PendingCardChoiceState TriggerCostChoice(MatchState state, StackItemState item)
        => new("TRIGGER-COST:" + item.StackItemId, LeadingTriggerCost(item) is { Exhaust: false, Discard: false, Power: 0, DestroyLocalUnit: false, BanishSelf: false, DestroyPermanents: 0, BanishGraveyardCard: false, ConsumeBoon: false, DestroySelf: false, RecycleOtherUnit: false, RecycleSelf: false } ? OptionalTriggerWindow : TriggerCostWindow, item.ControllerId, 0, Math.Max(1, LeadingTriggerCost(item)!.DestroyPermanents),
            TriggerCostChoices(state, item), [item.BattlefieldConquestConsumeBoon?.Source.ObjectId ?? item.BattlefieldStart?.BattlefieldObjectId ?? item.LegendConquest?.BattlefieldId ?? item.HeldContext?.BattlefieldObjectId ?? item.RecastContext?.BattlefieldId ?? item.SourceObjectId],
            item.FieldContext?.Kind == StunMoveSourceKind ? "确认是否让原来源移动到本次眩晕发生的战场；不选则放弃。确认后双方可以响应，结算时才移动。" : LeadingTriggerCost(item) is { RecycleSelf: true } ? "选择回收原来源以确认技能；不选则放弃。支付后双方可以响应，符文在技能结算时才变为活跃状态。" : LeadingTriggerCost(item) is { DestroySelf: true } ? "摧毁来源以确认技能；确认后双方可以响应，随后打出关联的放逐卡牌。" : LeadingTriggerCost(item) is { ConsumeBoon: true } boon ? $"选择消耗你控制的{(boon.ConsumeBoonFromUnitsOnly ? "单位" : "单位或装备")}上的增益以确认技能；不选则放弃。支付后双方可以响应，随后结算技能。" : LeadingTriggerCost(item) is { BanishGraveyardCard: true } ? "选择从任意废牌堆放逐一张牌作为技能费用；不选则放弃。确认后双方可以响应。" : LeadingTriggerCost(item) is { DestroyPermanents: > 0 } sacrifice
                ? $"选择摧毁另外 {sacrifice.DestroyPermanents} 个友方{(sacrifice.DestroyPermanentsRequiredTag == CardObjectTags.EquipmentCard ? "装备" : "单位或装备")}作为费用；不选则放弃。支付后双方可以响应。"
                : LeadingTriggerCost(item) is { BanishSelf: true } ? "选择放逐此单位作为技能费用；不选则放弃。确认后双方可以响应。" : LeadingTriggerCost(item) is { DestroyLocalUnit: true } ? "选择摧毁此战场的一名友方单位以确认技能；不选则放弃。费用支付后双方可响应，随后才抽牌。" : item.HeldContext?.Kind == "CHANNEL_OPTIONAL" ? "确认召出一枚休眠符文；不选则放弃。确认后双方可以响应，结算时才召出符文。" : item.HeldContext?.Kind == "BRUSH_RETURN" ? "选择此草丛以确认换回原战场的技能；不选则保留草丛。确认后双方可以响应。" : LeadingTriggerCost(item)!.Discard
                ? LeadingTriggerCost(item)!.Exhaust
                    ? "选择弃置一张手牌并横置乐芙兰以确认技能；不选则放弃。确认后双方响应，结算时在此战场打出活跃映像，再选择复制对象。"
                    : "选择弃置一张手牌以确认技能；不选则放弃。费用支付后双方可以响应，随后将原废牌堆卡牌返回手牌。"
                : IsOptionalConquestDiscard(item) ? "确认弃置一张手牌并召出休眠符文，空手也可召出。不选则放弃技能。"
                : item.UnitEvent is { } optionalPlay && IsOptionalArmamentPlayEvent(optionalPlay) ? "确认从手牌打出武装的技能；不选则放弃。确认后双方可以响应，结算时才选择并打出武装。"
                : item.UnitEvent is { } optionalBoons && IsOptionalBoonConsumption(optionalBoons) ? "确认是否发动技能；不选则放弃。确认后双方可以响应，结算时才选择要消耗的增益。"
                : item.UnitEvent is { } optional && IsOptionalUnitEventDraw(optional) ? "确认抽牌技能；不选则放弃且保留本回合次数。确认后双方可以响应，随后才抽牌。"
                : IsOptionalDeckReveal(item) ? "确认展示你主牌堆顶部的牌；不选则放弃。确认后双方可以响应，结算时才展示，并选择是否放逐其中一张并打出。"
                : HasRecycleOtherUnitCost(item) ? "选择回收另一名友方单位以确认技能；不选则放弃。支付后双方可以响应，结算时打出已选的机械单位，法力费用减去被回收单位的战力。"
                : item.UnitEvent is not null || HasFieldSourceExhaustCost(item) ? "选择让此常驻牌变为休眠状态以确认触发技能；不选则放弃。费用支付后双方可以响应，效果随后结算。"
                : "选择横置此传奇以确认触发技能；不选则放弃。费用支付后双方可以响应，效果随后结算。",
            item.SourceObjectId, item.EffectKind) { ResolvingStackItemId = item.StackItemId };

    private static long TriggerCostSourceGeneration(StackItemState item)
        => HasLastBreathSourceRecycleCost(item) ? item.LastBreathRuneCall!.Source.Generation + 1
            : item.FieldContext?.SourceGeneration ?? OtherTriggerSourceGeneration(item)!.Value;

    private static long? OtherTriggerSourceGeneration(StackItemState item)
        => item.BattlefieldConquest?.Source.Generation ?? item.BattlefieldConquestDiscardDraw?.Source.Generation
            ?? item.BattlefieldConquestConsumeBoon?.Source.Generation ?? item.UnitConquestReturn?.Source.Generation
            ?? item.RecastContext?.SourceGeneration
            ?? item.MovementObserver?.SourceGeneration ?? item.DeathObserver?.SourceGeneration
            ?? item.UnitEvent?.SourceGeneration ?? item.PermanentPlaySource?.Generation
            ?? item.GraveyardPlay?.Source.Generation ?? item.CreatedTokenReady?.Source.Generation
            ?? item.SivirRuneRecycle?.SourceGeneration ?? item.BattlefieldConquestMight?.Source.Generation
            ?? item.AttachmentObserver?.SourceGeneration ?? item.BattlefieldStart?.SourceGeneration
            ?? item.LegendConquest?.SourceGeneration ?? item.HeldContext?.SourceGeneration
            ?? item.LastBreathBattlefieldDamage?.Source.Generation ?? item.StandbyObserver?.Source.Generation
            ?? item.EmpowerInteraction?.Source.Generation ?? item.ReadyObjectTrigger?.Source.Generation
            ?? item.HighCostPlayObserver?.Source.Generation ?? item.UnitPlayMight?.SourceGeneration
            ?? item.DamageDistribution?.Source.Generation ?? item.UnitConquest?.SourceGeneration
            ?? item.SpellContext?.SourceGeneration;

    internal static bool IsConquestTriggerCostPayment(MatchState state, PendingPaymentState payment)
        => payment.PaymentWindow == TriggerPaymentWindow && payment.ResolvingStackItemId is { } id
            && state.StackItems.Any(item => item.StackItemId == id
                && (item.UnitConquestReturn is not null || BattlefieldConquestManaCost(item) > 0));

    private static PendingPaymentState TriggerCostPayment(MatchState state, StackItemState item)
    {
        var cost = LeadingTriggerCost(item)!;
        if (BattlefieldConquestReturnsUnitAsCost(item))
            return new PendingPaymentState("TRIGGER-COST:" + item.StackItemId, TriggerCostWindow, item.ControllerId,
                manaCost: cost.Mana, legalPaymentChoiceIds: [..ReturnLocalUnitPaymentChoices(state, item), DeclinePaymentChoiceId],
                reason: "支付法力并让此处的一名己方单位返回手牌，或放弃技能。")
                { ResolvingStackItemId = item.StackItemId };
        var conquestReason = item.UnitConquestReturn is { } unitReturn
            ? BuildUnitConquestPayReturnSelfToHandPaymentReason(item.EffectKind,
                unitReturn.BattlefieldObjectId, unitReturn.BattlefieldObjectId, item.SourceObjectId)
            : BattlefieldConquestManaCost(item) > 0
                ? BattlefieldConquestManaPaymentReason(item)
                : null;
        var tax = StagesTargetsForCost(item)
            ? ResolveSpellshieldTargetTaxPower(state, item.ControllerId, item.TargetObjectIds, out _) : 0;
        return conquestReason is not null
            ? new PendingPaymentState("TRIGGER-COST:" + item.StackItemId, TriggerPaymentWindow, item.ControllerId,
                manaCost: cost.Mana,
                legalPaymentChoiceIds: [BuildSpendManaPaymentChoiceId(cost.Mana), DeclinePaymentChoiceId],
                reason: conquestReason) { ResolvingStackItemId = item.StackItemId }
            : new PendingPaymentState("TRIGGER-COST:" + item.StackItemId, TriggerCostWindow, item.ControllerId,
            manaCost: cost.Mana, powerCost: cost.Power + tax,
            powerCostByTrait: cost.PowerTrait is { } trait ? new Dictionary<string, int> { [trait] = cost.Power } : null,
            legalPaymentChoiceIds: ["PAY", "DECLINE"],
            reason: item.FieldContext?.Kind == BattlefieldUnitReturnKind ? "可支付 1 法力确认技能。双方让过后召出一枚休眠符文。"
                : item.FieldContext?.Kind == BattlefieldEntryBoonKind ? "支付 1 法力确认给予原单位增益的技能，或放弃；双方响应后才给予增益。" : item.FieldContext?.Kind == EquipmentDeathReturnKind ? "支付法力确认装备返回手牌的技能，或放弃；双方响应后才返回。" : StagesTargetsForCost(item) ? $"已选择 {DeckChoiceLabel(state, item.TargetObjectIds[0])}：支付此触发技能的费用{(tax > 0 ? $"（含法盾的 {tax} 点任意符能）" : "")}，或放弃；确认后双方可以响应。" : item.UnitEvent is not null ? "支付此触发技能的费用，或放弃；确认后双方可以响应。" : item.GraveyardPlay is not null ? "支付 1 法力和 1 炽烈符能确认技能，或放弃；双方响应后，从废牌堆打出原卡牌。" : item.CreatedTokenReady is not null ? "黄沙士兵已进场：支付 1 黄色符能确认后续活跃技能，或放弃；双方响应后才活跃。" : item.BattlefieldConquestMight is not null ? "支付法力以确认征服抽牌技能，或放弃；双方响应后才抽牌。" : item.AttachmentObserver is not null ? "支付法力以确认贴附后的抽牌技能，或放弃；双方响应后才抽牌。" : item.LegendConquest is not null ? "支付 1 法力以确认征服技能，或放弃；双方响应后传奇才变为活跃。" : "支付 4 点任意符能以确认据守技能；确认后双方可以响应，结算时额外获得 1 分。")
            { ResolvingStackItemId = item.StackItemId };
    }

    private static ResolutionResult PrepareTriggerCostConfirmation(ResolutionResult result, StackItemState item)
    {
        var state = result.State;
        var cost = LeadingTriggerCost(item)!;
        if (!ValidLeadingCostContext(item)
            || BattlefieldConquestReturnsUnitAsCost(item) && ReturnLocalUnitPaymentChoices(state, item).Length == 0
            || (cost.Exhaust || cost.Power + cost.Mana == 0)
            && TriggerCostChoices(state, item).Length < Math.Max(1, cost.DestroyPermanents))
            return PrepareTriggerConfirmation(DiscardUnconfirmedTrigger(result, item));
        state = state with { PendingCardChoice = cost.Power + cost.Mana == 0 ? TriggerCostChoice(state, item) : null,
            PendingPayment = cost.Power + cost.Mana > 0 ? TriggerCostPayment(state, item) : null,
            PriorityPlayerId = null, ActivePlayerId = item.ControllerId };
        if (state.PendingPayment is { } payment && BattlefieldConquestManaCost(item) > 0)
        {
            var payload = BuildTriggerPaymentPayload(payment, item.ControllerId);
            payload["battlefieldCardNo"] = item.CardNo;
            payload["mana"] = payment.ManaCost;
            payload["power"] = payment.PowerCost;
            payload["paymentChoices"] = payment.LegalPaymentChoiceIds;
            result = result with { Events = result.Events.Append(new GameEvent("PAYMENT_WINDOW_OPENED",
                "支付法力确认征服技能，或放弃", payload)).ToArray() };
        }
        return result with { State = state, Events = item.AttachmentObserver is not null
            ? result.Events.Append(AttachmentPaymentOpened(item, state.PendingPayment!)).ToArray()
            : item.BattlefieldConquestMight is not null ? result.Events.Append(BattlefieldConquestMightPaymentOpened(item, state.PendingPayment!)).ToArray()
            : BattlefieldConquestReturnsUnitAsCost(item) && state.PendingPayment is { } battlefieldPayment
                ? result.Events.Append(BattlefieldConquestReturnPaymentOpened(item, battlefieldPayment)).ToArray()
            : item.UnitConquestReturn is not null && state.PendingPayment is not null
                ? result.Events.Append(UnitConquestReturnPaymentOpened(item, state.PendingPayment)).ToArray()
            : StagesTargetsForCost(item) ? result.Events.Append(StagedTargetPaymentOpened(state, item, state.PendingPayment!)).ToArray()
            : result.Events,
            Snapshots = ResolutionResult.BuildSnapshots(state), Prompts = BuildCorePrompts(state) };
    }

    private static GameEvent StagedTargetPaymentOpened(MatchState state, StackItemState item, PendingPaymentState payment)
        => new("PAYMENT_WINDOW_OPENED", "已锁定触发目标，等待支付费用或放弃技能", new Dictionary<string, object?> {
            ["playerId"] = item.ControllerId,
            ["sourceObjectId"] = ResolutionResult.VisibleObjectIdForViewer(state, item.SourceObjectId, ProjectionViewers.Spectator),
            ["stackItemId"] = item.StackItemId, ["paymentId"] = payment.PaymentId, ["paymentWindow"] = payment.PaymentWindow,
            ["manaCost"] = payment.ManaCost, ["powerCost"] = payment.PowerCost,
            ["targetObjectIds"] = item.TargetObjectIds, ["targetGenerations"] = item.TargetGenerations });

    private static GameEvent BattlefieldConquestReturnPaymentOpened(StackItemState item, PendingPaymentState payment)
        => new("PAYMENT_WINDOW_OPENED", "征服战场后可支付法力并让单位返手",
            new Dictionary<string, object?> {
                ["paymentId"] = payment.PaymentId, ["paymentWindow"] = payment.PaymentWindow,
                ["playerId"] = item.ControllerId, ["battlefieldId"] = item.SourceObjectId,
                ["battlefieldObjectId"] = item.SourceObjectId, ["battlefieldCardNo"] = item.CardNo,
                ["sourceObjectId"] = item.SourceObjectId, ["trigger"] = item.EffectKind,
                ["cost"] = payment.CostView(), ["mana"] = payment.ManaCost, ["power"] = 0,
                ["paymentChoices"] = payment.LegalPaymentChoiceIds, ["reason"] = item.EffectKind });

    private static GameEvent UnitConquestReturnPaymentOpened(StackItemState item, PendingPaymentState payment)
    {
        var context = item.UnitConquestReturn!;
        return new("PAYMENT_WINDOW_OPENED", $"{item.ControllerId} 征服战场后等待支付回手触发费用",
            new Dictionary<string, object?> {
                ["paymentId"] = payment.PaymentId, ["paymentWindow"] = payment.PaymentWindow,
                ["playerId"] = item.ControllerId, ["battlefieldId"] = context.BattlefieldObjectId,
                ["battlefieldObjectId"] = context.BattlefieldObjectId, ["trigger"] = item.EffectKind,
                ["sourceObjectId"] = item.SourceObjectId, ["mana"] = payment.ManaCost, ["power"] = 0,
                ["cost"] = new Dictionary<string, object?> { ["mana"] = payment.ManaCost, ["power"] = 0,
                    ["powerByTrait"] = new Dictionary<string, int>(StringComparer.Ordinal) },
                ["paymentChoices"] = payment.LegalPaymentChoiceIds.ToArray(), ["reason"] = item.EffectKind });
    }

    internal static bool ValidTriggerCostChoice(MatchState state, PendingCardChoiceState choice)
    {
        var item = state.StackItems.FirstOrDefault(i => i.StackItemId == choice.ResolvingStackItemId);
        if (item is null || item.HeldContext is null && item.BattlefieldStart is null && item.BattlefieldConquestDiscardDraw is null && item.BattlefieldConquestConsumeBoon is null && item.LegendConquest?.Kind != "EXHAUST_DECK_PLAY" && item.SivirRuneRecycle is null && item.UnitEvent is null && !HasFieldSourceExhaustCost(item) && !HasPlayGraveyardBanishCost(item) && !HasGraveyardConquestDiscardCost(item) && !HasLastBreathSourceRecycleCost(item) && item.FieldContext?.Kind != StunMoveSourceKind && !IsOptionalDeckReveal(item) && !HasRecycleOtherUnitCost(item) || !NeedsTriggerCostConfirmation(item) || LeadingTriggerCost(item) is not { Power: 0, Mana: 0 }
            || item.BattlefieldConquestDiscardDraw is { } discard && !ValidBattlefieldConquestDiscardDrawContext(state, discard,
                item.EffectKind, item.SourceObjectId, item.ControllerId, item.CardNo)
            || item.BattlefieldConquestConsumeBoon is { } boon && !ValidBattlefieldConquestConsumeBoonContext(state, boon,
                item.EffectKind, item.SourceObjectId, item.ControllerId, item.CardNo)
            || item.UnitConquestReturn is { } returned && !ValidUnitConquestReturnContext(state, returned,
                item.EffectKind, item.SourceObjectId, item.ControllerId, item.CardNo)) return false;
        var expected = TriggerCostChoice(state, item);
        return choice.ChoiceId == expected.ChoiceId && choice.ChoiceWindow == expected.ChoiceWindow
            && choice.PlayerId == expected.PlayerId && choice.SourceObjectId == expected.SourceObjectId
            && choice.EffectKind == expected.EffectKind && choice.ResolvingStackItemId == item.StackItemId
            && choice.RequiredCount == 0 && choice.MaxCount == expected.MaxCount
            && choice.LegalObjectIds.Count >= expected.MaxCount
            && choice.LegalObjectIds.SequenceEqual(expected.LegalObjectIds) && choice.ContextObjectIds.SequenceEqual(expected.ContextObjectIds);
    }

    internal static bool ValidTriggerCostPayment(MatchState state, PendingPaymentState payment)
    {
        var item = state.StackItems.FirstOrDefault(i => i.StackItemId == payment.ResolvingStackItemId);
        if (item is null || !NeedsTriggerCostConfirmation(item) || !ValidLeadingCostContext(item)
            || item.FieldContext is { Kind: BattlefieldUnitReturnKind } returned
                && !ValidBattlefieldUnitReturnSource(state, returned, item.SourceObjectId, item.ControllerId)
            || item.FieldContext is { Kind: BattlefieldEntryBoonKind } battlefield
                && !ValidBattlefieldUnitPlayState(state, battlefield, item.SourceObjectId, item.ControllerId, item.EffectKind, item.CardNo)
            || item.FieldContext is { Kind: EquipmentDeathReturnKind } equipment && !ValidFieldContextState(state, equipment, item.SourceObjectId, item.ControllerId, item.EffectKind, item.CardNo)
            || item.BattlefieldConquestMight is { } captured && !ValidBattlefieldConquestMightContext(state, captured,
                item.EffectKind, item.SourceObjectId, item.ControllerId)
            || item.UnitConquestReturn is { } unitReturn && !ValidUnitConquestReturnContext(state, unitReturn,
                item.EffectKind, item.SourceObjectId, item.ControllerId, item.CardNo)
            || item.BattlefieldConquest is { } conquest && !ValidBattlefieldConquestContext(state, conquest,
                item.EffectKind, item.SourceObjectId, item.ControllerId, item.CardNo)
            || LeadingTriggerCost(item) is not { } cost || cost.Power + cost.Mana <= 0) return false;
        var expected = TriggerCostPayment(state, item);
        return payment.PaymentId == expected.PaymentId && payment.PaymentWindow == expected.PaymentWindow
            && payment.PlayerId == item.ControllerId && payment.PowerCost == expected.PowerCost && payment.ManaCost == expected.ManaCost
            && payment.PowerCostByTrait.Count == expected.PowerCostByTrait.Count
            && payment.PowerCostByTrait.All(p => expected.PowerCostByTrait.GetValueOrDefault(p.Key, -1) == p.Value)
            && payment.PaymentResourceActionIds.Count == 0
            && payment.LegalPaymentChoiceIds.SequenceEqual(expected.LegalPaymentChoiceIds)
            && (expected.PaymentWindow != TriggerPaymentWindow || payment.Reason == expected.Reason);
    }

    internal static bool ValidTriggerCostReceipt(MatchState state, StackItemState item)
    {
        if (HasLastBreathSourceRecycleCost(item) && !ValidLastBreathRuneCallStack(state, item)) return false;
        if (item.FieldContext is { Kind: StunMoveSourceKind } movement
            && (!ValidStunSourceMovementStack(item) || !ValidFieldContextState(state, movement,
                item.SourceObjectId, item.ControllerId, item.EffectKind, item.CardNo))) return false;
        if (item.BattlefieldConquestConsumeBoon is { } boon && !ValidBattlefieldConquestConsumeBoonContext(state, boon,
                item.EffectKind, item.SourceObjectId, item.ControllerId, item.CardNo)) return false;
        if (item.UnitConquestReturn is { } unitReturn && !ValidUnitConquestReturnContext(state, unitReturn,
                item.EffectKind, item.SourceObjectId, item.ControllerId, item.CardNo)) return false;
        if (LeadingTriggerCost(item) is not null && !ValidLeadingCostContext(item)) return false;
        if (item.TriggerCost is not { } receipt) return true;
        if (!ValidLeadingCostContext(item) || receipt.Source is null || receipt.Source.ObjectId != item.SourceObjectId
            || receipt.Source.Generation != TriggerCostSourceGeneration(item)) return false;
        var cost = LeadingTriggerCost(item)!;
        if (receipt.SourceWasRecycled != cost.RecycleSelf
            || cost.RecycleSelf && (!state.CardObjects.TryGetValue(receipt.Source.ObjectId, out var recycled)
                || IsTokenObject(recycled) || recycled.ObjectGeneration <= receipt.Source.Generation)) return false;
        if (receipt.SourceWasBanished != cost.BanishSelf) return false;
        if (cost.RecycleOtherUnit && (item.TargetGenerations is null || !ValidRecycledUnit(item))) return false;
        if (BattlefieldConquestReturnsUnitAsCost(item)
            ? receipt.ReturnedUnit is not { Generation: >= 0 } returned || string.IsNullOrWhiteSpace(returned.ObjectId)
                || returned.ObjectId == item.SourceObjectId
                || state.CardObjects.TryGetValue(returned.ObjectId, out var currentUnit) && currentUnit.ObjectGeneration <= returned.Generation
            : receipt.ReturnedUnit is not null) return false;
        if (cost.DestroySelf
            ? receipt.DestroyedPermanents is not { Count: 1 } selfCost || selfCost[0] != receipt.Source
            : cost.DestroyPermanents > 0
            ? receipt.DestroyedPermanents is not { } sacrificed || sacrificed.Count != cost.DestroyPermanents
                || sacrificed.Select(b => b.ObjectId).Distinct().Count() != sacrificed.Count
                || sacrificed.Any(b => b.Generation < 0 || string.IsNullOrWhiteSpace(b.ObjectId) || b.ObjectId == item.SourceObjectId
                    || state.CardObjects.TryGetValue(b.ObjectId, out var current) && current.ObjectGeneration < b.Generation
                    || cost.DestroyPermanentsRequiredTag is { } requiredTag
                        && (current is not null
                            ? !state.HadType(b.ObjectId, b.Generation, type: requiredTag,
                                atTick: state.PhysicalDeparture(b)?.Tick ?? state.Tick)
                            // CN 186.1: a token vanishes on payment. Only its departure type proves this cost.
                            : requiredTag != CardObjectTags.EquipmentCard || state.Departure(b.ObjectId, b.Generation) is not { WasEquipment: true }))
            : receipt.DestroyedPermanents is not null) return false;
        if (cost.BanishGraveyardCard ? receipt.Banished is not { } banished
                || !state.CardObjects.TryGetValue(banished.ObjectId, out var gone) || banished.Generation >= gone.ObjectGeneration
            : receipt.Banished is not null) return false;
        if (cost.DestroyLocalUnit ? receipt.DestructionTarget is not { Generation: >= 0 } paid
                || string.IsNullOrWhiteSpace(paid.ObjectId) || paid.ObjectId == item.SourceObjectId
            : receipt.DestructionTarget is not null) return false;
        if (cost.ConsumeBoon ? receipt.ConsumedBoon is not { Generation: >= 0 } consumed
                || string.IsNullOrWhiteSpace(consumed.ObjectId)
                || consumed.ObjectId == item.SourceObjectId && !cost.ConsumeBoonFromUnitsOnly
                || state.CardObjects.TryGetValue(consumed.ObjectId, out var current) && current.ObjectGeneration < consumed.Generation
            : receipt.ConsumedBoon is not null) return false;
        return receipt.Power == cost.Power && receipt.Mana == cost.Mana && (cost.Discard
            ? receipt.Discarded is { } discarded && discarded.Generation >= 0
                && (discarded.ObjectId != item.SourceObjectId || discarded.Generation != receipt.Source.Generation)
                && state.CardObjects.TryGetValue(discarded.ObjectId, out var card) && discarded.Generation < card.ObjectGeneration
            : receipt.Discarded is null);
    }

    private static ResolutionResult CompleteTriggerCost(MatchState state, StackItemState item,
        TriggerCostReceipt? receipt, List<GameEvent> events)
    {
        var conquestCost = item.UnitConquestReturn is not null || BattlefieldConquestManaCost(item) > 0 ? state.PendingPayment : null;
        if (BattlefieldConquestReturnsUnitAsCost(item) && state.PendingPayment is { } battlefieldPayment)
        {
            var closed = BuildPaymentWindowClosedEvent(battlefieldPayment, item.ControllerId, declined: receipt is null);
            events.Add(closed with { Payload = new Dictionary<string, object?>(closed.Payload) {
                ["trigger"] = item.EffectKind, ["sourceObjectId"] = item.SourceObjectId } });
        }
        if ((item.AttachmentObserver is not null || item.BattlefieldConquestMight is not null) && state.PendingPayment is { } payment) {
            var closed = BuildPaymentWindowClosedEvent(payment, item.ControllerId, declined: receipt is null);
            if (item.BattlefieldConquestMight is not null) closed = closed with { Payload = new Dictionary<string, object?>(closed.Payload) {
                ["trigger"] = item.EffectKind, ["sourceObjectId"] = item.SourceObjectId } };
            events.Add(closed);
        }
        if (conquestCost is not null && receipt is not null)
            events.Add(BuildPaymentWindowClosedEvent(conquestCost, item.ControllerId, declined: false));
        if (receipt is not null && item.UnitEvent is { } once && SelectedUnitEventSpec(once)?.OncePerTurn == true)
        {
            if (UnitEventOnceUsed(state, item.SourceObjectId, once))
                return RejectWithCorePrompts(state, "此触发技能的本回合次数已用尽。", ErrorCodes.InvalidTarget);
            state = state with { UntilEndOfTurnEffects = [..state.UntilEndOfTurnEffects, UnitEventOnceMarker(item.SourceObjectId, once)] };
        }
        var paid = receipt is null ? null : item with { TriggerCost = receipt };
        if (paid is not null && StagesTargetsForCost(item))
            return CompleteTriggerTargetConfirmation(EndPreviousEquipmentUnitTransformation(
                state with { Tick = state.Tick + 1, PendingPayment = null }, paid, events), paid, events);
        var next = RestoreAfterTriggerConfirmation(state with { Tick = state.Tick + 1,
            PendingCardChoice = null, PendingPayment = null,
            StackItems = state.StackItems.Where(i => paid is not null || i.StackItemId != item.StackItemId)
                .Select(i => i.StackItemId == item.StackItemId ? paid! : i).ToArray() }, item);
        if (paid is not null) next = EndPreviousEquipmentUnitTransformation(next, paid, events);
        var confirmation = conquestCost is not null
            ? BuildTriggerPaymentPayload(conquestCost, item.ControllerId)
            : new Dictionary<string, object?> { ["playerId"] = item.ControllerId, ["sourceObjectId"] = item.FieldContext?.Kind is EquipmentDeathReturnKind or StunMoveSourceKind || IsOptionalDeckReveal(item) || item.RecastContext is not null || HasLastBreathSourceRecycleCost(item) ? ResolutionResult.VisibleObjectIdForViewer(state, item.SourceObjectId, ProjectionViewers.Spectator) : item.SourceObjectId };
        confirmation["stackItemId"] = item.StackItemId;
        if (receipt?.ReturnedUnit is { } returned)
        {
            confirmation["returnedObjectId"] = returned.ObjectId;
            confirmation["returnedObjectGeneration"] = returned.Generation;
        }
        if ((item.BattlefieldConquestMight is not null || BattlefieldConquestReturnsUnitAsCost(item))
            && state.PendingPayment is { } conquestPayment) {
            confirmation["trigger"] = item.EffectKind; confirmation["paymentId"] = conquestPayment.PaymentId;
            confirmation["paymentWindow"] = conquestPayment.PaymentWindow;
        }
        events.Add(new(receipt is null ? "TRIGGER_PAYMENT_DECLINED" : "TRIGGER_CONFIRMED",
            receipt is null ? "放弃并移除触发技能" : "已确认触发技能，双方可以响应", confirmation));
        if (conquestCost is not null && receipt is null)
            events.Add(BuildPaymentWindowClosedEvent(conquestCost, item.ControllerId, declined: true));
        return new(true, null, next, events, ResolutionResult.BuildSnapshots(next), BuildCorePrompts(next));
    }

    private static ResolutionResult ResolveTriggerCostChoice(MatchState state, PendingCardChoiceState choice, IReadOnlyList<string> selected)
    {
        if (!ValidTriggerCostChoice(state, choice))
            return RejectWithCorePrompts(state, "触发技能的费用选择已失效。", ErrorCodes.InvalidTarget);
        var item = state.StackItems.Single(i => i.StackItemId == choice.ResolvingStackItemId);
        if (selected.Count == 0) return CompleteTriggerCost(state, item, null, []);
        if (HasRecycleOtherUnitCost(item)) return PayRecycleOtherUnitCost(state, item, selected[0]);
        if (LeadingTriggerCost(item) is { RecycleSelf: true })
            return PayLastBreathSourceRecycleCost(state, item, selected);
        if (LeadingTriggerCost(item) is { DestroySelf: true })
            return PayTriggerDestructionCost(state, item, selected);
        if (LeadingTriggerCost(item) is { DestroyPermanents: > 0 } sacrifice) {
            if (selected.Count != sacrifice.DestroyPermanents
                || selected.Any(id => !TriggerCostChoices(state, item).Contains(id, StringComparer.Ordinal)))
                return RejectWithCorePrompts(state, "必须选择完整的摧毁费用，或不选以放弃技能。", ErrorCodes.InvalidTarget);
            return PayTriggerDestructionCost(state, item, selected);
        }
        if (LeadingTriggerCost(item) is { BanishSelf: true }) {
            var banishZones = NormalizeZonesForSeats(state); var banishCards = state.CardObjects.ToDictionary();
            if (!TryRemoveFieldTargetCore(banishZones, banishCards, item.SourceObjectId, true, out var removed))
                return RejectWithCorePrompts(state, "无法支付放逐此单位的费用。", ErrorCodes.InvalidTarget);
            return CompleteTriggerCost(state with { PlayerZones = banishZones, CardObjects = banishCards,
                ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, banishZones) }, item,
                new(new(item.SourceObjectId, TriggerCostSourceGeneration(item)), SourceWasBanished: true),
                CaptureOwnedFieldBanish(BuildFieldRemovalEvents("单位触发技能费用", item, item.SourceObjectId, removed),
                    banishZones, banishCards, item.ControllerId, item.SourceObjectId).ToList());
        }
        if (LeadingTriggerCost(item) is { BanishGraveyardCard: true }) {
            var banishZones = NormalizeZonesForSeats(state); var id = selected[0];
            var owner = banishZones.Single(p => p.Value.Graveyard.Contains(id)).Key;
            var paid = new ObjectBinding(id, state.CardObjects[id].ObjectGeneration);
            banishZones[owner] = banishZones[owner] with { Graveyard = RemoveFromZone(banishZones[owner].Graveyard, id),
                Banished = [..banishZones[owner].Banished, id] };
            var banishNext = state with { PlayerZones = banishZones, ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, banishZones) };
            return CompleteTriggerCost(banishNext, item, new(new(item.SourceObjectId, TriggerCostSourceGeneration(item)), Banished: paid),
                [CaptureOwnedBanishObservers(new("CARD_BANISHED", "放逐废牌堆卡牌作为触发技能费用", new Dictionary<string, object?> {
                    ["playerId"] = item.ControllerId, ["sourceObjectId"] = item.SourceObjectId, ["targetObjectId"] = id,
                    ["sourceZone"] = "GRAVEYARD", ["destinationZone"] = "BANISHED" }),
                    banishZones, state.CardObjects, item.ControllerId, [id])]);
        }
        if (LeadingTriggerCost(item) is { DestroyLocalUnit: true })
            return PayTriggerDestructionCost(state, item, selected[0]);
        if (LeadingTriggerCost(item) is { ConsumeBoon: true })
            return PayTriggerBoonCost(state, item, selected);
        if (LeadingTriggerCost(item) is { Exhaust: false, Discard: false })
            return CompleteTriggerCost(state, item, new(new(item.SourceObjectId, TriggerCostSourceGeneration(item))), []);
        var zones = NormalizeZonesForSeats(state);
        var cards = state.CardObjects.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        var source = cards[item.SourceObjectId];
        var events = new List<GameEvent>();
        var pools = state.RunePools.ToDictionary();
        ObjectBinding? discarded = null;
        var outcome = HandDiscardOutcome.Invalid;
        if (LeadingTriggerCost(item)!.Discard)
        {
            var card = cards[selected[0]];
            outcome = ResolveSingleHandDiscard(state, zones, cards, pools, item.ControllerId, card.ObjectId, events);
            if (outcome == HandDiscardOutcome.Invalid)
                return RejectWithCorePrompts(state, "无法支付所选弃牌费用。", ErrorCodes.InvalidTarget);
            discarded = new(card.ObjectId, card.ObjectGeneration);
            if (outcome == HandDiscardOutcome.Discarded)
                events.Add(new("CARD_DISCARDED", "弃置所选手牌作为触发技能费用", new Dictionary<string, object?> {
                    ["playerId"] = item.ControllerId, ["sourceObjectId"] = source.ObjectId, ["targetObjectId"] = card.ObjectId,
                    ["destinationZone"] = "GRAVEYARD", ["reason"] = TriggerCostWindow }));
            if (HasGraveyardConquestDiscardCost(item))
            {
                var binding = new Dictionary<string, object?> {
                    ["playerId"] = item.ControllerId, ["sourceObjectId"] = source.ObjectId, ["targetObjectId"] = card.ObjectId,
                    ["sourceGeneration"] = TriggerCostSourceGeneration(item), ["targetGeneration"] = card.ObjectGeneration,
                    ["stackItemId"] = item.StackItemId, ["choiceId"] = "TRIGGER-COST:" + item.StackItemId,
                    ["choiceWindow"] = TriggerCostWindow, ["reason"] = TriggerCostWindow };
                if (outcome == HandDiscardOutcome.Discarded)
                {
                    binding["destinationZone"] = "GRAVEYARD";
                    events[^1] = events[^1] with { Payload = binding };
                }
                else
                {
                    binding["discardReplaced"] = true;
                    events.Add(new("COST_PAID", "替换事件已支付触发技能的弃牌费用", binding));
                }
            }
        }
        if (LeadingTriggerCost(item)!.Exhaust)
        {
            var fieldSource = HasFieldSourceExhaustCost(item);
            cards[source.ObjectId] = fieldSource ? ExhaustForInstruction(zones, cards, source) : source with { IsExhausted = true };
            var exhaustedEvent = fieldSource && !zones[item.ControllerId].LegendZone.Contains(source.ObjectId)
                ? source.Tags.Contains(CardObjectTags.EquipmentCard) ? "EQUIPMENT_EXHAUSTED" : "UNIT_EXHAUSTED"
                : "LEGEND_EXHAUSTED";
            events.Add(new(exhaustedEvent, "支付休眠费用", new Dictionary<string, object?> {
                ["playerId"] = item.ControllerId, ["sourceObjectId"] = source.ObjectId, ["reason"] = TriggerCostWindow }));
        }
        if (outcome == HandDiscardOutcome.Discarded)
            ResolveHandCardsDiscardedReadyPowerTriggers(zones, cards, item.ControllerId, "CARD_DISCARDED", source.ObjectId, selected, events);
        var next = state with { PlayerZones = zones, CardObjects = cards, RunePools = pools,
            ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, zones),
            UntilEndOfTurnEffects = outcome != HandDiscardOutcome.Discarded ? state.UntilEndOfTurnEffects
                : MarkPlayerDiscardedHandCardsThisTurn(state.UntilEndOfTurnEffects, item.ControllerId, selected, zones) };
        return CompleteTriggerCost(next, item, new(new(source.ObjectId, TriggerCostSourceGeneration(item)), discarded), events);
    }

    private static ResolutionResult PayTriggerDestructionCost(MatchState state, StackItemState item, string id)
        => PayTriggerDestructionCost(state, item, [id]);

    private static ResolutionResult PayTriggerDestructionCost(MatchState state, StackItemState item, IReadOnlyList<string> ids)
    {
        var zones = NormalizeZonesForSeats(state);
        var cards = state.CardObjects.ToDictionary(e => e.Key, e => e.Value);
        var paid = ids.Select(id => new ObjectBinding(id, cards[id].ObjectGeneration)).ToArray();
        var removal = ResolveFieldDestructions(state, zones, cards, item,
            state.DestroyedUnitOwnerIdsThisTurn.ToHashSet(StringComparer.Ordinal), state.RunePools,
            objectLocations: state.ObjectLocations, explicitDestroyObjectIds: ids.ToHashSet(StringComparer.Ordinal));
        if (removal.Events.Count == 0)
            return RejectWithCorePrompts(state, "无法支付所选摧毁费用。", ErrorCodes.InvalidTarget);
        var events = removal.Events.ToList();
        var next = state with { PlayerZones = zones, CardObjects = cards, RunePools = removal.RunePools,
            ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, zones),
            TriggerQueue = state.TriggerQueue.Concat(removal.TriggerQueue).ToArray(),
            DestroyedUnitOwnerIdsThisTurn = MergeDestroyedUnitOwnerIds(state.DestroyedUnitOwnerIdsThisTurn, removal.DestroyedUnitOwnerIds) };
        return CompleteTriggerCost(next, item, new(new(item.SourceObjectId, TriggerCostSourceGeneration(item)), DestructionTarget: LeadingTriggerCost(item)!.DestroyLocalUnit ? paid.Single() : null,
            DestroyedPermanents: LeadingTriggerCost(item) is { DestroySelf: true } or { DestroyPermanents: > 0 } ? paid : null), events);
    }

    private static ResolutionResult PayTriggerBoonCost(MatchState state, StackItemState item, IReadOnlyList<string> selected)
    {
        if (selected.Count != 1 || !TriggerCostChoices(state, item).Contains(selected[0], StringComparer.Ordinal))
            return RejectWithCorePrompts(state, "无法消耗所选增益作为触发费用。", ErrorCodes.InvalidTarget);
        var id = selected[0];
        var zones = NormalizeZonesForSeats(state);
        var cards = state.CardObjects.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        var target = cards[id];
        var events = new List<GameEvent>();
        using (new MightInstructionScope(state, zones, cards, events))
        {
            cards[id] = BoonRules.Consume(target);
            events.Add(CaptureBoonConsumption(new("BOON_CONSUMED", "消耗所选友方单位或装备的增益作为触发费用", new Dictionary<string, object?> {
                ["playerId"] = item.ControllerId, ["sourceObjectId"] = item.SourceObjectId,
                ["sourceGeneration"] = TriggerCostSourceGeneration(item), ["targetObjectId"] = id,
                ["targetGeneration"] = target.ObjectGeneration, ["stackItemId"] = item.StackItemId,
                ["previousPower"] = target.Power, ["power"] = target.Power - 1, ["reason"] = item.EffectKind }), zones, cards));
        }
        return CompleteTriggerCostAfterCleanup(state, zones, cards, item,
            new TriggerCostReceipt(new(item.SourceObjectId, TriggerCostSourceGeneration(item))) {
                ConsumedBoon = new(id, target.ObjectGeneration) }, events);
    }

    // CN 143.2.b: a payment that lowers might (a consumed boon, a unit that leaves with its static effects)
    // can make marked damage lethal. Finish that payment before either player can respond.
    private static ResolutionResult CompleteTriggerCostAfterCleanup(MatchState state, Dictionary<string, PlayerZones> zones,
        Dictionary<string, CardObjectState> cards, StackItemState item, TriggerCostReceipt receipt, List<GameEvent> events)
    {
        var changed = state with { PlayerZones = zones, CardObjects = cards };
        var locations = ReconcileObjectLocations(state.ObjectLocations, zones);
        var cleanup = RunStateBasedCleanupLoop(changed, zones, cards, item, state.RunePools,
            objectLocations: locations, destroyedUnitOwnerIdsAlreadyThisTurn: state.DestroyedUnitOwnerIdsThisTurn);
        events.AddRange(cleanup.Events);
        return CompleteTriggerCost(changed with { ObjectLocations = ReconcileObjectLocations(locations, zones),
            RunePools = cleanup.RunePools, TriggerQueue = state.TriggerQueue.Concat(cleanup.TriggerQueue).ToArray(),
            DestroyedUnitOwnerIdsThisTurn = MergeDestroyedUnitOwnerIds(state.DestroyedUnitOwnerIdsThisTurn,
                cleanup.DestroyedUnitOwnerIds) }, item, receipt, events);
    }

    // A resource ability used while the window is open can take the staged target away.
    private static bool StagedTargetsRemain(MatchState state, StackItemState item)
        => item.TargetObjectIds.All(id => state.CardObjects.GetValueOrDefault(id)?.ObjectGeneration == item.TargetGenerations![id])
            && item.TargetObjectIds.All(UnitEventInstructionTargets(state, item).Contains);

    // Paying a skill to play its own source from the graveyard is paying to play that card, so resources restricted
    // to playing such a card may pay (official Radiance FAQ on Immortal Phoenix and Careful Restorer).
    private static CardBehaviorDefinition? PlayedForSkillCost(StackItemState item)
        => (item.GraveyardPlay is not null || IsUnitEventSelfGraveSpellPlay(item)
                || item.HighCostPlayObserver is { } highCost && HighCostPlaysSourceFromGraveyard(highCost.CardNo))
            && item.CardNo is { } cardNo && CardBehaviorRegistry.TryGetByCardNo(cardNo, out var behavior) ? behavior : null;

    private static PowerPaymentPurpose TriggerCostPowerPurpose(MatchState state, StackItemState item)
    {
        if (PlayedForSkillCost(item) is { } played) return PowerPurposeForPlay(played);
        // CN 359.3.f.3、383.3.a、809.1.d：法盾由触发技能支付，来源离场后仍按触发时那一代的类型判断。
        var id = item.SourceObjectId;
        var departure = state.Departure(id, null);
        var field = item.FieldContext;
        var generation = field?.SourceGeneration ?? OtherTriggerSourceGeneration(item) ?? departure?.Generation
            ?? state.CardObjects.GetValueOrDefault(id)?.ObjectGeneration;
        if (generation is not { } source) return PowerPaymentPurpose.Other;

        var tick = item.UnitEvent?.CapturedTick ?? item.LastBreathBattlefieldDamage?.CreatedAtTick
            ?? item.StandbyObserver?.Unit?.CapturedTick ?? item.EmpowerInteraction?.CapturedTick
            ?? item.ReadyObjectTrigger?.CapturedTick ?? item.HighCostPlayObserver?.CapturedTick
            ?? item.UnitPlayMight?.CapturedTick ?? item.MovementObserver?.CapturedTick
            ?? field?.Disarm?.CapturedTick ?? field?.StunObserver?.CapturedTick ?? field?.PaidUnitTrigger?.CapturedTick
            ?? field?.AttackMightDamage?.CapturedTick ?? field?.EmpoweredTransition?.CapturedTick
            ?? departure?.DepartedTick ?? state.PhysicalDeparture(new(id, source))?.Tick ?? state.Tick;
        return state.HadType(id, source, type: CardObjectTags.EquipmentCard, atTick: tick)
            ? PowerPaymentPurpose.Equipment : PowerPaymentPurpose.Other;
    }

    private static ManaPaymentPurpose SkillCostManaPurpose(StackItemState item)
        => PlayedForSkillCost(item) is { } played ? ManaPurposeForPlay(played) : ManaPaymentPurpose.Other;

    // This window counts the colored power in PowerCost.
    private static PaymentCostRules.PaymentPlan TriggerCostPaymentPlan(MatchState state, PendingPaymentState pending, StackItemState item)
        => new(pending.PaymentId, pending.PaymentWindow, item.ControllerId,
            baseManaCost: pending.ManaCost, totalManaCost: pending.ManaCost,
            genericPowerCost: pending.PowerCost - pending.PowerCostByTrait.Values.Sum(), totalPowerCost: pending.PowerCost,
            powerCostByTrait: pending.PowerCostByTrait,
            legalPaymentChoiceIds: pending.LegalPaymentChoiceIds,
            reason: pending.Reason, sourceObjectId: item.SourceObjectId,
            manaPurpose: SkillCostManaPurpose(item), powerPurpose: TriggerCostPowerPurpose(state, item));

    // The pools shown with a payment leave restricted resources out, so what they paid is named apart.
    private static void AddRestrictedResourcesSpent(Dictionary<string, object?> details, MatchState state,
        PaymentCostRules.PaymentCommitResult committed, string player)
    {
        var before = state.RunePools.GetValueOrDefault(player, RunePool.Empty);
        var after = committed.RunePools.GetValueOrDefault(player, RunePool.Empty);
        if (before.SpellOnlyMana != after.SpellOnlyMana) details["spellOnlyManaSpent"] = before.SpellOnlyMana - after.SpellOnlyMana;
        if (before.UnitPlayOrUnitAbilityOnlyMana != after.UnitPlayOrUnitAbilityOnlyMana)
            details["unitPlayOrUnitAbilityOnlyManaSpent"] = before.UnitPlayOrUnitAbilityOnlyMana - after.UnitPlayOrUnitAbilityOnlyMana;
        if (before.UnitOrEquipmentPlayOnlyPower == after.UnitOrEquipmentPlayOnlyPower) return;
        details["unitOrEquipmentPlayOnlyPowerSpent"] = before.UnitOrEquipmentPlayOnlyPower - after.UnitOrEquipmentPlayOnlyPower;
        details["remainingUnitOrEquipmentPlayOnlyPower"] = after.UnitOrEquipmentPlayOnlyPower;
    }

    private static ResolutionResult ResolveTriggerCostPayment(MatchState state, PlayerIntent intent, PendingPaymentState pending,
        IReadOnlyList<string> choices, int rawCount)
    {
        if (!ValidTriggerCostPayment(state, pending) || choices.Count != 1 || rawCount != 1)
            return RejectWithCorePrompts(state, "请选择支付或放弃。", ErrorCodes.InvalidTarget);
        var item = state.StackItems.Single(i => i.StackItemId == pending.ResolvingStackItemId);
        if (!pending.LegalPaymentChoiceIds.Contains(choices[0], StringComparer.Ordinal))
            return RejectWithCorePrompts(state, "请选择支付或放弃。", ErrorCodes.InvalidTarget);
        if (choices[0] == "DECLINE" || StagesTargetsForCost(item) && !StagedTargetsRemain(state, item))
            return CompleteTriggerCost(state, item, null, []);
        var plan = TriggerCostPaymentPlan(state, pending, item);
        var committed = PaymentCostRules.TryCommitPayment(plan, state.RunePools, state.PlayerExperience, state: state);
        if (!committed.Accepted) return RejectWithCorePrompts(state, "资源不足，可以先使用符文或反应资源技能，或放弃此技能。", ErrorCodes.InsufficientCost);
        var details = new Dictionary<string, object?> { ["sourceObjectId"] = item.FieldContext?.Kind is EquipmentDeathReturnKind or StunMoveSourceKind || HasLastBreathSourceRecycleCost(item) ? ResolutionResult.VisibleObjectIdForViewer(state, item.SourceObjectId, ProjectionViewers.Spectator) : item.SourceObjectId };
        AddRestrictedResourcesSpent(details, state, committed, item.ControllerId);
        if (item.BattlefieldConquestMight is not null || item.UnitConquestReturn is not null || BattlefieldConquestReturnsUnitAsCost(item)) {
            details["reason"] = item.EffectKind; details["paymentChoiceIds"] = choices.ToArray();
            details["mana"] = pending.ManaCost; details["power"] = pending.PowerCost;
            if (item.UnitConquestReturn is not null) details["powerByTrait"] = pending.PowerCostByTrait;
        }
        if (BattlefieldConquestManaCost(item) > 0)
        {
            details["reason"] = item.EffectKind;
            details["mana"] = pending.ManaCost;
            details["paymentChoiceIds"] = choices.ToArray();
            details["stackItemId"] = item.StackItemId;
        }
        var paid = state with { RunePools = committed.RunePools, PlayerExperience = committed.PlayerExperience };
        var events = new List<GameEvent> { new("COST_PAID", "支付触发技能的基础费用",
            PaymentCostRules.BuildCostPaidPayload(plan, committed.RunePools, committed.PlayerExperience, details)) };
        if (LeadingTriggerCost(item)!.Exhaust)
        {
            if (!TriggerCostChoices(state, item).Contains(item.SourceObjectId, StringComparer.Ordinal))
                return RejectWithCorePrompts(state, "无法支付来源休眠费用。", ErrorCodes.InvalidTarget);
            var cards = state.CardObjects.ToDictionary();
            var source = cards[item.SourceObjectId];
            cards[source.ObjectId] = ExhaustForInstruction(state.PlayerZones, cards, source);
            paid = paid with { CardObjects = cards };
            var kind = state.PlayerZones[item.ControllerId].LegendZone.Contains(source.ObjectId)
                ? "LEGEND_EXHAUSTED" : source.Tags.Contains(CardObjectTags.EquipmentCard) ? "EQUIPMENT_EXHAUSTED" : "UNIT_EXHAUSTED";
            events.Add(new(kind, "支付触发技能的休眠费用", new Dictionary<string, object?> {
                ["playerId"] = item.ControllerId, ["sourceObjectId"] = source.ObjectId, ["reason"] = TriggerCostWindow }));
        }
        var receipt = new TriggerCostReceipt(new(item.SourceObjectId, TriggerCostSourceGeneration(item)),
            Power: LeadingTriggerCost(item)!.Power, Mana: pending.ManaCost);
        if (BattlefieldConquestReturnsUnitAsCost(item))
        {
            var unitId = choices[0][ReturnLocalUnitPaymentPrefix.Length..];
            var unit = state.CardObjects[unitId];
            if (!TryPayReturnLocalUnitCost(paid, item, unitId, events, out paid))
                return RejectWithCorePrompts(state, "无法让所选单位返回手牌。", ErrorCodes.InvalidTarget);
            receipt = receipt with { ReturnedUnit = new(unitId, unit.ObjectGeneration) };
        }
        var completed = CompleteTriggerCost(paid, item, receipt, events);
        return completed.Accepted ? completed : RejectWithCorePrompts(state, completed.ErrorMessage!, ErrorCodes.InvalidTarget);
    }
}
