using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;

// Independent observer. Consume accepted states and events only, never legality,
// scoring, trigger ordering, damage helpers or the walker's candidate selection.
internal sealed partial class RuleAudit(OfficialCardCatalog catalog)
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

    public string Report(int seed) => JsonSerializer.Serialize(new { seed, steps, games, legends, colors, seenCards, samples, counts, failures, examples });
    public bool Passed => failures.Count == 0;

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
        if (after.Phase == MatchPhases.Mulligan && prior.Phase != MatchPhases.Mulligan)
        {
            dealt = game;
            views = null;
            turn = duel = battle = null;
            submitted.Clear();
            started.Clear();
            scored.Clear();
            inventory.Clear();
            ResetKeywords();
            foreach (var (id, d) in after.PlayerDecklists)
            {
                legends.Add(d.LegendCardNo);
                colors.UnionWith(cards[d.LegendCardNo].CardColorList);
                var zones = after.PlayerZones[id];
                Check("setup", zones.Hand.Count == 4 && zones.MainDeck.Count == 35 && zones.RuneDeck.Count == 12
                    && zones.LegendZone.Count == 1 && zones.ChampionZone.Count == 1
                    && after.CardObjects[zones.ChampionZone[0]].CardNo == d.ChampionCardNo);
            }
        }
        if (after.Status == MatchStatuses.Finished) games++;
        if (game != dealt)
        {
            Check("deal", after.Status is not (MatchStatuses.InProgress or MatchStatuses.Finished));
            return;
        }
        Inventory(command);
        Sequence();
        Windows(command, result);
        Numbers();
        Costs();
        Keywords();
        Combat(command, result);
        BoardMight(result);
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
                foreach (var no in deck.MainDeck.Concat(deck.RuneDeck).Append(deck.LegendCardNo)) numbers.Remove(no);
                Check("deck", inventory.Values.Count(v => v.Owner == p) == 54 && numbers.Count == 1
                    && deck.Battlefields.Contains(numbers[0]!));
            }
        }
        // 439.1.a, 439.5. A brush token keeps the battlefield ID. Its printed
        // card is in exile under a separate ID until the original face returns.
        string PhysicalId(string id) => after.CardObjects[id].ReplacedAtBattlefieldId ?? id;
        Check("inventory", unique && inventory.Keys.ToHashSet().SetEquals(physical.Select(PhysicalId))
            && physical.Length == inventory.Count && zones.Count == after.CardObjects.Count
            && physical.All(id => inventory.TryGetValue(PhysicalId(id), out var identity)
                && (after.CardObjects[id].OwnerId, after.CardObjects[id].CardNo) == identity),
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
            Check("generation", card.ObjectGeneration > old.ObjectGeneration, $"{from}>{zone}");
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
