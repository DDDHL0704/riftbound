using System.Diagnostics;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Xunit.Abstractions;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class BladeCostRollbackTests(ITestOutputHelper output)
{
    [Fact]
    public async Task TheCostUnitCanWearTheBladeIfItsDestructionIsReplaced()
    {
        var state = Put(Put(Create(), "BLADE", "SFD·178/221", "P1", "BASE"), "GLASS", "OGN·077/298", "P1", "BASE");
        var game = new Driver(state);
        Assert.Equal(["DESTROY_FRIENDLY_UNIT:ALLY"], BladePairs(game)["ALLY"]);
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", "ALLY", ["ASSEMBLE_YELLOW", "DESTROY_FRIENDLY_UNIT:ALLY"]));
        Assert.Contains("GLASS", game.State.PlayerZones["P1"].Graveyard);
        Assert.True(game.State.CardObjects["ALLY"].IsExhausted);
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["BLADE"].AttachedToObjectId);
    }

    private static IReadOnlyDictionary<string, string[]> BladePairs(Driver game)
    {
        var candidate = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Enabled && c.Action == CommandTypes.AssembleEquipment);
        var requirements = Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(candidate.Metadata!["sourceRequirements"]);
        var blade = Assert.Single(requirements, r => Equals(r["sourceObjectId"], "BLADE"));
        return Assert.IsAssignableFrom<IReadOnlyDictionary<string, string[]>>(blade["additionalCostChoiceIdsByTargetObjectId"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("BANISH:GLASS:0")]
    [InlineData("GEAR:GLASS:GLASS")]
    public async Task LosingTheAnimatedHourglassCancelsTheWholeAssembly(string? replacement)
    {
        var state = Put(OriannaLegendEquipmentUnitTests.Position(), "GLASS", "OGN·077/298", "P1", "BASE");
        state = Put(Put(state, "BLADE", "SFD·178/221", "P1", "BASE"), "YELLOW", "UNL-R06", "P1", "BASE");
        state = Put(Put(state, "BOOST", "UNL-095/219", "P1", "HAND"), "SMITE", "UNL-007/219", "P1", "HAND");
        var game = new Driver(state);
        await OriannaLegendEquipmentUnitTests.BeginMain(game);
        await OriannaLegendEquipmentUnitTests.Select(game, "GLASS");
        await OriannaLegendEquipmentUnitTests.Pay(game);
        await game.Top();
        if (replacement is not null)
        {
            await game.Act("P1", new MoveUnitCommand("GLASS", "BASE", "BATTLEFIELD:BF"));
            while (game.State.FocusPlayerId is { } focus) await game.Act(focus, new PassFocusCommand());
            await game.TapRunes("P1", ["RUNE-1", "RUNE-2", "RUNE-3", "RED", "GREEN"]);
            await game.Act("P1", new PlayCardCommand("BOOST", "UNL-095/219", ["GLASS"]));
            await game.Top();
            await game.Act("P1", new PlayCardCommand("SMITE", "UNL-007/219", ["GLASS"], OptionalCosts: ["RECYCLE_RUNE:RED"]));
            await game.Top();
            Assert.Equal(4, game.State.CardObjects["GLASS"].Damage); // 虚空之门让惩戒多造成 1 点伤害。
            Assert.Contains("BANISH_IF_DESTROYED_THIS_TURN", game.State.CardObjects["GLASS"].UntilEndOfTurnEffects);
        }
        var before = game.State;
        var fee = replacement is null ? "ALLY" : "GLASS";
        Assert.Contains("DESTROY_FRIENDLY_UNIT:" + fee, BladePairs(game)["GLASS"]);
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", "GLASS",
            ["ASSEMBLE_YELLOW", "RECYCLE_RUNE:YELLOW", "DESTROY_FRIENDLY_UNIT:" + fee]));
        if (replacement is not null) await Choose(game, replacement);
        Cancelled(game, before);
    }

    private static void Cancelled(Driver game, MatchState before)
    {
        Assert.Null(game.State.PendingRuleChoice);
        var cancelled = Assert.Single(game.Events().Where(e => e.Tick == game.State.Tick)).Event;
        Assert.Equal("ASSEMBLY_CANCELLED", cancelled.Kind);
        Assert.Equal("装配取消：目标已离场", cancelled.Description);
        Assert.Equal(MatchStateHasher.Hash(before with { Tick = game.State.Tick }), MatchStateHasher.Hash(game.State));
        Assert.NotEmpty(BladePairs(game));
    }

    private static Task Choose(Driver game, string id)
    {
        var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        Assert.Contains(request.Options, o => o.Id == id);
        return game.Act(request.PlayerId, new PayCostCommand(request.Id, "RULE_REPLACEMENT", [id]));
    }

    [Fact]
    public async Task SorakaSavesTheCostPoroForItsOwnEquipment()
    {
        var state = Put(Put(Create(), "BLADE", "SFD·178/221", "P1", "BASE"), "PORO", "OGN·210/298", "P1", "BASE");
        var game = new Driver(Put(state, "SORAKA", "SFD·173/221", "P1", "BASE"));
        Assert.Contains("DESTROY_FRIENDLY_UNIT:PORO", BladePairs(game)["PORO"]);
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", "PORO", ["ASSEMBLE_YELLOW", "DESTROY_FRIENDLY_UNIT:PORO"]));
        Assert.True(game.State.CardObjects["PORO"].IsExhausted);
        await game.Top();
        Assert.Equal("PORO", game.State.CardObjects["BLADE"].AttachedToObjectId);
    }


    private static MatchState Boon(MatchState state, string id)
    {
        var unit = state.CardObjects[id];
        return state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            [id] = unit with { Power = unit.Power + 1, Tags = [..unit.Tags, CardObjectTags.Boon] } } };
    }

    private static MatchState Blade() => Put(Create(), "BLADE", "SFD·178/221", "P1", "BASE");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SacrificingTheTargetRestoresResourcesAndTheAbilityToTryAgain(bool sacrifice)
    {
        var state = Put(Put(Blade(), "MORDE", "RAD·020/167", "P1", "BASE"), "YELLOW", "UNL-R06", "P1", "BASE");
        if (sacrifice)
        {
            state = Put(state, "LEGEND", "VEN·141", "P1", "LEGEND");
            state = Put(state, "WEAPON", "OGN·023/298", "P1", "BASE");
            state = Put(state, "DISCARD", "OGN·048/298", "P1", "HAND");
            state = Put(state, "EXTRA", "UNL-R06", "P1", "BASE");
        }
        var game = new Driver(state);
        if (sacrifice)
        {
            await game.Act("P1", new ActivateAbilityCommand("WEAPON", P4ActivatedAbilityCatalog.MysteriousWeaponRecallAbilityId,
                ["MORDE"], ["DISCARD_HAND_CARD:DISCARD"]));
            await game.Top();
        }
        var start = game.State;
        var action = new AssembleEquipmentCommand("BLADE", "ALLY",
            ["ASSEMBLE_YELLOW", "RECYCLE_RUNE:YELLOW", "DESTROY_FRIENDLY_UNIT:MORDE"]);
        Assert.Contains("DESTROY_FRIENDLY_UNIT:MORDE", BladePairs(game)["ALLY"]);
        if (sacrifice)
        {
            await game.Act("P1", action);
            await Choose(game, "TAP_RUNE:EXTRA");
            Assert.True(game.State.CardObjects["EXTRA"].IsExhausted);
            var resource = Assert.Single(game.State.PendingRuleChoice!.Request.Options,
                o => o.Id.StartsWith("LEGEND_RESOURCE:LEGEND:", StringComparison.Ordinal));
            await Choose(game, resource.Id);
            Assert.Equal(2, game.State.RunePools["P1"].PaidPowerThisTurn);
            await Choose(game, "SACRIFICE_RECALL:MORDE:ALLY");
            Cancelled(game, start);
            var incorrect = game.State with { RunePools = new Dictionary<string, RunePool>(game.State.RunePools) {
                ["P1"] = game.State.RunePools["P1"] with { PaidPowerThisTurn = 2 } } };
            Assert.Contains(ArmamentGrantedCombatTriggerTests.Errors(game, incorrect),
                e => e.Contains("power payment counter differs", StringComparison.Ordinal));
        }
        await game.Act("P1", action);
        await Choose(game, "DECLINE");
        Assert.Contains("MORDE", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(1, game.State.RunePools["P1"].PaidPowerThisTurn);
        await game.Top();
        Assert.Equal("ALLY", game.State.CardObjects["BLADE"].AttachedToObjectId);
    }

    [Fact]
    public async Task AnExhaustedSageRaisesSeraphinesPowerBeforeTheNextChoice()
    {
        var state = Put(Put(Blade(), "SORAKA", "SFD·173/221", "P1", "BASE"), "SAGE", "UNL-093/219", "P1", "BASE");
        state = Put(Put(state, "SERAPHINE", "RAD·138/167", "P1", "BASE"), "SETT", "OGN·269/298", "P1", "LEGEND");
        state = state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["ALLY"] = state.CardObjects["ALLY"] with { IsExhausted = true } } };
        var game = new Driver(Boon(state, "SERAPHINE"));
        var start = game.State;
        Assert.Contains("DESTROY_FRIENDLY_UNIT:SERAPHINE", BladePairs(game)["SERAPHINE"]);
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", "SERAPHINE", ["ASSEMBLE_YELLOW", "DESTROY_FRIENDLY_UNIT:SERAPHINE"]));
        var options = game.State.PendingRuleChoice!.Request.Options;
        Assert.Contains(options, o => o.Id == "LOCAL_RECALL:SERAPHINE:SORAKA");
        await Choose(game, Assert.Single(options, o => o.Id.StartsWith("RESOURCE:SAGE:", StringComparison.Ordinal)).Id);
        Assert.True(game.State.CardObjects["SAGE"].IsExhausted);
        Assert.DoesNotContain(game.State.PendingRuleChoice!.Request.Options, o => o.Id == "LOCAL_RECALL:SERAPHINE:SORAKA");
        await Choose(game, "DECLINE");
        Cancelled(game, start);
    }

    [Fact]
    public async Task TheEighthRunePaysForTheBladeBeforeSorakaComparesPower()
    {
        var state = Put(Put(Blade(), "SORAKA", "SFD·173/221", "P1", "BASE"), "YI", "OGS·004/024", "P1", "BASE");
        for (var i = 1; i <= 8; i++) state = Put(state, "R" + i, "UNL-R06", "P1", "BASE");
        var game = new Driver(Boon(state, "SORAKA"));
        Assert.Contains("DESTROY_FRIENDLY_UNIT:YI", BladePairs(game)["YI"]);
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", "YI",
            ["ASSEMBLE_YELLOW", "RECYCLE_RUNE:R8", "DESTROY_FRIENDLY_UNIT:YI"]));
        Assert.Contains("R8", game.State.PlayerZones["P1"].RuneDeck);
        Assert.True(game.State.CardObjects["YI"].IsExhausted);
        await game.Top();
        Assert.Equal("YI", game.State.CardObjects["BLADE"].AttachedToObjectId);
    }

    [Fact]
    public async Task ThreeReplacementSourcesAndAFollowerOfferTheCostWithoutPlayingOutBranches()
    {
        var state = Put(Blade(), "SINGER", "RAD·138/167", "P1", "HAND");
        for (var i = 1; i <= 3; i++) state = Put(state, "M" + i, "RAD·020/167", "P1", "BASE");
        var game = new Driver(state);
        await game.Act("P1", new PlayCardCommand("SINGER", "RAD·138/167", [], Destination: "BASE"));
        await game.Top();
        var minion = Assert.Single(game.State.CardObjects.Values, c => c.TokenFactoryCardNo == "OGN·271/298").ObjectId;
        var samples = new double[10];
        for (var i = 0; i < samples.Length; i++)
        {
            var timer = Stopwatch.StartNew();
            var pairs = BladePairs(game);
            samples[i] = timer.Elapsed.TotalMilliseconds;
            Assert.Contains("DESTROY_FRIENDLY_UNIT:M1", pairs[minion]);
            Assert.DoesNotContain("DESTROY_FRIENDLY_UNIT:" + minion, pairs[minion]);
        }
        output.WriteLine($"Assembly prompts (10) mean {samples.Average():F2} ms, max {samples.Max():F2} ms");
        await Reject(game.State, "P1", new AssembleEquipmentCommand("BLADE", minion, ["ASSEMBLE_YELLOW", "DESTROY_FRIENDLY_UNIT:" + minion]));
        await game.Act("P1", new AssembleEquipmentCommand("BLADE", minion, ["ASSEMBLE_YELLOW", "DESTROY_FRIENDLY_UNIT:M1"]));
        await Choose(game, "DECLINE");
        await game.Top();
        Assert.Equal(minion, game.State.CardObjects["BLADE"].AttachedToObjectId);
    }
}
