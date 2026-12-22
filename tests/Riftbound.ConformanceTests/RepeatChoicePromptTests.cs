using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

// CN 820.2.a: an extra execution may choose differently, so the prompt names each cost that adds one.
public sealed class RepeatChoicePromptTests
{
    private const string Finale = "UNL-182/219";
    private const string Gate = "预时之门";

    private static async Task<Driver> Position(string card, bool gate = false)
    {
        var state = Put(VenUnitEntryBasicTests.Position(card), "SECOND", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "FODDER", "OGN·219/298", "P1", "HAND");
        if (gate) state = Put(state, "GATE", "SFD·078/221", "P1", "BASE");
        var game = new Driver(state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["ENEMY"] = state.CardObjects["ENEMY"] with { IsExhausted = true, Tags = [CardObjectTags.UnitCard, CardObjectTags.Spellshield] },
            ["SECOND"] = state.CardObjects["SECOND"] with { IsExhausted = true, Tags = [CardObjectTags.UnitCard, CardObjectTags.Spellshield] } } });
        if (gate)
        {
            await game.Act("P1", new ActivateAbilityCommand("GATE", P4ActivatedAbilityCatalog.NextSpellEchoAbilityId, []));
            await game.Top();
        }
        return game;
    }

    private static IReadOnlyDictionary<string, object?> Row(Driver game, string? mode = null)
        => Assert.Single(CommonCostTests.Requirements(game, CommandTypes.PlayCard),
            row => Equals(row["sourceObjectId"], "UNIT") && (mode is null || Equals(row["mode"], mode)));

    [Theory]
    [InlineData("大幕渐起", "UNL-009/219")]
    [InlineData("火箭轰击", "SFD·077/221")]
    [InlineData("完美谢幕", Finale)]
    [InlineData("怒吼清算", "UNL-017/219")]
    [InlineData(Gate, "SFD·034/221")]
    [InlineData("怒吼清算和" + Gate, "UNL-017/219")]
    public async Task ThePromptNamesTheRepeatCostsAndEachExecutionKeepsItsOwnChoices(string name, string card)
    {
        var game = await Position(card, gate: name.EndsWith(Gate, StringComparison.Ordinal));
        var (offered, mode, targets, repeats, wards) = name switch
        {
            "火箭轰击" => (new[] { "ECHO" }, "BASE_UNIT_DAMAGE_4", new[] { "ENEMY" },
                new SpellRepeatChoice[] { new("DESTROY_EQUIPMENT", ["GEAR"]) }, 1),
            "完美谢幕" => (["ECHO", "ECHO:PRINTED:2", "ECHO:PRINTED:3"], "DRAW_1", [],
                [new("BASE_UNIT_DAMAGE_3", ["ENEMY"]), new("BATTLEFIELD_UNIT_POWER_MINUS_4", ["SECOND"])], 2),
            "怒吼清算" => (["DISCARD_HAND_CARD:FODDER"], "", ["ENEMY"], [new("", ["SECOND"])], 2),
            "怒吼清算和" + Gate => (["DISCARD_HAND_CARD:FODDER", "ECHO"], "", ["ENEMY"], [new("", ["SECOND"]), new("", ["ALLY"])], 2),
            // CN 820.1.c.2 / 820.3: the printed echo and the one the gate gives are paid separately, one execution each.
            Gate => (["ECHO", "ECHO:GRANTED:1"], "", ["ENEMY"], [new("", ["SECOND"]), new("", ["ALLY"])], 2),
            _ => (["ECHO"], "", ["ENEMY"], [new("", ["SECOND"])], 2)
        };
        var row = Row(game, mode.Length == 0 ? null : mode);
        Assert.Equal(offered.Order(), Assert.IsAssignableFrom<IReadOnlyList<string>>(row["repeatCostChoiceIds"]).Order());
        Assert.Equal(name == "完美谢幕", row.ContainsKey("requiresDistinctRepeatModes"));

        var command = new PlayCardCommand("UNIT", card, targets, Mode: mode,
            OptionalCosts: offered.Take(repeats.Length).ToArray(), RepeatChoices: repeats);
        var quote = new CoreRuleEngine().PreviewPlayCard(game.State, "P1", PlayCostPreviewTests.Request(game.State, command));
        Assert.True(quote.CanPay, quote.Message);
        Assert.Equal(wards, Assert.Single(quote.Cost!.Adjustments, a => a.Label == "法盾费用").Power);
        var power = game.State.RunePools["P1"].TotalPower;
        await game.Act("P1", command);
        Assert.Equal(quote.Cost.GenericPower + quote.Cost.PowerByTrait.Values.Sum(), power - game.State.RunePools["P1"].TotalPower);
        await game.Top();

        var (first, second) = (game.State.CardObjects["ENEMY"], game.State.CardObjects["SECOND"]);
        switch (name)
        {
            case "大幕渐起":
                Assert.False(first.IsExhausted);
                Assert.False(second.IsExhausted);
                break;
            case "火箭轰击":
                Assert.Contains("ENEMY", game.State.PlayerZones["P2"].Graveyard);
                Assert.Contains("GEAR", game.State.PlayerZones["P1"].Graveyard);
                break;
            case "完美谢幕":
                Assert.Contains("P1-DRAW-1", game.State.PlayerZones["P1"].Hand);
                Assert.Equal(3, first.Damage);
                Assert.Equal(-4, second.UntilEndOfTurnPowerModifier);
                break;
            case Gate:
                Assert.Equal(2, first.UntilEndOfTurnPowerModifier);
                Assert.Equal(2, second.UntilEndOfTurnPowerModifier);
                Assert.Equal(2, game.State.CardObjects["ALLY"].UntilEndOfTurnPowerModifier);
                break;
            default:
                Assert.Contains("FODDER", game.State.PlayerZones["P1"].Graveyard);
                foreach (var id in targets.Concat(repeats.SelectMany(repeat => repeat.TargetObjectIds)))
                    Assert.Contains(game.State.CardObjects[id].UntilEndOfTurnEffects,
                        e => e.StartsWith("COMBAT_KEYWORD:强攻4", StringComparison.Ordinal));
                break;
        }
    }

    [Fact]
    public async Task AGrantedEchoIsPaidBesideTheDiscardThatRaisesTheDamage()
    {
        // CN 820.3: the two extra costs are independent. Both executions deal the 5 damage bought by discarding.
        const string card = "VEN·008";
        var game = await Position(card, gate: true);
        await game.PlayQuoted("P1", new("UNIT", card, ["SECOND"],
            OptionalCosts: ["DISCARD_HAND_CARD:FODDER", "ECHO"], RepeatChoices: [new("", ["SECOND"])]));
        await game.Top();
        Assert.Contains("FODDER", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(new[] { 5, 5 }, game.Events().Where(e => e.Event.Kind == "DAMAGE_APPLIED")
            .Select(e => Assert.IsType<int>(e.Event.Payload["damage"])));
    }

    [Fact]
    public async Task TheSameEchoCannotBePaidTwice()
        => await Reject((await Position("SFD·034/221", gate: true)).State, "P1",
            new PlayCardCommand("UNIT", "SFD·034/221", ["ALLY"], OptionalCosts: ["ECHO", "ECHO"]));

    [Fact]
    public async Task ASpellThatCannotChooseAgainKeepsItsEchoWithoutTheField()
    {
        // 洞察的牌结算时才看牌库，没有可以提前另选的内容。
        var row = Row(await Position("VEN·056", gate: true));
        Assert.Contains(Assert.IsAssignableFrom<IEnumerable<ActionPromptChoiceDto>>(row["optionalCostChoices"]), c => c.Id == "ECHO");
        Assert.False(row.ContainsKey("repeatCostChoiceIds"));
    }
}
