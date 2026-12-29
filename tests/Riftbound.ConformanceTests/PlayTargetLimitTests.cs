using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class PlayTargetLimitTests
{
    private static JsonElement Row(Driver game)
    {
        var rows = CommonCostTests.Requirements(game, CommandTypes.PlayCard);
        return JsonSerializer.SerializeToElement(Assert.Single(rows, r => Equals(r["sourceObjectId"], "SPELL")), JsonSerializerOptions.Web);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RuneTargetsRequireAnEquipmentToShow(bool canShow)
    {
        const string card = "RAD·032/167";
        var state = Put(Put(Create(), "SPELL", card, "P1", "HAND"), "R", "OGN·089/298", "P1", "BASE");
        if (canShow) state = Put(state, "GEAR", "SFD·022/221", "P1", "HAND");
        var game = new Driver(state);
        var row = Row(game);
        await Reject(game.State, "P1", new PlayCardCommand("SPELL", card, ["ALLY", "R"]));
        await game.PlayQuoted("P1", new("SPELL", card, canShow ? ["ALLY", "R"] : ["ALLY"],
            OptionalCosts: canShow ? ["SHOWCASE:GEAR"] : []));
        await game.Top();
        await game.Replay();
        Assert.Equal(canShow ? 3 : 1, row.GetProperty("maxTargetCount").GetInt32());
        Assert.Equal(canShow, row.GetProperty("targetChoicesByIndex").TryGetProperty("1", out _));
    }

    [Fact]
    public async Task AlphaStrikeCountsTheChosenUnitsMightPlusTheSource()
    {
        var state = AlphaStrikeReflexiveExperienceTests.Position(2, 6);
        var game = new Driver(state);
        var row = Row(game);
        const string card = AlphaStrikeReflexiveExperienceTests.Alpha;
        await Reject(game.State, "P1", new PlayCardCommand("SPELL", card, ["SOURCE", "E0", "E1", "E2"]));
        await game.PlayQuoted("P1", new("SPELL", card, ["SOURCE", "E0", "E1"]));
        await game.Top();
        await AlphaStrikeReflexiveExperienceTests.Allocate(game);
        await game.Replay();
        var limits = row.GetProperty("maxTargetCountByFirstTargetObjectId");
        Assert.Equal(3, limits.GetProperty("SOURCE").GetInt32());
        var best = Math.Max(3, 1 + state.CardObjects["ALLY"].Power);
        Assert.Equal(best, row.GetProperty("maxTargetCount").GetInt32());
        Assert.Equal(best, row.GetProperty("targetChoicesByIndex").EnumerateObject().Count());
    }

    [Fact]
    public async Task BattlefieldUnitsWithoutLocationEntriesAreSeparateSingleTargets()
    {
        const string card = "RAD·006/167";
        var state = Put(Create(), "SPELL", card, "P1", "HAND");
        var locations = state.ObjectLocations;
        foreach (var id in new[] { "A", "B" })
            state = Put(state, id, "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        // Zone membership supplies the two candidates, but neither has a known battlefield.
        var game = new Driver(state with { ObjectLocations = locations });
        var limits = Row(game).GetProperty("maxTargetCountByFirstTargetObjectId");
        Assert.Equal(1, limits.GetProperty("A").GetInt32());
        Assert.Equal(1, limits.GetProperty("B").GetInt32());
        await Reject(game.State, "P1", new PlayCardCommand("SPELL", card, ["A", "B"]));
        await game.PlayQuoted("P1", new("SPELL", card, ["A"]));
        await game.Top();
        await game.Replay();
    }

    [Theory]
    [InlineData("OGN·275/298", 5)]
    [InlineData("OGN·296/298", 6)]
    public async Task TheSelectedBattlefieldLimitsDistributedSpellDamage(string field, int limit)
    {
        const string card = "RAD·006/167";
        var state = Put(Create(field), "SPELL", card, "P1", "HAND");
        for (var i = 0; i < 7; i++) state = Put(state, "E" + i, "OGN·219/298", "P2", "BATTLEFIELD", "BF");
        state = Put(state, "HERE", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(state);
        var row = Row(game);
        var enemies = Enumerable.Range(0, limit + 1).Select(i => "E" + i).ToArray();
        await Reject(game.State, "P1", new PlayCardCommand("SPELL", card, enemies));
        await game.PlayQuoted("P1", new("SPELL", card, enemies[..limit]));
        await game.Top();
        await AlphaStrikeReflexiveExperienceTests.Allocate(game);
        await game.Replay();
        Assert.Equal(limit, row.GetProperty("maxTargetCount").GetInt32());
        Assert.Equal(limit, row.GetProperty("targetChoicesByIndex").EnumerateObject().Count());
        var limits = row.GetProperty("maxTargetCountByFirstTargetObjectId");
        Assert.Equal(1, limits.GetProperty("HERE").GetInt32());
        Assert.Equal(limit, limits.GetProperty("E0").GetInt32());
    }
}
