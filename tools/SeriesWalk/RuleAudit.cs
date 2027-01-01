using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.ConformanceTests;
using Riftbound.Engine;

// Independent observer. Consume accepted states and events only, never legality,
// scoring, trigger ordering, damage helpers or the walker's candidate selection.
internal sealed partial class RuleAudit(OfficialCardCatalog catalog,
    Dictionary<string, Dictionary<string, int>>? coverage = null)
{
    private readonly Dictionary<string, OfficialCard> cards = catalog.Cards.ToDictionary(c => c.CardNo);
    private readonly Dictionary<string, int> counts = [], failures = [];
    private readonly List<string> examples = [];
    private readonly HashSet<string> legends = [], colors = [];
    private int steps, games, dealt;
    private string context = "";
    private IReadOnlyList<GameEvent> events = [];
    private MatchState before = null!, after = null!;
    private string actor = "";

    private readonly HashSet<string> played = [], fields = [];
    // CN 133.1–3, 178.2–3. Signature cards keep their types and a unit/gear has both.
    private static bool IsSpell(OfficialCard c) => c.CardCategoryNameList.Any(t => t is "法术" or "专属法术");
    private static bool IsGear(OfficialCard c) => c.CardCategoryNameList.Any(t => t is "装备" or "专属装备");
    private static bool IsUnit(OfficialCard c) => c.CardCategoryNameList.Any(t => t is "单位" or "英雄单位" or "专属单位");

    public string Report(int seed, object? limited) => JsonSerializer.Serialize(new { seed, steps, games, legends, colors,
        counts, failures, examples, limited, played, fields, seenCards, samples });
    public bool Passed => failures.Count == 0;

    private void CountCard(string metric, string? no)
    {
        if (coverage == null || no == null || !cards.TryGetValue(no, out var card)
            || OfficialRuleDomainBehaviorCatalog.IsTokenCard(card)) return;
        lock (coverage)
        {
            if (!coverage.TryGetValue(metric, out var totals)) coverage[metric] = totals = [];
            totals[no] = totals.GetValueOrDefault(no) + 1;
        }
    }

    // Enough to replay a failing prefix. Do not log hands, targets, orders or private IDs.
    private void Check(string rule, bool ok, string detail = "")
    {
        counts[rule] = counts.GetValueOrDefault(rule) + 1;
        if (ok) return;
        failures[rule] = failures.GetValueOrDefault(rule) + 1;
        examples.Add($"{context} {rule} {detail} [{string.Join(',', events.Select(e => e.Kind))}]");
    }

    private static string? Text(GameEvent e, string key) => e.Payload.GetValueOrDefault(key) as string;
    private static int Number(GameEvent e, string key) => Convert.ToInt32(e.Payload.GetValueOrDefault(key));
    private bool Has(string kind) => events.Any(e => e.Kind == kind);
    private string Printed(CardObjectState card) => cards.GetValueOrDefault(card.CardNo ?? "")?.CardEffect ?? "";
    private static bool Unit(CardObjectState card) => !card.IsFaceDown && card.Tags.Contains("CARD_TYPE:UNIT");
    private static bool AtRest(MatchState s) => s.PendingCardChoice is null && s.PendingHandChoice is null
        && s.PendingRuleChoice is null && s.PendingPayment is null && s.PendingEffectPlay is null;
    private static bool OnField(string zone) => zone is "base" or "field" or "legend";

    public void Step(int game, MatchState prior, string player, GameCommand command, ResolutionResult result)
    {
        steps++;
        before = prior;
        actor = player;
        // A completed series game can already have been replaced by a fresh room.
        after = result.State.LastCompletedSeriesGame is { } end && end.GameNumber == game ? end.State : result.State;
        events = result.Events;
        context = $"{game}/{steps}/{command.CmdType} t{after.TurnNumber}";
        var publicToken = false;
        var leaks = PrivateObjectIdAudit.Leaks(game, result, () => publicToken = true).ToArray();
        if (publicToken) Sample("publicTokenId");
        Check("privateId", leaks.Length == 0, string.Join(", ", leaks.Distinct()));
        if (command is DraftPickCommand pick)
        {
            Check("draft", pick.PickNumber == (steps + 1) / 2 && result.Accepted);
            return;
        }
        if (after.Phase == MatchPhases.Mulligan && prior.Phase != MatchPhases.Mulligan)
        {
            dealt = game;
            views = null;
            turn = duel = battle = null;
            submitted.Clear();
            started.Clear();
            playBans.Clear();
            ownTurns.Clear();
            conqueredThisTurn.Clear();
            scored.Clear();
            inventory.Clear();
            ResetKeywords();
            foreach (var (id, d) in after.PlayerDecklists)
            {
                if (d.LegendCardNo.Length != 0) legends.Add(d.LegendCardNo);
                foreach (var no in d.MainDeck.Concat(d.RuneDeck)) CountCard("deck", no);
                CountCard("legend", d.LegendCardNo);
                var z = after.PlayerZones[id];
                foreach (var field in z.Battlefields) CountCard("field", after.CardObjects[field].CardNo);
                var hero = d.ChampionCardNo.Length > 0;
                var legend = d.LegendCardNo.Length > 0;
                var limited = after.SessionOptions?.DeckFormat == OfficialDeckFormat.Sealed;
                var size = limited ? d.MainDeck.Count : 40;
                Check("setup", z.Hand.Count == 4 && z.MainDeck.Count == size - 4 - (hero ? 1 : 0)
                    && z.RuneDeck.Count == 12 && (limited || hero && legend)
                    && z.LegendZone.Count == (legend ? 1 : 0) && z.ChampionZone.Count == (hero ? 1 : 0)
                    && (!legend || after.CardObjects[z.LegendZone[0]].CardNo == d.LegendCardNo)
                    && (!hero || after.CardObjects[z.ChampionZone[0]].CardNo == d.ChampionCardNo));
                if (limited)
                {
                    var pool = after.PlayerSealedPools![id];
                    var used = d.MainDeck.Concat(d.Battlefields).Append(d.LegendCardNo)
                        .Where(n => n != "" && n != SealedDeckRules.BlankBattlefieldCardNo);
                    var traits = used.Concat(d.RuneDeck).SelectMany(n => cards[n].CardColorList)
                        .Select(RuneTrait.Normalize).Where(t => t is not ("" or "neutral" or "colorless")).ToHashSet();
                    colors.UnionWith(traits);
                    var limit = SealedRoomPools.ViewFor(after, id)?.TraitLimit ?? 3;
                    Check("traits", traits.Count <= limit);
                    Check("allocation", pool.Pool.Values.Sum() == (after.SessionOptions!.TwoPlayerDraftVersion == null ? 78 : 52));
                    Check("pool", size >= 25 && d.RuneDeck.All(n => SealedDeckRules.IsBasicRune(cards[n]))
                        && used.GroupBy(n => n).All(g => g.Count() <= pool.Pool.GetValueOrDefault(g.Key))
                        && (!hero || d.MainDeck.Contains(d.ChampionCardNo))
                        && d.Battlefields.Count == 1 && z.Battlefields.Count == 1
                        && after.CardObjects[z.Battlefields[0]].CardNo == d.Battlefields[0]);
                    Check("identity", (!legend || cards[d.LegendCardNo].CardCategoryName == "传奇")
                        && (!hero || cards[d.ChampionCardNo].CardCategoryName == "英雄单位")
                        && d.MainDeck.Select(n => cards[n]).Where(LimitedCoverage.NeedsLegend)
                            .All(c => legend && cards[d.LegendCardNo].Hero == c.Hero));
                    Check("role", (after.OpeningRoleDrawPendingPlayerIds?.Contains(id) == true) == (!hero || !legend));
                    Check("fields", (after.SealedBattlefieldHistory ?? []).Where(h => !h.ReusesPrevious)
                        .Select(h => h.Cards[id]).Where(n => n != SealedDeckRules.BlankBattlefieldCardNo)
                        .GroupBy(n => n).All(g => g.Count() <= pool.Pool.GetValueOrDefault(g.Key)));
                    fields.UnionWith(d.Battlefields);
                }
                else colors.UnionWith(cards[d.LegendCardNo].CardColorList);
            }
        }
        if (after.Status == MatchStatuses.Finished) games++;
        if (game != dealt)
        {
            Check("deal", after.Status is not (MatchStatuses.InProgress or MatchStatuses.Finished));
            return;
        }
        // CN 359: count each confirmed play once, including effect plays, never trials or repeated executions.
        foreach (var play in after.CardPlays.Finalized.ExceptBy(before.CardPlays.Finalized.Select(p => p.PlayId), p => p.PlayId))
        {
            played.Add(play.CardNo);
            CountCard("play", play.CardNo);
        }
        foreach (var e in events.Where(e => e.Kind is "ABILITY_ACTIVATED" or "LEGEND_ABILITY_ACTIVATED"))
            CountCard("activate", Text(e, "cardNo") ?? before.CardObjects.GetValueOrDefault(Text(e, "sourceObjectId") ?? "")?.CardNo);
        if (before.OpeningRoleDrawPendingPlayerIds is { } pending && after.Status == MatchStatuses.InProgress)
            foreach (var id in pending.Where(id => after.OpeningRoleDrawPendingPlayerIds?.Contains(id) != true))
                Check("bonusDraw", events.Any(e => e.Kind == "CARD_DRAWN" && Text(e, "playerId") == id && Number(e, "count") == 1));
        if (after.SessionOptions?.DeckFormat == OfficialDeckFormat.Sealed)
        {
            if (command is RevealCardCommand) Check("reveal", result.Accepted);
            if (command is PlayCardCommand play)
            {
                var text = cards.GetValueOrDefault(play.CardNo)?.CardEffect ?? "";
                if (before.CardObjects[play.SourceObjectId].IsFaceDown) Check("standbyPlay", result.Accepted);
                else if (text.Contains("{{反应}}")) Check("reactionPlay", result.Accepted);
                else if (text.Contains("{{迅捷}}")) Check("swiftPlay", result.Accepted);
            }
        }
        // CN 383.3.d / 420.4.a. The linked stack item waits for ordering too.
        // Match each play separately, including plays completed by the same effect.
        foreach (var item in after.StackItems.Where(i => i.SourceConfirmed))
        {
            var entry = after.CardPlays.Resolved.FirstOrDefault(p => p.Tick == after.Tick && p.PlayId == item.StackItemId);
            if (entry is null || !after.TriggerQueue.Any(t => t.ControllerId == item.ControllerId
                && t.UnitEvent?.Timing is "FRIENDLY_UNIT_PLAYED" or "ANOTHER_UNIT_PLAYED"
                && t.UnitEvent.Other?.Binding == entry.Source)) continue;
            Check("playOrder", after.TriggerQueue.Any(t => t.ControllerId == item.ControllerId
                && t.PermanentPlayStackItemId == item.StackItemId && t.SourceObjectId == item.SourceObjectId),
                entry.CardNo + " " + string.Join(",", after.TriggerQueue.Select(t => t.MightySkill?.Unit == entry.Source
                    ? "ENTRY_MIGHT" : t.UnitEvent?.Timing ?? t.TriggeredByEventKind)));
        }
        Inventory(command);
        Sequence();
        Windows(command, result);
        Numbers();
        Costs(command);
        if (command is LegendActCommand activation && Shield(actor, activation.TargetObjectIds) is int tax
            && after.StackItems.LastOrDefault()?.LegendUnitEffect is { } effect && (tax > 0 || effect.SpellshieldTaxPower > 0))
            Check("skillShield", effect.SpellshieldTaxPower == tax, $"{effect.SpellshieldTaxPower}/{tax}");
        Keywords();
        Combat(command, result);
        CheckSubmission(command, result);
        BoardMight(result);
        CheckOffers(result);
    }

    private readonly Dictionary<string, (string? Owner, string? Number)> inventory = [];
    private static Dictionary<string, string> Zones(MatchState state, out bool unique)
    {
        var map = new Dictionary<string, string>();
        var valid = true;
        void Add(IEnumerable<string> ids, string zone)
        {
            foreach (var id in ids) valid &= map.TryAdd(id, zone);
        }
        foreach (var z in state.PlayerZones.Values)
        {
            Add(z.MainDeck, "deck"); Add(z.RuneDeck, "runes"); Add(z.Hand, "hand");
            Add(z.LegendZone, "legend"); Add(z.ChampionZone, "hero"); Add(z.Base, "base");
            Add(z.Battlefields, "field"); Add(z.Graveyard, "grave"); Add(z.Banished, "banished");
        }
        // Skills reference their sources without moving them to the chain.
        foreach (var item in state.StackItems)
            if (state.CardObjects.ContainsKey(item.SourceObjectId)) map.TryAdd(item.SourceObjectId, "chain");
        // CN 328, 340.1. The resolving spell can be suspended outside the
        // stack list. Its own zone need not match the cards it offers to play.
        if (state.PendingEffectPlay is { } play)
        {
            var parent = play.Parent.SourceObjectId;
            if (state.ObjectLocations.GetValueOrDefault(parent)?.Zone == "STACK")
                valid &= map.TryAdd(parent, "chain") || map[parent] == "chain";
            if (play.SourceZone == "STACK")
                foreach (var (id, generation) in play.Sources)
                    if (state.ObjectLocations.GetValueOrDefault(id)?.Zone == "STACK")
                        valid &= state.CardObjects.GetValueOrDefault(id)?.ObjectGeneration == generation
                            && (map.TryAdd(id, "chain") || map[id] == "chain");
        }
        unique = valid;
        return map;
    }

    private void Inventory(GameCommand command)
    {
        var zones = Zones(after, out var unique);
        var previous = Zones(before, out _);
        var physical = zones.Keys.Where(id => after.CardObjects.TryGetValue(id, out var c) && c.TokenFactoryCardNo is null).ToArray();
        if (inventory.Count == 0)
        {
            foreach (var id in physical) inventory[id] = (after.CardObjects[id].OwnerId, after.CardObjects[id].CardNo);
            foreach (var (p, deck) in after.PlayerDecklists)
            {
                var numbers = physical.Where(id => inventory[id].Owner == p).Select(id => after.CardObjects[id].CardNo).ToList();
                var expected = deck.MainDeck.Concat(deck.RuneDeck).Append(deck.LegendCardNo).Where(no => no != "");
                Check("deck", expected.All(no => numbers.Remove(no)) && numbers.Count == 1
                    && deck.Battlefields.Contains(numbers[0]!));
            }
        }
        // 439.1.a, 439.5. A brush token keeps the battlefield ID. Its printed
        // card is in exile under a separate ID until the original face returns.
        string PhysicalId(string id) => after.CardObjects[id].ReplacedAtBattlefieldId ?? id;
        // CN 446.2, 479.1. The copied face changes, the physical card does not.
        string? PhysicalPrint(CardObjectState card)
        {
            if (card.AttachmentUnitCopies is not { } copy) return card.CardNo;
            Check("copy", copy.Effects.Count > 0 && copy.Effects[^1].Traits.CardNo == card.CardNo);
            return copy.Basis.CardNo;
        }
        Check("inventory", unique && inventory.Keys.ToHashSet().SetEquals(physical.Select(PhysicalId))
            && physical.Length == inventory.Count && zones.Count == after.CardObjects.Count
            && physical.All(id => inventory.TryGetValue(PhysicalId(id), out var identity)
                && (after.CardObjects[id].OwnerId, PhysicalPrint(after.CardObjects[id])) == identity),
            $"unique={unique} cards={physical.Length}/{inventory.Count} zones={zones.Count}/{after.CardObjects.Count}");
        foreach (var (id, card) in after.CardObjects)
        {
            if (!zones.TryGetValue(id, out var zone)) continue;
            if (card.TokenFactoryCardNo != null) Check("token", OnField(zone) || zone == "chain");
            if (card.ReplacedAtBattlefieldId is { } field)
                Check("brush", zone == "banished" && zones.GetValueOrDefault(field) == "field"
                    && after.CardObjects[field].ReplacedBattlefieldCard?.ObjectId == id);
            if (!previous.TryGetValue(id, out var from) || !before.CardObjects.TryGetValue(id, out var old)
                || from == zone || OnField(from) && OnField(zone)) continue;
            // CN 358.5. A cancelled effect play rolls back its provisional move to the chain.
            var returned = events.FirstOrDefault(e => e.Kind == "EFFECT_PLAY_RETURNED" && Text(e, "sourceObjectId") == id);
            if (returned != null)
                Check("rollback", from == "chain" && card.ObjectGeneration == old.ObjectGeneration - 1
                    && after.ObjectLocations[id].Zone == Text(returned, "destinationZone"));
            else Check("generation", card.ObjectGeneration > old.ObjectGeneration,
                $"{from}>{zone} {before.PendingRuleChoice?.Request.Kind}");
            if (!OnField(zone) && zone != "chain" && OnField(from))
                Check("expired", card.Damage == 0 && card.UntilEndOfTurnPowerModifier == 0
                    && card.UntilEndOfTurnEffects.Count == 0 && card.BoonCount == 0 && card.GrantedTags is null);
        }
        foreach (var (id, card) in before.CardObjects)
            if (card.TokenFactoryCardNo != null && !after.CardObjects.ContainsKey(id))
                Check("departed", !zones.ContainsKey(id) && !after.ObjectLocations.ContainsKey(id));
        if (command is MoveUnitCommand move && before.CardObjects.TryGetValue(move.SourceObjectId, out var source)
            && after.CardObjects.TryGetValue(move.SourceObjectId, out var unit)
            && zones.TryGetValue(move.SourceObjectId, out var to) && OnField(to)
            && events.Any(e => e.Kind is "UNIT_MOVED_TO_BASE" or "UNIT_MOVED_TO_BATTLEFIELD"))
        {
            var final = after.ObjectLocations[move.SourceObjectId];
            Check("move", source.ObjectGeneration == unit.ObjectGeneration &&
                (move.Destination == "BASE" ? final.Zone == "BASE" : "BATTLEFIELD:" + final.BattlefieldObjectId == move.Destination),
                $"generation={source.ObjectGeneration == unit.ObjectGeneration} zone={final.Zone}");
        }
    }
}
