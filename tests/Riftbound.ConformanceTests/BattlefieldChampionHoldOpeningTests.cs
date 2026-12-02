using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldChampionHoldOpeningTests
{
    private const string Legend = "OGN·247/298";
    private const string Champion = "OGN·039/298";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HallowedTombCanReturnTheChosenChampionDestroyedDuringTheStartStep(bool accept)
    {
        const string labCard = "UNL-209/219", tombCard = "OGN·281/298";
        var game = await BattlefieldOpening.Start($"champion-tomb-{accept}", labCard, tombCard,
            p1Roles: (Legend, Champion));
        var tomb = game.Battlefield("P2", tombCard);
        var lab = game.Battlefield("P1", labCard);
        var guard = await game.PlayUnitToBase();
        await game.Round();
        await game.MoveToUncontrolledBattlefield(guard, tomb);
        await game.PassResponses();
        var champion = await PlayChampion(game);

        await game.Round();
        Assert.Null(game.State.PendingCardChoice);
        await game.MoveToUncontrolledBattlefield(champion, lab);
        await game.PassResponses();
        await game.Round();
        var sacrifice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(lab, sacrifice.SourceObjectId);
        Assert.Equal(champion, Assert.Single(sacrifice.LegalObjectIds));
        await game.Act("P1", new ChooseCardsCommand(sacrifice.ChoiceId, sacrifice.ChoiceWindow, [champion]));
        Assert.Contains(champion, game.State.PlayerZones["P1"].Graveyard);

        while (game.State.PriorityPlayerId is { } priority)
            await game.Act(priority, new PassPriorityCommand());
        var chosen = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(tomb, chosen.SourceObjectId);
        Assert.Equal(champion, Assert.Single(chosen.LegalObjectIds));
        Assert.Empty(game.State.PlayerZones["P1"].ChampionZone);
        await game.Act("P1", new ChooseCardsCommand(chosen.ChoiceId, chosen.ChoiceWindow, accept ? [champion] : []));
        Assert.Empty(game.State.PlayerZones["P1"].ChampionZone);
        await game.PassResponses();
        if (accept)
        {
            Assert.Equal(champion, Assert.Single(game.State.PlayerZones["P1"].ChampionZone));
            Assert.DoesNotContain(champion, game.State.PlayerZones["P1"].Graveyard);
        }
        else
        {
            Assert.Contains(champion, game.State.PlayerZones["P1"].Graveyard);
        }
        await game.Replay();
    }

    [Fact]
    public async Task ReckonersArenaReusesTheConquestSkillOnlyForItsOwnOccupants()
    {
        const string arenaCard = "OGN·286/298";
        var game = await BattlefieldOpening.Start("champion-arena", "OGN·294/298", arenaCard,
            p1Roles: (Legend, Champion));
        var arena = game.Battlefield("P2", arenaCard);
        var guard = await game.PlayUnitToBase();
        await game.Round();
        await game.MoveToUncontrolledBattlefield(guard, arena);
        await game.PassResponses();
        var champion = await PlayChampion(game);

        var hand = game.State.PlayerZones["P1"].Hand;
        await game.Round();
        Assert.Equal(arena, Assert.Single(game.State.StackItems, item => item.HeldContext?.Kind == "ACTIVATE_CONQUEST").SourceObjectId);
        await game.PassResponses();
        Assert.Equal(hand.Count + 1, game.State.PlayerZones["P1"].Hand.Count);

        await game.Act("P1", new MoveUnitCommand(champion, "BASE", $"BATTLEFIELD:{arena}"));
        Assert.Empty(game.State.StackItems);
        hand = game.State.PlayerZones["P1"].Hand;
        await game.Round();
        Assert.Equal(arena, Assert.Single(game.State.StackItems).SourceObjectId);
        Assert.Equal(hand, game.State.PlayerZones["P1"].Hand);
        await game.PassResponses();
        Assert.Equal(hand.Count + 2, game.State.PlayerZones["P1"].Hand.Count);
        await game.Replay();
    }

    private static async Task<string> PlayChampion(BattlefieldOpening game)
    {
        var champion = Assert.Single(game.State.PlayerZones["P1"].ChampionZone);
        var play = new PlayCardCommand(champion, Champion, [], Destination: "BASE");
        var quote = await game.Quote("P1", play);
        var cost = Assert.IsType<PlayCostBreakdownDto>(quote.Cost);
        var taps = game.State.PlayerZones["P1"].Base.Where(id =>
                game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)
                && !game.State.CardObjects[id].IsExhausted)
            .Take(cost.MissingMana).Select(id => "TAP_RUNE:" + id).ToArray();
        play = play with { OptionalCosts = taps };
        Assert.True((await game.Quote("P1", play)).CanPay);
        await game.Act("P1", play);
        await game.PassResponses();
        Assert.Contains(champion, game.State.PlayerZones["P1"].Base);
        return champion;
    }
}
