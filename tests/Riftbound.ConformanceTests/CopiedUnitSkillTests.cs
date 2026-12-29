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

    private static async Task Glasses(Driver game, string source)
    {
        await game.Act("P1", new AssembleEquipmentCommand("GLASSES", "HOST", ["ASSEMBLE_YELLOW"]));
        await game.Top();
        await game.Act("P1", new PayCostCommand(game.State.PendingRuleChoice!.Request.Id, "RULE_REPLACEMENT", ["COPY:" + source]));
    }

    [Fact]
    public async Task AConfirmedMoveUsesTheSameHostAndItsCurrentMightAfterGlassesDetach()
    {
        var state = Put(Put(Create(), "HOST", "OGN·219/298", "P1", "BASE"), "GLASSES", "VEN·137", "P1", "BASE");
        state = Put(state, "MADULI", "UNL-144/219", "P1", "BASE");
        state = Put(state, "PORO", "OGN·210/298", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(Put(state, "DETACH", "SFD·011/221", "P2", "HAND"));
        await Glasses(game, "MADULI");
        var generation = game.State.CardObjects["HOST"].ObjectGeneration;
        await game.Act("P1", new ActivateAbilityCommand("HOST", P4ActivatedAbilityCatalog.GatekeeperMaduliMoveAbilityId, ["OTHER"]));
        if (game.State.PriorityPlayerId == "P1") await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("DETACH", "SFD·011/221", ["HOST", "GLASSES"]));
        await game.Top();
        Assert.Equal(generation, game.State.CardObjects["HOST"].ObjectGeneration);
        Assert.Equal("OGN·219/298", game.State.CardObjects["HOST"].CardNo);
        Assert.Equal(4, SacredProtectorTests.DisplayPower(game.State, "HOST"));
        Assert.Equal(2, SacredProtectorTests.DisplayPower(game.State, "PORO"));
        await game.Top();
        Assert.Equal("OTHER", game.State.ObjectLocations["HOST"].BattlefieldObjectId);
    }

    [Fact]
    public async Task AMirrorImageOfAzirCompletesItsPaidSwapAfterColdRecovery()
    {
        var state = Put(Create(), "AZIR", "SFD·050/221", "P1", "BASE");
        state = Put(state, "TARGET", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        var game = new Driver(Put(state, "MIRROR", "UNL-200/219", "P1", "HAND"));
        await game.Act("P1", new PlayCardCommand("MIRROR", "UNL-200/219", ["AZIR"]));
        await game.Top();
        var image = Assert.Single(OfficialTokenReplacementTests.Tokens(game.State)).ObjectId;
        // 镜花水月先打出映像，复制技能还要独立结算。
        Assert.NotNull(Assert.Single(game.State.StackItems).ReflexiveCopy);
        await game.Top();
        Assert.Equal("SFD·050/221", game.State.CardObjects[image].CardNo);
        await game.Act("P1", new ActivateAbilityCommand(image, P4ActivatedAbilityCatalog.AzirSwiftSwapAbilityId, ["TARGET"], []));
        Assert.Equal(image, Assert.Single(game.State.StackItems).AzirMovement!.Source.ObjectId);
        await game.ColdCheckpoint();
        await game.Top();
        Assert.Equal("BF", game.State.ObjectLocations[image].BattlefieldObjectId);
        Assert.Contains("TARGET", game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    [Fact]
    public async Task AConfirmedSwapKeepsItsOriginalFaceWhenGlassesAreAttachedInResponse()
    {
        var state = Put(Put(Create(), "HOST", "SFD·050/221", "P1", "BASE"), "GLASSES", "VEN·137", "P1", "BASE");
        state = Put(state, "TARGET", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        var game = new Driver(Put(state, "ATTACH", "SFD·011/221", "P2", "HAND"));
        var generation = game.State.CardObjects["HOST"].ObjectGeneration;
        await game.Act("P1", CopiedActivatedAbilityTests.Native());
        if (game.State.PriorityPlayerId == "P1") await game.Act("P1", new PassPriorityCommand());
        await game.Act("P2", new PlayCardCommand("ATTACH", "SFD·011/221", ["HOST", "GLASSES"]));
        await game.Top();
        var request = Assert.IsType<RuleChoiceContinuation>(game.State.PendingRuleChoice).Request;
        await game.Act(request.PlayerId, new PayCostCommand(request.Id, "RULE_REPLACEMENT", ["COPY:ALLY"]));
        Assert.Equal(generation, game.State.CardObjects["HOST"].ObjectGeneration);
        Assert.Equal("OGN·219/298", game.State.CardObjects["HOST"].CardNo);
        Assert.Equal("SFD·050/221", Assert.Single(game.State.StackItems).CardNo);
        var missingHistory = game.State with { CardObjects = new Dictionary<string, CardObjectState>(game.State.CardObjects) {
            ["HOST"] = game.State.CardObjects["HOST"] with { CopyFaceTransitions = null } } };
        Assert.Contains("invalid captured Azir movement", ArmamentGrantedCombatTriggerTests.Errors(game, missingHistory));
        await game.Top();
        Assert.Equal("BF", game.State.ObjectLocations["HOST"].BattlefieldObjectId);
        Assert.Contains("TARGET", game.State.PlayerZones["P1"].Base);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AChangedFaceStillOffersTheCopiedRestrictedManaForSpells(bool inline)
    {
        var state = Put(Put(Create(), "HOST", "OGS·014/024", "P1", "BASE"), "GLASSES", "VEN·137", "P1", "BASE");
        state = Put(state, "SPELL", "OGN·268/298", "P1", "HAND");
        state = Put(state, "ENEMY", "OGN·219/298", "P2", "BATTLEFIELD", "OTHER");
        var game = new Driver(Put(state, "SONG", "SFD·059/221", "P1", "BASE"));
        await game.Act("P1", new AssembleEquipmentCommand("SONG", "HOST", ["ASSEMBLE_GREEN"]));
        await game.Top();
        await Glasses(game, "ALLY");
        Assert.Equal("OGN·219/298", game.State.CardObjects["HOST"].CardNo);
        var candidates = game.PromptFor("P1").Candidates!;
        var rows = candidates.Where(c => c.Enabled && c.Action == CommandTypes.ActivateAbility)
            .SelectMany(c => (IEnumerable<IReadOnlyDictionary<string, object?>>)c.Metadata!["sourceRequirements"]!);
        var copy = Assert.Single(rows, r => Equals(r.GetValueOrDefault("copyEquipmentObjectId"), "SONG")
            && Equals(r["abilityId"], P4ActivatedAbilityCatalog.LuxResourceAbilityId));
        var play = Assert.Single(candidates, c => c.Action == CommandTypes.PlayCard);
        var spells = Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(play.Metadata!["sourceRequirements"]);
        var spell = Assert.Single(spells, r => Equals(r["sourceObjectId"], "SPELL"));
        const string payment = "LUX_SPELL_ONLY_RESOURCE:HOST";
        Assert.Contains(Assert.IsAssignableFrom<IEnumerable<ActionPromptChoiceDto>>(spell["paymentResourceChoices"]), c => c.Id == payment);
        if (inline)
            await game.Act("P1", new PlayCardCommand("SPELL", "OGN·268/298", ["OTHER"], OptionalCosts: [payment]));
        else
            await game.Act("P1", new ActivateAbilityCommand("HOST", P4ActivatedAbilityCatalog.LuxResourceAbilityId, [])
                { AbilityInstanceId = (string)copy["abilityInstanceId"]! });
        Assert.True(game.State.CardObjects["HOST"].IsExhausted);
        Assert.Equal(inline ? 1 : 2, game.State.RunePools["P1"].SpellOnlyMana);
    }

    [Fact]
    public async Task TheAttachedSwapInstanceRemainsUsableAfterTheHostChangesFace()
    {
        var state = Put(Put(Create(), "HOST", "SFD·050/221", "P1", "BASE"), "GLASSES", "VEN·137", "P1", "BASE");
        state = Put(state, "TARGET", "OGN·219/298", "P1", "BATTLEFIELD", "BF");
        var game = new Driver(Put(state, "SONG", "SFD·059/221", "P1", "BASE"));
        await game.Act("P1", new AssembleEquipmentCommand("SONG", "HOST", ["ASSEMBLE_GREEN"]));
        await game.Top();
        await Glasses(game, "ALLY");
        Assert.Equal("OGN·219/298", game.State.CardObjects["HOST"].CardNo);
        var swap = CopiedActivatedAbilityTests.Copy(game.State);
        await Reject(game.State, "P1", CopiedActivatedAbilityTests.Native());
        await game.Act("P1", swap);
        Assert.Equal("SFD·050/221", Assert.Single(game.State.StackItems).CardNo);
        await game.Top();
        Assert.Equal("BF", game.State.ObjectLocations["HOST"].BattlefieldObjectId);
        Assert.Contains("TARGET", game.State.PlayerZones["P1"].Base);
    }

    [Theory]
    [InlineData(P4ActivatedAbilityCatalog.RenataGlascDrawAbilityId)]
    [InlineData(P4ActivatedAbilityCatalog.RenataGlascScoreAbilityId)]
    public async Task BothCopiedRenataModesAreSelectable(string ability)
    {
        var state = Put(Create(), "HOST", "SFD·088/221", "P1", "BATTLEFIELD", "BF");
        var game = new Driver(Put(state, "SONG", "SFD·059/221", "P1", "BASE"));
        await game.Act("P1", new AssembleEquipmentCommand("SONG", "HOST", ["ASSEMBLE_GREEN"]));
        await game.Top();
        var action = Assert.Single(game.PromptFor("P1").Candidates!, c => c.Enabled && c.Action == CommandTypes.ActivateAbility);
        var rows = Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(action.Metadata!["sourceRequirements"])
            .Where(row => Equals(row.GetValueOrDefault("copyEquipmentObjectId"), "SONG")).ToArray();
        Assert.Equal(2, rows.Length);
        Assert.Equal(2, rows.Select(row => row["abilityChoiceId"]).Distinct().Count());
        foreach (var row in rows) Assert.Single(action.Modes!, mode => Equals(mode.Id, row["abilityChoiceId"]));
        var chosen = Assert.Single(rows, row => Equals(row["abilityId"], ability));
        await game.Act("P1", new ActivateAbilityCommand("HOST", ability, []) { AbilityInstanceId = (string)chosen["abilityInstanceId"]! });
        await game.Top();
        if (ability == P4ActivatedAbilityCatalog.RenataGlascDrawAbilityId) Assert.Single(game.State.PlayerZones["P1"].Hand);
        else Assert.Equal(1, game.State.PlayerScores["P1"]);
    }
}
