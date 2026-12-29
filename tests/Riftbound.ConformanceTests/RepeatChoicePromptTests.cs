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

    private static async Task<Driver> Position(string card, bool gate = false, RunePool? pool = null)
    {
        var state = Put(VenUnitEntryBasicTests.Position(card), "SECOND", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        state = Put(state, "FODDER", "OGN·219/298", "P1", "HAND");
        if (gate) state = Put(state, "GATE", "SFD·078/221", "P1", "BASE");
        if (pool is not null) state = state with { RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = pool } };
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
        if (name.EndsWith(Gate, StringComparison.Ordinal))
            Assert.Equal("P1 的下一个法术获得预时之门回响", Assert.Single(game.Events(),
                e => e.Event.Kind == "BATTLEFIELD_TRIGGER_RESOLVED").Event.Description);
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
        var pool = game.State.RunePools["P1"];
        await game.PlayQuoted("P1", new("UNIT", card, ["SECOND"],
            OptionalCosts: ["DISCARD_HAND_CARD:FODDER", "ECHO"], RepeatChoices: [new("", ["SECOND"])]));
        // 牌面 3 法力，回响再付 3 法力；法盾按两次各付 1 符能。
        Assert.Equal(pool.Mana - 6, game.State.RunePools["P1"].Mana);
        Assert.Equal(pool.TotalPower - 2, game.State.RunePools["P1"].TotalPower);
        await game.Top();
        Assert.Contains("FODDER", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal(new[] { 5, 5 }, game.Events().Where(e => e.Event.Kind == "DAMAGE_APPLIED")
            .Select(e => Assert.IsType<int>(e.Event.Payload["damage"])));
    }

    [Fact]
    public async Task AGrantedEchoDoesNotReplaceTheColouredExtraCost()
    {
        // CN 820.3：橙色符能和回响各付各的。预时之门先付 1 符能；3 法力牌面、3 法力回响、1 橙色，加上两次法盾 2 符能，正好付完。
        const string card = "VEN·083";
        var game = await Position(card, gate: true, pool: new(6, 4));
        await game.PlayQuoted("P1", new("UNIT", card, ["ALLY", "ENEMY"],
            OptionalCosts: ["SPEND_POWER:orange:1", "ECHO"], RepeatChoices: [new("", ["ALLY", "SECOND"])]));
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        await game.Top();
        // 两次都带上付费换来的 +2。
        Assert.Equal(new[] { 6, 8 }, game.Events().Where(e => e.Event.Kind == "DAMAGE_APPLIED"
                && Equals(e.Event.Payload.GetValueOrDefault("damageSourceObjectId"), "ALLY"))
            .Select(e => Assert.IsType<int>(e.Event.Payload["damage"])));
    }

    [Fact]
    public async Task AnEchoGivenByAUnitInTheShowdownIsNamedToo()
    {
        const string card = "SFD·034/221", echo = "ECHO:SOURCE:SYNDRA";
        var game = new Driver(Put((await Position(card)).State, "SYNDRA", "UNL-146/219", "P1", "BASE"));
        await game.Act("P1", new MoveUnitCommand("SYNDRA", "BASE", "BATTLEFIELD:OTHER", []));
        Assert.Equal(new[] { "ECHO", echo }, Assert.IsAssignableFrom<IReadOnlyList<string>>(Row(game)["repeatCostChoiceIds"]));
        var pool = game.State.RunePools["P1"];
        await game.PlayQuoted("P1", new("UNIT", card, ["ALLY"], OptionalCosts: [echo], RepeatChoices: [new("", ["SYNDRA"])]));
        Assert.Equal(pool.Mana - 4, game.State.RunePools["P1"].Mana);
        Assert.Equal(pool.TotalPower - 1, game.State.RunePools["P1"].TotalPower);
        await game.Top();
        Assert.Equal(2, game.State.CardObjects["ALLY"].UntilEndOfTurnPowerModifier);
        Assert.Equal(2, game.State.CardObjects["SYNDRA"].UntilEndOfTurnPowerModifier);
    }

    [Fact]
    public async Task EachAttachedCopyOfTheShowdownTextOffersItsOwnOneUseEcho()
    {
        const string card = "SFD·034/221";
        var state = Put((await Position(card)).State, "SYNDRA", "UNL-146/219", "P1", "BASE");
        var game = new Driver(Put(state, "SONG", "SFD·059/221", "P1", "BASE"));
        await game.Act("P1", new AssembleEquipmentCommand("SONG", "SYNDRA", ["ASSEMBLE_GREEN"]));
        await game.Top();
        Assert.Equal("SYNDRA", game.State.CardObjects["SONG"].AttachedToObjectId);
        await game.Act("P1", new MoveUnitCommand("SYNDRA", "BASE", "BATTLEFIELD:OTHER", []));
        var costs = Assert.IsAssignableFrom<IReadOnlyList<string>>(Row(game)["repeatCostChoiceIds"]).ToArray();
        Assert.Equal(new[] { "ECHO", "ECHO:SOURCE:SYNDRA", "ECHO:SOURCE:SYNDRA:2" }, costs);
        SpellRepeatChoice[] repeats = [new("", ["SYNDRA"]), new("", ["ALLY"])];
        await Reject(game.State, "P1", new PlayCardCommand("UNIT", card, ["ALLY"],
            OptionalCosts: [costs[2], costs[2]], RepeatChoices: repeats));
        var pool = game.State.RunePools["P1"];
        await game.PlayQuoted("P1", new("UNIT", card, ["ALLY"], OptionalCosts: costs[1..], RepeatChoices: repeats));
        Assert.Equal(pool.Mana - 6, game.State.RunePools["P1"].Mana);
        Assert.Equal(pool.TotalPower - 2, game.State.RunePools["P1"].TotalPower);
        await game.Top();
        Assert.Equal(4, game.State.CardObjects["ALLY"].UntilEndOfTurnPowerModifier);
        Assert.Equal(2, game.State.CardObjects["SYNDRA"].UntilEndOfTurnPowerModifier);
        await game.Replay();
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
