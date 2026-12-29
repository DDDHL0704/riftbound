using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;

namespace Riftbound.Engine;

// CN 108, 128, 425.1.a.3: a historical reference is not permission to track a card into a private zone.
internal sealed class ProjectedObjectIds
{
    private readonly MatchState state;
    private readonly HashSet<string> hidden = new(StringComparer.Ordinal);
    private readonly int shortest;
    private readonly char[] initials;

    public ProjectedObjectIds(MatchState state, string viewer, IReadOnlySet<string>? visible = null)
    {
        this.state = state;
        foreach (var (id, card) in state.CardObjects)
        {
            if (visible is null ? IsPrivate(state, viewer, id, card) : !visible.Contains(id))
                hidden.Add(id);
        }
        shortest = hidden.Count == 0 ? int.MaxValue : hidden.Min(id => id.Length);
        initials = hidden.Select(id => id[0]).Distinct().ToArray();
    }

    internal static bool IsPrivate(MatchState state, string viewer, string id, CardObjectState card)
    {
        if (card.IsFaceDown) return !CoreRuleEngine.CanInspectFaceDown(state, id, viewer);
        var location = ResolutionResult.ResolveObjectLocation(state, id);
        return location?.Zone switch
        {
            "HAND" => location.PlayerId != viewer && !CoreRuleEngine.IsPubliclyRevealedHandCard(state, id),
            "MAIN_DECK" or "RUNE_DECK" => !CoreRuleEngine.CanViewObservedDeckCard(state, id, viewer)
                && !CoreRuleEngine.IsPubliclyRevealedDeckCard(state, id)
                && !(state.PendingCardChoice is { DeckContext: not null } choice && choice.PlayerId == viewer
                    && choice.ContextObjectIds.Contains(id))
                && !(state.PendingEffectPlay is { ViewedCardIds: { } seen } play && play.PlayerId == viewer
                    && seen.Contains(id)),
            _ => false
        };
    }

    public bool Hidden(string id) => hidden.Contains(id);

    public string Text(string text, IReadOnlySet<string>? disclosed = null, string replacement = "HIDDEN")
    {
        if (text.Length < shortest) return text;
        // Most values are labels. An exact public ID also takes precedence over a shorter private ID.
        var i = text.AsSpan(0, text.Length - shortest + 1).IndexOfAny(initials);
        if (i < 0) return text;
        if (i == 0 && state.CardObjects.ContainsKey(text))
            return hidden.Contains(text) && disclosed?.Contains(text) != true ? replacement : text;

        for (; i <= text.Length - shortest; i++)
        {
            if (i > 0 && char.IsAsciiLetterOrDigit(text[i - 1]) || !initials.AsSpan().Contains(text[i])) continue;
            foreach (var id in hidden)
            {
                if (id[0] != text[i] || !text.AsSpan(i).StartsWith(id, StringComparison.Ordinal)
                    || disclosed?.Contains(id) == true || ResolutionResult.IndexOfObjectId(state, text, id, i) != i) continue;
                text = string.Concat(text.AsSpan(0, i), replacement, text.AsSpan(i + id.Length));
                i += replacement.Length - 1;
                break;
            }
        }
        return text;
    }

    public T Project<T>(T view, IReadOnlySet<string>? disclosed = null) where T : class
        => hidden.Count == 0 ? view : (T)Visit(view, disclosed)!;

    // Protocol enums and printed tags (SPELL_DUEL_OPEN, CARD_TYPE:UNIT) are not object references.
    private object? Field(string key, object? value, IReadOnlySet<string>? disclosed)
    {
        if (value is null or int or bool or long) return value;
        if (key is "tags" or "Tags" or "Actions" or "pendingTaskKinds" or "PendingTaskKinds" or "stateBasedTaskKinds"
            && value is IReadOnlyList<string> or JsonElement { ValueKind: JsonValueKind.Array }) return value;
        if (key is "kind" or "Kind" or "effectKind" or "EffectKind" or "type" or "Type" or "reason" or "Reason"
            or "phase" or "Phase" or "zone" or "Zone" or "state" or "State" or "timingState" or "TurnState" or "OpeningRule" or "CommandType")
        {
            var code = value is JsonElement { ValueKind: JsonValueKind.String } json ? json.GetString() : value as string;
            if (code is not null && code.AsSpan().IndexOfAnyExcept("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_") < 0) return value;
        }
        return Visit(value, disclosed);
    }

    // Projection trees share arrays and records with the authoritative state. Copy only changed paths.
    private object? Visit(object? value, IReadOnlySet<string>? disclosed)
    {
        switch (value)
        {
            case null: return null;
            case string text: return Text(text, disclosed);
            case JsonElement json:
                if (json.ValueKind == JsonValueKind.String)
                {
                    var original = json.GetString()!;
                    var safe = Text(original, disclosed);
                    return safe == original ? value : JsonSerializer.SerializeToElement(safe);
                }
                object? nested = json.ValueKind switch
                {
                    JsonValueKind.Object => json.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value),
                    JsonValueKind.Array => json.EnumerateArray().Select(item => (object?)item).ToArray(),
                    _ => null
                };
                var projected = Visit(nested, disclosed);
                return ReferenceEquals(nested, projected) ? value : JsonSerializer.SerializeToElement(projected);
            case IReadOnlyList<string> strings:
                string?[]? changed = null;
                for (var i = 0; i < strings.Count; i++)
                {
                    if (strings[i] is not { } item) continue;
                    var safe = Text(item, disclosed);
                    if (safe != item) (changed ??= strings.ToArray())[i] = safe;
                }
                return changed ?? value;
            case Dictionary<string, object?> fields:
                Dictionary<string, object?>? copy = null;
                // Zone labels are schema keys, even when a fixture has a card named after a zone.
                var zones = fields.ContainsKey("handHidden");
                foreach (var (key, field) in fields)
                {
                    var name = zones ? key : Text(key, disclosed);
                    var safe = Field(key, field, disclosed);
                    if (name == key && ReferenceEquals(field, safe)) continue;
                    if (key == "sourceObjectId" && safe is "HIDDEN" && fields.ContainsKey("sourceVisibility"))
                        (copy ??= new(fields, fields.Comparer))["sourceVisibility"] = "HIDDEN";
                    copy ??= new(fields, fields.Comparer);
                    if (name != key) copy.Remove(key);
                    copy[name] = safe;
                }
                return copy ?? value;
            case IDictionary map:
                IDictionary? updated = null;
                foreach (DictionaryEntry entry in map)
                {
                    var key = Visit(entry.Key, disclosed)!;
                    var safe = Visit(entry.Value, disclosed);
                    if (ReferenceEquals(entry.Key, key) && ReferenceEquals(entry.Value, safe)) continue;
                    updated ??= (IDictionary)Activator.CreateInstance(map.GetType(), map)!;
                    if (!ReferenceEquals(entry.Key, key)) updated.Remove(entry.Key);
                    updated[key] = safe;
                }
                return updated ?? value;
            case IReadOnlyList<object?> items:
                Array? array = null;
                for (var i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    var safe = Visit(item, disclosed);
                    if (ReferenceEquals(item, safe)) continue;
                    if (array is null)
                    {
                        if (items is Array source) array = (Array)source.Clone();
                        else
                        {
                            array = Array.CreateInstance(items.GetType().GetGenericArguments()[0], items.Count);
                            for (var j = 0; j < items.Count; j++) array.SetValue(items[j], j);
                        }
                    }
                    array.SetValue(safe, i);
                }
                return array ?? value;
            case JsonElement[] elements:
                JsonElement[]? jsonCopy = null;
                for (var i = 0; i < elements.Length; i++)
                {
                    object entry = elements[i];
                    var safe = Visit(entry, disclosed);
                    if (!ReferenceEquals(safe, entry)) (jsonCopy ??= elements.ToArray())[i] = (JsonElement)safe!;
                }
                return jsonCopy ?? value;
            case Array: // Scalar arrays (e.g. bool?[] for target legality) have no child DTOs.
                return value;
            case IEnumerable sequence:
                // Traverse the elements of an iterator, never its collection properties (e.g. SyncRoot).
                var children = sequence.Cast<object?>().ToArray();
                var result = Visit(children, disclosed);
                return ReferenceEquals(result, children) ? value : result;
            default:
                var type = value.GetType();
                if (type.IsValueType) return value;
                var members = Properties.GetOrAdd(type, t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(p => p.CanRead && (!p.PropertyType.IsValueType || p.PropertyType == typeof(JsonElement))
                        && p.GetIndexParameters().Length == 0).ToArray());
                object? clone = null;
                foreach (var property in members)
                {
                    var before = property.GetValue(value);
                    var after = Field(property.Name, before, disclosed);
                    if (ReferenceEquals(before, after)) continue;
                    if (!property.CanWrite)
                        return RebuildAnonymous(value, disclosed);
                    clone ??= type.GetMethod("<Clone>$")!.Invoke(value, null);
                    property.SetValue(clone, after);
                }
                return clone ?? value;
        }
    }

    private object? RebuildAnonymous(object value, IReadOnlySet<string>? disclosed)
    {
        var type = value.GetType();
        return Activator.CreateInstance(type, type.GetProperties().Select(p => Field(p.Name, p.GetValue(value), disclosed)).ToArray());
    }

    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> Properties = new();
}
