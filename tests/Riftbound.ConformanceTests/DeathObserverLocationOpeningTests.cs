using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class DeathObserverLocationOpeningTests
{
    private const string Bird = "RAD·036/167";
    private const string Nasus = "VEN·063";

    [Theory]
    [InlineData(Bird, false)]
    [InlineData(Bird, true)]
    [InlineData(Nasus, false)]
    [InlineData(Nasus, true)]
    public async Task EnemyDeathTriggersOnlyWhenTheObserverIsAtTheBattlefield(string card, bool sameLocation)
    {
        const string sentinel = "OGN·096/298", stun = "UNL-042/219", comet = "OGN·085/298", fieldCard = "OGN·276/298";
        var draws = card == Bird;
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        string[] main = [card, card, card, sentinel, sentinel, sentinel, comet, comet, comet];
        var game = await BattlefieldOpening.Start($"death-observer-opening-{card}-{sameLocation}",
            fieldCard, "OGN·294/298", p1Roles: ("UNL-189/219", "UNL-082/219"),
            p1MainCards: draws ? [..main, stun, stun, stun] : main, catalog: catalog);
        var field = game.Battlefield("P1", fieldCard);
        await game.Act("P1", new EndTurnCommand());
        var enemy = await game.PlayUnitToBase("P2");
        await game.Act("P2", new EndTurnCommand());

        for (var round = 0; round < 33 && (Hand(card) is null || Hand(sentinel) is null || Hand(comet) is null
            || (draws && Hand(stun) is null) || ReadyRunes().Length < 8); round++)
            await game.Round();
        var source = Assert.IsType<string>(Hand(card));
        var anchor = Assert.IsType<string>(Hand(sentinel));
        await Play(new PlayCardCommand(source, card, [], Destination: "BASE"), draws ? 6 : 5, needsBlue: !draws);
        await game.PassResponses();
        await Play(new PlayCardCommand(anchor, sentinel, [], Destination: "BASE"), 2);
        await game.PassResponses();
        await game.Act("P1", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(enemy, field, "P2");
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());

        await game.Act("P1", new MoveUnitCommand(sameLocation ? source : anchor, "BASE", $"BATTLEFIELD:{field}"));
        await game.PassResponses();
        Assert.Equal("P1", game.State.FocusPlayerId);
        Assert.Equal(sameLocation ? field : null, game.State.ObjectLocations[source].BattlefieldObjectId);

        if (draws)
        {
            await Play(new PlayCardCommand(Assert.IsType<string>(Hand(stun)), stun, [enemy]), 3);
            await game.PassResponses();
            Assert.Contains("STUNNED", game.State.CardObjects[enemy].UntilEndOfTurnEffects);
            if (game.State.FocusPlayerId == "P2")
                await game.Act("P2", new PassFocusCommand());
            Assert.Equal("P1", game.State.FocusPlayerId);
        }
        else
        {
            // Keep a rune available even when the opening draws took several rounds.
            await game.Act("P1", new RecycleRuneCommand(ReadyRunes()[0].ObjectId));
        }

        var nextCard = game.State.PlayerZones["P1"].MainDeck[0];
        var nextRune = game.State.PlayerZones["P1"].RuneDeck.FirstOrDefault();
        await Play(new PlayCardCommand(Assert.IsType<string>(Hand(comet)), comet, [enemy]), 5);
        for (var pass = 0; pass < 2; pass++)
            await game.Act(Assert.IsType<string>(game.State.PriorityPlayerId), new PassPriorityCommand());
        Assert.Contains(enemy, game.State.PlayerZones["P2"].Graveyard);
        Assert.DoesNotContain(nextCard, game.State.PlayerZones["P1"].Hand);
        if (!draws)
            Assert.Contains(Assert.IsType<string>(nextRune), game.State.PlayerZones["P1"].RuneDeck);

        var triggers = game.State.StackItems.Where(item => item.SourceObjectId == source).Select(item => item.DeathObserver)
            .Concat(game.State.TriggerQueue.Where(item => item.SourceObjectId == source).Select(item => item.DeathObserver))
            .OfType<DeathObserverContext>();
        if (sameLocation)
        {
            var skill = Assert.Single(triggers);
            Assert.Equal(enemy, skill.Destroyed.ObjectId);
            await game.PassResponses();
            if (draws)
                Assert.Contains(nextCard, game.State.PlayerZones["P1"].Hand);
            else
            {
                Assert.Contains(nextRune!, game.State.PlayerZones["P1"].Base);
                Assert.True(game.State.CardObjects[nextRune!].IsExhausted);
            }
        }
        else
            Assert.Empty(triggers);
        await game.Replay();

        string? Hand(string cardNo) => game.State.PlayerZones["P1"].Hand
            .FirstOrDefault(id => game.State.CardObjects[id].CardNo == cardNo);

        CardObjectState[] ReadyRunes() => game.State.PlayerZones["P1"].Base
            .Select(id => game.State.CardObjects[id])
            .Where(rune => !rune.IsExhausted && rune.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        async Task Play(PlayCardCommand play, int mana, bool needsBlue = false)
        {
            var ready = ReadyRunes();
            var power = needsBlue ? ready.First(rune => rune.Tags.Contains("COLOR:blue", StringComparer.OrdinalIgnoreCase)) : null;
            var taps = ready.Where(rune => rune != power).Take(mana).Select(rune => $"TAP_RUNE:{rune.ObjectId}").ToArray();
            play = play with { OptionalCosts = power is null ? taps : [..taps, $"RECYCLE_RUNE:{power.ObjectId}"] };
            var quote = await game.Quote("P1", play);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act("P1", play);
        }
    }
}
