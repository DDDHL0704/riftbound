using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class DestructionRecallLocationOpeningTests
{
    private const string Hourglass = "OGN·077/298";
    private const string Soraka = "SFD·173/221";
    private const string Poro = "OGN·052/298";
    private const string Revenge = "OGN·229/298";

    [Theory]
    [InlineData(Soraka, false, false, true)]
    [InlineData(Soraka, false, true, false)]
    [InlineData(Soraka, true, true, true)]
    [InlineData(Soraka, true, false, false)]
    [InlineData(Hourglass, false, true, true)]
    [InlineData(Hourglass, true, true, true)]
    public async Task DestructionReplacementUsesTheCardsLocationRule(
        string card, bool sourceAtBattlefield, bool unitAtBattlefield, bool savesUnit)
    {
        const string homeCard = "OGN·276/298", awayCard = "OGN·294/298";
        var isHourglass = card == Hourglass;
        var fromStandby = isHourglass && sourceAtBattlefield;
        var game = await BattlefieldOpening.Start($"destruction-recall-{card}-{sourceAtBattlefield}-{unitAtBattlefield}",
            homeCard, awayCard, p1Roles: ("OGN·261/298", "OGN·238/298"),
            p1MainCards: [card, card, card, Poro, Poro, Poro, Revenge, Revenge, Revenge]);
        var home = game.Battlefield("P1", homeCard);
        var away = game.Battlefield("P2", awayCard);
        var allyCount = fromStandby || (sourceAtBattlefield && !unitAtBattlefield) ? 2 : 1;
        for (var round = 0; round < 33 && (Hand(card).Length == 0 || Hand(Revenge).Length == 0
            || Hand(Poro).Length < allyCount || Runes().Length < 8 || Runes("yellow").Length < 3); round++)
            await game.Round();

        var source = Hand(card).First();
        var units = Hand(Poro).Take(allyCount).ToArray();
        Assert.Equal(allyCount, units.Length);
        var victim = units[0];
        foreach (var unit in units)
            await Play(new PlayCardCommand(unit, Poro, [], Destination: "BASE"), mana: 2);
        await game.Round();

        if (unitAtBattlefield)
            await Move(victim, fromStandby ? away : home);
        if (allyCount == 2)
            await Move(units[1], home);

        var destination = sourceAtBattlefield ? $"BATTLEFIELD:{home}" : "BASE";
        if (fromStandby)
        {
            var rune = Runes("green").First();
            await game.Act("P1", new HideCardCommand(source, Hourglass, destination, ["STANDBY_A", $"RECYCLE_RUNE:{rune}"]));
            Assert.True(game.State.CardObjects[source].IsFaceDown);
            await game.Round();
        }
        await Play(new PlayCardCommand(source, card, [], Destination: destination),
            mana: fromStandby ? 0 : isHourglass ? 2 : 4, yellow: isHourglass ? 0 : 1);

        Assert.Equal(sourceAtBattlefield ? home : null, game.State.ObjectLocations[source].BattlefieldObjectId);
        Assert.Equal(unitAtBattlefield ? fromStandby ? away : home : null, game.State.ObjectLocations[victim].BattlefieldObjectId);
        var generation = game.State.CardObjects[victim].ObjectGeneration;
        await Play(new PlayCardCommand(Hand(Revenge).First(), Revenge, [victim]), mana: 4, yellow: 2);

        Assert.Equal(savesUnit ? "BASE" : "GRAVEYARD", game.State.ObjectLocations[victim].Zone);
        Assert.Equal(savesUnit, game.Events.Any(entry => entry.Kind == "UNIT_RECALLED_TO_BASE"
            && Equals(entry.Payload.GetValueOrDefault("targetObjectId"), victim)
            && Equals(entry.Payload.GetValueOrDefault("sourceObjectId"), source)));
        Assert.Equal(!savesUnit, game.Events.Any(entry => entry.Kind == "UNIT_DESTROYED"
            && Equals(entry.Payload.GetValueOrDefault("targetObjectId"), victim)));
        if (savesUnit)
        {
            Assert.True(game.State.CardObjects[victim].IsExhausted);
            Assert.Equal(0, game.State.CardObjects[victim].Damage);
            Assert.Equal(generation, game.State.CardObjects[victim].ObjectGeneration);
        }
        Assert.Equal(isHourglass ? "GRAVEYARD" : sourceAtBattlefield ? "BATTLEFIELD" : "BASE",
            game.State.ObjectLocations[source].Zone);
        await game.Replay();

        string[] Hand(string cardNo) => game.State.PlayerZones["P1"].Hand.Where(id =>
            game.State.CardObjects[id].CardNo == cardNo).ToArray();

        string[] Runes(string? trait = null) => game.State.PlayerZones["P1"].Base.Where(id =>
            game.State.CardObjects[id] is { IsExhausted: false } rune && rune.Tags.Contains(CardObjectTags.RuneCard)
            && (trait is null || rune.Tags.Contains($"COLOR:{trait}", StringComparer.OrdinalIgnoreCase))).ToArray();

        async Task Play(PlayCardCommand command, int mana, int yellow = 0)
        {
            var recycled = Runes("yellow").Take(yellow).ToArray();
            var resources = Runes().Except(recycled).Take(mana).Select(id => $"TAP_RUNE:{id}");
            command = command with
            {
                OptionalCosts = [.. resources, .. recycled.Select(id => $"RECYCLE_RUNE:{id}")]
            };
            var quote = await game.Quote("P1", command);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act("P1", command);
            await game.PassResponses();
        }

        async Task Move(string unit, string field)
        {
            await game.MoveToUncontrolledBattlefield(unit, field);
            await game.PassResponses();
        }
    }
}
