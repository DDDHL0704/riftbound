using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class HunterEchoTargetTests
{
    [Theory]
    [InlineData("ENEMY")]
    [InlineData("ALLY")]
    public async Task HunterSeesAnEnemyChosenOnlyForEcho(string second)
    {
        const string spell = "SFD·080/221";
        var state = AttackDamageDistributionTests.Spell(VenActivatedUnitTests.InBase("VEN·125"), "SPELL", spell, "P1");
        var game = new Driver(state);
        var ready = new ActivateAbilityCommand("UNIT", "TUNDRA_HUNTER_READY", []);
        await RadGearTestPosition.Reject(game.State, "P1", ready);
        await game.PlayQuoted("P1", new("SPELL", spell, ["ALLY"], OptionalCosts: ["ECHO"], RepeatChoices: [new("", [second])]));
        await game.Top();
        if (second == "ENEMY")
        {
            await game.Act("P1", ready);
            await game.Top();
            Assert.Equal(5, game.State.CardObjects["UNIT"].Power);
        }
        else await RadGearTestPosition.Reject(game.State, "P1", ready);
        await game.Replay();
    }
}
