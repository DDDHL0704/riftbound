using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class UnitMovementLocationOpeningTests
{
    private const string Challenger = "UNL-105/219";
    private const string Faerie = "UNL-112/219";
    private const string Rearguard = "OGN·010/298";
    private const string Home = "OGN·276/298";
    private const string Away = "OGN·294/298";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChallengerCanOnlyMoveAWeakerEnemyAtItsArrivalLocation(bool enemyAtBattlefield)
    {
        var (game, source, enemies) = await Open(Challenger, 5, $"challenger-location-{enemyAtBattlefield}");
        var home = game.Battlefield("P1", Home);
        var away = game.Battlefield("P2", Away);
        if (enemyAtBattlefield)
        {
            await game.Act("P1", new EndTurnCommand());
            await game.MoveToUncontrolledBattlefield(enemies[0], home, "P2");
            await game.PassResponses();
            await game.Act("P2", new EndTurnCommand());
        }

        Assert.Contains(source, game.State.PlayerZones["P1"].Base);
        Assert.Null(game.State.PendingCardChoice);
        await game.Act("P1", new MoveUnitCommand(source, "BASE", $"BATTLEFIELD:{home}"));
        Assert.Equal(home, game.State.ObjectLocations[source].BattlefieldObjectId);
        if (enemyAtBattlefield)
        {
            var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
            Assert.Equal(enemies[0], Assert.Single(ChoiceIds(game)));
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [enemies[0]]));
            var request = game.State.PendingRuleChoice!.Request;
            Assert.Equal("MOVEMENT_DESTINATION", request.Kind);
            var destination = $"BATTLEFIELD:{away}";
            Assert.Equal(destination, Assert.Single(request.Options).Id);
            await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", [destination]));
            Assert.Equal(home, game.State.ObjectLocations[enemies[0]].BattlefieldObjectId);
            await game.PassResponses();
            Assert.Equal(away, game.State.ObjectLocations[enemies[0]].BattlefieldObjectId);
        }
        else
        {
            Assert.Null(game.State.PendingCardChoice);
            Assert.DoesNotContain(CommandTypes.ChooseCards, game.PromptFor("P1").EnabledActions());
            Assert.Contains(enemies[0], game.State.PlayerZones["P2"].Base);
        }

        Assert.Contains(enemies[1], game.State.PlayerZones["P2"].Base);
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FaerieOnlyOffersToMoveAnEnemyOnBattlefieldArrival(bool decline)
    {
        var (game, source, enemies) = await Open(Faerie, 2, $"faerie-location-{decline}");
        var home = game.Battlefield("P1", Home);
        Assert.Contains(source, game.State.PlayerZones["P1"].Base);
        Assert.Null(game.State.PendingCardChoice);
        await game.Act("P1", new MoveUnitCommand(source, "BASE", $"BATTLEFIELD:{home}"));
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(0, choice.RequiredCount);
        Assert.Equal(enemies.Order(), ChoiceIds(game).Order());
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, decline ? [] : [enemies[0]]));
        Assert.Contains(enemies[0], game.State.PlayerZones["P2"].Base);
        await game.PassResponses();
        Assert.Equal(decline ? null : home, game.State.ObjectLocations[enemies[0]].BattlefieldObjectId);
        Assert.Contains(enemies[1], game.State.PlayerZones["P2"].Base);

        if (decline)
        {
            while (game.State.FocusPlayerId is { } focus)
                await game.Act(focus, new PassFocusCommand());
            await game.PassResponses();
            await game.Round();
            // Poppy's legend has a hold trigger before the main phase opens.
            await game.PassResponses();
            await game.Act("P1", new MoveUnitCommand(source, "BATTLEFIELD", "BASE"));
            Assert.Contains(source, game.State.PlayerZones["P1"].Base);
            Assert.Null(game.State.PendingCardChoice);
            Assert.DoesNotContain(CommandTypes.ChooseCards, game.PromptFor("P1").EnabledActions());
        }

        await game.Replay();
    }

    private static IEnumerable<string> ChoiceIds(BattlefieldOpening game)
    {
        var candidate = Assert.Single(game.PromptFor("P1").Candidates!, action =>
            action.Enabled && action.Action == CommandTypes.ChooseCards);
        return Assert.Single(candidate.SelectionSteps!).Choices.Select(choice => choice.Id);
    }

    private static async Task<(BattlefieldOpening Game, string Source, string[] Enemies)> Open(
        string card, int mana, string room)
    {
        var game = await BattlefieldOpening.Start(room, Home, Away,
            p1Roles: ("UNL-203/219", "UNL-116/219"), p1MainCards: [card, card, card],
            p2MainCards: [Rearguard, Rearguard, Rearguard], catalog: await OfficialCardCatalog.LoadRuntimeAsync());
        for (var round = 0; round < 30 && (Hand("P1", card).Length == 0 ||
            Hand("P2", Rearguard).Length < 2 || Runes("P1").Count() < mana || Runes("P2").Count() < 4); round++)
            await game.Round();

        var source = Hand("P1", card).First();
        await Play("P1", source, card, mana);
        await game.Act("P1", new EndTurnCommand());
        var enemies = Hand("P2", Rearguard).Take(2).ToArray();
        Assert.Equal(2, enemies.Length);
        foreach (var enemy in enemies)
            await Play("P2", enemy, Rearguard, 2);
        await game.Act("P2", new EndTurnCommand());
        return (game, source, enemies);

        string[] Hand(string player, string cardNo) => game.State.PlayerZones[player].Hand
            .Where(id => game.State.CardObjects[id].CardNo == cardNo).ToArray();

        IEnumerable<string> Runes(string player) => game.State.PlayerZones[player].Base.Where(id =>
            game.State.CardObjects[id] is { IsExhausted: false } rune && rune.Tags.Contains(CardObjectTags.RuneCard));

        async Task Play(string player, string id, string cardNo, int cost)
        {
            var play = new PlayCardCommand(id, cardNo, [],
                OptionalCosts: Runes(player).Take(cost).Select(rune => $"TAP_RUNE:{rune}").ToArray(),
                Destination: "BASE");
            var quote = await game.Quote(player, play);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act(player, play);
            await game.PassResponses();
        }
    }
}
