using System.Text.Json;
using Riftbound.ConformanceTests;
using Riftbound.Contracts;
using Riftbound.Engine;

internal sealed partial class PairedWalk
{
    // CN 107.3.f, 108.4.e, 108.5.d, 108.7.c, 128. Stay within the submitted multiset.
    // Pin command references and the faces that this step actually makes public. No output fields are masked.
    private MatchState Shuffle(List<Decision> resolution, string owner, string viewer, HashSet<string> revealed)
    {
        var state = resolution[0].Before;
        var after = resolution[^1].Result.State;
        var raw = string.Join(" ", resolution.Select(d => d.Raw.GetRawText()));
        var zone = state.PlayerZones[owner];
        var next = after.PlayerZones[owner];
        var cards = new Dictionary<string, CardObjectState>(state.CardObjects, StringComparer.Ordinal);
        bool Free(string id)
        {
            // The opening of a private look was checked on the preceding step. Its
            // captured selection now refers to this exact ordered prefix of the deck.
            if (state.PendingCardChoice is { DeckContext: not null } choice && choice.ContextObjectIds.Contains(id)) return false;
            if (revealed.Contains(id) || !SeriesWalk.Hidden(state, id, viewer) || raw.Contains(id, StringComparison.Ordinal)) return false;
            if (after.CardObjects.TryGetValue(id, out var card) && resolution.All(d => SeriesWalk.Hidden(d.Result.State, id, viewer))
                && (next.Hand.Contains(id) || next.MainDeck.Contains(id) || next.RuneDeck.Contains(id) || card.IsFaceDown))
                return true;
            Count("exposed");
            return false;
        }

        var main = zone.MainDeck.Where(Free).ToArray();
        var hand = zone.Hand.Where(Free).ToArray();
        // A face-down placement retains its real identity, age, location and controller.
        foreach (var id in zone.Battlefields.Where(id => cards[id].StandbyPlacement is not null && Free(id)))
        {
            var slot = cards[id];
            if (!SeriesWalk.Standby(slot.CardNo) || after.Status == MatchStatuses.Finished) continue;
            var choices = main.Concat(hand).Where(other => cards[other].CardNo != slot.CardNo
                && SeriesWalk.Standby(cards[other].CardNo)).ToArray();
            if (choices.Length == 0) continue;
            var other = choices[random.Next(choices.Length)];
            var face = cards[other];
            cards[id] = slot with { CardNo = face.CardNo, Power = face.Power, ManaCost = face.ManaCost,
                Tags = face.Tags.Append(CardObjectTags.Standby).Distinct().Order(StringComparer.Ordinal).ToArray(),
                StandbyPlacement = slot.StandbyPlacement! with { CardNo = face.CardNo!, PrintedTextSha256 = SeriesWalk.PrintedHash(face.CardNo) } };
            cards[other] = face with { CardNo = slot.CardNo, Power = slot.Power, ManaCost = slot.ManaCost,
                Tags = slot.Tags.Where(t => t != CardObjectTags.Standby).ToArray() };
            Count("standby");
        }
        var pool = hand.Concat(main).ToArray();
        var faces = pool.Select(id => cards[id]).ToArray();
        random.Shuffle(faces);
        for (int i = 0; i < pool.Length; i++)
        {
            var face = faces[i];
            cards[pool[i]] = cards[pool[i]] with { CardNo = face.CardNo, Power = face.Power,
                ManaCost = face.ManaCost, Tags = face.Tags };
        }
        if (hand.Any(id => cards[id].CardNo != state.CardObjects[id].CardNo)) Count("hand");
        string[] Permute(IReadOnlyList<string> ids, string name)
        {
            var eligible = name == "deck" ? main : ids.Where(id => Free(id) && next.RuneDeck.Contains(id)).ToArray();
            var shuffled = eligible.ToArray();
            random.Shuffle(shuffled);
            if (!eligible.SequenceEqual(shuffled)) Count(name);
            var map = eligible.Zip(shuffled).ToDictionary(p => p.First, p => p.Second);
            return ids.Select(id => map.GetValueOrDefault(id, id)).ToArray();
        }
        var zones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
            [owner] = zone with { MainDeck = Permute(zone.MainDeck, "deck"), RuneDeck = Permute(zone.RuneDeck, "runes") }
        };
        return state with { PlayerZones = zones, CardObjects = cards };
    }

    private async Task CompareHidden(List<Decision> resolution)
    {
        var seats = resolution[0].Before.Seats.Keys;
        var revealed = SeriesWalk.Reveals(resolution.SelectMany(d => d.Result.Events).ToArray());
        if (revealed.Count > 0) Count("reveal");
        foreach (var owner in seats)
        {
            var viewer = seats.Single(p => p != owner);
            var alternate = Shuffle(resolution, owner, viewer, revealed);
            foreach (var (number, state, clock, snapshots, prompts, actor, intent, command, raw, room, normal) in resolution)
            {
                var afterClock = normal.Snapshots[viewer].Clock;
                var publicBefore = ResolutionResult.BuildViewingFrame(state, [], 1, state.Tick, clock: snapshots[viewer].Clock);
                var publicAfter = ResolutionResult.BuildViewingFrame(normal.State, normal.Events, 1, normal.ServerTick, clock: afterClock);
                var branchTime = new Time { Step = number - 1 };
                var fork = SeriesWalk.ResumePair(alternate, branchTime, clock);
                branchTime.Step++;
                var before = fork.SnapshotFor(viewer);
                Check("snapshot", snapshots[viewer], before);
                Check("prompt", prompts[viewer], fork.PromptFor(viewer));
                Check("spectator", publicBefore, ResolutionResult.BuildViewingFrame(alternate, [], 1, alternate.Tick, clock: before.Clock));
                var other = await fork.SubmitAsync(actor, intent, command, raw, default);
                if (!other.Accepted)
                {
                    Report("alternate", other.ErrorCode ?? "rejected");
                    throw new InvalidOperationException("alternate rejected");
                }
                alternate = other.State;
                Count("compared");
                Check("next.snapshot", normal.Snapshots[viewer], other.Snapshots[viewer]);
                Check("next.prompt", normal.Prompts[viewer], other.Prompts[viewer]);
                Check("events", normal.EventMessages.Where(e => e.PlayerId == viewer), other.EventMessages.Where(e => e.PlayerId == viewer));
                Check("history", await room.ReadEventHistoryAsync(viewer, 0, 100, default),
                    await fork.ReadEventHistoryAsync(viewer, 0, 100, default));
                Check("next.spectator", publicAfter, ResolutionResult.BuildViewingFrame(other.State, other.Events, 1,
                    other.ServerTick, clock: other.Snapshots[viewer].Clock));
                Check("delivery", normal.OnlyFor, other.OnlyFor);
                Check("running", afterClock, other.Snapshots[viewer].Clock);
                if (normal.State.PriorityPlayerId is not null && normal.State.PriorityPlayerId != actor) Count("offered");
                if (afterClock is { MatchRunning: true }) Count("clock");
            }
        }
    }

    private void Check<T>(string kind, T a, T b)
    {
        var x = JsonSerializer.SerializeToUtf8Bytes(a, Json);
        var y = JsonSerializer.SerializeToUtf8Bytes(b, Json);
        if (!x.AsSpan().SequenceEqual(y))
            Report(kind, Difference(JsonSerializer.Deserialize<JsonElement>(x), JsonSerializer.Deserialize<JsonElement>(y)));
    }

    // Never print the private contents of either board.
    private static string Difference(JsonElement a, JsonElement b, bool semantic = false)
    {
        bool Same(JsonElement x, JsonElement y) => semantic ? JsonElement.DeepEquals(x, y) : x.GetRawText() == y.GetRawText();
        if (a.ValueKind != b.ValueKind) return ".type";
        if (a.ValueKind == JsonValueKind.Object)
        {
            var tag = a.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.String
                ? "." + kind.GetString() : "";
            foreach (var entry in a.EnumerateObject())
            {
                if (!b.TryGetProperty(entry.Name, out var right)) return tag + ".missing";
                if (!Same(entry.Value, right))
                {
                    var name = entry.Name.All(char.IsAsciiLetter) ? entry.Name : "key";
                    return tag + "." + name + Difference(entry.Value, right, semantic);
                }
            }
        }
        if (a.ValueKind == JsonValueKind.Array)
        {
            if (a.GetArrayLength() != b.GetArrayLength()) return ".count";
            for (var i = 0; i < a.GetArrayLength(); i++)
                if (!Same(a[i], b[i])) return "[]" + Difference(a[i], b[i], semantic);
        }
        return "";
    }
}
