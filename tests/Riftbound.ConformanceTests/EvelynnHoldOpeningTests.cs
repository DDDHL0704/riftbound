using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class EvelynnHoldOpeningTests
{
    private const string HoldSource = "RAD·109/167";
    private const string AlternateHoldSource = "RAD·109a/167";
    private const string Standby = "OGN·168/298";
    private const string Ally = "OGN·175/298";
    private const string Stairs = "OGN·276/298";
    private const string Hills = "OGN·297/298";

    [Theory]
    [InlineData(HoldSource, true)]
    [InlineData(AlternateHoldSource, true)]
    [InlineData(AlternateHoldSource, false)]
    public async Task EvelynnScoresOnlyForAControlledFaceDownCardAtHerHeldBattlefield(string printing, bool sameBattlefield)
    {
        var game = await BattlefieldOpening.Start($"evelynn-hold-opening-{printing}-{sameBattlefield}", Stairs, Hills,
            p1Roles: ("RAD·153/167", printing), p1MainCards: [Standby, Standby, Standby, Ally, Ally, Ally],
            catalog: await OfficialCardCatalog.LoadRuntimeAsync());
        for (var round = 0; round < 30 && (InHand(game, Standby) is null || InHand(game, Ally) is null
            || ReadyRunes(game).Length < 8 || !ReadyRunes(game).Any(rune => rune.Tags.Contains("COLOR:purple"))); round++)
            await game.Round();

        var evelynn = Assert.Single(game.State.PlayerZones["P1"].ChampionZone);
        var ally = Assert.IsType<string>(InHand(game, Ally));
        var concealed = Assert.IsType<string>(InHand(game, Standby));
        var purple = ReadyRunes(game).First(rune => rune.Tags.Contains("COLOR:purple")).ObjectId;
        await PlayUnit(game, evelynn, printing, 4, purple);
        await PlayUnit(game, ally, Ally, 3);
        await game.Round();

        var home = game.Battlefield("P1", Stairs);
        var away = game.Battlefield("P2", Hills);
        await game.MoveToUncontrolledBattlefield(evelynn, home);
        await game.PassResponses();
        await game.MoveToUncontrolledBattlefield(ally, away);
        await game.PassResponses();
        var hiddenField = sameBattlefield ? home : away;
        var rune = ReadyRunes(game).First().ObjectId;
        await game.Act("P1", new HideCardCommand(concealed, Standby, $"BATTLEFIELD:{hiddenField}",
            ["STANDBY_A", $"RECYCLE_RUNE:{rune}"]));
        Assert.True(game.State.CardObjects[concealed].IsFaceDown);
        Assert.Equal(hiddenField, game.State.ObjectLocations[concealed].BattlefieldObjectId);

        var beforeHold = game.State.PlayerScores["P1"];
        await game.Round();
        Assert.Equal(beforeHold + 2, game.State.PlayerScores["P1"]);
        var earned = game.State.StackItems.Where(item => item.HeldContext?.Kind == "UNIT_HIDDEN_HERE_SCORE").ToArray();
        if (sameBattlefield)
        {
            var skill = Assert.Single(earned);
            Assert.Equal(evelynn, skill.SourceObjectId);
            Assert.Equal(home, skill.HeldContext!.BattlefieldObjectId);
            Assert.DoesNotContain(Standby, JsonSerializer.Serialize(game.SnapshotFor("P2")));
            await game.RestoreFromJournal();
        }
        else
        {
            Assert.Empty(earned);
        }
        await game.PassResponses();
        Assert.Equal(beforeHold + 2 + (sameBattlefield ? 1 : 0), game.State.PlayerScores["P1"]);
        Assert.True(game.State.CardObjects[concealed].IsFaceDown);
        await game.Replay();
    }

    private static string? InHand(BattlefieldOpening game, string cardNo) =>
        game.State.PlayerZones["P1"].Hand.FirstOrDefault(id => game.State.CardObjects[id].CardNo == cardNo);

    private static CardObjectState[] ReadyRunes(BattlefieldOpening game) =>
        game.State.PlayerZones["P1"].Base.Select(id => game.State.CardObjects[id])
            .Where(rune => !rune.IsExhausted && rune.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

    private static async Task PlayUnit(BattlefieldOpening game, string id, string cardNo, int mana, string? recycle = null)
    {
        var taps = ReadyRunes(game).Where(rune => rune.ObjectId != recycle).Take(mana)
            .Select(rune => $"TAP_RUNE:{rune.ObjectId}");
        string[] costs = recycle is null ? [.. taps] : [.. taps, $"RECYCLE_RUNE:{recycle}"];
        var play = new PlayCardCommand(id, cardNo, [], Destination: "BASE", OptionalCosts: costs);
        var quote = await game.Quote("P1", play);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act("P1", play);
        await game.PassResponses();
    }
}
