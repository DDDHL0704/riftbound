using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class ChainKeywordTests
{
    [Theory]
    [InlineData(3, 1, false)]
    [InlineData(2, 2, true)]
    public async Task EachUnitIsMarkedOnlyIfItCannotBelongToAnyLegalGroup(int first, int second, bool canKeepFirst)
    {
        var state = Put(Create(), "FIRE", "OGN·256/298", "P1", "HAND");
        state = Put(state, "A", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "B", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "MIGHT", "SFD·034/221", "P2", "HAND");
        var game = new Driver(state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["A"] = state.CardObjects["A"] with { Power = first }, ["B"] = state.CardObjects["B"] with { Power = second } } });
        await game.Act("P1", new PlayCardCommand("FIRE", "OGN·256/298", ["A", "B"]));
        await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("MIGHT", "SFD·034/221", ["A"]));
        await game.Top();
        var marks = ChainTargetValidityTests.Marks(game.State, "FIRE");
        await game.Top();
        foreach (var option in new[] { "REMOVE:A", "CONFIRM" })
            await game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", [option]));
        Assert.Contains("B", game.State.PlayerZones["P2"].Graveyard);
        Assert.Contains("A", game.State.PlayerZones["P2"].Battlefields);
        await game.Replay();
        Assert.Equal(canKeepFirst, marks["A"]);
        Assert.True(marks["B"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MovementGrantsAnExplicitZeroWithoutAddingAttackMight(bool relay)
    {
        var state = Put(Create(), "HOST", "SFD·112/221", "P1", "BASE");
        if (relay) state = Put(state, "RELAY", "SFD·112/221", "P1", "BASE");
        state = Put(state, "WEAKEN", "UNL-066/219", "P1", "HAND");
        state = Put(state, "BRAWL", "RAD·004/167", "P1", "HAND");
        var game = new Driver(state);
        await game.PlayQuoted("P1", new("WEAKEN", "UNL-066/219", ["HOST"]));
        await game.Top();
        await game.PlayQuoted("P1", new("BRAWL", "RAD·004/167", ["HOST"]));
        await game.Top();
        Assert.Contains("COMBAT_KEYWORD:强攻0:1", game.State.CardObjects["HOST"].UntilEndOfTurnEffects);
        await PassKeywords("HOST", relay ? "RELAY" : "ALLY");
        if (relay)
        {
            await KatoMovementKeywordGrantTests.Close(game);
            await PassKeywords("RELAY", "ALLY");
        }
        await game.Replay();

        async Task PassKeywords(string source, string target)
        {
            await game.Act("P1", new MoveUnitCommand(source, "BASE", "BATTLEFIELD:BF", []));
            var choice = game.State.PendingCardChoice!;
            await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [target]));
            await game.Top();
            var grant = Assert.Single(game.Events(), e => e.Event.Kind == "SNAPSHOT_KEYWORDS_GRANTED"
                && Equals(e.Event.Payload["sourceObjectId"], source)).Event;
            Assert.Contains("强攻0", Assert.IsType<string[]>(grant.Payload["keywords"]));
        }

        var ally = game.State.CardObjects["ALLY"];
        Assert.Contains("强攻0", SnapshotKeywordGrantRules.Keywords(ally));
        Assert.Equal(0, SnapshotKeywordGrantRules.Amount(ally, "强攻"));
        var tags = CoreRuleEngine.RecomputeRuleDerivedKeywords(game.State).CardObjects["ALLY"].Tags;
        Assert.Contains("强攻0", tags);
        Assert.DoesNotContain("强攻", tags);
    }
}
