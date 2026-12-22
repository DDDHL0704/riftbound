using Riftbound.CardCatalog;

namespace Riftbound.Engine;

public sealed partial class MatchSession
{
    // Build a private position via the normal opening code. Never create or register
    // a session: there must be no journal, presence, match result or room to clean up.
    public static MatchState CreateWarmupState(OfficialCardCatalog catalog)
    {
        var decks = PreconstructedDeckCatalog.Build(catalog, OfficialDeckFormat.ChinaStandard20260724);
        var seats = new Dictionary<string, string> { ["warmup-a"] = "P1", ["warmup-b"] = "P2" };
        var ready = new MatchState("warmup", 0, 1, "warmup-a", seats, readyPlayerIds: seats.Keys.ToArray(),
            seed: 1, playerDecklists: new Dictionary<string, OfficialDecklist>
            {
                ["warmup-a"] = decks[0].Decklist,
                ["warmup-b"] = decks[1].Decklist
            });
        var opened = BuildOfficialOpeningState(ready, catalog).State;

        // Mulligan alone skips the main-phase play, movement and payment prompts.
        // Move actual dealt deck objects, keeping zone lists and locations in sync.
        var zones = new Dictionary<string, PlayerZones>();
        var locations = new Dictionary<string, ObjectLocationState>(opened.ObjectLocations);
        foreach (var (player, cards) in opened.PlayerZones)
        {
            var unit = cards.MainDeck.First(id => opened.CardObjects[id].Tags.Contains(CardObjectTags.UnitCard));
            string[] home = [unit, .. cards.RuneDeck.Take(2)];
            zones[player] = cards with
            {
                MainDeck = cards.MainDeck.Where(id => id != unit).ToArray(),
                RuneDeck = cards.RuneDeck.Skip(2).ToArray(),
                Base = home
            };
            foreach (var id in home) locations[id] = new(player, "BASE");
        }
        return opened with
        {
            Phase = MatchPhases.Main, TimingState = TimingStates.NeutralOpen,
            MulliganCompletedPlayerIds = seats.Keys.ToArray(), PlayerZones = zones, ObjectLocations = locations
        };
    }
}
