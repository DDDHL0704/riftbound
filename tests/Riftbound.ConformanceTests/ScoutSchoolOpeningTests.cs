using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class ScoutSchoolOpeningTests
{
    [Fact]
    public async Task ScoutSchoolAddsDormantEquipmentOnlyAfterAStandbyCardIsPlacedHere()
    {
        const string school = "RAD·157/167", ordinary = "OGN·297/298", standby = "OGN·135/298", poro = "OGN·210/298";
        var game = await BattlefieldOpening.Start("scout-school-opening", ordinary, school,
            p1Roles: ("UNL-203/219", "UNL-116/219"), p1MainCards: [standby, standby, standby, poro, poro, poro]);
        var schoolId = game.Battlefield("P2", school);
        var ordinaryId = game.Battlefield("P1", ordinary);
        for (var round = 0; round < 34 && (HandCopies(poro).Length < 2 || HandCopies(standby).Length < 2); round++)
            await game.Round();
        var units = HandCopies(poro).Take(2).ToArray();
        Assert.Equal(2, units.Length);
        foreach (var unit in units)
        {
            var runes = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Enabled && c.Action == CommandTypes.TapRune).Sources!;
            var taps = runes.Take(2).Select(rune => "TAP_RUNE:" + rune.Id).ToArray();
            var play = new PlayCardCommand(unit, poro, [], OptionalCosts: taps, Destination: "BASE");
            Assert.True((await game.Quote("P1", play)).CanPay);
            await game.Act("P1", play);
            await game.PassResponses();
            await game.Round();
        }

        await game.MoveToUncontrolledBattlefield(units[0], schoolId);
        await game.PassResponses();
        await game.MoveToUncontrolledBattlefield(units[1], ordinaryId);
        await game.PassResponses();
        foreach (var (field, expectsTrigger) in new[] { (ordinaryId, false), (schoolId, true) })
        {
            var recycle = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Enabled && c.Action == CommandTypes.RecycleRune);
            await game.Act("P1", new RecycleRuneCommand(recycle.Sources![0].Id));
            var hide = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Enabled && c.Action == CommandTypes.HideCard);
            var source = hide.Sources!.First(card => game.State.CardObjects[card.Id].CardNo == standby);
            var destination = Assert.Single(hide.Destinations!, choice => choice.Id == $"BATTLEFIELD:{field}");
            var fee = Assert.Single(hide.OptionalCosts!, choice => choice.Id == "STANDBY_A");
            await game.Act("P1", new HideCardCommand(source.Id, standby, destination.Id, [fee.Id]));
            Assert.True(game.State.CardObjects[source.Id].IsFaceDown);
            Assert.DoesNotContain("cardNo", Assert.Single(game.LatestEvents, e => e.Kind == "CARD_HIDDEN").Payload.Keys);
            Assert.Empty(EquipmentInBase());
            if (expectsTrigger)
                Assert.Equal(schoolId, Assert.Single(game.State.StackItems).SourceObjectId);
            else
                Assert.Empty(game.State.StackItems);

            await game.PassResponses();
            if (expectsTrigger)
            {
                var equipment = Assert.Single(EquipmentInBase());
                Assert.True(equipment.IsExhausted);
                Assert.Equal("P1", equipment.ControllerId);
                Assert.True(game.State.CardObjects[source.Id].IsFaceDown);
            }
            else
                Assert.Empty(EquipmentInBase());
        }
        await game.Replay();

        string[] HandCopies(string cardNo) => game.State.PlayerZones["P1"].Hand.Where(id =>
            game.State.CardObjects[id].CardNo == cardNo).ToArray();
        CardObjectState[] EquipmentInBase() => game.State.PlayerZones["P1"].Base.Select(id => game.State.CardObjects[id])
            .Where(card => card.Tags.Contains(CardObjectTags.EquipmentCard)).ToArray();
    }
}
