using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class BlueSentinelHoldOpeningTests
{
    [Theory]
    [InlineData("base", 1, 0)]
    [InlineData("another-battlefield", 1, 2)]
    [InlineData("same-battlefield", 2, 2)]
    public async Task BlueSentinelRepeatsHoldEffectsOnlyAtItsCurrentBattlefield(
        string location, int drawTriggers, int delayedPower)
    {
        const string sentinelCard = "UNL-087/219", willowCard = "OGN·280/298", stairsCard = "OGN·276/298";
        var game = await BattlefieldOpening.Start($"blue-sentinel-hold-{location}", stairsCard, willowCard,
            p1Roles: ("UNL-189/219", "UNL-082/219"),
            p1MainCards: [sentinelCard, sentinelCard, sentinelCard]);
        for (var round = 0; round < 30 && (SentinelInHand() is null || ReadyRunes().Length < 7); round++)
            await game.Round();

        var sentinel = Assert.IsType<string>(SentinelInHand());
        var runes = ReadyRunes();
        var powerRune = runes.First(rune => rune.Tags.Contains("COLOR:blue"));
        var taps = runes.Where(rune => rune.ObjectId != powerRune.ObjectId).Take(4)
            .Select(rune => $"TAP_RUNE:{rune.ObjectId}");
        var play = new PlayCardCommand(sentinel, sentinelCard, [],
            Destination: "BASE", OptionalCosts: [.. taps, $"RECYCLE_RUNE:{powerRune.ObjectId}"]);
        var quote = await game.Quote("P1", play);
        Assert.True(quote.CanPay, quote.Message);
        await game.Act("P1", play);
        await game.PassResponses();

        var willow = game.Battlefield("P2", willowCard);
        var stairs = game.Battlefield("P1", stairsCard);
        var conqueror = location == "same-battlefield" ? sentinel : await game.PlayUnitToBase();
        await game.Round();
        await game.MoveToUncontrolledBattlefield(conqueror, willow);
        await game.PassResponses();
        if (location == "another-battlefield")
        {
            await game.MoveToUncontrolledBattlefield(sentinel, stairs);
            await game.PassResponses();
        }
        Assert.Empty(game.State.DelayedResourceGains);
        Assert.Equal(location switch
        {
            "same-battlefield" => willow,
            "another-battlefield" => stairs,
            _ => null
        }, game.State.ObjectLocations[sentinel].BattlefieldObjectId);

        var beforeHold = game.State.PlayerZones["P1"];
        var priorEvents = game.Events.Count();
        await game.Round();
        var holdEvents = game.Events.Skip(priorEvents).ToArray();
        Assert.Equal(MatchPhases.TurnStart, game.State.Phase);
        Assert.Single(holdEvents, e => e.Kind == "BATTLEFIELD_HELD"
            && Equals(e.Payload.GetValueOrDefault("battlefieldObjectId"), willow));
        Assert.Equal(drawTriggers, holdEvents.Count(e => e.Kind == "TRIGGER_QUEUED"
            && Equals(e.Payload.GetValueOrDefault("sourceObjectId"), willow)
            && Equals(e.Payload.GetValueOrDefault("effectKind"), "HOLD_DRAW")));
        Assert.Equal(beforeHold.Hand, game.State.PlayerZones["P1"].Hand);
        Assert.Equal(0, game.State.RunePools["P1"].Power);
        var scheduled = game.State.DelayedResourceGains.Where(gain => gain.SourceObjectId == sentinel).ToArray();
        Assert.Equal(delayedPower, scheduled.Length);
        Assert.All(scheduled, gain => Assert.Equal(location == "same-battlefield" ? willow : stairs, gain.BattlefieldObjectId));

        await game.PassResponses();
        Assert.Equal(MatchPhases.Main, game.State.Phase);
        Assert.Equal(beforeHold.Hand.Concat(beforeHold.MainDeck.Take(drawTriggers + 1)), game.State.PlayerZones["P1"].Hand);
        Assert.Equal(delayedPower, game.State.RunePools["P1"].Power);
        Assert.Empty(game.State.DelayedResourceGains);
        await game.Replay();

        string? SentinelInHand() => game.State.PlayerZones["P1"].Hand
            .FirstOrDefault(id => game.State.CardObjects[id].CardNo == sentinelCard);

        CardObjectState[] ReadyRunes() => game.State.PlayerZones["P1"].Base
            .Select(id => game.State.CardObjects[id])
            .Where(card => !card.IsExhausted && card.Tags.Contains(CardObjectTags.RuneCard)).ToArray();
    }
}
