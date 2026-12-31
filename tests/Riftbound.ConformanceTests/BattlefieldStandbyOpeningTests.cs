using System.Text.Json;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BattlefieldStandbyOpeningTests
{
    [Theory]
    [InlineData("OGN·278/298", 2)]
    [InlineData("OGN·278a/298", 2)]
    [InlineData("OGN·297/298", 1)]
    public async Task StandbyDestinationsCloseAtTheControlledBattlefieldsCapacity(string fieldCard, int capacity)
    {
        const string standbyCard = "OGN·135/298";
        var game = await BattlefieldOpening.Start($"standby-capacity-opening-{capacity}",
            "OGN·294/298", fieldCard, p1Roles: ("UNL-203/219", "UNL-116/219"),
            p1MainCards: [standbyCard, standbyCard, standbyCard],
            seed: BattlefieldOpening.EarlyDrawSeed);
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
            var hide = Assert.Single(game.PromptFor("P1").Candidates!,
                option => option.Action == CommandTypes.HideCard && option.Enabled);
            var source = hide.Sources!.First(option => game.State.CardObjects[option.Id].CardNo == standbyCard);
            Assert.Equal(destination, Assert.Single(hide.Destinations!).Id);
            var fee = Assert.Single(hide.OptionalCosts!, option => option.Id == "STANDBY_A");
            var runeId = recycle.Sources![0].Id;
            await game.Act("P1", new HideCardCommand(source.Id, standbyCard, destination, [fee.Id, $"RECYCLE_RUNE:{runeId}"]));

            Assert.True(game.State.CardObjects[source.Id].IsFaceDown);
            Assert.Equal(field, game.State.ObjectLocations[source.Id].BattlefieldObjectId);
            Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
            var hidden = Assert.Single(game.LatestEvents, e => e.Kind == "CARD_HIDDEN");
            Assert.DoesNotContain("cardNo", hidden.Payload.Keys);

            var ownerView = game.SnapshotFor("P1");
            var opponentView = game.SnapshotFor("P2");
            var ownerField = Assert.Single(ownerView.Table!.Battlefields, item => item.BattlefieldObjectId == field);
            var opponentField = Assert.Single(opponentView.Table!.Battlefields, item => item.BattlefieldObjectId == field);
            var ownerSlot = Assert.Single(ownerField.StandbySlots, item => item.ObjectId == source.Id);
            var opponentSlot = Assert.Single(opponentField.StandbySlots, item => item.SlotId == ownerSlot.SlotId);
            Assert.True(ownerSlot.Visible && ownerSlot.IsFaceDown);
            Assert.True(opponentSlot.IsFaceDown);
            Assert.False(opponentSlot.Visible);
            Assert.Null(opponentSlot.ObjectId);
            var owner = JsonSerializer.SerializeToElement(ownerView.Players["P1"]);
            var card = owner.GetProperty("objects").GetProperty(source.Id);
            Assert.Equal(standbyCard, card.GetProperty("cardNo").GetString());
            Assert.True(card.GetProperty("canInspectFaceDown").GetBoolean());
            Assert.DoesNotContain(source.Id, JsonSerializer.Serialize(opponentView), StringComparison.Ordinal);

            var live = GameEventObjectRefProjector.ProjectEvents(game.LatestEvents, game.State);
            var recoveredEvents = JsonSerializer.Deserialize<GameEvent[]>(JsonSerializer.Serialize(game.LatestEvents))!;
            var replay = MatchReplayRedactor.BuildSpectatorFrame(game.State.RoomId, game.State.Tick, 0,
                recoveredEvents, game.State);
            foreach (var events in new[] { live, replay.Events })
            {
                Assert.DoesNotContain(source.Id, JsonSerializer.Serialize(events), StringComparison.Ordinal);
                var placement = Assert.Single(events, item => item.Kind == "CARD_HIDDEN");
                Assert.Equal(field, placement.Payload["battlefieldObjectId"]?.ToString());
                var paid = Assert.Single(events, item => item.Kind == "COST_PAID");
                var recycled = Assert.Single(events, item => item.Kind == "RUNE_RECYCLED");
                var paymentId = Assert.IsType<string>(paid.Payload["paymentId"]);
                Assert.EndsWith(":HIDDEN", paymentId, StringComparison.Ordinal);
                Assert.Equal(paymentId, recycled.Payload["paymentId"]);
                Assert.Equal("HIDDEN", recycled.Payload["sourceObjectId"]?.ToString());
                Assert.DoesNotContain(runeId, JsonSerializer.Serialize(events));
            }
        }
        Assert.Equal(capacity, game.State.PlayerZones["P1"].Battlefields.Count(id =>
            game.State.CardObjects[id].IsFaceDown && game.State.ObjectLocations[id].BattlefieldObjectId == field));
        Assert.Equal(3 - capacity, HandCopies());
        Assert.DoesNotContain(CommandTypes.HideCard, game.PromptFor("P1").EnabledActions());
        await game.ReplayWithColdRestarts();

        int HandCopies() => game.State.PlayerZones["P1"].Hand.Count(id => game.State.CardObjects[id].CardNo == standbyCard);
    }
}
