using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class StandbyRevealLocationOpeningTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaboteurBlocksAStandbyPlayOnlyAtItsCurrentBattlefield(bool saboteurMoves)
    {
        const string saboteur = "OGN·018/298", drawSpell = "OGN·083/298", fieldCard = "OGN·276/298";
        var game = await BattlefieldOpening.Start($"saboteur-standby-opening-{saboteurMoves}", "OGN·297/298", fieldCard,
            p1MainCards: [saboteur, saboteur, saboteur], p2MainCards: [drawSpell, drawSpell, drawSpell]);
        var field = game.Battlefield("P2", fieldCard);
        var destination = $"BATTLEFIELD:{field}";
        var otherAttacker = await game.PlayUnitToBase();
        await game.Act("P1", new EndTurnCommand());
        var defender = await game.PlayUnitToBase("P2");
        await game.Act("P2", new EndTurnCommand());

        for (var round = 0; round < 33 && (Hand("P1", saboteur) is null || Hand("P2", drawSpell) is null
            || ReadyRunes("P1").Length < 3); round++)
            await game.Round();

        var source = Assert.IsType<string>(Hand("P1", saboteur));
        var hidden = Assert.IsType<string>(Hand("P2", drawSpell));
        var taps = ReadyRunes("P1").Take(3).Select(rune => $"TAP_RUNE:{rune}").ToArray();
        var playSource = new PlayCardCommand(source, saboteur, [], OptionalCosts: taps, Destination: "BASE");
        var sourceQuote = await game.Quote("P1", playSource);
        Assert.True(sourceQuote.CanPay, sourceQuote.Message);
        await game.Act("P1", playSource);
        await game.PassResponses();
        await game.Act("P1", new EndTurnCommand());

        await game.MoveToUncontrolledBattlefield(defender, field, "P2");
        await game.PassResponses();
        await game.Act("P2", new RecycleRuneCommand(ReadyRunes("P2")[0]));
        await game.Act("P2", new HideCardCommand(hidden, drawSpell, destination, ["STANDBY_A"]));
        Assert.True(game.State.CardObjects[hidden].IsFaceDown);
        Assert.DoesNotContain("cardNo", Assert.Single(game.LatestEvents, evt => evt.Kind == "CARD_HIDDEN").Payload.Keys);
        await game.Act("P2", new EndTurnCommand());

        await game.Act("P1", new MoveUnitCommand(saboteurMoves ? source : otherAttacker, "BASE", destination));
        await game.PassResponses();
        Assert.Equal("P1", game.State.FocusPlayerId);
        await game.Act("P1", new PassFocusCommand());
        Assert.Equal("P2", game.State.FocusPlayerId);
        Assert.Equal(saboteurMoves ? field : null, game.State.ObjectLocations[source].BattlefieldObjectId);

        var prompt = game.PromptFor("P2");
        var offered = prompt.Candidates!.Any(candidate => candidate.Enabled && candidate.Action == CommandTypes.PlayCard
            && candidate.Sources?.Any(option => option.Id == hidden) == true);
        var playHidden = new PlayCardCommand(hidden, drawSpell, []);
        var revealQuote = await game.Quote("P2", playHidden);
        Assert.Equal(!saboteurMoves, offered);
        Assert.Equal(!saboteurMoves, revealQuote.CanPay);
        if (saboteurMoves)
        {
            Assert.True(game.State.CardObjects[hidden].IsFaceDown);
        }
        else
        {
            var handCount = game.State.PlayerZones["P2"].Hand.Count;
            Assert.Equal(0, revealQuote.Cost!.Mana);
            await game.Act("P2", playHidden);
            await game.PassResponses();
            Assert.Contains(hidden, game.State.PlayerZones["P2"].Graveyard);
            Assert.Equal(handCount + 2, game.State.PlayerZones["P2"].Hand.Count);
        }
        await game.Replay();

        string? Hand(string player, string card) => game.State.PlayerZones[player].Hand
            .FirstOrDefault(id => game.State.CardObjects[id].CardNo == card);

        string[] ReadyRunes(string player) => game.State.PlayerZones[player].Base.Where(id =>
            !game.State.CardObjects[id].IsExhausted && game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();
    }
}
