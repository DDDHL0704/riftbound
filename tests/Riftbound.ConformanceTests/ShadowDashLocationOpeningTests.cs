using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class ShadowDashLocationOpeningTests
{
    private const string ShadowDash = "VEN·148";
    private const string Friendly = "OGN·210/298";
    private const string Enemy = "OGN·044/298";

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ShadowDashMovesTheEnemyAndOnlyBuffsExactlyTwoLocalAllies(int localCount)
    {
        const string homeCard = "OGN·276/298", awayCard = "OGN·297/298";
        var game = await BattlefieldOpening.Start($"shadow-dash-location-{localCount}", homeCard, awayCard,
            p1Roles: ("VEN·147", "VEN·042"),
            p1MainCards: [Friendly, Friendly, Friendly, ShadowDash, ShadowDash, ShadowDash],
            p2Roles: ("RAD·145/167", "RAD·042/167"), p2MainCards: [Enemy, Enemy, Enemy], catalog: await OfficialCardCatalog.LoadRuntimeAsync(),
            seed: BattlefieldOpening.EarlyDrawSeed);
        for (var round = 0; round < 35 && (Hand("P1", Friendly).Length < 3 || Hand("P1", ShadowDash).Length == 0
            || Hand("P2", Enemy).Length == 0 || Runes("P1").Length < 6 || Runes("P2").Length < 3); round++)
            await game.Round();

        var allies = Hand("P1", Friendly);
        Assert.Equal(3, allies.Length);
        foreach (var ally in allies)
        {
            await Play("P1", new PlayCardCommand(ally, Friendly, [], Destination: "BASE"), 2);
            await game.PassResponses();
        }
        await game.Act("P1", new EndTurnCommand());
        var enemy = Hand("P2", Enemy).First();
        await Play("P2", new PlayCardCommand(enemy, Enemy, [], Destination: "BASE"), 3);
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());

        var home = game.Battlefield("P1", homeCard);
        var away = game.Battlefield("P2", awayCard);
        await game.MoveToUncontrolledBattlefield(allies[0], home);
        await game.PassResponses();
        if (localCount == 2)
            await game.Act("P1", new MoveUnitCommand(allies[1], "BASE", $"BATTLEFIELD:{home}"));
        await game.Act("P1", new EndTurnCommand());
        await game.MoveToUncontrolledBattlefield(enemy, away, "P2");
        await game.PassResponses();
        await game.Act("P2", new EndTurnCommand());

        var spell = Hand("P1", ShadowDash).First();
        var power = Runes("P1").Last().ObjectId;
        var command = new PlayCardCommand(spell, ShadowDash, [home, enemy]);
        var originalPower = allies.ToDictionary(id => id, id => game.State.CardObjects[id].Power);
        var enemyPower = game.State.CardObjects[enemy].Power;
        await Play("P1", command, 2, power);
        Assert.Equal(away, game.State.ObjectLocations[enemy].BattlefieldObjectId);
        await game.RestoreFromJournal();
        await game.PassResponses();

        Assert.Equal(new ObjectLocationState("P2", "BATTLEFIELD", home), game.State.ObjectLocations[enemy]);
        Assert.Equal(enemyPower, game.State.CardObjects[enemy].Power);
        Assert.All(allies.Take(localCount), id =>
        {
            Assert.Equal(home, game.State.ObjectLocations[id].BattlefieldObjectId);
            Assert.Equal(originalPower[id] + (localCount == 2 ? 1 : 0), game.State.CardObjects[id].Power);
        });
        Assert.All(allies.Skip(localCount), id =>
        {
            Assert.Contains(id, game.State.PlayerZones["P1"].Base);
            Assert.Equal(originalPower[id], game.State.CardObjects[id].Power);
        });
        await game.Replay();

        string[] Hand(string player, string cardNo) => game.State.PlayerZones[player].Hand
            .Where(id => game.State.CardObjects[id].CardNo == cardNo).ToArray();

        CardObjectState[] Runes(string player) => game.State.PlayerZones[player].Base
            .Select(id => game.State.CardObjects[id])
            .Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        async Task Play(string player, PlayCardCommand play, int mana, string? recycle = null)
        {
            var taps = Runes(player).Where(rune => rune.ObjectId != recycle).Take(mana)
                .Select(rune => $"TAP_RUNE:{rune.ObjectId}");
            play = play with { OptionalCosts = recycle is null ? [.. taps] : [.. taps, $"RECYCLE_RUNE:{recycle}"] };
            var quote = await game.Quote(player, play);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act(player, play);
        }
    }
}
