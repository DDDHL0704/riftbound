using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class MoonfallOpeningTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("BASE")]
    [InlineData("BATTLEFIELD")]
    public async Task MoonfallMovesTheOptionalEnemyBeforeWeakeningOnlyTheChosenBattlefield(string? moveFrom)
    {
        const string spell = "UNL-198/219", allyCard = "OGN·175/298", enemyCard = "OGN·084/298";
        const string homeCard = "OGN·276/298", awayCard = "OGN·297/298";
        var game = await BattlefieldOpening.Start($"moonfall-opening-{moveFrom}", homeCard, awayCard,
            p1Roles: ("UNL-197/219", "UNL-149/219"), p1MainCards: [spell, spell, spell, allyCard, allyCard, allyCard],
            p2MainCards: [enemyCard, enemyCard, enemyCard]);
        for (var round = 0; round < 30 && (Hand("P1", spell).Length == 0 || Hand("P1", allyCard).Length == 0
            || Hand("P2", enemyCard).Length < 3 || ReadyRunes("P1").Length < 9); round++)
            await game.Round();

        var source = Assert.IsType<string>(Hand("P1", spell).FirstOrDefault());
        var ally = Assert.IsType<string>(Hand("P1", allyCard).FirstOrDefault());
        await Play("P1", new PlayCardCommand(ally, allyCard, [], Destination: "BASE"));
        await game.Act("P1", new EndTurnCommand());
        var enemies = Hand("P2", enemyCard);
        Assert.Equal(3, enemies.Length);
        var invader = enemies[0];
        var awayEnemy = enemies[1];
        var baseEnemy = enemies[2];
        foreach (var enemy in enemies)
            await Play("P2", new PlayCardCommand(enemy, enemyCard, [], Destination: "BASE"));
        await game.Act("P2", new EndTurnCommand());

        var home = game.Battlefield("P1", homeCard);
        var away = game.Battlefield("P2", awayCard);
        await game.MoveToUncontrolledBattlefield(ally, home);
        await game.PassResponses();
        await game.Act("P1", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(awayEnemy, away, "P2");
        await game.PassResponses();
        await game.Act("P2", new MoveUnitCommand(invader, "BASE", $"BATTLEFIELD:{home}"));
        await game.PassResponses();
        await game.Act("P2", new PassFocusCommand());
        Assert.Equal("P1", game.State.FocusPlayerId);

        var selected = moveFrom switch { "BASE" => baseEnemy, "BATTLEFIELD" => awayEnemy, _ => null };
        var cast = new PlayCardCommand(source, spell, selected is null ? [home] : [home, selected]);
        Assert.False((await game.Quote("P1", cast with { TargetObjectIds = [away] })).IsValid);
        Assert.False((await game.Quote("P1", cast with { TargetObjectIds = [home, invader] })).IsValid);
        await Play("P1", cast);

        Assert.Equal(-2, game.State.CardObjects[invader].UntilEndOfTurnPowerModifier);
        Assert.Equal(0, game.State.CardObjects[ally].UntilEndOfTurnPowerModifier);
        Assert.Equal(selected == awayEnemy ? home : away, game.State.ObjectLocations[awayEnemy].BattlefieldObjectId);
        Assert.Equal(selected == baseEnemy ? home : null, game.State.ObjectLocations[baseEnemy].BattlefieldObjectId);
        foreach (var enemy in enemies.Skip(1))
            Assert.Equal(enemy == selected ? -2 : 0, game.State.CardObjects[enemy].UntilEndOfTurnPowerModifier);
        var events = game.LatestEvents.ToList();
        var move = events.FindIndex(evt => evt.Kind == "UNIT_MOVED_TO_BATTLEFIELD");
        if (selected is null)
            Assert.Equal(-1, move);
        else
            Assert.InRange(move, 0, events.FindIndex(evt => evt.Kind == "POWER_MODIFIED_UNTIL_END_OF_TURN") - 1);
        await game.Replay();

        string[] Hand(string player, string card) => game.State.PlayerZones[player].Hand
            .Where(id => game.State.CardObjects[id].CardNo == card).ToArray();

        CardObjectState[] ReadyRunes(string player) => game.State.PlayerZones[player].Base
            .Select(id => game.State.CardObjects[id])
            .Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        async Task Play(string player, PlayCardCommand play)
        {
            var preliminary = await game.Quote(player, play);
            Assert.True(preliminary.IsValid, preliminary.Message);
            var cost = Assert.IsType<PlayCostBreakdownDto>(preliminary.Cost);
            var runes = ReadyRunes(player);
            var typed = cost.PowerByTrait.SelectMany(entry => runes.Where(rune =>
                rune.Tags.Contains($"COLOR:{entry.Key}", StringComparer.OrdinalIgnoreCase)).Take(entry.Value)).ToArray();
            var recycled = typed.Concat(runes.Except(typed).Take(cost.GenericPower)).ToArray();
            var taps = runes.Except(recycled).Take(cost.Mana).Select(rune => $"TAP_RUNE:{rune.ObjectId}");
            play = play with { OptionalCosts = [.. taps, .. recycled.Select(rune => $"RECYCLE_RUNE:{rune.ObjectId}")] };
            var quote = await game.Quote(player, play);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act(player, play);
            await game.PassResponses();
        }
    }
}
