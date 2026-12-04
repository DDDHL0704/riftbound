using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class AmbushTrapOpeningTests
{
    private const string Trap = "RAD·108/167";
    private const string Anchor = "OGN·175/298";
    private const string Standby = "OGN·135/298";
    private const string Stairs = "OGN·276/298";
    private const string Barracks = "OGN·294/298";

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    public async Task DeploymentAddsOneStandbySlotOnlyAtItsControlledBattlefield(bool sameBattlefield, int capacity)
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var game = await BattlefieldOpening.Start($"ambush-trap-opening-{sameBattlefield}", Stairs, Barracks,
            p1Roles: ("UNL-201/219", "UNL-119/219"),
            p1MainCards: [Trap, Trap, Trap, Anchor, Anchor, Anchor, Standby, Standby, Standby], catalog: catalog);
        var controlled = game.Battlefield("P1", Stairs);
        var deployedAt = sameBattlefield ? controlled : game.Battlefield("P2", Barracks);
        var destination = $"BATTLEFIELD:{controlled}";

        // Wait for the whole set before any turn-start Hold can score points.
        for (var round = 0; round < 34 && (Hand(Trap).Length == 0 || Hand(Anchor).Length == 0
            || Hand(Standby).Length < 3 || ReadyRunes().Length < 4); round++)
            await game.Round();
        var trap = Hand(Trap).First();
        var anchor = Hand(Anchor).First();
        Assert.Equal(3, Hand(Standby).Length);
        Assert.DoesNotContain(CommandTypes.HideCard, game.PromptFor("P1").EnabledActions());

        var deployment = new PlayCardCommand(trap, Trap, [], Destination: $"BATTLEFIELD:{deployedAt}",
            OptionalCosts: [$"TAP_RUNE:{ReadyRunes()[0]}"]);
        Assert.False((await game.Quote("P1", deployment with { Destination = "BASE" })).CanPay);
        await PayAndPlay(deployment);
        await game.PassResponses();
        Assert.Equal(deployedAt, game.State.ObjectLocations[trap].BattlefieldObjectId);
        Assert.DoesNotContain(CommandTypes.HideCard, game.PromptFor("P1").EnabledActions());

        await PayAndPlay(new PlayCardCommand(anchor, Anchor, [], Destination: "BASE",
            OptionalCosts: ReadyRunes().Take(3).Select(rune => $"TAP_RUNE:{rune}").ToArray()));
        await game.PassResponses();
        await game.Round();
        await game.MoveToUncontrolledBattlefield(anchor, controlled);
        await game.PassResponses();
        Assert.Equal("P1", game.State.BattlefieldStates[controlled].ControllerId);

        for (var slot = 0; slot < capacity; slot++)
        {
            var prompt = game.PromptFor("P1");
            var hide = Assert.Single(prompt.Candidates!, action => action.Enabled && action.Action == CommandTypes.HideCard);
            var source = hide.Sources!.First(card => game.State.CardObjects[card.Id].CardNo == Standby);
            Assert.Equal(destination, Assert.Single(hide.Destinations!).Id);
            var fee = Assert.Single(hide.OptionalCosts!, cost => cost.Id == "STANDBY_A");
            var recycle = Assert.Single(prompt.Candidates!, action => action.Enabled && action.Action == CommandTypes.RecycleRune);
            var rune = recycle.Sources![0].Id;

            await game.Act("P1", new HideCardCommand(source.Id, Standby, destination, [fee.Id, $"RECYCLE_RUNE:{rune}"]));
            var location = game.State.ObjectLocations[source.Id];
            Assert.Equal(controlled, location.BattlefieldObjectId);
            Assert.True(game.State.CardObjects[source.Id].IsFaceDown);
            Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
            Assert.DoesNotContain("cardNo", Assert.Single(game.LatestEvents, e => e.Kind == "CARD_HIDDEN").Payload.Keys);
            Assert.DoesNotContain(source.Id, JsonSerializer.Serialize(game.SnapshotFor("P2")), StringComparison.Ordinal);
        }
        Assert.Equal(3 - capacity, Hand(Standby).Length);
        Assert.DoesNotContain(CommandTypes.HideCard, game.PromptFor("P1").EnabledActions());
        var opposingField = Assert.Single(game.SnapshotFor("P2").Table!.Battlefields,
            field => field.BattlefieldObjectId == controlled);
        Assert.Equal(capacity, opposingField.StandbySlots.Count);
        Assert.All(opposingField.StandbySlots, slot =>
        {
            Assert.True(slot.IsFaceDown);
            Assert.False(slot.Visible);
            Assert.Null(slot.ObjectId);
        });

        if (sameBattlefield)
            await game.RestoreFromJournal();
        await game.Replay();

        string[] Hand(string cardNo) => game.State.PlayerZones["P1"].Hand
            .Where(id => game.State.CardObjects[id].CardNo == cardNo).ToArray();

        string[] ReadyRunes() => game.State.PlayerZones["P1"].Base
            .Where(id => !game.State.CardObjects[id].IsExhausted
                && game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        async Task PayAndPlay(PlayCardCommand play)
        {
            var quote = await game.Quote("P1", play);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act("P1", play);
        }
    }
}
