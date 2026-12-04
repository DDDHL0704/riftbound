using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BlastAmplifierOpeningTests
{
    private const string Amplifier = "RAD·017/167";
    private const string Sentinel = "OGN·096/298";
    private const string Stairs = "OGN·276/298";
    private const string Barracks = "OGN·294/298";

    [Theory]
    [InlineData("base", 1)]
    [InlineData("other-battlefield", 1)]
    [InlineData("same-battlefield", 2)]
    public async Task DeploymentRepeatsOnlyTheLastBreathAtItsBattlefield(string location, int expectedDraws)
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var game = await BattlefieldOpening.Start($"blast-amplifier-{location}", Stairs, Barracks,
            p1Roles: ("UNL-181/219", "UNL-022/219"),
            p1MainCards: [Amplifier, Amplifier, Amplifier, Sentinel, Sentinel, Sentinel],
            catalog: catalog);
        var local = game.Battlefield("P1", Stairs);
        var remote = game.Battlefield("P2", Barracks);

        // Draw the scenario cards before anyone can start scoring for holding.
        for (var round = 0; round < 15 && (InHand(Sentinel) is null || InHand(Amplifier) is null
            || ReadyRunes().Length < 5 || !ReadyRunes().Any(rune => rune.Tags.Contains("COLOR:red"))); round++)
            await game.Round();

        var sentinel = Assert.IsType<string>(InHand(Sentinel));
        var playSentinel = new PlayCardCommand(sentinel, Sentinel, [], Destination: "BASE",
            OptionalCosts: ReadyRunes().Take(2).Select(rune => $"TAP_RUNE:{rune.ObjectId}").ToArray());
        await PayAndPlay(playSentinel);
        await game.PassResponses();
        await game.Round();

        if (location != "base")
        {
            await game.MoveToUncontrolledBattlefield(sentinel, location == "same-battlefield" ? local : remote);
            await game.PassResponses();
        }
        Assert.Equal(location switch
        {
            "same-battlefield" => local,
            "other-battlefield" => remote,
            _ => null
        }, game.State.ObjectLocations[sentinel].BattlefieldObjectId);

        var amplifier = Assert.IsType<string>(InHand(Amplifier));
        var runes = ReadyRunes();
        var red = runes.First(rune => rune.Tags.Contains("COLOR:red"));
        var costs = runes.Where(rune => rune.ObjectId != red.ObjectId).Take(4)
            .Select(rune => $"TAP_RUNE:{rune.ObjectId}").Append($"RECYCLE_RUNE:{red.ObjectId}").ToArray();
        Assert.Equal(5, costs.Length);
        var play = new PlayCardCommand(amplifier, Amplifier, [],
            Destination: $"BATTLEFIELD:{local}", OptionalCosts: costs);
        var baseQuote = await game.Quote("P1", play with { Destination = "BASE" });
        Assert.False(baseQuote.CanPay);
        await PayAndPlay(play);
        Assert.Equal(local, game.State.ObjectLocations[amplifier].BattlefieldObjectId);
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal("TRIGGER_COST_CONFIRMATION", choice.ChoiceWindow);
        Assert.Contains(sentinel, choice.LegalObjectIds);
        Assert.DoesNotContain(amplifier, choice.LegalObjectIds);
        var handBefore = game.State.PlayerZones["P1"].Hand;
        var deckBefore = game.State.PlayerZones["P1"].MainDeck;
        var before = game.Events.Count();
        Assert.True(deckBefore.Count >= expectedDraws + 1);

        if (location == "same-battlefield")
            await game.RestoreFromJournal();
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [sentinel]),
            verifyColdRetry: location == "same-battlefield");
        Assert.Contains(sentinel, game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(handBefore, game.State.PlayerZones["P1"].Hand);
        var draws = game.State.TriggerQueue.Select(item => item.LastBreathDraw)
            .Concat(game.State.StackItems.Select(item => item.LastBreathDraw))
            .OfType<LastBreathDrawContext>().ToArray();
        Assert.Equal(expectedDraws, draws.Length);
        Assert.All(draws, draw => Assert.Equal(sentinel, draw.Source.ObjectId));
        Assert.Equal(expectedDraws, draws.Select(draw => draw.Repetition?.Occurrence ?? 0).Distinct().Count());

        await game.PassResponses();
        Assert.Equal(handBefore.Concat(deckBefore.Take(expectedDraws + 1)), game.State.PlayerZones["P1"].Hand);
        Assert.Equal(deckBefore.Skip(expectedDraws + 1), game.State.PlayerZones["P1"].MainDeck);
        Assert.Single(game.Events.Skip(before), e => e.Kind == "UNIT_DESTROYED"
            && Equals(e.Payload.GetValueOrDefault("targetObjectId"), sentinel));

        if (location == "same-battlefield")
        {
            await game.Act("P1", new EndTurnCommand());
            var opponent = await game.PlayUnitToBase("P2");
            await game.Act("P2", new EndTurnCommand());
            await game.Act("P1", new EndTurnCommand());
            await game.MoveToUncontrolledBattlefield(opponent, local, "P2");
            await game.PassResponses();
            Assert.Equal("P2", game.State.BattlefieldStates[local].ControllerId);
            Assert.Equal(local, game.State.ObjectLocations[amplifier].BattlefieldObjectId);

            await game.Act("P2", new EndTurnCommand());
            await game.Act("P1", new EndTurnCommand());
            var hold = Assert.Single(game.State.StackItems, item => item.SourceObjectId == amplifier);
            Assert.Equal("P1", hold.ControllerId);
            Assert.Equal(local, hold.HeldContext?.BattlefieldObjectId);
            Assert.Equal(local, game.State.ObjectLocations[amplifier].BattlefieldObjectId);
            await game.PassResponses();
            Assert.Contains(amplifier, game.State.PlayerZones["P1"].Graveyard);
            Assert.Single(game.Events, e => e.Kind == "EQUIPMENT_DESTROYED"
                && Equals(e.Payload.GetValueOrDefault("targetObjectId"), amplifier));
        }
        await game.Replay();

        string? InHand(string cardNo) => game.State.PlayerZones["P1"].Hand
            .FirstOrDefault(id => game.State.CardObjects[id].CardNo == cardNo);

        CardObjectState[] ReadyRunes() => game.State.PlayerZones["P1"].Base
            .Select(id => game.State.CardObjects[id])
            .Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();

        async Task PayAndPlay(PlayCardCommand command)
        {
            var quote = await game.Quote("P1", command);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act("P1", command);
        }
    }
}
