using System.Collections;
using System.Reflection;
using System.Text.Json;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public static class GameEventObjectRefProjector
{
    private static readonly IReadOnlyDictionary<string, string> SingularEventObjectRefRoles = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["attachedToObjectId"] = "贴附",
        ["attackerObjectId"] = "攻击",
        ["battlefieldId"] = "战场",
        ["battlefieldObjectId"] = "战场",
        ["cardObjectId"] = "卡牌",
        ["defenderObjectId"] = "防守",
        ["destroyedObjectId"] = "被摧毁",
        ["equipmentObjectId"] = "装备",
        ["hostObjectId"] = "贴附",
        ["objectId"] = "对象",
        ["runeObjectId"] = "符文",
        ["sourceObjectId"] = "来源",
        ["targetObjectId"] = "目标",
        ["unitObjectId"] = "单位"
    };

    private static readonly IReadOnlyDictionary<string, string> ArrayEventObjectRefRoles = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["attackerObjectIds"] = "攻击",
        ["banishedObjectIds"] = "放逐",
        ["cardObjectIds"] = "卡牌",
        ["chosenObjectIds"] = "已选",
        ["defenderObjectIds"] = "防守",
        ["destroyedObjectIds"] = "被摧毁",
        ["discardedObjectIds"] = "弃置",
        ["exhaustedObjectIds"] = "横置",
        ["objectIds"] = "对象",
        ["participantObjectIds"] = "参与",
        ["paymentObjectIds"] = "费用",
        ["readyObjectIds"] = "重置",
        ["revealedObjectIds"] = "展示",
        ["runeObjectIds"] = "符文",
        ["sourceObjectIds"] = "来源",
        ["targetObjectIds"] = "目标",
        ["unitObjectIds"] = "单位"
    };

    private const string SingularObjectIdSuffix = "ObjectId";
    private const string ArrayObjectIdsSuffix = "ObjectIds";

    public static IReadOnlyList<GameEvent> ProjectEvents(
        IReadOnlyList<GameEvent> events,
        MatchState state,
        string? viewerPlayerId = null)
    {
        var eventState = CoreRuleEngine.VisibleRuleChoiceState(RoomMatchSeries.EventState(state), null);
        var view = new EventView(eventState, viewerPlayerId ?? ProjectionViewers.Spectator);
        foreach (var item in events)
            view.RecordPublicRuneRecycle(item);
        view.RecordHiddenTimingAliases(events);

        var projected = new List<GameEvent>(events.Count);
        string? resolvingController = null;
        foreach (var item in events)
        {
            // The stack completion precedes its effects. Its controller checked their hand,
            // even if the source changed hands or the returned unit belongs to the opponent.
            if (item.Kind == "STACK_ITEM_RESOLVED")
                resolvingController = ReadText(item.Payload.GetValueOrDefault("controllerId"));
            if (item.Kind == "ABILITY_NO_EFFECT" && ReadText(item.Payload.GetValueOrDefault("reason")) == "NO_ELIGIBLE_HAND_UNIT"
                && (viewerPlayerId is null || viewerPlayerId != resolvingController))
                continue;
            projected.Add(view.Project(item));
        }
        return projected;
    }

    // Use the exact board chosen for this step, including the archived board at a series boundary.
    // Viewing never inherits a live player's temporary inspection or game-end disclosure rights.
    internal static Func<GameEvent, string> ViewingDescriptions(MatchState state, string viewer,
        IReadOnlySet<string> visible)
    {
        var view = new EventView(state, viewer, visible);
        return item => view.Project(item).Description;
    }

    private sealed class EventView(MatchState state, string viewer, IReadOnlySet<string>? viewingObjects = null)
    {
        private readonly Dictionary<string, bool> hidden = new(StringComparer.Ordinal);
        private readonly HashSet<string> publicRecycledRunes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> timingAliases = new(StringComparer.Ordinal);

        public void RecordHiddenTimingAliases(IReadOnlyList<GameEvent> events)
        {
            foreach (var item in state.StackItems)
                RecordAlias(item.StackItemId, item.SourceObjectId);
            foreach (var trigger in state.TriggerQueue)
                RecordAlias(trigger.TriggerId, trigger.SourceObjectId);

            // 自动上链事件只有编号列表，重连时原触发和链项可能都已结算。
            foreach (var item in events)
            {
                // 符文事件的来源是符文。即使单独投影，也要按付款编号中的技能来源遮挡。
                if (ReadText(item.Payload.GetValueOrDefault("paymentId")) is { } payment
                    && payment.Split(':', 4) is [_, _, _, var payer])
                    RecordAlias(payment, payer);
                if (ReadText(item.Payload.GetValueOrDefault("sourceObjectId")) is not { } source) continue;
                if (ReadText(item.Payload.GetValueOrDefault("triggerId")) is { } trigger)
                {
                    RecordAlias(trigger, source);
                    RecordAlias("ordered-" + trigger, source);
                }
                if (ReadText(item.Payload.GetValueOrDefault("stackItemId")) is { } stack)
                    RecordAlias(stack, source);
            }
        }

        private void RecordAlias(string alias, string objectId)
        {
            if (!IsHidden(objectId)) return;
            var safe = ResolutionResult.ReplaceObjectId(state, alias, objectId, "HIDDEN");
            if (safe != alias) timingAliases[alias] = safe;
        }

        public void RecordPublicRuneRecycle(GameEvent gameEvent)
        {
            // These events pay with a rune already face up in the base.
            // Its move into the rune deck is itself public.
            var payload = gameEvent.Payload;
            if (gameEvent.Kind == "RUNE_RECYCLED" && ReadText(payload.GetValueOrDefault("sourceObjectId")) is { } rune)
                publicRecycledRunes.Add(rune);
            if (gameEvent.Kind == "CARDS_RECYCLED" && ReadText(payload.GetValueOrDefault("sourceZone")) == "BASE"
                && ReadText(payload.GetValueOrDefault("destinationZone")) == "RUNE_DECK")
                publicRecycledRunes.UnionWith(ReadStringList(payload.GetValueOrDefault("cardIds")));
        }

        private bool IsHidden(string id)
        {
            if (id == "HIDDEN") return true;
            id = StackObjectRules.ReferencedCardId(state, id);
            if (!hidden.TryGetValue(id, out var value))
            {
                if (!state.CardObjects.TryGetValue(id, out var card)) return false;
                // The payload walker also visits handles and other plain strings. Only known
                // card instances are subject to the read-only board's visibility set.
                if (viewingObjects is not null) return !viewingObjects.Contains(id);
                var location = ResolutionResult.ResolveObjectLocation(state, id);
                value = card.IsFaceDown
                    ? !CoreRuleEngine.CanInspectFaceDown(state, id, viewer)
                    : location?.Zone switch
                    {
                        "HAND" => location.PlayerId != viewer && !CoreRuleEngine.IsPubliclyRevealedHandCard(state, id),
                        "RUNE_DECK" when publicRecycledRunes.Contains(id) => false,
                        "MAIN_DECK" or "RUNE_DECK" => !CoreRuleEngine.CanViewObservedDeckCard(state, id, viewer)
                            && !CoreRuleEngine.IsPubliclyRevealedDeckCard(state, id),
                        _ => false
                    };
                hidden[id] = value;
            }
            return value;
        }

        public GameEvent Project(GameEvent gameEvent)
        {
            // A reveal can finish in the same command that moves its cards to
            // a hidden zone. Only the reveal itself carries that disclosure.
            var reveals = PublicReveals(gameEvent);
            var hiddenReferences = new HashSet<string>(StringComparer.Ordinal);
            bool Hide(string id)
            {
                // A read-only reveal exposes faces separately, never the hidden instance or its position.
                if ((viewingObjects is null && reveals.Contains(id)) || !IsHidden(id)) return false;
                hiddenReferences.Add(id);
                return true;
            }

            var refs = gameEvent.ObjectRefs is { Count: > 0 }
                ? EnrichEventObjectRefs(gameEvent.ObjectRefs, state, viewer, Hide)
                : BuildEventObjectRefs(gameEvent.Payload, state, Hide);
            if (reveals.Count > 0)
            {
                var shown = refs?.ToList() ?? [];
                foreach (var id in reveals)
                    if (!shown.Any(reference => reference.ObjectId == id && reference.Role == "展示"))
                        shown.Add(BuildEventObjectRef(id, "展示", state, Hide));
                refs = shown;
            }

            var payload = RedactHiddenPayloadRecord(gameEvent.Payload, Hide, out var changed);
            if (!changed) payload = gameEvent.Payload;
            if (gameEvent.Kind is "TURN_UNIT_PLAY_GRANT_CREATED" or "BOON_MIGHT_AMPLIFIER_CREATED" or "TEMPORARY_CONQUEST_ABILITY_GRANTED"
                && ReadText(payload.GetValueOrDefault("effectId")) is { } marker
                && marker.IndexOf('|') != marker.LastIndexOf('|'))
                payload = new Dictionary<string, object?>(payload) { ["effectId"] = CoreRuleEngine.PublicEffectText(marker) };
            // 108.1.b、426.1：链上公开过的牌面可以留在记录中，进入私密区域后的对象编号仍要遮挡。
            var publicFace = gameEvent.Kind is "STACK_ITEM_RESOLVED" or "STACK_ITEM_SUSPENDED"
                or "STACK_ITEM_COUNTERED" or "EFFECT_PLAY_REQUESTED"
                ? ReadText(gameEvent.Payload.GetValueOrDefault("cardNo")) : null;
            if (changed && publicFace is not null && payload.GetValueOrDefault("cardNo") is null)
                payload = new Dictionary<string, object?>(payload) { ["cardNo"] = publicFace };
            if (gameEvent.Kind == "MANA_GAINED" && gameEvent.Payload.ContainsKey("deckRevealHash"))
                payload = new Dictionary<string, object?>(payload) { ["sourceCardNo"] = gameEvent.Payload["sourceCardNo"] };
            if (gameEvent.Kind == "MULLIGAN_COMPLETED" && ReadText(payload.GetValueOrDefault("playerId")) != viewer)
            {
                payload = payload.Where(field => field.Key != "setAsidePositions").ToDictionary();
            }

            // The text of an expired or spent effect can be the only place that names its source.
            var effects = ReadStringList(gameEvent.Payload.GetValueOrDefault("effectIds")).ToArray();
            if (effects.Length > 0)
                foreach (var id in state.CardObjects.Keys)
                    if (effects.Any(effect => ResolutionResult.IndexOfObjectId(state, effect, id) >= 0)) Hide(id);

            // IDs also appear inside payment, stack and choice IDs. Redact
            // those aliases together with the object they identify.
            var ids = hiddenReferences.Where(id => id != "HIDDEN").OrderByDescending(id => id.Length).ToArray();
            var description = gameEvent.Description;
            foreach (var id in ids)
            {
                description = ResolutionResult.ReplaceObjectId(state, description, id, "一张牌");
                var cardNo = state.CardObjects.GetValueOrDefault(id)?.CardNo;
                if (cardNo == publicFace) continue; // StackAction 的公开牌名和编号分开处理。
                var name = OfficialCardSourceIdentityGroups.KnownDisplayName(cardNo);
                if (cardNo is not null) description = description.Replace(cardNo, "一张牌", StringComparison.Ordinal);
                if (name is not null) description = description.Replace(name, "一张牌", StringComparison.Ordinal);
            }
            if (ids.Length > 0 || timingAliases.Count > 0)
                payload = RedactAliases(state, payload, ids, timingAliases);

            var projected = gameEvent with { Description = description, Payload = payload, ObjectRefs = refs };
            return MatchReplayRedactor.RedactStandbyEvent(projected, hideSource: viewer != ReadText(gameEvent.Payload.GetValueOrDefault("playerId")));
        }
    }

    internal static HashSet<string> PublicReveals(GameEvent gameEvent)
    {
        var payload = gameEvent.Payload;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (gameEvent.Kind is "CARDS_REVEALED" or "MAIN_DECK_CARDS_REVEALED" or "HAND_REVEALED")
        {
            ids.UnionWith(ReadStringList(payload.GetValueOrDefault("cardIds")));
            ids.UnionWith(ReadStringList(payload.GetValueOrDefault("revealedObjectIds")));
            foreach (var card in ReadNestedRecords(payload.GetValueOrDefault("cards")))
                if (TryReadString(card.GetValueOrDefault("objectId"), out var id))
                    ids.Add(id);
        }
        else if (gameEvent.Kind == "CARD_REVEALED")
        {
            var value = payload.GetValueOrDefault("objectId") ?? payload.GetValueOrDefault("cardObjectId")
                ?? payload.GetValueOrDefault("sourceObjectId");
            if (TryReadString(value, out var id)) ids.Add(id);
        }
        ids.Remove("HIDDEN");
        return ids;
    }

    private static string? ReadText(object? value) => TryReadString(value, out var text) ? text : null;

    private static IReadOnlyDictionary<string, object?> RedactAliases(
        MatchState state, IReadOnlyDictionary<string, object?> payload, IReadOnlyList<string> ids,
        IReadOnlyDictionary<string, string> timingAliases)
    {
        string Redact(string text)
        {
            var safe = timingAliases.GetValueOrDefault(text, text);
            foreach (var id in ids)
                safe = ResolutionResult.ReplaceObjectId(state, safe, id, "HIDDEN");
            return safe;
        }

        Dictionary<string, object?>? projected = null;
        foreach (var (key, value) in payload)
        {
            if (key.EndsWith("Id", StringComparison.Ordinal) && TryReadString(value, out var text))
            {
                var safe = Redact(text);
                if (safe != text) (projected ??= new(payload))[key] = safe;
            }
            else if (key.EndsWith("Ids", StringComparison.Ordinal))
            {
                var originals = ReadStringList(value).ToArray();
                var sanitized = originals.Select(Redact).ToArray();
                if (!sanitized.SequenceEqual(originals)) (projected ??= new(payload))[key] = sanitized;
            }
        }
        return projected ?? payload;
    }

    private static IReadOnlyDictionary<string, object?> RedactHiddenPayloadRecord(
        IReadOnlyDictionary<string, object?> record,
        Func<string, bool> hide,
        out bool changed)
    {
        var redactedCardNoPrefixes = CollectRedactedCardNoPrefixes(record, hide, out var hiddenBinding);
        var result = new Dictionary<string, object?>(record.Count, StringComparer.Ordinal);
        changed = false;
        foreach (var (key, value) in record)
        {
            // 事件中的触发观察快照只供引擎和回放使用，不公开其中的来源和版本。
            if (key.EndsWith("Observation", StringComparison.Ordinal) || key.EndsWith("Observations", StringComparison.Ordinal)
                || key.EndsWith("Observers", StringComparison.Ordinal)
                || key is "drawInstructionCapture" or "stunObserverSources" or "paidUnitPlayStunSources" or "empoweredBanishSources")
            {
                changed = true;
                continue;
            }
            if (hiddenBinding && NormalizePayloadKey(key) is "instanceId" or "creationStackId" or "playId" or "cardNo")
            {
                result[key] = "HIDDEN";
                changed = true;
                continue;
            }
            var redactedValue = RedactHiddenPayloadValue(key, value, hide, redactedCardNoPrefixes, out var valueChanged);
            result[key] = redactedValue;
            changed |= valueChanged;
        }

        return result;
    }

    private static HashSet<string> CollectRedactedCardNoPrefixes(
        IReadOnlyDictionary<string, object?> record,
        Func<string, bool> hide,
        out bool hiddenBinding)
    {
        hiddenBinding = false;
        var prefixes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (rawKey, value) in record)
        {
            var key = NormalizePayloadKey(rawKey);
            // 延迟技能和摧毁归属把编号装在 source.objectId，牌面和链号仍在外层。
            if (key == "source" && ReadNestedRecords(value).Any(binding => binding.Any(field =>
                    NormalizePayloadKey(field.Key) == "objectId" && ReadText(field.Value) is { } id && hide(id))))
                hiddenBinding = true;
            if (TryGetObjectIdPrefix(key, out var prefix) && ContainsHiddenObjectId(value, hide))
            {
                prefixes.Add(prefix);
                if (string.Equals(prefix, "source", StringComparison.Ordinal)
                    || string.Equals(prefix, "", StringComparison.Ordinal))
                {
                    prefixes.Add("");
                }
            }
        }

        return prefixes;
    }

    private static object? RedactHiddenPayloadValue(
        string rawKey,
        object? value,
        Func<string, bool> hide,
        HashSet<string> redactedCardNoPrefixes,
        out bool changed)
    {
        var key = NormalizePayloadKey(rawKey);
        var stackId = key is "stackItemId" or "stackItemIds";
        if (stackId || TryGetObjectIdPrefix(key, out _))
        {
            return RedactHiddenObjectIdValue(value, hide, stackId, out changed);
        }

        if (TryGetCardIdentityPrefix(key, out var cardNoPrefix) && redactedCardNoPrefixes.Contains(cardNoPrefix))
        {
            changed = true;
            return null;
        }

        // Generation maps use the target object ID as the key, including
        // after JSONB recovery has deserialized the payload as JsonElements.
        if (key == "targetGenerations")
        {
            if (value is IReadOnlyDictionary<string, long> generations)
                return RedactHiddenObjectKeys(generations, hide, out changed) ?? value;
            if (value is JsonElement { ValueKind: JsonValueKind.Object } json)
                return RedactHiddenObjectKeys(JsonObjectRecord(json), hide, out changed) ?? value;
        }

        // A payment option can be a string or a nested choice record with its own id.
        var paymentChoice = key is "optionalCosts" or "extraCosts" or "paymentResourceActions" or "luxSpellOnlyResourceActions"
            or "paymentChoices" or "paymentChoiceIds" or "legalPaymentChoiceIds" or "paymentChoiceId" or "choiceIds" or "choiceId" or "id";
        return RedactNestedHiddenPayloadValue(value, hide, paymentChoice, out changed);
    }

    private static IReadOnlyDictionary<string, T>? RedactHiddenObjectKeys<T>(
        IReadOnlyDictionary<string, T> map, Func<string, bool> hide, out bool changed)
    {
        var visible = map.Where(entry => !hide(entry.Key)).ToDictionary(StringComparer.Ordinal);
        changed = visible.Count != map.Count;
        return changed ? visible : null;
    }

    private static object? RedactHiddenObjectIdValue(object? value, Func<string, bool> hide, bool stackId, out bool changed)
    {
        // 链号中的公开步号仍用于关联事件，来源换区后只收起私密部分。
        string Redacted(string id) => stackId && StackObjectRules.ActivationTick(id) is { } tick
            ? $"STACK-{tick}-HIDDEN" : "HIDDEN";

        if (TryReadString(value, out var text))
        {
            changed = hide(text);
            return changed ? Redacted(text) : value;
        }

        var objectIds = ReadStringList(value).ToArray();
        changed = objectIds.Any(hide);
        return changed ? objectIds.Select(id => hide(id) ? Redacted(id) : id).ToArray() : value;
    }

    private static object? RedactNestedHiddenPayloadValue(
        object? value,
        Func<string, bool> hide,
        bool paymentChoice,
        out bool changed)
    {
        switch (value)
        {
            case string text:
                if (paymentChoice && CoreRuleEngine.PaymentChoiceObjectId(text) is { } id && hide(id))
                {
                    changed = true;
                    return text[..(text.IndexOf(':') + 1)] + "HIDDEN";
                }
                changed = text != "HIDDEN" && hide(text);
                return changed ? "HIDDEN" : value;
            case JsonElement { ValueKind: JsonValueKind.String } json:
                return RedactNestedHiddenPayloadValue(json.GetString(), hide, paymentChoice, out changed);
            case null:
                changed = false;
                return value;
            case IReadOnlyDictionary<string, object?> typed:
                return RedactHiddenPayloadRecord(typed, hide, out changed);
            case IDictionary<string, object?> mutable:
                return RedactHiddenPayloadRecord(new Dictionary<string, object?>(mutable, StringComparer.Ordinal), hide, out changed);
            case JsonElement { ValueKind: JsonValueKind.Object } jsonObject:
                return RedactHiddenPayloadRecord(JsonObjectRecord(jsonObject), hide, out changed);
            case JsonElement { ValueKind: JsonValueKind.Array } jsonArray:
            {
                var items = new List<object?>();
                changed = false;
                foreach (var item in jsonArray.EnumerateArray())
                {
                    var redactedItem = RedactNestedHiddenPayloadValue(item.Clone(), hide, paymentChoice, out var itemChanged);
                    items.Add(redactedItem);
                    changed |= itemChanged;
                }

                return changed ? items.ToArray() : value;
            }
            case IEnumerable enumerable:
            {
                var items = new List<object?>();
                changed = false;
                foreach (var item in enumerable)
                {
                    var redactedItem = RedactNestedHiddenPayloadValue(item, hide, paymentChoice, out var itemChanged);
                    items.Add(redactedItem);
                    changed |= itemChanged;
                }

                return changed ? items.ToArray() : value;
            }
            default:
                var record = ObjectRecord(value);
                if (record.Count == 0)
                {
                    changed = false;
                    return value;
                }

                var redacted = RedactHiddenPayloadRecord(record, hide, out changed);
                return changed ? redacted : value;
        }
    }

    private static bool ContainsHiddenObjectId(
        object? value,
        Func<string, bool> hide)
    {
        if (TryReadString(value, out var text))
        {
            return hide(text);
        }
        return ReadStringList(value).Any(hide);
    }

    private static bool TryGetCardIdentityPrefix(string key, out string prefix)
    {
        foreach (var suffix in new[] { "CardNo", "CardNos", "CardName", "CardNames" })
        {
            if (key.Equals(char.ToLowerInvariant(suffix[0]) + suffix[1..], StringComparison.Ordinal))
            {
                prefix = "";
                return true;
            }
            if (key.EndsWith(suffix, StringComparison.Ordinal))
            {
                prefix = key[..^suffix.Length];
                return true;
            }
        }
        prefix = "";
        return false;
    }

    private static bool TryGetObjectIdPrefix(string key, out string prefix)
    {
        if (key.EndsWith(ArrayObjectIdsSuffix, StringComparison.Ordinal)
            && key.Length > ArrayObjectIdsSuffix.Length)
        {
            prefix = key[..^ArrayObjectIdsSuffix.Length];
            return true;
        }

        if (key.EndsWith(SingularObjectIdSuffix, StringComparison.Ordinal)
            && key.Length > SingularObjectIdSuffix.Length)
        {
            prefix = key[..^SingularObjectIdSuffix.Length];
            return true;
        }

        if (key is "cardIds" or "cardId")
        {
            prefix = "";
            return true;
        }

        if (string.Equals(key, "objectId", StringComparison.Ordinal)
            || string.Equals(key, "objectIds", StringComparison.Ordinal))
        {
            prefix = "";
            return true;
        }

        if (string.Equals(key, "battlefieldId", StringComparison.Ordinal))
        {
            prefix = "battlefield";
            return true;
        }

        prefix = string.Empty;
        return false;
    }

    private static IReadOnlyList<GameEventObjectRef>? EnrichEventObjectRefs(
        IReadOnlyList<GameEventObjectRef> sourceRefs,
        MatchState state,
        string viewer,
        Func<string, bool> hide)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var refs = new List<GameEventObjectRef>();
        foreach (var sourceRef in sourceRefs)
        {
            var objectId = NormalizeOptionalText(sourceRef.ObjectId);
            if (objectId is null)
            {
                continue;
            }

            var role = NormalizeOptionalText(sourceRef.Role) ?? "对象";
            if (!seen.Add($"{role}:{objectId}"))
            {
                continue;
            }

            refs.Add(EnrichEventObjectRef(sourceRef, objectId, role, state, viewer, hide));
        }

        return refs.Count > 0 ? refs : null;
    }

    private static GameEventObjectRef EnrichEventObjectRef(
        GameEventObjectRef sourceRef,
        string objectId,
        string role,
        MatchState state,
        string viewer,
        Func<string, bool> hide)
    {
        if (sourceRef.IsHidden || hide(objectId)
            || !state.CardObjects.ContainsKey(objectId) && (sourceRef.IsFaceDown
                || sourceRef.Zone is "MAIN_DECK" or "RUNE_DECK"
                || sourceRef.Zone == "HAND" && sourceRef.OwnerId != viewer))
        {
            return new GameEventObjectRef("HIDDEN", role,
                IsFaceDown: sourceRef.IsFaceDown || state.CardObjects.GetValueOrDefault(objectId)?.IsFaceDown == true,
                IsHidden: true);
        }

        var reference = BuildEventObjectRef(objectId, role, state, hide);
        return reference with
        {
            CardNo = reference.CardNo ?? NormalizeOptionalText(sourceRef.CardNo),
            OwnerId = reference.OwnerId ?? NormalizeOptionalText(sourceRef.OwnerId),
            ControllerId = reference.ControllerId ?? NormalizeOptionalText(sourceRef.ControllerId),
            Zone = reference.Zone ?? NormalizeOptionalText(sourceRef.Zone),
            BattlefieldObjectId = reference.BattlefieldObjectId ?? NormalizeOptionalText(sourceRef.BattlefieldObjectId)
        };
    }

    private static IReadOnlyList<GameEventObjectRef>? BuildEventObjectRefs(
        IReadOnlyDictionary<string, object?> payload,
        MatchState state,
        Func<string, bool> hide)
    {
        var rawRefs = new List<(string Role, string ObjectId)>();
        CollectEventObjectRefs(payload, rawRefs, 0);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var refs = new List<GameEventObjectRef>();
        foreach (var (role, objectId) in rawRefs)
        {
            var normalizedObjectId = NormalizeOptionalText(objectId);
            if (normalizedObjectId is null || !seen.Add($"{role}:{normalizedObjectId}"))
            {
                continue;
            }

            refs.Add(BuildEventObjectRef(normalizedObjectId, role, state, hide));
        }

        return refs.Count > 0 ? refs : null;
    }

    private static void CollectEventObjectRefs(
        IReadOnlyDictionary<string, object?> record,
        List<(string Role, string ObjectId)> refs,
        int depth)
    {
        if (depth > 2)
        {
            return;
        }

        foreach (var (rawKey, value) in record)
        {
            var key = NormalizePayloadKey(rawKey);
            if (SingularEventObjectRefRoles.TryGetValue(key, out var singularRole)
                && TryReadString(value, out var objectId))
            {
                refs.Add((singularRole, objectId));
                continue;
            }

            if (ArrayEventObjectRefRoles.TryGetValue(key, out var arrayRole))
            {
                refs.AddRange(ReadStringList(value).Select(objectId => (arrayRole, objectId)));
                continue;
            }

            if (TryInferSingularObjectRefRole(key, out var inferredSingularRole)
                && TryReadString(value, out var inferredObjectId))
            {
                refs.Add((inferredSingularRole, inferredObjectId));
                continue;
            }

            if (TryInferArrayObjectRefRole(key, out var inferredArrayRole))
            {
                refs.AddRange(ReadStringList(value).Select(objectId => (inferredArrayRole, objectId)));
                continue;
            }

            foreach (var nested in ReadNestedRecords(value))
            {
                CollectEventObjectRefs(nested, refs, depth + 1);
            }
        }
    }

    private static bool TryInferSingularObjectRefRole(string key, out string role)
    {
        if (!key.EndsWith(SingularObjectIdSuffix, StringComparison.Ordinal)
            || key.Length <= SingularObjectIdSuffix.Length)
        {
            role = string.Empty;
            return false;
        }

        role = InferObjectRefRole(key[..^SingularObjectIdSuffix.Length]);
        return true;
    }

    private static bool TryInferArrayObjectRefRole(string key, out string role)
    {
        if (!key.EndsWith(ArrayObjectIdsSuffix, StringComparison.Ordinal)
            || key.Length <= ArrayObjectIdsSuffix.Length)
        {
            role = string.Empty;
            return false;
        }

        role = InferObjectRefRole(key[..^ArrayObjectIdsSuffix.Length]);
        return true;
    }

    private static string InferObjectRefRole(string rawPrefix)
    {
        var prefix = rawPrefix.ToLowerInvariant();
        if (prefix.Contains("battlefield", StringComparison.Ordinal))
        {
            return "战场";
        }

        if (prefix.Contains("source", StringComparison.Ordinal) || prefix.Contains("triggeredby", StringComparison.Ordinal))
        {
            return "来源";
        }

        if (prefix.Contains("target", StringComparison.Ordinal) || prefix.Contains("chosen", StringComparison.Ordinal) || prefix.Contains("selected", StringComparison.Ordinal))
        {
            return "目标";
        }

        if (prefix.Contains("attacker", StringComparison.Ordinal))
        {
            return "攻击";
        }

        if (prefix.Contains("defender", StringComparison.Ordinal))
        {
            return "防守";
        }

        if (prefix.Contains("destroy", StringComparison.Ordinal)
            || prefix.Contains("defeated", StringComparison.Ordinal)
            || prefix.Contains("removed", StringComparison.Ordinal)
            || prefix.Contains("cleared", StringComparison.Ordinal))
        {
            return "被移除";
        }

        if (prefix.Contains("discard", StringComparison.Ordinal))
        {
            return "弃置";
        }

        if (prefix.Contains("returned", StringComparison.Ordinal) || prefix.Contains("recalled", StringComparison.Ordinal))
        {
            return "返回";
        }

        if (prefix.Contains("recycled", StringComparison.Ordinal))
        {
            return "回收";
        }

        if (prefix.Contains("revealed", StringComparison.Ordinal))
        {
            return "展示";
        }

        if (prefix.Contains("rune", StringComparison.Ordinal))
        {
            return "符文";
        }

        if (prefix.Contains("equipment", StringComparison.Ordinal) || prefix.Contains("armament", StringComparison.Ordinal))
        {
            return "装备";
        }

        if (prefix.Contains("token", StringComparison.Ordinal))
        {
            return "衍生";
        }

        if (prefix.Contains("played", StringComparison.Ordinal))
        {
            return "打出";
        }

        if (prefix.Contains("activated", StringComparison.Ordinal))
        {
            return "激活";
        }

        if (prefix.Contains("ready", StringComparison.Ordinal) || prefix.Contains("readied", StringComparison.Ordinal))
        {
            return "重置";
        }

        if (prefix.Contains("moved", StringComparison.Ordinal) || prefix.Contains("destination", StringComparison.Ordinal))
        {
            return "移动";
        }

        if (prefix.Contains("unit", StringComparison.Ordinal) || prefix.Contains("participant", StringComparison.Ordinal))
        {
            return "单位";
        }

        if (prefix.Contains("hidden", StringComparison.Ordinal))
        {
            return "隐藏";
        }

        return "对象";
    }

    private static GameEventObjectRef BuildEventObjectRef(string objectId, string role, MatchState state, Func<string, bool> hide)
    {
        if (hide(objectId))
        {
            return new GameEventObjectRef("HIDDEN", role,
                IsFaceDown: state.CardObjects.GetValueOrDefault(objectId)?.IsFaceDown == true, IsHidden: true);
        }

        if (!state.CardObjects.TryGetValue(objectId, out var cardObject))
        {
            return new GameEventObjectRef(objectId, role);
        }

        var location = ResolutionResult.ResolveObjectLocation(state, objectId);

        return new GameEventObjectRef(
            objectId,
            role,
            cardObject.CardNo,
            cardObject.OwnerId,
            cardObject.ControllerId,
            location?.Zone,
            location?.BattlefieldObjectId,
            IsFaceDown: cardObject.IsFaceDown,
            IsHidden: false);
    }

    private static bool TryReadString(object? value, out string text)
    {
        switch (value)
        {
            case string stringValue when !string.IsNullOrWhiteSpace(stringValue):
                text = stringValue.Trim();
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } element:
                var elementText = element.GetString();
                if (!string.IsNullOrWhiteSpace(elementText))
                {
                    text = elementText.Trim();
                    return true;
                }

                break;
        }

        text = string.Empty;
        return false;
    }

    internal static IEnumerable<string> ReadStringList(object? value)
    {
        if (value is JsonElement { ValueKind: JsonValueKind.Array } jsonArray)
        {
            foreach (var item in jsonArray.EnumerateArray())
            {
                if (TryReadString(item, out var text))
                {
                    yield return text;
                }
            }

            yield break;
        }

        if (value is string)
        {
            yield break;
        }

        if (value is IEnumerable enumerable)
        {
            foreach (var item in enumerable)
            {
                if (TryReadString(item, out var text))
                {
                    yield return text;
                }
            }
        }
    }

    private static IEnumerable<IReadOnlyDictionary<string, object?>> ReadNestedRecords(object? value)
    {
        switch (value)
        {
            case null:
            case string:
                yield break;
            case IReadOnlyDictionary<string, object?> typed:
                yield return typed;
                yield break;
            case JsonElement { ValueKind: JsonValueKind.Object } jsonObject:
                yield return JsonObjectRecord(jsonObject);
                yield break;
            case JsonElement { ValueKind: JsonValueKind.Array } jsonArray:
                foreach (var item in jsonArray.EnumerateArray())
                {
                    foreach (var nested in ReadNestedRecords(item.Clone()))
                    {
                        yield return nested;
                    }
                }

                yield break;
            case IEnumerable enumerable:
                foreach (var item in enumerable)
                {
                    foreach (var nested in ReadNestedRecords(item))
                    {
                        yield return nested;
                    }
                }

                yield break;
            default:
                var record = ObjectRecord(value);
                if (record.Count > 0)
                {
                    yield return record;
                }

                break;
        }
    }

    private static IReadOnlyDictionary<string, object?> JsonObjectRecord(JsonElement jsonObject)
    {
        return jsonObject
            .EnumerateObject()
            .ToDictionary(property => property.Name, property => (object?)property.Value.Clone(), StringComparer.Ordinal);
    }

    private static IReadOnlyDictionary<string, object?> ObjectRecord(object value)
    {
        var type = value.GetType();
        if (IsScalarType(type))
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal);
        }

        return type
            .GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(property => property.GetIndexParameters().Length == 0)
            .ToDictionary(property => NormalizePayloadKey(property.Name), property => property.GetValue(value), StringComparer.Ordinal);
    }

    private static bool IsScalarType(Type type)
    {
        return type.IsPrimitive
            || type.IsEnum
            || type == typeof(decimal)
            || type == typeof(DateTime)
            || type == typeof(DateTimeOffset)
            || type == typeof(Guid)
            || type == typeof(TimeSpan);
    }

    private static string NormalizePayloadKey(string key)
    {
        return string.IsNullOrWhiteSpace(key) || !char.IsUpper(key[0])
            ? key
            : $"{char.ToLowerInvariant(key[0])}{key[1..]}";
    }

    private static string? NormalizeOptionalText(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
