using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class JannaLocationOpeningTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task JannaHealsOnlyHerLocationAndOffersOnlyAnEnemyThere(bool playAtBattlefield, bool moveEnemy)
    {
        const string janna = "SFD·053/221", poro = "OGN·052/298", bellows = "SFD·080/221";
        const string homeCard = "OGN·276/298", awayCard = "OGN·294/298";
        var game = await BattlefieldOpening.Start($"janna-location-{playAtBattlefield}-{moveEnemy}", homeCard, awayCard,
            p1Roles: ("OGN·259/298", "OGN·205/298"),
            p1MainCards: [janna, janna, janna, poro, poro, poro],
            p2MainCards: [bellows, bellows, bellows]);
        var home = game.Battlefield("P1", homeCard);
        var away = game.Battlefield("P2", awayCard);
        var homeDestination = $"BATTLEFIELD:{home}";
        for (var round = 0; round < 32 && (Hand("P1", janna).Length == 0 || Hand("P1", poro).Length < 2
            || Hand("P2", bellows).Length < 2 || Runes("P1").Length < 6 || Runes("P2", "blue").Length < 2); round++)
            await game.Round();

        var allies = Hand("P1", poro);
        Assert.True(allies.Length >= 2);
        await Cast("P1", new PlayCardCommand(allies[0], poro, [], Destination: "BASE"), 2);
        await Cast("P1", new PlayCardCommand(allies[1], poro, [], Destination: "BASE"), 2);
        await game.Act("P1", new EndTurnCommand());
        var stationed = await game.PlayUnitToBase("P2");
        var attacker = await game.PlayUnitToBase("P2");
        await game.Act("P2", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(allies[0], home);
        await game.PassResponses();
        await game.Act("P1", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(stationed, away, "P2");
        await game.PassResponses();

        var damageSpells = Hand("P2", bellows);
        Assert.True(damageSpells.Length >= 2);
        await Cast("P2", new PlayCardCommand(damageSpells[0], bellows, [allies[0]]), 1, "blue");
        await Cast("P2", new PlayCardCommand(damageSpells[1], bellows, [allies[1]]), 1, "blue");
        Assert.All(allies.Take(2), ally => Assert.Equal(1, game.State.CardObjects[ally].Damage));

        await game.Act("P2", new MoveUnitCommand(attacker, "BASE", homeDestination));
        await game.PassResponses();
        Assert.Equal("P2", game.State.FocusPlayerId);
        await game.Act("P2", new PassFocusCommand());
        Assert.Equal("P1", game.State.FocusPlayerId);

        var source = Hand("P1", janna).First();
        var play = new PlayCardCommand(source, janna, [], Destination: playAtBattlefield ? homeDestination : "BASE");
        await Cast("P1", play, 3, "green", resolve: false);
        if (playAtBattlefield)
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            var action = Assert.Single(game.PromptFor("P1").Candidates!, candidate =>
                candidate.Enabled && candidate.Action == CommandTypes.ChooseCards);
            Assert.Equal(attacker, Assert.Single(Assert.Single(action.SelectionSteps!).Choices).Id);
            Assert.Equal(0, choice.RequiredCount);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, moveEnemy ? [attacker] : []),
                verifyColdRetry: true);
        }
        else
            Assert.Null(game.State.PendingCardChoice);

        await game.PassResponses();
        Assert.Equal(playAtBattlefield ? 0 : 1, game.State.CardObjects[allies[0]].Damage);
        Assert.Equal(playAtBattlefield ? 1 : 0, game.State.CardObjects[allies[1]].Damage);
        Assert.Equal(away, game.State.ObjectLocations[stationed].BattlefieldObjectId);
        Assert.Equal(moveEnemy ? null : home, game.State.ObjectLocations[attacker].BattlefieldObjectId);
        await game.Replay();

        string[] Hand(string player, string cardNo) => game.State.PlayerZones[player].Hand
            .Where(id => game.State.CardObjects[id].CardNo == cardNo).ToArray();

        string[] Runes(string player, string? color = null)
            => game.State.PlayerZones[player].Base.Where(id => {
                var card = game.State.CardObjects[id];
                return !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard)
                    && (color is null || card.Tags.Contains($"COLOR:{color}", StringComparer.OrdinalIgnoreCase));
            }).ToArray();

        async Task Cast(string player, PlayCardCommand play, int mana, string? color = null, bool resolve = true)
        {
            var recycle = color is null ? null : Runes(player, color).First();
            var taps = Runes(player).Where(id => id != recycle).Take(mana).Select(id => $"TAP_RUNE:{id}");
            string[] costs = recycle is null ? [.. taps] : [.. taps, $"RECYCLE_RUNE:{recycle}"];
            play = play with { OptionalCosts = costs };
            var quote = await game.Quote(player, play);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act(player, play);
            if (resolve)
                await game.PassResponses();
        }
    }
}
