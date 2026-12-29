using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class WardSelectionTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static Driver Open(string card, int mana, int power, bool haisu)
    {
        var state = Put(Create(haisu ? "VEN·158" : "OGN·296/298"), "SPELL", card, "P1", "HAND");
        if (haisu) state = RadUnitEffectTestFixture.Place(state, "ALLY", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "OTHER-ENEMY", "OGN·219/298", "P2", "BASE");
        var cards = new Dictionary<string, CardObjectState>(state.CardObjects);
        foreach (var id in new[] { "ENEMY", "OTHER-ENEMY" })
            cards[id] = cards[id] with { Tags = [..cards[id].Tags, "法盾2"] };
        return new(state with { CardObjects = cards, RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(mana, power) } });
    }

    private static JsonElement Row(Driver game)
    {
        var play = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Enabled && c.Action == CommandTypes.PlayCard);
        return Assert.Single(JsonSerializer.SerializeToElement(play.Metadata!["sourceRequirements"], JsonSerializerOptions.Web).EnumerateArray());
    }

    [Fact]
    public async Task PerfectFinaleCanWaiveBaseWardWithADifferentBattlefieldMode()
    {
        const string card = "UNL-182/219", first = "BASE_UNIT_DAMAGE_3", second = "BATTLEFIELD_UNIT_DAMAGE_2";
        var game = Open(card, 5, 0, true);
        var rows = CommonCostTests.Requirements(game, CommandTypes.PlayCard).ToArray();
        JsonElement Mode(string mode) => JsonSerializer.SerializeToElement(
            Assert.Single(rows, row => Equals(row["mode"], mode)), JsonSerializerOptions.Web);
        Offers(Mode(first), 0, "ENEMY");
        Offers(Mode(second), 0, "ALLY");
        Assert.Contains(Mode(first).GetProperty("optionalCostChoices").EnumerateArray(),
            c => c.GetProperty("id").GetString() == "ECHO");
        await game.PlayQuoted("P1", new("SPELL", card, ["ENEMY"], Mode: first,
            OptionalCosts: ["ECHO"], RepeatChoices: [new(second, ["ALLY"])]));
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        Assert.Equal(0, Assert.Single(game.Events(), e => e.Event.Kind == "COST_PAID").Event.Payload["spellshieldTaxPower"]);
        await game.Top();
        await game.Replay();
    }

    [Theory]
    [InlineData("OGN·248/298", 7, 5)]
    [InlineData("VEN·150", 3, 3)]
    public async Task PaymentFactsPriceEveryWardSelection(string card, int mana, int power)
    {
        var game = Open(card, mana, power, false);
        var row = Row(game);
        var rain = card == "OGN·248/298";
        string[] targets = rain ? ["ENEMY", "ALLY", "ALLY", "ALLY", "ALLY", "ALLY"] : ["ENEMY", "ALLY"];
        var excess = targets.ToArray();
        excess[1] = rain ? "ENEMY" : "OTHER-ENEMY";
        await Reject(game.State, "P1", new PlayCardCommand("SPELL", card, excess));
        await game.PlayQuoted("P1", new("SPELL", card, targets));
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        await game.Top();
        await game.Replay();
        Assert.Empty(row.GetProperty("legalTargetSelections").EnumerateArray());
        var payment = row.GetProperty("targetPayment");
        Assert.False(payment.TryGetProperty("maxSpellshieldPower", out _));
        var taxes = payment.GetProperty("spellshieldTaxPowerByTargetObjectId");
        Assert.Equal(2, taxes.GetProperty("ENEMY").GetInt32());
        Assert.Equal(2, taxes.GetProperty("OTHER-ENEMY").GetInt32());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnExemptionMayComeFromEitherExecution(bool enemyFirst)
    {
        const string card = "SFD·080/221";
        var game = Open(card, 2, 2, true);
        var row = Row(game);
        var play = new PlayCardCommand("SPELL", card, [enemyFirst ? "ENEMY" : "ALLY"], OptionalCosts: ["ECHO"],
            RepeatChoices: [new("", [enemyFirst ? "ALLY" : "ENEMY"])]);
        await game.PlayQuoted("P1", play);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        await game.Top();
        Assert.Equal(1, game.State.CardObjects["ENEMY"].Damage);
        Assert.Equal(1, game.State.CardObjects["ALLY"].Damage);
        await game.Replay();
        var choices = row.GetProperty("targetChoicesByIndex").GetProperty("0").EnumerateArray();
        Assert.Contains(choices, choice => choice.GetProperty("id").GetString() == "ENEMY");
        Assert.Contains("ALLY", row.GetProperty("targetPayment").GetProperty("ignoresSpellshieldTargetObjectIds").Deserialize<string[]>()!);
    }

    private static Driver WithWard(string card, RunePool pool, bool fields)
    {
        var state = Put(Create(fields ? "VEN·158" : "OGN·275/298"), "SPELL", card, "P1", "HAND");
        if (fields)
        {
            state = RadUnitEffectTestFixture.Place(state, "ALLY", "P1", "BATTLEFIELD", "BF");
            state = Put(state, "OTHER", "VEN·164", "P2", "BATTLEFIELD", "OTHER");
            state = Put(state, "TOMB", "OGN·219/298", "P1", "BATTLEFIELD", "OTHER");
        }
        else
        {
            state = Put(state, "B", "OGN·219/298", "P2", "BASE");
            state = Put(state, "C", "OGN·219/298", "P2", "BASE");
        }
        var cards = new Dictionary<string, CardObjectState>(state.CardObjects);
        foreach (var id in state.PlayerZones["P2"].Base)
            cards[id] = cards[id] with { Tags = [..cards[id].Tags, CardObjectTags.Spellshield] };
        return new(state with { CardObjects = cards,
            RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = pool } });
    }

    private static async Task ShortOnePower(Driver game, PlayCardCommand play)
    {
        var quote = new CoreRuleEngine().PreviewPlayCard(game.State, "P1", PlayCostPreviewTests.Request(game.State, play));
        Assert.True(quote.IsValid, quote.Message);
        Assert.False(quote.CanPay);
        Assert.Equal(1, quote.Cost!.MissingPower);
        await Reject(game.State, "P1", play);
    }

    [Fact]
    public async Task HaisuCannotBorrowTheDiscountFromAnUnchosenTombForEcho()
    {
        const string card = "SFD·080/221";
        var game = WithWard(card, new(2, 0, new Dictionary<string, int> { [RuneTrait.Blue] = 1 }), true);
        var row = Row(game);
        var play = new PlayCardCommand("SPELL", card, ["ENEMY"], OptionalCosts: ["ECHO"],
            RepeatChoices: [new("", ["ALLY"])]);
        await ShortOnePower(game, play);
        await game.PlayQuoted("P1", play with { TargetObjectIds = ["TOMB"] });
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        await game.Top();
        await game.Replay();
        Offers(row, 0, "ENEMY");
        Assert.Contains(row.GetProperty("optionalCostChoices").EnumerateArray(), c => c.GetProperty("id").GetString() == "ECHO");
    }

    [Fact]
    public async Task RainGetsOnlyTheDiscountOfASelectedBattlefield()
    {
        const string card = "OGN·248/298";
        var game = WithWard(card, new(7, 8), true);
        var row = Row(game);
        for (var i = 0; i < 6; i++) Offers(row, i, "ENEMY");
        var payment = row.GetProperty("targetPayment");
        var targets = Enumerable.Repeat("ENEMY", 6).ToArray();
        await ShortOnePower(game, new("SPELL", card, targets));
        await game.PlayQuoted("P1", new("SPELL", card, [..targets[..5], "TOMB"]));
        Assert.Equal(1, game.State.RunePools["P1"].TotalPower);
        await game.Top();
        await game.Replay();
        Assert.False(payment.TryGetProperty("maxSpellshieldPower", out _));
        var discounts = payment.GetProperty("discountByTargetObjectId");
        Assert.False(discounts.TryGetProperty("ENEMY", out _));
        Assert.Equal("OTHER", discounts.GetProperty("TOMB").GetProperty("powerField").GetString());
        Assert.Equal(1, discounts.GetProperty("TOMB").GetProperty("power").GetInt32());
    }

    [Fact]
    public async Task BellowsMayPayWardForAllSixSelectionsAcrossTwoExecutions()
    {
        const string card = "SFD·080/221";
        var game = WithWard(card, new(2, 6, new Dictionary<string, int> { [RuneTrait.Blue] = 2 }), false);
        var row = Row(game);
        var payment = row.GetProperty("targetPayment");
        Assert.Contains(row.GetProperty("optionalCostChoices").EnumerateArray(), c => c.GetProperty("id").GetString() == "ECHO");
        string[] targets = ["ENEMY", "B", "C"];
        for (var i = 0; i < targets.Length; i++) Offers(row, i, targets[i]);
        var play = new PlayCardCommand("SPELL", card, targets, OptionalCosts: ["ECHO"], RepeatChoices: [new("", targets)]);
        var quote = new CoreRuleEngine().PreviewPlayCard(game.State, "P1", PlayCostPreviewTests.Request(game.State, play));
        Assert.True(quote.CanPay, quote.Message);
        Assert.Equal(6, quote.Cost!.GenericPower);
        await game.PlayQuoted("P1", play);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        await game.Top();
        await game.Replay();
        Assert.False(payment.TryGetProperty("maxSpellshieldPower", out _));
        foreach (var id in targets)
            Assert.Equal(1, payment.GetProperty("spellshieldTaxPowerByTargetObjectId").GetProperty(id).GetInt32());
    }

    private static void Offers(JsonElement row, int index, string id)
        => Assert.Contains(row.GetProperty("targetChoicesByIndex").GetProperty(index.ToString()).EnumerateArray(),
            choice => choice.GetProperty("id").GetString() == id);

    [Fact]
    public async Task WildMightCanWaiveWardOnItsFirstExecutionThroughItsEcho()
    {
        const string card = "SFD·034/221";
        var game = Open(card, 4, 0, true);
        var row = Row(game);
        Offers(row, 0, "ENEMY");
        Offers(row, 0, "ALLY");
        Assert.Contains(row.GetProperty("optionalCostChoices").EnumerateArray(), c => c.GetProperty("id").GetString() == "ECHO");
        var play = new PlayCardCommand("SPELL", card, ["ENEMY"], OptionalCosts: ["ECHO"], RepeatChoices: [new("", ["ALLY"])]);
        await game.PlayQuoted("P1", play);
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        await game.Top();
        await game.Replay();
    }

    [Fact]
    public async Task GateUsesOnlySelectedDiscountsForPreviewAndPayment()
    {
        const string card = "VEN·150";
        var discounted = WithWard(card, new(3, 0), true);
        Assert.Equal(0, Row(discounted).GetProperty("minimumPrintedPowerShortfall").GetInt32());
        await discounted.PlayQuoted("P1", new("SPELL", card, ["TOMB"]));
        Assert.Equal(0, discounted.State.RunePools["P1"].Mana);
        await discounted.Top();
        await discounted.Replay();

        var game = WithWard(card, new(3, 1), true);
        var row = Row(game);
        Offers(row, 0, "TOMB");
        Assert.Equal("OTHER", row.GetProperty("targetPayment").GetProperty("discountByTargetObjectId")
            .GetProperty("TOMB").GetProperty("powerField").GetString());
        foreach (var targets in new string[][] { [], ["ALLY"], ["TOMB"] })
        {
            var play = new PlayCardCommand("SPELL", card, targets);
            var branch = new Driver(game.State);
            var quote = new CoreRuleEngine().PreviewPlayCard(branch.State, "P1", PlayCostPreviewTests.Request(branch.State, play));
            Assert.True(quote.CanPay, quote.Message);
            Assert.Equal(3, quote.Cost!.Mana);
            var expected = targets.Contains("TOMB") ? 0 : 1;
            Assert.Equal(expected, quote.Cost.GenericPower + quote.Cost.PowerByTrait.Values.Sum());
            await branch.PlayQuoted("P1", play);
            Assert.Equal(1 - expected, branch.State.RunePools["P1"].TotalPower);
            Assert.Equal(0, branch.State.RunePools["P1"].Mana);
            await branch.Top();
            await branch.Replay();
        }
    }

    [Fact]
    public async Task PlainSpellStillHidesUnreachableWard()
    {
        const string card = "SFD·034/221";
        var game = Open(card, 2, 0, false);
        var row = Row(game);
        Assert.DoesNotContain(row.GetProperty("targetChoicesByIndex").GetProperty("0").EnumerateArray(),
            c => c.GetProperty("id").GetString() == "ENEMY");
        Offers(row, 0, "ALLY");
        await Reject(game.State, "P1", new PlayCardCommand("SPELL", card, ["ENEMY"]));
        await game.PlayQuoted("P1", new("SPELL", card, ["ALLY"]));
        Assert.Equal(0, game.State.RunePools["P1"].Mana);
        await game.Top();
        await game.Replay();
    }

    [Fact]
    public async Task HaisuPromptWithTwelveUnitsAndTwoEchoes()
    {
        const string card = "SFD·080/221";
        var state = Put(Create("VEN·158"), "GATE", "SFD·078/221", "P1", "BASE");
        state = RadUnitEffectTestFixture.Place(state, "ALLY", "P1", "BATTLEFIELD", "BF");
        for (var i = 1; i < 12; i++) state = Put(state, "U" + i, "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "SPELL", card, "P1", "HAND");
        var game = new Driver(state with {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["ENEMY"] = state.CardObjects["ENEMY"] with { Tags = [..state.CardObjects["ENEMY"].Tags, CardObjectTags.Spellshield] } },
            RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(2, 2) } });
        await game.Act("P1", new ActivateAbilityCommand("GATE", P4ActivatedAbilityCatalog.NextSpellEchoAbilityId, []));
        await game.Top();
        Assert.True(CardBehaviorRegistry.TryGetByCardNo(card, out var spell));
        Assert.Equal(2, EchoCostRules.Available(game.State, "P1", spell).Count);
        _ = ResolutionResult.BuildPrompts(game.State);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 10; i++)
            _ = ResolutionResult.BuildPrompts(game.State);
        timer.Stop();
        output.WriteLine($"Haisu 10 builds: {timer.Elapsed.TotalMilliseconds:F2} ms");
        Offers(Row(game), 0, "ALLY");
        await game.PlayQuoted("P1", new("SPELL", card, ["ALLY"]));
        await game.Top();
        await game.Replay();
    }
}
