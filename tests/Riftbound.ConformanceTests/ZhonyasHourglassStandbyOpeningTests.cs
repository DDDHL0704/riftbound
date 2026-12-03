using System.Text.Json;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class ZhonyasHourglassStandbyOpeningTests
{
    [Fact]
    public async Task StandbyHourglassIsPublicAtItsBattlefieldAndReplacesLethalDamage()
    {
        const string hourglass = "OGN·077/298", damageSpell = "OGN·024/298", fieldCard = "OGN·297/298";
        var game = await BattlefieldOpening.Start("hourglass-standby-opening", "OGN·294/298", fieldCard,
            p1Roles: ("SFD·193/221", "SFD·054/221"), p1MainCards: [hourglass, hourglass, hourglass],
            p2MainCards: [damageSpell, damageSpell, damageSpell]);
        var field = game.Battlefield("P2", fieldCard);
        var destination = $"BATTLEFIELD:{field}";
        var ally = await game.PlayUnitToBase();
        await game.Round();
        for (var round = 0; round < 32 && (InHand("P1", hourglass) is null || InHand("P2", damageSpell) is null); round++)
            await game.Round();
        var gear = Assert.IsType<string>(InHand("P1", hourglass));
        var spell = Assert.IsType<string>(InHand("P2", damageSpell));

        await game.MoveToUncontrolledBattlefield(ally, field);
        await game.PassResponses();
        var prompt = game.PromptFor("P1");
        var hide = Assert.Single(prompt.Candidates!, option => option.Enabled && option.Action == CommandTypes.HideCard);
        Assert.Contains(hide.Sources!, source => source.Id == gear);
        Assert.Equal(destination, Assert.Single(hide.Destinations!).Id);
        var fee = Assert.Single(hide.OptionalCosts!, option => option.Id == "STANDBY_A");
        var recycle = Assert.Single(prompt.Candidates!, option => option.Enabled && option.Action == CommandTypes.RecycleRune);
        await game.Act("P1", new HideCardCommand(gear, hourglass, destination,
            [fee.Id, "RECYCLE_RUNE:" + recycle.Sources![0].Id]));

        var ownerSlot = Assert.Single(ProjectedField(game.SnapshotFor("P1")).StandbySlots);
        Assert.Equal(gear, ownerSlot.ObjectId);
        var opponent = game.SnapshotFor("P2");
        var hiddenSlot = Assert.Single(ProjectedField(opponent).StandbySlots);
        Assert.True(hiddenSlot.IsFaceDown);
        Assert.False(hiddenSlot.Visible);
        Assert.Null(hiddenSlot.ObjectId);
        Assert.DoesNotContain(gear, JsonSerializer.Serialize(opponent), StringComparison.Ordinal);
        Assert.DoesNotContain(gear, JsonSerializer.Serialize(game.PromptFor("P2")), StringComparison.Ordinal);
        var hiddenEvents = GameEventObjectRefProjector.ProjectEvents(game.LatestEvents, game.State);
        var hidePayment = Assert.Single(hiddenEvents, entry => entry.Kind == "COST_PAID");
        Assert.EndsWith(":HIDDEN", Assert.IsType<string>(hidePayment.Payload["paymentId"]), StringComparison.Ordinal);
        Assert.DoesNotContain(gear, JsonSerializer.Serialize(hiddenEvents), StringComparison.Ordinal);

        await game.Round();
        var play = new PlayCardCommand(gear, hourglass, [], Destination: destination);
        var quote = await game.Quote("P1", play);
        Assert.True(quote.CanPay, quote.Message);
        Assert.Equal(0, quote.Cost!.Mana);
        Assert.Equal(0, quote.Cost.GenericPower);
        Assert.Empty(quote.Cost.PowerByTrait);
        await game.Act("P1", play);
        await game.PassResponses();
        Assert.Contains(game.Events, entry => entry.Kind == "CARD_REVEALED" && Equals(entry.Payload["sourceObjectId"], gear));
        var landed = Assert.Single(game.Events, entry => entry.Kind == "EQUIPMENT_PLAYED_TO_BATTLEFIELD");
        Assert.Equal(field, landed.Payload["battlefieldObjectId"]);
        Assert.Equal(new("P1", "BATTLEFIELD", field), game.State.ObjectLocations[gear]);

        // The web can render the equipment from the public object location without treating it as a unit.
        foreach (var viewer in new[] { "P1", "P2" })
        {
            var snapshot = game.SnapshotFor(viewer);
            Assert.Empty(ProjectedField(snapshot).StandbySlots);
            Assert.DoesNotContain(gear, ProjectedField(snapshot).OccupantObjectIds);
            Assert.Contains(gear, snapshot.Table!.Players.Single(player => player.PlayerId == "P1").Zones.Battlefields);
            var projected = JsonSerializer.SerializeToElement(snapshot.Players["P1"]).GetProperty("objects").GetProperty(gear);
            Assert.Equal(hourglass, projected.GetProperty("cardNo").GetString());
            Assert.Equal("P1", projected.GetProperty("controllerId").GetString());
            Assert.False(projected.GetProperty("isFaceDown").GetBoolean());
            Assert.Contains(CardObjectTags.EquipmentCard, projected.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()));
            var location = projected.GetProperty("location");
            Assert.Equal("BATTLEFIELD", location.GetProperty("zone").GetString());
            Assert.Equal(field, location.GetProperty("battlefieldObjectId").GetString());
        }

        await game.Act("P1", new EndTurnCommand());
        var runes = game.State.PlayerZones["P2"].Base
            .Where(id => game.State.CardObjects[id].Tags.Contains(CardObjectTags.RuneCard)
                && !game.State.CardObjects[id].IsExhausted)
            .ToArray();
        var redRune = runes.First(id => game.State.CardObjects[id].Tags.Contains("COLOR:red", StringComparer.OrdinalIgnoreCase));
        var taps = runes.Where(id => id != redRune).Take(3).Select(id => "TAP_RUNE:" + id);
        var lethal = new PlayCardCommand(spell, damageSpell, [ally], OptionalCosts: [..taps, "RECYCLE_RUNE:" + redRune]);
        var lethalQuote = await game.Quote("P2", lethal);
        Assert.True(lethalQuote.CanPay, lethalQuote.Message);
        await game.Act("P2", lethal);
        await game.PassResponses();

        Assert.Contains(game.Events, entry => entry.Kind == "DAMAGE_APPLIED"
            && Equals(entry.Payload["sourceObjectId"], spell) && Equals(entry.Payload["targetObjectId"], ally));
        Assert.Contains(game.Events, entry => entry.Kind == "EQUIPMENT_DESTROYED" && Equals(entry.Payload["targetObjectId"], gear));
        Assert.Contains(game.Events, entry => entry.Kind == "UNIT_RECALLED_TO_BASE" && Equals(entry.Payload["targetObjectId"], ally));
        Assert.DoesNotContain(game.Events, entry => entry.Kind == "UNIT_DESTROYED" && Equals(entry.Payload["targetObjectId"], ally));
        Assert.Equal("GRAVEYARD", game.State.ObjectLocations[gear].Zone);
        Assert.Equal("BASE", game.State.ObjectLocations[ally].Zone);
        Assert.Equal(0, game.State.CardObjects[ally].Damage);
        Assert.True(game.State.CardObjects[ally].IsExhausted);
        await game.Replay();

        string? InHand(string player, string card) => game.State.PlayerZones[player].Hand.FirstOrDefault(id =>
            game.State.CardObjects[id].CardNo == card);

        SnapshotTableBattlefieldDto ProjectedField(SnapshotDto snapshot) =>
            snapshot.Table!.Battlefields.Single(candidate => candidate.BattlefieldObjectId == field);
    }
}
