using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldPassiveOpeningTests
{
    [Fact]
    public async Task BlackMarketLetsEachTurnPlayerPayForOneDrawWithoutControl()
    {
        const string marketCard = "RAD·158/167";
        const string ability = P4ActivatedAbilityCatalog.BlackMarketAbilityId;
        var game = await BattlefieldOpening.Start("black-market-opening", "OGN·294/298", marketCard);
        var market = game.Battlefield("P2", marketCard);
        foreach (var player in new[] { "P1", "P2" })
        {
            Assert.Null(game.State.BattlefieldStates[market].ControllerId);
            var runes = game.State.PlayerZones[player].Base
                .Where(id => game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).Take(2).ToArray();
            Assert.Equal(2, runes.Length);
            foreach (var rune in runes)
                await game.Act(player, new RecycleRuneCommand(rune));

            Assert.Contains(ability, JsonSerializer.Serialize(game.PromptFor(player)), StringComparison.Ordinal);
            var before = game.State.PlayerZones[player].Hand;
            await game.Act(player, new ActivateAbilityCommand(market, ability, []));
            Assert.Equal(0, game.State.RunePools[player].TotalPower);
            Assert.Equal(before, game.State.PlayerZones[player].Hand);
            Assert.Equal(market, Assert.Single(game.State.StackItems).SourceObjectId);
            await game.PassResponses();
            Assert.Equal(before.Count + 1, game.State.PlayerZones[player].Hand.Count);
            Assert.DoesNotContain(ability, JsonSerializer.Serialize(game.PromptFor(player)), StringComparison.Ordinal);
            await game.Act(player, new EndTurnCommand());
        }
        await game.Replay();
    }

    [Theory]
    [InlineData("RAD·164/167")]
    [InlineData("RAD·184/167")]
    public async Task HeroAndBulwarkMightApplyOnlyWhileAtTheirRespectiveBattlefields(string hallCard)
    {
        const string templeCard = "VEN·159", vex = "UNL-055/219";
        var game = await BattlefieldOpening.Start("hall-temple-opening", hallCard, templeCard,
            p1Roles: ("UNL-232/219", vex));
        var hall = game.Battlefield("P1", hallCard);
        var temple = game.Battlefield("P2", templeCard);
        await game.Round();
        await game.Round();
        var runes = game.State.PlayerZones["P1"].Base
            .Where(id => game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();
        foreach (var rune in runes.Take(5))
            await game.Act("P1", new TapRuneCommand(rune));
        var green = runes.First(id => game.State.CardObjects[id].Tags.Contains("COLOR:green", StringComparer.OrdinalIgnoreCase));
        await game.Act("P1", new RecycleRuneCommand(green));

        var hero = Assert.Single(game.State.PlayerZones["P1"].ChampionZone);
        var play = new PlayCardCommand(hero, vex, [], Destination: "BASE");
        Assert.True((await game.Quote("P1", play)).CanPay);
        await game.Act("P1", play);
        await game.PassResponses();

        Assert.DoesNotContain(game.State.ContinuousEffects,
            e => e.TargetObjectId == hero && (e.SourceObjectId == hall || e.SourceObjectId == temple));
        await game.Round();
        await game.MoveToUncontrolledBattlefield(hero, hall);
        Assert.Equal(1, Assert.Single(game.State.ContinuousEffects,
            e => e.TargetObjectId == hero && e.SourceObjectId == hall).PowerDelta);
        await game.Round();
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(Assert.Single(game.State.PlayerZones["P1"].LegendZone), choice.SourceObjectId);
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, []));
        await game.Act("P1", new MoveUnitCommand(hero, "BATTLEFIELD", "BASE"));
        Assert.DoesNotContain(game.State.ContinuousEffects,
            e => e.TargetObjectId == hero && e.SourceObjectId == hall);
        await game.Round();
        await game.MoveToUncontrolledBattlefield(hero, temple);
        Assert.Equal(1, Assert.Single(game.State.ContinuousEffects,
            e => e.TargetObjectId == hero && e.SourceObjectId == temple).PowerDelta);
        Assert.DoesNotContain(game.State.ContinuousEffects,
            e => e.TargetObjectId == hero && e.SourceObjectId == hall);
        await game.ReplayWithColdRestarts();
    }
}
