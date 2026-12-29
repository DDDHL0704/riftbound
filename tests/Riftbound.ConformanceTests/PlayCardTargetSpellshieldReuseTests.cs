using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.SignalR;
using Riftbound.Api.Hubs;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class PlayCardTargetSpellshieldReuseTests
{
    private const string Rain = "OGN·248/298", Gate = "VEN·150", Starfall = "OGN·029/298";
    private const string Bellows = "SFD·080/221";

    [Theory]
    [InlineData(Rain, 7, 3, 6)]
    [InlineData(Gate, 3, 1, 4)]
    public async Task LargeWardPromptsAreBoundedAndOnlyOfferTargetsThatCanBePaidFor(
        string card, int mana, int power, int slots)
    {
        // Catch a return to full enumeration on a small board before trying 24^6.
        var state = WithWard(Put(Create(), "SPELL", card, "P1", "HAND"));
        Assert.Empty(Row(state).GetProperty("legalTargetSelections").EnumerateArray());
        foreach (var player in new[] { "P1", "P2" })
            for (var i = 1; i < 12; i++)
                state = Put(state, player + "-" + i, "OGN·219/298", player, "BASE");

        var limited = Budget(state, mana, power);
        var prompt = ResolutionResult.BuildPrompts(limited)["P1"];
        var wire = new JsonHubProtocolOptions().PayloadSerializerOptions;
        wire.Converters.Add(new JsonStringEnumConverter());
        PromptWireProjection.Configure(wire);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(prompt, wire);
        Assert.True(bytes.Length < 256 * 1024, $"Prompt size: {bytes.Length}");
        var play = Assert.Single(prompt.Candidates!, c => c.Enabled && c.Action == CommandTypes.PlayCard);
        Assert.DoesNotContain(play.Targets!, target => target.Id == "ENEMY");
        var row = Row(prompt);
        Assert.Empty(row.GetProperty("legalTargetSelections").EnumerateArray());
        for (var index = 0; index < slots; index++)
        {
            var ids = Ids(row, index);
            Assert.Equal(23, ids.Length);
            Assert.DoesNotContain("ENEMY", ids);
        }

        string[] targets = card == Rain ? ["ENEMY", "ALLY", "ALLY", "ALLY", "ALLY", "ALLY"] : ["ENEMY"];
        var cast = new PlayCardCommand("SPELL", card, targets);
        await Reject(limited, "P1", cast);
        var game = new Driver(Budget(state, mana, power + 2));
        var full = Row(game.State);
        for (var index = 0; index < slots; index++)
            Assert.Contains("ENEMY", Ids(full, index));
        await game.PlayQuoted("P1", cast);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        Assert.Equal(0, game.State.RunePools["P1"].Mana);

        var shortMana = Budget(state, mana - 1, power + 2);
        AssertUnavailable(shortMana);
        await Reject(shortMana, "P1", cast);
    }

    [Fact]
    public async Task GateMayAddAnOptionalHaisuTargetToWaiveTheWholeWardTax()
    {
        var state = WithWard(Put(Create("VEN·158"), "SPELL", Gate, "P1", "HAND"));
        state = RadUnitEffectTestFixture.Place(state, "ALLY", "P1", "BATTLEFIELD", "BF");
        var game = new Driver(Budget(state, 3, 1));
        var row = Row(game.State);
        Assert.Contains("ENEMY", Ids(row, 0));
        Assert.Contains("ALLY", Ids(row, 1));
        await Reject(game.State, "P1", new PlayCardCommand("SPELL", Gate, ["ENEMY"]));
        await game.PlayQuoted("P1", new PlayCardCommand("SPELL", Gate, ["ENEMY", "ALLY"]));
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
    }

    [Fact]
    public async Task RainNeedsSixWardPaymentsIfTheOnlyUnitHasWard()
    {
        var state = WithWard(Put(Create(), "SPELL", Rain, "P1", "HAND"));
        state = RadUnitEffectTestFixture.Place(state, "ALLY", "P1", "GRAVEYARD");
        var command = new PlayCardCommand("SPELL", Rain, Enumerable.Repeat("ENEMY", 6).ToArray());
        Assert.Equal(["ENEMY"], Ids(Row(Budget(state, 7, 14)), 0));
        await Reject(Budget(state, 7, 14), "P1", command);
        var game = new Driver(Budget(state, 7, 15));
        Assert.Equal(["ENEMY"], Ids(Row(game.State), 0));
        await game.PlayQuoted("P1", command);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task RepeatedTargetsPayWardPerOccurrenceUnlessAnyTargetIsAtHaisu(
        bool useHaisu, int expectedMixedTax)
    {
        var state = Put(Create(useHaisu ? "VEN·158" : "OGN·296/298"), "SPELL", Starfall, "P1", "HAND");
        state = Put(state, "PORO", "OGN·013/298", "P2", "HAND");
        // Ward is granted on entry, not by the printed card in hand.
        var opponent = new Driver(state with { ActivePlayerId = "P2", TurnPlayerId = "P2" });
        await opponent.Act("P2", new PlayCardCommand("PORO", "OGN·013/298", []));
        Assert.Contains(CardObjectTags.Spellshield, opponent.State.CardObjects["PORO"].Tags);
        // Use the resulting unit in the spell position, without the opponent's pending turn tasks.
        state = RadUnitEffectTestFixture.Place(state with {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["PORO"] = opponent.State.CardObjects["PORO"] } }, "PORO", "P2", "BASE");
        state = RadUnitEffectTestFixture.Place(state, "ENEMY", "P2", "BATTLEFIELD", "BF");
        MatchState RedPower(int power) => state with {
            RunePools = new Dictionary<string, RunePool>(state.RunePools) {
                ["P1"] = new(2, 0, new Dictionary<string, int> { ["red"] = power }) } };
        var mixed = new[] { "PORO", "ENEMY" };
        var twice = new[] { "PORO", "PORO" };
        var game = new Driver(RedPower(2 + expectedMixedTax));
        var row = Row(game.State);
        var pairs = row.GetProperty("legalTargetSelections").Deserialize<string[][]>()!;
        Assert.Contains(pairs, pair => pair.SequenceEqual(mixed));
        Assert.Contains(pairs, pair => pair.SequenceEqual(twice));
        Assert.Equal(["ALLY", "ENEMY", "PORO"], Ids(row, 0));
        Assert.Equal(["ALLY", "ENEMY", "PORO"], Ids(row, 1));
        await Reject(game.State, "P1", new PlayCardCommand("SPELL", Starfall, twice));
        await game.PlayQuoted("P1", new PlayCardCommand("SPELL", Starfall, mixed));
        Assert.Equal(expectedMixedTax, Assert.Single(game.Events(), e => e.Event.Kind == "COST_PAID")
            .Event.Payload["spellshieldTaxPower"]);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);

        var repeated = new Driver(RedPower(4));
        var full = Row(repeated.State).GetProperty("legalTargetSelections").Deserialize<string[][]>()!;
        Assert.Contains(full, pair => pair.SequenceEqual(mixed));
        Assert.Contains(full, pair => pair.SequenceEqual(twice));
        await repeated.PlayQuoted("P1", new PlayCardCommand("SPELL", Starfall, twice));
        Assert.Equal(0, repeated.State.RunePools["P1"].TotalPower);
    }

    [Fact]
    public async Task StarfallPricesBothDifferentWardedUnitsTogether()
    {
        var state = Put(Create(), "SPELL", Starfall, "P1", "HAND");
        state = Put(state, "SECOND", "OGN·219/298", "P2", "BASE");
        state = Put(state, "MONUMENT", "SFD·104/221", "P2", "BASE");
        var cast = new PlayCardCommand("SPELL", Starfall, ["ENEMY", "SECOND"]);
        var shortByOne = Budget(state, 2, 3);
        var choices = Row(shortByOne).GetProperty("legalTargetSelections").Deserialize<string[][]>()!;
        Assert.Contains(choices, pair => pair.SequenceEqual(["ENEMY", "ALLY"]));
        Assert.Contains(choices, pair => pair.SequenceEqual(["ALLY", "SECOND"]));
        Assert.Contains(choices, pair => pair.SequenceEqual(cast.TargetObjectIds));
        var quote = new CoreRuleEngine().PreviewPlayCard(shortByOne, "P1", new("starfall", "prompt", shortByOne.Tick, cast));
        Assert.True(quote.IsValid, quote.Message);
        Assert.False(quote.CanPay);
        Assert.Equal(2, quote.Cost!.GenericPower);
        Assert.Equal(1, quote.Cost.MissingPower);
        await Reject(shortByOne, "P1", cast);

        var game = new Driver(Budget(state, 2, 4));
        await game.PlayQuoted("P1", cast);
        Assert.Equal(2, Assert.Single(game.Events(), e => e.Event.Kind == "COST_PAID").Event.Payload["spellshieldTaxPower"]);
        Assert.Equal(0, game.State.RunePools["P1"].TotalPower);
        await game.ColdCheckpoint();
        await game.Top();
        await game.Replay();
    }

    [Fact]
    public async Task BellowsKeepsPotentialWardExemptionButStillChecksLocations()
    {
        // The picker may assume an exemption. Only the actual targets decide whether it applies.
        var state = WithWard(Put(Create("VEN·158"), "SPELL", Bellows, "P1", "HAND"));
        state = Put(state, "ON-HAISU", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        state = Put(state, "LEFT", "OGN·219/298", "P2", "BASE");
        state = Put(state, "RIGHT", "OGN·219/298", "P2", "BASE");
        var game = new Driver(Budget(state, 1, 1));
        var prompt = game.PromptFor("P1");
        var row = Row(prompt);
        Assert.Empty(row.GetProperty("legalTargetSelections").EnumerateArray());
        var play = Assert.Single(prompt.Candidates!, c => c.Enabled && c.Action == CommandTypes.PlayCard);
        Assert.Contains(play.Targets!, choice => choice.Id == "ENEMY");
        Assert.Equal(["ALLY", "ENEMY", "LEFT", "ON-HAISU", "RIGHT"], Ids(row, 0));
        Assert.Equal(["ENEMY", "LEFT", "RIGHT"], Ids(row, 1));
        Assert.Equal(["ENEMY", "LEFT", "RIGHT"], Ids(row, 2));
        var places = row.GetProperty("destinationChoicesByTargetObjectId");
        Assert.Equal("BASE:P2", places.GetProperty("ENEMY")[0].GetProperty("id").GetString());
        Assert.Equal("BASE:P2", places.GetProperty("LEFT")[0].GetProperty("id").GetString());
        Assert.Equal("BASE:P2", places.GetProperty("RIGHT")[0].GetProperty("id").GetString());

        await Reject(game.State, "P1", new PlayCardCommand("SPELL", Bellows, ["ENEMY"]));
        await Reject(game.State, "P1", new PlayCardCommand("SPELL", Bellows, ["LEFT", "ALLY"]));
        await game.PlayQuoted("P1", new PlayCardCommand("SPELL", Bellows, ["LEFT", "RIGHT"]));
        await game.Top();
        Assert.Equal(1, game.State.CardObjects["LEFT"].Damage);
        Assert.Equal(1, game.State.CardObjects["RIGHT"].Damage);
        Assert.Equal(0, game.State.CardObjects["ENEMY"].Damage);
    }

    [Fact]
    public void GraveyardRuneAndPermanentTargetPromptsKeepTheirOwnScopes()
    {
        var disposal = Put(Create(), "SPELL", "UNL-103/219", "P1", "HAND");
        disposal = Put(disposal, "GRAVE", "OGN·219/298", "P2", "GRAVEYARD");
        var recycle = Row(ResolutionResult.BuildPrompts(disposal)["P1"], "RECYCLE_OPPONENT_GRAVEYARD_UP_TO_3");
        Assert.Equal(["GRAVE"], Ids(recycle, 0));
        Assert.Empty(recycle.GetProperty("legalTargetSelections").EnumerateArray());

        var ritual = Put(Create(), "SPELL", "RAD·032/167", "P1", "HAND");
        ritual = Put(ritual, "EQUIPMENT", "SFD·022/221", "P1", "HAND");
        ritual = Put(ritual, "R1", "OGN·007/298", "P1", "BASE");
        ritual = Put(ritual, "R2", "OGN·007/298", "P2", "BASE");
        var row = Row(ritual);
        Assert.Equal(["ALLY", "ENEMY"], Ids(row, 0));
        Assert.Equal(["R1", "R2"], Ids(row, 1));
        Assert.Equal(["R1", "R2"], Ids(row, 2));
        Assert.Empty(row.GetProperty("legalTargetSelections").EnumerateArray());

        var dragon = Row(Put(Create(), "SPELL", "SFD·101/221", "P1", "HAND"));
        Assert.Equal(0, dragon.GetProperty("maxTargetCount").GetInt32());
        Assert.Empty(dragon.GetProperty("targetChoicesByIndex").EnumerateObject());
    }

    private static MatchState WithWard(MatchState state) => state with {
        CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["ENEMY"] = state.CardObjects["ENEMY"] with { Tags = [..state.CardObjects["ENEMY"].Tags, "法盾2"] } } };

    private static MatchState Budget(MatchState state, int mana, int power) => state with {
        RunePools = new Dictionary<string, RunePool>(state.RunePools) { ["P1"] = new(mana, power) } };

    private static void AssertUnavailable(MatchState state)
        => Assert.DoesNotContain(ResolutionResult.BuildPrompts(state)["P1"].Candidates!,
            c => c.Action == CommandTypes.PlayCard && c.Enabled && c.Sources!.Any(choice => choice.Id == "SPELL"));

    private static JsonElement Row(MatchState state) => Row(ResolutionResult.BuildPrompts(state)["P1"]);

    private static JsonElement Row(ActionPromptDto prompt, string? mode = null)
    {
        var play = Assert.Single(prompt.Candidates!, c => c.Enabled && c.Action == CommandTypes.PlayCard);
        var rows = JsonSerializer.SerializeToElement(play.Metadata!["sourceRequirements"], JsonSerializerOptions.Web);
        return Assert.Single(rows.EnumerateArray(), row => row.GetProperty("sourceObjectId").GetString() == "SPELL"
            && (mode is null || row.GetProperty("mode").GetString() == mode));
    }

    private static string[] Ids(JsonElement row, int index)
        => row.GetProperty("targetChoicesByIndex").GetProperty(index.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .EnumerateArray().Select(choice => choice.GetProperty("id").GetString()!).Order(StringComparer.Ordinal).ToArray();
}
