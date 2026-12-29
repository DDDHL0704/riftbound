using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class WardSelectionTests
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

    [Theory]
    [InlineData("OGN·248/298", 7, 5)]
    [InlineData("VEN·150", 3, 3)]
    public async Task PaymentLimitCountsEveryWardSelection(string card, int mana, int power)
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
        var limits = row.GetProperty("targetPayment");
        Assert.Equal(2, limits.GetProperty("maxSpellshieldPower").GetInt32());
        var taxes = limits.GetProperty("spellshieldTaxPowerByTargetObjectId");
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
}
