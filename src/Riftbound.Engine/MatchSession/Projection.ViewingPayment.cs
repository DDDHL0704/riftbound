using System.Text.Json;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial record ResolutionResult
{
    private sealed partial class ViewingBoard
    {
        private static readonly string[] PaymentTraits =
            [RuneTrait.Red, RuneTrait.Green, RuneTrait.Blue, RuneTrait.Yellow, RuneTrait.Orange, RuneTrait.Purple];

        private void Payment(GameEvent paid, IReadOnlyList<GameEvent> batch,
            Dictionary<string, object?> payload, ref List<GameEventObjectRef>? refs)
        {
            int Cost(string total, string fallback) => Number(paid.Payload.GetValueOrDefault(total))
                ?? Number(paid.Payload.GetValueOrDefault(fallback)) ?? 0;

            payload["totalManaCost"] = Cost("totalManaCost", "mana");
            payload["totalPowerCost"] = Cost("totalPowerCost", "power");
            payload["experienceCost"] = Cost("experienceCost", "experience");
            var power = new Dictionary<string, int>();
            var byTrait = paid.Payload.GetValueOrDefault("powerByTrait");
            foreach (var trait in PaymentTraits)
            {
                var amount = byTrait switch
                {
                    IReadOnlyDictionary<string, int> map => map.GetValueOrDefault(trait),
                    JsonElement { ValueKind: JsonValueKind.Object } json when json.TryGetProperty(trait, out var value)
                        => Number(value) ?? 0,
                    _ => 0
                };
                if (amount > 0) power[trait] = amount;
            }
            payload["powerByTrait"] = power;

            // Some skill payments record the rune actions separately. Join only within this
            // command and payment. The payment ID itself can contain a private source ID.
            IEnumerable<string> Runes(string key, string kind)
            {
                if (paid.Payload.TryGetValue(key, out var ids)) return GameEventObjectRefProjector.ReadStringList(ids);
                if (Read(paid, "paymentId") is not { } payment) return [];
                return batch.Where(e => e.Kind == kind && Read(e, "paymentId") == payment
                        && Read(e, "playerId") == Read(paid, "playerId"))
                    .Select(e => Read(e, "sourceObjectId")).OfType<string>();
            }

            // A rune may be tapped and then recycled in one payment. Both lists show
            // its face, but only runes still in the visible base retain a reference.
            var tapped = Runes("tappedRuneObjectIds", "RUNE_TAPPED").ToArray();
            var recycled = Runes("recycledRuneObjectIds", "RUNE_RECYCLED").ToHashSet(StringComparer.Ordinal);
            string[] Faces(IEnumerable<string> ids) => ids.Select(id => state.CardObjects.GetValueOrDefault(id))
                .Where(card => card is { IsFaceDown: false } && card.Tags.Contains(CardObjectTags.RuneCard))
                .Select(card => card!.CardNo).OfType<string>().Order(StringComparer.Ordinal).ToArray();
            payload["tappedRuneCardNos"] = Faces(tapped);
            payload["recycledRuneCardNos"] = Faces(recycled);
            var onBoard = tapped.Where(id => visible.Contains(id) && !recycled.Contains(id)
                && state.ObjectLocations.GetValueOrDefault(id)?.Zone == "BASE"
                && state.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();
            payload["tappedRuneObjectIds"] = onBoard;
            foreach (var id in onBoard)
            {
                var card = state.CardObjects[id];
                (refs ??= []).Add(new(id, "符文", card.CardNo, card.OwnerId, card.ControllerId));
            }
        }
    }
}
