using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class SameLocationSpellOpeningTests
{
    private const string Bellows = "SFD·080/221";
    private const string Skullcrack = "OGN·220/298";
    private const string Switcheroo = "SFD·145/221";
    private const string HeroicCharge = "UNL-155/219";
    private const string Rearguard = "OGN·010/298";
    private const string Apprentice = "OGN·084/298";
    private const string Home = "OGN·276/298";
    private const string Away = "OGN·294/298";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BellowsDamagesUnitsAtTheSameBaseOrTheSameBattlefield(bool moveToBattlefield)
    {
        var (game, source, allies, enemy) = await Open(Bellows, $"bellows-location-{moveToBattlefield}");
        var play = new PlayCardCommand(source, Bellows, allies);
        Assert.False((await game.Quote("P1", play with { TargetObjectIds = [allies[0], enemy] })).IsValid);

        if (moveToBattlefield)
        {
            var home = game.Battlefield("P1", Home);
            await game.MoveToUncontrolledBattlefield(allies[0], home);
            await game.PassResponses();
            Assert.False((await game.Quote("P1", play)).IsValid);
            await game.MoveToUncontrolledBattlefield(allies[1], home);
            await game.PassResponses();
        }

        await Play(game, "P1", play);
        Assert.All(allies, unit => Assert.Equal(1, game.State.CardObjects[unit].Damage));
        Assert.Equal(0, game.State.CardObjects[enemy].Damage);
        await game.Replay();
    }

    [Theory]
    [InlineData(Skullcrack)]
    [InlineData(Switcheroo)]
    [InlineData(HeroicCharge)]
    public async Task PairedTargetsMustShareTheBattlefield(string card)
    {
        var (game, source, allies, enemy) = await Open(card, $"paired-spell-location-{card}");
        var play = new PlayCardCommand(source, card, [allies[0], enemy]);
        Assert.False((await game.Quote("P1", play with { TargetObjectIds = allies })).IsValid);

        var home = game.Battlefield("P1", Home);
        var away = game.Battlefield("P2", Away);
        await game.MoveToUncontrolledBattlefield(allies[0], home);
        await game.PassResponses();
        await game.MoveToUncontrolledBattlefield(allies[1], away);
        await game.PassResponses();
        Assert.False((await game.Quote("P1", play)).IsValid);

        await game.Act("P1", new EndTurnCommand());
        await game.Act("P2", new MoveUnitCommand(enemy, "BASE", $"BATTLEFIELD:{home}"));
        await game.PassResponses();
        await game.Act("P2", new PassFocusCommand());
        Assert.Equal("P1", game.State.FocusPlayerId);
        Assert.False((await game.Quote("P1", play with { TargetObjectIds = [allies[1], enemy] })).IsValid);
        var allyPower = game.State.CardObjects[allies[0]].Power;
        var enemyPower = game.State.CardObjects[enemy].Power;
        var awayPower = game.State.CardObjects[allies[1]].Power;
        Assert.NotEqual(allyPower, enemyPower);

        await Play(game, "P1", play);
        var ally = game.State.CardObjects[allies[0]];
        var opponent = game.State.CardObjects[enemy];
        Assert.Equal(card == Switcheroo ? enemyPower : allyPower + (card == HeroicCharge ? 1 : 0), ally.Power);
        Assert.Equal(card == Switcheroo ? allyPower : enemyPower, opponent.Power);
        Assert.Equal(card == Skullcrack, ally.UntilEndOfTurnEffects.Contains("STUNNED"));
        Assert.Equal(card != Switcheroo, opponent.UntilEndOfTurnEffects.Contains("STUNNED"));
        Assert.Equal(awayPower, game.State.CardObjects[allies[1]].Power);
        Assert.DoesNotContain("STUNNED", game.State.CardObjects[allies[1]].UntilEndOfTurnEffects);
        await game.Replay();
    }

    private static async Task<(BattlefieldOpening Game, string Source, string[] Allies, string Enemy)> Open(string spell, string room)
    {
        (string, string)? roles = spell switch
        {
            Skullcrack or HeroicCharge => ("OGN·253/298", "OGN·243/298"),
            Switcheroo => ("UNL-185/219", "UNL-028/219"),
            _ => null
        };
        var game = await BattlefieldOpening.Start(room, Home, Away, p1Roles: roles,
            p1MainCards: [spell, spell, spell, Rearguard, Rearguard, Rearguard],
            p2MainCards: [Apprentice, Apprentice, Apprentice]);
        for (var round = 0; round < 30 && (Hand("P1", spell).Length == 0 ||
            Hand("P1", Rearguard).Length < 2 || Hand("P2", Apprentice).Length == 0 ||
            ReadyRunes(game, "P1").Length < 4 || ReadyRunes(game, "P2").Length < 3); round++)
            await game.Round();

        var source = Hand("P1", spell).First();
        var allies = Hand("P1", Rearguard).Take(2).ToArray();
        Assert.Equal(2, allies.Length);
        foreach (var ally in allies)
            await Play(game, "P1", new PlayCardCommand(ally, Rearguard, [], Destination: "BASE"));
        await game.Act("P1", new EndTurnCommand());
        var enemy = Hand("P2", Apprentice).First();
        await Play(game, "P2", new PlayCardCommand(enemy, Apprentice, [], Destination: "BASE"));
        await game.Act("P2", new EndTurnCommand());
        return (game, source, allies, enemy);

        string[] Hand(string player, string card) => game.State.PlayerZones[player].Hand
            .Where(id => game.State.CardObjects[id].CardNo == card).ToArray();
    }

    private static CardObjectState[] ReadyRunes(BattlefieldOpening game, string player)
        => game.State.PlayerZones[player].Base.Select(id => game.State.CardObjects[id])
            .Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

    private static async Task Play(BattlefieldOpening game, string player, PlayCardCommand command)
    {
        var preliminary = await game.Quote(player, command);
        Assert.True(preliminary.IsValid, preliminary.Message);
        var price = Assert.IsType<PlayCostBreakdownDto>(preliminary.Cost);
        var runes = ReadyRunes(game, player);
        var typed = price.PowerByTrait.SelectMany(entry => runes.Where(rune =>
            rune.Tags.Contains($"COLOR:{entry.Key}", StringComparer.OrdinalIgnoreCase)).Take(entry.Value)).ToArray();
        var recycled = typed.Concat(runes.Except(typed).Take(price.GenericPower)).ToArray();
        var taps = runes.Except(recycled).Take(price.Mana).Select(rune => $"TAP_RUNE:{rune.ObjectId}");
        command = command with { OptionalCosts = [.. taps, .. recycled.Select(rune => $"RECYCLE_RUNE:{rune.ObjectId}")] };
        var quote = await game.Quote(player, command);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act(player, command);
        await game.PassResponses();
    }
}
