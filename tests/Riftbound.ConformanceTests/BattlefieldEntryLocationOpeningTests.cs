using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldEntryLocationOpeningTests
{
    [Fact]
    public async Task GuardianGrantsAnAdditionalBoonOnlyToFriendsAtItsBattlefieldEntry()
    {
        const string guardian = "OGN·223/298", poro = "OGN·210/298", fieldCard = "OGN·297/298";
        var game = await BattlefieldOpening.Start("guardian-battlefield-entry-opening", fieldCard, "OGN·276/298",
            p1Roles: ("UNL-203/219", "UNL-116/219"), p1MainCards: [guardian, guardian, guardian, poro, poro, poro]);
        var field = game.Battlefield("P1", fieldCard);
        for (var round = 0; round < 33
            && (Hand(game, guardian).Length < 2 || Hand(game, poro).Length < 2 || ReadyRunes(game).Length < 7); round++)
            await game.Round();

        var allies = Hand(game, poro);
        Assert.True(allies.Length >= 2);
        await Play(game, allies[0], poro, "BASE", "yellow");
        await game.PassResponses();
        await Play(game, allies[1], poro, "BASE", "yellow");
        await game.PassResponses();
        await game.Round();
        await game.MoveToUncontrolledBattlefield(allies[0], field);
        await game.PassResponses();
        Assert.Equal("P1", game.State.BattlefieldStates[field].ControllerId);

        var guardians = Hand(game, guardian);
        Assert.True(guardians.Length >= 2);
        await Play(game, guardians[0], guardian, "BASE", "yellow");
        Assert.Equal(0, Boons(guardians[0]));
        await game.PassResponses();
        Assert.Equal(1, Boons(guardians[0]));
        Assert.Equal(0, Boons(allies[0]));
        Assert.Equal(0, Boons(allies[1]));

        await game.Round();
        await game.PassResponses();
        await Play(game, guardians[1], guardian, $"BATTLEFIELD:{field}", "yellow");
        Assert.Equal(0, Boons(guardians[1]));
        Assert.Equal(0, Boons(allies[0]));
        await game.PassResponses();
        Assert.Equal(1, Boons(guardians[1]));
        Assert.Equal(1, Boons(allies[0]));
        Assert.Equal(0, Boons(allies[1]));
        Assert.Equal(1, Boons(guardians[0]));
        await game.Replay();

        int Boons(string id) => game.State.CardObjects[id].BoonCount;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BlitzcrankOffersThePullOnlyWhenPlayedAtABattlefield(bool pullEnemy)
    {
        const string blitzcrank = "OGN·067/298", fieldCard = "OGN·297/298";
        var game = await BattlefieldOpening.Start($"blitzcrank-battlefield-entry-opening-{pullEnemy}", fieldCard, "OGN·276/298",
            p1Roles: ("OGN·261/298", "OGN·238/298"), p1MainCards: [blitzcrank, blitzcrank, blitzcrank]);
        var field = game.Battlefield("P1", fieldCard);
        var ally = await game.PlayUnitToBase();
        await game.Act("P1", new EndTurnCommand());
        var enemy = await game.PlayUnitToBase("P2");
        await game.Act("P2", new EndTurnCommand());

        for (var round = 0; round < 33 && (Hand(game, blitzcrank).Length < 2 || ReadyRunes(game).Length < 6); round++)
            await game.Round();

        var copies = Hand(game, blitzcrank);
        Assert.True(copies.Length >= 2);
        await game.MoveToUncontrolledBattlefield(ally, field);
        await game.PassResponses();
        await Play(game, copies[0], blitzcrank, "BASE", "green");
        await game.PassResponses();
        Assert.Null(game.State.PendingCardChoice);
        Assert.Contains(copies[0], game.State.PlayerZones["P1"].Base);
        Assert.Contains(enemy, game.State.PlayerZones["P2"].Base);

        await game.Round();
        await Play(game, copies[1], blitzcrank, $"BATTLEFIELD:{field}", "green");
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(copies[1], choice.SourceObjectId);
        Assert.Equal(0, choice.RequiredCount);
        Assert.Equal(enemy, Assert.Single(choice.LegalObjectIds));
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, pullEnemy ? [enemy] : []));
        Assert.Contains(enemy, game.State.PlayerZones["P2"].Base);
        if (pullEnemy)
        {
            for (var pass = 0; pass < 2; pass++)
            {
                var priority = Assert.IsType<string>(game.State.PriorityPlayerId);
                await game.Act(priority, new PassPriorityCommand());
            }
            Assert.Equal(field, game.State.ObjectLocations[enemy].BattlefieldObjectId);
            Assert.Equal("P2", game.State.CardObjects[enemy].ControllerId);
        }
        else
        {
            Assert.Empty(game.State.StackItems);
            Assert.Equal(field, game.State.ObjectLocations[copies[1]].BattlefieldObjectId);
            var score = game.State.PlayerScores["P1"];
            await game.Round();
            Assert.Equal(score + 1, game.State.PlayerScores["P1"]);
            var hold = Assert.Single(game.State.StackItems);
            Assert.Equal(copies[1], hold.SourceObjectId);
            Assert.Equal("HOLD_RETURN_SELF", hold.EffectKind);
            Assert.Equal(field, game.State.ObjectLocations[copies[1]].BattlefieldObjectId);
            await game.PassResponses();
            Assert.Contains(copies[1], game.State.PlayerZones["P1"].Hand);
            Assert.Contains(copies[0], game.State.PlayerZones["P1"].Base);
            Assert.Contains(enemy, game.State.PlayerZones["P2"].Base);
        }
        await game.Replay();
    }

    private static string[] Hand(BattlefieldOpening game, string card) => game.State.PlayerZones["P1"].Hand
        .Where(id => game.State.CardObjects[id].CardNo == card).ToArray();

    private static CardObjectState[] ReadyRunes(BattlefieldOpening game) => game.State.PlayerZones["P1"].Base
        .Select(id => game.State.CardObjects[id]).Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard))
        .ToArray();

    private static async Task Play(BattlefieldOpening game, string id, string card, string destination, string trait)
    {
        var play = new PlayCardCommand(id, card, [], Destination: destination);
        var cost = Assert.IsType<PlayCostBreakdownDto>((await game.Quote("P1", play)).Cost);
        var runes = ReadyRunes(game);
        var powerRune = cost.PrintedPower == 0 ? null
            : runes.First(rune => rune.Tags.Contains($"COLOR:{trait}", StringComparer.OrdinalIgnoreCase));
        var taps = runes.Where(rune => rune != powerRune).Take(cost.MissingMana)
            .Select(rune => $"TAP_RUNE:{rune.ObjectId}").ToArray();
        play = play with { OptionalCosts = powerRune is null ? taps : [..taps, $"RECYCLE_RUNE:{powerRune.ObjectId}"] };
        var quote = await game.Quote("P1", play);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act("P1", play);
    }
}
