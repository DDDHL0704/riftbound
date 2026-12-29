using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class RestrictedPowerPlayTests
{
    [Theory]
    [InlineData("VEN·058", true)]
    [InlineData("OGN·219/298", false)]
    public async Task OrnnPowerPaysForTheStolenDominusGrantOnlyOnEquipment(string card, bool equipment)
    {
        var state = Put(Create(), "LEGEND", "SFD·189/221", "P1", "LEGEND");
        state = Put(state, "TARGET", card, "P1", "HAND");
        state = Put(state, "STEAL", "OGN·080/298", "P1", "HAND");
        state = Put(state, "DOMINUS", "VEN·142", "P2", "HAND");
        var game = new Driver(state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(10, 4) } });
        await game.Act("P1", new PlayCardCommand("TARGET", card, [], Destination: "BASE"));
        await game.Act("P1", new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:OTHER", []));
        await game.Act("P1", new PassFocusCommand());
        await game.Act("P2", new PlayCardCommand("DOMINUS", "VEN·142", ["ENEMY"]));
        var spell = Assert.Single(game.State.StackItems).StackItemId;
        await game.Act("P2", new PassPriorityCommand());
        await game.Act("P1", new PlayCardCommand("STEAL", "OGN·080/298", [spell]));
        await game.Top();
        var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        var target = Assert.Single(request.Options, o => o.ObjectIds?.Contains("TARGET") == true);
        await game.Act("P1", new PayCostCommand(request.Id, "RULE_REPLACEMENT", [target.Id]));
        await game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", ["CONFIRM"]));
        await HostileTakeoverDelayedControlTests.ToMain(game);
        var grant = Assert.Single(game.Events(), e => e.Event.Kind == "TEMPORARY_ACTIVATED_ABILITY_GRANTED").Event.Payload["abilityId"];
        await game.Act("P1", new LegendActCommand("LEGEND", LegendActionAbilityCatalog.OrnnLegendAbilityId, [], []));
        Assert.Equal(1, game.State.RunePools["P1"].Power);
        Assert.Equal(1, game.State.RunePools["P1"].EquipmentOnlyPower);
        Assert.True(game.State.CardObjects["TARGET"].IsExhausted);
        await game.ColdCheckpoint();

        var command = new ActivateAbilityCommand("TARGET", (string)grant!, []);
        if (!equipment)
        {
            Assert.DoesNotContain(CommandTypes.ActivateAbility, game.PromptFor("P1").EnabledActions());
            await Reject(game.State, "P1", command);
            return;
        }
        var requirement = AnimatedTokenTypeTests.AbilityRequirement(game, "TARGET", command.AbilityId);
        Assert.Equal(2, requirement["availablePower"]);
        Assert.Equal(2, requirement["availablePowerWithPaymentResources"]);
        await game.Act("P1", command);
        Assert.Equal(0, game.State.RunePools["P1"].Power);
        Assert.Equal(0, game.State.RunePools["P1"].EquipmentOnlyPower);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.False(game.State.CardObjects["TARGET"].IsExhausted);
        await game.ColdCheckpoint();
    }

    public static IEnumerable<object[]> Plays()
        => from kind in new[] { "spell", "equipment", "unit" }
           from spellResource in new[] { false, true }
           from explicitSpend in new[] { false, true }
           select new object[] { kind, spellResource, explicitSpend };

    [Theory]
    [MemberData(nameof(Plays))]
    public async Task OnlyTheActualEligibleCardCanSpendBankedLegendPower(
        string kind, bool spellResource, bool explicitSpend)
    {
        var no = kind switch { "spell" => "UNL-010/219", "equipment" => "OGN·063/298", _ => "SFD·143/221" };
        var initial = Position(no, spellResource);
        var game = new Driver(initial);
        var ability = spellResource ? LegendActionAbilityCatalog.KaisaLegendAbilityId : LegendActionAbilityCatalog.OrnnLegendAbilityId;
        await game.Act("P1", new LegendActCommand("LEGEND", ability, [], []));
        var expected = kind == (spellResource ? "spell" : "equipment");
        var command = new PlayCardCommand("CARD", no, kind == "unit" ? [] : ["HOST"],
            OptionalCosts: explicitSpend ? ["POWER_SPEND:A:1"] : [], Destination: kind == "unit" ? "BASE" : "");
        var before = MatchStateHasher.Hash(game.State);
        var eventCount = game.Events().Length;
        var quote = new CoreRuleEngine().PreviewPlayCard(game.State, "P1", PlayCostPreviewTests.Request(game.State, command));
        Assert.Equal(expected, quote.CanPay);
        Assert.Equal(before, MatchStateHasher.Hash(game.State));
        if (expected)
        {
            Assert.True(quote.IsValid, quote.Message);
            Assert.Equal(1, quote.Cost!.AvailableRainbowPower);
            Assert.Equal(0, quote.Cost.MissingPower);
            Assert.Equal(0, quote.Cost.RemainingRainbowPower);
        }
        else if (!explicitSpend)
        {
            Assert.True(quote.IsValid, quote.Message);
            Assert.Equal(0, quote.Cost!.AvailableRainbowPower);
            Assert.Equal(1, quote.Cost.MissingPower);
            Assert.Null(quote.Cost.RemainingRainbowPower);
        }

        var raw = JsonSerializer.SerializeToNode(command, command.GetType(), Web)!.AsObject();
        var prompt = ResolutionResult.BuildPrompts(game.State)["P1"];
        raw["promptId"] = prompt.PromptId; raw["snapshotTick"] = game.State.Tick;
        await game.ActRetained(new("P1", "restricted-power-play", JsonSerializer.SerializeToElement(raw, Web)), expected);
        if (expected)
        {
            Assert.Equal(0, game.State.RunePools["P1"].TotalStoredPower);
            Assert.Equal(0, game.State.RunePools["P1"].Power);
            var paid = Assert.Single(game.Events().Skip(eventCount), e => e.Event.Kind == "COST_PAID").Event;
            Assert.Equal(spellResource ? "PLAY_SPELL" : "EQUIPMENT", paid.Payload["powerPurpose"]);
            Assert.Equal(1, paid.Payload["totalPowerCost"]);
        }
        else
        {
            Assert.Equal(before, MatchStateHasher.Hash(game.State));
            Assert.Equal(eventCount, game.Events().Length);
            Assert.Equal(1, game.State.RunePools["P1"].TotalStoredPower);
        }
        await game.Replay();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyEquipmentResourceCanPayAnActualEquipmentAssembly(bool spellResource)
    {
        var initial = OfficialHoldSequenceTests.AddLegend(ImposedMovementContinuationTests.WithPool(
            ArmamentMightTests.Position() with { Tick = 0 }, RunePool.Empty),
            spellResource ? "OGN·247/298" : "SFD·189/221");
        var game = new Driver(initial);
        await game.Act("P1", new LegendActCommand("LEGEND", spellResource
            ? LegendActionAbilityCatalog.KaisaLegendAbilityId : LegendActionAbilityCatalog.OrnnLegendAbilityId, [], []));
        var prompt = ResolutionResult.BuildPrompts(game.State)["P1"];
        Assert.Equal(!spellResource, (prompt.Candidates ?? []).Any(c => c.Action == CommandTypes.AssembleEquipment
            && (c.Sources ?? []).Any(s => s.Id == "GEAR")));
        var command = new AssembleEquipmentCommand("GEAR", "HOST", ["ASSEMBLE_RED"]);
        var raw = JsonSerializer.SerializeToNode(command, command.GetType(), Web)!.AsObject();
        raw["promptId"] = prompt.PromptId; raw["snapshotTick"] = game.State.Tick;
        var before = MatchStateHasher.Hash(game.State);
        await game.ActRetained(new("P1", "restricted-power-assemble", JsonSerializer.SerializeToElement(raw, Web)), !spellResource);
        if (!spellResource)
        {
            Assert.Equal(0, game.State.RunePools["P1"].TotalStoredPower);
            Assert.Equal("EQUIPMENT", Assert.Single(game.Events(), e => e.Event.Kind == "COST_PAID").Event.Payload["powerPurpose"]);
            await game.Top();
            Assert.Equal("HOST", game.State.CardObjects["GEAR"].AttachedToObjectId);
        }
        else
        {
            Assert.Equal(before, MatchStateHasher.Hash(game.State));
            Assert.Equal(1, game.State.RunePools["P1"].SpellOnlyPower);
            Assert.Null(game.State.CardObjects["GEAR"].AttachedToObjectId);
        }
        await game.Replay();
    }

    internal static MatchState Position(string no, bool spellResource)
    {
        // Explicit turn-three local fixture; this is not a complete legal opening.
        var state = PlayCostPreviewTests.Position(new(10, 0), no) with { Tick = 0 };
        state = state with
        {
            PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones)
            { ["P1"] = state.PlayerZones["P1"] with { Base = ["HOST"] } },
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects)
            {
                ["CARD"] = OfficialGarenConquestBattlefieldCountTests.Printed("CARD", no, "P1"),
                ["P2-CARD"] = OfficialGarenConquestBattlefieldCountTests.Printed("P2-CARD", no, "P2"),
                ["HOST"] = OfficialGarenConquestBattlefieldCountTests.Printed("HOST", "OGN·001/298", "P1")
            },
            ObjectLocations = new Dictionary<string, ObjectLocationState>
            { ["CARD"] = new("P1", "HAND"), ["P2-CARD"] = new("P2", "HAND"), ["HOST"] = new("P1", "BASE") }
        };
        return OfficialHoldSequenceTests.AddLegend(state, spellResource ? "OGN·247/298" : "SFD·189/221");
    }

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
}
