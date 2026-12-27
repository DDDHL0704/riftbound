using System.Text.Json;
using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

// CN 107.2.b, 144.4.c.1, 487.4: a duel has two battlefields and roam leads from one of them to the other.
public sealed class RoamDestinationTests
{
    // UNIT roams, stands at BF and carries GEAR.
    private static MatchState Position()
    {
        var state = VenUnitEntryBasicTests.Position("SFD·096/221");
        state = state with { PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
            ["P1"] = state.PlayerZones["P1"] with { Hand = [] } } };
        foreach (var id in new[] { "UNIT", "GEAR" }) state = LocalDestructionRecallTests.At(state, id, "P1", "BATTLEFIELD", "BF");
        return state with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["UNIT"] = state.CardObjects["UNIT"] with { Tags = [.. state.CardObjects["UNIT"].Tags, "游走"] },
            ["GEAR"] = state.CardObjects["GEAR"] with { AttachedToObjectId = "UNIT" } } };
    }

    private static ValueTask<ResolutionResult> Submit(MatchState state, MoveUnitCommand command)
        => new CoreRuleEngine().ResolveAsync(state, new PlayerIntent("roam", "P1", CommandTypes.MoveUnit), command, default);

    [Fact]
    public async Task AnArmedRoamerIsOfferedOnlyTheOtherBattlefieldAndCarriesOnFromThere()
    {
        var game = new Driver(Position());
        var candidate = Assert.Single(game.PromptFor("P1").Candidates!, entry => entry.Enabled && entry.Action == CommandTypes.MoveUnit);
        var roam = Assert.Single(JsonSerializer.SerializeToElement(candidate.Metadata, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            .GetProperty("sourceRequirements").EnumerateArray(), entry => entry.GetProperty("mode").GetString() == "ROAM");
        Assert.Equal(["BATTLEFIELD:OTHER"], roam.GetProperty("destinationChoices").EnumerateArray()
            .Select(choice => choice.GetProperty("id").GetString()));

        await game.Act("P1", new MoveUnitCommand("UNIT", "BATTLEFIELD:BF", "BATTLEFIELD:OTHER", ["ROAM"]));
        Assert.All(new[] { "UNIT", "GEAR" }, id => Assert.Equal("OTHER", game.State.ObjectLocations[id].BattlefieldObjectId));
        await game.ColdCheckpoint();
        while (game.State.SpellDuelState.IsActive)
            await game.Act(game.State.FocusPlayerId!, new PassFocusCommand());
        Assert.Equal("P1", game.State.CardObjects["OTHER"].ControllerId);
        Assert.Equal(1, game.State.PlayerScores["P1"]);
        Assert.All(new[] { "UNIT", "GEAR" }, id => Assert.Equal("OTHER", game.State.ObjectLocations[id].BattlefieldObjectId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABattlefieldThatIsNotInPlayIsNoDestination(bool group)
    {
        var state = Position();
        var result = await Submit(state, new MoveUnitCommand("UNIT", "BATTLEFIELD:BF", "BATTLEFIELD:P1-MAIN", ["ROAM"],
            SourceObjectIds: group ? ["UNIT"] : null));
        Assert.False(result.Accepted);
        Assert.Empty(result.Events);
        Assert.Equal(MatchStateHasher.Hash(state), MatchStateHasher.Hash(result.State));
    }

    [Fact]
    public async Task AMoveFromTheBaseHasToNameItsBattlefield()
    {
        var state = Position();
        var result = await Submit(state, new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD", []));
        Assert.False(result.Accepted);
        Assert.Equal("请选择要移动到哪一处战场。", result.ErrorMessage);
        Assert.Equal(MatchStateHasher.Hash(state), MatchStateHasher.Hash(result.State));
        var named = await Submit(state, new MoveUnitCommand("ALLY", "BASE", "BATTLEFIELD:BF", []));
        Assert.True(named.Accepted, named.ErrorMessage);
        Assert.Equal("BF", named.State.ObjectLocations["ALLY"].BattlefieldObjectId);
    }
}
