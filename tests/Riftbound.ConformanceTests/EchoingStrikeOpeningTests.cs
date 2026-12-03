using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class EchoingStrikeOpeningTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task EchoingStrikeMovesAnOffSiteAllyToTheChosenBattlefield(bool fromStandby, bool moverAtBattlefield)
    {
        const string spell = "VEN·034", poro = "OGN·052/298";
        const string homeCard = "OGN·276/298", awayCard = "OGN·294/298";
        var game = await BattlefieldOpening.Start($"echoing-strike-location-{fromStandby}-{moverAtBattlefield}",
            homeCard, awayCard, p1Roles: ("OGN·259/298", "OGN·205/298"),
            p1MainCards: [spell, spell, spell, poro, poro, poro], catalog: await OfficialCardCatalog.LoadRuntimeAsync());
        for (var round = 0; round < 30 && (Hand(spell).Length == 0 || Hand(poro).Length < 2
            || Runes().Length < 4 || !Runes().Any(IsGreen)); round++)
            await game.Round();

        var source = Assert.IsType<string>(Hand(spell).FirstOrDefault());
        var units = Hand(poro).Take(2).ToArray();
        Assert.Equal(2, units.Length);
        foreach (var unit in units)
        {
            await Play(new PlayCardCommand(unit, poro, [], Destination: "BASE"),
                Runes().Take(2).Select(id => $"TAP_RUNE:{id}").ToArray());
            await game.PassResponses();
        }
        await game.Round();

        var home = game.Battlefield("P1", homeCard);
        var away = game.Battlefield("P2", awayCard);
        var homeUnit = units[0];
        var mover = units[1];
        await game.MoveToUncontrolledBattlefield(homeUnit, home);
        await game.PassResponses();
        if (moverAtBattlefield)
        {
            await game.MoveToUncontrolledBattlefield(mover, away);
            await game.PassResponses();
        }

        var play = new PlayCardCommand(source, spell, [home, mover]);
        var originalLocation = game.State.ObjectLocations[mover];
        var originalPower = game.State.CardObjects[mover].Power;
        var generation = game.State.CardObjects[mover].ObjectGeneration;
        if (fromStandby)
        {
            Assert.False((await game.Quote("P1", play with { TargetObjectIds = [away, mover] })).IsValid);
            await game.Act("P1", new HideCardCommand(source, spell, $"BATTLEFIELD:{home}",
                ["STANDBY_A", $"RECYCLE_RUNE:{Runes().First(IsGreen)}"]));
            Assert.DoesNotContain("cardNo", Assert.Single(game.LatestEvents, evt => evt.Kind == "CARD_HIDDEN").Payload.Keys);
            await game.Round();
        }

        Assert.False((await game.Quote("P1", play with { TargetObjectIds = [home, homeUnit] })).IsValid);
        var green = fromStandby ? null : Runes().First(IsGreen);
        string[] costs = green is null ? [] :
            [.. Runes().Where(id => id != green).Take(2).Select(id => $"TAP_RUNE:{id}"), $"RECYCLE_RUNE:{green}"];
        await Play(play, costs);
        Assert.Equal(originalLocation, game.State.ObjectLocations[mover]);
        await game.PassResponses();

        Assert.Equal(home, game.State.ObjectLocations[mover].BattlefieldObjectId);
        Assert.Equal(generation, game.State.CardObjects[mover].ObjectGeneration);
        Assert.Equal(2, game.State.CardObjects[mover].UntilEndOfTurnPowerModifier);
        var events = game.LatestEvents.ToArray();
        var move = Array.FindIndex(events, evt => evt.Kind == "UNIT_MOVED_TO_BATTLEFIELD"
            && Equals(evt.Payload.GetValueOrDefault("targetObjectId"), mover));
        var buff = Array.FindIndex(events, evt => evt.Kind == "POWER_MODIFIED_UNTIL_END_OF_TURN"
            && Equals(evt.Payload.GetValueOrDefault("targetObjectId"), mover));
        Assert.InRange(move, 0, buff - 1);
        await game.Act("P1", new EndTurnCommand());
        await game.PassResponses();
        Assert.Equal(0, game.State.CardObjects[mover].UntilEndOfTurnPowerModifier);
        Assert.Equal(originalPower, game.State.CardObjects[mover].Power);
        await game.Replay();

        string[] Hand(string card) => game.State.PlayerZones["P1"].Hand
            .Where(id => game.State.CardObjects[id].CardNo == card).ToArray();

        string[] Runes() => game.State.PlayerZones["P1"].Base.Where(id =>
            game.State.CardObjects[id] is { IsExhausted: false } rune && rune.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        bool IsGreen(string id) => game.State.CardObjects[id].Tags.Contains("COLOR:green");

        async Task Play(PlayCardCommand command, string[] costs)
        {
            command = command with { OptionalCosts = costs };
            var quote = await game.Quote("P1", command);
            Assert.True(quote.CanPay, quote.Message);
            if (command.SourceObjectId == source && fromStandby)
                Assert.Equal(0, quote.Cost!.Mana);
            await game.Act("P1", command);
        }
    }
}
