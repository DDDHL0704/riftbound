using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class ReturnToBaseLocationOpeningTests
{
    private const string Raider = "OGN·191/298";
    private const string BattleOrFlight = "OGN·168/298";

    [Theory]
    [InlineData(Raider, false)]
    [InlineData(Raider, true)]
    [InlineData(BattleOrFlight, false)]
    public async Task TheEffectMovesAnEnemyFromItsBattlefieldToItsOwnBase(string card, bool enterAtBattlefield)
    {
        const string poro = "OGN·052/298", homeField = "OGN·276/298", enemyField = "OGN·294/298";
        var isRaider = card == Raider;
        var mana = isRaider ? 5 : 2;
        var game = await BattlefieldOpening.Start($"return-to-base-{card}-{enterAtBattlefield}",
            homeField, enemyField, p1Roles: ("OGN·259/298", "OGN·205/298"),
            p1MainCards: [card, card, card, poro, poro, poro]);
        var home = game.Battlefield("P1", homeField);
        var away = game.Battlefield("P2", enemyField);
        await game.Act("P1", new EndTurnCommand());
        var enemy = await game.PlayUnitToBase("P2");
        await game.Act("P2", new EndTurnCommand());

        for (var round = 0; round < 33 && (Hand(card) is null || Hand(poro) is null || ReadyRunes().Length < 5); round++)
            await game.Round();

        var friend = Assert.IsType<string>(Hand(poro));
        var allyPlay = new PlayCardCommand(friend, poro, [], OptionalCosts: Taps(2), Destination: "BASE");
        var allyQuote = await game.Quote("P1", allyPlay);
        Assert.True(allyQuote.CanPay, allyQuote.Message);
        await game.Act("P1", allyPlay);
        await game.PassResponses();
        await game.Act("P1", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(enemy, away, "P2");
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());

        if (enterAtBattlefield)
        {
            await game.MoveToUncontrolledBattlefield(friend, home);
            await game.PassResponses();
        }

        var source = Assert.IsType<string>(Hand(card));
        var destination = enterAtBattlefield ? $"BATTLEFIELD:{home}" : "BASE";
        var play = isRaider
            ? new PlayCardCommand(source, card, [], OptionalCosts: Taps(mana), Destination: destination)
            : new PlayCardCommand(source, card, [enemy], OptionalCosts: Taps(mana));
        if (!isRaider)
            Assert.False((await game.Quote("P1", play with { TargetObjectIds = [friend] })).CanPay);

        var quote = await game.Quote("P1", play);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act("P1", play);
        if (isRaider)
        {
            Assert.Equal(enterAtBattlefield ? home : null, game.State.ObjectLocations[source].BattlefieldObjectId);
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Equal(source, choice.SourceObjectId);
            var action = Assert.Single(game.PromptFor("P1").Candidates!,
                candidate => candidate.Enabled && candidate.Action == CommandTypes.ChooseCards);
            var targets = Assert.Single(action.SelectionSteps!).Choices.Select(option => option.Id);
            Assert.Contains(enemy, targets);
            Assert.Equal(enterAtBattlefield, targets.Contains(friend));
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [enemy]));
        }

        Assert.Equal(away, game.State.ObjectLocations[enemy].BattlefieldObjectId);
        await game.PassResponses();
        Assert.Contains(enemy, game.State.PlayerZones["P2"].Base);
        Assert.Equal("P2", game.State.CardObjects[enemy].ControllerId);
        Assert.Contains(game.Events, evt => evt.Kind == "UNIT_MOVED_TO_BASE"
            && Equals(enemy, evt.Payload.GetValueOrDefault("targetObjectId")));
        await game.Replay();

        string? Hand(string cardNo) => game.State.PlayerZones["P1"].Hand
            .FirstOrDefault(id => game.State.CardObjects[id].CardNo == cardNo);

        string[] ReadyRunes() => game.State.PlayerZones["P1"].Base.Where(id =>
            !game.State.CardObjects[id].IsExhausted && game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        string[] Taps(int count) => ReadyRunes().Take(count).Select(id => $"TAP_RUNE:{id}").ToArray();
    }
}
