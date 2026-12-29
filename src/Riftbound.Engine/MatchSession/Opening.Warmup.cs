using Riftbound.CardCatalog;
using Riftbound.Contracts;

namespace Riftbound.Engine;

public sealed partial class MatchSession
{
    public static async Task<MatchState> CreateWarmupStateAsync(OfficialCardCatalog catalog, CancellationToken token)
    {
        // Keep the session out of the registry and all stores, but run the same commands as the first players.
        var options = MatchSessionOptions.ForOpeningRule(OpeningRules.Standard);
        var initial = MatchState.Create("warmup") with { Seed = 1, SessionOptions = options };
        var session = new MatchSession(initial, new CoreRuleEngine(), NoopMatchJournal.Instance, NoopMatchPlayerStore.Instance, options);
        var decks = PreconstructedDeckCatalog.Build(catalog, options.DeckFormat);
        string[] players = ["warmup-a", "warmup-b"];
        foreach (var player in players)
            await session.EnsurePlayerAsync(player, token);
        foreach (var (player, starter) in players.Zip(decks))
        {
            var deck = starter.Decklist;
            var command = new SubmitDeckCommand(deck.LegendCardNo, deck.ChampionCardNo, deck.MainDeck, deck.RuneDeck, deck.Battlefields);
            Check(await session.SubmitDeckAsync(player, "deck", command, null, token));
        }
        foreach (var player in players)
            Check(await session.ReadyAsync(player, "ready", null, token));

        var first = session.state.ActivePlayerId;
        var second = session.state.OpeningSecondActionPlayerId!;
        Check(await session.SubmitAsync(first, "keep", new MulliganCommand([]), null, token));
        Check(await session.SubmitAsync(second, "keep", new MulliganCommand([]), null, token));

        // With the fixed opening seed the first low-curve deck can play a two-mana unit without paying power.
        var zones = session.state.PlayerZones[first];
        var runes = zones.Base.Where(id => session.state.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();
        var unit = zones.Hand.Select(id => session.state.CardObjects[id]).First(card =>
            card.ManaCost == 2 && card.Tags.Contains(CardObjectTags.UnitCard) && PrintedPowerCostRules.ForCard(card.CardNo!).Amount == 0);
        Check(await session.SubmitAsync(first, "tap", new TapRuneCommand(runes[0], runes), null, token));
        Check(await session.SubmitAsync(first, "play", new PlayCardCommand(unit.ObjectId, unit.CardNo!, [], Destination: "BASE"), null, token));
        return session.state;

        static void Check(ResolutionResult result)
        {
            if (!result.Accepted) throw new InvalidOperationException(result.ErrorMessage);
        }
    }
}
