using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;
using static Riftbound.ConformanceTests.RadGearTestPosition;

namespace Riftbound.ConformanceTests;

public sealed class SignpostCostTests
{
    [Theory]
    [InlineData("ALLY", "GUARD")]
    [InlineData("GUARD", "ALLY")]
    public async Task CostChoicesExcludeTheUnitBeingMoved(string target, string cost)
    {
        const string ability = "FORGOTTEN_SIGNPOST_EXHAUST_MOVE_FRIENDLY_UNIT";
        const string prefix = CoreRuleEngine.ExhaustFriendlyUnitOptionalCostPrefix;
        var state = Put(Put(Create(), "GUARD", "OGN·219/298", "P1", "BATTLEFIELD", "BF"), "SIGN", "UNL-045/219", "P1", "BASE");
        var game = new Driver(state);
        var row = Assert.Single(CommonCostTests.Requirements(game), r => Equals(r["abilityId"], ability));
        await Reject(game.State, "P1", new ActivateAbilityCommand("SIGN", ability, [target], [prefix + target]));
        await game.Act("P1", new ActivateAbilityCommand("SIGN", ability, [target], [prefix + cost]));
        await game.Top();
        Assert.True(game.State.CardObjects[cost].IsExhausted);
        Assert.Equal(game.State.ObjectLocations[cost].Zone, game.State.ObjectLocations[target].Zone);
        await game.Replay();
        var allowed = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string[]>>(row["additionalCostChoiceIdsByTargetObjectId"]);
        Assert.Equal([prefix + cost], allowed[target]);
    }
}
