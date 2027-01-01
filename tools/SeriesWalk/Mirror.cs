using System.Text.Json;
using System.Text.RegularExpressions;
using Riftbound.ConformanceTests;
using Riftbound.Contracts;
using Riftbound.Engine;

internal sealed partial class PairedWalk
{
    private readonly List<Mirror> mirrors = [];

    private void StartMirrors(MatchState deal)
    {
        // Sealed pack seeds depend on the original seat. Use the room's pool reuse mechanism
        // so each player takes their own real packs and submitted deck to the opposite seat.
        var swapped = deal.PlayerSealedPools is { } pools
            ? deal with { SessionOptions = deal.SessionOptions! with { SealedPoolOverridesByPlayer = pools } }
            : deal;
        var seat = new Mirror("seat", swapped, new() { ["P1"] = "P2", ["P2"] = "P1" });
        if (seat.State.SeriesState is { } series)
        {
            // The opening seed chooses a seat. Have that seat choose the mirrored first player.
            var order = seat.State.Seats.OrderBy(x => x.Value, StringComparer.Ordinal).Select(x => x.Key).ToArray();
            var game = MatchSeries.Create(series.BestOf, order, seat.State.Seed);
            var chooser = game.PlayOrderChooserPlayerId!;
            var started = game.ChoosePlayOrder(chooser, chooser == series.Games.Single().FirstPlayerId).StartGame();
            seat.State = seat.State with { SeriesState = started.State };
        }
        mirrors.Add(seat);
        var names = new Random(seed ^ 0x383);
        var ids = deal.CardObjects.Keys.ToDictionary(id => id, _ => $"obj{names.NextInt64():x16}");
        mirrors.Add(new Mirror("ids", deal, ids));
    }

    private async Task CompareMirrors(Decision decision)
    {
        var (number, before, _, _, prompts, actor, intent, command, _, _, normal) = decision;
        foreach (var mirror in mirrors.ToArray())
        {
            var player = mirror.Name(actor);
            mirror.BindAbilities(before, prompts[actor]);
            var corresponding = mirror.Command(command);
            var time = new Time { Step = number - 1 };
            var fork = SeriesWalk.ResumePair(mirror.State, time, mirror.Clock);
            time.Step++;
            foreach (var key in before.Seats.Keys)
                Compare("actions", Menu(before, prompts[key], mirror), Menu(mirror.State, fork.PromptFor(mirror.Name(key)), null));
            var raw = JsonSerializer.SerializeToElement(corresponding, corresponding.GetType(), Json);
            var result = await fork.SubmitAsync(player, intent, corresponding, raw, default);
            if (!result.Accepted)
            {
                Report(mirror.Kind, "rejected." + result.ErrorCode);
                mirrors.Remove(mirror);
                continue;
            }
            Count(mirror.Kind);
            var next = result.State;
            mirror.Clock = result.Snapshots[player].Clock;
            mirror.Bind(before, normal.State, next);
            var expected = Outcome(normal, mirror);
            var actual = Outcome(result, null);
            Compare("outcome", mirror.Translate(expected), actual);
            mirror.State = CompareDecks(before, normal, mirror, result);

            void Compare(string what, JsonElement x, JsonElement y)
            {
                if (!JsonElement.DeepEquals(x, y))
                    Report(mirror.Kind + "." + what, Difference(x, y, true));
            }
        }
    }

    private MatchState CompareDecks(MatchState before, ResolutionResult normal, Mirror mirror, ResolutionResult result)
    {
        var next = result.State;
        foreach (var (player, zones) in normal.State.PlayerZones)
        {
            var other = mirror.Name(player);
            var actual = next.PlayerZones[other];
            // CN 417.5.a: the owner orders recycled runes. Never undo that choice.
            if (!zones.RuneDeck.Select(mirror.Rename).SequenceEqual(actual.RuneDeck))
                Report(mirror.Kind + ".outcome", ".zones.runeDeck[]");

            var expected = zones.MainDeck.Select(mirror.Rename).ToArray();
            if (expected.SequenceEqual(actual.MainDeck)) continue;
            var batches = RecycleBatches(before, normal, player).ToArray();
            if (batches.Length == 0 || normal.State.RngCursor != next.RngCursor
                || !batches.SequenceEqual(RecycleBatches(mirror.State, result, other))
                || !SameOutsideShuffles(expected, actual.MainDeck, batches))
            {
                Report(mirror.Kind + ".outcome", ".zones.mainDeck[]");
                continue;
            }
            // Feed the next command the same random outcome, after comparing the actual step.
            next = next with { PlayerZones = new Dictionary<string, PlayerZones>(next.PlayerZones) {
                [other] = actual with { MainDeck = expected } } };
            Count("alignedRecycle");
        }
        return next;
    }

    // CN 117.3, 417.5: walk back from the bottom, keeping separate instructions separate.
    private static IEnumerable<int> RecycleBatches(MatchState before, ResolutionResult result, string player)
    {
        if (result.State.RngCursor <= before.RngCursor) yield break;
        var deck = result.State.PlayerZones[player].MainDeck;
        var end = deck.Count;
        foreach (var e in result.Events.Reverse())
        {
            var data = e.Payload;
            if (!Equals(data.GetValueOrDefault("ownerPlayerId") ?? data.GetValueOrDefault("playerId"), player)) continue;
            if (e.Kind == "BURNOUT_APPLIED")
            {
                // CN 432.2.b–d: the draw can already have consumed part of the shuffled graveyard.
                if (end > 1 && deck.Take(end).All(before.PlayerZones[player].Graveyard.Contains)) yield return end;
                yield break;
            }
            if (e.Kind is not ("CARDS_RECYCLED" or "MULLIGAN_COMPLETED")
                || data.GetValueOrDefault("destinationZone") is not (null or "MAIN_DECK")) continue;
            if (data.GetValueOrDefault(e.Kind == "MULLIGAN_COMPLETED" ? "returnedCount" : "count") is not int count
                || count <= 0 || count > end) yield break;
            end -= count;
            // Private choices publish only the batch size. Check the receipt too when IDs are available.
            if (data.GetValueOrDefault("cardIds") is IEnumerable<string> ids
                && !SameCards(ids, deck.Skip(end).Take(count))) yield break;
            yield return count;
        }
    }

    private static bool SameCards(IEnumerable<string> left, IEnumerable<string> right)
        => left.Order(StringComparer.Ordinal).SequenceEqual(right.Order(StringComparer.Ordinal));

    private static bool SameOutsideShuffles(string[] expected, IReadOnlyList<string> actual, int[] batches)
    {
        var end = expected.Length;
        if (end != actual.Count) return false;
        foreach (var count in batches)
        {
            end -= count;
            if (!SameCards(expected.Skip(end).Take(count), actual.Skip(end).Take(count))) return false;
        }
        return expected.Take(end).SequenceEqual(actual.Take(end));
    }

    // 467.2.c.1.a, 323.4. Cleanup may record a trigger between two simultaneous deaths.
    // Only group adjacent records from that batch. Keep the actual chain ordered and
    // compare each controller's ordering choices separately (383.3.d).
    private static IEnumerable<GameEvent> EventOrder(IReadOnlyList<GameEvent> events, Mirror? mirror, bool canOrder)
    {
        string Identity(GameEvent e, string key)
        {
            var id = e.Payload.GetValueOrDefault(key)?.ToString() ?? "";
            return mirror?.Rename(id) ?? id;
        }
        static bool Lethal(GameEvent e) => e.Kind == "UNIT_DESTROYED" && e.Payload.GetValueOrDefault("reason") is "LETHAL_DAMAGE";
        for (int i = 0; i < events.Count;)
        {
            var first = events[i];
            if (Lethal(first))
            {
                // 373.1.a: a replacement recall and its cost precede the remaining
                // simultaneous deaths. Look back past them without reordering them.
                var lastHit = i - 1;
                while (lastHit >= 0 && events[lastHit].Kind == "UNIT_RECALLED_TO_BASE"
                    && events[lastHit].Payload.GetValueOrDefault("destroyReason") is "LETHAL_DAMAGE")
                {
                    var recall = events[lastHit--];
                    if (lastHit >= 0 && events[lastHit].Kind == "COST_PAID"
                        && recall.Payload.GetValueOrDefault("replacementEffectId") is string effect
                        && Equals(events[lastHit].Payload.GetValueOrDefault("reason"), effect)) lastHit--;
                }
                // 323.4 also applies outside combat. Restrict this comparison to
                // objects hit by the immediately preceding damage instruction.
                var hit = new HashSet<string>();
                for (int k = lastHit; k >= 0 && events[k].Kind == "DAMAGE_APPLIED"; k--)
                    hit.Add(Identity(events[k], "targetObjectId"));
                var start = i;
                while (i < events.Count && Lethal(events[i]) && hit.Remove(Identity(events[i], "targetObjectId")))
                {
                    i++;
                    while (i < events.Count && events[i].Kind == "TRIGGER_QUEUED") i++;
                }
                if (start != i)
                {
                    var batch = events.Skip(start).Take(i - start);
                    foreach (var death in batch.Where(Lethal)
                        .OrderBy(e => Identity(e, "targetObjectId"), StringComparer.Ordinal)) yield return death;
                    // A queued notification is not a stack push. The APNAP
                    // blocks, choices and final stack are compared separately.
                    foreach (var trigger in batch.Where(e => e.Kind == "TRIGGER_QUEUED")
                        .OrderBy(e => Identity(e, "controllerId"), StringComparer.Ordinal)
                        .ThenBy(e => Identity(e, "sourceObjectId"), StringComparer.Ordinal)
                        .ThenBy(e => Identity(e, "effectKind"), StringComparer.Ordinal)) yield return trigger;
                    continue;
                }
            }

            // A single hold task (315.2.b.2), cleanup (323.6, 186.1), or one
            // battlefield instruction damaging every unit there. Never sort other hits.
            string? Group(GameEvent e) => e.Kind switch
            {
                "TRIGGER_QUEUED" when canOrder => "sourceObjectId",
                "BATTLEFIELD_HELD" => "battlefieldObjectId",
                "SCORE_GAINED" when e.Payload.GetValueOrDefault("reason") is "BATTLEFIELD_HELD_SCORE" => "battlefieldObjectId",
                "EQUIPMENT_RECALLED_TO_BASE" or "TOKEN_CEASED_TO_EXIST" => e.Kind,
                "DAMAGE_APPLIED" when e.Payload.GetValueOrDefault("reason") is TriggerKinds.BattlefieldTurnStartDamageAllUnits
                    && Equals(e.Payload.GetValueOrDefault("sourceObjectId"), first.Payload.GetValueOrDefault("sourceObjectId")) => e.Kind,
                _ => null
            };
            if (Group(first) is not { } group) { yield return events[i++]; continue; }
            int from = i++;
            while (i < events.Count && Group(events[i]) == group) i++;
            var key = group is "sourceObjectId" or "battlefieldObjectId" ? group : "targetObjectId";
            foreach (var entry in events.Skip(from).Take(i - from).OrderBy(e => Identity(e, key), StringComparer.Ordinal))
                yield return entry;
        }
    }

    private static JsonElement Outcome(ResolutionResult result, Mirror? mirror)
    {
        var state = result.State;
        // Compare what each player can see in both seats. Index by identity,
        // not UI position. Hand, graveyard and banished cards have no order
        // (108.2.c, 108.6.d, 108.7.d). Deck order is not in this projection.
        string[] Members(IReadOnlyList<string> ids) =>
            ids.OrderBy(id => mirror?.Rename(id) ?? id, StringComparer.Ordinal).ToArray();
        SnapshotTablePlayerZonesDto Visible(SnapshotTablePlayerZonesDto z) => z with {
            Hand = Members(z.Hand), Base = Members(z.Base), BaseCards = Members(z.BaseCards),
            BaseRunes = Members(z.BaseRunes), Battlefields = Members(z.Battlefields),
            Graveyard = Members(z.Graveyard), Banished = Members(z.Banished)
        };

        // Before the controller orders the triggers, the options are a set (383.3.d).
        IEnumerable<TriggerQueueItemState> queue = state.TriggerQueue;
        var canOrder = result.Prompts.Values.Any(p => p.Actions.Contains(CommandTypes.OrderTriggers));
        if (canOrder)
            queue = queue.OrderBy(t => mirror?.Rename(t.TriggerId) ?? t.TriggerId, StringComparer.Ordinal);
        return JsonSerializer.SerializeToElement(new {
            state.Status, state.TurnNumber, state.TurnPlayerId, state.ActivePlayerId, state.PriorityPlayerId,
            state.FocusPlayerId, state.TimingState, state.PlayerScores, state.WinnerPlayerId,
            views = result.Snapshots.ToDictionary(e => e.Key, e => new {
                zones = e.Value.Table?.Players.ToDictionary(p => p.PlayerId, p => Visible(p.Zones)),
                fields = e.Value.Table?.Battlefields.ToDictionary(b => b.BattlefieldObjectId, b => new {
                    b.ControllerId, b.Status, b.Contested, b.HiddenStandbyCount, b.ScoredThisTurn,
                    occupants = Members(b.OccupantObjectIds), standby = Members(b.StandbyObjectIds)
                })
            }),
            fields = state.BattlefieldStates.ToDictionary(e => e.Key, e => e.Value.ControllerId),
            queue = queue.Select(t => new { t.ControllerId, t.SourceObjectId, t.EffectKind, t.TriggeredByEventKind,
                t.ControllerOrderConfirmed, t.InstructionOrder, t.EnqueuedAtTick,
                other = t.UnitEvent?.Other?.Binding.ObjectId, destroyed = t.DeathObserver?.Destroyed.ObjectId }),
            chain = state.StackItems.Select(t => new { t.ControllerId, t.SourceObjectId, t.EffectKind, t.CardNo, t.TargetObjectIds,
                other = t.UnitEvent?.Other?.Binding.ObjectId, destroyed = t.DeathObserver?.Destroyed.ObjectId }),
            events = EventOrder(result.Events, mirror, canOrder).Select(e => new { e.Kind, data = e.Payload.Where(p => p.Key is
                "playerId" or "controllerId" or "sourceObjectId" or "effectKind" or "targetObjectId" or "unitObjectId"
                or "battlefieldId" or "battlefieldObjectId" or "amount" or "damage" or "winnerPlayerId" or "abilityId" or "cardNo")
                .ToDictionary() })
        }, Json);
    }

    private static JsonElement Menu(MatchState state, ActionPromptDto prompt, Mirror? mirror)
    {
        var menu = JsonSerializer.SerializeToElement(new { prompt.Actionable, prompt.Actions, candidates = prompt.Candidates?
            .Where(c => c.Enabled).Select(c => new { c.Action, c.Sources, c.Targets, c.Destinations, c.Modes,
                c.OptionalCosts, c.SelectionSteps, c.Metadata }) }, Json);
        var translated = mirror?.Translate(menu) ?? menu;
        return JsonSerializer.SerializeToElement(Normalize(translated, ""), Json);

        object Normalize(JsonElement node, string key, bool unorderedMembers = false)
        {
            if (node.ValueKind == JsonValueKind.Object)
            {
                // 371.2, 373: DECLINE lists all affected units. Other payment
                // choices may encode roles such as [target, source] in order.
                // PendingPaymentChoiceDtos feeds both metadata and the selection step.
                var decline = (key is "paymentChoices" or "choices")
                    && state.PendingRuleChoice?.Request.Kind == "DESTRUCTION_REPLACEMENT"
                    && node.TryGetProperty("id", out var id) && id.GetString() == "DECLINE";
                return node.EnumerateObject().Where(p => p.Name is not ("label" or "reason" or "description" or "suggestedDamageByTarget"))
                    .OrderBy(p => p.Name, StringComparer.Ordinal)
                    .ToDictionary(p => p.Name, p => Normalize(p.Value, p.Name, key == "modes" || decline));
            }
            if (node.ValueKind != JsonValueKind.Array) return node;
            var items = node.EnumerateArray().Select(e => Normalize(e, key));
            // Mode members and default reorderable trigger suggestions are
            // candidates. Actual commands and the resulting chain stay ordered.
            var ordered = key is "selectionSteps" or "targetSteps" or "controllerBlockOrder"
                or "legalResolutionControllerBlockOrder" or "targetObjectIds"
                // A revealed hand is unordered (108.7.d), a viewed deck prefix is not.
                || key == "viewedCards" && state.PendingCardChoice?.HandContext is null
                    && state.PendingEffectPlay?.RevealedHand is null
                || key == "objectIds" && !unorderedMembers;
            return ordered ? items.ToArray()
                : items.OrderBy(e => JsonSerializer.Serialize(e, Json), StringComparer.Ordinal).ToArray();
        }
    }

    private sealed class Mirror
    {
        internal readonly string Kind;
        internal MatchState State;
        internal MatchClockDto? Clock;
        private readonly Dictionary<string, string> ids;
        private Regex keys;
        private readonly Dictionary<string, string> handles = [];

        public Mirror(string kind, MatchState deal, Dictionary<string, string> names)
        {
            Kind = kind;
            ids = names;
            keys = Names();
            State = SeriesWalk.Ordered(Translate(JsonSerializer.SerializeToElement(deal, Json)).Deserialize<MatchState>(Json)!);
        }

        private Regex Names() => new("(?<![a-zA-Z0-9])(?:" + string.Join("|", ids.Keys.OrderByDescending(s => s.Length)
            .Select(Regex.Escape)) + ")(?![a-zA-Z0-9])", RegexOptions.CultureInvariant);

        public string Name(string id) => ids.GetValueOrDefault(id, id);

        internal string Rename(string text)
        {
            text = keys.Replace(text, m => ids[m.Value]);
            if (handles.Count == 0) return text;
            // Replace permuted handles in one pass (HAND:0 and HAND:1 can swap).
            return Regex.Replace(text, string.Join("|", handles.Keys.OrderByDescending(s => s.Length).Select(Regex.Escape)),
                m => handles[m.Value]);
        }

        public JsonElement Translate(JsonElement element) =>
            JsonSerializer.Deserialize<JsonElement>(Rename(element.GetRawText().Replace(@"\u003E", ">", StringComparison.Ordinal)));

        public GameCommand Command(GameCommand command) => (GameCommand)Translate(
            JsonSerializer.SerializeToElement(command, command.GetType(), Json)).Deserialize(command.GetType(), Json)!;

        // Bind opaque handles by their producer. Choosing the first ID on each side would hide ordering bugs.
        public void BindAbilities(MatchState before, ActionPromptDto prompt)
        {
            foreach (var candidate in prompt.Candidates ?? [])
            {
                if (candidate.Action != CommandTypes.ActivateAbility ||
                    candidate.Metadata?.GetValueOrDefault("sourceRequirements") is not IEnumerable<IReadOnlyDictionary<string, object?>> rows) continue;
                foreach (var row in rows)
                {
                    if (row["abilityId"] is not string id || !id.StartsWith("BORROWED:", StringComparison.Ordinal)
                        || row["sourceObjectId"] is not string source || handles.ContainsKey(id)) continue;
                    var skills = SeriesWalk.ExhaustSkills(before, prompt.PlayerId, source);
                    if (!skills.TryGetValue(id, out var skill)) continue;
                    var expected = Translate(JsonSerializer.SerializeToElement(skill, Json));
                    var others = SeriesWalk.ExhaustSkills(State, Name(prompt.PlayerId), Rename(source));
                    var matches = others.Where(p => JsonElement.DeepEquals(expected, JsonSerializer.SerializeToElement(p.Value, Json))).ToArray();
                    if (matches.Length != 1) continue;
                    var counterpart = matches[0].Key;
                    handles[id] = counterpart;
                    // SelectionChoiceObjectIds also projects the last segment as a separate reference.
                    handles[id.Split(':')[^1]] = counterpart.Split(':')[^1];
                }
            }
        }

        private static string TokenNumber(string id) => Regex.Match(id, "-TOKEN-[0-9]+$", RegexOptions.CultureInvariant).Value;

        public void Bind(MatchState before, MatchState left, MatchState right)
        {
            handles.Clear();
            // Some token producers hash their stack identity. Bind only unique new counterparts.
            foreach (var (id, card) in left.CardObjects)
            {
                if (before.CardObjects.ContainsKey(id) || right.CardObjects.ContainsKey(Rename(id))) continue;
                var matches = right.CardObjects.Where(e => !State.CardObjects.ContainsKey(e.Key)
                    && e.Value.TokenFactoryCardNo == card.TokenFactoryCardNo && e.Value.CardNo == card.CardNo
                    && e.Value.OwnerId == Name(card.OwnerId ?? "") && e.Value.ControllerId == Name(card.ControllerId ?? "")).ToArray();
                // One effect can make several identical tokens under a hashed identity. Their number within
                // that effect is the same on both sides. Two producers with equal numbers stay unbound.
                if (matches.Length > 1)
                    matches = matches.Where(e => TokenNumber(e.Key) is { Length: > 0 } n && n == TokenNumber(id)).ToArray();
                if (matches.Length != 1) continue;
                ids[id] = matches[0].Key;
                keys = Names();
            }
            void Pair(string? a, string? b)
            {
                if (!string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && a != b)
                {
                    var translated = keys.Replace(a, m => ids[m.Value]);
                    if (translated != b) handles[translated] = b;
                }
            }
            foreach (var t in left.TriggerQueue)
            {
                var match = right.TriggerQueue.Where(u => u.ControllerId == Name(t.ControllerId)
                    && u.SourceObjectId == Rename(t.SourceObjectId) && u.EffectKind == t.EffectKind
                    && u.DeathObserver?.Destroyed.ObjectId == (t.DeathObserver is { } death ? Rename(death.Destroyed.ObjectId) : null)
                    && u.TriggeredByEventKind == t.TriggeredByEventKind && u.UnitEvent?.Timing == t.UnitEvent?.Timing
                    && u.UnitEvent?.Other?.Binding.ObjectId == (t.UnitEvent?.Other is { } other ? Rename(other.Binding.ObjectId) : null)).ToArray();
                if (match.Length == 1) Pair(t.TriggerId, match[0].TriggerId);
            }
            // A resolving item may disappear from the stack while this batch still names it.
            foreach (var (a, b) in before.StackItems.Zip(State.StackItems).Concat(left.StackItems.Zip(right.StackItems)))
                if (a.EffectKind == b.EffectKind && Rename(a.SourceObjectId) == b.SourceObjectId)
                    Pair(a.StackItemId, b.StackItemId);
            Pair(left.PendingHandChoice?.ChoiceId, right.PendingHandChoice?.ChoiceId);
            Pair(left.PendingCardChoice?.ChoiceId, right.PendingCardChoice?.ChoiceId);
            Pair(left.PendingEffectPlay?.ChoiceId, right.PendingEffectPlay?.ChoiceId);
            Pair(left.PendingRuleChoice?.Request.Id, right.PendingRuleChoice?.Request.Id);
            if (left.PendingRuleChoice?.Request is { } aRequest && right.PendingRuleChoice?.Request is { } bRequest
                && aRequest.Kind == bRequest.Kind)
                foreach (var option in aRequest.Options.Where(o => o.ObjectIds is { Count: > 0 }))
                {
                    var matches = bRequest.Options.Where(o => o.ObjectIds is not null &&
                        o.ObjectIds.SequenceEqual(option.ObjectIds!.Select(Rename))).ToArray();
                    if (matches.Length == 1) Pair(option.Id, matches[0].Id);
                }
            Pair(left.PendingPayment?.PaymentId, right.PendingPayment?.PaymentId);
            Pair(left.BattleState.BattleId, right.BattleState.BattleId);
        }
    }
}
