using System.Text.Json;
using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class GoodStuffOpeningTests
{
    private const string GoodStuff = "RAD·106/167";
    private const string Sentinel = "OGN·096/298";
    private const string Stairs = "OGN·276/298";
    private const string Barracks = "OGN·294/298";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeploymentDiscardsThenDrawsAndOnlyItsOwnBattlefieldHoldReturnsIt(bool sameBattlefield)
    {
        var catalog = await OfficialCardCatalog.LoadRuntimeAsync();
        var game = await BattlefieldOpening.Start($"good-stuff-opening-{sameBattlefield}", Stairs, Barracks,
            p1Roles: ("UNL-197/219", "UNL-149/219"),
            p1MainCards: [GoodStuff, GoodStuff, GoodStuff, Sentinel, Sentinel, Sentinel], catalog: catalog);
        var controlled = game.Battlefield("P1", Stairs);
        var deployedAt = sameBattlefield ? controlled : game.Battlefield("P2", Barracks);

        // Prepare cards and runes while neither player can score from holding.
        for (var round = 0; round < 24 && (InHand(GoodStuff) is null || InHand(Sentinel) is null || ReadyRunes().Length < 4
            || !ReadyRunes().Any(rune => rune.Tags.Contains("COLOR:purple"))); round++)
            await game.Round();
        var gear = Assert.IsType<string>(InHand(GoodStuff));
        var ally = Assert.IsType<string>(InHand(Sentinel));
        await PayAndPlay(new PlayCardCommand(ally, Sentinel, [], Destination: "BASE",
            OptionalCosts: ReadyRunes().Take(2).Select(rune => $"TAP_RUNE:{rune.ObjectId}").ToArray()));
        await game.PassResponses();
        await game.Round();
        await game.MoveToUncontrolledBattlefield(ally, controlled);
        await game.PassResponses();
        Assert.Contains(game.Events, e => e.Kind == "BATTLEFIELD_CONQUERED"
            && Equals(e.Payload.GetValueOrDefault("battlefieldId"), controlled)
            && Equals(e.Payload.GetValueOrDefault("playerId"), "P1"));
        Assert.Equal("P1", game.State.BattlefieldStates[controlled].ControllerId);

        var runes = ReadyRunes();
        var recycled = runes.First(rune => rune.Tags.Contains("COLOR:purple"));
        var costs = runes.Where(rune => rune.ObjectId != recycled.ObjectId).Take(3)
            .Select(rune => $"TAP_RUNE:{rune.ObjectId}").Append($"RECYCLE_RUNE:{recycled.ObjectId}").ToArray();
        Assert.Equal(4, costs.Length);
        var play = new PlayCardCommand(gear, GoodStuff, [], Destination: $"BATTLEFIELD:{deployedAt}",
            OptionalCosts: costs);
        Assert.False((await game.Quote("P1", play with { Destination = "BASE" })).CanPay);
        await PayAndPlay(play);
        Assert.Equal(deployedAt, game.State.ObjectLocations[gear].BattlefieldObjectId);
        Assert.Equal(gear, Assert.Single(game.State.StackItems).SourceObjectId);

        var handBefore = game.State.PlayerZones["P1"].Hand.ToArray();
        var deckBefore = game.State.PlayerZones["P1"].MainDeck.ToArray();
        Assert.NotEmpty(handBefore);
        Assert.True(deckBefore.Length >= 4);
        await game.Act(Assert.IsType<string>(game.State.PriorityPlayerId), new PassPriorityCommand());
        await game.Act(Assert.IsType<string>(game.State.PriorityPlayerId), new PassPriorityCommand());

        var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        Assert.Equal("PRIVATE_HAND_DISCARD", request.Kind);
        Assert.Equal("P1", request.PlayerId);
        Assert.Equal(handBefore.Order(), request.Options.Select(option => Assert.Single(option.ObjectIds!)).Order());
        var discarded = handBefore[0];
        var option = Assert.Single(request.Options, choice => choice.ObjectIds!.Contains(discarded));
        var opponentPrompt = game.PromptFor("P2");
        Assert.DoesNotContain(CommandTypes.PayCost, opponentPrompt.EnabledActions());
        Assert.DoesNotContain(discarded, JsonSerializer.Serialize(opponentPrompt), StringComparison.Ordinal);

        if (sameBattlefield)
            await game.RestoreFromJournal();
        await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", [option.Id]),
            verifyColdRetry: sameBattlefield);
        Assert.Contains(discarded, game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(handBefore.Skip(1).Concat(deckBefore.Take(3)), game.State.PlayerZones["P1"].Hand);
        Assert.Equal(deckBefore.Skip(3), game.State.PlayerZones["P1"].MainDeck);
        var events = game.LatestEvents.ToList();
        var discardEvent = Assert.Single(events, applied => applied.Kind == "CARD_DISCARDED");
        Assert.Equal(discarded, discardEvent.Payload["targetObjectId"]);
        var drawEvent = Assert.Single(events, applied => applied.Kind == "CARD_DRAWN");
        Assert.Equal(3, drawEvent.Payload["count"]);
        Assert.True(events.IndexOf(discardEvent) < events.IndexOf(drawEvent));

        await game.Round();
        Assert.Equal(deployedAt, game.State.ObjectLocations[gear].BattlefieldObjectId);
        if (sameBattlefield)
        {
            var hold = Assert.Single(game.State.StackItems, item => item.SourceObjectId == gear);
            Assert.Equal(controlled, hold.HeldContext?.BattlefieldObjectId);
            await game.PassResponses();
            Assert.Contains(gear, game.State.PlayerZones["P1"].Hand);
        }
        else
        {
            Assert.DoesNotContain(game.State.StackItems, item => item.SourceObjectId == gear);
            await game.PassResponses();
            Assert.Equal(deployedAt, game.State.ObjectLocations[gear].BattlefieldObjectId);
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
