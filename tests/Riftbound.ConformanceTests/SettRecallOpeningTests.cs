using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using BattlefieldOpening = Riftbound.ConformanceTests.FullGameEndToEndTests.BattlefieldOpening;

namespace Riftbound.ConformanceTests;

public sealed class SettRecallOpeningTests
{
    private const string Legend = "OGN·269/298";
    private const string Poro = "OGN·210/298";
    private const string Rookie = "OGN·136/298";
    private const string Revenge = "OGN·229/298";
    private const string Bladestorm = "OGN·133/298";
    private const string Stairs = "OGN·276/298";

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task SettCanReplaceADestructionWithRecallToTheControllersBase(bool fromBattlefield, bool pay)
    {
        var game = await BattlefieldOpening.Start($"sett-recall-opening-{fromBattlefield}-{pay}", Stairs, "OGN·297/298",
            p1Roles: (Legend, "OGN·240/298"),
            p1MainCards: [Poro, Poro, Poro, Rookie, Rookie, Rookie, Revenge, Revenge, Revenge,
                Bladestorm, Bladestorm, Bladestorm]);
        for (var round = 0; round < 30 && (Hand(Poro) is null || Hand(Rookie) is null || Hand(Revenge) is null
            || fromBattlefield && Hand(Bladestorm) is null || Runes().Length < 8 || Runes("yellow").Length < 2); round++)
            await game.Round();

        var target = Assert.IsType<string>(Hand(Poro));
        var legend = Assert.Single(game.State.PlayerZones["P1"].LegendZone);
        await Play(Poro, 2, destination: "BASE");
        await game.PassResponses();
        await Play(Rookie, 2, destination: "BASE");
        var grant = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        await game.Act("P1", new ChooseCardsCommand(grant.ChoiceId, grant.ChoiceWindow, [target]));
        await game.PassResponses();
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects[target].Tags);
        await game.Round();

        var field = game.Battlefield("P1", Stairs);
        if (fromBattlefield)
        {
            await game.MoveToUncontrolledBattlefield(target, field);
            await game.PassResponses();
            await Play(Bladestorm, 1);
            await game.PassResponses();
            Assert.Equal(1, game.State.CardObjects[target].Damage);
        }

        Assert.Equal(fromBattlefield ? field : null, game.State.ObjectLocations[target].BattlefieldObjectId);
        var generation = game.State.CardObjects[target].ObjectGeneration;
        await Play(Revenge, 4, [target], yellow: 2);
        await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        await game.Act(game.State.PriorityPlayerId!, new PassPriorityCommand());
        var replacement = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        Assert.Equal("DESTRUCTION_REPLACEMENT", replacement.Kind);
        Assert.Equal("P1", replacement.PlayerId);
        Assert.False(game.State.CardObjects[legend].IsExhausted);
        Assert.Contains(CardObjectTags.Boon, game.State.CardObjects[target].Tags);
        var rune = Runes().First();
        var option = $"SETT:{target}:{legend}:RUNE:{rune}";
        Assert.Contains(replacement.Options, choice => choice.Id == option);
        var beforeChoice = game.Events.Count();
        await game.Act("P1", new PayCostCommand(replacement.Id, "RULE_REPLACEMENT", [pay ? option : "DECLINE"]),
            verifyColdRetry: pay);
        await game.PassResponses();

        var events = game.Events.Skip(beforeChoice).ToArray();
        Assert.Equal(pay, game.State.CardObjects[legend].IsExhausted);
        Assert.Equal(pay, game.State.PlayerZones["P1"].RuneDeck.Contains(rune));
        Assert.Equal(!pay, game.State.PlayerZones["P1"].Graveyard.Contains(target));
        Assert.DoesNotContain(events, evt => evt.Kind == "UNIT_MOVED"
            && Equals(evt.Payload.GetValueOrDefault("targetObjectId"), target));
        if (pay)
        {
            var recalled = Assert.Single(events, evt => evt.Kind == "UNIT_RECALLED_TO_BASE"
                && Equals(evt.Payload.GetValueOrDefault("targetObjectId"), target));
            Assert.Equal(legend, recalled.Payload["sourceObjectId"]);
            Assert.Contains(target, game.State.PlayerZones["P1"].Base);
            Assert.Equal(generation, game.State.CardObjects[target].ObjectGeneration);
            Assert.True(game.State.CardObjects[target].IsExhausted);
            Assert.Equal(0, game.State.CardObjects[target].Damage);
            Assert.DoesNotContain(CardObjectTags.Boon, game.State.CardObjects[target].Tags);
        }
        else
        {
            Assert.DoesNotContain(events, evt => evt.Kind == "UNIT_RECALLED_TO_BASE");
        }
        await game.Replay();

        string? Hand(string cardNo) => game.State.PlayerZones["P1"].Hand
            .FirstOrDefault(id => game.State.CardObjects[id].CardNo == cardNo);

        string[] Runes(string? trait = null) => game.State.PlayerZones["P1"].Base
            .Where(id => game.State.CardObjects[id] is { IsExhausted: false } rune && rune.Tags.Contains(CardObjectTags.RuneCard)
                && (trait is null || rune.Tags.Contains($"COLOR:{trait}"))).ToArray();

        async Task Play(string cardNo, int mana, IReadOnlyList<string>? targets = null, string destination = "", int yellow = 0)
        {
            var recycled = Runes("yellow").Take(yellow).ToArray();
            var taps = Runes().Except(recycled).Take(mana).Select(id => $"TAP_RUNE:{id}");
            var play = new PlayCardCommand(Assert.IsType<string>(Hand(cardNo)), cardNo, targets ?? [],
                OptionalCosts: [.. taps, .. recycled.Select(id => $"RECYCLE_RUNE:{id}")], Destination: destination);
            var quote = await game.Quote("P1", play);
            Assert.True(quote.CanPay, quote.Message);
            await game.Act("P1", play);
        }
    }
}
