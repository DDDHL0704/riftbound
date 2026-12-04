using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class VexStunMovementOpeningTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task VexMayMoveOnlyToTheBattlefieldWhereSheStunnedAnEnemy(
        bool vexAtBattlefield, bool enemyAtBattlefield, bool accept)
    {
        const string vexCard = "UNL-055/219", stunCard = "OGN·050/298";
        const string homeCard = "OGN·276/298", awayCard = "OGN·297/298";
        var game = await BattlefieldOpening.Start($"vex-stun-{vexAtBattlefield}-{enemyAtBattlefield}-{accept}",
            homeCard, awayCard, p1Roles: ("UNL-189/219", "UNL-082/219"),
            p1MainCards: [vexCard, vexCard, vexCard, stunCard, stunCard, stunCard]);
        await game.Act("P1", new EndTurnCommand());
        var enemy = await game.PlayUnitToBase("P2");
        await game.Act("P2", new EndTurnCommand());
        for (var round = 0; round < 30 && (InHand(vexCard) is null || InHand(stunCard) is null
            || ReadyRunes().Length < 9); round++)
            await game.Round();

        var vex = Assert.IsType<string>(InHand(vexCard));
        var stun = Assert.IsType<string>(InHand(stunCard));
        var home = game.Battlefield("P1", homeCard);
        var away = game.Battlefield("P2", awayCard);
        await Play(new PlayCardCommand(vex, vexCard, [], Destination: "BASE"), 5);
        await game.PassResponses();
        await game.Act("P1", new EndTurnCommand());
        if (enemyAtBattlefield)
            await game.MoveToUncontrolledBattlefield(enemy, away, "P2");
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());
        if (vexAtBattlefield)
            await game.MoveToUncontrolledBattlefield(vex, home);
        await game.PassResponses();

        var origin = game.State.ObjectLocations[vex].BattlefieldObjectId;
        var exhausted = game.State.CardObjects[vex].IsExhausted;
        Assert.Equal(vexAtBattlefield ? home : null, origin);
        await Play(new PlayCardCommand(stun, stunCard, [enemy]), 2);
        var priority = Assert.IsType<string>(game.State.PriorityPlayerId);
        await game.Act(priority, new PassPriorityCommand());
        await game.Act(Assert.IsType<string>(game.State.PriorityPlayerId), new PassPriorityCommand());
        Assert.Contains("STUNNED", game.State.CardObjects[enemy].UntilEndOfTurnEffects);
        Assert.Equal(origin, game.State.ObjectLocations[vex].BattlefieldObjectId);

        if (enemyAtBattlefield)
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            var action = Assert.Single(game.PromptFor("P1").Candidates!, candidate =>
                candidate.Enabled && candidate.Action == CommandTypes.ChooseCards);
            Assert.Equal(vex, Assert.Single(Assert.Single(action.SelectionSteps!).Choices).Id);
            Assert.Equal(0, choice.RequiredCount);
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, accept ? [vex] : []));
            if (accept)
            {
                var skill = Assert.Single(game.State.StackItems);
                Assert.Equal(vex, skill.SourceObjectId);
                Assert.Equal(away, skill.FieldContext!.StunObserver!.Battlefield!.ObjectId);
                Assert.Equal(origin, game.State.ObjectLocations[vex].BattlefieldObjectId);
            }
        }
        else
            Assert.Null(game.State.PendingCardChoice);

        await game.PassResponses();
        Assert.Equal(accept ? away : origin, game.State.ObjectLocations[vex].BattlefieldObjectId);
        Assert.Equal(exhausted, game.State.CardObjects[vex].IsExhausted);
        await game.Replay();

        string? InHand(string card) => game.State.PlayerZones["P1"].Hand
            .FirstOrDefault(id => game.State.CardObjects[id].CardNo == card);

        CardObjectState[] ReadyRunes() => game.State.PlayerZones["P1"].Base.Select(id => game.State.CardObjects[id])
            .Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        async Task Play(PlayCardCommand command, int mana)
        {
            var runes = ReadyRunes();
            var green = runes.First(rune => rune.Tags.Contains("COLOR:green"));
            var taps = runes.Where(rune => rune.ObjectId != green.ObjectId).Take(mana)
                .Select(rune => $"TAP_RUNE:{rune.ObjectId}");
            command = command with { OptionalCosts = [.. taps, $"RECYCLE_RUNE:{green.ObjectId}"] };
            var quote = await game.Quote("P1", command);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act("P1", command);
        }
    }
}
