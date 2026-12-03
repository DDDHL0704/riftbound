using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class UnitPlayGroupKeywordOpeningTests
{
    private const string Lord = "UNL-012/219";
    private const string Dancer = "UNL-071/219";
    private const string Legionary = "OGN·010/298";

    [Theory]
    [InlineData(Lord, false)]
    [InlineData(Lord, true)]
    [InlineData(Dancer, false)]
    [InlineData(Dancer, true)]
    public async Task EntrySkillGrantsTheKeywordOnlyToOtherAlliesHereForTheTurn(string card, bool atBattlefield)
    {
        const string homeCard = "OGN·276/298", awayCard = "OGN·294/298";
        var game = await BattlefieldOpening.Start($"play-keyword-here-{card}-{atBattlefield}", homeCard, awayCard,
            p1MainCards: [card, card, card, Legionary, Legionary, Legionary]);
        var home = game.Battlefield("P1", homeCard);
        for (var round = 0; round < 33 && (Hand(card).Length == 0 || Hand(Legionary).Length < 2
            || ReadyRunes().Length < 6 || !ReadyRunes().Any(rune => rune.Tags.Contains("COLOR:red"))); round++)
            await game.Round();

        var allies = Hand(Legionary).Take(2).ToArray();
        Assert.Equal(2, allies.Length);
        foreach (var ally in allies)
        {
            await Play(new PlayCardCommand(ally, Legionary, [], Destination: "BASE"), 2);
            await game.PassResponses();
        }
        await game.Round();
        await game.MoveToUncontrolledBattlefield(allies[0], home);
        await game.PassResponses();

        var source = Hand(card).First();
        var destination = atBattlefield ? $"BATTLEFIELD:{home}" : "BASE";
        var local = atBattlefield ? allies[0] : allies[1];
        var remote = atBattlefield ? allies[1] : allies[0];
        await Play(new PlayCardCommand(source, card, [], Destination: destination), card == Lord ? 5 : 3, card == Lord);
        Assert.Equal(atBattlefield ? home : null, game.State.ObjectLocations[source].BattlefieldObjectId);
        Assert.Empty(Assert.Single(game.State.StackItems).TargetObjectIds);
        Assert.Null(game.State.PendingCardChoice);
        Assert.Equal(0, Keyword(local));
        await game.PassResponses();
        Assert.Equal(1, Keyword(local));
        Assert.Equal(0, Keyword(remote));
        Assert.Equal(0, Keyword(source));
        await game.Act("P1", new EndTurnCommand());
        Assert.Equal(0, Keyword(local));
        await game.Replay();

        int Keyword(string id) => TemporaryCombatKeywordRules.Amount(game.State.CardObjects[id],
            card == Lord ? CardCombatKeywordNames.Assault : CardCombatKeywordNames.Steadfast);

        string[] Hand(string cardNo) => game.State.PlayerZones["P1"].Hand.Where(id =>
            game.State.CardObjects[id].CardNo == cardNo).ToArray();

        CardObjectState[] ReadyRunes() => game.State.PlayerZones["P1"].Base
            .Select(id => game.State.CardObjects[id])
            .Where(rune => !rune.IsExhausted && rune.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        async Task Play(PlayCardCommand command, int mana, bool recycle = false)
        {
            var runes = ReadyRunes();
            var red = recycle ? runes.First(rune => rune.Tags.Contains("COLOR:red")).ObjectId : null;
            var taps = runes.Where(rune => rune.ObjectId != red).Take(mana).Select(rune => $"TAP_RUNE:{rune.ObjectId}");
            command = command with { OptionalCosts = red is null ? [.. taps] : [.. taps, $"RECYCLE_RUNE:{red}"] };
            var quote = await game.Quote("P1", command);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act("P1", command);
        }
    }
}
