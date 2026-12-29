using Riftbound.CardCatalog;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.HandDiscardObserverTests;

namespace Riftbound.ConformanceTests;

public sealed class GrantedEchoTests
{
    [Fact]
    public async Task AllRegisteredSpellModesCanResolveGrantedEcho()
    {
        var spells = (await OfficialCardCatalog.LoadRuntimeAsync()).Cards
            .Where(c => c.CardCategoryList.Any(category => category is "spell" or "exclusive_spell")).ToArray();
        Assert.NotEmpty(spells);
        Assert.All(spells, spell => Assert.NotEmpty(CardBehaviorRegistry.ForCardNo(spell.CardNo)));
        var modes = spells.SelectMany(c => CardBehaviorRegistry.ForCardNo(c.CardNo)).ToArray();
        var missing = modes.Where(m => !EchoCostRules.SupportsRepeatResolution(m))
            .Select(m => $"{m.CardNo} {m.DisplayName} {m.Mode}");
        Assert.True(!missing.Any(),
            $"{spells.Length} printings, {modes.Select(m => m.CardNo).Distinct().Count()} registered, {modes.Length} modes: {string.Join(", ", missing)}");
    }

    public static IEnumerable<object[]> StackCases() =>
        new[] { "OGN·045/298", "VEN·039", "RAD·041/167", "SFD·045/221", "UNL-106/219", "SFD·206/221", "OGN·080/298", "UNL-044/219" }
            .SelectMany(no => new[] { new object[] { no, false }, new object[] { no, true } });

    [Theory]
    [MemberData(nameof(StackCases))]
    public async Task EachExecutionUsesItsOwnLiveStackTarget(string no, bool removeSecond)
    {
        var draw = no == "RAD·041/167";
        var threat = draw ? "SFD·087/221" : "SFD·034/221";
        var initial = VenUnitEntryBasicTests.Position(no) with {
            TurnPlayerId = "P2", ActivePlayerId = "P2", UntilEndOfTurnEffects = [EchoCostRules.GrantPrefix + "P1"] };
        initial = Put(initial, "OTHER-ALLY", "OGN·219/298", "P1", "BASE");
        foreach (var unit in new[] { "ALLY", "OTHER-ALLY" })
            initial = LocalDestructionRecallTests.At(initial, unit, "P1", "BATTLEFIELD", "BF");
        initial = Put(Put(initial, "A", threat, "P2", "HAND"), "B", threat, "P2", "HAND");
        if (removeSecond) initial = Put(initial, "WALL", "OGN·064/298", "P2", "HAND");
        var game = new Driver(initial);
        await game.Act("P2", new PlayCardCommand("A", threat, draw ? [] : ["ALLY"]));
        var first = game.State.StackItems[^1].StackItemId;
        await game.Act("P2", new PlayCardCommand("B", threat, draw ? [] : ["OTHER-ALLY"]));
        var second = game.State.StackItems[^1].StackItemId;
        await game.Act("P2", new PassPriorityCommand());
        string[] Targets(string unit, string spell) => no is "UNL-106/219" or "SFD·206/221" ? [unit, spell] : [spell];
        var mode = no == "UNL-044/219" ? "COUNTER_SPELL" : "";
        await game.PlayQuoted("P1", new("UNIT", no, Targets("ALLY", first), mode, OptionalCosts: ["ECHO"],
            RepeatChoices: [new(mode, Targets("OTHER-ALLY", second))]));
        Assert.Equal(2, game.State.StackItems[^1].RepeatExecutions!.Count);
        if (removeSecond)
        {
            await game.Act("P1", new PassPriorityCommand());
            await game.Act("P2", new PlayCardCommand("WALL", "OGN·064/298", [second]));
            await game.Top();
            Assert.DoesNotContain(game.State.StackItems, item => item.StackItemId == second);
        }
        await game.Top();
        if (no == "OGN·080/298")
        {
            foreach (var target in removeSecond ? new[] { "OTHER-ALLY" } : new[] { "OTHER-ALLY", "ALLY" })
            {
                var option = RebuttalRulesTests.Option(game.State, "重选目标 1 为", $"（{target}）");
                await Answer(option);
                await Answer("CONFIRM");
            }
            async Task Answer(string option) => await game.Act("P1",
                new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", [option]));
            Assert.Equal(removeSecond ? 1 : 2, game.State.StackItems.Count);
            Assert.All(game.State.StackItems, item => {
                Assert.Equal("P1", item.ControllerId);
                Assert.Equal(item.StackItemId == first ? "OTHER-ALLY" : "ALLY", Assert.Single(item.TargetObjectIds));
            });
        }
        else
        {
            Assert.Empty(game.State.StackItems);
            Assert.Contains("A", game.State.PlayerZones["P2"].Graveyard);
            Assert.Contains("B", game.State.PlayerZones["P2"].Graveyard);
            if (no == "SFD·206/221")
            {
                Assert.Equal(initial.CardObjects["ALLY"].Power + 2, game.State.CardObjects["ALLY"].Power);
                Assert.Equal(initial.CardObjects["OTHER-ALLY"].Power + (removeSecond ? 0 : 2), game.State.CardObjects["OTHER-ALLY"].Power);
            }
        }
        Assert.Single(game.State.PlayerZones["P1"].Graveyard, id => id == "UNIT");
        Assert.Equal(2, game.Events().Count(e => e.Event.Kind == "SPELL_EXECUTION_COMPLETED"));
        await game.Replay();
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task FeatherstormRestoresEachModeAndItsOwnStackTarget(bool counterFirst, bool three, bool leaves)
    {
        const string card = "UNL-044/219", threat = "SFD·034/221";
        var grants = EchoCostRules.AddBaseCostGrant([], "P1");
        var initial = VenUnitEntryBasicTests.Position(card) with {
            TurnPlayerId = "P2", ActivePlayerId = "P2",
            UntilEndOfTurnEffects = three ? EchoCostRules.AddBaseCostGrant(grants, "P1") : grants };
        initial = Put(initial, "A", threat, "P2", "HAND");
        if (three) initial = Put(initial, "B", threat, "P2", "HAND");
        if (leaves) initial = Put(initial, "WALL", "OGN·064/298", "P2", "HAND");
        var game = new Driver(initial);
        await game.Act("P2", new PlayCardCommand("A", threat, ["ALLY"]));
        var first = game.State.StackItems[^1].StackItemId;
        if (three) await game.Act("P2", new PlayCardCommand("B", threat, ["ALLY"]));
        var last = game.State.StackItems[^1].StackItemId;
        await game.Act("P2", new PassPriorityCommand());
        var birds = new SpellRepeatChoice("CREATE_WARHAWKS", []);
        var counter = new SpellRepeatChoice("COUNTER_SPELL", [first]);
        var opening = counterFirst ? counter : birds;
        var repeats = new List<SpellRepeatChoice> { counterFirst ? birds : counter };
        if (three) repeats.Add(new("COUNTER_SPELL", [last]));
        await game.PlayQuoted("P1", new("UNIT", card, opening.TargetObjectIds, opening.Mode,
            OptionalCosts: three ? ["ECHO", "ECHO:GRANTED:2"] : ["ECHO"], RepeatChoices: repeats));
        var spell = game.State.StackItems[^1];
        Assert.Equal(three ? 3 : 2, spell.RepeatExecutions!.Count);
        Assert.Equal("A", spell.TargetStackSources![first]);
        if (three) Assert.Equal("B", spell.TargetStackSources[last]);
        if (leaves)
        {
            await game.Act("P1", new PassPriorityCommand());
            await game.Act("P2", new PlayCardCommand("WALL", "OGN·064/298", [first]));
            await game.Top();
            Assert.DoesNotContain(game.State.StackItems, item => item.StackItemId == first);
        }
        await game.Top();
        for (var i = 0; i < 4; i++)
        {
            var pending = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice);
            Assert.Equal(CoreRuleEngine.UnitTokenDestinationChoiceKind, pending.Request.Kind);
            await game.Act("P1", new PayCostCommand(pending.Request.Id, "RULE_REPLACEMENT", ["BASE"]));
        }
        Assert.Empty(game.State.StackItems);
        Assert.Equal(initial.PlayerZones["P1"].Base.Count + 4, game.State.PlayerZones["P1"].Base.Count);
        Assert.Equal(initial.CardObjects["ALLY"].Power, game.State.CardObjects["ALLY"].Power);
        Assert.Contains("A", game.State.PlayerZones["P2"].Graveyard);
        if (three) Assert.Contains("B", game.State.PlayerZones["P2"].Graveyard);
        await game.Replay();
    }

    [Theory]
    [InlineData("OGN·156/298", true)]
    [InlineData("OGN·156/298", false)]
    [InlineData("VEN·085", true)]
    [InlineData("VEN·085", false)]
    public async Task RevealSelectsFromRemainingHandAtEachResolution(string no, bool two)
    {
        var initial = VenUnitEntryBasicTests.Position(no) with { UntilEndOfTurnEffects = [EchoCostRules.GrantPrefix + "P1"] };
        initial = Put(initial, "A", "OGN·095/298", "P2", "HAND");
        if (two) initial = Put(initial, "B", "OGN·095/298", "P2", "HAND");
        var game = new Driver(initial);
        await game.PlayQuoted("P1", new("UNIT", no, [], OptionalCosts: ["ECHO"]));
        Assert.Null(game.State.PendingCardChoice);
        await game.Top();
        await game.Act("P1", OfficialRevealedHandChoiceTests.Choose(game.State, "A"));
        var next = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(1, next.HandContext!.ExecutionIndex);
        Assert.Equal(two ? new[] { "B" } : [], next.LegalObjectIds);
        await game.Act("P1", OfficialRevealedHandChoiceTests.Choose(game.State, two ? ["B"] : []));
        Assert.Empty(game.State.StackItems);
        Assert.Empty(game.State.PlayerZones["P2"].Hand);
        Assert.Equal(two ? new[] { "A", "B" } : ["A"], game.State.PlayerZones["P2"].MainDeck.Skip(3));
        Assert.Contains("UNIT", game.State.PlayerZones["P1"].Graveyard);
        await game.Replay();
    }
}
