using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldSpellOpeningTests
{
    [Theory]
    [InlineData("OGN·292/298", true, true)]
    [InlineData("OGN·292/298", false, true)]
    [InlineData("UNL-205/219", true, true)]
    [InlineData("UNL-205/219", false, true)]
    [InlineData("UNL-205/219", true, false)]
    public async Task SpellObserversUseTheirOwnTimingAndBattlefield(string cardNo, bool atBattlefield, bool accept)
    {
        const string stance = "OGN·046/298", strength = "SFD·034/221";
        var game = await BattlefieldOpening.Start($"battlefield-spell-{cardNo}-{atBattlefield}-{accept}",
            "OGN·294/298", cardNo, p1Roles: ("SFD·193/221", "SFD·054/221"),
            p1MainCards: [stance, stance, stance, strength, strength, strength]);
        var field = game.Battlefield("P2", cardNo);
        var unit = await game.PlayUnitToBase();
        await game.Round();

        // Wait for a natural draw. Keep the unit in base while waiting so that
        // ordinary Hold scores cannot end the game before the spell is cast.
        for (var turn = 0; turn < 32 && FindSpell() is null; turn++)
            await game.Round();
        var source = Assert.IsType<string>(FindSpell());
        if (atBattlefield)
        {
            await game.MoveToUncontrolledBattlefield(unit, field);
            await game.PassResponses();
        }
        var play = new PlayCardCommand(source, game.State.CardObjects[source].CardNo!, [unit]);
        var quote = await game.Quote("P1", play);
        var cost = Assert.IsType<PlayCostBreakdownDto>(quote.Cost);
        var runes = game.State.PlayerZones["P1"].Base.Where(id =>
            game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)
            && !game.State.CardObjects[id].IsExhausted).Take(cost.MissingMana).ToArray();
        play = play with { OptionalCosts = runes.Select(id => "TAP_RUNE:" + id).ToArray() };
        Assert.True((await game.Quote("P1", play)).CanPay);

        var hand = game.State.PlayerZones["P1"].Hand;
        var deck = game.State.PlayerZones["P1"].MainDeck;
        await game.Act("P1", play);
        Assert.Equal(hand.Where(id => id != source), game.State.PlayerZones["P1"].Hand);
        if (cardNo == "OGN·292/298")
        {
            var trigger = game.State.StackItems.SingleOrDefault(item => item.SourceObjectId == field);
            Assert.Equal(atBattlefield, trigger is not null);
            if (trigger is not null)
                Assert.Equal(TriggerKinds.BattlefieldFriendlySpellDraw, trigger.SpellContext?.Kind);
            await game.PassResponses();
            var afterPlay = hand.Where(id => id != source);
            Assert.Equal(atBattlefield ? afterPlay.Append(deck[0]) : afterPlay, game.State.PlayerZones["P1"].Hand);
        }
        else
        {
            Assert.DoesNotContain(game.State.StackItems, item => item.SourceObjectId == field);
            while (game.State.PriorityPlayerId is { } priority)
                await game.Act(priority, new PassPriorityCommand());
            if (atBattlefield)
            {
                var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
                Assert.Equal("SPELL_TRIGGER_CONFIRMATION", choice.ChoiceWindow);
                Assert.Equal(field, choice.SourceObjectId);
                Assert.Equal(unit, Assert.Single(choice.LegalObjectIds));
                var mightAfterSpell = game.State.CardObjects[unit].Power;
                await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, accept ? [unit] : []));
                Assert.Equal(mightAfterSpell, game.State.CardObjects[unit].Power);
                await game.PassResponses();
                Assert.Equal(mightAfterSpell + (accept ? 1 : 0), game.State.CardObjects[unit].Power);
            }
            else
            {
                Assert.Null(game.State.PendingCardChoice);
            }
        }
        await game.Replay();

        string? FindSpell() => game.State.PlayerZones["P1"].Hand.FirstOrDefault(id =>
            game.State.CardObjects[id].CardNo is stance or strength);
    }
}
