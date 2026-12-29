using Riftbound.Contracts;
using Riftbound.Engine;
using Xunit;
using Driver = Riftbound.ConformanceTests.VenBasicFlowSpellTests.Driver;

namespace Riftbound.ConformanceTests;

public sealed class EquipmentUnitPrintedActivationTests
{
    private static string HookAbility => Assert.Single(P4ActivatedAbilityCatalog.GetAll(), definition => definition.SourceCardNo == HookDeckPlayTests.Hook
        && definition.Kind == ActivatedAbilityKinds.DestroyFriendlyUnitLookTopPlayPowerPlusOneRecycleRest).AbilityId;

    private static MatchState Position(string no)
    {
        var state = RadGearTestPosition.Put(RadGearTestPosition.Create(), "GEAR", no, "P1", "BASE");
        state = RadUnitEffectTestFixture.Place(state, "ALLY", "P1", "BATTLEFIELD", "BF");
        state = RadGearTestPosition.Put(state, "READY", "OGN·146/298", "P1", "HAND");
        state = RadGearTestPosition.Put(state, "COST", "OGN·219/298", "P1", "HAND");
        state = RadGearTestPosition.Put(state, "NEXT", "OGN·001/298", "P1", "HAND");
        return OriannaEquipmentConsumerFixture.WithResources(state with {
            CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
                ["LEGEND"] = OfficialGarenConquestBattlefieldCountTests.Printed("LEGEND", "RAD·145/167", "P1") },
            PlayerZones = new Dictionary<string, PlayerZones>(state.PlayerZones) {
                ["P1"] = state.PlayerZones["P1"] with { LegendZone = ["LEGEND"] } },
            ObjectLocations = new Dictionary<string, ObjectLocationState>(state.ObjectLocations) {
                ["LEGEND"] = new("P1", "LEGEND") } });
    }

    private static IEnumerable<IReadOnlyDictionary<string, object?>> Rows(MatchState state, string action, string source)
        => (ResolutionResult.BuildPrompts(state)["P1"].Candidates ?? [])
            .Where(candidate => candidate.Enabled && candidate.Action == action
                && candidate.Metadata?.GetValueOrDefault("sourceRequirements") is IEnumerable<IReadOnlyDictionary<string, object?>>)
            .SelectMany(candidate => (IEnumerable<IReadOnlyDictionary<string, object?>>)candidate.Metadata!["sourceRequirements"]!)
            .Where(row => Equals(row.GetValueOrDefault("sourceObjectId"), source));

    private static bool Offered(MatchState state, string ability)
        => Rows(state, CommandTypes.ActivateAbility, "GEAR").Any(row => Equals(row.GetValueOrDefault("abilityId"), ability));

    private static string[] Targets(MatchState state, string source, string ability)
        => Assert.IsAssignableFrom<IReadOnlyDictionary<string, IReadOnlyList<ActionPromptChoiceDto>>>(
            Assert.Single(Rows(state, CommandTypes.ActivateAbility, source), row => Equals(row.GetValueOrDefault("abilityId"), ability))
                ["targetChoicesByIndex"])["0"].Select(choice => choice.Id).ToArray();

    // The gear became a unit, moved to the battlefield and was readied there.
    private static async Task<Driver> OnTheBattlefield(MatchState state)
    {
        var game = new Driver(state);
        await OriannaEquipmentConsumerFixture.AnimateAtNextOwnMain(game, "GEAR");
        await game.Act("P1", new MoveUnitCommand("GEAR", "BASE", "BATTLEFIELD:BF", []));
        await game.Act("P1", new PlayCardCommand("READY", "OGN·146/298", ["GEAR"]));
        await game.Top();
        Assert.False(game.State.CardObjects["GEAR"].IsExhausted);
        Assert.Equal(new ObjectLocationState("P1", "BATTLEFIELD", "BF"), game.State.ObjectLocations["GEAR"]);
        return game;
    }

    private static MatchState WithExperience(MatchState state)
        => state with { PlayerExperience = new Dictionary<string, int> { ["P1"] = 3, ["P2"] = 0 } };

    // CN 178.1–178.2: becoming a unit retains its equipment text and permissions.
    [Theory]
    [InlineData("OGN·021/298", "SUN_DISC_NEXT_UNIT_READY")]
    [InlineData("OGN·023/298", P4ActivatedAbilityCatalog.MysteriousWeaponRecallAbilityId)]
    public async Task AnAnimatedEquipmentOnABattlefieldRetainsItsPrintedActivation(string no, string ability)
    {
        var game = new Driver(Position(no));
        await OriannaEquipmentConsumerFixture.AnimateAtNextOwnMain(game, "GEAR");
        var generation = game.State.CardObjects["GEAR"].ObjectGeneration;
        await game.Act("P1", new MoveUnitCommand("GEAR", "BASE", "BATTLEFIELD:BF", []));
        Assert.Equal(TimingStates.NeutralOpen, game.State.TimingState);
        Assert.True(game.State.CardObjects["GEAR"].IsExhausted);
        await game.Act("P1", new PlayCardCommand("READY", "OGN·146/298", ["GEAR"]));
        await game.Top();
        Assert.False(game.State.CardObjects["GEAR"].IsExhausted);
        Assert.Equal(new ObjectLocationState("P1", "BATTLEFIELD", "BF"), game.State.ObjectLocations["GEAR"]);
        Assert.Contains(CardObjectTags.EquipmentCard, game.State.CardObjects["GEAR"].Tags);
        Assert.Contains(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        Assert.True(Offered(game.State, ability));
        var targets = no == "OGN·023/298" ? new[] { "ALLY" } : [];
        var costs = no == "OGN·023/298" ? new[] { "DISCARD_HAND_CARD:COST" } : [];
        await RadGearTestPosition.Reject(game.State, "P2", new ActivateAbilityCommand("GEAR", ability, targets, costs));
        if (costs.Length > 0)
            await RadGearTestPosition.Reject(game.State, "P1", new ActivateAbilityCommand("GEAR", ability, targets));
        await game.Act("P1", new ActivateAbilityCommand("GEAR", ability, targets, costs));
        Assert.True(game.State.CardObjects["GEAR"].IsExhausted);
        Assert.Equal(new ObjectBinding("GEAR", generation), Assert.Single(game.State.StackItems).SimpleActivation!.Source);
        if (costs.Length > 0) Assert.Contains("COST", game.State.PlayerZones["P1"].Graveyard);
        await game.Top();
        if (no == "OGN·023/298")
            Assert.Single(game.State.UntilEndOfTurnEffects,
                effect => effect.StartsWith(CoreRuleEngine.ActivatedPaidRecallGrantPrefix, StringComparison.Ordinal));
        else {
            await game.Act("P1", new PlayCardCommand("NEXT", "OGN·001/298", [], Destination: "BASE"));
            Assert.False(game.State.CardObjects["NEXT"].IsExhausted);
        }
        await game.Replay();
    }

    // CN 178.2 / 355.9.c: the hook is a friendly unit as well, so it may destroy itself.
    [Theory]
    [InlineData("ALLY")]
    [InlineData("GEAR")]
    public async Task TheHookOnABattlefieldMayDestroyAnotherUnitOrItself(string target)
    {
        var game = await OnTheBattlefield(Position(HookDeckPlayTests.Hook));
        Assert.Equal(["ALLY", "GEAR"], Targets(game.State, "GEAR", HookAbility).Order());
        await game.Act("P1", new ActivateAbilityCommand("GEAR", HookAbility, [target]));
        await game.Top();
        Assert.Contains(target, game.State.PlayerZones["P1"].Graveyard);
        // The hook has 3 might as a unit and the cards on top have 4, which is still within one.
        var choice = Assert.IsType<PendingCardChoiceState>(game.State.PendingCardChoice);
        Assert.Equal(5, choice.LegalObjectIds.Count);
        var chosen = choice.LegalObjectIds[0];
        await game.Act("P1", new ChooseCardsCommand(choice.ChoiceId, choice.ChoiceWindow, [chosen]));
        await game.PlayQuoted("P1", new(chosen, "OGN·219/298", []));
        Assert.Contains(chosen, game.State.PlayerZones["P1"].Base);
        await game.Replay();
    }

    // 散装机械魄罗 is printed as a unit and as an equipment.
    [Fact]
    public async Task TheHookMayDestroyAUnitThatIsPrintedAsEquipmentToo()
    {
        var game = new Driver(RadGearTestPosition.Put(Position(HookDeckPlayTests.Hook), "PORO", "VEN·058", "P1", "BASE"));
        Assert.Equal(["ALLY", "PORO"], Targets(game.State, "GEAR", HookAbility).Order());
        await game.Act("P1", new ActivateAbilityCommand("GEAR", HookAbility, ["PORO"]));
        await game.Top();
        Assert.Contains("PORO", game.State.PlayerZones["P1"].Graveyard);
        await game.Replay();
    }

    // CN 107.3.e / 811.1.c: a face-down card in the Standby area is not a unit on the field.
    [Fact]
    public async Task AHiddenStandbyUnitCannotPayForAnAssembly()
    {
        const string cub = "OGN·135/298";
        var state = RadGearTestPosition.Put(Position("SFD·178/221"), "CUB", cub, "P1", "HAND");
        var game = new Driver(RadGearTestPosition.Put(state, "SPARE", "OGN·219/298", "P1", "BASE"));
        await game.Act("P1", new HideCardCommand("CUB", cub, "BATTLEFIELD:BF", ["STANDBY_A"]));
        AssembleEquipmentCommand Assemble(string sacrifice) => new("GEAR", "ALLY", ["ASSEMBLE_YELLOW", "DESTROY_FRIENDLY_UNIT:" + sacrifice]);
        Assert.DoesNotContain("DESTROY_FRIENDLY_UNIT:CUB", System.Text.Json.JsonSerializer.Serialize(game.PromptFor("P1")));
        await RadGearTestPosition.Reject(game.State, "P1", Assemble("CUB"));
        await game.Act("P1", Assemble("SPARE"));
        await game.Top();
        Assert.Contains("SPARE", game.State.PlayerZones["P1"].Graveyard);
        Assert.Equal("ALLY", game.State.CardObjects["GEAR"].AttachedToObjectId);
        Assert.True(game.State.CardObjects["CUB"].IsFaceDown);
        await game.Replay();
    }

    [Theory]
    [InlineData("ALLY")]
    [InlineData("GEAR")]
    public async Task TheRoseOnABattlefieldMayReadyAnotherUnitOrItself(string target)
    {
        const string ability = P4ActivatedAbilityCatalog.CrimsonRoseReadyAbilityId;
        var game = await OnTheBattlefield(WithExperience(Position("UNL-109/219")));
        await game.Act("P1", new MoveUnitCommand("ALLY", "BATTLEFIELD", "BASE", []));
        Assert.True(game.State.CardObjects["ALLY"].IsExhausted);
        Assert.Subset(Targets(game.State, "GEAR", ability).ToHashSet(), new HashSet<string> { "ALLY", "GEAR", "ENEMY" });
        await game.Act("P1", new ActivateAbilityCommand("GEAR", ability, [target]));
        Assert.True(game.State.CardObjects["GEAR"].IsExhausted);
        Assert.Equal(0, game.State.PlayerExperience["P1"]);
        await game.Top();
        Assert.False(game.State.CardObjects[target].IsExhausted);
        await game.Replay();
    }

    // CN 358.3.a: it may be chosen all the same, and simply stays exhausted.
    [Fact]
    public async Task TheRoseMayChooseAUnitThatCannotBecomeActive()
    {
        const string ability = P4ActivatedAbilityCatalog.CrimsonRoseReadyAbilityId;
        var state = RadGearTestPosition.Put(Position("UNL-109/219"), "MADULI", "UNL-144/219", "P1", "BASE");
        var game = new Driver(WithExperience(state) with { CardObjects = new Dictionary<string, CardObjectState>(state.CardObjects) {
            ["MADULI"] = state.CardObjects["MADULI"] with { IsExhausted = true } } });
        Assert.Contains("MADULI", Targets(game.State, "GEAR", ability));
        await game.Act("P1", new ActivateAbilityCommand("GEAR", ability, ["MADULI"]));
        Assert.Equal(0, game.State.PlayerExperience["P1"]);
        await game.Top();
        Assert.True(game.State.CardObjects["MADULI"].IsExhausted);
        Assert.DoesNotContain(game.Events(), e => e.Event.Kind == "UNIT_READIED");
        await game.Replay();
    }

    private static async Task<Driver> PossessAnimatedArmament(int spareMana = 0, int recycle = 5,
        string axe = "RAD·071/167", bool leaveReady = false, int channels = 0)
    {
        // The two legends belong to different players. Possession brings the animated axe to Renekton.
        var state = RadGearTestPosition.Put(Position(axe), "REN", "VEN·141", "P2", "LEGEND");
        state = RadGearTestPosition.Put(state, "ORDINARY", axe, "P2", "BASE");
        state = RadGearTestPosition.Put(state, "TAKE", "OGN·203/298", "P2", "HAND");
        for (var i = 0; i < channels; i++)
            state = RadGearTestPosition.Put(state, "CHANNEL-" + i, P4ActivatedAbilityCatalog.EnergyChannelCardNo, "P2", "BASE");
        var runes = Enumerable.Range(0, 8 + spareMana - channels).Select(i => "RUNE-" + i).ToArray();
        for (var i = 0; i < runes.Length; i++)
            state = RadGearTestPosition.Put(state, runes[i], i >= recycle ? "UNL-R01" : "UNL-R05", "P2", "BASE");
        if (leaveReady) state = RadGearTestPosition.Put(state, "READY-RUNE", "UNL-R01", "P2", "BASE");
        var game = await OnTheBattlefield(state);
        await game.Act("P1", new EndTurnCommand());
        await game.TapRunes("P2", runes);
        for (var i = 0; i < channels; i++)
            await game.Act("P2", new ActivateAbilityCommand("CHANNEL-" + i, P4ActivatedAbilityCatalog.EnergyChannelResourceAbilityId, []));
        await game.Act("P2", new RecycleRuneCommand(runes[0], runes[..recycle]));
        await game.PlayQuoted("P2", new PlayCardCommand("TAKE", "OGN·203/298", ["GEAR"]));
        await game.Top();
        Assert.Equal("P2", game.State.CardObjects["GEAR"].ControllerId);
        Assert.Contains(CardObjectTags.UnitCard, game.State.CardObjects["GEAR"].Tags);
        return game;
    }

    private static IReadOnlyDictionary<string, object?> Assembly(Driver game, string source)
    {
        var prompt = Assert.Single(game.PromptFor("P2").Candidates!, c => c.Action == CommandTypes.AssembleEquipment && c.Enabled);
        var rows = Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(prompt.Metadata!["sourceRequirements"]);
        return Assert.Single(rows, row => Equals(row["sourceObjectId"], source));
    }

    [Fact]
    public async Task TheLegendCanBeFundedInsideAssemblyOnlyForTheAnimatedSource()
    {
        var game = await PossessAnimatedArmament(recycle: 3);
        var row = Assembly(game, "GEAR");
        Assert.Equal(0, row["availableMana"]);
        Assert.Equal(2, row["availableManaWithPaymentResources"]);
        Assert.False(row.ContainsKey("manaSpendSelection"));
        var choices = Assert.IsAssignableFrom<IEnumerable<ActionPromptChoiceDto>>(row["paymentResourceChoices"]);
        var legend = Assert.Single(choices, c => c.Id.StartsWith("LEGEND_RESOURCE:REN:", StringComparison.Ordinal)).Id;
        const string rune1 = "RECYCLE_RUNE:RUNE-3", rune2 = "RECYCLE_RUNE:RUNE-4";
        var equip = new AssembleEquipmentCommand("GEAR", "ENEMY", ["ASSEMBLE_1_MANA", rune1, rune2, legend]);
        await RadGearTestPosition.Reject(game.State, "P2", equip with { SourceObjectId = "ORDINARY" });
        await RadGearTestPosition.Reject(game.State, "P2", equip with { OptionalCosts = ["ASSEMBLE_1_MANA", legend, rune1, rune2] });
        await game.Act("P2", equip);
        Assert.True(game.State.CardObjects["REN"].IsExhausted);
        Assert.Equal(1, game.State.RunePools["P2"].UnitPlayOrUnitAbilityOnlyMana);
        Assert.Equal(0, game.State.RunePools["P2"].TotalPower);
        Assert.Single(game.State.StackItems);
        await game.Top();
        await game.Replay();
    }

    [Theory]
    [InlineData(null, 1, 1)]
    [InlineData("UNRESTRICTED", 0, 2)]
    [InlineData("UNIT_PLAY_OR_UNIT_ABILITY_ONLY", 1, 1)]
    public async Task AssemblyChoosesManaAfterInlineProductionOrKeepsTheOldDefault(string? source, int ordinary, int unit)
    {
        var game = await PossessAnimatedArmament(spareMana: 1);
        Assert.False(Assembly(game, "ORDINARY").ContainsKey("manaSpendSelection"));
        var row = Assembly(game, "GEAR");
        Assert.True(row.ContainsKey("manaSpendSelection"));
        var choices = Assert.IsAssignableFrom<IEnumerable<ActionPromptChoiceDto>>(row["paymentResourceChoices"]);
        var legend = Assert.Single(choices, c => c.Id.StartsWith("LEGEND_RESOURCE:REN:", StringComparison.Ordinal)
            && c.Id.EndsWith("purple:2", StringComparison.Ordinal)).Id;
        var equip = new AssembleEquipmentCommand("GEAR", "ENEMY", ["ASSEMBLE_1_MANA", legend]);
        await RadGearTestPosition.Reject(game.State, "P2", equip with {
            OptionalCosts = ["ASSEMBLE_1_MANA", legend, "MANA_SOURCE:SPELL_ONLY:1"] });
        await RadGearTestPosition.Reject(game.State, "P2", equip with {
            OptionalCosts = ["ASSEMBLE_1_MANA", legend, "MANA_SOURCE:UNIT_PLAY_OR_UNIT_ABILITY_ONLY:2"] });
        if (source is not null)
            equip = equip with { OptionalCosts = ["ASSEMBLE_1_MANA", legend, "MANA_SOURCE:" + source + ":1"] };
        await game.Act("P2", equip);
        Assert.Equal(ordinary, game.State.RunePools["P2"].Mana);
        Assert.Equal(unit, game.State.RunePools["P2"].UnitPlayOrUnitAbilityOnlyMana);
        var receipt = game.Events().Last(e => e.Event.Kind == "COST_PAID").Event.Payload;
        Assert.Equal(source is not null, receipt.ContainsKey("selectedManaSources"));
        Assert.Equal(1 - ordinary, receipt["ordinaryManaSpent"]);
        Assert.Equal(2 - unit, receipt["unitPlayOrUnitAbilityOnlyManaSpent"]);
        await game.Top();
        await game.Replay();
    }

    [Fact]
    public async Task TappingInsteadOfSpendingStoredUnitManaIsAnAssemblyChoice()
    {
        var game = await PossessAnimatedArmament(leaveReady: true);
        await game.Act("P2", new LegendActCommand("REN", LegendActionAbilityCatalog.RenektonLegendAbilityId, []));
        var row = Assembly(game, "GEAR");
        Assert.Equal(2, row["availableMana"]);
        Assert.True(row.ContainsKey("manaSpendSelection"));
        Assert.Contains(Assert.IsAssignableFrom<IEnumerable<ActionPromptChoiceDto>>(row["paymentResourceChoices"]),
            c => c.Id == "TAP_RUNE:READY-RUNE");
        await game.Act("P2", new AssembleEquipmentCommand("GEAR", "ENEMY",
            ["ASSEMBLE_1_MANA", "TAP_RUNE:READY-RUNE", "MANA_SOURCE:UNRESTRICTED:1"]));
        Assert.True(game.State.CardObjects["READY-RUNE"].IsExhausted);
        Assert.Equal(2, game.State.RunePools["P2"].UnitPlayOrUnitAbilityOnlyMana);
        Assert.Equal(0, game.State.RunePools["P2"].Mana);
        await game.Top();
        await game.Replay();
    }

    [Fact]
    public async Task PayingByExhaustionDoesNotOpenAResourceWindow()
    {
        var game = await PossessAnimatedArmament(axe: "RAD·150/167");
        const string legend = "LEGEND_RESOURCE:REN:" + LegendActionAbilityCatalog.RenektonLegendAbilityId + ":POWER_SPEND:purple:2";
        const string exhaust = "EXHAUST_FRIENDLY_UNIT:ENEMY";
        await RadGearTestPosition.Reject(game.State, "P2", new AssembleEquipmentCommand("GEAR", "ENEMY", [exhaust, legend]));
        await game.Act("P2", new AssembleEquipmentCommand("GEAR", "ENEMY", [exhaust]));
        Assert.False(game.State.CardObjects["REN"].IsExhausted);
        Assert.True(game.State.CardObjects["ENEMY"].IsExhausted);
        await game.Top();
        await game.Replay();
    }

    [Fact]
    public async Task OnlyTheRedPowerLeftAfterTheMandatoryLegendPaymentFundsTheAxe()
    {
        var game = await PossessAnimatedArmament(axe: "UNL-019/219", recycle: 3, channels: 2);
        var row = Assembly(game, "GEAR");
        var power = Assert.IsAssignableFrom<IReadOnlyDictionary<string, int>>(row["availablePowerByTraitWithPaymentResources"]);
        Assert.Equal(1, power[RuneTrait.Red]);
        var choices = Assert.IsAssignableFrom<IEnumerable<ActionPromptChoiceDto>>(row["paymentResourceChoices"]);
        var legend = Assert.Single(choices, c => c.Id.StartsWith("LEGEND_RESOURCE:REN:", StringComparison.Ordinal)).Id;
        await game.Act("P2", new AssembleEquipmentCommand("GEAR", "ENEMY",
            ["ASSEMBLE_RED", "RECYCLE_RUNE:RUNE-3", "RECYCLE_RUNE:RUNE-4", legend, "RECYCLE_RUNE:RUNE-5"]));
        Assert.Equal(0, game.State.RunePools["P2"].TotalPower);
        Assert.Equal(1, game.State.RunePools["P2"].UnitPlayOrUnitAbilityOnlyMana);
        await game.Top();
        await game.Replay();
    }

    [Fact]
    public async Task AssemblyCanLeavePreviouslyGeneratedUnitManaInThePool()
    {
        var game = await PossessAnimatedArmament(spareMana: 1);
        await game.Act("P2", new LegendActCommand("REN", LegendActionAbilityCatalog.RenektonLegendAbilityId, []));
        var row = Assembly(game, "GEAR");
        var available = Assert.IsAssignableFrom<IReadOnlyDictionary<string, int>>(row["availableManaBySource"]);
        Assert.Equal(1, available["UNRESTRICTED"]);
        Assert.Equal(2, available["UNIT_PLAY_OR_UNIT_ABILITY_ONLY"]);
        await game.Act("P2", new AssembleEquipmentCommand("GEAR", "ENEMY", ["ASSEMBLE_1_MANA", "MANA_SOURCE:UNRESTRICTED:1"]));
        Assert.Equal(0, game.State.RunePools["P2"].Mana);
        Assert.Equal(2, game.State.RunePools["P2"].UnitPlayOrUnitAbilityOnlyMana);
        await game.Top();
        await game.Replay();
    }

    [Fact]
    public async Task OnlyTheAnimatedArmamentCanSpendRenektonManaToEquip()
    {
        var game = await PossessAnimatedArmament();
        await game.Act("P2", new LegendActCommand("REN", LegendActionAbilityCatalog.RenektonLegendAbilityId, []));
        Assert.Equal(0, game.State.RunePools["P2"].Mana);
        Assert.Equal(2, game.State.RunePools["P2"].UnitPlayOrUnitAbilityOnlyMana);

        var equip = new AssembleEquipmentCommand("ORDINARY", "ENEMY", ["ASSEMBLE_1_MANA"]);
        await RadGearTestPosition.Reject(game.State, "P2", equip);
        var prompt = Assert.Single(game.PromptFor("P2").Candidates!, c => c.Action == CommandTypes.AssembleEquipment && c.Enabled);
        Assert.Equal("GEAR", Assert.Single(prompt.Sources!).Id);
        var quote = Assert.Single(Assert.IsAssignableFrom<IEnumerable<IReadOnlyDictionary<string, object?>>>(prompt.Metadata!["sourceRequirements"]));
        Assert.Equal(1, quote["manaCost"]);
        Assert.Equal(2, quote["availableMana"]);
        Assert.Equal(2, quote["availableManaWithPaymentResources"]);
        await game.Act("P2", equip with { SourceObjectId = "GEAR" });
        Assert.NotNull(Assert.Single(game.State.StackItems).Equip);
        Assert.Equal(1, game.State.RunePools["P2"].UnitPlayOrUnitAbilityOnlyMana);
        await game.Top();
        Assert.Null(game.State.CardObjects["GEAR"].AttachedToObjectId);
        await game.Replay();
    }

    // CN 435.1.h: a unit can't be attached. Its cost is paid all the same, since the assembly was legal to use.
    [Fact]
    public async Task AnArmamentThatIsAUnitPaysForAnAssemblyThatDoesNothing()
    {
        var game = await OnTheBattlefield(Position("SFD·022/221"));
        Assert.Single(Rows(game.State, CommandTypes.AssembleEquipment, "GEAR"));
        var red = game.State.RunePools["P1"].PowerByTrait[RuneTrait.Red];
        await game.Act("P1", new AssembleEquipmentCommand("GEAR", "ALLY", ["ASSEMBLE_RED"]));
        Assert.Equal(red - 1, game.State.RunePools["P1"].PowerByTrait.GetValueOrDefault(RuneTrait.Red));
        await game.Top();
        Assert.Empty(game.State.StackItems);
        Assert.Null(game.State.CardObjects["GEAR"].AttachedToObjectId);
        Assert.Equal(new ObjectLocationState("P1", "BATTLEFIELD", "BF"), game.State.ObjectLocations["GEAR"]);
        await game.Replay();
    }
}
