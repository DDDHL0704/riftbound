using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldStandbyOpeningTests
{
    [Theory]
    [InlineData("OGN·278/298", 2)]
    [InlineData("OGN·297/298", 1)]
    public async Task StandbyDestinationsCloseAtTheControlledBattlefieldsCapacity(string fieldCard, int capacity)
    {
        const string standbyCard = "OGN·135/298";
        var game = await BattlefieldOpening.Start($"standby-capacity-opening-{capacity}",
            "OGN·294/298", fieldCard, p1Roles: ("UNL-203/219", "UNL-116/219"),
            p1MainCards: [standbyCard, standbyCard, standbyCard]);
        var field = game.Battlefield("P2", fieldCard);
        var destination = $"BATTLEFIELD:{field}";
        var anchor = await game.PlayUnitToBase();
        await game.Round();
        Assert.DoesNotContain(CommandTypes.HideCard, game.PromptFor("P1").EnabledActions());
        for (var round = 0; round < 33 && HandCopies() < 3; round++)
            await game.Round();
        Assert.Equal(3, HandCopies());

        await game.MoveToUncontrolledBattlefield(anchor, field);
        await game.PassResponses();
        for (var slot = 0; slot < capacity; slot++)
        {
            var recycle = Assert.Single(game.PromptFor("P1").Candidates!,
                option => option.Action == CommandTypes.RecycleRune && option.Enabled);
            await game.Act("P1", new RecycleRuneCommand(recycle.Sources![0].Id));
            var hide = Assert.Single(game.PromptFor("P1").Candidates!,
                option => option.Action == CommandTypes.HideCard && option.Enabled);
            var source = hide.Sources!.First(option => game.State.CardObjects[option.Id].CardNo == standbyCard);
            Assert.Equal(destination, Assert.Single(hide.Destinations!).Id);
            var fee = Assert.Single(hide.OptionalCosts!, option => option.Id == "STANDBY_A");
            await game.Act("P1", new HideCardCommand(source.Id, standbyCard, destination, [fee.Id]));

            Assert.True(game.State.CardObjects[source.Id].IsFaceDown);
            Assert.Equal(field, game.State.ObjectLocations[source.Id].BattlefieldObjectId);
            Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
            var hidden = Assert.Single(game.LatestEvents, e => e.Kind == "CARD_HIDDEN");
            Assert.DoesNotContain("cardNo", hidden.Payload.Keys);
        }
        Assert.Equal(capacity, game.State.PlayerZones["P1"].Battlefields.Count(id =>
            game.State.CardObjects[id].IsFaceDown && game.State.ObjectLocations[id].BattlefieldObjectId == field));
        Assert.Equal(3 - capacity, HandCopies());
        Assert.DoesNotContain(CommandTypes.HideCard, game.PromptFor("P1").EnabledActions());
        await game.Replay();

        int HandCopies() => game.State.PlayerZones["P1"].Hand.Count(id => game.State.CardObjects[id].CardNo == standbyCard);
    }
}
