using System.Text.Json.Serialization;
using Riftbound.Contracts;

namespace Riftbound.Engine;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BattlefieldConquestContext(
    [property: JsonRequired] ObjectBinding Source,
    [property: JsonRequired] string CardNo,
    [property: JsonRequired] string ControllerId,
    [property: JsonRequired] string ConquestSourceObjectId,
    [property: JsonRequired] long ConquestTick)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int AssignedOverkillDamage { get; init; }
}

public sealed partial class CoreRuleEngine
{
    internal const string RuneRecycleSelectionKind = "RUNE_RECYCLE_SELECTION";

    private static TriggerSpec? BattlefieldConquestSpec(string? cardNo)
        => BattlefieldTriggerSpecRules.TryGetTrigger(cardNo, trigger =>
            BattlefieldTriggerSpecRules.IsBattlefieldConquerDrawForOtherBattlefieldsTrigger(trigger)
            || BattlefieldTriggerSpecRules.IsBattlefieldConquerRecycleRuneTrigger(trigger)
            || BattlefieldTriggerSpecRules.IsBattlefieldConquerPayReadyLegendTrigger(trigger)
            || BattlefieldTriggerSpecRules.IsBattlefieldConquerPayCreateGoldTrigger(trigger)
            || BattlefieldTriggerSpecRules.IsBattlefieldConquerPayReturnUnitCreateSandSoldierTrigger(trigger)
            || BattlefieldTriggerSpecRules.IsBattlefieldConquerOverkillCreateWarhawkTrigger(trigger), out var spec) ? spec : null;

    internal static bool IsBattlefieldConquestEffect(string effect)
        => effect is TriggerKinds.BattlefieldConquerDrawForOtherBattlefields or TriggerKinds.BattlefieldConquerRecycleRune
            or TriggerKinds.BattlefieldConquerPayReadyLegend or TriggerKinds.BattlefieldConquerPayCreateGold
            or TriggerKinds.BattlefieldConquerPayReturnUnitCreateSandSoldier or TriggerKinds.BattlefieldConquerOverkillCreateWarhawk;

    internal static bool BattlefieldConquestReturnsUnitAsCost(StackItemState item)
        => item.BattlefieldConquest is not null && item.EffectKind == TriggerKinds.BattlefieldConquerPayReturnUnitCreateSandSoldier;

    internal static bool BattlefieldConquestCreatesUnitToken(StackItemState item)
        => BattlefieldConquestTokenSpec(item) is not null;

    private static TriggerSpec? BattlefieldConquestTokenSpec(StackItemState item)
        => item.BattlefieldConquest is { } context && BattlefieldConquestSpec(context.CardNo) is { CreatedTokenCount: > 0 } spec
            && IsBattlefieldConquestUnitTokenKind(spec.Kind)
            ? spec : null;

    private static bool IsBattlefieldConquestUnitTokenKind(string kind)
        => kind is TriggerKinds.BattlefieldConquerPayReturnUnitCreateSandSoldier
            or TriggerKinds.BattlefieldConquerOverkillCreateWarhawk;

    internal static int BattlefieldConquestManaCost(StackItemState item)
        => item.BattlefieldConquest is { } context && BattlefieldConquestSpec(context.CardNo) is { } spec
            && spec.Kind == item.EffectKind && !IsBattlefieldConquestUnitTokenKind(spec.Kind)
            ? spec.ManaCost.GetValueOrDefault() : 0;

    private static string BattlefieldConquestManaPaymentReason(StackItemState item)
    {
        var context = item.BattlefieldConquest!;
        return item.EffectKind == TriggerKinds.BattlefieldConquerPayCreateGold
            ? BuildBattlefieldConquerGoldPaymentReason(item.SourceObjectId, item.SourceObjectId, context.ConquestSourceObjectId)
            : BuildBattlefieldConquerReadyLegendPaymentReason(item.SourceObjectId, item.SourceObjectId, context.ConquestSourceObjectId);
    }

    internal static string BattlefieldConquestTriggerId(BattlefieldConquestContext context)
        => $"CONQUEST-BATTLEFIELD:{context.ConquestTick}:{context.Source.ObjectId}";

    private static IEnumerable<TriggerQueueItemState> CaptureBattlefieldConquest(
        IReadOnlyDictionary<string, PlayerZones> zones, IReadOnlyDictionary<string, CardObjectState> cards,
        string controller, string battlefield, string conqueror, int assignedOverkillDamage, long tick)
    {
        if (!TryGetBattlefieldCardObject(zones, cards, battlefield, out var id, out var card)
            || BattlefieldConquestSpec(card.CardNo) is not { } spec
            || assignedOverkillDamage < spec.RequiredOverkillDamage.GetValueOrDefault()) yield break;
        var context = new BattlefieldConquestContext(new(id, card.ObjectGeneration), card.CardNo!, controller, conqueror, tick)
        { AssignedOverkillDamage = spec.RequiredOverkillDamage is null ? 0 : assignedOverkillDamage };
        yield return new(BattlefieldConquestTriggerId(context), controller, id, spec.Kind, "BATTLEFIELD_CONQUERED")
        {
            EnqueuedAtTick = tick,
            SourceCardNo = context.CardNo,
            BattlefieldConquest = context
        };
    }

    internal static bool ValidBattlefieldConquestContext(MatchState state, BattlefieldConquestContext context,
        string effect, string source, string controller, string? cardNo)
        => context.Source is { Generation: >= 0 } && context.Source.ObjectId == source
            && context.CardNo == cardNo && BattlefieldConquestSpec(cardNo) is { } spec && spec.Kind == effect
            && (spec.RequiredOverkillDamage is { } overkill ? context.AssignedOverkillDamage >= overkill : context.AssignedOverkillDamage == 0)
            && context.ControllerId == controller && state.Seats.ContainsKey(controller)
            && !string.IsNullOrWhiteSpace(context.ConquestSourceObjectId)
            && context.ConquestTick >= 0 && context.ConquestTick <= state.Tick
            && state.CardObjects.TryGetValue(source, out var battlefield)
            && (battlefield.CardNo == cardNo || ReplacedBattlefieldCard(state, battlefield)?.CardNo == cardNo)
            && battlefield.ObjectGeneration >= context.Source.Generation
            && (state.BattlefieldResolutions.Any(result => result.Kind == "CONQUERED"
                    && result.Tick == context.ConquestTick && result.BattlefieldObjectId == source
                    && result.PlayerId == controller && result.SourceObjectId == context.ConquestSourceObjectId)
                // Full recovery checks the accepted journal when this result has aged out of the public view.
                || state.BattlefieldResolutions.Count == 12
                    && state.BattlefieldResolutions.All(result => result.Tick > context.ConquestTick));

    internal const string ReturnLocalUnitPaymentPrefix = "RETURN_UNIT:";

    private static string[] ReturnLocalUnitPaymentChoices(MatchState state, StackItemState item)
        => state.PlayerZones[item.ControllerId].Battlefields
            .Where(id => state.CardObjects.TryGetValue(id, out var card) && !card.IsFaceDown
                && card.Tags.Contains(CardObjectTags.UnitCard)
                && SourceObjectControlledByPlayerOrLegacyOwned(card, item.ControllerId)
                && BattlefieldLocalRules.AtUnit(state, id)?.ObjectId == item.SourceObjectId)
            .Select(id => ReturnLocalUnitPaymentPrefix + id)
            .ToArray();

    private static bool TryPayReturnLocalUnitCost(MatchState state, StackItemState item, string unitId,
        List<GameEvent> events, out MatchState paid)
    {
        paid = state;
        var zones = NormalizeZonesForSeats(state);
        var cards = state.CardObjects.ToDictionary();
        var canCallRune = TryGetBattlefieldUnitReturnContext(zones, cards, unitId, out var returnPlayer);
        if (!TryReturnTargetToHand(zones, cards, unitId, out var owner, out _)) return false;
        events.Add(BuildReturnedToHandEvent(GameEventText.ObjectName(state, item.SourceObjectId, "技能"),
            item, unitId, owner, wasEquipment: false, reason: item.EffectKind));
        var pools = state.RunePools;
        if (canCallRune && TryResolveBattlefieldUnitReturnedCallRuneTrigger(state,
            zones, cards, pools, returnPlayer, unitId, item.SourceObjectId, events, out var updatedPools))
            pools = updatedPools;
        paid = state with { PlayerZones = zones, CardObjects = cards, RunePools = pools,
            ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, zones) };
        return true;
    }

    private static StackResolutionResult ResolveBattlefieldConquest(MatchState state, StackItemState item)
    {
        var context = item.BattlefieldConquest!;
        if (!ValidBattlefieldConquestContext(state, context, item.EffectKind, item.SourceObjectId, item.ControllerId, item.CardNo))
            throw new InvalidOperationException("Invalid captured battlefield conquest effect.");

        var result = NoopStackResolutionResult(state);
        var player = item.ControllerId;
        var spec = BattlefieldConquestSpec(context.CardNo)!;
        var payload = new Dictionary<string, object?>
        {
            ["playerId"] = player,
            ["battlefieldId"] = item.SourceObjectId,
            ["battlefieldObjectId"] = item.SourceObjectId,
            ["battlefieldCardNo"] = context.CardNo,
            ["trigger"] = spec.Kind,
            ["sourceObjectId"] = ResolutionResult.VisibleObjectIdForViewer(state, context.ConquestSourceObjectId, ProjectionViewers.Spectator)
        };
        if (spec.Kind == TriggerKinds.BattlefieldConquerPayReadyLegend)
            return ResolveBattlefieldConquestReadyLegend(state, item, result, payload);
        if (spec.Kind == TriggerKinds.BattlefieldConquerPayCreateGold)
            return ResolveBattlefieldConquestEquipmentToken(state, item, spec, result, payload);
        if (BattlefieldConquestTokenSpec(item) is { } tokenSpec)
        {
            if (BattlefieldConquestReturnsUnitAsCost(item) && item.TriggerCost?.ReturnedUnit is null)
                return result;
            var factory = ConquestUnitTokenFactory(tokenSpec)!;
            // The opening clause "征服此处" identifies the trigger. Only the token
            // instruction itself can constrain placement to the conquered field.
            var destination = tokenSpec.CreatedTokenDestination == TriggerTokenDestinations.Battlefield
                ? item.SourceObjectId : null;
            var played = CreateUnitTokenBatch(state, item, factory.CardNo,
                tokenSpec.CreatedTokenCount!.Value + AdditionalUnitTokens(item),
                entersReady: tokenSpec.CreatedTokenExhausted == false, battlefieldId: destination,
                abilityId: spec.Kind, instructionAllowsLocationChoice: destination is null);
            if (context.AssignedOverkillDamage > 0)
                payload["assignedOverkillDamageToEnemyUnits"] = context.AssignedOverkillDamage;
            if (item.TriggerCost?.ReturnedUnit is { } returnedUnit)
                payload["returnedObjectId"] = returnedUnit.ObjectId;
            if (played.Events.FirstOrDefault(e => e.Kind == "UNIT_TOKEN_CREATED") is { } token)
            {
                payload["tokenObjectId"] = token.Payload["tokenObjectId"];
                payload["tokenCardNo"] = token.Payload["tokenCardNo"];
            }
            return played with { Events =
                [new("BATTLEFIELD_TRIGGER_RESOLVED", "结算征服战场的打出指示物技能", payload), ..played.Events] };
        }
        if (spec.Kind == TriggerKinds.BattlefieldConquerDrawForOtherBattlefields)
        {
            // Read current controllers at resolution. The card belongs to its original zone after conquest.
            var otherBattlefields = state.PlayerZones.Values.SelectMany(zones => zones.Battlefields)
                .Where(id => id != item.SourceObjectId && state.CardObjects.TryGetValue(id, out var card)
                    && IsBattlefieldCardObject(card) && card.ControllerId == player)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var count = otherBattlefields.Length * spec.DrawCountPerParticipant!.Value;
            if (count == 0) return result;

            payload["otherBattlefieldObjectIds"] = otherBattlefields;
            payload["drawCount"] = count;
            var events = new List<GameEvent> { new("BATTLEFIELD_TRIGGER_RESOLVED", $"{player} 征服战场并按其他战场抽牌", payload) };
            var zones = NormalizeZonesForSeats(state);
            var cards = state.CardObjects.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            var draw = ApplyDrawToPlayer(state, zones, cards, state.PlayerScores, player, count, state.RngCursor, events);
            return result with { PlayerZones = zones, CardObjects = cards, PlayerScores = draw.PlayerScores,
                WinnerPlayerId = draw.WinnerPlayerId, RngCursor = draw.RngCursor, Events = events };
        }

        var own = state.PlayerZones[player];
        var runes = own.Base.Where(id => state.CardObjects.TryGetValue(id, out var rune)
            && !rune.IsFaceDown && IsRuneObject(id, rune)
            && SourceObjectControlledByPlayerOrLegacyOwned(rune, player)).ToArray();
        if (runes.Length == 0) return result;

        // CN 355.10.f: the mandatory recycle selects from the current runes at resolution.
        var selected = runes.Length == 1 ? runes[0] : RuleChoices.Value!.Choose(player, "选择一枚符文回收",
            runes.Select(id => new RuleChoiceOption(id, "回收 " + DeckChoiceLabel(state, id), [id])).ToArray(),
            kind: RuneRecycleSelectionKind);

        var nextZones = NormalizeZonesForSeats(state);
        nextZones[player] = own with { Base = RemoveFromZone(own.Base, selected), RuneDeck = own.RuneDeck.Append(selected).ToArray() };
        var nextCards = state.CardObjects.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        nextCards[selected] = nextCards[selected] with { IsFaceDown = false, IsExhausted = false };
        payload["targetObjectId"] = selected;
        var recycled = new GameEvent("CARDS_RECYCLED", $"{player} 回收 1 枚符文", new Dictionary<string, object?>
        {
            ["playerId"] = player,
            ["sourceObjectId"] = item.SourceObjectId,
            ["cardIds"] = new[] { selected },
            ["count"] = 1,
            ["sourceZone"] = spec.RecycleSourceZone,
            ["destinationZone"] = spec.RecycleDestinationZone
        });
        return result with { PlayerZones = nextZones, CardObjects = nextCards, Events =
            [new("BATTLEFIELD_TRIGGER_RESOLVED", $"{player} 征服战场并回收符文", payload),
                CaptureRecycleObservers(recycled, nextZones, nextCards)] };
    }

    private static StackResolutionResult ResolveBattlefieldConquestEquipmentToken(MatchState state, StackItemState item,
        TriggerSpec spec, StackResolutionResult result, Dictionary<string, object?> payload)
    {
        if (item.TriggerCost is null || !ValidTriggerCostReceipt(state, item))
            throw new InvalidOperationException("Missing the confirmed battlefield conquest cost.");

        // CN 383.3.b.1. Confirmation only spends the mana. The equipment
        // enters when the paid trigger resolves after the response window.
        var zones = NormalizeZonesForSeats(state);
        var cards = state.CardObjects.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var name = spec.CreatedTokenName!;
        var count = spec.CreatedTokenCount!.Value;
        var exhausted = spec.CreatedTokenExhausted.GetValueOrDefault();
        payload["tokenName"] = name;
        payload["tokenCount"] = count;
        payload["tokenDestination"] = spec.CreatedTokenDestination;
        payload["tokenExhausted"] = exhausted;
        var events = new List<GameEvent> { new("BATTLEFIELD_TRIGGER_RESOLVED", "结算征服战场的打出装备指示物技能", payload) };
        for (var i = 0; i < count; i++)
            CreateLegendEquipmentToken(zones, cards, item.ControllerId, item.SourceObjectId, item.EffectKind,
                name, [CardObjectTags.EquipmentCard, name, "反应"], exhausted, events, capturedSourceCardNo: item.CardNo);
        return result with { PlayerZones = zones, CardObjects = cards,
            ObjectLocations = ReconcileObjectLocations(state.ObjectLocations, zones), Events = events };
    }

    private static StackResolutionResult ResolveBattlefieldConquestReadyLegend(MatchState state, StackItemState item,
        StackResolutionResult result, Dictionary<string, object?> payload)
    {
        if (item.TriggerCost is null || !ValidTriggerCostReceipt(state, item))
            throw new InvalidOperationException("Missing the confirmed battlefield conquest cost.");

        // CN 383.3.b.1 and 355.17. The mana is paid at confirmation. Read the
        // controller's legends after responses when the instruction resolves.
        var legend = ChooseControlledLegend(state, item.ControllerId);
        payload["legendObjectId"] = legend;
        var events = new List<GameEvent> { new("BATTLEFIELD_TRIGGER_RESOLVED", "征服战场并让传奇变为活跃状态", payload) };
        if (legend is not null && state.CardObjects[legend].IsExhausted)
        {
            var cards = state.CardObjects.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
            cards[legend] = cards[legend] with { IsExhausted = false };
            events.Add(new("LEGEND_READIED", $"{GameEventText.ObjectName(state, legend, "传奇")}变为活跃状态",
                new Dictionary<string, object?> {
                    ["playerId"] = item.ControllerId, ["sourceObjectId"] = legend, ["reason"] = item.EffectKind
                }));
            return result with { CardObjects = cards, Events = events };
        }
        return result with { Events = events };
    }
}
