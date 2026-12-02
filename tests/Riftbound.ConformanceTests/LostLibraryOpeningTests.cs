using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class LostLibraryOpeningTests
{
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LostLibraryOnlyOffersPrivateInsightAfterTheControllerPaysFourMana(bool controlsLibrary, bool echo)
    {
        const string library = "UNL-211/219", strength = "SFD·034/221";
        var game = await BattlefieldOpening.Start($"lost-library-opening-{controlsLibrary}-{echo}", "OGN·294/298", library,
            p1Roles: ("SFD·193/221", "SFD·054/221"), p1MainCards: [strength, strength, strength]);
        var field = game.Battlefield("P2", library);
        var unit = await game.PlayUnitToBase();
        await game.Round();
        for (var round = 0; round < 30 && (FindSpell() is null || Runes().Length < 4); round++)
            await game.Round();
        var spell = Assert.IsType<string>(FindSpell());
        var mana = echo ? 4 : 2;
        foreach (var rune in Runes().Take(mana))
            await game.Act("P1", new TapRuneCommand(rune));
        if (controlsLibrary)
        {
            await game.MoveToUncontrolledBattlefield(unit, field);
            await game.PassResponses();
        }
        Assert.Equal(controlsLibrary ? "P1" : null, game.State.BattlefieldStates[field].ControllerId);

        // The printed mana is always two. Echo brings the actual payment to four.
        var play = new PlayCardCommand(spell, strength, [unit],
            OptionalCosts: echo ? ["ECHO"] : [], RepeatChoices: echo ? [new("", [unit])] : null);
        var quote = await game.Quote("P1", play);
        Assert.True(quote.CanPay, quote.Message);
        Assert.Equal(2, quote.Cost!.PrintedMana);
        Assert.Equal(mana, quote.Cost.Mana);
        var before = game.State.RunePools["P1"].Mana;
        await game.Act("P1", play);
        Assert.Equal(before - mana, game.State.RunePools["P1"].Mana);
        Assert.DoesNotContain(game.State.StackItems, item => item.SourceObjectId == field);

        for (var pass = 0; pass < 2; pass++)
            await game.Act(Assert.IsType<string>(game.State.PriorityPlayerId), new PassPriorityCommand());
        if (controlsLibrary && echo)
        {
            Assert.Null(game.State.PendingCardChoice);
            Assert.Equal(field, Assert.Single(game.State.StackItems).SourceObjectId);
            for (var pass = 0; pass < 2; pass++)
                await game.Act(Assert.IsType<string>(game.State.PriorityPlayerId), new PassPriorityCommand());

            var insight = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            var top = Assert.Single(insight.LegalObjectIds);
            var deck = game.State.PlayerZones["P1"].MainDeck;
            Assert.Equal("INSIGHT", insight.ChoiceWindow);
            Assert.Equal("P1", insight.PlayerId);
            Assert.Equal(deck[0], top);
            Assert.Contains(CommandTypes.ChooseCards, game.PromptFor("P1").EnabledActions());
            Assert.DoesNotContain(top, JsonSerializer.Serialize(game.PromptFor("P2")), StringComparison.Ordinal);
            await game.Act("P1", new ChooseCardsCommand(insight.ChoiceId, insight.ChoiceWindow, [top]));
            Assert.Equal(deck.Skip(1).Append(top), game.State.PlayerZones["P1"].MainDeck);
        }
        else
            Assert.Null(game.State.PendingCardChoice);

        Assert.Empty(game.State.StackItems);
        await game.Replay();

        string? FindSpell() => game.State.PlayerZones["P1"].Hand.FirstOrDefault(id => game.State.CardObjects[id].CardNo == strength);
        string[] Runes() => game.State.PlayerZones["P1"].Base.Where(id => !game.State.CardObjects[id].IsExhausted
            && game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();
    }
}
