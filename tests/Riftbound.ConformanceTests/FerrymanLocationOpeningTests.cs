using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class FerrymanLocationOpeningTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task OnlyBattlefieldEntryOffersToMoveAnotherUnitFromHere(bool atBattlefield, bool decline)
    {
        const string card = "RAD·031/167", poro = "OGN·052/298";
        const string homeCard = "OGN·276/298", awayCard = "OGN·294/298";
        var game = await BattlefieldOpening.Start($"ferryman-location-{atBattlefield}-{decline}", homeCard, awayCard,
            p1Roles: ("OGN·259/298", "OGN·205/298"), p1MainCards: [card, card, card, poro, poro, poro],
            catalog: await OfficialCardCatalog.LoadRuntimeAsync());
        for (var round = 0; round < 33 && (Hand(card).Length == 0 || Hand(poro).Length < 2 || ReadyRunes() < 4); round++)
            await game.Round();

        var allies = Hand(poro).Take(2).ToArray();
        Assert.Equal(2, allies.Length);
        foreach (var ally in allies)
        {
            await Play(new PlayCardCommand(ally, poro, [], Destination: "BASE"), 2);
            await game.PassResponses();
        }
        await game.Round();
        var home = game.Battlefield("P1", homeCard);
        await game.MoveToUncontrolledBattlefield(allies[0], home);
        await game.PassResponses();

        var source = Hand(card).First();
        await Play(new PlayCardCommand(source, card, [], Destination: atBattlefield ? $"BATTLEFIELD:{home}" : "BASE"), 4);
        Assert.Equal(atBattlefield ? home : null, game.State.ObjectLocations[source].BattlefieldObjectId);
        if (atBattlefield)
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            var action = Assert.Single(game.PromptFor("P1").Candidates!, candidate =>
                candidate.Enabled && candidate.Action == CommandTypes.ChooseCards);
            Assert.Equal(allies[0], Assert.Single(Assert.Single(action.SelectionSteps!).Choices).Id);
            Assert.Equal(0, choice.RequiredCount);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, decline ? [] : [allies[0]]));
            Assert.Equal(home, game.State.ObjectLocations[allies[0]].BattlefieldObjectId);
        }
        else
        {
            Assert.Null(game.State.PendingCardChoice);
            Assert.Empty(game.State.StackItems);
        }

        await game.PassResponses();
        var moves = atBattlefield && !decline;
        Assert.Equal(moves ? null : home, game.State.ObjectLocations[allies[0]].BattlefieldObjectId);
        Assert.Equal(moves, game.State.PlayerZones["P1"].Base.Contains(allies[0]));
        Assert.Contains(allies[1], game.State.PlayerZones["P1"].Base);
        await game.Replay();

        string[] Hand(string cardNo) => game.State.PlayerZones["P1"].Hand.Where(id =>
            game.State.CardObjects[id].CardNo == cardNo).ToArray();

        IEnumerable<string> Runes() => game.State.PlayerZones["P1"].Base.Where(id =>
            game.State.CardObjects[id] is { IsExhausted: false } rune && rune.Tags.Contains(CardObjectTags.RuneCard));

        int ReadyRunes() => Runes().Count();

        async Task Play(PlayCardCommand command, int mana)
        {
            command = command with { OptionalCosts = Runes().Take(mana).Select(id => $"TAP_RUNE:{id}").ToArray() };
            var quote = await game.Quote("P1", command);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act("P1", command);
        }
    }
}
