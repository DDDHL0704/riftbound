using Riftbound.Contracts;
using Riftbound.Engine;

internal sealed partial class RuleAudit
{
    private string? turn, duel, battle;
    private readonly HashSet<string> started = [];
    private readonly HashSet<(string Player, string Field)> scored = [];
    private readonly HashSet<(string Object, long Generation)> won = [];
    private bool called, drew, cleared, main, ended;
    private int expectedRunes;

    private static int Power(RunePool pool) => pool.Power + pool.PowerByTrait.Values.Sum()
        + pool.SpellOnlyPower + pool.EquipmentOnlyPower + pool.UnitOrEquipmentPlayOnlyPower;

    private static IEnumerable<string> Fields(MatchState state) =>
        state.PlayerZones.Values.SelectMany(z => z.Battlefields)
            .Where(id => state.CardObjects[id].Tags.Contains("CARD_TYPE:BATTLEFIELD"));

    // Evaluate the field at channel, after start and hold triggers. CN 719.1
    // adds each attached copy separately, even when the host now has another face.
    private int ChannelCount(string player)
    {
        var count = expectedRunes;
        var field = after.PlayerZones.Values.SelectMany(z => z.Base.Concat(z.Battlefields))
            .Select(id => after.CardObjects[id]).ToArray();
        foreach (var unit in field.Where(Unit))
        {
            var face = unit.AttachmentUnitCopies?.Effects.LastOrDefault()?.Traits.CardNo
                ?? unit.CardNo ?? unit.TokenFactoryCardNo;
            var texts = field.Where(c => !c.IsFaceDown && c.AttachedToObjectId == unit.ObjectId
                    && c.AttachedRuleText?.Unit.Generation == unit.ObjectGeneration)
                .Select(c => c.AttachedRuleText!.CardNo).Prepend(face);
            foreach (var text in texts)
            {
                // The battlefield cap applies to both players, including replacement extras.
                if (text == "VEN·036" && after.ObjectLocations[unit.ObjectId].Zone == "BATTLEFIELD")
                {
                    Sample("chimeraCap");
                    return 1;
                }
                if (text == "RAD·092/167" && unit.ControllerId == player)
                {
                    Sample("wyvernExtra");
                    count++;
                }
            }
        }
        return count;
    }

    // CN 315-317, 487.7, 488.7. A trigger may interrupt a phase across commands.
    private void Sequence()
    {
        var remaining = before.PlayerZones.ToDictionary(pair => pair.Key, pair => pair.Value.RuneDeck.Count);
        var scores = before.PlayerScores.ToDictionary();
        var exp = before.PlayerExperience.ToDictionary();
        var actions = new List<(string Player, string Field, string Reason)>();
        var fields = Fields(before).ToArray();
        var goal = 8 + fields.Count(id => Printed(before.CardObjects[id]).Contains("使赢得游戏所需的分数+1"));
        foreach (var e in events)
        {
            var p = Text(e, "playerId") ?? "";
            switch (e.Kind)
            {
                case "TURN_START_BEGAN":
                    var active = Text(e, "turnPlayerId")!;
                    if (turn != null)
                        Check("nextTurn", ended && (turn != active || before.ExtraTurnPlayerId == active || before.ResumeTurnPlayerId == active));
                    turn = active;
                    called = drew = main = cleared = ended = false;
                    scored.Clear();
                    won.Clear();
                    expectedRunes = 2;
                    if (started.Add(turn))
                    {
                        if (started.Count == 2) expectedRunes++;
                        expectedRunes += after.PlayerZones.Values.SelectMany(z => z.Battlefields)
                            .Count(id => Printed(after.CardObjects[id]).Contains("第一个回合开始阶段，额外召出一枚符文"));
                    }
                    break;
                case "RUNES_CALLED":
                    // A start trigger can channel from the same deck before 315.3.b.
                    if (p == turn && !main && !e.Payload.ContainsKey("sourceObjectId"))
                    {
                        var expected = ChannelCount(p);
                        Check("channel", !called && !drew && Number(e,"count") == Math.Min(expected, remaining[p]),
                            $"{Number(e,"count")}/{expected}/{remaining[p]}");
                        called = true;
                    }
                    remaining[p] -= Number(e,"count");
                    break;
                case "RUNE_RECYCLED":
                    remaining[p]++;
                    break;
                case "CARD_DRAWN" when p == turn && called && !main && !drew:
                    Check("turnDraw", Number(e,"count") == 1);
                    drew = true;
                    break;
                case "DRAW_PHASE_SKIPPED":
                    drew = true;
                    break;
                case "RUNE_POOL_CLEARED":
                    Check("clear", e.Payload.GetValueOrDefault("playerIds") is IEnumerable<string> ids
                        && ids.ToHashSet().SetEquals(after.Seats.Keys) && (Text(e,"timing") == "TURN_END" ? ended && main : drew && !main) && !cleared);
                    cleared = true;
                    break;
                case "MAIN_PHASE_BEGAN":
                    Check("main", turn == Text(e,"turnPlayerId") && called && drew && cleared && !main);
                    main = true;
                    cleared = false;
                    break;
                case "TURN_END_CLEANUP_STARTED":
                    Check("end", main);
                    // CN 317.2.d/f: resolving an item restarts expiry, including its pool clear.
                    cleared = false;
                    ended = true;
                    break;
                case "BATTLEFIELD_HELD":
                    Check("hold", turn == p && !called && !main);
                    goto case "BATTLEFIELD_CONQUERED";
                case "BATTLEFIELD_CONQUERED":
                    actions.Add((p, Text(e,"battlefieldObjectId")!, e.Kind + "_SCORE"));
                    break;
                case "BATTLE_RESULT_DETERMINED" when e.Payload.GetValueOrDefault("continuation") is BattleResultContinuation battle
                    && battle.WinnerPlayerId is { } winner:
                    // 468.3.c. Count all wins by this unit, including wins before it acquired the text.
                    foreach (var id in winner == battle.AttackingPlayerId
                        ? battle.SurvivingAttackerObjectIds : battle.SurvivingDefenderObjectIds)
                    {
                        if (!after.CardObjects.TryGetValue(id, out var unit)) continue;
                        var first = won.Add((id,unit.ObjectGeneration));
                        var emitted = events.Any(t => t.Kind == "TRIGGER_QUEUED" && Text(t,"sourceObjectId") == id
                            && Text(t,"effectKind") == "CAPTURED_DRAVEN_FIRST_BATTLE_WIN_SCORE");
                        if (emitted || unit.CardNo is "SFD·148/221" or "SFD·148a/221")
                            Check("firstWin", first == emitted);
                    }
                    break;
                case "BURNOUT_APPLIED":
                    var opponent = Text(e,"scoredPlayerId")!;
                    var points = Number(e,"scoredPlayerScore");
                    var prevented = Number(e,"burnoutIndex") == 1 && events.Any(v =>
                        v.Kind == "SCORE_GAIN_PREVENTED" && Text(v,"reason") == "BURNOUT" && Text(v,"playerId") == opponent);
                    Check("burnout", opponent != p && after.Seats.ContainsKey(opponent)
                        && points == scores.GetValueOrDefault(opponent) + (prevented ? 0 : 1));
                    if (Number(e,"burnoutIndex") == 1 && !Has("CARD_DISCARDED") && !Has("UNIT_DESTROYED"))
                    {
                        var recycled = before.PlayerZones[p].Graveyard;
                        var zones = after.PlayerZones[p];
                        Check("exhaustedDeck", before.PlayerZones[p].MainDeck.Count <= events.Where(v => v.Kind is "CARD_DRAWN" or "CARDS_BURNED"
                            && Text(v,"playerId") == p).Sum(v => Number(v,"count")));
                        if (recycled.Count > 0)
                        {
                            // CN 432.2.d, 441. A recycled card can immediately be burned again.
                            var burned = events.SkipWhile(v => v != e).Where(v => v.Kind == "CARDS_BURNED"
                                && Text(v, "playerId") == p).SelectMany(v => (IEnumerable<string>)v.Payload["cardIds"]!).ToHashSet();
                            Check("recycle", recycled.All(id => zones.MainDeck.Contains(id) || zones.Hand.Contains(id)
                                || burned.Contains(id) && zones.Graveyard.Contains(id)));
                        }
                    }
                    scores[opponent] = points;
                    break;
                case "SCORE_GAINED" or "BATTLEFIELD_SCORE_REPLACED_BY_DRAW" or "SCORE_GAIN_PREVENTED":
                    var prior = scores.GetValueOrDefault(p);
                    var reason = Text(e,"reason");
                    if (reason is "BATTLEFIELD_CONQUERED_SCORE" or "BATTLEFIELD_HELD_SCORE")
                    {
                        var field = Text(e,"battlefieldObjectId")!;
                        Check("outcome", actions.Remove((p,field,reason)) && (e.Kind != "SCORE_GAINED" || Number(e,"amount") == 1));
                        Check("once", !string.IsNullOrEmpty(field) && scored.Add((p,field)));
                        if (reason == "BATTLEFIELD_CONQUERED_SCORE" && prior >= goal - 1)
                        {
                            var all = fields.All(id => scored.Contains((p,id)));
                            Check("last", all ? e.Kind != "BATTLEFIELD_SCORE_REPLACED_BY_DRAW" :
                                e.Kind == "BATTLEFIELD_SCORE_REPLACED_BY_DRAW" && (Has("CARD_DRAWN") || Has("BURNOUT_APPLIED")));
                        }
                    }
                    if (e.Kind == "SCORE_GAINED")
                    {
                        scores[p] = prior + Number(e,"amount");
                        Check("point", Number(e,"score") == scores[p] && Number(e,"amount") > 0);
                    }
                    else if (e.Kind == "BATTLEFIELD_SCORE_REPLACED_BY_DRAW")
                        Check("replacement", Number(e,"count") == 1 && events.Any(v => Text(v,"playerId") == p
                            && v.Kind is "CARD_DRAWN" or "BURNOUT_APPLIED"));
                    else
                        Check("prevention", Number(e,"amount") > 0 && e.Payload.GetValueOrDefault("preventingSourceObjectIds")
                            is IEnumerable<string> sources && sources.Any());
                    break;
                // CN 203.1, 729. Some abilities publish the debit only on the receipt.
                // A separate EXPERIENCE_SPENT event represents the same payment.
                case "COST_PAID" when !events.Any(v => v.Kind == "EXPERIENCE_SPENT" && Text(v,"playerId") == p):
                    var debit = Number(e, e.Payload.ContainsKey("experience") ? "experience" : "experienceCost");
                    if (debit > 0)
                    {
                        exp[p] = exp.GetValueOrDefault(p) - debit;
                        Check("experience", exp[p] >= 0 && Number(e,"remainingExperience") == exp[p]);
                    }
                    break;
                case "EXPERIENCE_GAINED" or "EXPERIENCE_SPENT":
                    bool gain = e.Kind == "EXPERIENCE_GAINED";
                    exp[p] = exp.GetValueOrDefault(p) + Number(e,"amount") * (gain ? 1 : -1);
                    var balance = gain ? "totalExperience" : "remainingExperience";
                    Check("experience", exp[p] >= 0 && (!gain && !e.Payload.ContainsKey(balance) || Number(e, balance) == exp[p]));
                    break;
            }
        }
        if (Has("BATTLEFIELD_HELD") || Has("BATTLEFIELD_CONQUERED")) Check("scoring", actions.Count == 0);
        var cleanups = events.Count(e => e.Kind == "TURN_END_CLEANUP_STARTED");
        if (cleanups > 0) Check("endClear", cleanups == events.Count(e => e.Kind == "RUNE_POOL_CLEARED" && Text(e,"timing") == "TURN_END"));
        if (Has("RUNE_POOL_CLEARED") && !events.Any(e => e.Kind.Contains("GAIN") && e.Kind != "SCORE_GAINED"))
            Check("zero", after.RunePools.Values.All(r => r.Mana + r.DuelOnlyMana + r.SpellOnlyMana
                + r.UnitPlayOrUnitAbilityOnlyMana + Power(r) == 0));
        if (after.Phase == MatchPhases.Main && after.Status == MatchStatuses.InProgress)
            Check("phase", main && after.TurnPlayerId == turn);
        foreach (var p in after.Seats.Keys)
        {
            Check("scoreBalance", after.PlayerScores.GetValueOrDefault(p) == scores.GetValueOrDefault(p));
            Check("xpBalance", after.PlayerExperience.GetValueOrDefault(p) == exp.GetValueOrDefault(p));
        }
    }

    private void Windows(GameCommand command, ResolutionResult result)
    {
        if (command is PassPriorityCommand)
        {
            Check("priority", before.PriorityPlayerId == actor && before.StackItems.Count > 0);
            if (before.PassedPriorityPlayerIds.Count == 0)
                Check("pass", after.PriorityPlayerId != null && after.PriorityPlayerId != actor
                    && after.StackItems.LastOrDefault()?.StackItemId == before.StackItems.LastOrDefault()?.StackItemId);
        }
        if (command is PassFocusCommand)
            Check("focus", before.FocusPlayerId == actor && before.StackItems.Count == 0);
        if (command is PlayCardCommand play && actor != before.TurnPlayerId)
        {
            var text = cards[play.CardNo].CardEffect;
            var card = before.CardObjects[play.SourceObjectId];
            var instructed = before.PendingEffectPlay is { } effect && effect.PlayerId == actor
                && effect.Sources.TryGetValue(card.ObjectId, out var generation) && generation == card.ObjectGeneration;
            var ambush = text.Contains("{{伏击}}") && before.CardObjects.Values.Any(c => Unit(c)
                && c.ControllerId == actor && before.ObjectLocations.GetValueOrDefault(c.ObjectId)?.BattlefieldObjectId is { } id
                && (play.Destination == id || play.Destination == "BATTLEFIELD:" + id));
            // CN 819.1.b–c. Jax's corrected text grants Quick-Draw in every zone.
            var quickDraw = cards[play.CardNo].Tag.Split('|').Contains("武装")
                && before.CardObjects.Values.Any(c => Unit(c) && c.ControllerId == actor
                    && before.ObjectLocations.GetValueOrDefault(c.ObjectId)?.Zone is "BASE" or "BATTLEFIELD"
                    && Printed(c).Contains("你各处的武装都获得{{灵便}}"));
            var response = text.Contains("{{反应}}") || text.Contains("{{灵便}}") || quickDraw || ambush
                || card.IsFaceDown && text.Contains("{{待命}}");
            Check("response", instructed || (before.StackItems.Count > 0
                ? before.PriorityPlayerId == actor && response
                : before.FocusPlayerId == actor && (response || text.Contains("{{迅捷}}"))));
        }
        if (command is MoveUnitCommand or EndTurnCommand)
            Check("initiative", before.TurnPlayerId == actor && before.TimingState == TimingStates.NeutralOpen
                && before.StackItems.Count == 0 && before.TriggerQueue.Count == 0);

        // Track the prefix of THIS command. Attacking or scoring can itself
        // create a trigger later in the event stream.
        var chain = before.StackItems.Select(i => i.StackItemId).ToHashSet();
        var waiting = before.TriggerQueue.Select(t => t.TriggerId).ToHashSet();
        bool conquest = false;
        var unconfirmed = 0;
        var movement = new HashSet<string>();
        foreach (var e in events)
        {
            var item = Text(e,"stackItemId");
            switch (e.Kind)
            {
                case "SPELL_DUEL_CLOSED": duel = null; break;
                case "BATTLE_CLOSED": battle = null; break;
                case "BATTLEFIELD_CONQUERED": conquest = true; break;
                case "TRIGGER_QUEUED":
                    // A permanent's play trigger can already occupy its parent's
                    // slot. It has a stack item ID instead of a queue entry.
                    if (Text(e,"triggerId") is not { } id)
                    {
                        if (item != null) chain.Add(item);
                        break;
                    }
                    waiting.Add(id);
                    if (Text(e,"triggeredByEventKind") is "UNIT_MOVED_TO_BATTLEFIELD" or "UNIT_MOVED_TO_BASE"
                        or "STANDARD_MOVEMENT_EXHAUSTION_COST") movement.Add(id);
                    break;
                case "TRIGGER_PAYMENT_DECLINED":
                    // CN 405.2. Declining a trigger removes its pending stack item immediately.
                    if ((item ?? before.PendingPayment?.ResolvingStackItemId
                        ?? before.PendingCardChoice?.ResolvingStackItemId) is { } declined)
                    {
                        chain.Remove(declined);
                        Check("decline", after.StackItems.All(i => i.StackItemId != declined));
                    }
                    waiting.Remove(Text(e,"triggerId")!);
                    break;
                case "TRIGGER_EXPIRED" or "TRIGGER_RESOLVED":
                    waiting.Remove(Text(e,"triggerId")!); break;
                case "TRIGGERS_MOVED_TO_STACK":
                    if (e.Payload.GetValueOrDefault("orderedTriggerIds") is IEnumerable<string> ordered) waiting.ExceptWith(ordered);
                    if (e.Payload.GetValueOrDefault("stackItemIds") is IEnumerable<string> ids) chain.UnionWith(ids);
                    break;
                case "CARD_PLAYED" when command is PlayCardCommand deckPlay && before.PendingEffectPlay != null:
                    // CN 352.1–2. The real play replaces only this card's pending slot.
                    foreach (var slot in before.StackItems.Where(s =>
                        (s.DeckPlayPendingCard?.Card.ObjectId ?? s.ObservedDeckPlay?.Card.ObjectId) == deckPlay.SourceObjectId))
                    {
                        chain.Remove(slot.StackItemId);
                        Check("pendingPlay", after.StackItems.All(i => i.StackItemId != slot.StackItemId));
                    }
                    break;
                case "STACK_ITEM_ADDED" when item != null: chain.Add(item); break;
                case "STACK_ITEM_RESOLVED" or "PERMANENT_CONFIRMED" when item != null:
                    if (command is PassPriorityCommand && before.StackItems.Any(i => i.StackItemId == item))
                        Check("lifo", before.StackItems[^1].StackItemId == item);
                    chain.Remove(item);
                    break;
                case "TRIGGER_NOT_CONFIRMED":
                    // This event removes one item but intentionally omits its private ID.
                    unconfirmed++;
                    break;
                case "STACK_ITEM_COUNTERED" when item != null:
                    chain.Remove(item);
                    break;
                case "BATTLE_ROLES_ESTABLISHED" or "SPELL_DUEL_STARTED" or "BATTLE_DECLARED" or "BATTLEFIELD_CONTROL_LOST":
                    if (e.Kind == "SPELL_DUEL_STARTED") duel = Text(e,"battlefieldObjectId");
                    if (e.Kind == "BATTLE_ROLES_ESTABLISHED")
                    {
                        battle = Text(e,"battlefieldId");
                        if (Has("SPELL_DUEL_STARTED")) break; // one opening, reported by both events
                    }
                    var lost = e.Kind == "BATTLEFIELD_CONTROL_LOST";
                    if (lost)
                    {
                        var field = Text(e,"battlefieldObjectId");
                        var owner = Text(e,"previousControllerId");
                        Check("vacant", field != null && field != duel && field != battle
                            && !after.CardObjects.Values.Any(c => Unit(c) && c.ControllerId == owner
                                && after.ObjectLocations.GetValueOrDefault(c.ObjectId)?.BattlefieldObjectId == field));
                    }
                    var key = lost ? "loss" : movement.Overlaps(waiting) ? "moveWindow" : conquest ? "conquestWindow" : "open";
                    Check(key, chain.Count == unconfirmed && waiting.Count == 0,
                        $"{e.Kind} {chain.Count - unconfirmed}/{waiting.Count}");
                    break;
            }
        }
        if (command is OrderTriggersCommand order && order.OrderedTriggerIds is { } sequence)
        {
            var q = before.TriggerQueue.ToDictionary(t => t.TriggerId);
            var groups = sequence.Select(id => q[id]).Select(t => (t.EnqueuedAtTick, t.InstructionOrder, t.ControllerId)).ToArray();
            Check("sortTime", sequence.Count == q.Count && q.Keys.ToHashSet().SetEquals(sequence)
                && groups.Zip(groups.Skip(1)).All(pair => (pair.First.EnqueuedAtTick ?? 0) >= (pair.Second.EnqueuedAtTick ?? 0)
                    && (pair.First.EnqueuedAtTick != pair.Second.EnqueuedAtTick
                        || (pair.First.InstructionOrder ?? 0) >= (pair.Second.InstructionOrder ?? 0))));
        }
        if (after.Status != MatchStatuses.InProgress) return;
        var settled = AtRest(after);
        if (after.Phase == MatchPhases.Main && after.TriggerQueue.Count == 0
            && (settled || after.PendingCardChoice?.ChoiceWindow == "TRIGGER_CONFIRMATION" && after.StackItems.Count > 0))
        {
            var closed = after.StackItems.Count != 0;
            // The focus window ends before mandatory combat allocation (467.2).
            // The battle still blocks ordinary main actions after that close.
            var expected = duel != null
                ? closed ? TimingStates.SpellDuelClosed : TimingStates.SpellDuelOpen
                : closed ? TimingStates.NeutralClosed : TimingStates.NeutralOpen;
            Check("ring", after.TimingState == expected, $"{after.TimingState}/{expected}");
            if (battle != null && duel == null)
                Check("combatWindow", result.Prompts.Values.Where(p => p.Actionable)
                    .SelectMany(p => p.Candidates ?? []).Where(c => c.Enabled)
                    .All(c => c.Action is not ("END_TURN" or "MOVE_UNIT" or "PASS_FOCUS")
                        && (closed || c.Action is not ("PLAY_CARD" or "ACTIVATE_ABILITY"))));
        }
        if (!settled) return;
        if (after.TriggerQueue.Count != 0)
        {
            var groups = after.TriggerQueue.GroupBy(t => (t.EnqueuedAtTick, t.BeforeDeckSlotId, t.InstructionOrder, t.ControllerId))
                .Where(g => g.Count() > 1 && !g.All(t => t.ControllerOrderConfirmed)).ToArray();
            foreach (var prompt in result.Prompts.Values.Where(p => p.Actionable))
            {
                var enabled = prompt.Candidates?.Where(c => c.Enabled).ToArray() ?? [];
                var orderPrompt = enabled.FirstOrDefault(c => c.Action == "ORDER_TRIGGERS");
                if (orderPrompt != null && groups.Length > 0)
                {
                    // 466.2.d.1 gives the attacker the first block when roles are established.
                    var first = after.TriggerQueue.Any(t => t.TriggeredByEventKind == "BATTLE_ROLES_ESTABLISHED")
                        ? after.CardObjects.Values.FirstOrDefault(c => c.IsAttacking)?.ControllerId : after.TurnPlayerId;
                    Check("sortPlayer", prompt.PlayerId == (groups.Any(g => g.Key.ControllerId == first)
                        ? first : groups[0].Key.ControllerId));
                    if (orderPrompt.Metadata?["triggers"] is IEnumerable<IReadOnlyDictionary<string, object?>> offered)
                    {
                        var pending = after.TriggerQueue.ToDictionary(t => t.TriggerId);
                        foreach (var block in offered.GroupBy(row => row["orderGroup"]).Where(g => g.Count() > 1))
                            Check("sortGroup", block.Select(row => pending[(string)row["triggerId"]!])
                                .Select(t => (t.ControllerId, t.EnqueuedAtTick, t.BeforeDeckSlotId, t.InstructionOrder))
                                .Distinct().Count() == 1);
                    }
                }
                Check("pending", !enabled.Any(a => a.Action is "END_TURN" or "MOVE_UNIT" or "PASS_PRIORITY" or "PASS_FOCUS"
                    or "PLAY_CARD" or "ACTIVATE_ABILITY" or "DECLARE_BATTLE" or "TAP_RUNE" or "RECYCLE_RUNE"));
            }
        }
        if (after.StackItems.Count > 0 && after.TriggerQueue.Count == 0 && after.PassedPriorityPlayerIds.Count == 0)
            Check("top", after.PriorityPlayerId == after.StackItems[^1].ControllerId);
        if (after.StackItems.Count != 0 || after.TriggerQueue.Count != 0) return;
        foreach (var id in Fields(after))
        {
            var owner = after.CardObjects[id].ControllerId;
            if (string.IsNullOrEmpty(owner) || id == duel || id == battle) continue;
            Check("control", after.CardObjects.Values.Any(c => Unit(c) && c.ControllerId == owner
                && after.ObjectLocations.GetValueOrDefault(c.ObjectId)?.BattlefieldObjectId == id));
        }
    }
}
