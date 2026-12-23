using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class CoreRuleEngine
{
    internal static IReadOnlyList<string> StandbyPlaySources(MatchState state,string player)
        => state.PlayerZones.TryGetValue(player,out var zones) ? zones.Battlefields.Where(id=>
            state.CardObjects.TryGetValue(id,out var card) && card.ControllerId==player && StandbyRules.ValidPlacement(state,card)
            && state.TurnNumber>card.StandbyPlacement!.TurnNumber
            && !StandbyRules.EnemyPreventsPlayHere(state,player,card.StandbyPlacement.Battlefield.ObjectId)).ToArray() : [];

    internal static CardBehaviorDefinition StandbyPlayBehavior(MatchState state,string player,string source,CardBehaviorDefinition behavior)
        => StandbyPlaySources(state,player).Contains(source) ? StandbyDefinition(behavior with {
            CanPlayDuringPriority=true, CanPlayDuringSpellDuel=true, IgnorePrintedPowerCost=true,
            StandbyPlayFrom=state.CardObjects[source].StandbyPlacement }, state.CardObjects[source].StandbyPlacement) : behavior;

    private static bool HasStandbyCountedPlayAbility(CardBehaviorDefinition behavior)
        => behavior.StandbyPlayFrom is not null && behavior.StandbyReactionMainDeckLookCount > 0;

    private static bool HasStandbyAttachmentPlayAbility(CardBehaviorDefinition behavior)
        => behavior.StandbyPlayFrom is not null && behavior.PlaysSourceToBaseAsEquipment && StandbyRules.AttachesSelfOnPlay(behavior.CardNo);

    private static CardBehaviorDefinition StandbyDefinition(CardBehaviorDefinition behavior, StandbyPlacement? origin)
        => origin is not null && behavior.StandbyReactionMainDeckLookCount > 0
            ? behavior with { StandbyPlayFrom = origin, RequiredTargetCount = behavior.StandbyReactionMaxTargetCount,
                MinTargetCount = behavior.StandbyReactionMaxTargetCount, TargetScope = behavior.StandbyReactionTargetScope }
            : origin is not null && behavior.PlaysSourceToBaseAsEquipment && StandbyRules.AttachesSelfOnPlay(behavior.CardNo)
                ? behavior with { StandbyPlayFrom = origin, RequiredTargetCount = 1, MinTargetCount = 1,
                    TargetScope = CardTargetScopes.FriendlyBattlefieldUnit, TargetRequiredTag = CardObjectTags.UnitCard }
                : behavior with { StandbyPlayFrom = origin };

    // CN 811.1.d.3: a play skill chooses at the battlefield its permanent entered, which another card can make a different one.
    private static CardBehaviorDefinition StandbyDefinition(CardBehaviorDefinition behavior, StackItemState item)
        => StandbyDefinition(behavior, item.PlayedFromStandby) with { StandbyPlaySkill = item.PlayedFromStandby is not null
            && (behavior.PlaysSourceToBaseAsUnit || behavior.PlaysSourceToBaseAsEquipment) ? item : null };

    internal static string StandbyPlayDestination(CardBehaviorDefinition behavior,string destination)
        => behavior.StandbyPlayFrom is { } origin && (behavior.PlaysSourceToBaseAsUnit || behavior.PlaysSourceToBaseAsEquipment)
            && string.IsNullOrEmpty(destination) ? "BATTLEFIELD:"+origin.Battlefield.ObjectId : destination;

    internal static bool StandbyTargetAllowed(MatchState state,CardBehaviorDefinition behavior,string target,int index)
    {
        if(behavior.StandbyPlayFrom is not { } origin)return true;
        var scope=PlayCardTargetScopeForBehavior(behavior);
        // Only explicit nonlocal instructions override the original battlefield.
        if(scope is CardTargetScopes.BaseUnit or CardTargetScopes.FriendlyBaseUnit or CardTargetScopes.Legend
            or CardTargetScopes.OpponentHandCard
            or CardTargetScopes.FriendlyGraveyardCard or CardTargetScopes.OpponentGraveyardCard or CardTargetScopes.AnyGraveyardCard
            or CardTargetScopes.OpponentMainDeckTopCard or CardTargetScopes.AnyMainDeckTopFiveCard or CardTargetScopes.StackSpell
            || scope==CardTargetScopes.FriendlyMainDeckCard && index>=behavior.MainDeckLookTargetStartIndex
            || (scope is CardTargetScopes.FriendlyUnitThenStackSpell or CardTargetScopes.FriendlyBattlefieldUnitThenStackSpell) && index>0
            // The skill chooses its own battlefield. Its dependent unit target follows that choice.
            || behavior.PlaysSourceToBaseAsUnit && scope == CardTargetScopes.BattlefieldThenEnemyUnit
            || behavior.TargetReferencedMovement is { ReferenceIsBattlefield: true } movement && index == movement.MovingTargetIndex
            || behavior.SwapsSourceWithFirstTargetLocation || behavior.SwapsTargetLocations && index>0)return true;
        // CN 811.1.d.3.a: the skill asks its permanent for the battlefield. Once that permanent has left the field, no target is legal.
        if(behavior.StandbyPlaySkill is { } skill && PlayInstructionSource(state,skill) is { } source
            && CombatMightSourceLocation(state,source.ObjectId,source.Generation) is null)return false;
        // A friendly unit is still chosen at the battlefield the card was hidden at.
        if(scope!=CardTargetScopes.FriendlyUnit
            && TryParseBattlefieldDestination(behavior.StandbyPlaySkill?.Destination ?? behavior.StandbyPlayTo,out var entered))
            return state.ObjectLocations.TryGetValue(target,out var at) && at.Zone=="BATTLEFIELD" && at.BattlefieldObjectId==entered;
        return origin.Battlefield is { ObjectId: not null }
            && state.CardObjects.TryGetValue(origin.Battlefield.ObjectId,out var field) && field.ObjectGeneration==origin.Battlefield.Generation
            && state.ObjectLocations.TryGetValue(target,out var location) && location.Zone=="BATTLEFIELD"
            && (target==origin.Battlefield.ObjectId || location.BattlefieldObjectId==origin.Battlefield.ObjectId);
    }

    internal static IReadOnlyList<string> StandbyHideSources(MatchState state,string player)
        => state.PlayerZones.TryGetValue(player,out var zones) ? zones.Hand.Concat(zones.ChampionZone).Where(id=>
            state.CardObjects.TryGetValue(id,out var card) && !card.IsFaceDown && SourceObjectControlledByPlayerOrLegacyOwned(card,player)
            && CardBehaviorRegistry.TryGetByCardNo(card.CardNo??"",out _)
            && StandbyRules.HasPrintedKeyword(card.CardNo))
            .Distinct(StringComparer.Ordinal).ToArray() : [];

    internal static IReadOnlyList<string> StandbyHideBattlefields(MatchState state,string player)
        => BattlefieldLocalRules.ControlledBy(state,player).Where(field=>
        {
            return StandbyCapacityRules.Occupants(state, field.ObjectId).Length
                < StandbyCapacityRules.Capacity(state, player, field.ObjectId);
        }).Select(field=>field.ObjectId).Order(StringComparer.Ordinal).ToArray();

    private static ResolutionResult ResolveStandbyHide(MatchState state,PlayerIntent intent,HideCardCommand command)
    {
        if (state.Phase!=MatchPhases.Main || state.TimingState!=TimingStates.NeutralOpen
            || state.TurnPlayerId!=intent.PlayerId || state.StackItems.Count>0)
            return RejectWithCorePrompts(state,"待命埋伏只能在当前玩家的开放主阶段提交。",ErrorCodes.PhaseNotAllowed);
        if (!CardBehaviorRegistry.TryGetByCardNo(command.CardNo, out var behavior))
            return RejectWithCorePrompts(state, "这张牌暂不支持待命布置。", ErrorCodes.UnsupportedCardBehavior);
        if (!state.PlayerZones.TryGetValue(intent.PlayerId, out var ownZones)
            || !ownZones.Hand.Concat(ownZones.ChampionZone).Contains(command.SourceObjectId))
            return RejectWithCorePrompts(state, "待命埋伏只能选择自己手牌中的牌。", ErrorCodes.CardNotInHand);
        if (!TryExtractAbilityRunePaymentResourceActions(state, intent.PlayerId, NormalizeOptionalCosts(command.OptionalCosts),
                out var costs, out var resourceActions, out var recycledRunes))
            return RejectWithCorePrompts(state, "待命支付包含非法或重复的符文资源动作。", ErrorCodes.InvalidTarget);
        var teemoPermission = HasTeemoStandbyHidePermission(state, intent.PlayerId);
        var freePermission = HasFreeStandbyHidePermission(state, intent.PlayerId);
        if (costs.Count != 1 || costs[0] is not (StandbyHideOptionalCost or StandbyHideTeemoOptionalCost or StandbyHideFreeOptionalCost)
            || costs[0] == StandbyHideTeemoOptionalCost && !teemoPermission
            || costs[0] == StandbyHideFreeOptionalCost && !freePermission)
            return RejectWithCorePrompts(state, $"{behavior.DisplayName} 不能以该费用进行待命埋伏。", ErrorCodes.InvalidPayload);
        if (!TryParseBattlefieldDestination(command.Destination, out var fieldId))
            return RejectWithCorePrompts(state, $"{behavior.DisplayName} 不能以该去向进行待命埋伏。", ErrorCodes.UnsupportedCardBehavior);
        if (!state.CardObjects.TryGetValue(command.SourceObjectId, out var source) || string.IsNullOrWhiteSpace(source.CardNo))
            return RejectWithCorePrompts(state, "待命埋伏需要服务端已确认的手牌信息。", ErrorCodes.InvalidTarget);
        if (source.CardNo != command.CardNo)
            return RejectWithCorePrompts(state, "待命埋伏的手牌信息与提交的牌不匹配。", ErrorCodes.InvalidTarget);
        if (!SourceObjectControlledByPlayerOrLegacyOwned(source, intent.PlayerId))
            return RejectWithCorePrompts(state, "待命埋伏只能选择自己控制的手牌。", ErrorCodes.InvalidTarget);
        if (source.IsFaceDown)
            return RejectWithCorePrompts(state, "待命布置来源必须正面朝上。", ErrorCodes.InvalidTarget);
        var permission = costs[0] switch {
            StandbyHideOptionalCost when StandbyRules.HasPrintedKeyword(source.CardNo) => "PRINTED",
            StandbyHideTeemoOptionalCost when teemoPermission && StandbyRules.HasPrintedKeyword(source.CardNo) => "TEEMO",
            StandbyHideFreeOptionalCost when freePermission && StandbyRules.HasPrintedKeyword(source.CardNo) => "FREE",
            _ => "" };
        if (permission.Length == 0)
            return RejectWithCorePrompts(state, $"{behavior.DisplayName} 没有待命关键词，不能进行待命埋伏。", ErrorCodes.UnsupportedCardBehavior);
        if (!StandbyHideBattlefields(state, intent.PlayerId).Contains(fieldId))
            return RejectWithCorePrompts(state, "请选择你控制且仍有待命空位的战场。", ErrorCodes.InvalidTarget);
        var mana=permission=="TEEMO" ? 1 : 0;var power=permission=="PRINTED" ? 1 : 0;
        var payment=new PaymentCostRules.PaymentPlan(PaymentCostRules.BuildPaymentId(state.Tick+1,"HIDE_CARD",intent.PlayerId,command.SourceObjectId),
            "HIDE_CARD",intent.PlayerId,baseManaCost:mana,totalManaCost:mana,genericPowerCost:power,totalPowerCost:power,
            optionalCostIds:costs,paymentResourceActionIds:resourceActions,reason:"STANDBY_HIDE",sourceObjectId:command.SourceObjectId);
        // CN 204.4.b.1 and 811.1.b: resource reactions can fund the chosen hide fee.
        // A rune can be tapped then recycled, so validate and apply the declared order.
        var pool = state.RunePools.GetValueOrDefault(intent.PlayerId, RunePool.Empty);
        if (!TryPreviewOrderedPaymentResources(state, intent.PlayerId, pool, resourceActions, out var adjusted))
            return RejectWithCorePrompts(state, "待命支付中的符文顺序或资源容量无效。", ErrorCodes.InvalidTarget);
        if (!PaymentCostRules.AuthorizePayment(payment, adjusted, state: state).Accepted)
            return RejectWithCorePrompts(state, "待命所需资源不足。", ErrorCodes.InsufficientCost);
        var zones=NormalizeZonesForSeats(state);
        var cards=state.CardObjects.ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal);
        var locations=ReconcileObjectLocations(state.ObjectLocations,zones);
        var events=new List<GameEvent>();
        var pools = state.RunePools.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        if (!TryApplyOrderedPaymentResources(state, intent.PlayerId, resourceActions,
                zones, ref cards, locations, ref pools, events, payment.PaymentWindow, payment.PaymentId))
            return RejectWithCorePrompts(state, "待命支付中的符文顺序或来源无效。", ErrorCodes.InvalidTarget);
        var committed=PaymentCostRules.TryCommitPayment(payment,pools,state.PlayerExperience, state: state);
        if(!committed.Accepted)return RejectWithCorePrompts(state,"待命所需资源不足。",ErrorCodes.InsufficientCost);
        var own=zones[intent.PlayerId];
        zones[intent.PlayerId]=own with {Hand=RemoveFromZone(own.Hand,source.ObjectId),ChampionZone=RemoveFromZone(own.ChampionZone,source.ObjectId),
            Battlefields=own.Battlefields.Append(source.ObjectId).ToArray()};
        var placement=new StandbyPlacement(source.ObjectId,source.ObjectGeneration+1,source.CardNo!,intent.PlayerId,
            new(fieldId,state.CardObjects[fieldId].ObjectGeneration),state.TurnNumber,state.Tick+1,permission,StandbyRules.TextHash(source.CardNo!));
        cards[source.ObjectId]=source with {IsFaceDown=true,IsAttacking=false,IsDefending=false,IsExhausted=false,
            ControllerId=intent.PlayerId,StandbyPlacement=placement,Tags=source.Tags.Append(CardObjectTags.Standby).Distinct(StringComparer.Ordinal).OrderBy(tag=>tag,StringComparer.Ordinal).ToArray()};
        locations[source.ObjectId]=new(intent.PlayerId,"BATTLEFIELD",fieldId);
        events.AddRange(new GameEvent[] {
            new("COST_PAID","支付待命布置费用",PaymentCostRules.BuildCostPaidPayload(payment,committed.RunePools,committed.PlayerExperience,
                new Dictionary<string,object?> { ["mana"]=mana,["power"]=power,
                    ["standbyHideCostWaived"]=permission=="FREE", ["teemoStandbyHideReplacement"]=permission=="TEEMO",
                    ["recycledRuneObjectIds"]=recycledRunes.ToArray() })),
            new("CARD_HIDDEN",$"在{GameEventText.ObjectName(state, fieldId, "战场")}布置一张背面待命牌",new Dictionary<string,object?> {
                ["playerId"]=intent.PlayerId,["sourceObjectId"]=source.ObjectId,["destination"]="BATTLEFIELD:"+fieldId,
                ["destinationZone"]="BATTLEFIELD",["battlefieldObjectId"]=fieldId,["isFaceDown"]=true }) });
        var next=state with {Tick=state.Tick+1,PlayerZones=zones,CardObjects=cards,ObjectLocations=locations,
            RunePools=committed.RunePools,PlayerExperience=committed.PlayerExperience};
        return QueueStandbyHiddenUnitObservers(QueueStandbyHiddenTokens(
            new(true,null,next,events,ResolutionResult.BuildSnapshots(next),BuildCorePrompts(next)),
            intent.PlayerId, fieldId), intent.PlayerId);
    }
}
