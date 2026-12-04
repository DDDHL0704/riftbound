using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class LeonaLocationOpeningTests
{
    [Theory]
    [InlineData("bases")]
    [InlineData("separate-fields")]
    [InlineData("same-field")]
    public async Task LeonaReducesOnlyTheMightOfStunnedEnemiesAtHerCurrentLocation(string location)
    {
        const string leonaCard = "OGN·079/298", stunCard = "OGN·050/298";
        const string homeCard = "OGN·276/298", awayCard = "OGN·297/298";
        var game = await BattlefieldOpening.Start($"leona-stun-{location}", homeCard, awayCard,
            p1Roles: ("UNL-189/219", "UNL-082/219"),
            p1MainCards: [leonaCard, leonaCard, leonaCard, stunCard, stunCard, stunCard]);
        var home = game.Battlefield("P1", homeCard);
        var away = game.Battlefield("P2", awayCard);
        await game.Act("P1", new EndTurnCommand());
        var enemy = await game.PlayUnitToBase("P2");
        await game.Act("P2", new EndTurnCommand());

        for (var round = 0; round < 30 && (InHand(leonaCard) is null || InHand(stunCard) is null
            || ReadyRunes().Length < 8); round++)
            await game.Round();

        var leona = Assert.IsType<string>(InHand(leonaCard));
        var stun = Assert.IsType<string>(InHand(stunCard));
        await Play(new PlayCardCommand(leona, leonaCard, [], Destination: "BASE"), 6);
        await game.PassResponses();
        await game.Act("P1", new EndTurnCommand());
        if (location != "bases")
        {
            await game.MoveToUncontrolledBattlefield(enemy, away, "P2");
            await game.PassResponses();
        }
        await game.Act("P2", new EndTurnCommand());

        if (location == "separate-fields")
        {
            await game.MoveToUncontrolledBattlefield(leona, home);
            await game.PassResponses();
        }
        else if (location == "same-field")
        {
            // The opening duel puts both units at the contested battlefield before combat damage.
            await game.Act("P1", new MoveUnitCommand(leona, "BASE", $"BATTLEFIELD:{away}"));
            Assert.Equal(TimingStates.SpellDuelOpen, game.State.TimingState);
            Assert.Equal("P1", game.State.FocusPlayerId);
        }

        Assert.Equal(location == "bases" ? null : away, game.State.ObjectLocations[enemy].BattlefieldObjectId);
        Assert.Equal(location == "bases" ? null : location == "same-field" ? away : home,
            game.State.ObjectLocations[leona].BattlefieldObjectId);
        var beforeStun = Might();
        Assert.InRange(beforeStun, 2, 9);
        Assert.DoesNotContain("STUNNED", game.State.CardObjects[enemy].UntilEndOfTurnEffects);
        await Play(new PlayCardCommand(stun, stunCard, [enemy]), 2);
        await game.PassResponses();

        Assert.Contains("STUNNED", game.State.CardObjects[enemy].UntilEndOfTurnEffects);
        Assert.Equal(location == "same-field" ? 1 : beforeStun, Might());
        Assert.Empty(game.State.CardObjects[enemy].UntilEndOfTurnPowerModifiers);
        await game.Replay();

        string? InHand(string cardNo) => game.State.PlayerZones["P1"].Hand
            .FirstOrDefault(id => game.State.CardObjects[id].CardNo == cardNo);

        CardObjectState[] ReadyRunes() => game.State.PlayerZones["P1"].Base
            .Select(id => game.State.CardObjects[id])
            .Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        int Might() => JsonSerializer.SerializeToElement(game.SnapshotFor("P1"), JsonSerializerOptions.Web)
            .GetProperty("players").GetProperty("P2").GetProperty("objects").GetProperty(enemy)
            .GetProperty("effectivePower").GetInt32();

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
