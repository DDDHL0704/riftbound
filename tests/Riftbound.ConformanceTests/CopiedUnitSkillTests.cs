using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using static Riftbound.ConformanceTests.RadGearTestPosition;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class CopiedUnitSkillTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CopiedViCanActuallyActivate(bool song)
    {
        var state = Put(Create(), "HOST", song ? P4ActivatedAbilityCatalog.ViCardNo : "OGN·219/298", "P1", "BASE");
        state = Put(state, "GEAR", song ? "SFD·059/221" : "VEN·137", "P1", "BASE");
        if (!song) state = Put(state, "VI", P4ActivatedAbilityCatalog.ViCardNo, "P1", "BASE");
        var game = new Driver(state);
        await game.Act("P1", new AssembleEquipmentCommand("GEAR", "HOST", [song ? "ASSEMBLE_GREEN" : "ASSEMBLE_YELLOW"]));
        await game.Top();
        if (!song) await game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", ["COPY:VI"]));
        var prompt = game.PromptFor("P1");
        var rows = prompt.Candidates!.Where(c => c.Action == CommandTypes.ActivateAbility && c.Enabled)
            .SelectMany(c => (IEnumerable<IReadOnlyDictionary<string, object?>>)c.Metadata!["sourceRequirements"]!)
            .Where(row => Equals(row["sourceObjectId"], "HOST") && Equals(row["abilityId"], P4ActivatedAbilityCatalog.ViDoublePowerAbilityId));
        var copy = Assert.Single(rows, row => row.GetValueOrDefault("abilityInstanceId") is string);
        Assert.Equal("GEAR", copy["copyEquipmentObjectId"]);
        var power = SacredProtectorTests.DisplayPower(game.State, "HOST");
        await game.Act("P1", new ActivateAbilityCommand("HOST", P4ActivatedAbilityCatalog.ViDoublePowerAbilityId, []) {
            AbilityInstanceId = (string)copy["abilityInstanceId"]! });
        await game.Top();
        Assert.Equal(power * 2, SacredProtectorTests.DisplayPower(game.State, "HOST"));
    }
}
