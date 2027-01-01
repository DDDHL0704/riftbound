using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

internal static class EventPrivacyGuard
{
    // 107.1.d：回收前在基地公开。只有本步事件能用这些编号关联付款和符文牌面。
    internal static HashSet<string> PublicRecycledRunes(IReadOnlyList<GameEvent> events)
    {
        var runes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in events)
        {
            if (item.Kind == "RUNE_RECYCLED" && item.Payload.GetValueOrDefault("sourceObjectId") is string id)
                runes.Add(id);
            if (item.Kind == "CARDS_RECYCLED"
                && Equals(item.Payload.GetValueOrDefault("sourceZone"), "BASE")
                && Equals(item.Payload.GetValueOrDefault("destinationZone"), "RUNE_DECK")
                && item.Payload.GetValueOrDefault("cardIds") is IEnumerable<string> ids)
                runes.UnionWith(ids);
        }
        return runes;
    }

    internal static void AssertJournal(IEnumerable<MatchJournalEntry> entries)
    {
        foreach (var entry in entries)
        {
            if (entry.Events.Count == 0) continue;
            var state = RoomMatchSeries.EventState(entry.AuthoritativeState);
            var recovered = JsonSerializer.Deserialize<GameEvent[]>(JsonSerializer.Serialize(entry.Events))!;
            var publicRunes = PublicRecycledRunes(entry.Events);

            foreach (var viewer in state.Seats.Keys)
            {
                Assert.True(entry.Snapshots.TryGetValue(viewer, out var snapshot));
                var visible = VisibleObjects(snapshot!);
                visible.UnionWith(publicRunes);
                var live = GameEventObjectRefProjector.ProjectEvents(entry.Events, state, viewer);
                var cold = GameEventObjectRefProjector.ProjectEvents(recovered, state, viewer);
                Assert.Equal(JsonSerializer.Serialize(live), JsonSerializer.Serialize(cold));
                // Match every public event in order, skipping only another seat's hand check.
                var expected = entry.Events.Where((e, index) => e.Kind != "ABILITY_NO_EFFECT"
                    || !Equals(e.Payload.GetValueOrDefault("reason"), "NO_ELIGIBLE_HAND_UNIT")
                    || Equals(entry.Events.Take(index).Last(item => item.Kind == "STACK_ITEM_RESOLVED")
                        .Payload["controllerId"], viewer)).ToArray();
                Assert.Equal(expected.Select(e => e.Kind), live.Select(e => e.Kind));
                for (var i = 0; i < live.Count; i++)
                {
                    var e = live[i];
                    var original = JsonSerializer.SerializeToElement(expected[i].Payload);
                    var revealed = RevealedObjects(e.Kind, original);
                    var allowed = new HashSet<string>(visible, StringComparer.Ordinal);
                    allowed.UnionWith(revealed);
                    foreach (var reference in e.ObjectRefs ?? [])
                        Assert.True(reference.CardNo is null || allowed.Contains(reference.ObjectId),
                            $"tick {entry.CompletedTick} {viewer} {e.Kind}: {reference.ObjectId}");

                    var payload = JsonSerializer.SerializeToElement(e.Payload);
                    var wire = WireStrings(payload).ToArray();
                    Assert.DoesNotContain(wire, value => state.CardObjects.ContainsKey(value) && !allowed.Contains(value));
                    var visibleFaces = allowed.Select(id => state.CardObjects.GetValueOrDefault(id)?.CardNo)
                        .OfType<string>().ToHashSet(StringComparer.Ordinal);
                    if (e.Kind == "MANA_GAINED" && e.Payload.ContainsKey("deckRevealHash")
                        && e.Payload["sourceCardNo"]?.ToString() is { } revealFace)
                        visibleFaces.Add(revealFace);
                    var hiddenFaces = state.CardObjects.Values.Where(card => !allowed.Contains(card.ObjectId)
                        && card.CardNo is not null && !visibleFaces.Contains(card.CardNo))
                        .Select(card => card.CardNo!).ToHashSet(StringComparer.Ordinal);
                    if (e.Kind is "STACK_ITEM_RESOLVED" or "STACK_ITEM_SUSPENDED" or "EFFECT_PLAY_REQUESTED"
                        && original.TryGetProperty("cardNo", out var captured))
                    {
                        // 只有这一格来自已公开的链项，其他字段和嵌套绑定照常核对。
                        Assert.Equal(captured.GetString(), payload.GetProperty("cardNo").GetString());
                        wire = payload.EnumerateObject().Where(p => p.Name != "cardNo").SelectMany(p => WireStrings(p.Value)).ToArray();
                    }
                    Assert.DoesNotContain(wire, hiddenFaces.Contains);
                    if (e.Kind == "MULLIGAN_COMPLETED" && !Equals(expected[i].Payload["playerId"], viewer))
                        Assert.False(e.Payload.ContainsKey("setAsidePositions"));
                }
            }
        }
    }

    private static HashSet<string> VisibleObjects(SnapshotDto snapshot)
    {
        var visible = new HashSet<string>(StringComparer.Ordinal);
        foreach (var player in snapshot.Players.Values)
        {
            var view = JsonSerializer.SerializeToElement(player);
            if (view.TryGetProperty("objects", out var objects))
                foreach (var card in objects.EnumerateObject())
                    if (card.Value.TryGetProperty("cardNo", out var number) && number.ValueKind == JsonValueKind.String)
                        visible.Add(card.Name);
        }
        foreach (var item in snapshot.Stack)
        {
            var slot = JsonSerializer.SerializeToElement(item);
            if (slot.TryGetProperty("sourceObjectId", out var source) && source.ValueKind == JsonValueKind.String
                && slot.TryGetProperty("cardNo", out var card) && card.ValueKind == JsonValueKind.String
                && card.GetString() != "HIDDEN")
                visible.Add(source.GetString()!);
        }
        return visible;
    }

    private static IEnumerable<string> RevealedObjects(string kind, JsonElement payload)
    {
        if (kind == "CARD_REVEALED")
        {
            if (payload.TryGetProperty("objectId", out var card) || payload.TryGetProperty("cardObjectId", out card)
                || payload.TryGetProperty("sourceObjectId", out card))
                yield return card.GetString()!;
        }
        if (kind is "CARDS_REVEALED" or "MAIN_DECK_CARDS_REVEALED" or "HAND_REVEALED")
        {
            if (payload.TryGetProperty("cardIds", out var ids))
                foreach (var id in ids.EnumerateArray()) yield return id.GetString()!;
            if (payload.TryGetProperty("cards", out var cards))
                foreach (var card in cards.EnumerateArray()) yield return card.GetProperty("objectId").GetString()!;
        }
    }

    private static IEnumerable<string> WireStrings(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => value.EnumerateObject().SelectMany(property => WireStrings(property.Value)),
        JsonValueKind.Array => value.EnumerateArray().SelectMany(WireStrings),
        JsonValueKind.String => [value.GetString()!],
        _ => []
    };
}
