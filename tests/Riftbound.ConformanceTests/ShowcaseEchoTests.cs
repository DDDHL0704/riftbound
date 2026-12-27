using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class ShowcaseEchoTests
{
    private const string Rite = "RAD·032/167", Gate = "SFD·078/221";
    private static readonly string[] Runes = ["R1", "R2", "R3", "R4"];

    private static async Task<Driver> Open(string spell, string shown, string zone = "HAND")
    {
        var state = Put(Put(Create(), "SPELL", spell, "P1", "HAND"), "GATE", Gate, "P1", "BASE");
        state = Put(state, "SHOWN", shown, "P1", zone);
        if (spell == Rite)
            foreach (var id in Runes) state = Put(state, id, "OGN·007/298", "P1", "BASE");
        var game = new Driver(state);
        if (spell == Rite) await game.TapRunes("P1", Runes);
        await game.Act("P1", new ActivateAbilityCommand("GATE", P4ActivatedAbilityCatalog.NextSpellEchoAbilityId, []));
        await game.Top();
        return game;
    }

    // CN 820.2.a / 820.3.a: one confirmed play, independent choices for each execution.
    [Theory]
    [InlineData(false, new[] { "ALLY", "R1", "R2" }, null, "BASE")]
    [InlineData(true, new[] { "ALLY", "R1", "R2" }, new[] { "ALLY" }, "BASE")]
    [InlineData(true, new[] { "ALLY", "R1", "R2" }, new[] { "ALLY", "R3", "R4" }, "BASE")]
    [InlineData(true, new[] { "ALLY", "R1", "R2" }, null, "BASE")]
    [InlineData(true, new[] { "ALLY" }, new[] { "ENEMY", "R3", "R4" }, "HAND")]
    public async Task RiteCanReadyUpToTwoRunesOnEachExecution(bool echo, string[] first, string[]? again, string zone)
    {
        var game = await Open(Rite, Gate, zone);
        var play = new PlayCardCommand("SPELL", Rite, first,
            OptionalCosts: echo ? ["SHOWCASE:SHOWN", "ECHO"] : ["SHOWCASE:SHOWN"],
            RepeatChoices: again is null ? null : [new("", again)]);
        if (again is null) await game.Act("P1", play);
        else await game.PlayQuoted("P1", play);
        var spell = Assert.Single(game.State.StackItems);
        Assert.Equal("SHOWN", spell.Showcase!.Object.ObjectId);
        Assert.DoesNotContain("SHOWCASE:SHOWN", spell.OptionalCosts);
        string[][] targets = echo ? [first, again ?? first] : [first];
        if (echo)
            Assert.Collection(spell.RepeatExecutions!,
                e => Assert.Equal(first, e.TargetObjectIds), e => Assert.Equal(again ?? first, e.TargetObjectIds));
        await game.ColdCheckpoint();
        await game.Top();
        foreach (var unit in new[] { "ALLY", "ENEMY" })
            Assert.Equal(2 * targets.Count(ids => ids[0] == unit), game.State.CardObjects[unit].UntilEndOfTurnPowerModifier);
        foreach (var rune in Runes)
            Assert.Equal(!targets.Any(ids => ids.Contains(rune)), game.State.CardObjects[rune].IsExhausted);
        Assert.Equal(zone == "HAND" ? 1 : 0, game.Events().Count(e => e.Event.Kind == "CARDS_REVEALED"));
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "CARD_DRAWN");
        Assert.Equal(spell.Showcase, Assert.Single(game.State.CardPlays.Resolved).Showcase);
        if (echo)
        {
            var completed = game.Events().Where(e => e.Event.Kind == "SPELL_EXECUTION_COMPLETED").ToArray();
            Assert.Equal(2, completed.Length);
            for (var i = 0; i < completed.Length; i++)
            {
                var data = completed[i].Event.Payload;
                Assert.Equal(i, data["executionIndex"]);
                Assert.Equal(true, data["showcased"]);
                Assert.Equal(targets[i], Assert.IsAssignableFrom<IReadOnlyList<string>>(data["targetObjectIds"]));
            }
        }
        await game.Replay();
    }

    [Fact]
    public async Task EchoStillRequiresShowcaseAndLegalRuneTargets()
    {
        var game = await Open(Rite, Gate);
        PlayCardCommand Play(string[] costs, params string[] targets) => new("SPELL", Rite, ["ALLY"],
            OptionalCosts: costs, RepeatChoices: [new("", targets)]);
        await Reject(game.State, "P1", Play(["ECHO"], "ALLY", "R1"));
        await Reject(game.State, "P1", Play(["ECHO", "SHOWCASE:SHOWN"], "ALLY", "R1", "R2", "R3"));
        await Reject(game.State, "P1", Play(["ECHO", "SHOWCASE:SHOWN"], "ALLY", "ENEMY"));
        await Reject(game.State, "P1", Play(["ECHO", "SHOWCASE:SHOWN"], "ALLY", "R1", "R1"));
        await game.PlayQuoted("P1", Play(["ECHO", "SHOWCASE:SHOWN"], "ALLY", "R1"));
        await game.Top();
        Assert.False(game.State.CardObjects["R1"].IsExhausted);
        Assert.Single(game.Events(), e => e.Event.Kind == "CARDS_REVEALED");
    }

    [Theory]
    [InlineData("RAD·011/167", "RAD·055/167")]
    [InlineData("RAD·060/167", "OGN·219/298")]
    [InlineData("RAD·103/167", "RAD·103/167")]
    public async Task AShowcaseUnitDoesNotUseTheNextSpellEcho(string unit, string shown)
    {
        var game = await Open(unit, shown);
        var play = new PlayCardCommand("SPELL", unit, [], OptionalCosts: ["SHOWCASE:SHOWN"]);
        await Reject(game.State, "P1", play with { OptionalCosts = ["SHOWCASE:SHOWN", "ECHO"] });
        await game.Act("P1", play);
        if (game.State.StackItems.Count > 0) await game.Top();
        Assert.Contains(game.State.UntilEndOfTurnEffects, effect => EchoCostRules.IsGrant(effect, "P1"));
        Assert.Single(game.Events(), e => e.Event.Kind == "CARDS_REVEALED");
        Assert.Equal(unit == "RAD·060/167" ? 3 : 1, game.State.PlayerZones["P1"].Hand.Count);
        await game.Replay();
    }

    [Fact]
    public async Task PrimalRoarUsesTheSameCapturedPowerAgainstBothTargets()
    {
        const string roar = "RAD·082/167";
        var game = await Open(roar, "OGN·210/298");
        await game.PlayQuoted("P1", new("SPELL", roar, ["ENEMY"], OptionalCosts: ["SHOWCASE:SHOWN", "ECHO"],
            RepeatChoices: [new("", ["ALLY"])]));
        Assert.Equal(2, Assert.Single(game.State.StackItems).Showcase!.CapturedPower);
        await game.Top();
        Assert.Equal(2, game.State.CardObjects["ENEMY"].Damage);
        Assert.Equal(2, game.State.CardObjects["ALLY"].Damage);
        Assert.Single(game.Events(), e => e.Event.Kind == "CARDS_REVEALED");
        await game.Replay();
    }

    [Fact]
    public async Task RadiantUnityCreatesFourMinionsTwiceAfterShowingOneCard()
    {
        const string unity = "RAD·127/167";
        var game = await Open(unity, "OGN·203/298");
        await game.PlayQuoted("P1", new("SPELL", unity, [], OptionalCosts: ["SHOWCASE:SHOWN", "ECHO"]));
        await game.Top();
        Assert.Equal(8, game.State.PlayerZones["P1"].Base.Count(id =>
            game.State.CardObjects[id].Tags.Contains(CardObjectTags.MinionTokenFamily)));
        Assert.Single(game.Events(), e => e.Event.Kind == "CARDS_REVEALED");
        await game.Replay();
    }
}
